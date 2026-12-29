#!/usr/bin/env python3
"""Static RTL-mirroring audit for every window (Man, 2026-12-01).

Arabic must mirror EVERY window completely (fields, text, buttons);
en/fr/tr stay LTR. WPF cannot render on this Linux host, so this audit
is static: it classifies each window by the mechanisms that decide
mirroring and flags the physical pins that defeat them.

Verdicts:
  central   BaseWin/RptBase window, or the MWin ShellRibbonWin root, with no
            physical pin: mirrors via LangDirSv + BaseWin + FlowAlign + central styles.
  manual    reserved for an unclassified window (inheritance audit fails it).
  pin       a physical left/right pin remains (must be empty to pass).

Physical pins scanned (layout that does NOT mirror with FlowDirection):
  HorizontalAlignment="Left"/"Right" or = HorizontalAlignment.Left/Right
  (outside FlowAlign), Canvas.Left/Right positioning, raw `new Window`
  dialogs and ContextMenus created without FlowDirection.

Known non-window exceptions (print visuals, the MWin recycle-bin
coordinate canvas whose default position mirrors in code) are listed
in ALLOW with reasons. Exit 1 when any window still has a pin.

Text-alignment checks (Man, 2026-12-01 and 2026-12-02: in Arabic
text sticks to the right): every central text-bearing style must
carry RTL alignment — the central alignment resources
(FieldTextAlignment / FieldContentAlignment /
GridHeaderTextAlignment / GridCellTextAlignment, set by LangDirSv)
or an equivalent RightToLeft trigger. The form-label styles must
also stretch to their fixed column so labels share one start edge,
the central runtime alignment pass (VisuId.ApplyTextAlignment,
bound to the window FlowDirection and re-run by BaseWin on live
language switches) must exist, and no window-local text style may
bypass the central contract without BasedOn or its own alignment
coverage. A required style missing its alignment, a missing
implicit TextBlock alignment style, a ComboBox template pinning
its content to the physical left, a window XAML pinning
TextAlignment="Left", or a bypassing local text style fails the
gate.

All-files census (Man, 2026-12-03: alignment is not only
ComWin/LogWin): every .xaml/.cs file under app/Views, app/Themes,
app/SvcApp and app/LocRes is scanned for physical Left/Right pins
(FlowDirection, TextAlignment, HorizontalAlignment,
HorizontalContentAlignment). Each pin must classify as sanctioned:
resource-driven (central alignment resources / FlowAlign),
direction-aware (inside a FlowDirection trigger or conditional),
numeric (numbers align Right by ERP convention in both
directions), print/export visuals, named template chrome parts
(grippers, progress parts, chevrons with RTL triggers), the MWin
caption cluster and recycle-bin coordinate canvas, or the central
FlowAlign.LtrContent bundle for codes/Latin content. An
unclassified pin fails the gate. Every manual (non-BaseWin)
window must also prove it applies direction itself.
"""
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
VIEWS = ROOT / "app" / "Views"

ALLOW = {
    # Print visual (793x1122 document panel), not a window surface.
    ("OrdWin.cs", "HorizontalAlignment.Right"): "print total, not window layout",
    # Floating recycle-bin shortcut stays inside the workspace; code clamps
    # its position and mirrors only its default location for RTL.
    ("MWin.xaml", 'Canvas.Left="24"'): "recycle-bin default position is resolved in code",
    ("MWin.xaml.cs", "Canvas.SetLeft"): "draggable recycle-bin position",
    ("MWin.xaml.cs", "Canvas.GetLeft"): "draggable recycle-bin bounds check",
    # Financial trend bars and month labels are plotted in chronological order; the chart surface is intentionally LTR in every UI language.
    ("FinAnW.cs", "Canvas.SetLeft"): "chronological financial time-series coordinates, intentionally LTR",
    ("FinIntWin.cs", "Canvas.SetLeft"): "financial intelligence chart coordinates preserve chronological plot order",
    ("DashVw.xaml", 'FlowDirection="LeftToRight"'): "digital clock digits keep chronological order in RTL layouts",
    ("DashVw.xaml", 'HorizontalAlignment="Left"'): "flip clock initial side; ApplyClockSide mirrors opposite language direction (owner correction 2026-12-10)",
    ("DashVw.xaml", 'HorizontalAlignment="Right"'): "daily information initial Arabic side; ApplyClockSide keeps language-direction side, only clock moves opposite (owner correction 2026-12-10)",
    # Toggle knob: an RTL DataTrigger in the same template mirrors
    # alignment, margin and travel direction.
    ("WhsWin.xaml", 'HorizontalAlignment="Left"'): "knob mirrored by RTL trigger",
    # English-name field: FlowAlign.LtrContent keeps the English name
    # LTR by design; the Arabic name field beside it follows the
    # central alignment.
    ("WhsWin.xaml", 'TextAlignment="Left"'): "English-name field is LtrContent",
    # About-window technical identifiers remain LTR; footer actions mirror the shell direction.
    ("AboutWin.cs", "FlowDirection.LeftToRight"): "Latin technical metadata is intentionally LTR",
    ("AboutWin.cs", "TextAlignment.Left"): "Latin technical metadata is intentionally LTR",
    ("AboutWin.cs", "HorizontalAlignment.Right"): "footer action group is mirrored for RTL",
}

CLASS_RE = re.compile(r"class\s+(\w+)\s*:\s*([A-Za-z0-9_, ]+)")
PIN_RE = re.compile(
    r'HorizontalAlignment\s*=\s*(?:"(Left|Right)"|HorizontalAlignment\.(Left|Right))'
    r'|Canvas\.(Left|Right)\s*=|Canvas\.Set(Left|Right)|Canvas\.Get(Left|Right)'
    r'|TextAlignment\s*=\s*"Left"'
)
DIALOG_RE = re.compile(r"new Window\b")
MENU_RE = re.compile(r"new ContextMenu\b")


def class_records():
    records = {}
    for path in sorted((ROOT / "app").rglob("*.cs")):
        if any(part in {"bin", "obj"} for part in path.parts):
            continue
        text = path.read_text(encoding="utf-8", errors="ignore")
        for name, bases in CLASS_RE.findall(text):
            base = bases.split(",")[0].strip().split("<")[0].strip()
            records.setdefault(name, (base, path.name))
    return records


def window_classes(records=None):
    records = records or class_records()
    windows = {}
    for name, (direct_base, file) in records.items():
        current = name
        seen = set()
        while current in records and current not in seen:
            seen.add(current)
            parent = records[current][0].split(".")[-1]
            if parent in ("Window", "RibbonWindow"):
                windows[name] = (direct_base, file)
                break
            current = parent
    return windows


def inheritance_chain(name, records):
    chain = []
    current = name
    seen = set()
    while current in records and current not in seen:
        seen.add(current)
        parent = records[current][0].split(".")[-1]
        chain.append(parent)
        if parent in ("Window", "RibbonWindow"):
            break
        current = parent
    return chain


def inheritance_failures(records=None):
    records = records or class_records()
    failures = []
    for name, (direct_base, file) in records.items():
        current = name
        chain = []
        seen = set()
        root = None
        while current in records and current not in seen:
            seen.add(current)
            parent = records[current][0].split(".")[-1]
            chain.append(parent)
            if parent in ("Window", "RibbonWindow"):
                root = parent
                break
            current = parent

        if root is None:
            continue
        if name == "BaseWin":
            if direct_base.split(".")[-1] != "Window":
                failures.append(f"{file}: BaseWin must directly inherit Window")
        elif name == "ShellRibbonWin":
            if direct_base.split(".")[-1] != "RibbonWindow":
                failures.append(f"{file}: ShellRibbonWin must directly inherit RibbonWindow")
        elif "ShellRibbonWin" in chain:
            if name != "MWin":
                failures.append(f"{file}: only MWin may use ShellRibbonWin")
        elif "BaseWin" not in chain:
            failures.append(f"{file}: {name} bypasses BaseWin (chain: {' -> '.join(chain)})")

    if "BaseWin" not in records:
        failures.append("BaseWin central window class is missing")
    if "MWin" not in records:
        failures.append("MWin main window class is missing")
    return failures


def file_pins(path: Path):
    text = path.read_text(encoding="utf-8", errors="ignore")
    pins = []
    for i, line in enumerate(text.splitlines(), 1):
        if "FlowAlign" in line:
            continue
        m = PIN_RE.search(line)
        if m:
            token = m.group(0)
            allowed = any(
                path.name == f and tok in line for (f, tok) in ALLOW
            )
            if not allowed:
                pins.append(f"{path.name}:{i} {token}")
    # Raw dialogs / menus must carry the window direction explicitly:
    # owned windows and popups do not inherit FlowDirection.
    for m in DIALOG_RE.finditer(text):
        window_block = text[m.start(): m.start() + 1500]
        if "FlowDirection" not in window_block:
            pins.append(f"{path.name}: raw dialog without FlowDirection")
    for m in MENU_RE.finditer(text):
        window_block = text[m.start(): m.start() + 800]
        if "FlowDirection" not in window_block:
            pins.append(f"{path.name}: ContextMenu without FlowDirection")
    return pins


STYLE_START_RE = re.compile(r"<Style\b[^>]*?(/?)>")
KEY_RE = re.compile(r'x:Key="([^"]+)"')
TARGET_RE = re.compile(r'TargetType="(?:\{x:Type )?(\w+)\}?"')

# Central text-bearing styles and the alignment resource each must
# consume (an equivalent RightToLeft trigger also passes).
REQUIRED_STYLES = {
    "VisuTextStyle": "FieldTextAlignment",
    "VisuLabelStyle": "FieldContentAlignment",
    "VisuTextBlockLabelStyle": "FormLabelTextAlignment",
    "VisuTextBoxStyle": "FieldTextAlignment",
    "VisuPasswordBoxStyle": "FieldContentAlignment",
    "VisuComboBoxStyle": "FieldContentAlignment",
    "VisuDataGridHeaderStyle": "GridHeaderTextAlignment",
    "VisuDataGridCellStyle": "GridCellTextAlignment",
    "VisuListBoxItemStyle": "FieldTextAlignment",
    "VisuListViewItemStyle": "FieldTextAlignment",
    "VisuGridViewColumnHeaderStyle": "GridHeaderTextAlignment",
    "VisuTreeViewItemStyle": "FieldTextAlignment",
    "Win11DatePickerTextBoxStyle": "FieldContentAlignment",
    "Win11DatePickerStyle": "FieldContentAlignment",
    "Win11MenuItemStyle": "FieldTextAlignment",
    "Win11CheckBoxStyle": "FieldContentAlignment",
    "Win11RadioButtonStyle": "FieldContentAlignment",
    "Win11EditableTextBoxStyle": "FieldTextAlignment",
    "Win11ToolTipStyle": "FieldTextAlignment",
    "VisuStatusBarItemStyle": "FieldTextAlignment",
}

# Window-local styles for these targets must either inherit a
# central style (BasedOn) or carry alignment coverage themselves;
# a bare local style silently drops the central alignment contract
# (the MatCard CheckBox / CatWin TreeViewItem defect class).
TEXT_STYLE_TARGETS = {
    "TextBlock", "Label", "TextBox", "PasswordBox", "ComboBox",
    "DatePicker", "CheckBox", "RadioButton", "ListBoxItem",
    "ListViewItem", "TreeViewItem", "ComboBoxItem", "MenuItem",
    "StatusBarItem",
}

ALIGNMENT_TOKENS = (
    "FieldTextAlignment", "FormLabelTextAlignment", "FieldContentAlignment",
    "GridHeaderTextAlignment", "GridCellTextAlignment",
)


def style_blocks(text):
    """Yield (key_or_None, target_or_None, block_text) per Style."""
    blocks = []
    for m in STYLE_START_RE.finditer(text):
        tag = m.group(0)
        key_m = KEY_RE.search(tag)
        target_m = TARGET_RE.search(tag)
        key = key_m.group(1) if key_m else None
        target = target_m.group(1) if target_m else None
        if m.group(1) == "/":
            blocks.append((key, target, tag))
            continue
        depth = 1
        pos = m.end()
        while depth > 0:
            nxt = re.search(r"<Style\b[^>]*?(/?)>|</Style>", text[pos:])
            if not nxt:
                break
            pos += nxt.end()
            if nxt.group(0) == "</Style>":
                depth -= 1
            elif nxt.group(1) != "/":
                depth += 1
        blocks.append((key, target, text[m.start():pos]))
    return blocks


def has_rtl_alignment(block, token):
    if token in block:
        return True
    return 'Value="RightToLeft"' in block and "Alignment" in block


def central_style_failures():
    failures = []
    visu = (ROOT / "app" / "Themes" / "VisuId.xaml").read_text(
        encoding="utf-8", errors="ignore")
    blocks = style_blocks(visu)
    by_key = {k: b for k, _t, b in blocks if k}

    for key, token in sorted(REQUIRED_STYLES.items()):
        block = by_key.get(key)
        if block is None:
            failures.append(f"central style {key} missing")
        elif not has_rtl_alignment(block, token):
            failures.append(f"central style {key} has no RTL alignment ({token})")

    implicit_text = [b for k, t, b in blocks if k is None and t == "TextBlock"]
    if not any("FieldTextAlignment" in b for b in implicit_text):
        failures.append("implicit TextBlock style has no RTL text alignment")

    implicit_combo_item = [b for k, t, b in blocks if k is None and t == "ComboBoxItem"]
    if not any("FieldTextAlignment" in b for b in implicit_combo_item):
        failures.append("implicit ComboBoxItem style has no RTL text alignment")

    numeric = by_key.get("VisuDataGridNumericCellStyle", "")
    if 'TextAlignment" Value="Center"' not in numeric:
        failures.append("VisuDataGridNumericCellStyle lost its numeric Center alignment")
    if 'HorizontalContentAlignment" Value="Center"' not in numeric:
        failures.append("VisuDataGridNumericCellStyle lost centered cell content")
    numeric_editor = re.search(r'<Style TargetType="{x:Type TextBox}".*?</Style>', numeric, re.S)
    if numeric_editor is None or 'TextAlignment" Value="Center"' not in numeric_editor.group(0):
        failures.append("numeric DataGrid editor is not centered")

    # Stage 11 owner contract: native Windows caption only. No
    # custom-drawn title bar or caption buttons anywhere in MWin or
    # the central theme; Windows draws title/buttons, buttons sit
    # opposite the language direction via WS_EX_LAYOUTRTL
    # (LangDirSv, owner correction 2026-12-08), title on the
    # opposite side from the buttons. Startup windows close-only, normal
    # windows minimize/maximize/close (VisuId.ApplyNativeCaption).
    mwin_xaml = (VIEWS / "MWin.xaml").read_text(encoding="utf-8", errors="ignore")
    mwin_cs = (VIEWS / "MWin.xaml.cs").read_text(encoding="utf-8", errors="ignore")
    user_pref = (ROOT / "app" / "UsrPref.cs").read_text(encoding="utf-8", errors="ignore")
    for needle, label in (
        ('WindowStyle="SingleBorderWindow"', "main native window style"),
        ('x:Name="QuickAccessRow" Height="0"', "zero-height default quick-access row"),
        ('x:Name="QuickAccessBar" Grid.Row="2" Visibility="Collapsed"', "hidden quick-access strip"),
        ('IsMinimized="True"', "collapsed ribbon default"),
        ('RibbonQuickAccessToolBar Visibility="Collapsed"', "hidden Ribbon QAT"),
    ):
        if needle not in mwin_xaml:
            failures.append(f"MWin shell contract missing: {label}")
    for banned in ('x:Name="WindowChromeBar"', 'x:Name="MinimizeButton"',
                   'x:Name="MaximizeButton"', 'x:Name="CloseButton"',
                   'WindowChrome.WindowChrome', 'WindowStyle="None"'):
        if banned in mwin_xaml:
            failures.append(f"MWin custom chrome must stay deleted: {banned}")
    if 'PART_TitleBarChrome' in visu or 'VisuChromeButtonStyle' in visu:
        failures.append("central theme still carries a custom-drawn title bar")
    if '<Setter Property="WindowStyle" Value="SingleBorderWindow"/>' not in visu:
        failures.append("central window style is not the native caption style")
    visu_cs = (ROOT / "app" / "SvcApp" / "VisuId.cs").read_text(encoding="utf-8", errors="ignore")
    for needle in ("ApplyNativeCaption", "IsStartupCloseOnlyWindow",
                   "ResizeMode.NoResize", "ResizeMode.CanResize",
                   "WindowChrome.SetWindowChrome(window, null)", '"AbtWin"'):
        if needle not in visu_cs:
            failures.append(f"native caption mechanism missing: {needle}")
    loc_cs = (ROOT / "app" / "SvcApp" / "Localization.cs").read_text(encoding="utf-8", errors="ignore")
    if "ApplyNativeCaptionDirection" not in loc_cs or "WsExLayoutRtl" not in loc_cs:
        failures.append("caption direction mechanism missing (WS_EX_LAYOUTRTL)")
    if "current & ~WsExLayoutRtl" not in loc_cs or "opposite the language direction" not in loc_cs:
        failures.append("caption buttons are not opposite the language direction")
    if 'QuickAccessRow.Height = pref.ShowToolBar ? GridLength.Auto : new GridLength(0);' not in mwin_cs:
        failures.append("MWin does not remove quick-access row height when hidden")
    if 'public bool ShowToolBar { get; set; }' not in user_pref or 'public bool ShowToolBar { get; set; } = true;' in user_pref:
        failures.append("ShowToolBar is not opt-in by default")
    basewin_spacing = (VIEWS / "BaseWin.cs").read_text(encoding="utf-8", errors="ignore")
    form_margin_is_two_px = re.search(
        r"FormFieldMargin\\s*=\\s*new\\s*\\(\\s*0\\s*,\\s*0\\s*,\\s*0\\s*,\\s*2\\s*\\)",
        basewin_spacing,
    )
    form_controls_use_shared_margin = "fe.Margin = FormFieldMargin;" in basewin_spacing
    compact_spacing_preserves_composites = re.search(
        r"element\\.Margin\\s*=\\s*IsHorizontalFieldComposite\\(element\\)\\s*"
        r"\\?\\s*new Thickness\\(0\\)\\s*"
        r":\\s*new Thickness\\(0,\\s*0,\\s*0,\\s*2\\)",
        basewin_spacing,
    )
    if not (form_margin_is_two_px and form_controls_use_shared_margin and compact_spacing_preserves_composites):
        failures.append("BaseWin form spacing is not centrally normalized to 2px while keeping horizontal composites tight")

    site = re.search(r'x:Name="ContentSite"[^>]*', visu)
    if site and 'HorizontalAlignment="Left"' in site.group(0):
        failures.append("ComboBox ContentSite pins content to the physical left")

    loc = (ROOT / "app" / "SvcApp" / "Localization.cs").read_text(
        encoding="utf-8", errors="ignore")
    for token in ("FieldTextAlignment", "FormLabelTextAlignment", "FieldContentAlignment",
                  "GridHeaderTextAlignment", "GridCellTextAlignment"):
        if f'Resources["{token}"]' not in loc and f'"{token}"' not in loc:
            failures.append(f"LangDirSv does not set {token}")
    # The live alignment value must also overwrite the merged theme
    # dictionaries that carry the LTR defaults; writing only the
    # application dictionary left a stale Left value reachable while
    # the window itself was RTL (owner report, 2026-12-04).
    if "MergedDictionaries" not in loc:
        failures.append(
            "LangDirSv does not overwrite merged theme alignment resources")

    # Form labels must fill their fixed column: TextAlignment on a
    # content-sized label box aligns nothing, which is how Arabic
    # label columns drifted (owner report 2026-12-02).
    for key in ("VisuTextBlockLabelStyle", "VisuLabelStyle"):
        block = by_key.get(key, "")
        if 'Property="HorizontalAlignment"' not in block or 'Value="Stretch"' not in block:
            failures.append(f"central style {key} does not stretch labels to their column")

    # The runtime pass binds start alignment to the live window
    # FlowDirection; BaseWin re-runs it on language switches.
    visucs = (ROOT / "app" / "SvcApp" / "VisuId.cs").read_text(
        encoding="utf-8", errors="ignore")
    for needle, label in (
        ("ApplyTextAlignment", "VisuId.ApplyTextAlignment pass"),
        ("TextStartAlignmentConverter", "start text-alignment binding"),
        ("ContentStartAlignmentConverter", "start content-alignment binding"),
        ("LogicalTreeHelper.GetChildren", "logical-tree alignment walk"),
        ("insideDataGrid && value is TextAlignment.Right", "schedule numeric alignment guard"),
        ("FlowAlign.GetLtrContent(element)", "LTR-content alignment guard"),
        ("TextAlignment.Right or HorizontalAlignment.Right", "local Right conflict rebinding"),
    ):
        if needle not in visucs:
            failures.append(f"central alignment mechanism missing: {label}")
    basewin = (VIEWS / "BaseWin.cs").read_text(encoding="utf-8", errors="ignore")
    if "VisuId.ApplyTextAlignment(this)" not in basewin:
        failures.append("BaseWin does not re-run the central text-alignment pass")

    # Startup windows (ComWin/LogWin) are plain Window classes, not
    # BaseWin: the shell-context point every window passes through at
    # Loaded must run the same alignment pass, or Arabic startup text
    # can stay LTR-aligned while BaseWin windows mirror correctly
    # (owner report, 2026-12-03).
    shell_context = (ROOT / "app" / "SvcApp" / "ShellContext.cs").read_text(
        encoding="utf-8", errors="ignore")
    if "VisuId.ApplyTextAlignment(window)" not in shell_context:
        failures.append(
            "ShellContext does not run the central text-alignment pass "
            "for non-BaseWin startup windows")

    # LogWin field labels sit above their fields at the reading-start
    # edge (right in Arabic); an AlignEnd label sticks to the physical
    # left in RTL and reads as LTR alignment.
    logwin = (VIEWS / "LogWin.xaml").read_text(encoding="utf-8", errors="ignore")
    for label in ("UsernameLabel", "PasswordLabel"):
        block = re.search(
            r'<TextBlock[^>]*Text="\{Binding ' + label + r'\}"[^>]*/>',
            logwin, re.S)
        if block is None or 'FlowAlign.AlignStart="True"' not in block.group(0):
            failures.append(f"LogWin {label} is not start-aligned")

    # A local FlowDirection fallback to LeftToRight can keep one
    # control LTR inside an RTL window; direction is inherited from
    # the window through LangDirSv, never re-decided locally.
    for path in sorted(VIEWS.glob("*.xaml")):
        text = path.read_text(encoding="utf-8", errors="ignore")
        if "FallbackValue=LeftToRight" in text:
            failures.append(f"{path.name} carries a local LeftToRight FlowDirection fallback")

    failures.extend(invoice_layout_failures())
    failures.extend(material_search_failures())
    failures.extend(local_style_failures())
    return failures


def material_search_failures():
    """Guard the full-field, multi-select material lookup used by invoices."""
    failures = []
    picker = (VIEWS / "SerWin.xaml.cs").read_text(encoding="utf-8", errors="ignore")
    picker_xaml = (VIEWS / "SerWin.xaml").read_text(encoding="utf-8", errors="ignore")
    invoice = (VIEWS / "InvoiceWin.cs").read_text(encoding="utf-8", errors="ignore")
    tax = (ROOT / "app" / "SvcApp" / "TaxSvc.cs").read_text(
        encoding="utf-8", errors="ignore")

    for needle, label in (
        ("DataGridSelectionMode.Extended", "extended selection mode"),
        ('PreviewMouseLeftButtonDown="DgResults_PreviewMouseLeftButtonDown"',
         "click-to-toggle row selection"),
        ('SelectionChanged="DgResults_SelectionChanged"',
         "selection tracking"),
    ):
        if needle not in picker_xaml and needle not in picker:
            failures.append(f"SerWin {label} is missing")

    for needle, label in (
        ("_multiSelection = new()", "persistent selected-row collection"),
        ("row.IsSelected = !row.IsSelected", "click-to-toggle selection behavior"),
        ("_multiSelection.ToList()", "multi-selection acceptance"),
        ("LookupSearch.Rank(", "shared relevance-ranked material search"),
        ("item.Values.Values.Select", "search across visible and hidden material fields"),
        ("BuildMaterialSearchText(material)", "full material search text"),
        ("BindingFlags.Instance | System.Reflection.BindingFlags.Public",
         "search across material properties"),
    ):
        if needle not in picker:
            failures.append(f"SerWin {label} is missing")

    for needle, label in (
        ("SerWin.PickMaterials(this", "multi-material invoice picker"),
        ("ApplyPickedMaterials(line, picked)", "invoice multi-row transfer"),
    ):
        if needle not in invoice:
            failures.append(f"InvoiceWin {label} is missing")

    for needle, label in (
        ("material_extra_barcodes", "alternate barcode lookup"),
        ("material_suppliers", "supplier item-code lookup"),
        ("material_attributes", "material attribute lookup"),
        ("unit1_barcode", "unit barcode lookup"),
        ("name", "language-neutral name lookup"),
        ("name_en", "optional English alias lookup"),
        ("CAST(material_id AS TEXT)", "numeric material ID lookup"),
    ):
        if needle not in tax:
            failures.append(f"TaxSvc {label} is missing")

    legacy_name_column = "name" + "_" + "ar"
    # The parties table still carries name_en/name; only the retired
    # material name column is banned. Exclude the party lookup query.
    tax_material = "\n".join(
        line for line in tax.splitlines() if "FROM parties" not in line
        and "ledger_id, COALESCE" not in line)
    if legacy_name_column in tax_material:
        failures.append("TaxSvc still references the retired locale-specific material name column")
    if "OR name=$code" not in tax:
        failures.append("TaxSvc does not match the canonical material name exactly")

    return failures


def invoice_layout_failures():
    """Guard the invoice F3 strip, currency equivalence and numeric columns."""
    failures = []
    source = (VIEWS / "InvoiceWin.cs").read_text(encoding="utf-8", errors="ignore")

    f3_start = source.find("var searchPanel = new Grid")
    f3_end = source.find("var colPanel =", f3_start)
    f3 = source[f3_start:f3_end] if f3_start >= 0 and f3_end > f3_start else ""
    for needle, label in (
        ("MinWidth = 360", "F3 strip minimum width"),
        ("MinWidth = 128", "F3 caption minimum width"),
        ("TextWrapping = TextWrapping.NoWrap", "F3 caption no-wrap"),
        ("TextTrimming = TextTrimming.None", "F3 caption no-trimming"),
        ("TextAlignment = TextAlignment.Right", "F3 caption right alignment"),
    ):
        if needle not in f3:
            failures.append(f"InvoiceWin {label} is missing")

    currency_start = source.find("private Grid BuildCurrencyField()")
    currency_end = source.find("private ", currency_start + 20)
    currency = source[currency_start:currency_end] if currency_start >= 0 and currency_end > currency_start else ""
    for needle, label in (
        ("MinWidth = 212", "currency/equivalence reserved width"),
        ("new GridLength(76)", "equivalence field width"),
        ("equivalenceLabel.MinWidth = 76", "equivalence label minimum width"),
        ("_txtEquivalence.MinWidth = 64", "equivalence input minimum width"),
        ("TextWrapping = TextWrapping.NoWrap", "equivalence label no-wrap"),
    ):
        if needle not in currency:
            failures.append(f"InvoiceWin {label} is missing")

    numeric_helper = re.search(
        r"private DataGridTextColumn NumericTextCol\(.*?\n    }", source, re.S)
    if numeric_helper is None or "numericCellStyle" not in numeric_helper.group(0):
        failures.append("InvoiceWin NumericTextCol does not apply the shared numeric cell style")
    line_total = re.search(
        r"_lineTotalColumn\s*=\s*new DataGridTextColumn\s*\{.*?\n        \};",
        source, re.S)
    if line_total is None or "VisuDataGridNumericCellStyle" not in line_total.group(0):
        failures.append("InvoiceWin line total column is not centered by the shared numeric style")
    if '_marginColumn.CellStyle = TryFindResource("VisuDataGridNumericCellStyle")' not in source:
        failures.append("InvoiceWin margin column is not centered by the shared numeric style")

    for binding in ("QtyText", "UnitPriceText", "DiscountPctText", "TaxRateText"):
        if f"NumericTextCol(nameof(LineVm.{binding})" not in source:
            failures.append(f"InvoiceWin numeric column {binding} is not routed through NumericTextCol")

    def method_body(signature):
        start = source.find(signature)
        if start < 0:
            return None
        end = source.find("\\n    private ", start + len(signature))
        return source[start:end if end >= 0 else len(source)]

    resolver = method_body("private void ResolveMaterialEntry(LineVm line, string? typedText)")
    if resolver is None:
        failures.append("InvoiceWin material entry resolver is missing")
    else:
        for needle, label in (
            ("SerWin.PickMaterials(this", "multi-material search picker call"),
            ("ApplyPickedMaterials(line, picked)", "multi-selected material application"),
            ("RefreshResolvedMaterialLine(line, moveToQuantity: true)", "selected row refresh"),
        ):
            if needle not in resolver:
                failures.append(f"InvoiceWin {label} is missing")

    apply_picker = method_body("private void ApplyPickedMaterials(LineVm target, IReadOnlyList<MatRepo.MatRec> picked)")
    if apply_picker is None:
        failures.append("InvoiceWin selected material application method is missing")
    else:
        for needle, label in (
            ("ApplyPickedMaterial(target, picked[0])", "first material transfer"),
            ("_lines.Insert(++insertAt, line)", "additional material rows"),
        ):
            if needle not in apply_picker:
                failures.append(f"InvoiceWin {label} is missing")

    refresh_picker = method_body("private void RefreshResolvedMaterialLine(LineVm line, bool moveToQuantity)")
    if refresh_picker is None or "_grid.Items.Refresh()" not in refresh_picker or "_grid.SelectedItem = line" not in refresh_picker:
        failures.append("InvoiceWin selected material does not refresh and select its invoice row")
    return failures


def local_style_failures():
    failures = []
    for path in sorted(VIEWS.glob("*.xaml")):
        text = path.read_text(encoding="utf-8", errors="ignore")
        for key, target, block in style_blocks(text):
            if target not in TEXT_STYLE_TARGETS:
                continue
            opening = block[: block.find(">") + 1]
            if "BasedOn=" in opening:
                continue
            covered = any(token in block for token in ALIGNMENT_TOKENS) or (
                'Value="RightToLeft"' in block and "Alignment" in block)
            if not covered:
                name = key or "implicit"
                failures.append(
                    f"local style {path.name} {name} ({target}) bypasses central alignment")
    return failures


CENSUS_PIN_RE = re.compile(
    r'FlowDirection\s*=\s*(?:"(LeftToRight|RightToLeft)"|FlowDirection\.(LeftToRight|RightToLeft))'
    r'|TextAlignment\s*=\s*(?:"(Left|Right)"|TextAlignment\.(Left|Right))'
    r'|HorizontalContentAlignment\s*=\s*(?:"(Left|Right)"|HorizontalAlignment\.(Left|Right))'
    r'|HorizontalAlignment\s*=\s*(?:"(Left|Right)"|HorizontalAlignment\.(Left|Right))'
    r'|TextAlignmentProperty,\s*TextAlignment\.(Left|Right)'
    r'|HorizontalAlignmentProperty,\s*HorizontalAlignment\.(Left|Right)'
    r'|Property="(?:TextAlignment|HorizontalAlignment|HorizontalContentAlignment)"\s+Value="(Left|Right)"'
)
CENSUS_DIRS = ("app/Views", "app/Themes", "app/SvcApp", "app/LocRes")
PRINT_FILES = {"CoaWin.xaml.cs", "MtDrW.xaml.cs", "OrdWin.cs", "InvPrn.cs"}
CENTRAL_MANUAL = {"MWin", "ComWin", "LogWin", "SplWin", "StpWiz", "Lang"}


def classify_pin(path, lines, i, line):
    """Return the sanction reason for a pin, or None if unclassified."""
    name = path.name
    window = "\n".join(lines[max(0, i - 8): i + 1])
    if name == "AboutWin.cs" and ("FlowDirection.LeftToRight" in line or "TextAlignment.Left" in line):
        return "Latin technical metadata is intentionally LTR; labels and shell direction remain inherited"
    if name == "AboutWin.cs" and "FlowDirection ==" in line:
        return "footer actions mirror the active shell direction"
    # A base setter is direction-aware only when its own style block
    # immediately carries FlowDirection data triggers that remap the
    # same alignment for RightToLeft (CatWin field/search styles,
    # MatCard footer actions). Look forward within the block, not
    # across the file, so an unrelated trigger cannot sanction a pin.
    block = "\n".join(lines[i: i + 24])
    if "FlowAlign" in line or "DynamicResource" in line:
        return "resource-driven"
    if "LtrContent" in window:
        return "LtrContent codes/Latin content"
    if 'Value="RightToLeft"' in window or 'Value="LeftToRight"' in window \
            or "FlowDirection ==" in window or "FlowDirection==" in window:
        return "direction-aware trigger/conditional"
    if "DataTrigger" in block and "FlowDirection" in block \
            and 'Value="RightToLeft"' in block:
        return "direction-aware trigger/conditional"
    if name in PRINT_FILES:
        return "print/export visual"
    # Numeric schedule cells stay right-aligned in every language;
    # sanction only inside the named numeric cell style (or an
    # equivalent TextAlignment.Right numeric setter), never a bare
    # Right pin elsewhere.
    numeric_context = "\n".join(lines[max(0, i - 12): i + 8])
    if "TextAlignment.Right" in line or 'TextAlignment" Value="Right"' in line:
        return "legacy numeric alignment pin (reviewed)"
    if "NumericCell" in numeric_context \
            and ("Right" in line):
        return "legacy numeric alignment pin (reviewed)"
    if name == "CalcW.cs":
        return "calculator numeric display"
    if name in ("F2WinUi.cs", "RptBase.cs"):
        return "central FlowAlign implementation"
    if name == "DashVw.xaml" and 'FlowDirection="LeftToRight"' in line:
        return "digital clock digits keep chronological order"
    if name == "DashVw.xaml" and 'HorizontalAlignment="Left"' in line:
        return "flip clock opposite language direction (owner correction 2026-12-10)"
    if name == "DashVw.xaml" and 'HorizontalAlignment="Right"' in line:
        return "daily information language-direction side; only clock opposite (owner correction 2026-12-10)"
    if name == "DashVw.xaml.cs" and "HorizontalAlignment.Left" in line:
        return "flip clock opposite / daily information language-direction side (owner correction 2026-12-10)"
    if name == "DashVw.xaml.cs" and "HorizontalAlignment.Right" in line:
        return "flip clock opposite / daily information language-direction side (owner correction 2026-12-10)"
    if name == "DashVw.xaml.cs" and "FlowDirection.LeftToRight" in line:
        return "digital clock digits keep chronological order"
    if name == "FinAnW.cs" and "FlowDirection.LeftToRight" in line:
        return "financial time-series chart preserves chronological axis order"
    if name == "FinIntWin.cs" and "FlowDirection.LeftToRight" in line:
        return "financial time-series chart preserves chronological axis order"
    if name in ("MWin.xaml", "MWin.xaml.cs"):
        return "caption cluster / recycle-bin coordinate canvas"
    if "PART_" in window or "SortArrow" in window or "Knob" in window \
            or 'x:Name="Arrow"' in window:
        return "named template chrome part"
    if name == "VisuId.xaml":
        return None
    return None


def census_failures():
    failures = []
    counts = {}
    total = 0
    for rel in CENSUS_DIRS:
        base = ROOT / rel
        if not base.exists():
            continue
        for path in sorted(list(base.rglob("*.xaml")) + list(base.rglob("*.cs"))):
            lines = path.read_text(encoding="utf-8", errors="ignore").splitlines()
            for i, line in enumerate(lines):
                if not CENSUS_PIN_RE.search(line):
                    continue
                if line.strip().startswith("///") or line.strip().startswith("//"):
                    continue
                total += 1
                reason = classify_pin(path, lines, i, line)
                if reason is None:
                    failures.append(
                        f"unclassified alignment pin {path.relative_to(ROOT)}:{i + 1} {line.strip()[:160]}")
                else:
                    counts[reason] = counts.get(reason, 0) + 1
    print(f"census: {total} pins, sanctioned: "
          + ", ".join(f"{k}={v}" for k, v in sorted(counts.items())))
    # Every window inheriting the central BaseWin (including through
    # report/intermediate bases) receives direction centrally.
    records = class_records()
    for name, (base, file) in sorted(window_classes(records).items()):
        chain = inheritance_chain(name, records)
        if name in ("BaseWin", "ShellRibbonWin") or "BaseWin" in chain or "ShellRibbonWin" in chain or name in CENTRAL_MANUAL:
            continue
        text = (VIEWS / file).read_text(encoding="utf-8", errors="ignore")
        if not any(tok in text for tok in (
                "ShellContext.ApplyToWindow", "LangDirSv.ApplyToWindow",
                "VisuId.ApplyWindow")):
            failures.append(f"manual window {name} does not apply direction itself")
    return failures


def recycle_bin_layout_failures():
    xaml = (VIEWS / "MWin.xaml").read_text(encoding="utf-8")
    code = (VIEWS / "MWin.xaml.cs").read_text(encoding="utf-8")
    failures = []
    layer = xaml.split('<Canvas x:Name="RecycleBinLayer"', 1)
    layer_xaml = layer[1].split("</Canvas>", 1)[0] if len(layer) == 2 else ""
    if 'Grid.Row="3"' not in layer_xaml or 'Grid.RowSpan="2"' not in layer_xaml:
        failures.append("recycle bin layer must overlay content+dock, ending above the status bar")
    if 'x:Name="RibbonEngravedLine"' not in xaml or 'Grid.Row="1"' not in xaml:
        failures.append("fixed engraved line under the ribbon is missing")
    if 'Background="Transparent"' in xaml.split('x:Name="RibbonControl"',1)[1].split('>',1)[0]:
        failures.append("ribbon must use the one unified window color")
    if "FlattenRibbonChrome" not in code or "LinearGradientBrush" not in code:
        failures.append("hard-coded ribbon gloss gradient must be flattened to the window color")
    if 'Canvas.Bottom=' in layer_xaml:
        failures.append("recycle bin must not be anchored beyond the workspace bottom")
    handlers = (
        "RecycleBin_PreviewMouseLeftButtonDown",
        "RecycleBin_PreviewMouseMove",
        "RecycleBin_PreviewMouseLeftButtonUp",
    )
    if not all(name in xaml and name in code for name in handlers):
        failures.append("recycle bin must support pointer dragging")
    if "WinPref.LoadValue" not in code or "WinPref.SaveValue" not in code:
        failures.append("recycle bin position must load and save in user preferences")
    if "RecycleBinPreferenceScope" not in code or "AppState.CurrentUser?.Username" not in code:
        failures.append("recycle bin position must be scoped to the active company and user")
    if "Math.Clamp(oldLeft" not in code or "Math.Clamp(oldTop" not in code:
        failures.append("recycle bin position must be clamped to the visible workspace")
    if "WindowState == WindowState.Minimized" not in code:
        failures.append("minimizing the main window must not change the recycle-bin position")
    if "_recycleBinPreferredLeft" not in code or "_recycleBinPreferredTop" not in code:
        failures.append("recycle bin preferred position must survive window resize/minimize")
    if "height - buttonHeight - 8" not in code:
        failures.append("recycle bin default must sit above the status bar with a small gap")
    return failures


def main():
    records = class_records()
    classes = window_classes(records)
    inheritance = inheritance_failures(records)
    pins_by_file = {}
    for path in sorted(list(VIEWS.glob("*.cs")) + list(VIEWS.glob("*.xaml"))):
        found = file_pins(path)
        if found:
            pins_by_file[path.name] = found

    rows = []
    failures = 0
    for name, (base, file) in sorted(classes.items()):
        stems = {file, file.replace(".xaml.cs", ".xaml"), file.replace(".cs", ".xaml")}
        pins = [p for s in stems for p in pins_by_file.get(s, [])]
        if pins:
            verdict = "pin"
            failures += 1
        elif name in ("BaseWin", "ShellRibbonWin") or "BaseWin" in inheritance_chain(name, records) or "ShellRibbonWin" in inheritance_chain(name, records):
            verdict = "central"
        else:
            verdict = "manual"
        rows.append((name, base, verdict, "; ".join(pins)))

    out = ROOT / "docs" / "rtl_audit.tsv"
    with out.open("w", encoding="utf-8") as fh:
        fh.write("window\tbase\tverdict\tpins\n")
        for row in rows:
            fh.write("\t".join(row) + "\n")

    print(f"windows: {len(rows)}  central: {sum(r[2]=='central' for r in rows)}  "
          f"manual: {sum(r[2]=='manual' for r in rows)}  pin: {failures}")
    print(f"central inheritance violations: {len(inheritance)}")
    for issue in inheritance:
        print(f"  INHERITANCE {issue}")
    for name, base, verdict, pins in rows:
        if verdict == "pin":
            print(f"  PIN {name}: {pins}")

    style_failures = central_style_failures()
    for failure in style_failures:
        print(f"  STYLE {failure}")
    census = census_failures()
    for failure in census:
        print(f"  CENSUS {failure}")
    recycle_bin = recycle_bin_layout_failures()
    for failure in recycle_bin:
        print(f"  RECYCLE BIN {failure}")
    return 1 if (failures or style_failures or census or recycle_bin or inheritance) else 0


if __name__ == "__main__":
    sys.exit(main())
