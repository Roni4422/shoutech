# Legacy report source archive — v3 baseline

This directory preserves report-window implementations that existed before report consolidation.

## Preservation rules

- These files are historical source snapshots only. They are outside the application compile glob and do not create duplicate runtime types.
- Active source files remain in their original locations until an equivalent report definition, filter set, row lineage, context menu, permissions, and output behavior are implemented and verified in the unified report host.
- No report data, company database, report execution history, saved user layouts, or custom report definitions are deleted by this archive.
- This archive is not a substitute for report execution-history snapshots. Historical outputs must be stored separately with filter values, definition version, company, user, execution time, totals, and export/print events.
- Do not remove old launch routes until the unified host supports the same report key and passes parity checks.

## Archived source files

| Snapshot | Original source | Scope |
|---|---|---|
| SalRpt.cs | app/Views/SalRpt.cs | Sales and operational report windows |
| HrReports.cs | app/Views/HrReports.cs | HR and payroll report windows |
| TaxReportWin.cs | app/Views/TaxReportWin.cs | Tax summary, register, and withholding report |

## Consolidation gate

A legacy report may be retired from normal navigation only after:
1. Its report key is registered in the unified report catalog.
2. Its report-specific filters, columns, totals, sorting, and export/print behavior are preserved.
3. Row drill-through and report-specific right-click actions are implemented with permission checks.
4. Company/database/theme/language/direction context is inherited from the main window.
5. Functional and regression tests pass against the legacy behavior.

The current RptNav routes are intentionally retained as a safety fallback until that gate is met.
