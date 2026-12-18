# Stage 9 — Reports, designers, printing + comprehensive help (2026-12-08)

Branch: `reduce-latest-2026-12-04` only. Per Man's corrected rule,
`reduce` is synchronized only when all stages are complete, then CI
runs on `reduce`, then Man downloads and checks visually.
`reduce-v2` untouched.
Scope: unified print designer, per-window design extensions and
import refusal, invoice/report/form/label/POS designs, print
dialog/preview/exports, A4/A5/A3/thermal/label, flexible report
designer (columns, per-cell formulas, colors), and ShouTech's own
comprehensive help. Man's Al-Ameen help file was reviewed only as a
functional benchmark (every window explained, F1 lands on the
window's topic); no file, text, structure, or window was copied —
the ShouTech guide is original wording about ShouTech's own windows.

## Audit verdict

Already complete and proven in code: `PrnDesWin` unified designer
(basic options first, then the detailed surface per target);
`PrnTgts` registry giving every invoice kind, journal/cash voucher,
cheque form, POS receipt/cash/performance/session report, custom
report, and barcode label its own proprietary extension;
`DesignFileSvc` AES-256-GCM encrypted envelope embedding the target
key, refusing another window's file (DSG-8102) even when renamed,
tampered files DSG-8101, bad payload DSG-8103; `PageSetup`
A4/A5/A3/Letter/Legal/custom/thermal58/80/label-roll with margins,
landscape, scale, copies, repeat header/footer, page numbers,
thermal cut, label columns/gap, persisted per company and consumed
by invoice print/PDF, voucher dialogs, POS receipt/reports, and
label sheets; report designer add/remove/reorder/hide columns,
widths/captions, per-row formula columns and totals formulas
evaluated at render (`FrmEng`/`RptDVM`), header/banding colors and
fonts (`RptStyle`); report windows with spreadsheet schedules,
Excel/PDF/encrypted export and print through `XptServ`; F1 from any
window opens help with the window's topic key.

Gaps found and fixed in this stage:

1. **Help was not comprehensive** — the shipped guide covered
   basics, purchasing in detail, and accounting theory, but had no
   detailed topic for sales, POS, manufacturing, HR/payroll, CRM/
   service, assets/projects/budgets, reports, the designers/
   printing, options/tools/security, or keyboard/schedule habits,
   so F1 from most windows landed on the topic-pending note.
   Added original sections 32–42 covering every cycle and window
   family, fields/workflows/options/reports, in ShouTech's own
   words.
2. **Help had no search** — only a section list. Added a search box
   (Enter or button) that finds matching sections by heading or
   body text, reports the match count, and steps through matches on
   repeated searches; no-match is stated plainly. New keys
   `Help.Search/SearchResults/SearchNoResults` in en/ar/fr/tr.
3. **F1 topic map covered ~30 windows** — expanded
   `TopicSectionAliases` to 114 windows (sales, POS, manufacturing,
   HR, CRM, assets/projects/budgets, designers, options/tools,
   financial/party/material reports, company/sign-in/main), each
   landing on its detailed section. `InvDesWin` now lands on print
   design instead of inventory.

Remaining named gaps (unchanged): thermal continuous pagination
and physical cut need Windows printer proof; no QR placement (no
QR encoder in repo; barcode placement exists); report page setup
is edited in the report designer surface, routed from the unified
window; POS session X stays on-screen (Z is the designed output);
POS receipt header/footer text remains an Options setting; the
guide ships as the in-app manual file (encrypted .sthx package
remains the commercial-phase plan in `docs/REDUCE_PLAN.md`);
guide text is English while the help window chrome is localized.
Pre-existing, out of scope: `tools/errcheck.py` fails on two
intentional fallback catches (`GridSearchBehavior.cs:223`,
`GridSortBehavior.cs:164`) — verified identical on the clean tree
before this stage; grid behavior belongs to Stage 11.

Stage 11 note (Man, 2026-12-08, photo): Sign In window too large
with empty space and password partly hidden. Stage 11 must make
ComWin and LogWin smaller, compact, and the **same size**, one
background, white field interiors, username/password fully
visible, Hide username + Always open last company checkboxes close
vertically, small visible buttons, no excess empty space, title
opposite native buttons, no clipping on small screens/scaling.

## Comparison table (reports/designers/printing/help)

| Dimension | Microsoft Dynamics 365 BC/Finance + Excel/Win11 | SAP Business One / Oracle NetSuite | QuickBooks / Xero / Sage / Zoho Books | ERPNext / Odoo | Al-Ameen V10 / Phenix v10 / Sahli Soft | ShouTech (this stage) |
|---|---|---|---|---|---|---|
| Purpose | Report layouts per document, Excel analysis, Win11 print dialogs | Crystal layouts, saved searches/reports | Custom reports, template customization | Print formats per DocType, QWeb + paper formats | Per-invoice print design, advanced printing mode, flexible report outputs | One unified designer for every printable window; flexible report designer; comprehensive in-app help |
| Fields | Layout fields, page setup | Layout fields, parameters | Template fields, report columns | Fields/columns drag-drop, margins mm | Invoice fields, label fields, report columns | Target, paper/size/margins/orientation/scale/copies, repeat header/footer, page numbers, thermal cut, label columns/gap; report columns/formulas/colors |
| Grid/schedule columns | Excel-like grids, totals | Report grids | Transaction/report lists | List/report views | Excel-like schedules, totals row | Spreadsheet schedules: sort/resize/range copy-paste/fill-down/totals, per-row formula columns |
| Actions/buttons | Preview, print, export to Excel/PDF | Preview, print, export | Preview, print, email, export | Print, PDF | Design, preview, print | Bottom essential buttons; preview/dialog/PDF/Excel/encrypted export; design export/import per window |
| Workflow | Design layout → assign → print | Layout → assign to document | Customize template → use | Print format + paper format → print | Activate advanced printing → design invoice | Basic options first → detailed surface per target → saved design drives every print path |
| Options | Printer selection, copies, paper | Print preferences | Print settings | Paper formats, letterhead, thermal raw print | Deep print options per document point | PageSetup record per target/company; A4/A5/A3/Letter/Legal/custom/thermal58/80/label roll |
| Posting/reports | Reports read posted entries | Financial/aging reports | P&L, balance sheet, aging | Financial statements, custom reports | Arabic reports, flexible outputs | Financial/party/material/POS/HR/CRM reports on posted basis, reversal-netted, agreeing TB/BS/tax |
| Help | Context help, search | Online help | In-product help/search | Docs per DocType | Full manual, F1 per window | **F1 lands on the window's topic (114 windows), section list + full-text search, original comprehensive guide** |

Adopted pattern: Phenix's explicit advanced-printing entry with
basic options first, ERPNext's design-bound-to-document-type,
Odoo's explicit paper-format record, Al-Ameen's simple strong
defaults and F1-per-window help expectation, Sahli flexibility in
report columns/formulas — synthesized as ShouTech's own designer,
per-window encrypted design files, and original guide. No protected
windows, text, or code copied.

## Built in this stage

- `docs/USER_GUIDE_EN.md`: new "Complete operating reference"
  (sections 32–42, ~250 lines, original wording): sales, POS,
  manufacturing, HR/payroll, CRM/service, assets/projects/budgets,
  reports + designing your own report, printing/print design +
  barcode/label design, options/tools/security, keyboard/
  schedules, window index. Ships to output via the existing
  csproj copy rule; HelpWin renders it in-app (read-only).
- `app/Views/HelpWin.cs`: search box + button above the section
  list (Enter searches, repeated search steps through matches,
  match count / no-match in the status bar, RTL-safe through the
  central window direction); F1 alias map expanded to 114 windows.
- Lang keys `Help.Search`, `Help.SearchResults`,
  `Help.SearchNoResults` added to En/Ar/Fr/Tr catalogs (JSON
  validated).
- No schema change, no migration. No posting change.

## Gates

- App build `ShouTech.ERP.csproj`: **0 errors / 0 warnings**.
- `tests/Kern.Tests` build: **0 errors / 0 warnings** (execution
  on Windows still owed, as every stage).
- `tools/rtl_audit.py`: 214 windows, 205 central / 9 manual,
  census pins sanctioned (audit TSV regenerated then reverted —
  line-ending churn only, not committed).
- `tools/errcheck.py`: FAIL pre-existing (2 intentional fallback
  catches in grid search/sort), verified identical before this
  stage's changes; named for Stage 11.
- Migrator: not applicable (no migration).
- `git diff --check`: clean (run before commit).
- FILE_INDEX refreshed if the generator reports drift.
- Windows proof owed: pull, rebuild, F1 from several windows
  (Arabic + English), help search, print preview/PDF, thermal and
  label printers, Kern.Tests execution, live PostgreSQL run.

Stage 11 note (Man, 2026-12-08, MWin photo): menu bar stretched
with spacing too large; flip clock unprofessional, weak and small;
recycle bin half visible; right-side fields with Open buttons to
be deleted entirely. Stage 11 must: compact professional menu
spacing, strong larger professional flip/Microsoft-like clock,
recycle bin fully visible and draggable, delete the
favorite-reports right fields/Open buttons, reduce empty
imbalance, preserve shell context/status; compare
Microsoft/Al-Ameen/Phenix/Sahli.
