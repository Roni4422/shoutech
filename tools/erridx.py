#!/usr/bin/env python3
"""Validate error-code constants, localized catalogs, and the published index."""
from __future__ import annotations
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
CATALOG = ROOT / "app" / "Resources" / "Errors"
DOC = ROOT / "docs" / "ERROR_CATALOG.md"
CONSTANTS = ROOT / "src" / "Dom" / "ErrorCodes.cs"
LANGUAGES = ("En", "Ar", "Fr", "Tr")
CODE_RE = re.compile(r"^[A-Z]+-\d{4}$")
CONST_RE = re.compile(r'public const string (\w+)\s*=\s*"([A-Z]+-\d{4})"')
ROW_RE = re.compile(r"^\|\s*([A-Z]+-\d{4})\s*\|\s*([^|]+?)\s*\|", re.M)
LEGACY_ROW_RE = re.compile(r"^\|\s*([A-Z]+(?:-[A-Z]+)*-\d{3,4})\s*\|\s*[^|]*\|\s*([^|]+?)\s*\|", re.M)


def load_catalog(path: Path) -> dict:
    duplicates = []
    def pairs(items):
        result = {}
        for key, value in items:
            if key in result:
                duplicates.append(key)
            result[key] = value
        return result
    data = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=pairs)
    if duplicates:
        raise ValueError(f"{path.relative_to(ROOT)} has duplicate keys: {', '.join(sorted(set(duplicates)))}")
    if not isinstance(data, dict):
        raise ValueError(f"{path.relative_to(ROOT)} must contain a JSON object")
    return data


def main() -> int:
    failures = []
    catalogs = {}
    for language in LANGUAGES:
        try:
            catalogs[language] = load_catalog(CATALOG / f"{language}.json")
        except (OSError, ValueError, json.JSONDecodeError) as exc:
            failures.append(str(exc))
    if len(catalogs) != len(LANGUAGES):
        return fail(failures)

    english = catalogs["En"]
    codes = set(english)
    for language, catalog in catalogs.items():
        for code in sorted(codes - set(catalog)):
            failures.append(f"{language}.json missing {code}")
        for code in sorted(set(catalog) - codes):
            failures.append(f"{language}.json has unregistered code {code}")
        for code, entry in catalog.items():
            if not CODE_RE.fullmatch(code):
                failures.append(f"{language}.json invalid code format: {code}")
            if not isinstance(entry, dict) or not entry.get("name") or not entry.get("message"):
                failures.append(f"{language}.json incomplete entry: {code}")

    source = CONSTANTS.read_text(encoding="utf-8")
    constants = {}
    for name, code in CONST_RE.findall(source):
        if code in constants:
            failures.append(f"ErrorCodes.cs duplicate code {code}: {constants[code]} and {name}")
        constants[code] = name
    for code in sorted(codes - set(constants)):
        failures.append(f"ErrorCodes.cs missing constant for {code}")
    for code in sorted(set(constants) - codes):
        failures.append(f"ErrorCodes.cs constant has no English catalog entry: {code}")

    document = DOC.read_text(encoding="utf-8")
    sections = document.split("## 3. The index — all assigned codes", 1)
    main_section = sections[1].split("\n## 4.", 1)[0] if len(sections) == 2 else ""
    indexed = {}
    for code, name in ROW_RE.findall(main_section):
        if code in indexed:
            failures.append(f"ERROR_CATALOG.md duplicate primary index row: {code}")
        indexed[code] = name.strip()
    for code in sorted(codes - set(indexed)):
        failures.append(f"ERROR_CATALOG.md missing primary index row: {code}")
    for code in sorted(set(indexed) - codes):
        failures.append(f"ERROR_CATALOG.md has unregistered primary row: {code}")
    for code in sorted(codes & set(indexed)):
        expected = english[code].get("name")
        if indexed[code] != expected:
            failures.append(f"ERROR_CATALOG.md name mismatch for {code}: {indexed[code]} != {expected}")

    legacy_path = CATALOG / "Errors.json"
    legacy = load_catalog(legacy_path)
    legacy_section = document.split("## 7. Legacy grid and spreadsheet error catalog", 1)
    legacy_text = legacy_section[1] if len(legacy_section) == 2 else ""
    legacy_index = {}
    for code, name in LEGACY_ROW_RE.findall(legacy_text):
        if code in legacy_index:
            failures.append(f"ERROR_CATALOG.md duplicate legacy index row: {code}")
        legacy_index[code] = name.strip()
    for code in sorted(set(legacy) - set(legacy_index)):
        failures.append(f"ERROR_CATALOG.md missing legacy index row: {code}")
    for code in sorted(set(legacy_index) - set(legacy)):
        failures.append(f"ERROR_CATALOG.md has unregistered legacy row: {code}")
    for code in sorted(set(legacy) & set(legacy_index)):
        expected = legacy[code].get("name")
        if legacy_index[code] != expected:
            failures.append(f"ERROR_CATALOG.md legacy name mismatch for {code}: {legacy_index[code]} != {expected}")
    collisions = sorted(set(legacy) & codes)
    if collisions:
        failures.append("Primary and legacy catalogs reuse codes: " + ", ".join(collisions))

    if failures:
        return fail(failures)
    print(f"PASS: {len(codes)} primary codes and {len(legacy)} legacy codes; constants and all {len(LANGUAGES)} language catalogs match; both index tables match.")
    return 0


def fail(failures: list[str]) -> int:
    print("FAIL: error catalog integrity")
    for item in failures:
        print(" - " + item)
    return 1


if __name__ == "__main__":
    sys.exit(main())
