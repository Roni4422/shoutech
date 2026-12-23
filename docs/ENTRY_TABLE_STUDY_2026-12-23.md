# Entry tables (Excel-like) — study 2026-12-23

Sources: Telerik RadGridView keyboard command provider + keyboard
support; Syncfusion SfDataGrid editing/selection docs.

Best pattern found, implemented centrally in `app/GrdTbB.cs` for
every table without exception:

- Single click / arrow arrival enters edit immediately (EditTrigger
  OnTap equivalent); no double-click activation.
- Editor text is SelectAll on entry, so typing replaces at once
  (EditorSelectionBehavior.SelectAll); caret visible in the cell.
- Enter = CommitEdit + move horizontally (Man override, not
  Excel's move-down) + BeginEdit on the next cell; at the last
  column it wraps to the reading-start column of the next row.
- Arrows move cell-by-cell in all directions and begin edit on
  arrival; read-only tables navigate/select without writing.
- Cell borders only, no outer frame, no inner editor borders.
- First column of entry tables is a name search cell (not combo):
  partial text brings the unique match or opens search, filling
  the row. MatCard units table is an ordinary entry table under
  the same rules; unit cell searches existing units or accepts a
  new unit typed as-is.
