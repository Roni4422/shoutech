# Window Proportions Standard

## Current contract (Man 2026-12-25, whole-program improvement)

Benchmarks compared: Microsoft Fluent/DataGrid, SAP Fiori, Odoo,
ERPNext/Frappe, Al-Ameen, Phenix, Sahli Soft. Chosen pattern:
one central contract per window kind, consistent form grids,
visible grouped report filters, sticky bottom actions.

- Header/form fields: one shared label+field grid per form;
  label column measured from the longest visible label in the
  window/language (clamped), field columns star-proportional;
  plain label+field grids and horizontal header panels are
  normalized centrally; local field colors are cleared to the
  central theme. Field height 24 Arabic / 22 other at 11pt,
  dynamic minimum growing with font/language/text.
- Buttons: entry/cards New/Edit/Delete/Cancel/Close with Save
  replacing Edit during new/edit; invoices/vouchers add
  Preview/Print; reports only Preview/Print/Close; tools keep
  real essential actions + Close. No More button anywhere;
  secondary actions on right-click. Only Delete is near-red;
  every other button is the one central button color. Button
  width fits its text, equal in a row by average label length.
- Tables: fill their area on resize (ancestor tracks
  normalized), name/statement column is the fill column,
  service row-number column first, banded numbered empty
  rows, document-type zebra tint centrally (dark/high-contrast
  variants included), clicked row uniform orange/red.
- Reports: open directly; rich filters grouped by purpose in
  visible side-by-side section cards (never hiding tabs),
  period from/to stacked in one column, capped scroll host;
  final statements keep the start-window exception with the
  same fields on top afterwards. Title 13, content 11.

## Window opening contract (Man 2026-12-30)

- Top/bottom sections shrink to their fields/buttons; in
  invoices, vouchers and every grid work window the table is the
  largest section at open and takes all remaining height
  (header/totals rows Auto, table row the only Star; grid windows
  open at a large floor of the work area, 84% x 86%).
- Every window opens in the middle of the screen regardless of
  the main window's place. Saved size/maximized state survive;
  saved position does not. No CenterOwner anywhere.
- Work windows are modeless: the user opens other windows and
  moves between them. The ONLY exclusive windows are company
  creation (ComWin/StpWiz) and backup (BkpWin): opening one
  closes the other work windows (unsaved work is asked about,
  never silently discarded) and no other work window opens
  while it works. Short result dialogs (search/choice/confirm/
  print preview/file/login/payment) may stay modal.


## Field/label density contract (Man 2026-12-30, stage 1)

Directive: fields at the top and bottom of a window are not spread
vertically — exactly 2px between field rows (vertical only); every
field name sits beside its field, not far away left or right, and
ends with a colon; top/bottom sections that hold fields stay small
so entry/report tables get the height.

### Research and alternatives (before code, 2026-12-30)

| Reference | What it does | Adopt / reject for ShouTech |
|---|---|---|
| Microsoft Fluent 2 Field (fluent2.microsoft.design/components/web/react/core/field/usage) | Label above field by default for scanning; side labels only when space is limited and field type/width consistent; spacing ramp starts 2/4/6/8px | Adopt the 2px smallest step and proximity; reject label-above as the ERP default — it doubles header height and starves the invoice/report table, against Man's rule. Side labels with consistent columns are the documented limited-space case, which is exactly a dense ERP header. |
| Microsoft Dynamics 365 forms (community.dynamics.com form label width/alignment threads) | Fixed label width per section; a too-wide label column leaves a huge gap between label text and entry area; labels move above when space is limited | Adopt the warning, not the mechanism: a fixed 108/128/136px label column is the proven cause of far labels here. Label column is measured from the longest actually visible label in that form group instead. |
| Excel (row height / AutoFit) | Row height fits the font, no decorative blank rows; column width fits content (AutoFit) | Adopt fit-to-content for label columns and field rows: row = field height (24 Arabic / 22 other at 11pt, dynamic) + 2px, never a fixed taller row. |
| Al-Ameen ERP 10 docs (docs.alameensoft.com) | Dense condition windows, fields grouped, buttons in a column beside fields in its own layout option; report options grouped in sections | Adopt density and grouping functionally; reject copying its layout identity or button column — ShouTech keeps bottom actions and its own identity. |
| Phenix (Man's photos/videos + CSV comparison, function only) | One shared label/field column grid, labels beside fields, header/totals compact around a dominant lines table | Adopt the shared-grid geometry functionally (already the house rule); never its shape. Add Man's colon and 2px row gap, which neither benchmark imposes. |
| French typographic convention (catalog evidence: Fr.json already writes "Note :") | Space before the colon | Adopt for fr only ("Name :"); ar/en/tr take the colon directly at the end of the text. One central formatter, idempotent, never a double colon. |

Chosen ShouTech contract (one central pass in BaseWin, no per-window
copies): vertical gap between field rows = 2px exactly; horizontal
label-to-field gap = 4px fixed (logical end side, mirrors in RTL);
label text ends with one colon in ar/en/fr/tr; label column =
longest visible label of that form group + the 4px gap (no 64/72px
floor wasting space, capped only against a pathological label, which
then wraps instead of clipping); field-section padding capped small;
header/totals rows Auto, table row the only star (existing
grid-dominant pass); windows open screen-centred (existing).

### Audit inventory at 1e821375e (before this change)

- 237 work windows reach the central pass: 142 direct BaseWin +
  95 RptBase reports. 8 plain Window classes sit outside it
  (BaseWin itself, ComWin, Lang, LogWin, SplWin, StpWiz,
  UnlicensedWin, VendorPgWin) — startup/shell surfaces, named as a
  residual family, not claimed covered.
- Shared form engine: 124 CreateFormGrid calls in 78 files, 513
  AddFormField calls in 55 files, F2Ui used in 84 files. Causes found
  centrally, not per window: (1) no colon anywhere — only 39 of
  ~7,900 catalog strings per language end with one; (2) label margin
  was wiped to (0,0,0,2) by ApplyFormGridSpacing, so label text
  touched its field (0px horizontal) while the fixed/clamped label
  column (108 token, 72..152 clamp, XAML 108/128/136 columns) left
  short labels far from the column's start edge; (3) plain-grid
  normalization bailed out entirely when any child contained a
  table, so card windows with a units/lines grid below (MatCard
  136px label column, WhsWin 108px) never got measured; (4) hidden
  (collapsed/tab) labels counted in the measurement; (5) section
  Border/GroupBox padding (PaddingCard 16) and root margins up to
  14/16 were never capped, so top/bottom sections stayed large even
  with Auto rows; (6) F2Ui/BaseWin field margin was 1px, and
  non-form panels kept vertical margins of 3..16px between field
  rows (760 cs + 202 xaml Thickness values with vertical > 2,
  including print/designer surfaces that are not field rows).
- Template-similarity classification (Man quality gate): the 95
  RptBase reports share one shell by design — that is legitimate
  only where each report's own filters/columns/totals follow its
  purpose; reports whose filter set is the generic period+search
  set with no purpose-specific filter are a named gap family for
  the report cycle, not closed by this layout pass. Likewise
  card windows built from the same label/field grid are one family;
  their purpose-specific fields/columns/buttons and full
  UI/DB/posting/persistence cycle are per-window acceptance, never
  proven by this density pass. This change fixes layout centrally
  and names the rest as gaps; no window is called finished here.


### Per-family purpose gate (Man 2026-12-30, applied to this pass)

No window is built or called finished without its own research:
what the window is for, how Microsoft/Dynamics, Odoo, ERPNext,
Al-Ameen, Phenix and GitHub patterns do it, which fields/columns/
bottom buttons its purpose needs, its workflow, posting and
downstream reports — then the best choice in ShouTech identity.
For this density pass the touched families were reviewed against
that gate before committing:

| Family | Purpose | Fields/columns that must follow purpose | Bottom buttons | Verdict for this pass |
|---|---|---|---|---|
| Reports (95 RptBase) | Read/filter/print a defined dataset; never edit it | Purpose-specific grouped filters on top (period from/to stacked), report's own columns, totals/status below the table | Preview / Print / Close only — no New/Edit/Delete (existing IsReportWindow contract, verified in BaseWin/RptBase) | Layout only: filter/totals/action framing shrunk, table star. Generic-filter reports remain a named gap family above. |
| Invoice/voucher entry | Post a document: header party/warehouse/accounts, lines, totals | Compact header band, dominant lines grid, compact totals band (InvoiceWin Auto/Star/Auto verified) | New/Edit/Delete/Cancel + Preview/Print + Close, Save while editing | Layout only: action-bar framing 8px -> 2px; header/totals already Auto. Posting/persistence cycle is its own acceptance, not claimed here. |
| Cards (item/account/customer/...) | Maintain one master record and its sub-tables | Identity fields beside labels, purpose sub-grids (units, balances) below | New/Edit/Delete/Cancel/Close, no Print on cards | Layout only: plain-grid label measurement now reaches cards with a sub-table (MatCard/WhsWin cause). Per-card field completeness is its own gate. |
| Tools/dialogs (options, designers, prompts) | One task, essential actions only | Task fields only, no fake entry template | Real essential actions + Close, OK/Cancel for prompts (existing Tool kind; DlgSvc prompt label now colon + 2px) | Layout only; no New/Edit/Delete injected. |
| Startup/shell (ComWin/LogWin/Lang/StpWiz/MWin/SplWin) | Company/login/language/shell, outside BaseWin | Their own purpose fields | Their own actions | Named residual: not covered by the central pass, not claimed. |

Everything below is the earlier study history; where it
conflicts with the contract above, the contract wins.

---

## 1. The core rule — the Phenix alignment rule

Modelled on Phenix ERP v10 form layout (and consistent with Al-Ameen V10,
ERPNext, Odoo and Windows 11 Fluent forms):

1. **One shared column grid per form.** Every form is a single grid whose
   columns alternate *label / field / label / field …*. Field edges align
   vertically across **all** rows of the form.
2. **Rows subdivide the same total width proportionally.** A row with two
   fields splits the form width into two equal halves; a row with one field
   spans both halves. Boundaries always coincide with the rows above and
   below — no ragged, independently-sized fields. The span scheme is
   *full / half / third / quarter* of the form width, expressed as pair
   spans (`spanPairs` in code).
3. **Field groups are proportional to each other.** The same pair scheme
   repeats in every group of a window (header group, totals group, filter
   group), so the whole window reads as one harmonious grid.
4. **Labels sit BESIDE their fields** — in the aligned label column, never
   above the field. Label column width is one token for the whole app.
5. **Buttons align to the same grid edges where practical**; the bottom
   command bar rules are unchanged (bottom of window, standard height and
   minimum widths, primary action widest).

Under RTL (Arabic) the grid mirrors automatically: label columns and field
columns swap sides with `FlowDirection`, because no layout depends on fixed
left/right positioning.

---

## 2. The standard (tokens)

All tokens live in the existing central design system
(`Themes/VisuId.xaml`, consumed by `App.xaml`, `Views/BaseWin.cs`,
`Services/VisuId.cs`) — primitives → semantic → component, no parallel
theme system.

### 2.1 Central input and button heights

| Token | Value | Meaning |
|---|---|---|
| `FieldHeight` | **24 Arabic / 22 other at 11pt (minimum)** | Dynamic minimum height of every single-line TextBox, ComboBox, DatePicker and PasswordBox; measured from font + language (owner 2026-12-25), content may grow past it |\n| `ControlHeight` | **24 Arabic / 22 other at 11pt** | Height of standard buttons and chrome controls |
| `SmallControlHeight` | 24 | Compact button variant — grid pager buttons and dense toolbars |
| `TouchControlHeight` | 40 | POS touch surfaces only |

Before this pass the central styles disagreed with themselves: the `Visu*`
styles used 32 while the `App*` styles used `AppTextInputHeight` 36,
`PrimaryButtonHeight` 38 and `SecondaryButtonHeight` 34. Single-line inputs carry the dynamic `FieldHeight` minimum (24 Arabic / 22 other at 11pt, measured from the real font/language/text and growing with it) throughout all windows, including startup dialogs; table rows and headers are 24px Arabic / 22px other at 11pt, scaling with the grid font; the menu bar font is 14 over the 11pt ribbon so inline editors fit without clipping.

### 2.2 Buttons

| Token | Value | Meaning |
|---|---|---|
| `ButtonMinWidth` | 88 | Minimum width of every standard button |
| `PrimaryButtonMinWidth` | 100 | Minimum width of the primary action (Save/Post/OK) — always ≥ secondary |
| `SecondaryButtonMinWidth` | 88 | = `ButtonMinWidth` |

Rules: bottom command bar stays at the bottom; buttons in a bar are
separated by an 8px gap; dialog button groups are equal-width; the primary
action uses `PrimaryButtonStyle` and the primary minimum width.

### 2.3 Form grid

| Token | Value | Meaning |
|---|---|---|
| `FormLabelWidth` | 120 | The label column width — one width for every form in the app |
| `FormLabelColumnWidth` | GridLength 120 | XAML form of the same |
| `MarginFormLabel` | `0,0,0,4` | Label cell margin; keeps a visible 4px vertical row gap |
| `MarginFormField` | `0,0,0,4` | Field cell margin; keeps a visible 4px vertical row gap |

Code windows build forms **only** through the central helpers:

- `BaseWin.CreateFormGrid(pairs)` — creates the alternating
  label(120)/field(*) grid.
- `BaseWin.AddFormField(grid, row, pair, key, control, spanPairs = 1)` —
  side label (text from the Lang key, secondary brush) + field; applies the
  central style by control type (TextBox → `VisuTextBoxStyle`, ComboBox →
  `VisuComboBoxStyle`, DatePicker → `Win11DatePickerStyle`, PasswordBox →
  `VisuPasswordBoxStyle`) and the standard field margin.
- `BaseWin.AddFormField(labels, grid, …)` — same, for windows that keep a
  label list for re-localization.
- `BaseWin.AddFormElement(grid, row, pair, control, spanPairs = 1)` —
  self-captioned controls (CheckBox) placed in the field cell, label cell
  left empty so edges stay aligned.
- `F2Ui.CreateFormGrid/AddField/AddElement` — the same helpers for the
  F2-window family (labels registered in the window's list).

**The central label contract.** A form label's geometry is owned by the
central styles, never by a window: `VisuTextBlockLabelStyle` (TextBlock —
what XAML forms use and what `AddFormField` applies) and `VisuLabelStyle`
(Label control), both in `Themes/VisuId.xaml`. Applying one guarantees:
the label occupies the `FormLabelColumnWidth` column beside its field;
its text aligns to the **reading-start edge of that column** — Left in
LTR, Right in RTL — which is the edge adjacent to the field, so the label
rests a few pixels from its field in both directions; the alignment is
resolved from the window's live `FlowDirection` by the style's data
triggers (never hardcoded per window); the label is vertically centered
on its field and ellipsizes inside its column instead of overflowing it.
Cell spacing stays with the margin tokens above (`MarginFormLabel` /
`MarginFormField`). A window must not define a local form-label style —
the one time a window carried its own copy (MatCard), the copy inverted
the RTL trigger and pushed Arabic labels to the far edge of their
columns; MatCard now uses the central style like every other form.

Fields carry **no Width/Height of their own** inside a form grid: height
comes from the central style (32), width from the star-sized column.

### 2.4 Field width classes (non-grid contexts only)

For standalone fields (filter bars outside a grid, search boxes, dialogs):

| Token | Value | Use |
|---|---|---|
| `FieldWidthTiny` | 80 | Page numbers, tiny codes |
| `FieldWidthShort` | 120 | Codes, dates, short amounts |
| `FieldWidthMedium` | 180 | Names, combo boxes |
| `FieldWidthLong` | 240 | Long names, paths |
| `FieldWidthWide` | 400 | Addresses, login card, wide text |
| `MultilineFieldHeight` | 64 | Notes/description editors (the one sanctioned non-32 field height) |

### 2.5 Spacing rhythm

The pre-existing 4/8 scale is the only rhythm: `Spacing0..10` =
0/2/4/6/8/12/16/20/24/32/40, `PaddingWindow` 16, `PaddingCard` 16,
`MarginSection` `0,0,0,16`, `MarginField` `0,0,0,8`. Form rows breathe
through `MarginFormField` (bottom 8); button gaps are 8.

### 2.6 Report filter scheme

All reports share `RptBase`'s filter area: ONE 3-pair form grid; filters
flow row by row (filter *i* → row *i*/3, pair *i*%3), so every report's
filters have identical proportions and aligned edges.

### 2.7 Window sizing — the 50% rule

Owner rule (2026-11-17): *"Ribbon windows must be smaller than or equal
to 50% of the screen, or of the main window when it is full-screen."*
Only the main shell window (MWin) is meant to fill the screen. Every
child window (all `BaseWin` windows) opens at most **half the work area
in each dimension**: at load, `BaseWin.ClampToWorkArea` caps width at
50% of the work-area width and height at 50% of the work-area height
(`WorkAreaSizeCapFraction`). A maximized shell fills the work area, so
the work-area halves are also the main-window halves — one computation
implements both halves of the rule. The same pass pulls any off-screen
position back inside, so no window opens with its bottom command bar
out of reach. The cap is a load-time trim, not a limit: no
`MaxWidth`/`MaxHeight` is set, the user can resize larger or maximize
freely, geometry persistence keeps the size they leave, and the trim
re-applies on the next load only if that size still exceeds the cap.
Windows smaller than the cap are never grown. One exception: a window
is never shrunk below its declared `MinWidth`/`MinHeight`, so a window
whose minimum exceeds the cap opens at its minimum instead — the
acceptance sweep catalogues those windows, and reducing their minimums
is a separate layout pass. (This rule supersedes the earlier
work-area-minus-24-DIP comfort-margin cap.)

---

## 3. Audit findings (before the pass)

Measured across all windows on main @ `05d9296`:

**Code-built windows (C#)**
- **137** input initializers with a fixed `Height` — 128 × `Height = 26`,
  6 × 28, 1 × 34, 1 × 40, 1 × 48.
- **143** initializers with a fixed `Width` across 24 files.
- **Two competing per-window button helpers**: 16 files with
  `StyleButton` family A (MinWidth 76 / Height 28 / Padding 9,3) and
  13 files with family B (MinWidth 92 / MinHeight 32), plus one-off
  variants (MinWidth 72/82/90/105/112, heights 28/30/34/36/38).
- **~35 windows** built fields with a private `Labeled()` helper that
  stacks the label **above** the field in a WrapPanel/StackPanel — every
  field independently sized, no shared edges.
- Spacer `TextBlock`s with `Width = 25/30` used as horizontal gaps.
- Central split-brain: `Visu*` styles at 32 vs `App*` styles at 36/38/34
  (see §2.1).

**XAML windows (21 files, DatWin excluded)**
- **68** numeric `Height` attributes on input controls (values 22–130),
  **42** numeric `Width` attributes, **4** window-local input styles with
  their own heights (MatCard `FieldBox`/`FieldCombo` 30, StpWiz wizard
  styles 26/28, LogWin login styles 34, AccCard nav style 44).
- Label columns at 55/78/80/105/145 — a different width in almost every
  window; AccCard's header strip alone used three (78/55/55) plus a fixed
  100px field among star fields.
- StpWiz (setup wizard) was fully label-above on all four pages.

**Deliberately not counted as violations:** window sizes, DataGrid column
widths, print page sizes (A4 794×1123), icon/glyph sizes, image previews.

---

## 4. Per-window results

Legend: **Grid** = converted to the Phenix form grid (side labels, aligned
edges). **LA→S** = had label-above layout, converted to side labels.
**Norm** = sizes normalized to tokens/styles without layout change.

### 4.1 Central

| File | Change |
|---|---|
| `Themes/VisuId.xaml` | Divergent height tokens pinned to `ControlHeight` 32; added `ButtonMinWidth`, `FormLabelWidth`/`FormLabelColumnWidth`, `FieldWidth*` classes, `MultilineFieldHeight`, `MarginFormLabel`/`MarginFormField` |
| `App.xaml` | `PrimaryButtonStyle` padding normalized to `16,0` |
| `Services/VisuId.cs` | `ResolveMetric` + static accessors for all size tokens |
| `Views/BaseWin.cs` | `CreateFormGrid` / `AddFormField` (×2) / `AddFormElement` / `ApplyFieldStyle` form helpers |
| `Views/F2WinUi.cs` | Mirrored form helpers for the F2 family; `StyleButton`, `BottomBar`, `StatusBar` normalized |

### 4.2 Code-built windows

| Window | Result |
|---|---|
| CstCard, BnkCard, RepCard, CcCard | **Grid, LA→S** — 3-pair editor grids |
| CurCard | **Grid, LA→S** — 1-pair side-card grid |
| JrnWin, CshWin, ChqWin, OrdWin, MfgWin | **Grid, LA→S** — 4-pair header grids |
| InvoiceWin | **Grid, LA→S** — header groups + totals groups rewritten to side-label cells; forced 24px heights removed; notes → `MultilineFieldHeight` |
| BarWin | **Grid, LA→S** — 1-pair grid |
| DocSearchWin | **Grid, LA→S** — 4-pair filter grid |
| GroupManagerWin | **Grid, LA→S** — 4-pair editor grid |
| BankRecWin, ActivityLogWin, FinancialAnalysisWin, RepostWin | **Grid, LA→S** — filter grids via F2 helpers |
| ChangePasswordWin | **Grid, LA→S** — 1-pair grid |
| CloseCashWin | **Grid, LA→S** — 4-pair grid |
| CustomReportsWin | **Grid, LA→S** — key row + designer grids (column-info editor keeps its 90px content height, §5) |
| SupportWin | **Grid, LA→S** — 1-pair grid (message body keeps 110px content height, §5) |
| ProjWin | **Grid, LA→S** — both editors, 1-pair grids |
| AssetWin | **Grid, LA→S** — editor, 13 fields, 1-pair grid |
| DeliveryDeskWin | **Grid, LA→S** — editor + settle editor, 1-pair grids |
| InstallmentsWin | **Grid, LA→S** — editor + collect editor; search bar → 2-pair grid |
| LoyaltyWin | **Grid, LA→S** — editor, 1-pair grid |
| DefManagerWin | **Grid, LA→S** — dynamic editor rebuilt as a 1-pair form grid (one row per descriptor column) |
| PayRecWin | **Grid, LA→S** — selector row → 3-pair grid |
| ChqListWin | **Grid, LA→S** — filters → 3-pair grid |
| PartyManagerWin | **Grid, LA→S** — filter → 1-pair grid |
| PartySearchWin | **Grid, LA→S** — search form → 2-pair grid |
| PosCheckoutWin | **Grid, LA→S** — document/customer/payment rows → form grids; primary button → `PrimaryButtonStyle` + `PrimaryButtonMinWidth` |
| OrderTrackWin | **Grid, LA→S** — filter → 3-pair scheme (pair 0) |
| RptBase (+ ~40 report windows) | **Grid, LA→S** — filter bar → shared 3-pair grid (§2.6); toolbar buttons normalized; the ComboBox/DatePicker Border-wrapper hack removed in favour of the central styles |
| CcListWin, MfgListWin | **Norm** — pure list windows; button helpers normalized |
| BcdDesWin, BcdGenWin | **Norm** — designer tools; labels were already beside fields; widths snapped to `FieldWidth` classes, buttons normalized |
| CashDrawerOptionsWin | **Norm** — combo/button heights removed, MinWidths tokenized |
| WhsWin code dialogs (stock count, transfer, MatMergeWin) | **Norm** — all `Height = 28` removed from styled controls, button MinWidths tokenized, lookup buttons → `ControlHeight` squares |

### 4.3 XAML windows

| Window | Result |
|---|---|
| AccCard | **Norm** — header strip + main form label columns → `FormLabelColumnWidth`; fixed 100px field → star; heights 28/29 removed; buttons tokenized; description → `MultilineFieldHeight`; nav style height → `ControlHeight` |
| ComWin | **Norm** — label columns 145 → token; button heights 32/36 removed (styles supply 32); notes `MinHeight` → `MultilineFieldHeight`; OK/Cancel columns → `PrimaryButtonMinWidth` |
| MatCard | **Norm** — `FieldBox`/`FieldCombo` heights → `ControlHeight` token; label columns 80 → token; utility buttons → `ControlHeight` squares; notes → `MultilineFieldHeight` |
| StpWiz | **Grid, LA→S** — all four pages restructured from label/field row pairs to 2-pair side-label form grids; wizard styles → `ControlHeight`; nav buttons → MinWidth tokens |
| LogWin | **Norm** — login styles' height 34 → `ControlHeight`; field panel → `FieldWidthWide`; field widths removed (stretch) |
| WhsWin | **Norm** — combo height removed; notes → `MultilineFieldHeight`; auto-code box → `FieldWidthShort`; button MinWidths tokenized |
| BinWin, BkpWin, RestoreCoWin, PrmWin | **Norm** — fixed button Width/Height → MinWidth tokens (primary → `PrimaryButtonMinWidth`) |
| Lang, SerWin, MatDirWin, MatGroupWin, CoaWin, ColChsWin, ClsWin | **Norm** — stray heights removed; MinWidths tokenized; move buttons → `ControlHeight`; specs → `MultilineFieldHeight` |
| Modules/ReportGridVw | **Norm** — pager buttons → `SmallControlHeight` squares |
| SplWin, Modules/DashVw, Modules/ModuleWorkspaceView | Already conforming — no sized input controls |
| MWin | Shell — the ribbon is shell chrome styled by `Themes/ShRibn.xaml` (out of scope per brief); MWin.xaml contains no sized input controls |

### 4.4 Already conforming (no changes needed)

AddonsWin, CalculatorWin, CompressInvoicesWin, HelpWin, LicenseWin,
MaintenanceWin, PosSyncWin, RolloverWin, UpdatesWin — F2-family windows
whose only sizes were window geometry; they inherit the normalized
`F2Ui.StyleButton`/`BottomBar` and the central styles.

---

## 5. Exceptions (deliberate, documented)

| Window / element | Why it is not on the standard |
|---|---|
| **PosWin** | Touch POS terminal surface with its own deliberate proportions (48px scan field at 20pt, 38–54px touch buttons via one `MakeButton` helper, 320px summary rail). Forcing the office-form standard would break its touch purpose; it stays on the `TouchControlHeight` family. |
| **DatWin** | Excluded by the brief — being rebuilt on a separate branch; it will inherit these central tokens when that lands. |
| CustomReportsWin column-info editor (90px), SupportWin message body (110px) | Content editors, not form fields — a message/report body needs more than the 64px notes height. Kept as content heights. |
| PartySearchWin / InstallmentsWin search buttons | Sit beside the filter grid (docked right, top-aligned) as the filter's search trigger — pre-existing placement kept; sizes are standard. |
| BcdDesWin / BcdGenWin | Barcode designer tools — fields already side-labelled in tool panels; widths snapped to the `FieldWidth` classes instead of grid conversion. |
| Report Top-N `Limit` filter, grid column widths, window sizes, print sizes | By design (ranked report parameter / data presentation / geometry), not form proportions. |

---

## 6. Gates (all run on this branch)

| Gate | Result |
|---|---|
| Full solution build `--no-incremental` | **0 errors** |
| Warnings vs fresh build of base `05d9296` | **67 = 67 — 0 net-new, 0 net-gone** (multiset diff by file/rule/message) |
| `tools/audit_window_context.py` | **Exit 0** (71 windows, 0 window-level FlowDirection pins) |
| Resource sweep (Static/DynamicResource refs vs defined keys, mine vs base) | **0 new missing keys** (same 2 pre-existing sweep artifacts in both; +11 defined keys = the new tokens, +7 references) |
| Lang catalogs | Untouched — no new keys needed; parity as on main |
| Final greps | No `Labeled(` helpers remain anywhere; no input `Height = 26/28` remains in code outside the documented PosWin exception |


---

## Window opening proportions (2026-12-30)

# Window opening proportions (2026-12-30)

Live defect: every window opened too big and too wide (item-card
photo, company mo3tamad). Man then hand-resized the item card to
about half the screen width, full height, and said «يكفي هكذا»
(enough like this) — that photo is the acceptance proportion.

## Comparison (functional reference only, ShouTech identity kept)

- Al-Ameen / Phenix card windows (item, customer, account cards):
  fixed, content-sized dialogs well under full screen; the card
  does not stretch to the monitor, fields keep working widths,
  and only document/report windows with a lines table open wide.
- Windows dialogs (Win32/WPF guidance): size to content, centre
  on screen, never exceed the work area; saved geometry is
  validated/clamped against the current work area instead of
  trusted blindly after a monitor or policy change.
- Excel/Office document windows are the wide exception because
  the grid is the document — the same split ShouTech applies:
  grid-dominant windows wide, cards content-sized.

## Root cause found

`IsGridDominantWindow` counted ANY DataGrid, including the small
units grid inside the item card's tab pages, so every card was
forced to the 84% x 86% grid floor; saved oversized geometry
then won over every cap on reopen.

## Contract (WindowOpenPolicy.OpeningSize, enforced in BaseWin)

| Family | Opening width | Opening height | Saved oversized |
|---|---|---|---|
| Card | about 50% of work area (cap 52%, max target 980) | declared content, cap 94% | clamped to caps; saved maximized reopens normal; saved narrower kept |
| Grid (invoice/voucher/report/entry list, table outside tabs) | floor 78%, cap 88% | floor 84%, cap 92% | clamped to caps |
| Entry/tool | cap 62% | cap 88% | clamped; saved maximized reopens normal |
| Exempt (owner asked large: items directory, full-owner) | declared, trimmed to work area | declared, trimmed to work area | trimmed to work area |

Cards are never grid-dominant; the dominating table must sit
outside tab pages. Form fields cap at 480px instead of
stretching across a wide window. Windows open screen-centred;
free resize/maximize after opening is untouched, and the next
open clamps an oversized saved size back to the family cap.

Declared-size audit 2026-12-30: 17 XAML windows declare Width
(median 780; widest shell 1200, DatWin 1180, PrmWin 1120,
AccCard 1020 — all now family-capped at open); code-built
windows declare up to 1360 (POS touch surface, exempt by its
own sizing) and 1180 for several grid windows (grid-capped).

Proof owed: Man's Windows run — item card opens about half
width, invoice/report open wide with the table dominant, an
old oversized saved size reopens clamped.
