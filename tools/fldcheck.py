#!/usr/bin/env python3
"""Field/cell persistence audit (owner rule, 2026-12-08).

Every input field and every grid/schedule cell must be linked to
the database: no UI-only fields or cells. This gate inventories
the whole window surface and fails on any control that is neither
bound, value-accessed, nor functionally wired:

  1. XAML inputs (TextBox/ComboBox/CheckBox/RadioButton/DatePicker/
     PasswordBox/Slider/ToggleButton): must carry a Binding, be
     referenced from code-behind, or be read-only display.
  2. XAML DataGrids: bound ItemsSource or code-referenced; XAML
     grid columns must carry a Binding.
  3. Code-declared input/grid/button fields in app/Views: the
     field must have at least one functional reference beyond its
     declaration and layout placement (value read/write, event
     wiring, ItemsSource, helper argument such as Parse/Pick/
     SelectedTag, service/repository call argument, ...).
  4. Code-created grid columns: a Binding must appear in the
     column initializer; the central F2Ui.TextCol helper binds
     its path argument by construction.
  5. Editable code fields must be read back (value read, helper
     argument such as Parse/TryInt/Num/FormatDate/SelectedTag, or
     change event) unless the window marks them read-only/disabled
     display. A write-only editable field is UI-only data loss.

Transient inputs (search boxes, report filters, calculator and
tender-math fields, import column mapping) are functionally wired
to database queries or posting math, which this audit counts as
linked; entry fields additionally persist through their window's
save/post path. Display-only ListBoxes (license info, recalc
results) are outputs, counted separately, never inputs.

Exit 0 = every field/cell/button is linked. Exit 1 lists suspects.
"""

from __future__ import annotations

import collections
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
VIEWS = ROOT / "app" / "Views"

INPUTS = {
    "TextBox", "ComboBox", "CheckBox", "RadioButton", "DatePicker",
    "PasswordBox", "Slider", "ToggleButton",
}
FIELD_TYPES = sorted(INPUTS | {"DataGrid", "ListBox", "Button"})
TAG_RE = re.compile(r"<([A-Za-z0-9_.:]+)\b([^>]*?)(/?)>", re.S)
DECL_RE = re.compile(r"\b(" + "|".join(FIELD_TYPES) + r")\s+(_\w+)\s*(?:=|;)")
LAYOUT_RE = re.compile(
    r"(AddFormField|AddField|AddTenderField|Children\.Add|"
    r"SetColumn|SetRow|\.Margin\s*=|\.Width\s*=|\.Height\s*=|"
    r"VerticalAlignment|HorizontalAlignment|ToolTip\s*=|"
    r"SetResourceReference)"
)
COLUMN_RE = re.compile(
    r"new\s+DataGrid(?:Text|CheckBox|ComboBox|Template)Column\b"
)


def attr(attrs: str, name: str) -> str | None:
    match = re.search(rf'\b{name}\s*=\s*"([^"]*)"', attrs)
    return match.group(1) if match else None


def main() -> int:
    stats: collections.Counter[str] = collections.Counter()
    suspects: list[str] = []

    # ---- 1+2: XAML surface -------------------------------------
    for xaml in sorted(VIEWS.glob("*.xaml")):
        text = xaml.read_text(encoding="utf-8-sig", errors="ignore")
        code = ""
        for cs in VIEWS.glob(xaml.stem + "*.cs"):
            code += cs.read_text(encoding="utf-8-sig", errors="ignore")
        for match in TAG_RE.finditer(text):
            tag = match.group(1).split(":")[-1]
            attrs = match.group(2)
            name = attr(attrs, "x:Name") or attr(attrs, "Name")
            referenced = bool(name and re.search(rf"\b{re.escape(name)}\b", code))
            if tag in INPUTS:
                stats["xaml_inputs"] += 1
                readonly = (attr(attrs, "IsReadOnly") or "").lower() == "true"
                if "{Binding" in attrs or referenced or readonly:
                    stats["xaml_inputs_linked"] += 1
                else:
                    suspects.append(f"{xaml.name}: unlinked XAML {tag} {name}")
            elif tag == "DataGrid":
                stats["xaml_grids"] += 1
                if ("ItemsSource" in attrs and "{Binding" in attrs) or referenced:
                    stats["xaml_grids_linked"] += 1
                else:
                    suspects.append(f"{xaml.name}: unlinked XAML DataGrid {name}")
            elif tag in ("DataGridTextColumn", "DataGridCheckBoxColumn",
                         "DataGridComboBoxColumn"):
                stats["xaml_grid_columns"] += 1
                if "Binding=" in attrs:
                    stats["xaml_grid_columns_linked"] += 1
                else:
                    suspects.append(
                        f"{xaml.name}: unbound XAML {tag} {attr(attrs, 'Header')}")

    # ---- 3+4: code-declared fields and columns ------------------
    for cs in sorted(VIEWS.glob("*.cs")):
        text = cs.read_text(encoding="utf-8-sig", errors="ignore")
        lines = text.splitlines()
        for match in DECL_RE.finditer(text):
            typ, name = match.groups()
            stats[f"fields_{typ}"] += 1
            functional = 0
            for line in lines:
                if not re.search(rf"\b{re.escape(name)}\b", line):
                    continue
                if DECL_RE.search(line) and name in line.split("=")[0]:
                    continue
                if LAYOUT_RE.search(line):
                    continue
                functional += 1
            if functional:
                stats[f"fields_{typ}_linked"] += 1
            else:
                suspects.append(f"{cs.name}: UI-only {typ} {name}")
            if typ in ("TextBox", "ComboBox", "CheckBox", "DatePicker"):
                readonly = bool(re.search(
                    rf"\b{name}\s*\.\s*(?:IsReadOnly\s*=\s*true|"
                    rf"IsEnabled\s*=\s*false)\b", text)) or bool(re.search(
                    rf"\b{name}\s*=\s*new\(\)\s*{{[^}}]*"
                    rf"(?:IsReadOnly\s*=\s*true|IsEnabled\s*=\s*false)",
                    text))
                reads = len(re.findall(
                    rf"\b{name}\s*\.\s*(?:Text|SelectedItem|SelectedValue|"
                    rf"SelectedIndex|IsChecked|SelectedDate)\b(?!\s*=(?!=))",
                    text))
                helper = len(re.findall(
                    r"\b(?:Parse\w*|Pick|Fill|DateText|FormatDate|"
                    r"SelectedTag|SelectByTag|Resolve\w*|TryInt|TryDecimal|"
                    r"Num|Get\w*|Read\w*|AttachSerialSearch|"
                    r"CreateRecordNumberBar|"
                    r"BuildRecordNavigationBar)\s*\([^)]*\b" + name + r"\b", text))
                events = len(re.findall(
                    rf"\b{name}\s*\.\s*(?:TextChanged|SelectionChanged|"
                    rf"Checked|Unchecked|SelectedDateChanged)\s*\+=", text))
                if readonly:
                    stats["editable_fields_readonly_display"] += 1
                elif reads + helper + events:
                    stats["editable_fields_read_back"] += 1
                else:
                    suspects.append(
                        f"{cs.name}: write-only editable {typ} {name}")
        for match in COLUMN_RE.finditer(text):
            stats["code_grid_columns"] += 1
            window = text[match.start():match.start() + 600]
            if "Binding" in window.split("});")[0] or "Binding" in window[:400]:
                stats["code_grid_columns_linked"] += 1
            else:
                suspects.append(f"{cs.name}: unbound code grid column "
                                f"at offset {match.start()}")

    for key in sorted(stats):
        print(f"{key}: {stats[key]}")
    if suspects:
        print(f"FAIL: {len(suspects)} unlinked field/cell/button suspect(s)")
        for suspect in suspects:
            print(f"  - {suspect}")
        return 1
    print("PASS: every input field, grid cell column, and button is "
          "bound or functionally wired (no UI-only fields/cells)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
