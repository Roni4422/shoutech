#!/usr/bin/env python3
"""Static contract audit: Sahli-style report designer reachability.

Superiority phase 2026-12-09: the strong designer engine must stay
reachable from the Custom Reports window (hosted ReportGridVw), with
Excel-style formula columns, expanded data sources and localized
designer chrome in all four languages.
"""

import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
failures = []


def check(name, condition, detail=""):
    print(f"{'PASS' if condition else 'FAIL'} - {name}")
    if not condition:
        failures.append(f"{name}: {detail}" if detail else name)


win = (ROOT / "app/Views/CusRpW.cs").read_text(encoding="utf-8")
grid = (ROOT / "app/Views/RptGrV.xaml").read_text(encoding="utf-8-sig")
vm = (ROOT / "app/Rptng/RptDVM.cs").read_text(encoding="utf-8")
frm = (ROOT / "app/Rptng/FrmEng.cs").read_text(encoding="utf-8")
run = (ROOT / "app/SvcApp/RptRun.cs").read_text(encoding="utf-8")

check("designer surface hosted in Custom Reports window",
      "ReportGridVw _designerView" in win and "_designerView.Bind(_vm)" in win)
check("no read-only seeded-columns text remains",
      "_columnsInfo" not in win and "_runGrid" not in win)
check("new/edit open designer over real rows",
      "BindDesignerAsync(_editing, editMode: true)" in win
      and "BindDesignerAsync(loaded, editMode: true)" in win)
check("save validates design before transactional write",
      "ValidateDesign()" in win and "ValidateDesign()" in vm)
check("expanded data sources wired to RptQuery via headless runner",
      run.count("RptQuery.") >= 28 and '"BudgetVariance"' in run
      and "RptRun.ExecuteAsync" in win)
check("Excel-style formula functions",
      all(f in frm for f in ('"SUM"', '"AVERAGE"', '"COUNT"', '"ROUND"',
                             '"IF"', '"COALESCE"'))
      and "case ',' or ';'" in frm and '"^"' in frm)
check("unknown/self field references refused",
      "ReferencedFields" in frm and "FormulaSelfReference" in vm
      and "FormulaUnknownField" in vm)
check("calculated columns feed later calculated columns",
      "ordered.Count" in vm and "DisplayOrder" in vm)
check("designer chrome localized, no emoji",
      "CustomReports.Designer" in grid
      and "CustomReports.AddCalculatedColumn" in grid
      and not any(e in grid for e in ("✏", "💾", "📄", "🗑", "➕")))

required = ["Designer", "DesignerHint", "EditReport", "AddCalculatedColumn",
            "FormulaHint", "FormulaInvalid", "FormulaUnknownField",
            "FormulaSelfReference"]
for language in ("En", "Ar", "Fr", "Tr"):
    data = json.loads((ROOT / f"app/Resources/Lang/{language}.json")
                      .read_text(encoding="utf-8"))
    section = data.get("CustomReports", {})
    missing = [k for k in required if k not in section]
    check(f"{language} designer localization complete", not missing,
          ", ".join(missing))

print(f"\nReport designer audit: {len(failures)} failure(s)")
sys.exit(1 if failures else 0)
