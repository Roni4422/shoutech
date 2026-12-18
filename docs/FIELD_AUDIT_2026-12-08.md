# Interface + field/cell database-linkage audit (2026-12-08)

Owner question: what about developing the program interfaces and
ensuring every table cell and every input field is linked to the
database? This audit was run before final synchronization/CI
sign-off, on `reduce-latest-2026-12-04`.

## Method

New standing gate `tools/fldcheck.py` inventories the whole
window surface (215 windows) and fails on any suspect:

1. XAML inputs must carry a Binding, be referenced from
   code-behind, or be read-only display.
2. XAML DataGrids must have a bound ItemsSource or code
   reference; XAML grid columns must carry a Binding.
3. Code-declared input/grid/button fields in `app/Views` must
   have a functional reference beyond declaration and layout
   (value read/write, event wiring, ItemsSource, helper argument
   such as Parse/Pick/SelectedTag, service call argument).
4. Code-created grid columns must bind in their initializer;
   the central `F2Ui.TextCol` helper binds its path by
   construction.
5. Editable fields must be read back (value read, helper
   argument such as Parse/TryInt/Num/FormatDate, or change
   event) unless marked read-only/disabled display. A write-only
   editable field is UI-only data loss and fails the gate.

Transient inputs (search boxes, report filters, calculator and
tender-math fields, bank-import column mapping) are wired to
database queries or posting math; entry fields persist through
their window's save/post path to services/repositories with
SQLite + PostgreSQL migrations, per the complete-pillars rule
proven stage by stage (docs/*_STAGE*_2026-12-08.md). Display-only
ListBoxes (license info, recalc results) are outputs.

Interface professionalism was re-audited with the existing
gates: `rtl_audit` (215 windows, 206 central, 9 manual, 0 pins),
`audit_new_look`, `main_dashboard_audit`, `verify_screenfit`,
`audit_schedules`, `btncheck`, `audit_window_context`,
`errcheck`, `engcheck`, `devfence`, `migcheck` — all pass.

## Counts (all linked, zero suspects)

| Surface | Total | Linked |
|---|---:|---:|
| XAML inputs | 245 | 245 |
| XAML grids | 7 | 7 |
| XAML grid columns | 27 | 27 |
| Code TextBox fields | 570 | 570 |
| Code ComboBox fields | 174 | 174 |
| Code CheckBox fields | 148 | 148 |
| Code DatePicker fields | 70 | 70 |
| Code PasswordBox fields | 5 | 5 |
| Code DataGrid fields | 138 | 138 |
| Code ListBox fields | 11 | 11 |
| Code Button fields | 648 | 648 |
| Code grid columns | 175 | 175 |
| Editable fields read back | 931 | 931 |
| Read-only display fields | 31 | 31 |

## Gap found and fixed

`BarWin` barcode-type combo offered a single "Code 128" item and
its selection was never read — an editable field whose value
went nowhere. Code 128 is the only symbology the engine
renders, so the field is now a fixed disabled display; it can no
longer pretend to be a choice that printing ignores. Every other
write-only suspect proved to be read-only display (invoice
totals, accumulated depreciation, converted party, match
details, quality message, counted cash, design extension) or
read through a helper (TryInt/Num/FormatDate/SelectedTag).

Spot-verified end to end: customer-card contact/address/branch
grids bind TwoWay to collections loaded from and saved through
MasterCardService with diff-delete; invoice/voucher schedules
bind line collections that post through the posting core;
options fields read back into persisted settings with named
consumers; report filters feed posted-basis report queries.

## Honest limits

This is a static linkage audit plus the stage gates; it proves
no field/cell is UI-only in code. It does not replace Man's
Windows click-through: typing in every window on Windows,
Arabic/English visual check, printer output, and live
PostgreSQL remain owed after synchronization + CI. If a field
misbehaves there, it is a defect to fix, not a completed claim.
