# ShouTech Intelligence Center
## Competitive gap analysis and implementation roadmap

**Baseline:** repository branch `v3`, reviewed 2026-12-28  
**Status:** strategic requirements and code-based gap assessment; not a claim of visual acceptance or release readiness.

## 1. Executive decision

Build a separate **ShouTech Intelligence Center** for executive and financial analysis. Keep the existing main landing screen calm and uncluttered; its split-flap clock and daily information remain as designed. The Intelligence Center should be a role-aware, multi-page analytical workspace, not a replacement for the home screen.

The implementation must reuse the existing pivot and financial metric foundations. Do not create a second pivot engine or treat planned AI documentation as shipped functionality.

## 2. Competitive benchmark

| Product | Publicly documented strengths relevant to ShouTech | Implication |
|---|---|---|
| Microsoft Dynamics 365 Business Central 29.1 (Nov 2026) | Role Centers, profile personalization, list Analysis Mode, Power BI reporting and drill-through | Role-based landing pages, saved analytical layouts, and navigation from KPI/chart to source records |
| Odoo 19 | Interactive dashboards, live spreadsheet-linked data, global filters, pivot/graph views, drill-down, multi-company dashboard improvements | Cross-module dashboards with shared filters, configurable chart types and source navigation |
| ERPNext 16 (v16.64.1 release dated 24 Dec 2026) | Accounting dashboards and reports covering receivables, payables, profitability, taxes, ledgers and statements | Complete finance coverage and clear accounting report paths |
| Al-Ameen ERP 10 (public docs show 10.1.79.764, updated 1 Dec 2026) | Smart Reports, saved workspaces, pivot/chart/grid panels, conditional formatting, financial statement dashboards, period comparisons and ratios | Strong local-market benchmark for practical financial dashboards and user-configurable report workspaces |
| Phenix ERP 10 | Public materials describe themes, detachable/multi-window workflows, table resizing, dashboards, charts, custom/pivot reports and Power BI integration | Polished desktop workflow, responsive tables, configurable dashboards and flexible reporting |
| SAP Business One 10.0 Web Client SP 2611 | Fiori-style UX, analytical tiles, chart-to-list breakdown, date filtering and export | Consistent enterprise UI and actionable analytics from overview tiles |

Public references:
- Microsoft Business Central 2026 release wave 1: https://learn.microsoft.com/en-us/dynamics365/release-plan/2026wave1/smb/dynamics365-business-central/
- Business Central Analysis Mode: https://learn.microsoft.com/en-us/dynamics365/business-central/analysis-mode
- Business Central profiles and role centers: https://learn.microsoft.com/en-us/dynamics365/business-central/ui-personalization-user
- Odoo 19 dashboards: https://www.odoo.com/documentation/19.0/applications/productivity/dashboards.html
- Odoo 19 spreadsheets: https://www.odoo.com/documentation/19.0/applications/productivity/spreadsheet.html
- ERPNext v16 release: https://github.com/frappe/erpnext/releases/tag/v16.64.1
- ERPNext dashboards: https://docs.frappe.io/erpnext/user/manual/en/dashboard
- Al-Ameen ERP 10: https://www.alameensoft.com/
- Phenix ERP: https://phenixsoft.com/
- SAP Business One Web Client: https://help.sap.com/docs/SAP_BUSINESS_ONE_WEB_CLIENT

Version note: the public Phenix material reviewed did not establish a current build number. Do not infer one.

## 3. Existing ShouTech baseline on v3

### Existing assets to preserve and extend
- `app/Views/DashVw.xaml` and `DashVw.xaml.cs`: intentionally quiet home screen with split-flap clock and daily information. It is not currently a full executive KPI dashboard.
- `app/Views/FinAnW.cs`: existing financial ratio and sales-trend foundation, including Current Ratio, Debt/Equity, Gross Margin, Net Margin, Inventory Turnover and monthly sales trend.
- `app/Views/RptAnV.cs` and `app/Rptng/Pivot.cs`: existing report-analysis workflow with dimensions, measures (Sum/Count/Average/Min/Max), date grouping (day/week/month/quarter/year), filters, sorting, conditional formatting, charts (bar/column/line), drill-through to source rows, saved views, Excel/PDF export and separate view/manage permissions.
- `app/Rptng/FinMetricEngine.cs`: deterministic offline financial metric foundation.

### Material gaps identified in code review
1. No comprehensive executive center with KPI cards and multi-page finance, sales, inventory and operational views.
2. Existing financial analysis is limited compared with a commercial finance BI suite; DSO/average collection days is absent from the reviewed `FinAnW` implementation.
3. The repository already contains standalone customer/supplier aging, invoice-age, cash-flow and financial-statement report/query paths. The missing capability is their integration into a coherent, multi-period, multi-page dashboard with shared filters, comparison views and consistent drill-through. Horizontal/vertical statement analysis, actual-vs-budget, forecasts, customer/item profitability and unified cross-module dashboard filters are not yet demonstrated as an integrated experience.
4. Existing pivot analysis is report-oriented; it is not yet a complete multi-source, multi-page dashboard designer.
5. Chart-to-source navigation should be consistent across KPI cards, charts, pivot cells and statement lines.
6. Role-specific dashboard layouts, saved personal/shared workspaces and controlled customization need a coherent experience.
7. AI assistant planning documents are not evidence that production AI analytics is implemented.
8. `docs/MAIN_DASHBOARD_STUDY.md` contains conflicting responsive-layout and legacy fixed-canvas wording and needs reconciliation with the current owner-approved home-screen contract.

**Evidence limitation:** this was a repository/code/document review. No Windows screenshot-based visual click-through was performed in this assessment. UI appearance and interaction acceptance remain unverified until tested on Windows at multiple sizes, themes and languages.

## 4. Target experience

### 4.1 Intelligence Center shell
- Separate navigation entry, preserving the existing home screen.
- Pages: Executive Overview, Financial Intelligence, Sales & Margin, Receivables & Payables, Cash & Liquidity, Inventory Intelligence, Budget & Forecast, and Saved Workspaces.
- Shared filter strip: company (within authorized scope), period, comparison period, branch, currency, warehouse, customer/vendor and other page-relevant dimensions.
- KPI cards with value, comparison, trend, status context and last-refresh time.
- Multiple chart types and tables on a page; responsive layout that adapts to window size.
- Every visual element that represents source data supports a clear drill-through path where meaningful.
- Save personal layouts and share authorized layouts; protect editing and export through permissions.

### 4.2 Financial Intelligence first
Minimum first-wave KPIs:
- Revenue, gross profit, gross margin, operating expenses and net profit.
- Cash and bank balance, operating cash movement.
- Accounts receivable, accounts payable and overdue balances.
- Current ratio, quick ratio, debt/equity and inventory turnover.
- DSO/average collection days with documented formula and denominator safeguards.

Minimum first-wave analysis:
- Income statement, balance sheet and cash flow across comparable periods.
- Horizontal and vertical statement analysis.
- Receivables and payables aging buckets.
- Actual vs budget when approved budget data exists.
- Customer and item profitability only when the underlying cost/revenue allocations are reliable.
- Drill-through to ledger entries and originating vouchers/invoices with permission checks.

### 4.3 UI quality contract
- Match the main window's theme, typography, title-bar behavior, language, RTL/LTR direction and company context.
- Arabic must be true RTL; English/French/Turkish LTR.
- Compact, aligned KPI cards; meaningful visual hierarchy; avoid dense decorative panels.
- Charts must have readable labels, legends, tooltips, accessible contrast and empty/error/loading states.
- Tables stretch with the window, support sorting/filtering, and never collapse into a narrow edge column.
- Loading must be non-blocking, with real progress where work is measurable; do not use fake progress animation.
- Provide useful empty states and distinguish no data, permission denied, stale data and calculation errors.
- Offline operation is mandatory; no cloud dependency for core financial calculations.

## 5. Delivery priorities

### P0 — Financial foundation and safe data semantics
1. Inventory the current financial data providers and report contexts.
2. Define typed, company-scoped analytical data contracts and period comparison semantics.
3. Implement and test missing finance metrics, starting with DSO and aging calculations.
4. Confirm posted/reversed/cancelled document treatment, currency conversion, fiscal periods and access restrictions.
5. Ensure aggregation is read-only and source drill-through respects company and user permissions.

### P1 — Financial Intelligence Center
1. Introduce a shared dashboard shell and responsive tile layout.
2. Deliver finance KPI cards and period comparisons.
3. Integrate the existing income statement, balance sheet, cash-flow and aging query/report paths into dashboard visualizations; do not duplicate their data-access logic.
4. Reuse `Pivot` for interactive breakdowns and saved analytical views.
5. Add chart/KPI/statement drill-through to source documents.
6. Add saved user and shared role layouts with permission enforcement.

### P2 — Broader intelligence
1. Sales and margin, inventory, purchasing and operational dashboards.
2. Budget vs actual and controlled forecasts.
3. Cross-module dashboards and configurable panels.
4. AI-generated explanations only after deterministic metrics, provenance and permissions are proven; every insight must disclose its basis and link to supporting records.

## 6. Verification gates

Do not call this feature or the product commercially ready until:
- Windows build and complete automated test suites pass on the final integrated head.
- Metric unit tests cover zero denominators, empty periods, reversals, currencies, fiscal boundaries and negative values.
- Repository/database tests cover SQLite and PostgreSQL parity where applicable.
- Permission tests prove users cannot see unauthorized companies, branches, accounts or source documents.
- WPF visual acceptance covers 100%, 125%, 150% scaling, resize/maximize, light/dark themes, Arabic RTL and English/French/Turkish LTR.
- Keyboard navigation, chart accessibility, table stretching, loading/empty/error states and export are checked.
- Offline operation is exercised without network access.
- Performance is measured against realistic company data volumes.
- Benchmark review is repeated against Microsoft, Al-Ameen 10, Phenix 10, ERPNext, Odoo and SAP before release.

## 7. Immediate implementation sequence

1. Keep branch `v3` as the development target; do not merge or delete the temporary `work` branch as part of this work.
2. Map existing financial providers, navigation/ribbon entry points, permission keys, resource localization and shared window styles.
3. Close the first measurable P0 gap (DSO input provenance and calculation tests, plus typed aggregation over existing aging results) before building UI that could display unverified numbers.
4. Build the Financial Intelligence shell using existing shared styles and the existing Pivot engine.
5. Add the first KPI and chart panels with real source data and drill-through.
6. Continue through the P1/P2 list, running CI as changes accumulate. Do not claim tests passed until actual workflow results are green.

## 8. Assessment snapshot

The earlier review used rough qualitative estimates, not measured benchmark scores: report-analysis foundation 75/100; financial analysis 35/100; interactive dashboards 30/100; main screen as an ERP management dashboard 40/100; role customization 45/100; AI analytics 20/100. These figures are prioritization signals only, not objective product ratings.


## 9. Implementation update — 2026-12-28

The first Financial Intelligence presentation increment is now being built on the existing financial analysis window rather than introducing a parallel reporting engine:
- Added a responsive row of six KPI cards for revenue, gross profit, net income, receivables, payables and net cash movement.
- Added a cash-flow section summary backed by the existing `RptQuery.CashFlowSectionsAsync` query.
- Added receivables/payables aging comparison buckets backed by the existing `RptQuery.PartyAgingAsync` provider and the active company's selected database.
- Retained the existing sales trend and ratio table; the landing screen remains separate.
- Added localized labels for English, Arabic, French and Turkish.

This is a code increment, not a visual-acceptance or release claim. Windows CI and database parity checks must pass, and the window still requires screenshot-based review at multiple DPI scales, themes and language directions. DSO remains withheld from the visible dashboard until a trustworthy credit-sales-only source and period-opening/closing receivables provenance are wired into the live view.

## 10. Owner-approved dashboard composition — 2026-12-28

The uploaded chart-gallery reference is a layout inspiration only. ShouTech must use its own native WPF visual language and real company data; do not copy the reference product's branding, chart skins, or decorative colors.

### 10.1 Fixed analytical workspace

- Keep the existing main landing page (clock and daily information) unchanged.
- The Intelligence Center is a separate management workspace.
- Reserve a dedicated source-navigation rail on the physical right edge of the workspace. Its direction and text follow the active language; in Arabic the shell is RTL and in English/French/Turkish it is LTR, while the source rail remains on the intended physical right edge.
- The remaining workspace is a responsive 2-by-2 grid: exactly four chart panels visible in the main view. Each panel has the same visual weight, title area, plotting area, legend/summary region and hover behavior. On narrow windows the grid may reflow to one column rather than compressing chart labels.
- Do not turn the workspace into a gallery of many small chart thumbnails. Each of the four charts must be large enough to read and compare.

### 10.2 Source rail

Group selectable sources by management domain, with clear expandable groups and source labels rather than database table names:

- Sales: sales invoices, returns, customers, sales representatives and margins.
- Purchasing: purchase invoices, returns and suppliers.
- Finance: chart of accounts, general ledger, cashboxes, banks, receipts, payments, expenses, income, receivables and payables.
- Inventory: materials, warehouses, stock movement, valuation and slow-moving stock.
- Operations: POS, manufacturing, production cost and work in progress.
- Management: employees, payroll, branches, budgets and performance indicators.

A source may appear as selectable only when its live provider, company scope, permission check and drill-through route are implemented. Unavailable sources must be visibly disabled or marked as not yet connected; never populate a chart with illustrative or fabricated figures.

### 10.3 Four chart slots and behavior

- The four slots are role-configurable, but their default composition is selected from the current user's authorized sources.
- The general manager receives cross-company/branch summaries only within granted scope; the financial manager receives liquidity, cash/bank, income/expense, receivables/payables and ledger analysis; sales, purchasing, inventory, HR and production managers receive their own operational views.
- Selecting a source updates the active chart configuration or opens its permitted source view; it must not bypass document-level or company-level authorization.
- Hover on every data mark (bar, line point, pie/doughnut segment, label where meaningful) shows the exact metric, period/category, formatted value and comparison context. Clicking a mark drills into the exact authorized source rows.
- Shared date range, comparison period, branch and currency filters apply consistently to all four panels.
- Persist personal layouts by company and user; shared role layouts require the appropriate management permission.

### 10.4 Visual and operational acceptance

- Use the main shell's theme resources, font family, title bar, language catalog and company database context.
- Keep chart text at 11 pt or larger, with consistent axes, plot margins, zero baselines where applicable, legend placement and tooltip typography.
- Four panels resize with the window and support 100%, 125% and 150% display scaling.
- Include distinct loading, no-data, stale-data, error and access-denied states.
- Query work is asynchronous and cancellable; no UI freeze and no synthetic progress.
- Offline operation is mandatory. All displayed amounts must identify their currency and reporting period.
- The right source rail and four chart slots must be checked in Arabic RTL and English/French/Turkish LTR, light/dark themes and multiple window sizes before acceptance.

This composition supersedes the earlier idea of a single financial page with a long vertical sequence of charts and tables. The financial analysis window remains available for detailed ratios and supporting tables; the Intelligence Center is the four-panel, source-driven management workspace.

