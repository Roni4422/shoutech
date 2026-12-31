#!/usr/bin/env python3
"""Standing gate for migration checksum discipline.

Applied migrations are immutable: a database records the checksum of the
variant it applied, and startup refuses to run when that checksum is not
accepted by the shipped bundle marker. This audit pins every migration's
segment content checksum and accepted checksum set in
``dba/mig/checksums.json``. Editing an applied migration segment or marker
without deliberately regenerating the manifest (``--write``) fails here,
before it can strand an existing database.

Regenerate only when appending a new migration or when deliberately adding
a historical variant checksum for a migration whose segment is unchanged:
``python3 tools/audit_migration_checksums.py --write``
"""

from __future__ import annotations

import argparse
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "tools"))

from bundle_migrations import BUNDLES, PROVIDERS, parse_bundle  # noqa: E402

MANIFEST = ROOT / "dba" / "mig" / "checksums.json"


def current_manifest() -> dict:
    manifest: dict[str, dict[str, dict[str, object]]] = {}
    for provider in PROVIDERS:
        entries: dict[str, dict[str, object]] = {}
        directory = ROOT / "dba" / "mig" / provider
        for bundle in BUNDLES:
            path = directory / f"{bundle}.sql"
            for migration_id, accepted, content in parse_bundle(path, path.read_bytes()):
                key = migration_id.casefold()
                if key in entries:
                    raise ValueError(f"Duplicate migration ID in {provider}: {migration_id}")
                entries[key] = {
                    "id": migration_id,
                    "content": content,
                    "accepted": sorted(set(accepted)),
                }
        manifest[provider] = entries
    return manifest


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--write",
        action="store_true",
        help="Regenerate dba/mig/checksums.json from the current bundles",
    )
    args = parser.parse_args()

    try:
        current = current_manifest()
    except Exception as error:  # noqa: BLE001 - audit reports validation failures cleanly
        print(f"audit_migration_checksums: {error}", file=sys.stderr)
        return 2

    if args.write:
        MANIFEST.write_text(
            json.dumps(current, indent=2, sort_keys=True) + "\n", encoding="utf-8"
        )
        total = sum(len(entries) for entries in current.values())
        print(f"audit_migration_checksums: wrote {total} migrations to {MANIFEST}")
        return 0

    if not MANIFEST.is_file():
        print(
            "audit_migration_checksums: dba/mig/checksums.json is missing; "
            "run with --write",
            file=sys.stderr,
        )
        return 1

    recorded = json.loads(MANIFEST.read_text(encoding="utf-8"))
    failures: list[str] = []
    for provider in PROVIDERS:
        current_entries = current.get(provider, {})
        recorded_entries = recorded.get(provider, {})
        for key in sorted(set(current_entries) | set(recorded_entries)):
            if key not in recorded_entries:
                failures.append(f"{provider}/{current_entries[key]['id']}: not in manifest")
            elif key not in current_entries:
                failures.append(f"{provider}/{recorded_entries[key]['id']}: missing from bundles")
            elif current_entries[key] != {
                **recorded_entries[key],
                # Accepted checksums are a set: ordering in the manifest
                # file must never fail the gate (222 shipped unsorted).
                "accepted": sorted(set(recorded_entries[key].get("accepted", []))),
            }:
                failures.append(
                    f"{provider}/{current_entries[key]['id']}: segment or accepted "
                    "checksums changed; applied migrations are immutable — add a "
                    "new migration instead, or regenerate the manifest deliberately"
                )

    if failures:
        for failure in failures:
            print(f"audit_migration_checksums: {failure}", file=sys.stderr)
        return 1

    total = sum(len(entries) for entries in current.values())
    print(f"audit_migration_checksums: OK — {total} migrations match the checksum manifest")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
