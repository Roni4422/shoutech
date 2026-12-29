# Field Density Audit — 2026-12-29

## Owner requirement

Keep the vertical distance between consecutive fields in window header forms and lower editor/totals sections at **2 WPF device-independent pixels**. Reclaim vertical space for the primary DataGrid without reducing the 22px single-line field height, hiding required fields, shrinking touch targets, or breaking RTL/LTR.

## Source findings

- All ordinary work windows derive from `BaseWin`; its `OnBaseLoaded` pipeline applies the shared compact-field pass, and repeats it after a live language change.
- Shared form grids already receive a 2px bottom margin per row from `ApplyFormGridSpacing`. The central `FormFieldMargin` helper, however, still declared 1px, which made the contract internally inconsistent.
- The compact-field pass treated every multi-child panel as a horizontal composite. That removed vertical margins from fields stacked in a vertical `StackPanel` (notably the invoice tax-system selector above its tax-code lookup), and from fields arranged in separate rows of ordinary untagged grids. This was a real gap in the central rule.
- Invoice lookup buttons were 26px high while the central input height is 22px, causing lookup cells to determine a taller row than the input itself.
- Invoice footer totals are already built as shared form grids with 2px row margins. The invoice header uses a 3-pair shared grid; its less-used details remain collapsed in the existing Expander. The two tax controls intentionally remain stacked because each is a separate field and the header's three-column cell is too narrow to safely place both side-by-side in localized layouts.

## Implemented source corrections

1. `BaseWin.FormFieldMargin` now uses 2px, matching the live shared-grid spacing.
2. The compact-field pass now distinguishes horizontal composites from vertically stacked controls and multi-row grids:
   - Horizontal `StackPanel` composites and same-row grid composites receive no extra vertical margin.
   - Vertical `StackPanel` fields and fields in separate grid rows retain the 2px gap.
   - This preserves compact lookup controls without collapsing independent form rows.
3. Invoice lookup buttons now match the 22px field height.

## Scope and exceptions

- The central rule applies to ordinary `BaseWin` work windows, including header forms, search/filter forms, and lower editor/totals forms.
- POS touch surfaces keep their deliberately larger touch sizing.
- Startup/about windows that opt out of ordinary work-window behavior retain their specialized setup layout.
- Major section boundaries, panel padding, and command-bar spacing are not reduced to 2px. The 2px value is for adjacent fields/rows, not unrelated sections or buttons.

## Benchmark decision

- **Microsoft WPF:** WPF margins are additive, so margins on adjacent elements can unintentionally double the visible gap. The correction centralizes one vertical gap per independent row and avoids stacking margins inside horizontal composites. Microsoft's WPF layout guidance also recommends using the parent Grid/row structure and margins deliberately rather than arbitrary fixed spacing.
- **Windows form guidance:** modern Windows form guidance uses larger 24px spacing for spacious touch-oriented forms; the older desktop UX guidance uses about 7px between related controls. Those are not directly suitable for a dense accounting-entry header. ShouTech retains 22px controls and uses 2px only between tightly related field rows, while keeping larger gaps between unrelated sections.
- **Al-Ameen ERP v10 / Phenix ERP v10:** the project UI studies identify dense side-label data-entry forms and compact schedules as the desktop reference. The adjustment follows that density goal without copying their screen layout.
- **ERPNext / Odoo:** their forms group fields into sections and keep a visible distinction between fields and sections. ShouTech preserves section hierarchy while tightening only intra-form row spacing.

## Validation status

Static source inspection confirms the central 2px path and the invoice lookup sizing edits are present in the working branch. No build, automated tests, or Windows visual checks were run, in line with the owner's instruction to defer tests. Required visual verification remains Arabic RTL and English LTR at normal and reduced window heights, including invoice header, invoice totals, Installments, customer/supplier cards, vouchers, filters, and representative report filters.


## Follow-up correction — preserve section boundaries

A second pass found that the earlier compact-field traversal also rewrote the top/bottom margins of every child in any panel containing a field. That could unintentionally collapse margins belonging to the header/footer containers and major sections, not just the field rows. This broad panel-wide normalization has been removed from `BaseWin`.

The final behavior is narrower:
- Each independent field receives its 2px row gap.
- Horizontal lookup/composite fields stay tight.
- Existing parent-panel margins and padding are preserved, so the header, main grid, footer, and separate sections keep their intentional boundaries.
- Shared form grids continue to assign their 2px row gap centrally.

This correction follows WPF's parent/child layout model: margins and padding belong to individual layout relationships, so field compaction must not rewrite container spacing globally. Microsoft reference: https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/alignment-margins-and-padding-overview and https://learn.microsoft.com/en-us/dotnet/desktop/wpf/advanced/layout.


## Shared F2 form helper alignment

The audit also found a second shared form builder, `F2Ui`, used by the F2 operational windows. Its labels and controls were still assigned 1px row margins, and its compact-height helper set 26px fields despite the central 22px token. It is now aligned with the same contract: 2px vertical row spacing and the shared `FieldHeight` resource (22px). This keeps installment, payment-reconciliation, project, and other F2 editor forms consistent with the BaseWin form builder.


## Data-exchange approval dialog

A modal created directly inside `DatWin` bypasses the BaseWin visual-tree pass. Its approver username/password controls were 28px high with larger vertical gaps. The dialog now reads the shared `FieldHeight` resource (22px, with a 22px fallback), uses the compact field padding and 2px row spacing, and keeps the multiline import preview and approval-reason area taller. The larger gap separating the preview from the credential-entry section remains intentional.


## Shared document-header vertical padding

The shared `F2Ui.HeaderHost` used by cash receipts/payments and journal vouchers had 4px of vertical padding above and below the fields. It is now 2px on each edge while retaining 6px horizontal padding and the 3px separation beneath the header. This saves vertical space without collapsing the boundary between the header and the entry grid.


## Window coverage pass

Reviewed the XAML-backed window code-behind classes across the main card, warehouse, setup, data-exchange, account, category, and reporting surfaces. The window classes inspected derive from `BaseWin`; embedded `UserControl` surfaces (such as the account-card panel and dashboard/report views) are hosted inside those windows and therefore participate in the same visual-tree pass. The warehouse stock-count and material-merge dialogs also derive from `BaseWin`. The only input-bearing dynamically-created modal found in this pass that bypassed BaseWin was the data-exchange approval dialog, now explicitly aligned above. The warehouse toast is display-only and has no input fields.

This is a source-level coverage review only. Windows DPI scaling, live language switching, and rendered RTL/LTR layouts still require desktop visual verification.

