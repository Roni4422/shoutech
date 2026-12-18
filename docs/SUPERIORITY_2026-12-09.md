# Superiority phase — 2026-12-09 (Al-Ameen 10 / Phenix 10 / Sahli Soft)

Owner directive: develop `reduce latest` to be better than Al-Ameen 10,
Phenix 10 and Sahli Soft in operations **and** interfaces; read/research
all their features first; before developing any part, review what was
found in those programs about that part.

Research inventories (evidence-graded, unverified rows marked):
`~/workspace/research/superiority-2026-12-09/` — `al-ameen10-inventory.md`,
`phenix10-inventory.md`, `sahli-global-inventory.md`, `phenix-clock.md`.
Nothing below copies competitor windows, code or text; patterns are
adapted as ShouTech's own design. This phase does **not** claim overall
superiority: it closes the highest-value verified gaps and records the
rest honestly.

## Part 1 — Reports / designer (reviewed first, then built)

| Dimension | Sahli (evidenced) | Al-Ameen 10 (evidenced) | Phenix 10 (evidenced) | ShouTech before | ShouTech now |
|---|---|---|---|---|---|
| Add fields/columns to a report | Report designer: ordinary user edits/adds fields + mathematical formulas to any report; multiple stored shapes | Calculated fields added to any report's default fields; expression editor over fields/constants/functions; column appears immediately; feeds further calculated fields; saved shape | Add any report to custom reports; field types; pivot/aggregate/charts permission-gated | Engine existed (add/remove/reorder/formula in VM) but the designer surface was **unhosted**; reachable window showed columns as read-only seeded text over 8 sources | `ReportGridVw` hosted in Custom Reports window; New/Edit opens designer over real rows; add/remove/reorder/hide, titles, widths |
| Excel formulas in column cells | Owner testimony: basic Excel formulas inside column cells (public syntax unverified) | Expression editor (syntax documented) | Designer canvas detail unverified | `=[Qty]*[Price]`, ROUND/ABS/MIN/MAX/IF/COALESCE, live validation | + SUM/AVERAGE/COUNT, `;` separator, `^` power, calculated-feeds-calculated passes, unknown/self reference refused at save, localized errors |
| Totals | Unverified | Aggregation functions (Sum Of…) | Unverified | Aggregates + totals-cell formulas | Unchanged, shown as totals row on run, carried to print/export |
| Styling / page | Designable shape, multiple patterns; color detail unverified | Unverified | Print options depth (header/footer fields, logo, paper) | Colors/fonts/paper/margins/orientation persisted | Unchanged |
| Design files | Unverified | Saved report shape in program | Designs bound per POS point | Encrypted integrity-checked proprietary file, wrong-kind refused | Unchanged |
| Data sources | Report catalogue unverified publicly | Full module catalogue | Catalogue mostly unverified | 8 RptQuery sources | 28 sources (journal, cash, aging, sales analysis, profits, stock, POS cash, cost centre, collections, budget variance…) |
| Permissions | Screens hidden by permission | Preview/Print/Export/Summaries gated | Pivot/charts permission-gated | CustomView/DesignerView/CustomManage/DesignerManage | Unchanged, enforced on open/edit/save/import |
| Interface | Arabic easy interface claim (low trust) | Conditions window → viewer grid → print/export; Print ≠ Preview | Reports menu; WhatsApp share; dashboard widgets | Bottom command bar, status bar | Designer panel localized (en/ar/fr/tr), no emoji chrome, central tokens, RTL mirrors centrally |

Pillars: UI (central Win11/blue-gray/compact, bottom buttons) · DB
(existing `CustomReportDefinitions/Columns/Groupings/Filters`, both
SQLite + PostgreSQL, no new migration needed) · linking (shell company/
user/permissions/language at open) · posting (n/a — reports read posted
data only) · persistence (every column/formula/style cell saved) ·
downstream (run grid, totals, print/PDF/Excel via saved design,
encrypted design export/import) · help (original guide updated).

## Part 2 — Main-window clock (reviewed first, then built)

| Dimension | Phenix (photo evidence) | Owner FlipClock reference | ShouTech before | ShouTech now |
|---|---|---|---|---|
| Form | Large tile-per-digit `16:01 PM`, small plain PM, no seconds, no border around clock, left panel | Twelve-hour flip-clock tiles | Six tiles HH:MM:SS, two-half flip, left, no caption/border | Four tiles HH:MM + small localized AM/PM beside, two-half clear flip, left, no text above/below, no bordered section, slightly smaller overall |
| Behaviour | Flip animation unverified from still photo | Flip on change | Only changed digits flip, two-stage fold/drop with shading | Unchanged mechanism, original WPF construction, nothing copied |

Daily information stays plain text under the clock. Windows visual
check still owed (tile proportions, AM/PM placement in RTL).

## Parts reviewed, not built in this phase (honest gaps)

| Part | Competitor evidence | ShouTech state | Verdict |
|---|---|---|---|
| Automation family | Phenix: task scheduling + automated report dispatch + scheduled backup destinations; Al-Ameen: server task scheduling, automatic messaging, Share Centre | No scheduler/job records; manual backup; outbound outbox exists without transports | **Gap — next phase candidate** (one Automation section governing backup + dispatch, auditable job log) |
| Permission templates | Phenix templates + matrix depth, field visibility, working hours | Templates built (`PermTplWin`, migration 125, system templates + copy + assignment) | Largely closed; field-visibility/working-hours depth unverified vs Phenix |
| Al-Ameen add-on modules | Restaurants, POS Pro, distribution, workshops, replication, online stores, in-app support tickets | Support window exists; verticals/replication/stores absent | **Gap — owner scope decision**, not automatic build |
| Smart report viewer | Al-Ameen workspaces, pivot/chart/dashboard analysis, conditional formatting, in-viewer conditions | Designer + grid; no pivot/chart analysis pages | Gap |
| Form-defined documents | Al-Ameen admin forms govern fields/columns/buttons/defaults/locks/permissions | Fixed windows + designers per document kind | Gap (architectural) |
| Per-record security level | Al-Ameen security level on cards/documents | RBAC + templates; no per-record level | Gap |
| Mobile/offline field apps | Sahli invoicing/stocktake/reports mobile | No counterpart | Gap — owner scope decision |
| Help parity | Al-Ameen F1-to-topic + full-text search, ~1,440-page guide | F1 mapping + original guide, growing | Partial; scope must keep growing in ShouTech's own words |

## Verification

Recorded in the commit/PR description for this phase: build result,
audits run, CI on `reduce` after synchronization. Windows visual
proof, Kern.Tests execution on Windows, live PostgreSQL and printer
proof remain owed until the owner downloads, rebuilds and checks.
