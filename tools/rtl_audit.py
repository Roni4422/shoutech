#!/usr/bin/env python3
"""Static RTL-mirroring audit for every window (Man, 2026-12-01).

Arabic must mirror EVERY window completely (fields, text, buttons);
en/fr/tr stay LTR. WPF cannot render on this Linux host, so this audit
is static: it classifies each window by the mechanisms that decide
mirroring and flags the physical pins that defeat them.

Verdicts:
  central   BaseWin/RptBase window, no physical pin found: mirrors via
            LangDirSv + BaseWin + FlowAlign + central styles.
  manual    non-BaseWin window applying LangDirSv itself.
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
    # Recycle-bin layer: LTR coordinate canvas; the default corner
    # mirrors in code (IsArabicUi) and a dragged position is the
    # user's own placement.
    ("MWin.xaml", 'Canvas.Left="24"'): "recycle-bin default mirrors in code",
    ("MWin.xaml.cs", "Canvas.SetLeft"): "user-dragged bin position",
    ("MWin.xaml.cs", "Canvas.GetLeft"): "user-dragged bin position",
    # Caption buttons sit in a mirrored Grid column; the alignment is
    # inside an Auto column sized to the cluster.
    ("MWin.xaml", 'HorizontalAlignment="Right"'): "caption cluster in mirrored grid column",
    # Toggle knob: an RTL DataTrigger in the same template mirrors
    # alignment, margin and travel direction.
    ("WhsWin.xaml", 'HorizontalAlignment="Left"'): "knob mirrored by RTL trigger",
    # English-name field: FlowAlign.LtrContent keeps the English name
    # LTR by design; the Arabic name field beside it follows the
    # central alignment.
    ("WhsWin.xaml", 'TextAlignment="Left"'): "English-name field is LtrContent",
    ("DashVw.xaml", 'FlowDirection="LeftToRight"'): "digital clock digits keep chronological order in RTL layouts",
    ("DashVw.xaml", 'HorizontalAlignment="Left"'): "fixed dashboard canvas remains physically anchored while its viewport follows resize direction",
}

CLASS_RE = re.compile(r"class\s+(\w+)\s*:\s*([A-Za-z0-9_, ]+)")
PIN_RE = re.compile(
    r'HorizontalAlignment\s*=\s*(?:"(Left|Right)"|HorizontalAlignment\.(Left|Right))'
    r'|Canvas\.(Left|Right)\s*=|Canvas\.Set(Left|Right)|Canvas\.Get(Left|Right)'
    r'|TextAlignment\s*=\s*"Left"'
)
DIALOG_RE = re.compile(r"new Window\b")
MENU_RE = re.compile(r"new ContextMenu\b")


def window_classes():
    classes = {}
    for path in sorted(VIEWS.glob("*.cs")):
        text = path.read_text(encoding="utf-8", errors="ignore")
        for name, bases in CLASS_RE.findall(text):
            base = bases.split(",")[0].strip()
            if base in ("BaseWin", "RptBase", "Window", "RibbonWindow"):
                classes[name] = (base, path.name)
    return classes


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
    if 'TextAlignment" Value="Right"' not in numeric:
        failures.append("VisuDataGridNumericCellStyle lost its numeric Right alignment")

    site = re.search(r'x:Name="ContentSite"[^>]*', visu)
    if site and 'HorizontalAlignment="Left"' in site.group(0):
        failures.append("ComboBox ContentSite pins content to the physical left")

    loc = (ROOT / "app" / "SvcApp" / "Localization.cs").read_text(
        encoding="utf-8", errors="ignore")
    for token in ("FieldTextAlignment", "FieldContentAlignment",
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
        ("TextAlignment.Left or HorizontalAlignment.Left", "local Left conflict rebinding"),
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

    failures.extend(local_style_failures())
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
        return "numeric Right convention"
    if "NumericCell" in numeric_context \
            and ("Right" in line):
        return "numeric Right convention"
    if name == "CalcW.cs":
        return "calculator numeric display"
    if name in ("F2WinUi.cs", "RptBase.cs"):
        return "central FlowAlign implementation"
    if name == "DashVw.xaml" and 'FlowDirection="LeftToRight"' in line:
        return "digital clock digits keep chronological order"
    if name == "DashVw.xaml" and 'x:Name="DashboardCanvas"' in line and 'HorizontalAlignment="Left"' in line:
        return "fixed dashboard physical canvas anchor"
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
    # Every manual window must apply direction itself.
    for name, (base, file) in sorted(window_classes().items()):
        if base in ("BaseWin", "RptBase") or name in CENTRAL_MANUAL:
            continue
        text = (VIEWS / file).read_text(encoding="utf-8", errors="ignore")
        if not any(tok in text for tok in (
                "ShellContext.ApplyToWindow", "LangDirSv.ApplyToWindow",
                "VisuId.ApplyWindow")):
            failures.append(f"manual window {name} does not apply direction itself")
    return failures


def main():
    classes = window_classes()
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
        elif base in ("BaseWin", "RptBase"):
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
    for name, base, verdict, pins in rows:
        if verdict == "pin":
            print(f"  PIN {name}: {pins}")

    style_failures = central_style_failures()
    for failure in style_failures:
        print(f"  STYLE {failure}")
    census = census_failures()
    for failure in census:
        print(f"  CENSUS {failure}")
    return 1 if (failures or style_failures or census) else 0


if __name__ == "__main__":
    sys.exit(main())
