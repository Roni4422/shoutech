#!/usr/bin/env python3
"""Static contract audit for the ShouTech main dashboard."""

import json
import re
import sys
import xml.etree.ElementTree as ET
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
XAML = ROOT / "app" / "Views" / "DashVw.xaml"
CODE = ROOT / "app" / "Views" / "DashVw.xaml.cs"
ROUTES = ROOT / "app" / "SvcApp" / "RptNav.cs"
DOC = ROOT / "docs" / "MAIN_DASHBOARD_STUDY.md"
HELP_DOC = ROOT / "docs" / "USER_GUIDE_EN.md"
LANGS = ("En", "Ar", "Fr", "Tr")
REQUIRED = [
    "ClockCaption", "FactsHeader", "FactsDisclaimer", "ReportsHeader",
    "OpenReport", "FinancialTitle", "MarketTitle", "MarketsTitle", "StandardsTitle", "ProgramTitle",
    "FactsSettingsTitle", "FactsSettingsTip", "ReportsSettingsTitle", "ReportsSettingsTip", "FactFinance", "FactMarkets",
    "FactStandards", "FactExcel", "FactReports", "FactAnalysis", "FactCost",
    "FactInventory", "FactAudit", "FactProgram", "ExcelTitle", "ReportsTitle",
    "AnalysisTitle", "CostTitle", "InventoryTitle", "AuditTitle", "Excel1",
    "Reports1", "Analysis1", "Cost1", "Inventory1", "Audit1",
]
for index in range(1, 8):
    REQUIRED.extend(
        (f"Financial{index}", f"Market{index}", f"Standard{index}", f"Program{index}")
    )

failures = []


def check(name, condition, detail=""):
    print(f'{"PASS" if condition else "FAIL"} - {name}')
    if not condition:
        failures.append(f"{name}: {detail}" if detail else name)


xaml = XAML.read_text(encoding="utf-8")
code = CODE.read_text(encoding="utf-8")
routes = ROUTES.read_text(encoding="utf-8")
doc = DOC.read_text(encoding="utf-8")
help_doc = HELP_DOC.read_text(encoding="utf-8")

try:
    root = ET.fromstring(xaml)
    check("dashboard XAML parses", True)
except ET.ParseError as exc:
    root = None
    check("dashboard XAML parses", False, str(exc))

if root is not None:
    x_ns = "{http://schemas.microsoft.com/winfx/2006/xaml}Name"
    report_links = [
        node for node in root.iter()
        if node.tag.endswith("Hyperlink") and node.attrib.get("Click") == "OpenReportShortcut"
    ]
    check("report shortcuts are hyperlinks", len(report_links) == 1 and
          'ItemsControl x:Name="ReportsList"' in xaml and
          'Run Text="{Binding Title}"' in xaml and "OpenReportShortcut" in code, str(len(report_links)))
    check("reports header has one workspace action",
          'x:Name="ReportsHeaderButton"' in xaml and
          'Click="OpenReportsHome"' in xaml and "OpenReportsHome" in code)
    check("report panel has no combo boxes or open buttons",
          xaml.count('<ComboBox x:Name="ReportSlot') == 8 and "OpenReportClick" not in xaml)
    check("dashboard clock and insights occupy physical left column",
          '<Grid Grid.Column="0" Margin="0,0,8,0"' in xaml)
    check("dashboard report shortcuts occupy physical right column",
          '<Border Grid.Column="2" Margin="8,0,0,0"' in xaml)

    for name in ("ClockHours", "ClockMinutes", "ClockSeconds"):
        check(f"split-flap clock component {name}",
              all(any(node.attrib.get(x_ns) == f"{name}{part}" for node in root.iter())
                  for part in ("Top", "Bottom", "Flap", "Scale")) and
              f"AnimateFlipCard({name}Top" in code)
    check("clock uses native WPF two-stage flap transition",
          "ScaleTransform.ScaleYProperty" in code and
          "To = 0" in code and "ClockHoursBottomScale" in xaml and
          'RenderTransformOrigin="0.5,1"' in xaml and
          'RenderTransformOrigin="0.5,0"' in xaml and
          "PlaneProjection" not in xaml + code)
    check("clock date remains visible",
          any(node.attrib.get(x_ns) == "ClockDate" for node in root.iter()))

    check("daily insight cards stack vertically",
          '<ItemsControl.ItemTemplate>' in xaml and
          '<StackPanel/></ItemsPanelTemplate></ItemsControl.ItemsPanel>' in xaml)
    check("daily insight settings expose ten category checkboxes",
          all(f'Fact{name}Check' in xaml for name in
              ("Finance", "Markets", "Standards", "Excel", "Reports", "Analysis", "Cost", "Inventory", "Audit", "Program"))
          and xaml.count('Checked="FactFilterChanged"') == 10)
    check("main layout preserves exact 25:50:25 dashboard proportions",
          xaml.count('ColumnDefinition Width="1*"') == 2 and
          'ColumnDefinition Width="2*"' in xaml)
    check("dashboard uses a fixed-size canvas inside a clipping viewport",
          'x:Name="DashboardViewport"' in xaml and
          'x:Name="DashboardCanvas"' in xaml and
          'HorizontalAlignment="Left" VerticalAlignment="Top"' in xaml and
          'ClipToBounds="True"' in xaml)
    check("dashboard canvas size is captured once and preserved during resize",
          "DashboardCanvas.Width = DashboardViewport.ActualWidth" in code and
          "DashboardCanvas.Height = DashboardViewport.ActualHeight" in code and
          "_fixedCanvasInitialized" in code)
    check("dashboard viewport tracks resize edges and restores full view",
          "OnDashboardWindowSizeChanged" in code and
          "OnDashboardWindowStateChanged" in code and
          "ApplyDashboardCanvasOffset" in code)
    check("physical dashboard columns remain stable in RTL and LTR",
          'Grid x:Name="DashboardViewport" Margin="18" ClipToBounds="True"' in xaml and
          'Grid x:Name="DashboardCanvas"' in xaml and
          xaml.count('FlowDirection="{DynamicResource AppFlowDirection}"') >= 3)
    check("flip clock uses shared theme tokens",
          all(token in xaml for token in ("ShellStatusBarBackgroundBrush", "ShellRibbonForegroundBrush", "ShellContentBorderBrush")) and
          not re.search(r'#[0-9A-Fa-f]{6,8}\\b', xaml))
    check("old dashboard counters removed",
          all(old not in xaml for old in ("CustomersCount", "ProductsCount", "PendingCount")))

def array_keys(name):
    match = re.search(rf"{name}\s*=\s*\[(.*?)\];", code, re.S)
    return re.findall(r'"([^"]+)"', match.group(1)) if match else []

report_keys = array_keys("ReportKeys")
default_keys = array_keys("DefaultReportKeys")
check("report catalog is non-empty", len(report_keys) >= 8)
check("exactly eight default report selections", len(default_keys) == 8, str(len(default_keys)))
check("default reports are valid catalog entries",
      len(default_keys) == 8 and all(key in report_keys for key in default_keys))
check("report opening uses the central report router", "RptNav.TryHandle(key, owner)" in code)
check("report shortcuts are localized and use the central router",
      "DefaultReportKeys" in code and "Loc.Get(key, key)" in code and
      "RptNav.TryHandle(key, owner)" in code)
check("report shortcut choices persist per company and user",
      "WinPref.LoadValue(PreferenceScope()" in code and
      "WinPref.SaveValue(" in code and
      "AppState.CurrentCompanyCode" in code and
      "AppState.CurrentUser?.Username" in code)
check("clock refreshes every second", "Interval = TimeSpan.FromSeconds(1)" in code)
check("clock digits use a split-flap hinge transition", "AnimateFlipCard" in code and "ScaleTransform.ScaleYProperty" in code and "CubicEase" in code and "AnimateClockDigit" not in code)
check("daily facts refresh at the date boundary", "_shownDate != DateTime.Today" in code)
check("ten insight categories persist per company/user",
      len(re.findall(r'Dashboard\.Fact\.\{key\}', code)) >= 1 and
      "WinPref.SaveValue" in code and "WinPref.LoadValue" in code)
check("daily insights show two selected learning topics and one ShouTech topic",
      "var selected = categories.Where(item => LoadFactFilter(item.Key, true)).ToArray();" in code and
      'var education = selected.Where(item => item.Key != "Program").ToArray();' in code and
      'var program = selected.FirstOrDefault(item => item.Key == "Program");' in code and
      "var educationCount = Math.Min(program.Key is null ? 3 : 2, education.Length);" in code and
      "education[(startIndex + i) % education.Length]" in code and
      "visible.Add(program)" in code)

missing_routes = [key for key in report_keys if f'"{key}"' not in routes]
check("all selectable reports have central routes", not missing_routes, ", ".join(missing_routes))

for language in LANGS:
    path = ROOT / "app" / "Resources" / "Lang" / f"{language}.json"
    try:
        data = json.loads(path.read_text(encoding="utf-8"))
        dashboard = data.get("MainDashboard", {})
        missing = [key for key in REQUIRED if key not in dashboard]
        check(f"{language} dashboard localization is complete", not missing, ", ".join(missing))
    except (OSError, json.JSONDecodeError) as exc:
        check(f"{language} dashboard localization parses", False, str(exc))

check("dashboard study compares Microsoft and ERP benchmarks",
      all(token in doc for token in ("Microsoft Dynamics", "Phenix ERP v10",
                                     "Al-Ameen ERP v10", "ERPNext", "Odoo")))
check("offline daily learning library is documented in Help",
      "## Daily learning library" in help_doc and
      all(topic in help_doc for topic in (
          "Accounting education", "Stock exchanges and markets",
          "International accounting standards", "Excel skills",
          "Professional reporting", "Financial analysis", "Cost accounting",
          "Inventory management", "Internal control and audit", "ShouTech help and tips")))
check("offline help includes professional accounting and operational chapters",
      all(section in help_doc for section in (
          "## 17. Accounting foundations", "## 18. Chart of accounts design",
          "## 19. Journals, adjustments and period close",
          "## 20. Receivables, payables and settlement",
          "## 21. Cash, bank and reconciliation",
          "## 22. Inventory and cost management",
          "## 23. Financial statements and management reports",
          "## 24. Excel and data analysis",
          "## 25. Internal control, permissions and fraud prevention",
          "## 26. International standards quick reference",
          "## 27. Glossary", "## 28. Practical learning exercises",
          "## 29. Official learning and reference sources",
          "## 30. Help content governance")))
check("offline help contains worked examples and a learning glossary",
      all(term in help_doc for term in (
          "Exercise A — Credit sale and later receipt",
          "Exercise B — Supplier invoice and payment",
          "Exercise C — Bank reconciliation",
          "Exercise D — Inventory count variance",
          "Net realizable value", "Control account", "Segregation of duties")))
check("help content governance distinguishes planned features from available workflows",
      "configuration-dependent, planned, or not supported" in help_doc and
      "Do not copy proprietary Al-Ameen text or screenshots" in help_doc)

check("offline help includes detailed purchase-to-pay procedures",
      all(section in help_doc for section in (
          "## 31. Purchasing and supplier settlement",
          "Request for Quotation (RFQ)", "Create a Purchase Order",
          "Receive goods", "Enter the supplier invoice",
          "Record a supplier payment", "Allocate the payment",
          "Return goods and create a supplier debit note",
          "pre-invoice event")))
check("purchase help states current workflow boundaries",
      "not yet exposed as complete user-interface workflows" in help_doc and
      "A separate physical return directly from a goods receipt" in help_doc)

check("all offline help headings are navigable by the Help window",
      not re.search(r"^#{4,} ", help_doc, re.M) and
      len(re.findall(r"^#{1,3} ", help_doc, re.M)) >= 45)

check("F1 help maps common windows to matching knowledge chapters",
      all(key in (ROOT / "app" / "Views" / "HelpWin.cs").read_text(encoding="utf-8")
          for key in ("CoaWin", "JrnWin", "BankRecWin", "MatCard",
                      "PurRqW", "RepCard", "ResolveTopicSection")) and
      "Purchasing and supplier settlement" in
          (ROOT / "app" / "Views" / "HelpWin.cs").read_text(encoding="utf-8"))

main_xaml = (ROOT / "app" / "Views" / "MWin.xaml").read_text(encoding="utf-8")
main_code = (ROOT / "app" / "Views" / "MWin.xaml.cs").read_text(encoding="utf-8")
app_xaml = (ROOT / "App.xaml").read_text(encoding="utf-8")
check("main shell caption buttons use enlarged Windows glyphs without resizing hit targets",
      'FontFamily" Value="Segoe MDL2 Assets"' in app_xaml and
      '<Setter Property="FontSize" Value="22"/>' in app_xaml and
      all(glyph in main_xaml for glyph in ("&#xE921;", "&#xE922;", "&#xE8BB;")) and
      '"\\uE923"' in main_code and '"\\uE922"' in main_code)

main_xaml = (ROOT / "app" / "Views" / "MWin.xaml").read_text(encoding="utf-8")
check("recycle bin is absent from the status bar",
      'x:Name="BinStatusItem"' not in main_xaml and
      'x:Name="RecycleBinButton"' not in main_xaml)

check("hidden quick-access toolbar releases its shell row",
      'x:Name="QuickAccessRow"' in main_xaml and
      'x:Name="QuickAccessBar" Grid.Row="2"' in main_xaml and
      "QuickAccessRow.Height = pref.ShowToolBar ? GridLength.Auto : new GridLength(0);" in main_code and
      "public bool ShowToolBar { get; set; }" in (ROOT / "app" / "UsrPref.cs").read_text(encoding="utf-8"))
check("floating recycle bin uses a complete native vector glyph within its hit target",
      '<Grid Width="104" Height="112" ClipToBounds="False">' in main_xaml and
      'Text="&#xE74D;"' in main_xaml and
      'FontFamily="Segoe MDL2 Assets"' in main_xaml and
      'ClipToBounds="False"' in main_xaml)

check("floating recycle bin remains draggable and persists its company-user position",
      all(name in main_xaml for name in (
          'PreviewMouseLeftButtonDown="RecycleBin_PreviewMouseLeftButtonDown"',
          'PreviewMouseMove="RecycleBin_PreviewMouseMove"',
          'PreviewMouseLeftButtonUp="RecycleBin_PreviewMouseLeftButtonUp"')) and
      all(name in main_code for name in (
          "RecycleBin_PreviewMouseLeftButtonDown",
          "RecycleBin_PreviewMouseMove",
          "RecycleBin_PreviewMouseLeftButtonUp",
          "RecycleBinPreferenceScope",
          "SaveRecycleBinPosition",
          "WinPref.SaveValue")))

check("dashboard code contains no Arabic source text",
      not re.search(r"[\u0600-\u06FF]", code))

print(f"\nDashboard audit: {len(failures)} failure(s)")
sys.exit(1 if failures else 0)
