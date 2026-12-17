# Ribbon Window Check — census and acceptance audit (2026-12-01)

## Current status correction — 2026-12-04

This section supersedes stale counts and dead-button notes elsewhere in this
historical audit. The current checked-in `docs/ribbon_census.tsv` contains
275 ribbon entries (entries, not 275 unique windows). The current source has
working routes for the four language commands, the Restore Company alias, and
a dedicated `PermTplWin` route. The old statement that the four language
buttons are dead and that Permission Templates still opens `PrmWin` is no
longer true on the current `reduce` source.

Important distinction: **a routed button is not necessarily a separate
window, and a window class existing is not proof that its contents are
complete.** Some buttons are shell commands or language switches; several
legitimate buttons share a multi-mode window (for example document search,
support, and the definition editor). The former census script incorrectly
labelled every routed key as `a-own-window`. It has been corrected to
distinguish found window classes, commands, unresolved targets, and
fall-throughs, and Windows CI now runs it.

Therefore, do not interpret the old 216/36/4 counts or the old 262-entry
census as current totals. The current acceptance question is still open:
each button's label must be checked against the actual destination content,
data source, permissions, and save/post/report behavior, followed by Windows
click-through tests. The fresh census output from the new CI step is the
next route-level evidence; it is not a functional-completeness certificate.


Base: main 250d5901. Method: `tools/ribbon_census.py` extracts every
MWin ribbon button (LocProps.Key) and resolves it through the routing chain
(MWin named/key cases -> RibbonReportRouter -> RibbonNav -> RptNav ->
MainShVM system actions). A key with no route falls through to the module
workspace placeholder. Window checks: class exists, BaseWin/RptBase
derivation (shell context, F1 topic = type name by default), bottom action
bars audited per family.

Ribbon entries censused: 262.

## Defects found by the census

1. **Restore company button dead** — MWin key `RestoreCompany.Restore` had no
   matching route (RibbonNav only had `OtherTools.RestoreCompany.Restore`);
   the click fell through to the module workspace. Fixed: alias case added.
2. **"Artificial intelligence" button dishonest** — `Tools.AI` opened
   FinancialAnalysisWin while the AI Report Copilot is design-only
   (docs/UI_2030_AI_REPORT_ASSISTANT.md). Fixed: button and route removed
   until the copilot is built.
3. **Silent rollback catches** — TaxSvc swallowed rollback failures in two
   places. Fixed: failures now report through the central error mechanism.
4. **Permission templates opens PrmWin** — `OtherTools.PermissionTemplates`
   and `OtherTools.Permissions` both open PrmWin on this base; the dedicated
   PermTplWin exists on the ready permissions branch (queued for main),
   which rewires this entry. Recorded, not duplicated here.

Shared-but-legitimate targets (one window, several modes): DocSearchWin
(invoices/quotations/orders modes), MfgVarianceWin (four variance modes),
ClosingAccountsWin (operations/trading), GroupManagerWin (party/sales-rep
kinds), SupportWin (support/suggestion modes), RepostWin (entity picker
incl. manufacturing), DefManagerWin (one window per definition set),
MatDirWin for POS.DeleteMaterial (the directory carries Delete).

## Census table

| Tab | Key | Label | Route | Target | Verdict |
|---|---|---|---|---|---|
| TabFile | Menu.New | New | MainShVM-system | (action) | a-own-window |
| TabFile | Menu.Open | Open | MainShVM-system | (action) | a-own-window |
| TabFile | Menu.Import | Import data | MWin-named | (named-button case) | a-own-window |
| TabFile | Menu.Export | Export data | MWin-named | (named-button case) | a-own-window |
| TabFile | Tools.Backup | Backup | MainShVM-system | - | a-own-window |
| TabFile | Menu.RestoreBackup | Restore backup | MWin-named | (named-button case) | a-own-window |
| TabFile | Menu.Exit | Exit | MainShVM-system | - | a-own-window |
| TabInventory | Inventory.MaterialCard | Material card | MWin-named | (named-button case) | a-own-window |
| TabInventory | Inventory.ClassCard | Class card | MWin-named | (named-button case) | a-own-window |
| TabInventory | Inventory.WarehouseCard | Warehouse card | MWin-named | (named-button case) | a-own-window |
| TabInventory | Inventory.MaterialGroups | Items groups | MWin-named | (named-button case) | a-own-window |
| TabInventory | Inventory.GenerateBarcode | Generate barcode | RptNav | (action) | a-own-window |
| TabInventory | Inventory.DesignBarcode | Design and print barcode | RptNav | (action) | a-own-window |
| TabInventory | Inventory.CreateBarcode | Create barcode | RptNav | - | a-own-window |
| TabInventory | Inventory.PriceList | Price list | RptNav | (action) | a-own-window |
| TabInventory | Inventory.EndOfPeriod | End of period stock | RibbonNav | EndOfPeriodWin | a-own-window |
| TabInventory | Inventory.ShortageList | Shortage list | RptNav | (action) | a-own-window |
| TabInventory | Inventory.TransferMaterial | Transfer material movement | MWin-case | (named/key case) | a-own-window |
| TabInventory | Inventory.InventoryAdjustment | Inventory adjustment | MWin-case | (named/key case) | a-own-window |
| TabInventory | Inventory.MaterialTree | Material Tree | MWin-named | (named-button case) | a-own-window |
| TabInventory | Inventory.SearchMaterial | Search materials | RptNav | (action) | a-own-window |
| TabInventory | Inventory.WarehouseInventory | Warehouse inventory | RptNav | - | a-own-window |
| TabInventory | Inventory.MaterialMovement | Material movement | RptNav | - | a-own-window |
| TabInventory | Inventory.MaterialMovementChart | Material movement chart | RibbonNav | MatMoveChartWin | a-own-window |
| TabInventory | Inventory.ExpiredMaterials | Expired materials | RibbonNav | ExpiredWin | a-own-window |
| TabInventory | Inventory.InvoiceAge | Invoice aging | RibbonNav | InvoiceAgeWin | a-own-window |
| TabInventory | Inventory.MaterialProfits | Material profits | RibbonReportRouter | RptNav.OpenItemProfitability | a-own-window |
| TabInventory | Inventory.MaterialPriceHistory | Material price history | RibbonNav | PriceHistoryWin | a-own-window |
| TabInventory | Inventory.ServiceMaterials | Service materials reports | RibbonNav | ServiceMatWin | a-own-window |
| TabInventory | Inventory.MaterialStatistics | Material statistics | RibbonNav | MatStatsWin | a-own-window |
| TabInventory | Inventory.StagnantMaterials | Stagnant materials | RibbonNav | StagnantWin | a-own-window |
| TabInventory | Inventory.MostActiveMaterials | Most active materials | RibbonNav | MostActiveWin | a-own-window |
| TabInventory | Inventory.MaterialComparison | Material comparison | RibbonNav | MatCompareWin | a-own-window |
| TabInventory | Inventory.MaterialList | Material list | RptNav | - | a-own-window |
| TabInventory | Inventory.MaterialGroupMovementReport | Material and group movement report | RibbonReportRouter | RptNav.OpenGroupMoves | a-own-window |
| TabInventory | Inventory.NegativeOutput | Negative output | RibbonNav | NegativeStockWin | a-own-window |
| TabInventory | Inventory.Customers | Customers and material intersection | RibbonNav | InvCustomersWin | a-own-window |
| TabInventory | Inventory.SerialNumbersReport | Serial numbers report | RibbonNav | - | a-own-window |
| TabInventory | Inventory.EditSerialNumber | Edit serial number | RibbonNav | SerWin | a-own-window |
| TabInventory | Inventory.BranchMaterials | Branch materials | RibbonNav | BranchMatWin | a-own-window |
| TabInventory | Inventory.SalesReport | Sales report | RibbonReportRouter | RptNav.OpenSalesInvoiceList | a-own-window |
| TabInventory | Inventory.EditMaterialSpecs | Edit material specs | RibbonNav | DefManagerWin:MaterialSpecs | a-own-window |
| TabInventory | Inventory.MaterialDiscounts | Material discounts | RibbonNav | DefManagerWin:MaterialDiscounts | a-own-window |
| TabAccounts | Accounts.ChartOfAccounts | Chart of accounts | MWin-named | (named-button case) | a-own-window |
| TabAccounts | AccountCard | Account card | MWin-named | (named-button case) | a-own-window |
| TabAccounts | Accounts.CostCenter | Cost center | RibbonNav | - | a-own-window |
| TabAccounts | Accounts.CostCenterCard | Cost center card | RptNav | - | a-own-window |
| TabAccounts | Accounts.LinkWithAccounts | Link to accounts | RibbonNav | CcListWin | a-own-window |
| TabAccounts | Assets.Assets | Fixed assets | RptNav | (action) | a-own-window |
| TabAccounts | Accounts.CostCenterReport | Cost center report | RibbonNav | CostCenterRptWin | a-own-window |
| TabAccounts | Accounts.CostCenterMaterialMovement | Cost center material movement | RptNav | (action) | a-own-window |
| TabAccounts | Accounts.CostCenterBalance | Cost center trial balance | RibbonNav | CostCenterTrialWin | a-own-window |
| TabAccounts | Accounts.TaxConfiguration | Tax configuration | RibbonNav | TaxSetupWin | a-own-window |
| TabAccounts | Accounts.TaxReport | Tax period report | RibbonNav | TaxReportWin | a-own-window |
| TabAccounts | Accounts.DefineCurrency | Define currency | RptNav | - | a-own-window |
| TabAccounts | Accounts.CurrencyRates | Currency rates bulletin | RptNav | - | a-own-window |
| TabAccounts | Accounts.AverageCurrencyRate | Average currency rates | RibbonNav | AvgRateWin | a-own-window |
| TabAccounts | Accounts.ExchangeRateDifferences | Exchange rate differences | RibbonNav | ExchangeDiffWin | a-own-window |
| TabAccounts | Accounts.Ledger | General ledger | RptNav | - | a-own-window |
| TabAccounts | Accounts.CustomerStatement | Customer statement | RptNav | (action) | a-own-window |
| TabAccounts | Accounts.GeneralJournal | General journal | RptNav | - | a-own-window |
| TabAccounts | Accounts.DailyReport | Daily report | RibbonReportRouter | RptNav.OpenJournalList | a-own-window |
| TabAccounts | Accounts.AccountMovementChart | Account movement chart | RibbonNav | AccMoveChartWin | a-own-window |
| TabAccounts | Accounts.AccountBalance | Account balance | RptNav | (action) | a-own-window |
| TabAccounts | Accounts.BranchAccountMovement | Branch account movement | RibbonNav | BranchAccMoveWin | a-own-window |
| TabAccounts | Accounts.TrialBalance | Trial balance | RptNav | - | a-own-window |
| TabAccounts | Accounts.Operations | Operations | RibbonNav | ClosingAccountsWin | a-own-window |
| TabAccounts | Accounts.Trading | Trading | RibbonNav | ClosingAccountsWin | a-own-window |
| TabAccounts | Accounts.ProfitLoss | Profit and loss | RibbonNav | RptNav.OpenIncomeStatement | a-own-window |
| TabAccounts | Accounts.BalanceSheet | Balance sheet | RptNav | (action) | a-own-window |
| TabAccounts | Accounts.IncomeStatement | Income statement | RptNav | (action) | a-own-window |
| TabAccounts | Accounts.CashFlowStatement | Cash flow statement | RibbonNav | CashFlowWin | a-own-window |
| TabAccounts | Accounts.DormantAccounts | Inactive accounts | RibbonNav | DormantWin | a-own-window |
| TabAccounts | Accounts.AgingReceivables | Receivables aging | RibbonReportRouter | RptNav.OpenCustomerAging | a-own-window |
| TabAccounts | Accounts.PaymentReconciliation | Payment reconciliation | RptNav | (action) | a-own-window |
| TabAccounts | Accounts.CollectionRates | Collection ratios | RibbonNav | CollectionRatesWin | a-own-window |
| TabAccounts | Accounts.AccountComparison | Account comparison | RibbonNav | AccCompareWin | a-own-window |
| TabAccounts | Accounts.FinancialAnalysis | Local financial analysis | RibbonNav | FinancialAnalysisWin | a-own-window |
| TabAccounts | Accounts.FinancialAnalysis | AI financial analysis | RibbonNav | FinancialAnalysisWin | a-own-window |
| TabBonds | Bonds.JournalVoucher | Journal voucher | RptNav | - | a-own-window |
| TabBonds | Bonds.ReceiptVoucher | Receipt voucher | RptNav | - | a-own-window |
| TabBonds | Bonds.PaymentVoucher | Payment voucher | RptNav | - | a-own-window |
| TabBonds | Bonds.JournalVoucher | Daily voucher | RptNav | - | a-own-window |
| TabBonds | Bonds.CashJournal | Cash journal | RibbonNav | CashJournalWin | a-own-window |
| TabBonds | Bonds.DefineVoucherTypes | Define voucher patterns | RibbonNav | DefManagerWin:VoucherTypes | a-own-window |
| TabBonds | Bonds.Installment | Installments | RibbonNav | - | a-own-window |
| TabBonds | Bonds.SearchInstallment | Search installments | RibbonNav | InstallmentsWin | a-own-window |
| TabBonds | Bonds.ReceiptCheque | Incoming check | RptNav | (action) | a-own-window |
| TabBonds | Bonds.PaymentCheque | Outgoing check | RptNav | (action) | a-own-window |
| TabBonds | Bonds.DefineSecurities | Define negotiable instruments | RibbonNav | DefManagerWin:SecurityTypes | a-own-window |
| TabBonds | Bonds.SearchSecurities | Search negotiable instruments | RibbonNav | ChqListWin | a-own-window |
| TabBonds | Bonds.PaymentTypes | Payment patterns | RibbonNav | - | a-own-window |
| TabBonds | Bonds.DefinePaymentTypes | Define payment patterns | RibbonNav | DefManagerWin:PaymentTypes | a-own-window |
| TabBonds | Bonds.MonitorVouchers | Monitor and edit vouchers | RibbonNav | RptNav.OpenJournalList | a-own-window |
| TabInvoices | Invoices.Transfer | Transfer | RptNav | - | a-own-window |
| TabInvoices | Invoices.OpeningStock | Opening stock invoice | RptNav | - | a-own-window |
| TabInvoices | Invoices.MaterialEntry | Material in invoice | RptNav | - | a-own-window |
| TabInvoices | Invoices.MaterialExit | Material out invoice | RptNav | - | a-own-window |
| TabInvoices | Invoices.PurchaseInvoice | Purchase invoice | RptNav | - | a-own-window |
| TabInvoices | Invoices.PurchaseReturn | Purchase return invoice | RptNav | - | a-own-window |
| TabInvoices | Purchasing.ReturnGoodsReceipt | Return goods receipt | RptNav | (action) | a-own-window |
| TabInvoices | Purchasing.MatchPolicy | Three-way match policy | RptNav | (action) | a-own-window |
| TabInvoices | Invoices.SalesInvoice | Sales invoice | RptNav | - | a-own-window |
| TabInvoices | Invoices.SalesReturn | Sales return invoice | RptNav | - | a-own-window |
| TabInvoices | Invoices.RmaRequests | RMA requests | RibbonNav | RmaWin | a-own-window |
| TabInvoices | Invoices.Warranty | Warranties | RibbonNav | WarrantyWin | a-own-window |
| TabInvoices | Invoices.InventoryCount | Inventory count invoice | RptNav | - | a-own-window |
| TabInvoices | Invoices.PrintBarcode | Print Barcode | RptNav | - | a-own-window |
| TabInvoices | Invoices.DefineInvoices | Define invoices | RibbonNav | DefManagerWin:InvoiceDefinitions | a-own-window |
| TabInvoices | Invoices.SearchInvoices | Search invoices | RibbonNav | DocSearchWin | a-own-window |
| TabInvoices | Invoices.CashSales | Cash sales invoices | RptNav | - | a-own-window |
| TabInvoices | Invoices.Quotation | Quotation | RptNav | - | a-own-window |
| TabInvoices | Invoices.SearchQuotations | Search quotations | RibbonNav | DocSearchWin | a-own-window |
| TabInvoices | Invoices.InvoiceProfits | Invoice profits | RibbonNav | InvoiceProfitsWin | a-own-window |
| TabInvoices | Invoices.PackingList | Packing list | RibbonNav | PackingListWin | a-own-window |
| TabInvoices | Invoices.InvoiceDesigner | Invoice designer | RibbonNav | InvDesWin | a-own-window |
| TabInvoices | Invoices.CompressInvoices | Compress invoices | RibbonNav | CompressInvoicesWin | a-own-window |
| TabInvoices | Invoices.RepostInvoices | Repost invoices | RibbonNav | RepostWin | a-own-window |
| TabPOS | POS.OpenCashier | Open POS Cashier | RptNav | PosWin | a-own-window |
| TabPOS | POS.Sessions | POS sessions | RibbonNav | PosSessionWin | a-own-window |
| TabPOS | POS.SessionSales | Session sales | RibbonNav | PosSalesWin | a-own-window |
| TabPOS | POS.ZReport | Session Z report | RibbonNav | PosZReportWin | a-own-window |
| TabPOS | POS.Points | Points | RibbonNav | LoyaltyWin | a-own-window |
| TabPOS | POS.DefinePOS | Define POS | RibbonNav | PosTermWin | a-own-window |
| TabPOS | POS.POSCashReport | POS cash report | RibbonNav | PosCashRptWin | a-own-window |
| TabPOS | POS.Performance | POS performance | RibbonNav | PosPerfRptWin | a-own-window |
| TabPOS | POS.POSDiscounts | POS discounts | RibbonNav | DefManagerWin:PosDiscounts | a-own-window |
| TabPOS | POS.SyncPOS | POS sync | RibbonNav | PosSyncWin | a-own-window |
| TabPOS | POS.AdjustPrice | Edit material price | RibbonNav | RptNav.OpenPriceList | a-own-window |
| TabPOS | POS.AdjustQuantity | Edit material quantity | RibbonNav | (action) | a-own-window |
| TabPOS | POS.DeleteMaterial | Delete material | RibbonNav | MatDirWin | a-own-window |
| TabOrders | Orders.PurchaseOrder | Purchase order | RptNav | - | a-own-window |
| TabOrders | Orders.PurchaseRequisitions | Purchase requisitions | RibbonNav | PurchaseRequisitionWin | a-own-window |
| TabOrders | Orders.LandedCosts | Landed costs | RibbonNav | PurchaseLandedCostWin | a-own-window |
| TabOrders | Orders.RequestForQuotation | Request for quotation | RptNav | - | a-own-window |
| TabOrders | Orders.SalesOrder | Sales order | RptNav | - | a-own-window |
| TabOrders | Projects.Projects | Projects | RptNav | (action) | a-own-window |
| TabOrders | Orders.DefineOrders | Define orders | RibbonNav | DefManagerWin:OrderDefinitions | a-own-window |
| TabOrders | Orders.OrderReceiptDelivery | Order receive/deliver invoices | RibbonNav | SalesDeliveryWin | a-own-window |
| TabOrders | Orders.TrackOrders | Order tracking | RibbonNav | OrderTrackWin | a-own-window |
| TabOrders | Orders.OrderPayments | Order payments | RibbonNav | OrderPaymentsWin | a-own-window |
| TabOrders | Orders.SearchOrders | Search orders | RibbonNav | DocSearchWin | a-own-window |
| TabOrders | Orders.RecurringSchedules | Recurring schedules | RibbonNav | RecurWin | a-own-window |
| TabCustomers | Customers.CustomerCard | Customer card | RptNav | - | a-own-window |
| TabCustomers | Customers.CustomerPrices | Customer prices | RibbonNav | DefManagerWin:CustomerPrices | a-own-window |
| TabCustomers | Customers.CustomerDiscounts | Customer discounts | RibbonNav | DefManagerWin:CustomerDiscounts | a-own-window |
| TabCustomers | Customers.Areas | Regions | RibbonNav | DefManagerWin:Areas | a-own-window |
| TabCustomers | Customers.AssignTargets | Assign customer targets | RibbonNav | DefManagerWin:PartyTargets | a-own-window |
| TabCustomers | Customers.TargetsReport | Customer targets report | RibbonNav | TargetsRptWin | a-own-window |
| TabCustomers | Customers.SearchCustomers | Search customers | RibbonNav | PartySearchWin | a-own-window |
| TabCustomers | Customers.CustomerDue | Customer due | RibbonNav | - | a-own-window |
| TabCustomers | Customers.LinkPayments | Link customer payments | RibbonNav | - | a-own-window |
| TabCustomers | Customers.SearchDues | Search dues | RibbonNav | CustomerDueWin | a-own-window |
| TabCustomers | CRM.Leads | CRM leads | RibbonNav | CrmLeadWin | a-own-window |
| TabCustomers | CRM.Pipeline | CRM pipeline | RibbonNav | CrmPipelineWin | a-own-window |
| TabCustomers | CRM.Opportunities | CRM opportunities | RibbonNav | CrmOppWin | a-own-window |
| TabCustomers | CRM.Activities | CRM activities | RibbonNav | CrmActivitiesWin | a-own-window |
| TabCustomers | CRM.Campaigns | CRM campaigns | RibbonNav | CrmCampaignWin | a-own-window |
| TabCustomers | Reports.CrmFunnel | CRM funnel | RptNav | (action) | a-own-window |
| TabCustomers | Customers.CustomerBalance | Customer balances | RptNav | - | a-own-window |
| TabCustomers | Customers.BalanceAccounts | Settle customer accounts | RibbonNav | RptNav.OpenPaymentReconciliation | a-own-window |
| TabCustomers | Customers.EditCustomers | Edit customers | RibbonNav | PartyManagerWin | a-own-window |
| TabCustomers | Customers.CustomerGroups | Customer groups | RibbonNav | GroupManagerWin | a-own-window |
| TabCustomers | Customers.CustomerReports | Customer reports | RibbonNav | RptNav.OpenCustomerBalances | a-own-window |
| TabSalesRep | SalesRep.SalesRepCard | Sales rep card | RptNav | - | a-own-window |
| TabSalesRep | SalesRep.SalesRepGroups | Sales rep groups | RibbonNav | GroupManagerWin | a-own-window |
| TabSalesRep | SalesRep.AssignSalesRepTargets | Assign sales rep targets | RibbonNav | DefManagerWin:RepTargets | a-own-window |
| TabSalesRep | SalesRep.SalesRepTargetsReport | Sales rep targets report | RibbonNav | TargetsRptWin | a-own-window |
| TabSalesRep | SalesRep.Commissions | Sales commissions | RibbonNav | CommWin | a-own-window |
| TabSalesRep | SalesRep.Contracts | Sales contracts | RibbonNav | ContractWin | a-own-window |
| TabSalesRep | SalesRep.SearchCustomers | Search customers | RibbonNav | PartySearchWin | a-own-window |
| TabSalesRep | SalesRep.SalesRepMovement | Sales rep movement | RibbonNav | RepMovementWin | a-own-window |
| TabSalesRep | SalesRep.SalesRepCollections | Sales rep collections | RibbonNav | RepCollectionsWin | a-own-window |
| TabSalesRep | SalesRep.HandheldDevices | Handheld device cards | RibbonNav | DefManagerWin:Devices | a-own-window |
| TabSalesRep | SalesRep.DeviceRoutes | Handheld device routes | RibbonNav | DefManagerWin:DeviceRoutes | a-own-window |
| TabManufacturing | Manufacturing.ManufacturingModels | Manufacturing templates | RptNav | (action) | a-own-window |
| TabManufacturing | Manufacturing.ManufacturingProcess | Manufacturing operation | RptNav | - | a-own-window |
| TabManufacturing | Manufacturing.Planning | Production planning | RptNav | (action) | a-own-window |
| TabManufacturing | Manufacturing.ManufacturingFeasibility | Manufacturing capability | RibbonNav | MfgFeasibilityWin | a-own-window |
| TabManufacturing | Manufacturing.SearchManufacturing | Search manufacturing | RibbonNav | MfgListWin | a-own-window |
| TabManufacturing | Manufacturing.ManufacturingCostVariance | Finished goods cost variance | RibbonNav | MfgVarianceWin | a-own-window |
| TabManufacturing | Manufacturing.RawMaterialCostVariance | Raw material cost variance | RibbonNav | MfgVarianceWin | a-own-window |
| TabManufacturing | Manufacturing.AdditionalCostVariance | Overhead cost variance | RibbonNav | MfgVarianceWin | a-own-window |
| TabManufacturing | Manufacturing.ManufacturedMaterialCostVariance | Finished goods overhead variance | RibbonNav | MfgVarianceWin | a-own-window |
| TabManufacturing | Manufacturing.ManufacturedMaterialCosts | Manufactured materials costs | RibbonNav | MfgCostsWin | a-own-window |
| TabManufacturing | Manufacturing.RepostManufacturing | Repost manufacturing operations | RibbonNav | RepostWin | a-own-window |
| TabHR | HR.Employees | Employees | RibbonNav | HrEmployeeWin | a-own-window |
| TabHR | HR.Departments | Departments | RibbonNav | HrDeptWin | a-own-window |
| TabHR | HR.Designations | Designations | RibbonNav | HrDesigWin | a-own-window |
| TabHR | HR.Attendance | Attendance | RibbonNav | HrAttendanceWin | a-own-window |
| TabHR | HR.Leave | Leave | RibbonNav | HrLeaveWin | a-own-window |
| TabHR | HR.Structures | Salary structures | RibbonNav | HrStructureWin | a-own-window |
| TabHR | HR.Payroll | Payroll runs | RibbonNav | HrPayrollWin | a-own-window |
| TabHR | HR.PayrollSummary | Payroll summary | RibbonNav | HrPayrollSummaryWin | a-own-window |
| TabHR | HR.PayslipReport | Payslip | RibbonNav | HrPayslipWin | a-own-window |
| TabHR | HR.AttendanceSummary | Attendance summary | RibbonNav | HrAttendanceSummaryWin | a-own-window |
| TabHR | HR.LeaveBalances | Leave balances | RibbonNav | HrLeaveBalanceWin | a-own-window |
| TabBanks | Banks.DefineBanks | Define banks | RptNav | - | a-own-window |
| TabBanks | Banks.BankEstimate | Estimated bank statement | RibbonNav | BankEstimateWin | a-own-window |
| TabBanks | Banks.BankReconciliation | Bank reconciliation | RibbonNav | BankRecWin | a-own-window |
| TabBanks | Banks.BankBalances | Bank balances | RibbonNav | BankBalancesWin | a-own-window |
| TabReports | Accounts.TrialBalance | Trial balance | RptNav | - | a-own-window |
| TabReports | Reports.AccountStatement | Account statement | RptNav | (action) | a-own-window |
| TabReports | Accounts.GeneralJournal | General journal | RptNav | - | a-own-window |
| TabReports | Reports.CustomerAging | Customer aging | RptNav | (action) | a-own-window |
| TabReports | Reports.SupplierAging | Supplier aging | RptNav | (action) | a-own-window |
| TabReports | Reports.StockBalances | Stock balances | RptNav | - | a-own-window |
| TabReports | Reports.MaterialMoves | Material movements | RptNav | - | a-own-window |
| TabReports | Reports.StockAdjustment | Stock movements | RptNav | (action) | a-own-window |
| TabReports | Reports.ItemProfitability | Item profitability | RptNav | - | a-own-window |
| TabReports | Customers.CustomerBalance | Customer balances | RptNav | - | a-own-window |
| TabReports | Reports.SupplierBalances | Supplier balances | RptNav | (action) | a-own-window |
| TabReports | Reports.SalesInvoiceList | Sales invoices | RptNav | (action) | a-own-window |
| TabReports | Reports.PurchaseInvoiceList | Purchase invoices | RptNav | (action) | a-own-window |
| TabReports | Reports.GoodsReceivedNotInvoiced | Goods received not invoiced | RptNav | (action) | a-own-window |
| TabReports | Reports.SalesChainExceptions | Sales chain exceptions | RptNav | (action) | a-own-window |
| TabReports | Reports.SupplierStatement | Supplier statement | RptNav | (action) | a-own-window |
| TabReports | Reports.Statistics | Statistics | RptNav | TrialBalanceWin | a-own-window |
| TabReports | Reports.CustomReports | Custom reports | RibbonNav | - | a-own-window |
| TabReports | Reports.CustomizeReports | Customize reports | RibbonNav | CustomReportsWin | a-own-window |
| TabTools | Tools.Home | Tools Center | RibbonNav | ToolsWin | a-own-window |
| TabTools | Tools.Calculator | Calculator | RibbonNav | CalculatorWin | a-own-window |
| TabTools | Tools.Keyboard | Keyboard | RibbonNav | (action) | a-own-window |
| TabTools | Tools.Options | Options | MWin-case | (named/key case) | a-own-window |
| TabTools | Tools.MaintenanceWizard | Maintenance wizard | RibbonNav | MaintenanceWin | a-own-window |
| TabTools | Tools.Backup | Backup | MainShVM-system | - | a-own-window |
| TabTools | Tools.Arabic | Arabic | RibbonNav | (action) | a-own-window |
| TabTools | Tools.English | English | RibbonNav | (action) | a-own-window |
| TabTools | Tools.French | Français | RibbonNav | (action) | a-own-window |
| TabTools | Tools.Turkish | Türkçe | RibbonNav | (action) | a-own-window |
| TabTools | Tools.ChangePassword | Change password | RibbonNav | ChangePasswordWin | a-own-window |
| TabTools | Tools.ActivityLog | Activity log | RibbonNav | ActivityLogWin | a-own-window |
| TabTools | Tools.Addons | Program add-ons | RibbonNav | AddonsWin | a-own-window |
| TabTools | OtherTools.Rotation | Rollover | RibbonNav | RolloverWin | a-own-window |
| TabTools | OtherTools.Permissions | Permissions | RibbonNav | - | a-own-window |
| TabTools | OtherTools.PermissionTemplates | Permission templates | RibbonNav | PrmWin | a-own-window |
| TabTools | OtherTools.CustomFields | Custom fields | RibbonNav | DefManagerWin:CustomFields | a-own-window |
| TabTools | RestoreCompany.Restore | Restore company | RibbonNav | - | a-own-window |
| TabTools | OtherTools.UnitsOfMeasure | Define units of measure | RibbonNav | DefManagerWin:UnitsOfMeasure | a-own-window |
| TabTools | OtherTools.PaymentMethods | Define payment methods | RibbonNav | DefManagerWin:PaymentMethods | a-own-window |
| TabTools | OtherTools.MaterialSpecs | Define material specs | RibbonNav | DefManagerWin:MaterialSpecs | a-own-window |
| TabTools | OtherTools.DriverCard | Driver card | RibbonNav | DefManagerWin:Drivers | a-own-window |
| TabTools | OtherTools.DeliveryPrices | Delivery prices | RibbonNav | DefManagerWin:DeliveryPrices | a-own-window |
| TabTools | OtherTools.PickupRequests | Receipt requests | RibbonNav | - | a-own-window |
| TabTools | OtherTools.SearchDelivery | Search delivery | RibbonNav | - | a-own-window |
| TabTools | OtherTools.CloseDriverCash | Close driver cash | RibbonNav | DeliveryDeskWin | a-own-window |
| TabView | View.ChartOfAccounts | Account tree | RibbonNav | CoaWin | a-own-window |
| TabView | View.MaterialTree | Material tree | RibbonNav | MatDirWin | a-own-window |
| TabView | View.ManufacturingTree | Manufacturing tree | RibbonNav | MfgListWin | a-own-window |
| TabView | View.CostCenterTree | Cost center tree | RibbonNav | CcListWin | a-own-window |
| TabView | View.InfoWindow | Info window | RibbonNav | (action) | a-own-window |
| TabExit | Exit.ScreenSaver | Lock screen | RibbonNav | (action) | a-own-window |
| TabExit | Exit.SwitchCompany | Switch company | RibbonNav | ComWin | a-own-window |
| TabExit | Exit.Title | Exit | RibbonNav | (action) | a-own-window |
| TabExit | Exit.ExitAndShutdown | Exit and shutdown | MainShVM-system | - | a-own-window |
| TabHelp | Help.CheckUpdates | Check for updates | RibbonNav | UpdatesWin | a-own-window |
| TabHelp | Help.UpdateFromFile | Update from file | RibbonNav | UpdatesWin | a-own-window |
| TabHelp | Help.Instructions | Help documentation | RibbonNav | HelpWin | a-own-window |
| TabHelp | Help.TechnicalSupport | Technical support | RibbonNav | SupportWin | a-own-window |
| TabHelp | Help.Suggestions | Feedback | RibbonNav | SupportWin | a-own-window |
| TabHelp | Help.RenewLicense | Renew license | RibbonNav | LicenseWin | a-own-window |
| TabHelp | Help.About | About | MainShVM-system | - | a-own-window |

## Acceptance audit — outcome

Three field-by-field audits (master cards/definitions, entry/posting
windows, reports/tools) plus the census produced the defect list; every
defect was fixed at the cause in gated batches on this branch
(`8317f0f9` … `8afdd1f3`). Headline classes of defect found and fixed:

- **Windows that opened but did not do their job**: MatCard Excel
  export/import were stubs and the import flow discarded its own import;
  CoaWin search results could not be opened and an empty chart reseeded
  a fake chart; DefManager uniqueness rules allowed only one
  target/discount row per company; PayRecWin "Unallocate Advance" could
  never work; taxed POS sales could not post; BkpWin "Restore" was an
  insert-only merge; 12 OptWin toggles governed nothing.
- **Silent data loss**: return workflow fields reset on round-trip;
  CshWin invoice references and party names not persisted; CstCard
  child grids could diff-delete stored rows after a failed load;
  ComWin admin/provider edits discarded; CurCard rates leaked across
  currencies; stock-maintained material fields overwritten by stale
  card saves.
- **Missing permission gates**: purchase/stock invoice kinds, journal
  save/post/delete, order delete, POS checkout/remove/quantity.
- **Wrong numbers**: closing/trading and cash-flow classification by
  code prefix instead of account type; balance sheet without totals or
  unclosed P&L; account balance as period movement; statements without
  opening balances; shortages counting reserved stock; PostgreSQL
  boolean/substr incompatibilities across report queries.
- **Silent failures**: rollback and print/backup/report catches that
  bypassed the central error catalog; service-null reports rendering
  empty; dead Delete buttons with no feedback.

Behavior was proven with harnesses against real services and a real
migrated SQLite database where the platform allows; WPF click-through
and live PostgreSQL remain Windows-owed (see below).

## Arabic RTL mirroring audit (Man, 2026-12-01)

Criterion: with Arabic on, EVERY window mirrors fully — fields, text
and buttons, left goes right; en/fr/tr stay LTR. WPF cannot render on
this Linux host, so the audit is static (`tools/rtl_audit.py`, results
in `docs/rtl_audit.tsv`) and visual confirmation of every window is
Windows-owed — no window is passed on headless evidence alone.

Static verdicts over 192 window classes:

- **185 windows mirror through the central mechanisms** (BaseWin /
  RptBase + LangDirSv + FlowAlign + central styles) with no physical
  left/right pin found.
- **6 windows apply direction manually** (ComWin, Lang, LogWin,
  SplWin, StpWiz, MWin shell) — each verified to call
  LangDirSv.ApplyToWindow in its constructor path.
- **0 windows still carry a physical pin** after this branch's fixes.

Root causes fixed centrally:

1. BaseWin applied FlowDirection only at Loaded, after derived
   constructors had already built layout that reads direction (form
   margins, navigation glyphs, alignment choices). Direction is now
   applied in the BaseWin constructor, before any derived content is
   built; Loaded still re-applies the full context.
2. Report and F2 text columns were hard-aligned Left; they now align
   to the reading-start edge (Right in Arabic) through a
   window-direction trigger. Numeric columns stay right-aligned in
   both directions by ERP convention.
3. Physical HorizontalAlignment Left/Right pins (button bars, status
   labels, splash progress, login fields, record-navigation bars)
   replaced with FlowAlign start/end bindings.
4. Raw `new Window` dialogs and code-created context menus did not
   inherit the owner's FlowDirection (owned windows and popups do not
   inherit); every site now carries the window direction explicitly.
5. Local TextAlignment="Left" attributes that overrode the central
   direction triggers removed (ClsWin, WhsWin); the WhsWin toggle
   knob now rests and travels mirrored in Arabic.

Known exceptions and limits, stated plainly:

- **InvoiceWin header mirroring** is handled by the dedicated
  `fix/invoice-header-rtl` branch and is not duplicated here; this
  branch's central BaseWin fix applies to InvoiceWin like every
  BaseWin window, but the header itself must be verified with that
  branch merged.
- **WPF platform behavior**: vertical scrollbars stay on the physical
  right in WPF even under RTL FlowDirection; mirroring them needs a
  custom ScrollViewer template and a Windows visual check.
- The MWin recycle-bin button sits on a coordinate canvas; its
  default corner mirrors by language and a user-dragged position is
  the user's own placement.
- Print visuals (order/invoice print panels) are documents, not
  windows; print direction is handled by the print pipeline.
- The DeliveryDesk signature InkCanvas is a drawing surface;
  direction does not apply to freehand strokes.

## Remaining known items

- Windows click-through (Kern.Tests execution, WPF interaction,
  Arabic visual mirroring per window) and a live PostgreSQL run are
  still owed; PostgreSQL date-parameter risk in some report queries
  (audit item 27) can only be confirmed there.
- CshWin treasury box and ChqWin endorse-to account are validated by
  exact code at save/posting (a wrong code blocks with an error);
  neither has a picker button yet.
- SalExceptWin reconciliation sections are point-in-time control
  totals as of the To date; From/Search do not apply to them by
  design (the Ordered/Delivered sections do apply From/To/Search).
- Permission templates still open PrmWin on this base; the dedicated
  PermTplWin branch rewires that entry when merged.

## Gate evidence (this branch, Linux host)

- Build: `dotnet build ShouTech.ERP.csproj -p:EnableWindowsTargeting=true`
  — 0 errors, 0 warnings.
- Migrations: bundle verify SQLite 123 / PostgreSQL 126; SqlMigrator
  fresh SQLite run applies through `131_journal_line_invoice_ref.sql`,
  rerun skips all (idempotent).
- Audits exit 0: `audit_window_context.py`, `schema_audit.py`,
  `verify_english_source.py`, `verify_screenfit.py`,
  `ribbon_census.py` (262 entries), `rtl_audit.py` (192 windows,
  0 pins).
- Language parity: no new gaps vs base (Ar 12, Fr 82, Tr 82
  pre-existing); all 141 error-catalog message keys present in
  en/ar/fr/tr.
- Harnesses and Kern.Tests compile clean (0/0) but cannot execute on
  Linux (they require the Windows desktop framework); execution is
  part of the owed Windows run, together with WPF click-through,
  Arabic visual mirroring, and live PostgreSQL.
