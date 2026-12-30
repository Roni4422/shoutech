#!/usr/bin/env python3
"""Deep SQLite/PostgreSQL schema parity gate (stage 5, issue 38).

Live-applies every SQLite migration segment (in migration-id order,
honouring the @if-column-missing/@if-column-exists directives the
application runner honours) into a throwaway database, then checks:

- integrity_check ok and foreign_key_check empty;
- every foreign key has a leading index (join/delete/FK-check scans
  on a large company database are a parity and performance defect);
- every live SQLite table is declared in the PostgreSQL bundles;
- both engines share the same top migration number.

PostgreSQL-only legacy schema-qualified tables are reported, not
failed: dropping them is an owner decision, not a gate decision.
Live PostgreSQL proof stays with CI / the owner's machine; this gate
never claims it.
"""

from __future__ import annotations

import re
import sqlite3
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MARKER = re.compile(
    rb"^-- @shoutech-migration (?P<id>[A-Za-z0-9_.-]+) [0-9A-Fa-f ]+[ \t]*\r?$",
    re.MULTILINE,
)


def segments(provider: str) -> list[tuple[str, str]]:
    found: list[tuple[str, str]] = []
    for path in sorted((ROOT / "dba" / "mig" / provider).glob("*.sql")):
        data = path.read_bytes()
        marks = list(MARKER.finditer(data))
        for index, mark in enumerate(marks):
            end = marks[index + 1].start() if index + 1 < len(marks) else len(data)
            found.append(
                (mark.group("id").decode(), data[mark.end():end].decode("utf-8-sig"))
            )
    return sorted(found, key=lambda item: item[0].lower())


def column_exists(con: sqlite3.Connection, table: str, column: str) -> bool:
    return any(
        row[1].lower() == column.lower()
        for row in con.execute(f'PRAGMA table_info("{table}")')
    )


def apply_sqlite(con: sqlite3.Connection) -> list[str]:
    failures: list[str] = []
    for migration_id, sql in segments("sqlite"):
        lines = sql.replace("\r\n", "\n").split("\n")
        pending: list[str] = []
        index = 0
        try:
            while index < len(lines):
                line = lines[index].strip()
                missing = line.lower().startswith("-- @if-column-missing ")
                exists = line.lower().startswith("-- @if-column-exists ")
                if not missing and not exists:
                    pending.append(lines[index])
                    index += 1
                    continue
                if "".join(pending).strip():
                    con.executescript("\n".join(pending))
                pending = []
                table, column = line.split(None, 2)[2].strip().split(".")
                statement: list[str] = []
                while index + 1 < len(lines):
                    index += 1
                    statement.append(lines[index])
                    if ";" in lines[index]:
                        break
                if column_exists(con, table.strip(), column.strip()) == exists:
                    con.executescript("\n".join(statement))
                index += 1
            if "".join(pending).strip():
                con.executescript("\n".join(pending))
        except Exception as error:  # noqa: BLE001 - gate reports every failure
            failures.append(f"{migration_id}: {error}")
    return failures


def fk_without_index(con: sqlite3.Connection) -> list[str]:
    missing: list[str] = []
    tables = [
        row[0]
        for row in con.execute(
            "SELECT name FROM sqlite_master WHERE type='table' "
            "AND name NOT LIKE 'sqlite_%'"
        )
    ]
    for table in tables:
        indexed: list[list[str]] = []
        for index_row in con.execute(f'PRAGMA index_list("{table}")'):
            cols = [c[2] for c in con.execute(f'PRAGMA index_info("{index_row[1]}")')]
            if cols:
                indexed.append(cols)
        pk = [r[1] for r in con.execute(f'PRAGMA table_info("{table}")') if r[5] > 0]
        if pk:
            indexed.append(pk)
        fks: dict[int, list[tuple[int, str]]] = {}
        for row in con.execute(f'PRAGMA foreign_key_list("{table}")'):
            fks.setdefault(row[0], []).append((row[1], row[3]))
        for cols in fks.values():
            ordered = [c for _, c in sorted(cols)]
            if not any(ic[: len(ordered)] == ordered for ic in indexed):
                missing.append(f"{table}({', '.join(ordered)})")
    return sorted(missing)


def declared_names(pattern: str, text: str) -> set[str]:
    return {
        match.group(1).strip('"[]').split(".")[-1].lower()
        for match in re.finditer(pattern, text, re.I)
    }


def main() -> int:
    problems: list[str] = []
    with tempfile.TemporaryDirectory() as tmp:
        con = sqlite3.connect(str(Path(tmp) / "parity.db"))
        con.isolation_level = None
        failures = apply_sqlite(con)
        problems += [f"sqlite apply failed: {f}" for f in failures]
        integrity = con.execute("PRAGMA integrity_check").fetchone()[0]
        if integrity != "ok":
            problems.append(f"integrity_check: {integrity}")
        fk_rows = len(con.execute("PRAGMA foreign_key_check").fetchall())
        if fk_rows:
            problems.append(f"foreign_key_check rows: {fk_rows}")
        lite_tables = {
            row[0].lower()
            for row in con.execute(
                "SELECT name FROM sqlite_master WHERE type='table' "
                "AND name NOT LIKE 'sqlite_%'"
            )
        }
        counts = {
            kind: con.execute(
                "SELECT count(*) FROM sqlite_master WHERE type=?", (kind,)
            ).fetchone()[0]
            for kind in ("table", "index", "trigger")
        }
        unindexed = fk_without_index(con)
        problems += [f"FK without leading index: {item}" for item in unindexed]
        con.close()

    pg_text = "\n".join(sql for _, sql in segments("postgresql"))
    pg_tables = declared_names(
        r"CREATE\s+TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?([\w.\"]+)", pg_text
    )
    pg_dropped = declared_names(
        r"DROP\s+TABLE\s+(?:IF\s+EXISTS\s+)?([\w.\"]+)", pg_text
    )
    for table in sorted(lite_tables - pg_tables):
        problems.append(f"table in SQLite but not declared for PostgreSQL: {table}")
    legacy_only = sorted(pg_tables - lite_tables - pg_dropped - {"if"})

    def top(provider: str) -> int:
        return max(int(mid.split("_")[0].rstrip("z")) for mid, _ in segments(provider))

    if top("sqlite") != top("postgresql"):
        problems.append(
            f"top migration differs: sqlite {top('sqlite')} "
            f"postgresql {top('postgresql')}"
        )

    print(
        f"paritycheck: sqlite live tables={counts['table']} "
        f"indexes={counts['index']} triggers={counts['trigger']} "
        f"top={top('sqlite')}; postgresql declared tables={len(pg_tables)} "
        f"top={top('postgresql')}"
    )
    if legacy_only:
        print(
            "paritycheck: PostgreSQL-only legacy tables (owner decision, "
            f"not failed): {', '.join(legacy_only)}"
        )
    if problems:
        for problem in problems:
            print(f"paritycheck: FAIL {problem}", file=sys.stderr)
        return 1
    print("paritycheck: OK")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
