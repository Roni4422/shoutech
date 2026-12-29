#!/usr/bin/env python3
"""Ribbon census: every MWin ribbon button -> route -> window verdict.

Reads MWin.xaml RibbonButton entries (LocProps.Key) and checks each key
against the routing chain: MWin named/key cases, RibbonReportRouter,
RibbonNav, RptNav, MainShVM system actions. Unhandled keys fall through
to NavigateToModule (module workspace placeholder).
"""
import re, pathlib, collections

ROOT = pathlib.Path(__file__).resolve().parent.parent
APP = ROOT / "app"

def read(p): return p.read_text(encoding="utf-8", errors="ignore")

xaml = read(APP / "Views/MWin.xaml")
# tab tracking: split by RibbonTab
entries = []
tab = "?"
for line in xaml.splitlines():
    m = re.search(r'<ribbon:RibbonTab[^>]*x:Name="([^"]+)"', line)
    if m: tab = m.group(1)
    m = re.search(r'<ribbon:RibbonButton[^>]*loc:LocProps\.Key="([^"]+)"[^>]*Label="([^"]*)"', line)
    if m: entries.append((tab, m.group(1), m.group(2)))
    m = re.search(r'<ribbon:RibbonButton[^>]*Label="([^"]*)"[^>]*loc:LocProps\.Key="([^"]+)"', line)
    if m: entries.append((tab, m.group(2), m.group(1)))

def extract_block(source, opening_brace):
    if opening_brace < 0:
        return ""
    depth = 0
    for index in range(opening_brace, len(source)):
        if source[index] == "{":
            depth += 1
        elif source[index] == "}":
            depth -= 1
            if depth == 0:
                return source[opening_brace + 1:index]
    return source[opening_brace + 1:]


def method_body(source, method):
    signature = re.search(
        r"\b(?:public|private|protected|internal)\s+"
        r"(?:(?:static|async|override|virtual|new)\s+)*"
        r"[^;{}]+?\b" + re.escape(method) + r"\s*\([^)]*\)",
        source,
        re.S)
    if not signature:
        return None

    tail = source[signature.end():]
    arrow = tail.find("=>")
    opening = tail.find("{")
    if arrow >= 0 and (opening < 0 or arrow < opening):
        terminator = tail.find(";", arrow)
        return tail[arrow + 2:terminator if terminator >= 0 else len(tail)]

    opening = source.find("{", signature.end())
    return extract_block(source, opening) if opening >= 0 else None


def resolve_body_target(source, body, seen=None):
    seen = set() if seen is None else seen
    clean = re.sub(r"//[^\n]*|/\*.*?\*/", "", body, flags=re.S)

    window = re.search(r"\bnew\s+(\w+(?:Win|Card))\b", clean)
    if window:
        return window.group(1)

    service_window = re.search(
        r"ResolveCompanyService<([\w]+(?:Win|Card))>", clean)
    if service_window:
        return service_window.group(1)

    factory = re.search(
        r"\b([\w]+(?:Win|Card))\.(?:Create|For|Open|Show)\s*\(",
        clean)
    if factory:
        return factory.group(1)

    definition = re.search(r"ShowDef\(DefSets\.(\w+)", clean)
    if definition:
        return "DefManagerWin:" + definition.group(1)

    delegated = re.search(r"\b(Open[A-Z]\w*)\s*\(", clean)
    if delegated:
        method = delegated.group(1)
        if method not in seen:
            seen.add(method)
            nested = method_body(source, method)
            if nested is not None:
                return resolve_body_target(source, nested, seen)

    if re.search(r"\breturn\s+true\b", clean):
        return "(action)"
    return None


def cases(path):
    txt = read(path)
    out = {}
    matches = list(re.finditer(r'case "([^"]+)":', txt))
    pending = []

    for index, match in enumerate(matches):
        pending.append(match.group(1))
        end = matches[index + 1].start() if index + 1 < len(matches) else len(txt)
        body = txt[match.end():end]
        clean = re.sub(r"//[^\n]*|/\*.*?\*/", "", body, flags=re.S)
        if not clean.strip():
            continue

        target = resolve_body_target(txt, body)
        if target is None and path.name == "RptNav.cs":
            delegated = re.search(r"\b(Open[A-Z]\w*)\s*\(", clean)
            if delegated:
                target = "RptNav." + delegated.group(1)
        for key in pending:
            out[key] = target
        pending = []

    for key in pending:
        out[key] = None
    return out

routers = {
    "RibbonReportRouter": cases(APP / "SvcApp/RbRpR.cs"),
    "RibbonNav": cases(APP / "SvcApp/RibbonNav.cs"),
    "RptNav": cases(APP / "SvcApp/RptNav.cs"),
    "MainShVM-system": cases(APP / "VwMdl/MainShVM.cs"),
}

rpt_source = read(APP / "SvcApp/RptNav.cs")

def resolve_rpt_target(method, seen=None):
    seen = set() if seen is None else seen
    if method in seen:
        return "RptNav." + method
    seen.add(method)
    body = method_body(rpt_source, method)
    if body is None:
        return "RptNav." + method
    target = resolve_body_target(rpt_source, body, seen)
    return target or ("RptNav." + method)
mwin = read(APP / "Views/MWin.xaml.cs")
mwin_keys = set(re.findall(r'LocProps\.GetKey\(button\)[^)]*?"([^"]+)"', mwin)) | \
            set(re.findall(r'"([A-Za-z]+\.[A-Za-z]+)",\s*StringComparison\.Ordinal', mwin))
named = set(re.findall(r'x:Name="(Ribbon\w+Button)"', xaml))
named_handled = set(re.findall(r'ReferenceEquals\(\s*button,\s*(Ribbon\w+Button)\)', mwin))

# Window inventory includes legacy card classes whose names do not end in "Win".
winclasses = {}
for p in (APP / "Views").rglob("*.cs"):
    txt = read(p)
    for m in re.finditer(r'class (\\w+)\\b\\s*:\\s*(\\w+)', txt):
        name, base = m.group(1), m.group(2)
        if name not in ("BaseWin", "RptBase") and (name.endswith(("Win", "Card")) or base in ("BaseWin", "RptBase")):
            winclasses[name] = (base, str(p.relative_to(ROOT)))
for p in (APP / "Views").rglob("*.xaml.cs"):
    txt = read(p)
    for m in re.finditer(r'class (\\w+)\\b\\s*:\\s*(\\w+)', txt):
        name, base = m.group(1), m.group(2)
        if name not in ("BaseWin", "RptBase") and (name.endswith(("Win", "Card")) or base in ("BaseWin", "RptBase")):
            winclasses[name] = (base, str(p.relative_to(ROOT)))

name2key = dict(re.findall(r'x:Name="(Ribbon\w+Button)"[^>]*loc:LocProps\.Key="([^"]+)"', xaml))
named_keys = {name2key[n] for n in named_handled if n in name2key}


def named_button_target(button_name):
    match = re.search(
        r"ReferenceEquals\(\s*button,\s*" + re.escape(button_name) + r"\)\s*\)\s*\{",
        mwin)
    if not match:
        return None
    opening = mwin.find("{", match.start())
    return resolve_body_target(mwin, extract_block(mwin, opening))


def mwin_key_target(key):
    match = re.search(
        r'if\s*\(\s*string\.Equals\(\s*LocProps\.GetKey\(button\)\s*,\s*"'
        + re.escape(key) + r'"[\s\S]*?\)\s*\)\s*\{',
        mwin)
    if not match:
        return None
    opening = mwin.find("{", match.start())
    return resolve_body_target(mwin, extract_block(mwin, opening))


named_targets = {
    name2key[name]: named_button_target(name)
    for name in named_handled if name in name2key
}
mwin_targets = {key: mwin_key_target(key) for key in mwin_keys}

rows = []
for tab, key, label in entries:
    route, target = None, None
    if key in named_keys:
        route, target = "MWin-named", named_targets.get(key)
    if key in mwin_keys:
        route, target = "MWin-case", mwin_targets.get(key) or named_targets.get(key)
    for name, mp in routers.items():
        if key in mp:
            route, target = name, mp[key]
            break
    if route and isinstance(target, str) and target.startswith("RptNav."):
        target = resolve_rpt_target(target.split(".", 1)[1])
    if not route:
        verdict = "c-fallthrough-placeholder"
    elif target == "(action)":
        verdict = "b-routed-command-not-window"
    elif isinstance(target, str) and target.startswith("DefManagerWin:"):
        verdict = "a-definition-window-class-found" if "DefManagerWin" in winclasses else "c-missing-window-class"
    elif isinstance(target, str) and target in winclasses:
        verdict = "a-window-class-found"
    elif isinstance(target, str) and (target.endswith("Win") or target.endswith("Card")):
        verdict = "c-missing-window-class"
    else:
        verdict = "b-routed-target-needs-resolution"
    rows.append((tab, key, label, route or "-", target or "-", verdict))


cnt = collections.Counter(r[5] for r in rows)
print(f"ribbon entries: {len(rows)}  verdicts: {dict(cnt)}")
print("\\n-- fallthrough (no route) --")
for r in rows:
    if r[5] == "c-fallthrough-placeholder": print(r)
print("\\n-- unresolved route targets --")
for r in rows:
    if r[5] == "b-routed-target-needs-resolution": print(r)
print("\\n-- targets missing window class --")
for r in rows:
    t = r[4]
    if (t.endswith("Win") or t.endswith("Card")) and t not in winclasses: print(r)
print("\\n-- non-central base targets --")
for r in rows:
    t = r[4]
    if t in winclasses and winclasses[t][0] not in ("BaseWin", "RptBase"): print(r, winclasses[t])

blocking = [r for r in rows if r[5].startswith("c-")]
if blocking:
    raise SystemExit(f"Ribbon census found {len(blocking)} missing or unrouted entries.")
# save TSV
out = ROOT / "docs" / "ribbon_census.tsv"
out.write_text("tab\tkey\tlabel\troute\ttarget\tverdict\n" + "\n".join("\t".join(r) for r in rows), encoding="utf-8")
print(f"\nwrote {out} rows={len(rows)}")
