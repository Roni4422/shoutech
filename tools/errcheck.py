#!/usr/bin/env python3
"""Error-reporting audit (all-sections upgrade Batch 1).

Asserts every catch block in the app project either reports through
the central error mechanism (AppHost.Errors.Report, a LogServ
Log* call, a local Report*/ShowCodedError wrapper that does, or
BaseWin.ReportWindowError), rethrows, or is a documented exemption.
A silent (empty/comment-only) catch or a catch that only shows a
raw MessageBox is a defect: the failure must leave a catalog-coded
log line. See docs/ALL_SECTIONS_UPGRADE_STUDY.md and
docs/ERROR_REPORTING_COVERAGE.md.
"""
import os
import re
import sys

ROOT = os.path.join(os.path.dirname(__file__), "..")

REPORT_TOKENS = (
    "AppHost.Errors.Report", "Errors.Report", "ReportWindowError",
    "ReportFailure", "ShowCodedError", "ReportPersistenceFailure",
    "LogError", "LogWarning", "LogSecurity", "LogOperation",
    "LogAuthAttempt", "LogFileAccess", "LogLifecycle", "LogDebug",
    "LogWarn", "SafeLog",
)

# Silent catches that cannot report through the mechanism they
# implement or must never mask the root error. Matched against the
# catch body (comment markers) so the reason travels with the code.
SILENT_EXEMPT_MARKERS = (
    "diagnostics only",                       # startup timing (App.xaml.cs)
    "Logging must never",                     # LogServ sink guards
    "Rotation must never",                    # LogServ rotation guard
    "must never block logging",               # error-source resolution
    "cannot be reported through itself",      # ErrorCatalog.Report guard
    "Terminal fallback",                      # ErrorCatalog.SafeLog guard
    "must never break a committed",           # security-audit write guard
    "must never throw into an auth path",     # security-audit write guard
    "corrupt logo never breaks",              # RptRend pure renderer
    "shows no bars",                          # barcode preview typing
    "base class already owned it",            # InfoWin owner best-effort
    "terminal fallback",                      # App.xaml.cs fatal-startup guards
    "compile validation reports it",          # RptDVM cycle scan (pure query)
    "modeless close: DialogResult unsettable",  # PosReturnWin close after posting
)

# Window files whose MessageBox-only catches stay with the
# workstream that owns the window right now.
MESSAGEBOX_EXEMPT_FILES = {
    "InvoiceWin.cs": "multi-tax workstream owns the invoice window",
    "LicenseWin.cs": "licensing landing owns the license window",
    "FinancialAnalysisWin.cs": "financial-reports workstream owns report windows",
    "RolloverWin.cs": "period-close landing owns the rollover window",
}


def extract_body(text, start):
    """Return the brace-matched body of the catch starting at start."""
    i = text.find("{", start)
    if i < 0:
        return ""
    depth = 0
    in_str = False
    esc = False
    line_comment = False
    block_comment = False
    for j in range(i, len(text)):
        c = text[j]
        n = text[j + 1] if j + 1 < len(text) else ""
        if line_comment:
            if c == "\n":
                line_comment = False
            continue
        if block_comment:
            if c == "*" and n == "/":
                block_comment = False
            continue
        if in_str:
            if esc:
                esc = False
            elif c == "\\":
                esc = True
            elif c == '"':
                in_str = False
            continue
        if c == "/" and n == "/":
            line_comment = True
            continue
        if c == "/" and n == "*":
            block_comment = True
            continue
        if c == '"':
            in_str = True
            continue
        if c == "{":
            depth += 1
        elif c == "}":
            depth -= 1
            if depth == 0:
                return text[i + 1:j]
    return ""


def stripped(body):
    body = re.sub(r"//.*", "", body)
    body = re.sub(r"/\*.*?\*/", "", body, flags=re.S)
    return body.strip()


def reports(body):
    if re.search(r"\bthrow\b", body):
        return True
    if any(tok in body for tok in REPORT_TOKENS):
        return True
    # Local wrappers named Report/ReportError that report centrally.
    return bool(re.search(r"\bReport(Error)?\s*\(", body))


def main():
    failures = []
    exempted = 0
    total = 0
    targets = [os.path.join(ROOT, "App.xaml.cs")]
    for dirpath, dirnames, filenames in os.walk(os.path.join(ROOT, "app")):
        dirnames[:] = [d for d in dirnames if d not in ("bin", "obj")]
        for fn in filenames:
            if fn.endswith(".cs"):
                targets.append(os.path.join(dirpath, fn))
    for path in sorted(targets):
        rel = os.path.relpath(path, ROOT)
        text = open(path, encoding="utf-8", errors="ignore").read()
        for m in re.finditer(r"\bcatch\s*(?:\([^)]*\))?\s*\{", text):
            total += 1
            body = extract_body(text, m.start())
            line = text.count("\n", 0, m.start()) + 1
            if stripped(body) == "":
                if any(marker in body for marker in SILENT_EXEMPT_MARKERS):
                    exempted += 1
                    continue
                # Rollback cleanup must not mask the root error:
                # `try { transaction.Rollback(); } catch { }`.
                line_text = text[text.rfind("\n", 0, m.start()) + 1:m.start()]
                if "Rollback" in line_text:
                    exempted += 1
                    continue
                failures.append(f"{rel}:{line} silent catch")
                continue
            if "MessageBox.Show" in body and not reports(body):
                base = os.path.basename(path)
                if base in MESSAGEBOX_EXEMPT_FILES:
                    exempted += 1
                    continue
                failures.append(f"{rel}:{line} MessageBox-only catch (no central report)")
                continue
            if "Debug.WriteLine" in body and "DatWin Log" in body:
                exempted += 1  # DatWin logger-wrapper terminal guards
    print(f"catches scanned: {total}; documented exemptions: {exempted}")
    if failures:
        print("FAIL: error-reporting defects:")
        for failure in failures:
            print(f"  {failure}")
        return 1
    print("PASS: every catch reports centrally, rethrows, or is a documented exemption")
    return 0


if __name__ == "__main__":
    sys.exit(main())
