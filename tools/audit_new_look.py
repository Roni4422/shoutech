#!/usr/bin/env python3
"""New-look full-window coverage audit (docs/NEW_LOOK_STUDY.md).

Proves every window family receives the central new look:
  * enumerates every window class and plain "new Window" dialog site,
  * assigns each a coverage route (BaseWin central pass,
    VisuId.ApplyWindow, shell tokens, global Loaded coverage, or a
    named exception) and fails on any window without a route,
  * scans window XAML for hard-coded color pins,
  * verifies the new-look tokens and coverage mechanisms exist,
  * runs the XAML resource type-consistency sweep (a Double resource
    used where a GridLength is required crashes at runtime while
    the compiler stays silent).

Writes docs/new_look_coverage.tsv. Exit 1 on any failure.
"""

import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
VIEWS = ROOT / "app" / "Views"
VISU = ROOT / "app" / "Themes" / "VisuId.xaml"
APPXAML = ROOT / "App.xaml"
BASEWIN = VIEWS / "BaseWin.cs"
VISUCS = ROOT / "app" / "SvcApp" / "VisuId.cs"
OUT = ROOT / "docs" / "new_look_coverage.tsv"

failures = []
warnings = []
rows = []

CLASS_RE = re.compile(
    r"((?:\b(?:public|internal|private|sealed|abstract|partial)\s+)*)"
    r"class\s+(\w+)\s*:\s*([A-Za-z_][\w.]*)")
NEW_WINDOW_RE = re.compile(r"\bnew\s+Window\b\s*[{(\n]")
PIN_RE = re.compile(
    r'\b(Background|Foreground|BorderBrush|Color|Fill|Stroke)="(#[0-9A-Fa-f]{3,8})"')

# Hard-coded color pins tolerated with a recorded reason. Everything
# else must resolve through central tokens.
PIN_ALLOWLIST = {
    ("MWin.xaml", "#555555"): "shell-local decorative border; shell file outside central-only scope",
}

SPLASH_NAMES = {"SplWin"}


def read(path):
    return path.read_text(encoding="utf-8-sig", errors="replace")


def rel(path):
    return str(path.relative_to(ROOT))


def census_windows():
    for cs in sorted(VIEWS.rglob("*.cs")):
        text = read(cs)
        applies = "VisuId.ApplyWindow(this)" in text
        for m in CLASS_RE.finditer(text):
            if "abstract" in m.group(1):
                continue
            name, base = m.group(2), m.group(3).split(".")[-1]
            if base in ("BaseWin", "RptBase"):
                route = "BaseWin central pass + VisuId.ApplyWindow"
            elif base == "RibbonWindow":
                route = "Shell: VisuId.ApplyWindow shell properties + central shell tokens"
                if not applies:
                    failures.append(f"{name}: RibbonWindow shell without VisuId.ApplyWindow")
            elif base == "Window":
                if name in SPLASH_NAMES:
                    route = "Splash exception (transparent; central tokens)"
                elif applies:
                    route = "VisuId.ApplyWindow"
                else:
                    route = "MISSING"
                    failures.append(f"{name} ({rel(cs)}): Window-derived without coverage route")
            else:
                continue
            rows.append((name, base, rel(cs), route))


def census_dialog_sites():
    for cs in sorted((ROOT / "app").rglob("*.cs")):
        text = read(cs)
        for m in NEW_WINDOW_RE.finditer(text):
            line = text.count("\n", 0, m.start()) + 1
            near = text[m.start():m.start() + 1200]
            if "AllowsTransparency = true" in near or "AllowsTransparency=true" in near:
                route = "Transparent toast exception (central tokens)"
            else:
                route = "Global VisuId Loaded coverage"
            rows.append((f"plain Window dialog {cs.name}:{line}", "Window", rel(cs), route))


def scan_pins():
    for xaml in sorted(VIEWS.rglob("*.xaml")):
        text = read(xaml)
        for m in PIN_RE.finditer(text):
            key = (xaml.name, m.group(2))
            if key in PIN_ALLOWLIST:
                warnings.append(f"pin {rel(xaml)} {m.group(2)}: {PIN_ALLOWLIST[key]}")
            else:
                failures.append(f"pin {rel(xaml)}: {m.group(1)}={m.group(2)} bypasses central tokens")


def check_tokens_and_mechanisms():
    visu = read(VISU)
    checks = [
        ('<System:String x:Key="VisualIdentityVersion">2026.5</System:String>', "VisualIdentityVersion 2026.5"),
        ('<Color x:Key="AccentPrimaryColor">#51708E</Color>', "slate accent primary"),
        ('<System:Double x:Key="FieldHeight">22</System:Double>', "FieldHeight 22"),
        ('<System:Double x:Key="StartupFieldHeight">22</System:Double>', "StartupFieldHeight 22"),
        ('<System:Double x:Key="StartupCompanyWindowWidth">460</System:Double>', "startup company width"),
        ('<System:Double x:Key="StartupCompanyWindowHeight">320</System:Double>', "startup company height"),
        ('<System:Double x:Key="StartupLoginWindowWidth">460</System:Double>', "startup login width"),
        ('<System:Double x:Key="StartupLoginWindowHeight">320</System:Double>', "startup login height"),
        ('<System:Double x:Key="StartupLanguageWindowWidth">460</System:Double>', "startup language width"),
        ('<System:Double x:Key="StartupLanguageWindowHeight">320</System:Double>', "startup language height"),
        ('<System:Double x:Key="StartupSplashWindowWidth">560</System:Double>', "startup splash width"),
        ('<System:Double x:Key="StartupSplashWindowHeight">320</System:Double>', "startup splash height"),
        ('<System:Double x:Key="ApplicationFontSize">11</System:Double>', "ApplicationFontSize 11"),
        ('<System:Double x:Key="ContentFontSize">11</System:Double>', "ContentFontSize 11"),
        ('<System:Double x:Key="FieldFontSize">11</System:Double>', "FieldFontSize 11"),
        ('<System:Double x:Key="TableFontSize">11</System:Double>', "TableFontSize 11"),
        ('<System:Double x:Key="CompactFontSize">11</System:Double>', "CompactFontSize 11"),
        ('<System:Double x:Key="WindowChromeFontSize">11</System:Double>', "WindowChromeFontSize 11"),
        ('<System:Double x:Key="TitleFontSize">13</System:Double>', "TitleFontSize 13"),
        ('<System:Double x:Key="StartupShellFontSize">11</System:Double>', "StartupShellFontSize 11"),
        ('<System:Double x:Key="StartupShellTitleFontSize">13</System:Double>', "StartupShellTitleFontSize 13"),
        ('<System:Double x:Key="FormLabelWidth">108</System:Double>', "FormLabelWidth 108"),
        ('<GridLength x:Key="FormLabelColumnWidth">108</GridLength>', "FormLabelColumnWidth 108"),
        ('<System:Double x:Key="TableRowHeight">20</System:Double>', "TableRowHeight 20"),
        ('<System:Double x:Key="TableHeaderHeight">22</System:Double>', "TableHeaderHeight 22"),
        ('x:Key="HeaderBandBrush"', "HeaderBandBrush token"),
        ('x:Key="ActionBarBrush"', "ActionBarBrush token"),
        ('x:Key="ScheduleFrameBrush"', "ScheduleFrameBrush token"),
        ('x:Key="TableSelectedBorderBrush"\n        Color="{StaticResource AccentPrimaryColor}"', "slate schedule selection border"),
        ('x:Key="ShellRibbonBackgroundBrush"\n        Color="{StaticResource Neutral100Color}"', "light shell command bar"),
        ('Native Windows caption only', "native caption rule"),
        ('<Setter Property="WindowStyle" Value="SingleBorderWindow"/>', "native window style"),
    ]
    for needle, label in checks:
        if needle not in visu:
            failures.append(f"token/mechanism missing: {label}")
    basewin = read(BASEWIN)
    if "VisuId.ApplyWindow(this)" not in basewin:
        failures.append("BaseWin does not apply VisuId.ApplyWindow centrally")
    if "VisuId.ApplyTextAlignment(this)" not in basewin:
        failures.append("BaseWin does not apply the central text-alignment pass")
    # First-open work windows preserve their declared width and occupy the
    # measured shell workspace vertically. Saved per-user geometry remains
    # authoritative and must not be replaced by this first-open placement.
    first_open_workspace_fit = all(
        token in basewin
        for token in (
            "private void ClampToWorkArea()",
            "Height = Math.Max(MinHeight, workspaceHeight);",
            "Left = centerX - (width / 2.0);",
            "Top = workspaceTop;",
            "if (!_geometryRestored)",
        )
    )
    if not first_open_workspace_fit:
        failures.append("BaseWin first-open placement does not fill the shell workspace while preserving declared width and saved geometry")
    visucs = read(VISUCS)
    for needle, label in [
        ("RegisterGlobalWindowCoverage", "global window coverage registration"),
        ("OnAnyWindowLoaded", "global Loaded coverage handler"),
        ("ApplyTextAlignment", "central text-alignment pass"),
        ("BaseValueSource.Local", "local-style respect in ApplyWindowStyle"),
    ]:
        if needle not in visucs:
            failures.append(f"mechanism missing: {label}")


RESOURCE_RE = re.compile(r'<([A-Za-z_][\w.:]*)\s[^>]*?x:Key="([^"]+)"')
REF_RE = re.compile(r"\{\s*(?:DynamicResource|StaticResource)\s+([^}\s]+)\s*\}")

DOUBLE_PROPS = {"Width", "Height", "MinWidth", "MaxWidth", "MinHeight",
                "MaxHeight", "FontSize", "Opacity", "RowHeight",
                "ColumnHeaderHeight", "RowHeaderWidth"}
THICKNESS_PROPS = {"Margin", "Padding", "BorderThickness", "Thickness",
                   "ResizeBorderThickness", "GlassFrameThickness"}
BRUSH_PROPS = {"Background", "Foreground", "BorderBrush", "Fill",
               "Stroke", "CaretBrush", "SelectionBrush", "BorderBrush",
               "HorizontalGridLinesBrush", "VerticalGridLinesBrush",
               "AlternatingRowBackground", "RowBackground"}


def resource_types():
    types = {}
    xamls = list((ROOT / "app" / "Themes").glob("*.xaml")) + [APPXAML]
    xamls += list(VIEWS.rglob("*.xaml"))
    for xaml in xamls:
        for m in RESOURCE_RE.finditer(read(xaml)):
            tag = m.group(1).split(":")[-1]
            key = m.group(2)
            if key in types and types[key] != tag:
                warnings.append(f"resource {key} defined as both {types[key]} and {tag}")
            types.setdefault(key, tag)
    return types


def expected_type(prop, element):
    if element in ("ColumnDefinition", "RowDefinition") and prop in ("Width", "Height"):
        return {"GridLength"}
    if prop in DOUBLE_PROPS:
        return {"Double"}
    if prop in THICKNESS_PROPS:
        return {"Thickness"}
    if prop == "CornerRadius":
        return {"CornerRadius"}
    if prop in BRUSH_PROPS:
        return {"SolidColorBrush", "LinearGradientBrush", "RadialGradientBrush",
                "ImageBrush", "DrawingBrush", "VisualBrush"}
    if prop == "Color":
        return {"Color"}
    if prop == "FontFamily":
        return {"FontFamily"}
    if prop in ("Style", "BasedOn"):
        return {"Style"}
    if prop == "Template":
        return {"ControlTemplate"}
    if prop == "Effect":
        return {"DropShadowEffect", "BlurEffect"}
    return None


def type_sweep(types):
    unresolved = set()
    attr_re = re.compile(r'<([A-Za-z_][\w.:]*)((?:\s+[\w.:]+="[^"]*")+)\s*/?>')
    setter_re = re.compile(r'<Setter\s+Property="([^"]+)"\s+Value="([^"]+)"')
    pair_re = re.compile(r'([\w.:]+)="([^"]*)"')

    def check(prop, element, value, where):
        m = REF_RE.search(value)
        if not m:
            return
        key = m.group(1)
        want = expected_type(prop.split(".")[-1], element)
        if want is None:
            return
        got = types.get(key)
        if got is None:
            unresolved.add(key)
        elif got not in want:
            failures.append(
                f"type mismatch {where}: {element}.{prop} expects "
                f"{'/'.join(sorted(want))} but resource {key} is {got}")

    xamls = [APPXAML] + sorted((ROOT / "app").rglob("*.xaml"))
    for xaml in xamls:
        text = read(xaml)
        for m in attr_re.finditer(text):
            element = m.group(1).split(":")[-1]
            for prop, value in pair_re.findall(m.group(2)):
                check(prop, element, value, rel(xaml))
        for m in setter_re.finditer(text):
            check(m.group(1), "Setter", m.group(2), rel(xaml))
    if unresolved:
        warnings.append(
            f"{len(unresolved)} typed resource references unresolved in XAML "
            f"(defined in code or system): {', '.join(sorted(unresolved)[:12])}")


def main():
    census_windows()
    census_dialog_sites()
    scan_pins()
    check_tokens_and_mechanisms()
    type_sweep(resource_types())

    rows.sort(key=lambda r: (r[0].lower(), r[2]))
    with OUT.open("w", encoding="utf-8", newline="\n") as fh:
        fh.write("window\tbase\tfile\tcoverage_route\n")
        for name, base, file, route in rows:
            fh.write(f"{name}\t{base}\t{file}\t{route}\n")

    routes = {}
    for _, _, _, route in rows:
        routes[route] = routes.get(route, 0) + 1
    print(f"windows censused: {len(rows)}")
    for route, count in sorted(routes.items()):
        print(f"  {count:4d}  {route}")
    for w in warnings:
        print(f"WARN: {w}")
    if failures:
        for f in failures:
            print(f"FAIL: {f}")
        print(f"new-look audit FAILED ({len(failures)} failures)")
        return 1
    print("new-look audit PASSED")
    return 0


if __name__ == "__main__":
    sys.exit(main())
