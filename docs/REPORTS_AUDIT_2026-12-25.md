# Reports audit — 2026-12-25
Owner rule: every report shows only Preview / Print / Close buttons. No New/Edit/Delete/Cancel/More and no visible Refresh. Refresh runs on filter Enter, on changing a check/choice/date filter, and from the grid right-click menu, where Columns/Export/Search/Options and report-specific actions live.
## Benchmarks consulted
- Al-Ameen: ledger by account/cost center/category/level/currency/counter-account, optional fields, zero-opening and grouping options; trial balance in several shapes with period comparison; closing statements; receivables/payables detail with source document. https://www.aam-web.com/subject_detail/481/%D8%A8%D8%B1%D9%86%D8%A7%D9%85%D8%AC-%D8%A7%D9%84%D8%A7%D9%85%D9%8A%D9%86---%D8%A7%D9%84%D8%AA%D9%82%D8%A7%D8%B1%D9%8A%D8%B1
- ERPNext: general ledger filtered by account/cost center/party/project/period/voucher, grouped by account/voucher/party with opening/closing; trial balance opening Dr/Cr, debit, credit, closing Dr/Cr, zero-balance option. https://docs.frappe.io/erpnext/general-ledger
- Odoo dynamic reports: top filters, unfold/drill to entries, compare periods with variation, analytic columns, export exactly as shown. https://apps.odoocdn.com/apps/modules/20.0/om_dynamic_reports
- Daftra (Arabic): trial balance period/account type/parent/branch/created-by/zero display/levels, opening/movement/closing debit-credit columns, drill to ledger. https://docs.daftra.com/tutorial/%d8%b9%d8%b1%d8%b6-%d8%aa%d9%82%d8%b1%d9%8a%d8%b1-%d9%85%d9%8a%d8%b2%d8%a7%d9%86-%d8%a7%d9%84%d9%85%d8%b1%d8%a7%d8%ac%d8%b9%d8%a9-%d9%85%d8%ac%d8%a7%d9%85%d9%8a%d8%b9-%d9%88%d8%a3%d8%b1%d8%b5%d8%af/
Function was adapted in ShouTech identity; no window, text or code was copied.
## Central improvements applied to every RptBase report
- Visible buttons: Preview / Print / Close only; secondary commands on grid right-click.
- Rich common filters where columns support them: multi-part search, unit, price/qty/amount from-to, date from-to when the report has a date column and no period of its own, stagnation days, source checkboxes, non-zero only, show totals. Every value filters real rows and totals recompute.
- Excel-style header filtering on every report column (search, distinct values, sort, clear), not one window only.
- Totals never sum percents, averages, unit prices, rates or ratios.
- Print/export filter summary includes common filters; export/print use visible columns and header-filtered rows.
- Double-click/Enter opens the source document where identifiable; grouped rows keep their drill or show the localized no-source message.
- Balance sheet, income statement and cash-flow statement gained section, previous amount, change, change % and share % with a compare-previous checkbox.
- Sales by customer and sales-rep collections gained document/customer counts, subtotal/tax/invoiced/returns or average, share % and last date.

## Classification
- Actual reports: the 97 RptBase windows below, plus TaxReportWin, FinancialAnalysisWin and ActivityLogWin (BaseWin with IsReportWindow). Their visible buttons are Preview/Print/Close through the central pass; their own Refresh/Verify commands overflow to the Print right-click menu.
- Not reports, buttons unchanged: cards and entry windows, CustomReportsWin (report designer), RptSchWin (scheduled-report manager), POS/session and other operational windows.

## Inventory (RptBase)
| Report key | Window | Columns | Own filters | Filter source | File |
|---|---|---:|---:|---|---|
| AP.SupplierAging | SupAgingWin | 12 | 2 | own | app/Views/SupAgingWin.cs |
| AP.SupplierBalances | SupBalWin | 4 | 1 | own | app/Views/SupAgingWin.cs |
| AP.SupplierStatement | SupStatementWin | 11 | 3 | own | app/Views/SupAgingWin.cs |
| AR.CustomerAging | CustAgingWin | 7 | 0 | none | app/Views/SupAgingWin.cs |
| AR.CustomerBalances | CustBalWin | 4 | 0 | none | app/Views/SupAgingWin.cs |
| AR.CustomerStatement | CustStmtWin | 16 | 18 | own | app/Views/SupAgingWin.cs |
| Acc.AccountComparison | AccCompareWin | 9 | 4 | own | app/Views/CloAcW.cs |
| Acc.AccountMovementChart | AccMoveChartWin | 6 | 2 | own | app/Views/CloAcW.cs |
| Acc.BranchAccountMovement | BranchAccMoveWin | 4 | 2 | own | app/Views/CloAcW.cs |
| Acc.BudgetVariance | BudgetVarWin | 10 | 0 | none | app/Views/CloAcW.cs |
| Acc.CashFlowStatement | CashFlowWin | 7 | 3 | own | app/Views/CloAcW.cs |
| Acc.CollectionRates | CollectionRatesWin | 6 | 0 | none | app/Views/SupAgingWin.cs |
| Acc.CostCenterBalance | CostCenterTrialWin | 6 | 2 | own | app/Views/CloAcW.cs |
| Acc.CostCenterReport | CostCenterRptWin | 20 | 16 | own | app/Views/CloAcW.cs |
| Acc.CurrencyBulletin | CurBulWin | 20 | 3 | own | app/Views/MatMoveWin.cs |
| Acc.DormantAccounts | DormantWin | 6 | 1 | own | app/Views/MatMoveWin.cs |
| Banks.BankBalances | BankBalancesWin | 5 | 0 | none | app/Views/CloAcW.cs |
| Banks.BankEstimate | BankEstimateWin | 5 | 1 | own | app/Views/CloAcW.cs |
| Bonds.CashJournal | CashJournalWin | 7 | 2 | own | app/Views/CloAcW.cs |
| CRM.Funnel | CrmFunnelWin | 14 | 3 | own | app/Views/CrmFunnelWin.cs |
| ClosingAccountsWin (mode) | ClosingAccountsWin | 4 | 3 | own | app/Views/CloAcW.cs |
| Customers.CustomerDue | CustomerDueWin | 8 | 0 | none | app/Views/SupAgingWin.cs |
| Customers.TargetsReport | TargetsRptWin | 6 | 2 | own | app/Views/PriceListWin.cs |
| Fin.AccountBalance | AccBalWin | 6 | 1 | own | app/Views/CloAcW.cs |
| Fin.AccountStatement | AccStmtWin | 29 | 30 | own | app/Views/CloAcW.cs |
| Fin.BalanceSheet | BalSheetWin | 8 | 2 | own | app/Views/CloAcW.cs |
| Fin.CurrencyBalances | CurrencyBalWin | 8 | 2 | own | app/Views/CloAcW.cs |
| Fin.IncomeStatement | IncStmtWin | 8 | 2 | own | app/Views/CloAcW.cs |
| Fin.JournalList | JrnListWin | 7 | 2 | own | app/Views/CloAcW.cs |
| Fin.TrialBalance | TrialBalanceWin | 6 | 2 | own | app/Views/CloAcW.cs |
| HR.AttendanceSummary | HrAttendanceSummaryWin | 7 | 2 | own | app/Views/HrReports.cs |
| HR.LeaveBalance | HrLeaveBalanceWin | 5 | 1 | own | app/Views/HrReports.cs |
| HR.PayrollSummary | HrPayrollSummaryWin | 6 | 1 | own | app/Views/HrReports.cs |
| HR.Payslip | HrPayslipWin | 5 | 2 | own | app/Views/HrReports.cs |
| Inv.BatchBalances | BatchBalWin | 10 | 4 | own | app/Views/MatMoveWin.cs |
| Inv.BranchItems | BranchMatWin | 6 | 2 | own | app/Views/MatMoveWin.cs |
| Inv.Customers | InvCustomersWin | 7 | 4 | own | app/Views/SupAgingWin.cs |
| Inv.EndOfPeriod | EndOfPeriodWin | 9 | 1 | own | app/Views/CloAcW.cs |
| Inv.ExpiredItems | ExpiredWin | 9 | 4 | own | app/Views/MatMoveWin.cs |
| Inv.GroupMoves | GroupMoveWin | 9 | 4 | own | app/Views/MatMoveWin.cs |
| Inv.InvoiceAge | InvoiceAgeWin | 8 | 3 | own | app/Views/SupAgingWin.cs |
| Inv.ItemComparison | MatCompareWin | 0 | 10 | own | app/Views/MatMoveWin.cs |
| Inv.ItemList | MatListWin | 6 | 3 | own | app/Views/MatMoveWin.cs |
| Inv.ItemMovementChart | MatMoveChartWin | 18 | 6 | own | app/Views/MatMoveWin.cs |
| Inv.ItemMoves | MatMoveWin | 17 | 13 | own | app/Views/MatMoveWin.cs |
| Inv.ItemPriceHistory | PriceHistoryWin | 9 | 5 | own | app/Views/MatMoveWin.cs |
| Inv.ItemStatistics | MatStatsWin | 10 | 4 | own | app/Views/MatMoveWin.cs |
| Inv.MostActiveItems | MostActiveWin | 7 | 6 | own | app/Views/MatMoveWin.cs |
| Inv.NegativeOutput | NegativeStockWin | 6 | 2 | own | app/Views/MatMoveWin.cs |
| Inv.PriceList | PriceListWin | 12 | 1 | own | app/Views/PriceListWin.cs |
| Inv.SerialMovement | SerialMoveWin | 9 | 6 | own | app/Views/MatMoveWin.cs |
| Inv.ServiceItems | ServiceMatWin | 11 | 3 | own | app/Views/MatMoveWin.cs |
| Inv.ShortageList | ShortListWin | 12 | 5 | own | app/Views/MatMoveWin.cs |
| Inv.StagnantItems | StagnantWin | 9 | 4 | own | app/Views/MatMoveWin.cs |
| Inv.StockBalances | StkBalWin | 28 | 11 | own | app/Views/MatMoveWin.cs |
| Inv.StockMovements | StkAdjRptWin | 11 | 5 | own | app/Views/MatMoveWin.cs |
| Invoices.InvoiceProfits | InvoiceProfitsWin | 7 | 2 | own | app/Views/SupAgingWin.cs |
| Invoices.PackingList | PackingListWin | 9 | 2 | own | app/Views/MatMoveWin.cs |
| Manufacturing.ManufacturedItemCosts | MfgCostsWin | 10 | 0 | none | app/Views/PriceListWin.cs |
| Manufacturing.ManufacturingFeasibility | MfgFeasibilityWin | 7 | 0 | none | app/Views/PriceListWin.cs |
| Manufacturing.OperationsReport | MfgOpsRptWin | 13 | 0 | none | app/Views/MfgOpsWin.cs |
| MfgVarianceWin (mode) | MfgVarianceWin | 7 | 0 | none | app/Views/PriceListWin.cs |
| Orders.OrderPayments | OrderPaymentsWin | 8 | 3 | own | app/Views/SupAgingWin.cs |
| POS.POSCashReport | PosCashRptWin | 8 | 2 | own | app/Views/PriceListWin.cs |
| POS.Performance | PosPerfRptWin | 11 | 4 | own | app/Views/PriceListWin.cs |
| POS.ZReport | PosZReportWin | 3 | 1 | own | app/Views/PriceListWin.cs |
| Purch.InvoiceList | PurListWin | 10 | 3 | own | app/Views/SupAgingWin.cs |
| Purchases.ByGroup | PurByGroupWin | 7 | 0 | helper | app/Views/PurRpt.cs |
| Purchases.ByItem | PurByMatWin | 11 | 0 | helper | app/Views/PurRpt.cs |
| Purchases.ByPeriod | PurPeriodWin | 5 | 7 | own | app/Views/PurRpt.cs |
| Purchases.BySupplier | PurBySupWin | 9 | 0 | helper | app/Views/PurRpt.cs |
| Purchases.ByWarehouse | PurByWhWin | 6 | 0 | helper | app/Views/PurRpt.cs |
| Purchases.OrdersOpen | PurOrdersWin | 12 | 0 | helper | app/Views/PurRpt.cs |
| Purchases.Payments | SupPaymentsWin | 6 | 2 | own | app/Views/PurRpt.cs |
| Purchases.Pricing | PurPricingWin | 12 | 0 | helper | app/Views/PurRpt.cs |
| Purchases.Returns | PurReturnsWin | 9 | 0 | helper | app/Views/PurRpt.cs |
| Purchasing.GRNI | GrniWin | 25 | 4 | own | app/Views/GrniWin.cs |
| Purchasing.GrniClosings | GrniCloseWin | 13 | 3 | own | app/Views/GrniWin.cs |
| Quality.InspectionSummary | QcSummaryWin | 6 | 0 | helper | app/Views/PriceListWin.cs |
| Reports.Statistics | StatisticsWin | 6 | 0 | helper | app/Views/SalRpt.cs |
| Sales.ByCustomer | SalByCustWin | 10 | 0 | helper | app/Views/SalRpt.cs |
| Sales.ByGroup | SalByGroupWin | 7 | 0 | helper | app/Views/SalRpt.cs |
| Sales.ByItem | SalByMatWin | 11 | 0 | helper | app/Views/SalRpt.cs |
| Sales.ByPeriod | SalPeriodWin | 5 | 8 | own | app/Views/SalRpt.cs |
| Sales.ByWarehouse | SalByWhWin | 6 | 0 | helper | app/Views/SalRpt.cs |
| Sales.ChainExceptions | SalExceptWin | 21 | 3 | own | app/Views/SalExceptWin.cs |
| Sales.Collections | CustCollectionsWin | 6 | 2 | own | app/Views/SalRpt.cs |
| Sales.ContractFulfillment | ContractFulWin | 10 | 0 | helper | app/Views/SalRpt.cs |
| Sales.DeliveriesOpen | SalDeliveriesWin | 10 | 0 | helper | app/Views/SalRpt.cs |
| Sales.InvoiceList | SalListWin | 10 | 8 | own | app/Views/SupAgingWin.cs |
| Sales.ItemProfitability | ItemProfitWin | 9 | 0 | helper | app/Views/SupAgingWin.cs |
| Sales.NewCustomers | NewCustWin | 4 | 0 | helper | app/Views/SalRpt.cs |
| Sales.OrdersOpen | SalOrdersWin | 12 | 0 | helper | app/Views/SalRpt.cs |
| Sales.Pricing | SalPricingWin | 12 | 0 | helper | app/Views/SalRpt.cs |
| Sales.Returns | SalReturnsWin | 9 | 0 | helper | app/Views/SalRpt.cs |
| SalesRep.SalesRepCollections | RepCollectionsWin | 8 | 0 | helper | app/Views/SupAgingWin.cs |
| SalesRep.SalesRepMovement | RepMovementWin | 6 | 0 | helper | app/Views/SupAgingWin.cs |

Column/filter counts are definition counts before the central common filters; helper means the shared sales/purchase filter matrix. MatCompareWin builds columns dynamically per chosen item.

## Remaining gaps
- Windows visual proof of every report, Arabic/English, printing and export is still owed; Linux cannot open WPF.
- Trial balance, branch account movement and general journal were being rebuilt in parallel branches at audit time and were not duplicated here.
- Reports with no own filters now rely on the central common set; purpose-specific filters for manufacturing/quality/aging remain thinner than accounting/inventory and are the next enrichment target.
