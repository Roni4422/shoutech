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

def cases(path):
    txt = read(path)
    out = {}
    # case "Key": ... Show(new Win(
    for m in re.finditer(r'case "([^"]+)":', txt):
        out.setdefault(m.group(1), None)
    # map case -> first Show(new X / RptNav.OpenX / ShowDef after it
    parts = re.split(r'case "([^"]+)":', txt)
    for i in range(1, len(parts), 2):
        key, body = parts[i], parts[i+1][:300]
        w = re.search(r'Show\(new (\w+Win)\b', body)
        d = re.search(r'ShowDef\(DefSets\.(\w+)', body)
        r = re.search(r'RptNav\.(\w+)', body)
        if w: out[key] = w.group(1)
        elif d: out[key] = "DefManagerWin:" + d.group(1)
        elif r: out[key] = "RptNav." + r.group(1)
        elif "return true" in body: out[key] = "(action)"
    return out

routers = {
    "RibbonReportRouter": cases(APP / "Services/RibbonReportRouter.cs"),
    "RibbonNav": cases(APP / "Services/RibbonNav.cs"),
    "RptNav": cases(APP / "Services/RptNav.cs"),
    "MainShVM-system": cases(APP / "ViewModels/MainShVM.cs"),
}
mwin = read(APP / "Views/MWin.xaml.cs")
mwin_keys = set(re.findall(r'LocProps\.GetKey\(button\)[^)]*?"([^"]+)"', mwin)) | \
            set(re.findall(r'"([A-Za-z]+\.[A-Za-z]+)",\s*StringComparison\.Ordinal', mwin))
named = set(re.findall(r'x:Name="(Ribbon\w+Button)"', xaml))
named_handled = set(re.findall(r'ReferenceEquals\(\s*button,\s*(Ribbon\w+Button)\)', mwin))

# window class inventory
winclasses = {}
for p in (APP / "Views").rglob("*.cs"):
    txt = read(p)
    for m in re.finditer(r'class (\w+Win)\b\s*:\s*(\w+)', txt):
        winclasses[m.group(1)] = (m.group(2), str(p.relative_to(ROOT)))
for p in (APP / "Views").rglob("*.xaml.cs"):
    txt = read(p)
    for m in re.finditer(r'class (\w+Win)\b\s*:\s*(\w+)', txt):
        winclasses[m.group(1)] = (m.group(2), str(p.relative_to(ROOT)))

name2key = dict(re.findall(r'x:Name="(Ribbon\w+Button)"[^>]*loc:LocProps\.Key="([^"]+)"', xaml))
named_keys = {name2key[n] for n in named_handled if n in name2key}

rows = []
for tab, key, label in entries:
    route, target = None, None
    if key in named_keys: route, target = "MWin-named", "(named-button case)"
    if key in mwin_keys: route, target = "MWin-case", "(named/key case)"
    for name, mp in routers.items():
        if key in mp:
            route, target = name, mp[key]
            break
    verdict = "a-own-window" if route else "c-fallthrough-placeholder"
    rows.append((tab, key, label, route or "-", target or "-", verdict))

cnt = collections.Counter(r[5] for r in rows)
print(f"ribbon entries: {len(rows)}  verdicts: {dict(cnt)}")
print("\n-- fallthrough (no route) --")
for r in rows:
    if r[5].startswith("c-"): print(r)
print("\n-- shared targets (same window, multiple keys) --")
tgt = collections.defaultdict(list)
for r in rows: tgt[r[4]].append(r[1])
for t, ks in sorted(tgt.items()):
    if len(ks) > 1 and t not in ("-", "(action)"): print(t, ks)
print("\n-- targets missing window class --")
for r in rows:
    t = r[4]
    if t.endswith("Win") and t not in winclasses: print(r)
print("\n-- non-BaseWin targets --")
for r in rows:
    t = r[4]
    if t in winclasses and winclasses[t][0] != "BaseWin": print(r, winclasses[t])
# save TSV
out = ROOT / "docs" / "ribbon_census.tsv"
out.write_text("tab\tkey\tlabel\troute\ttarget\tverdict\n" + "\n".join("\t".join(r) for r in rows), encoding="utf-8")
print(f"\nwrote {out} rows={len(rows)}")
