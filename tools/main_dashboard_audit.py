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
    "FactsHeader", "FactsDisclaimer",
    "FinancialTitle", "MarketTitle", "MarketsTitle", "StandardsTitle", "ProgramTitle",
    "FactsSettingsTitle", "FactsSettingsTip", "FactFinance", "FactMarkets",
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
    check("favorite-report fields with Open buttons deleted entirely",
          "ReportSlot" not in xaml and "OpenReportClick" not in xaml
          and "ReportsHeader" not in xaml and "ReportOption" not in code)
    check("only flip clock opposite language direction, no caption/date/bordered section",
          'x:Name="ClockPanel"' in xaml
          and 'x:Name="FactsPanel"' in xaml
          and "DashboardColumn" not in xaml
          and "ApplyClockSide" in code
          and "ClockPanel.HorizontalAlignment =" in code
          and "isRtl ? HorizontalAlignment.Left : HorizontalAlignment.Right" in code
          and "FactsPanel.HorizontalAlignment =" in code
          and "isRtl ? HorizontalAlignment.Right : HorizontalAlignment.Left" in code
          and "DashboardColumn.HorizontalAlignment" not in code
          and "SetPreserveLtr(ClockPanel, true)" in code
          and "SetPreserveLtr(DashboardScroll, true)" in code
          and 'FlowDirection="LeftToRight"' in xaml
          and "ClockCaption" not in xaml and "ClockDate" not in xaml
          and "ClockCaption" not in code and "ClockDate" not in code
          and 'MaxWidth="680"' not in xaml)
    # Fact text 15px / category 14px, natural line height: the old
    # fixed LineHeight="21" collided Arabic lines (Man 2026-12-17).
    check("daily information font is large and readable",
          'Text="DAILY INSIGHTS" FontSize="16"' in xaml
          and 'Text="{Binding Display, Mode=OneWay}" FontSize="15"' in xaml
          and 'Text="{Binding Category}" FontSize="14"' in xaml
          and 'LineHeight="21"' not in xaml
          and 'FontSize="13"' in xaml)
    mwin = (ROOT / "app" / "Views" / "MWin.xaml").read_text(encoding="utf-8")
    mwin_code = (ROOT / "app" / "Views" / "MWin.xaml.cs").read_text(encoding="utf-8")
    ribbon_theme = (ROOT / "app" / "Themes" / "ShRibn.xaml").read_text(encoding="utf-8")
    def thickness_horizontal(text, style_key, prop):
        style = re.search(
            rf'x:Key="{style_key}".*?</Style>', text, re.S)
        if not style:
            return None
        match = re.search(
            rf'<Setter Property="{prop}" Value="([0-9.]+)(?:,([0-9.]+))?(?:,([0-9.]+),([0-9.]+))?"/>',
            style.group(0))
        if not match:
            return None
        values = [float(value) for value in match.groups() if value is not None]
        if len(values) == 1:
            return values[0] * 2
        if len(values) == 2:
            return values[0] * 2
        return values[0] + values[2]

    def menu_gap(text, style_key):
        parts = [thickness_horizontal(text, style_key, prop)
                 for prop in ("Padding", "Margin", "BorderThickness")]
        if any(part is None for part in parts):
            return None
        # Adjacent headers each contribute half of their total
        # horizontal padding/margin/border to the text-to-text gap,
        # so the computed gap is one header's full horizontal sum.
        # MinWidth is 0 and the template presenter margin is 0.
        return sum(parts)

    central_gap = menu_gap(ribbon_theme, "RibbonTabHeaderStyle")
    mwin_gap = menu_gap(mwin, "MWinTabHeaderStyle")
    check("menu text gap <= 9px with restored 13px menu font",
          central_gap is not None and central_gap <= 9
          and mwin_gap is not None and mwin_gap <= 9
          and 'x:Name="PART_OuterBorder"' in ribbon_theme
          and 'Padding="{TemplateBinding Padding}"' in ribbon_theme
          and '<ContentPresenter Margin="0"' in ribbon_theme
          and 'BasedOn="{StaticResource RibbonTabHeaderStyle}"' in mwin
          and mwin.count('StartupShellTitleFontSize') >= 3
          and 'FontSize="{DynamicResource StartupShellFontSize}"' not in mwin.split(
              'x:Key="RibbonTabTextTemplate"')[1].split('</DataTemplate>')[0]
          and '<Setter Property="MinWidth" Value="0"/>' in mwin
          and '<Setter Property="MinWidth" Value="0"/>' in ribbon_theme
          and mwin.count('<Setter Property="Padding" Value="0,2"/>') >= 1
          and ribbon_theme.count('<Setter Property="Padding" Value="0,2"/>') >= 1)
    # WPF rejects TemplateBinding inside a trigger Setter value at
    # dictionary load (2026-12-10 crash opening MWin after login,
    # Setter.Value line 54); trigger setters must bind through
    # RelativeSource TemplatedParent instead.
    check("no TemplateBinding inside setter values in ribbon theme",
          'Value="{TemplateBinding' not in ribbon_theme
          and ribbon_theme.count("RelativeSource={RelativeSource TemplatedParent}") >= 3)
    check("main window edges clean: only engraved line below ribbon",
          'x:Name="RibbonEngravedLine"' in mwin
          and 'BorderThickness="0" Margin="0" Padding="0"' in mwin
          and 'Width="1" Height="22"' not in mwin
          and ribbon_theme.count('<Setter Property="BorderThickness" Value="0"/>') >= 4)
    check("recycle bin defaults opposite language direction above status bar",
          "FloatingLeftV3" in mwin_code
          and "opposite the language direction like the" in mwin_code
          and "height - buttonHeight - 8" in mwin_code
          and "_recycleBinUserMoved" in mwin_code
          and "ArchiveBinFull.png" in mwin_code
          and "ArchiveBinEmpty.png" in mwin_code)
    check("each digit is two clipped halves of one full-height glyph",
          "CreateFlipDigit" in code and "CreateHalfText" in code
          and "DigitHeight / 2" in code and "ClipToBounds = true" in code
          and "new FlipDigit[4]" in code)
    check("daily information is plain text on language side, no cards/boxes",
          '<ItemsControl.ItemTemplate>' in xaml and
          '<StackPanel/></ItemsPanelTemplate></ItemsControl.ItemsPanel>' in xaml
          and "ModuleCardBackgroundBrush" not in xaml
          and xaml.index('x:Name="ClockPanel"') < xaml.index('x:Name="FactsList"'))
    check("daily insight settings expose ten category checkboxes",
          all(f'Fact{name}Check' in xaml for name in
              ("Finance", "Markets", "Standards", "Excel", "Reports", "Analysis", "Cost", "Inventory", "Audit", "Program"))
          and xaml.count('Checked="FactFilterChanged"') == 10)
    check("flip clock is a little smaller (42x66 digits, HH:MM + AM/PM)",
          "DigitWidth = 42" in code and "DigitHeight = 66" in code
          and "DigitFontSize = 50" in code and '"hhmm"' in code
          and '"tt"' in code and "HHmmss" not in code)
    check("daily information does not follow clock side, no fixed canvas or empty side panel",
          'MaxWidth="430"' in xaml and 'x:Name="FactsPanel"' in xaml
          and "DashboardColumn" not in xaml
          and "DashboardCanvas" not in xaml and "FutureLogoArea" not in xaml
          and "_fixedCanvasInitialized" not in code)
    check("flip clock uses shared theme tokens",
          all(token in code for token in ("ShellStatusBarBackgroundBrush", "ShellStatusBarForegroundBrush", "ShellContentBorderBrush")) and
          not re.search(r'#[0-9A-Fa-f]{6,8}\\b', xaml))
    check("old dashboard counters removed",
          all(old not in xaml for old in ("CustomersCount", "ProductsCount", "PendingCount")))

check("clock refreshes every second", "Interval = TimeSpan.FromSeconds(1)" in code)
check("clock digits use a clear two-stage split-flap flip",
      "SetDigit" in code and "ScaleTransform.ScaleYProperty" in code and
      "CubicEase" in code and "BackEase" in code and
      "UpperFlapText" in code and "LowerFlapText" in code and
      "AnimateClockDigit" not in code)
check("daily facts refresh at the date boundary", "_shownDate != DateTime.Today" in code)
check("ten insight categories persist per company/user",
      len(re.findall(r'Dashboard\.Fact\.\{key\}', code)) >= 1 and
      "WinPref.SaveValue" in code and "WinPref.LoadValue" in code)
check("insight cards are filtered and limited to three daily topics",
      "var selected = categories.Where(item => LoadFactFilter(item.Key, true)).ToArray();" in code and
      "var visibleCount = Math.Min(3, selected.Length);" in code and
      "selected[(startIndex + i) % selected.Length]" in code)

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
      "Do not copy proprietary third-party text or screenshots" in help_doc)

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

wizard = (ROOT / "app" / "Views" / "StpWiz.xaml").read_text(encoding="utf-8")
wizard_code = (ROOT / "app" / "Views" / "StpWiz.xaml.cs").read_text(encoding="utf-8")
check("company wizard display members, concise labels, compact fit",
      "public sealed record CurrencyOption" in wizard_code
      and "public sealed class CoaTemplateItem" in wizard_code
      and wizard_code.count("public override string ToString() => Display;") == 2
      and "FitWindowToPage" in wizard_code
      and 'IsReadOnly="False" MaxLength="120"' in wizard
      and "DefaultWarehouseName =" in wizard_code)
check("dashboard code contains no Arabic source text",
      not re.search(r"[\u0600-\u06FF]", code))

mwin_code = (ROOT / "app" / "Views" / "MWin.xaml.cs").read_text(encoding="utf-8")
check("opened ribbon menu does not cover clock, daily information unmoved",
      "Ribbon.IsDropDownOpenProperty" in mwin_code
      and "OnRibbonDropDownChanged" in mwin_code
      and "SetRibbonDropDownOffset" in code
      and "ClockPanel.RenderTransform" in code
      and "FactsPanel.RenderTransform" not in code)
localization = (ROOT / "app" / "SvcApp" / "Localization.cs").read_text(encoding="utf-8")
ar_catalog = (ROOT / "app" / "Resources" / "Lang" / "Ar.json").read_text(encoding="utf-8")
check("all numbers use Western digits 1234567890",
      "NativeDigits" in localization
      and "DigitShapes.None" in localization
      and "WesternDigits" in localization
      and not re.search(r"[\u0660-\u0669\u06f0-\u06f9]", ar_catalog)
      and '"hhmm", System.Globalization.CultureInfo.InvariantCulture' in code)
catwin = (ROOT / "app" / "Views" / "CatWin.xaml.cs").read_text(encoding="utf-8")
matdir = (ROOT / "app" / "Views" / "MtDrW.xaml.cs").read_text(encoding="utf-8")
check("category tree folders, materials under category, ascending",
      "\\U0001F4C2" in catwin
      and "\\U0001F4C1" in catwin
      and "LoadCategoryMaterials" in catwin
      and "CreateMaterialNode" in catwin
      and "TreeHierarchy.CodeComparer" in catwin
      and "TreeHierarchy.CodeComparer" in matdir
      and "ResolveCategoryCode(material.Category)" in matdir)

print(f"\nDashboard audit: {len(failures)} failure(s)")
sys.exit(1 if failures else 0)
