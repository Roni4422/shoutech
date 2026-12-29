# UI upgrade study — ShouTech vs Al-Ameen 10, Phenix ERP v10, ERPNext, Odoo

Date: 2026-12-01. Base: `origin/main` 4afd1efb. Directive (Man): "upgrade UI
and compare with the programs I mentioned." Superiority is judged by POWER +
EASE; form is judged per window (field count, button count, field shapes,
proportion/harmony with other fields and grids).

This study is committed BEFORE any build commit (phase-gate rule). The build
that follows changes only the central files (`Themes/VisuId.xaml`, `App.xaml`,
`Views/BaseWin.cs`, `Services/VisuId.cs`, `Services/Win11Chrome.cs`) — no
parallel theme system, no copied benchmark window form (IP rule: functional
patterns may be adopted, form stays ShouTech-original).

## Evidence rules

- ShouTech side is grounded in current code: `Themes/VisuId.xaml` (4,477
  lines: primitives → semantic → component tokens, keyed + implicit styles),
  `App.xaml` (window chrome, button/input aliases), `Views/BaseWin.cs`
  (form-grid helpers, record-number bar, 50% first-open clamp, F9 InfoWin),
  `Services/VisuId.cs` (accent palettes, slate default), `Services/
  Win11Chrome.cs`, `docs/WINDOW_PROPORTIONS.md`, `docs/GRID_PROGRAM.md`,
  `docs/RTL_MIRROR_AUDIT.md`.
- Benchmarks: Al-Ameen 10, Phenix ERP v10, ERPNext, Odoo are primary.
  Evidence reused: Al-Ameen help text (`al-ameen-help-utf8.txt`, classic
  generation — proves logic/field sets, not Al-Ameen 10 screens), Phenix
  screenshot/notes evidence (menus, POS, Options sections), the 24-window
  comparison vs Odoo 20 / ERPNext v16, and the reduce superiority plan.
- Counterpart claims that rest on help-index or vendor material are marked
  **unverified** at screen level. Headless build success is never presented
  as visual readiness; the Windows visual check remains owed.

## Where ShouTech's UI already leads

- **Whole-window RTL mirroring with live language switching.** One central
  mechanism flips the full layout tree; labels, grids, bars and popups follow
  the window's live `FlowDirection`. The web benchmarks reload the page; the
  legacy desktop benchmarks are Arabic-first UIs of their era. Verdict:
  more powerful (one mechanism, four languages) and easier (switch language
  and open windows re-mirror in place).
- **Excel-like schedules.** Row numbers on the start side, zebra rows with a
  unique tint per window, totals pinned at the bottom, sortable/resizable
  columns, per-user column chooser with reorder, unlimited virtualized rows,
  Enter moves horizontally. ERPNext/Odoo grids are strong but web-bound;
  Al-Ameen/Phenix schedules are the model ShouTech already matches and
  exceeds with per-user persistence. **Unverified:** Al-Ameen 10 schedule
  details at screen level (help-index evidence only).
- **One proportion system.** ControlHeight 32, label column 120, button
  minima 88/100, one shared column grid per form, side labels, bottom action
  bars, slim status bars, slate default accent, window-state persistence.
  Phenix v10 forms are the closest model; ShouTech expresses the same
  discipline as tokens, so a change lands everywhere at once.
- **Shell.** Windows 11 Explorer-style slim command bar + navigation pane
  (266 entries), quick access bar, deferred nav bodies for startup speed.
  ERPNext/Odoo sidebars are the web analogue; ShouTech's is native and
  offline.

## Comparison by window group

### Shell (MWin)

| Dimension | Benchmarks | ShouTech today | Verdict |
|---|---|---|---|
| Navigation | ERPNext/Odoo: sidebar + search; Phenix: menus + quick toolbar (screenshot evidence); Al-Ameen: menus/tree (**unverified** at screen level) | Command bar + nav pane + quick bar, 266 entries, deferred bodies | Leads on ease (native, instant, RTL-mirrored); trails on global search prominence |
| Status bar | All four carry a status/bottom bar | Slim status bar, shell brushes partly hard-coded hex (#E7E7E7 family) | Matches in form; trails in token discipline — shell brushes bypass the neutral palette |

Build response: re-value the shell brushes from the neutral palette tokens so
the shell follows the same semantic layer as every window (dark-readiness).

### Cards (MatCard, CstCard, AccCard, …)

| Dimension | Benchmarks | ShouTech today | Verdict |
|---|---|---|---|
| Fields | Phenix/Al-Ameen cards: dense side-label forms; ERPNext/Odoo: web forms with sections | Shared column grid, side labels, 120 label column, field-adjacent alignment in both directions | Matches Phenix discipline; leads on RTL correctness |
| Buttons | Bottom bars (desktop benchmarks); web: top actions | Bottom bars, 88/100 minima, record-number bar with first/prev/next/last | Leads (Man's bottom rule + navigator) |
| Form | Section grouping varies | Section titles exist; no central section-card or field-hint style, so windows improvise spacing | Trails on harmony — central section/hint styles missing |

Build response: central form-section card + section title + field-hint styles
so every card groups fields the same way.

### Entry windows (invoices, vouchers, journals, orders)

| Dimension | Benchmarks | ShouTech today | Verdict |
|---|---|---|---|
| Header form | Phenix invoice header (photo evidence): navigator, type, date, customer, warehouse, cost center, account, statement | Man's 2026-12-01 header layout is being built on the invoice-header branch (not touched here) | Parity path owned by that branch; this branch must not collide |
| Validation | ERPNext/Odoo: inline field errors; desktop benchmarks: message boxes (**unverified** per window) | Error border via `Validation.HasError` triggers; no central error template/message | Trails on ease — the user sees a red border but no reason at the field |
| Grids | See schedules above | Central DataGrid style; selected row uses a physical left bar (does not mirror) | Leads overall; trails on RTL detail — selection indicator is physical, not logical |

Build response: central validation error template (border + message at the
field) applied to text/combo/date/password inputs; mirror-safe selection
presentation.

### Reports

| Dimension | Benchmarks | ShouTech today | Verdict |
|---|---|---|---|
| Output form | Sahli-modelled outputs (Man's benchmark); ERPNext/Odoo: web report views with filters | Sahli-modelled report outputs, grid print/export, report designer with cell formulas | Leads on designer power; matches on output form |
| Empty/filter states | Web benchmarks: explicit empty states | No central empty-state style; empty grids read as blank surfaces | Trails on ease — blank is ambiguous |

Build response: central empty-state styles (surface, title, hint) for report
and picker surfaces to adopt without local invention.

### POS

| Dimension | Benchmarks | ShouTech today | Verdict |
|---|---|---|---|
| Touch form | Phenix POS (screenshot evidence): function rail, totals + live amount-in-words, tenders | Touch height token 40, terminal/session family, live tafqeet total, InfoWin projection | Matches form; trails on X/Z depth (superiority plan Tranche 1, not a UI-token matter) |
| States | — | Shared button/input states apply | Matches |

Build response: none POS-specific here; POS inherits the central state and
focus improvements. Touch surfaces keep their layout.

### Options / Tools

| Dimension | Benchmarks | ShouTech today | Verdict |
|---|---|---|---|
| Settings form | Phenix Options: 19-category rail (screenshot evidence); Tally F11/F12 split (outside pattern) | OptWin category rail + per-section real settings; ToolsWin hub with live health | Leads on honesty (every setting governs real behavior) |
| Density | Phenix: checkbox-dense | Same density via central checkbox styles | Matches |

Build response: none structural; inherits focus/validation/section styles.

### Dialogs / pickers

| Dimension | Benchmarks | ShouTech today | Verdict |
|---|---|---|---|
| Pickers | ERPNext/Odoo: search dialogs; Phenix: directory search | SerWin + directory-as-search, partial-match auto-insert | Leads on ease (one surface to learn) |
| Dialog form | Win11 dialogs: 8px corners, primary action emphasized | Dialog shadow/radius tokens exist; no central dialog surface style | Trails on consistency |

Build response: central dialog surface + empty-state styles; icon style so
picker glyphs render from one vector contract.

## Cross-cutting findings

1. **States are good but incomplete.** Buttons and fields have hover,
   pressed, focus and disabled states and a shared focus ring. Missing:
   a validation message at the field (only the border changes), and
   read-only vs disabled are visually close.
2. **Shell brushes bypass tokens.** The #E7E7E7/#252525 shell family is
   hard-coded hex while the rest of the system is palette-driven. This is
   the main dark-theme blocker at the token layer.
3. **Selection indicator is physical.** The DataGrid selected-row bar is a
   left border; in Arabic it should sit on the start edge. Background-based
   selection plus the focused-cell border carries the state without a
   physical bar.
4. **No central empty-state, section-card, field-hint, dialog-surface or
   icon-path styles.** Windows that need them improvise — the exact failure
   mode the label contract already solved for form labels.
5. **Dark theme:** the token file already documents that a dark palette
   re-values primitives. A complete dark theme needs every semantic brush
   re-valued and verified per control family — that is a dedicated pass
   with Windows visual proof. This branch does the token preparation
   (semantic-only references in new styles, shell brushes on the palette)
   and records the full dark theme as a gap rather than shipping a
   half-state.

## Build plan (this branch)

Central files only; default accent stays blue-gray slate; buttons stay at
the bottom (ComWin exempt); whole-window RTL preserved; no behavior or
persistence changes.

1. `Themes/VisuId.xaml` — shell brushes re-valued from palette tokens;
   new semantic tokens (status-bar height, validation, empty-state,
   section, dialog); central validation error template applied to the
   input styles; form-section/section-title/field-hint styles; empty-state
   styles; dialog surface style; vector icon path style; mirror-safe grid
   selection; status-bar height token applied.
2. `App.xaml` — only if an alias must point at a new central style.
3. `Views/BaseWin.cs` / `Services/VisuId.cs` / `Services/Win11Chrome.cs` —
   only if a token must be resolved in code; otherwise untouched.
4. `app/Views/InvoiceWin.cs` is NOT touched (invoice-header branch owns
   it). Merge order: land this branch and the invoice-header branch in
   either order — they share no files; if both land, re-run gates on the
   integrated tree.

Gates: build 0/0, audits exit 0, Errors parity x4, Lang no new gaps,
harnesses green. Windows visual check (Arabic RTL + English LTR) remains
owed and is listed in the final report.


## Field-density follow-up — 2026-12-29

The current entry-form rule is 2px vertical spacing between independent
field rows, with 22px inputs and larger spacing retained between unrelated
sections. The BaseWin compact pass now distinguishes vertical stacks and
multi-row grids from horizontal lookup composites, so it no longer removes
the gap from separate vertically stacked controls. Invoice lookup buttons
are aligned to the 22px input height. See `docs/FIELD_DENSITY_AUDIT.md` for
source findings, benchmark rationale, scope, and pending visual proof.
