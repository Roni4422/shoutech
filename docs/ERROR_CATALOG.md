# ShouTech ERP — Error Catalog (the index)

Every error in ShouTech has a stable **code**. The catalog is the index that
maps a code to the error's name and its localized message. At runtime the code
is looked up in the catalog and the right error — in the user's current
language — is shown and logged. Support and maintenance work from the code:
any error dialog and any error log line carries it, and this document is the
human-readable index behind it.

- Catalog files: `cod/app/src/Resources/Errors/{En,Ar,Fr,Tr}.json`
  (separate from the Lang UI catalogs on purpose, to avoid merge conflicts).
- Service: `ErrorCatalogSvc` (`cod/app/src/Services/ErrorCatalog.cs`),
  exposed as `AppHost.Errors`.
- Exception type: `AppError` (`src/ShouTech.Domain/AppError.cs`) with the
  code constants in `src/ShouTech.Domain/ErrorCodes.cs`.
- A legacy, unrelated in-app helper also exists
  (`Localization/ErrorCatalog.cs` + `Resources/Errors/Errors.json`, with
  `SYS-1xxx`-style codes used by a few windows for grid validation). It is
  **not** this catalog and its code space does not overlap; it is left
  untouched.

## 1. Numbering scheme

Codes are `DOMAIN-NNNN`: a domain prefix plus a zero-padded 4-digit number
from a reserved range per domain.

| Prefix | Range | Domain |
|---|---|---|
| SYS | 0001–0999 | System / unhandled / configuration / files |
| DB | 1000–1999 | Database, connection, migration |
| AUTH | 2000–2999 | Sign-in, lockout, password policy |
| CO | 3000–3999 | Company open / create / switch |
| DATA | 4000–4999 | Export / import (DatWin) |
| ACC | 5000–5999 | Accounting: journals, posting, reconciliation |
| INV | 6000–6999 | Inventory / orders |
| UI | 7000–7999 | Windows, shell, navigation |
| LIC | 8000–8999 | Licensing |

### Rules

1. **Codes are immutable once assigned.** A code's meaning never changes and
   a retired code is never reused. Log files and support history refer to
   codes forever, so renumbering would corrupt that history. To change an
   error's wording, edit its catalog message; to change its meaning, assign
   a new code.
2. **English is the base layer.** Every code must exist in `En.json` with a
   `name` and a `message`. Other languages overlay per entry; a missing
   translation falls back to English for that entry (same pattern as the
   Lang catalogs). Seeded entries are translated in all four languages.
3. **Arabic text lives only in `Ar.json`** (the standing English-only source
   rule; the error catalogs follow the same exception as the Lang catalogs).
4. Messages may contain `{0}`, `{1}` placeholders, filled from
   `AppError.Args` / `Resolve(code, args)`.

### How to add a new error

1. Pick the next free number in the right domain range (check this index
   and `ErrorCodes.cs`).
2. Add a constant to `src/ShouTech.Domain/ErrorCodes.cs`.
3. Add the entry to all four `Resources/Errors/*.json` files (at minimum
   `En.json`; the entry is incomplete until the other three carry real
   translations).
4. Add a row to the index table in §3 of this document.
5. Use it: `throw new AppError(ErrorCodes.X, message, args)` at a throw
   site, or `AppHost.Errors.Report(ErrorCodes.X, ex, "File.Operation")`
   in a catch block.

## 2. Lookup and fallback behavior

`AppHost.Errors.Resolve(code, args)` returns `ErrorInfo`:

- The entry is read from the English base layer, overlaid with the current
  language's entry when one exists (per-field fallback: a translated entry
  missing `hint` keeps the English hint).
- `message` is formatted with `args` when placeholders are present.
- An **unknown/unregistered code** resolves to the SYS-0001 entry with
  `IsKnown = false` and `RequestedCode` preserved, so the log still records
  exactly which code was requested (see §5). The user sees the generic
  SYS-0001 message — never a raw exception message.
- `AppHost.Errors.Classify(exception)` maps common exception types to
  default codes for handlers that have no better code: `AppError` → its own
  code; `AggregateException` → its first inner exception; SQLite/PostgreSQL/
  `DbException` → DB-1005; `FileNotFoundException`/`DirectoryNotFoundException`/
  `IOException`/`UnauthorizedAccessException` → SYS-0007; `TimeoutException`
  → DB-1001; anything else → SYS-0001.

### Global handlers and the error dialog

`App.xaml.cs` registers three global handlers. Each resolves a code
(AppError code → Classify → handler fallback SYS-0002/SYS-0003/SYS-0004),
logs through the coded `LogError` overload (§5) with the full stack trace,
and — for the dispatcher and AppDomain handlers — shows a dialog built
**only** from the catalog: title `Application Error — <CODE>`, body = the
catalog message in the current language + the hint when one exists +
`(Error <CODE>)`. Raw exception text appears in the log only, never in the
dialog for a known error.

### AppError placement

`AppError` and `ErrorCodes` live in `src/ShouTech.Domain`, which has no
project references, so every library (Application, Infrastructure) and the
app can carry catalog codes without circular dependencies. Library code
throws; the app layer reports (see §6).

## 3. The index — all assigned codes

"When it fires" describes the wired call sites. Codes marked *reserved*
exist in the catalog and index but their call site is owned by another
change and not yet converted.

| Code | Name | Message (En) | When it fires |
|---|---|---|---|
| ACC-5001 | JournalNotBalanced | Journal entry debit and credit totals must balance. | Journal entry is not balanced (debits != credits) — thrown by JournalEntry.EnsureBalanced. |
| ACC-5002 | JournalTooFewLines | A journal entry requires at least two lines. | Journal entry has fewer than two lines — thrown by JournalEntry.EnsureBalanced. |
| ACC-5003 | JournalZeroAmount | A journal entry must have a non-zero amount. | Journal line amount is zero or negative — thrown by JournalEntry.EnsureBalanced. |
| ACC-5004 | JournalPostingFailed | The journal entry could not be posted. | Journal posting failed (catalogued for posting paths; wired incrementally). |
| ACC-5005 | JournalEntryNotEditable | Only a draft journal entry can be edited. Posted and reversed entries are immutable. | JournalService.UpdateDraftAsync was called for a posted or reversed entry — thrown by JournalRepository.UpdateDraftAsync. |
| ACC-5006 | CreditLimitExceeded | Posting this document would exceed the party credit limit. Limit: {0}; current balance: {1}; document total: {2}. | An invoice post (InvoiceWin, chain posting, or order convert-to-invoice) would push the party balance over its configured credit limit — thrown by PartyCreditGuard. Hard block: no SALES.CREDIT.OVERRIDE permission exists in the seeds (PRICE/DISCOUNT overrides do not cover credit), so no override path is honored. |
| ACC-5007 | CostCenterAllocationInvalid | The allocation for cost center '{0}' is invalid: its percentages must total 100 and every target must be an active leaf cost center. | At journal posting, the active allocation of a line's cost center has percentages not totalling 100, or a target that is a group / inactive / deleted center — thrown by JournalRepository posting. |
| ACC-5008 | CostCenterNotLeaf | Cost center '{0}' is a group or inactive cost center and cannot receive postings. | At journal posting, a line is booked directly to a group or inactive cost center that has no allocation — thrown by JournalRepository posting. |
| ACC-5009 | CostCenterUnknown | Cost center '{0}' does not match any active cost center for this company and cannot be posted. | At journal/document posting, a line's cost-center code resolves to no cost_centers master row — thrown by GlPosting.ApplyCostCenters (Step 3, J-3). |
| ACC-5010 | CostCenterRequired | Account '{0}' requires a cost center; the journal line has none. | At journal/document posting, a line booked to an account flagged cost_required carries no cost center — thrown by GlPosting.ApplyCostCenters (Step 3, J-3). |
| ACC-5011 | DocumentPostingAccountMissing | Document posting account '{0}' is missing, inactive, deleted, or not postable for this company. | At document GL posting, a mapped account code does not resolve against chart_of_accounts — thrown by GlPosting.ResolveAccount (Step 3, J-2). |
| ACC-5012 | DocumentAlreadyPostedToGl | Document '{0}' already has a posted general-ledger entry and cannot be posted twice. | At document GL posting, a live journal entry already exists for the same source document — thrown by GlPosting.PostInTransaction (Step 3, J-2). |
| ACC-5013 | DocumentTotalMismatch | Document '{0}' stored total {1} does not match the total recomputed from its lines ({2}); posting uses the stored total. | At invoice posting, the stored grand_total disagrees with lines − header discount + header extra + tax — reported (not thrown) by InvRepo.Post; the stored total wins for GL, party_ledger and the credit guard (Step 5, I-1). |
| ACC-5014 | DocumentKindNotPostable | Document kind '{0}' cannot be posted through the invoice posting path. | At invoice posting, a kind whose correct posting engine is not InvRepo (stock transfer / inventory count via InvoiceWin would fabricate stock, sweep I-6/I-7) is blocked — thrown by InvRepo.Post (Step 5). |
| ACC-5015 | ExchangeRateMissing | No exchange rate is available for currency '{0}': the document carries no rate and no master rate exists on or before {1}. | At journal/document posting, a foreign-currency entry whose header/document rate is absent (<= 0) and for which currency_rates holds no rate on or before the entry date — thrown by FxRates.Resolve (Step 7, J-5). Nothing is written. |
| ACC-5016 | BankStatementNotReconciled | The bank statement cannot be closed while its difference is not zero. | At BankRecWin statement close (OperationsService.CloseBankStatementAsync, Step 8, BNK-01): Difference = closing − opening − matched book total is non-zero, so the statement still disagrees with the books and stays open. |
| ACC-5017 | StatementLineAlreadyMatched | The statement line is already matched to a book line. | At statement-line matching (OperationsService / OperationsRepository, Step 8): the line must be unmatched before it can be matched to a different book line. |
| ACC-5018 | BudgetExceededAnnual | Posting this entry would exceed the annual budget '{0}'. Limit: {1}; actual before this entry: {2}; this entry: {3}; overage: {4}. | At journal/document posting, the entry would push the (account, cost center) actual for the fiscal year past an Active budget line whose annual action is Stop — thrown by BudgetGuard inside the posting transaction (Phase B 055); the whole posting rolls back and the block is recorded in budget_control_events. The Phase B design proposed ACC-5009 for this code, but Step 3 had already consumed ACC-5009/5010 for cost-center validation, so the guard takes the next free ACC codes. No override exists in v1 (decision BG1). |
| ACC-5019 | BudgetExceededMonthly | Posting this entry would exceed the accumulated monthly budget '{0}' through this month. Limit: {1}; actual before this entry: {2}; this entry: {3}; overage: {4}. | Same guard as ACC-5018, for the accumulated-monthly horizon (budget distributed through the entry's month vs actuals through the same month) when the budget's monthly action is Stop — thrown by BudgetGuard (Phase B 055). |
| ACC-5032 | InvoiceTotalNotPositive | Invoice '{0}' total {1} must be greater than zero. | A cash, credit, checks, or card financial invoice (sales, purchase, or POS) was saved, posted, converted, reposted, or imported with a zero or negative account total — thrown by InvoiceTotalGuard. Stock entry/exit documents are exempt because they affect inventory only and create no journal voucher. |
| AUTH-2001 | InvalidCredentials | The username or password is incorrect | Sign-in failed. Internal code for every generic credential failure; the user only ever sees the generic message. |
| AUTH-2002 | AccountLocked | This account is locked. Sign-in was refused. | Sign-in refused because the account is locked (internal code; not shown to the user). |
| AUTH-2003 | AccountLockedNow | The account was locked after repeated failed sign-in attempts. | The sign-in attempt that caused the account to lock (internal code; not shown to the user). |
| AUTH-2004 | PasswordPolicyViolation | Administrator password does not meet the password policy: {0} | Administrator password refused at company creation by the enterprise password policy (CoCreateSvc). |
| AUTH-2005 | PermissionDenied | You do not have permission to perform this operation. | A permission-gated window or destructive action was refused because the signed-in user's loaded permission set lacks the required catalog permission (RBAC gates: PrmWin open, BkpWin create/restore, ComWin permanent delete, BinWin purge, RestoreCoWin restore). Reported via AppHost.Errors at every denial; the user sees the localized denial message. |
| AUTH-2006 | PermissionLoadFailed | The signed-in user's permissions could not be loaded. | Loading the signed-in user's effective permissions into the session failed after a successful sign-in (AuthServ session wiring). Non-administrators continue with an empty permission set (fail closed); administrators fall back to the full catalog so a loader failure can never lock an administrator out. |
| CO-3001 | CompanyRecordNotFound | The local company record required to open this company was not found. | Local company record not found when opening a company (ComWin). |
| CO-3002 | CompanyDatabasePathMissing | Company database path is not set. | Company record has no database path configured (ComWin). |
| CO-3003 | PostgresDatabaseNameMissing | PostgreSQL database name is not set. | PostgreSQL company record has no database name (ComWin). |
| CO-3004 | PostgresConnectionMissing | Current PostgreSQL connection is not available. | No PostgreSQL connection string is available for the company (ComWin). |
| CO-3005 | CompanyLoadFailed | Failed to load companies | Loading the company list failed (ComWin). |
| CO-3006 | CompanyOpenFailed | Unable to open company | Default code for company open/switch failures reported inside ComWin and the company services. |
| CO-3007 | CompanyCoaTemplateNotFound | The selected chart of accounts template could not be found. | Company creation refused because the selected COA template code does not resolve to a loadable .shc template (CoCreateSvc); creation never falls back to a different chart silently. |
| CO-3009 | PostgresSettingsRequired | PostgreSQL settings are incomplete. | PostgreSQL company creation/opening refused because host, database, user, or port is missing or invalid (StpWiz page 2, CoCreateSvc). |
| CO-3010 | PostgresCredentialFailed | The saved PostgreSQL password could not be read. | The DPAPI-protected PostgreSQL password on the company record could not be protected or unprotected; the password is never stored or shown in plaintext. |
| CO-3011 | PostgresBundleFailed | The bundled PostgreSQL could not be started. | The bundled PostgreSQL binaries are missing or initdb/pg_ctl failed while initializing or starting the bundled server (PgBundle). |
| CO-3012 | PostgresVendorActivationRequired | The bundled PostgreSQL must be activated by ShouTech employees first. | No vendor-set bundled PostgreSQL password exists yet; only ShouTech employees set it during installation/activation — the customer never sets, sees, or changes it (PgBundle vendor store). |
| DATA-4001 | ExportPermissionDenied | You do not have permission to export data (DATA.EXPORT). | *Reserved* — DatWin export refused for missing DATA.EXPORT permission. The gate lives in DatWin, which is owned by the parallel fixes branch; conversion lands with that branch. |
| DATA-4002 | ExportFailed | The export could not be completed. | Export failed (DataExportSvc and export paths). |
| DATA-4003 | ImportFailed | The import could not be completed. | Import failed (catalogued for the import paths; wired incrementally). |
| DATA-4004 | ImportPermissionDenied | You do not have permission to import data (DATA.IMPORT). | Step 10 — every data-exchange import (STEI package, dataset package, Excel, .shx) refused by the service-layer gate in DataExchangeGuard when DATA.IMPORT is missing; the denial is also written to the security audit log (DATA_IMPORT_DENIED). |
| DATA-4005 | BalanceImportNotAllowed | Balances and stock quantities cannot be imported from a spreadsheet or a single-table dataset package. They change only through posted stock movements. | Step 10 — Excel import of an engine-owned balance dataset (opening stock / cost layers) refused; balance columns on master datasets are stripped and reported instead of overwriting live balances. |
| DATA-4006 | DocumentImportRequiresPackage | Documents and journal entries cannot be imported from a spreadsheet or a single-table dataset package. | Step 10 — Excel import of a transactional dataset (sales/purchase documents and lines, stock movements, journal entries and lines, production orders, cheques) refused. Post the documents, or import a full company .stei package so headers, lines, journal and stock effects arrive together. |
| DATA-4007 | PostingOwnedDatasetImportNotAllowed | Transactional and balance data cannot be imported as a single-table .stei dataset package, because that would bypass the posting engines. | Single-table .stei dataset import/export refused for every non-master dataset (documents and lines, journal entries and lines, stock movements, opening stock, cost layers, production orders, cheques, company data) at both DataExportSvc (canonical catalog policy, never caller-supplied) and SteiSvc (master-table allowlist in DataExchangeGuard); refusal is audit-logged as DATA_IMPORT_DENIED and writes nothing. Master-data dataset packages still import, with engine-owned balance columns (items.qty_on_hand/avg_cost, sales_rep_targets actuals, party opening-balance marker) stripped and reported. Full company package import and backup restore are unaffected. |
| DB-1001 | DatabaseConnectionFailed | Could not connect to the database. | Database connection could not be opened (also Classify default for timeouts). |
| DB-1002 | DatabaseFileMissing | Company database file not found. | Company database file does not exist (ComWin company-open verification). |
| DB-1003 | MigrationFailed | A database migration failed. | Schema migration failed (SchMig). |
| DB-1004 | DatabaseNotInitialized | Company database file is not properly initialized. | Company database exists but is not initialized (no companies table; ComWin verification). |
| DB-1005 | DatabaseQueryFailed | A database operation failed. | A database query failed (Classify default for DB exceptions; dashboard collectors in DataServ). |
| DB-1006 | UnsupportedDatabaseProvider | Unsupported database provider. | Configured database provider is not supported (ComWin company-open). |
| DB-1007 | PostgresAuthFailed | PostgreSQL sign-in failed. | PostgreSQL rejected the user name or password (SQLSTATE 28P01/28000) during wizard test-connection, database creation, or company open; the password is the one chosen when PostgreSQL was installed. |
| INV-6001 | InventoryOperationFailed | The inventory operation could not be completed. | Default code for inventory operation failures (Inventory service and repositories). |
| INV-6002 | StockValuationFailed | Stock valuation failed for item '{0}'. | Thrown by StockValuationEngine when a movement cannot be valued (e.g. an issue exceeds the available quantity for a item that does not allow negative stock) (Step 6, Phase B 053). |
| INV-6003 | RecalculationFailed | The Recalculate Costs job failed. | Thrown by StockRecalculationService when a replay fails; the job row in stock_revaluation_jobs is marked Failed with the error (Step 6, Phase B 053). |
| INV-6004 | RecalculationClosedPeriod | Recalculate Costs cannot rewrite movements in a closed fiscal period (from date '{0}'). | Thrown by StockRecalculationService when the replay range touches a closed/locked fiscal period or a closed fiscal year (Step 6, Phase B 053). |
| INV-6005 | BatchSerialRequired | Batch or serial data is required to post item '{0}'. | Thrown by the batch/serial allocator (StockValuationEngine path) when a batch/serial-tracked item is posted without the required batch or serial data (Phase B 054). |
| INV-6006 | BatchStockInsufficient | Batch '{0}' does not hold enough stock for item '{1}'. | Thrown when an issue allocation exceeds the chosen batch's balance at the warehouse, or FEFO/FIFO auto-allocation cannot cover the issue from batch balances (Phase B 054). |
| INV-6007 | SerialUnavailable | Serial '{0}' is not available in stock for item '{1}'. | Thrown when an issued serial does not exist, is not InStock, or sits at another warehouse; also on a double issue of the same serial (Phase B 054). |
| INV-6008 | SerialDuplicate | Serial '{0}' already exists for item '{1}'. | Thrown when a receipt tries to create a serial number that already exists for the item (database UNIQUE is the backstop) (Phase B 054). |
| INV-6009 | BatchAllocationMismatch | The batch/serial allocations do not match the movement quantity for item '{0}'. | Thrown when batch allocations do not sum to the movement quantity, the serial count differs from the quantity, or a serial quantity is not a whole number (Phase B 054). |
| INV-6010 | BatchExpired | Batch '{0}' for item '{1}' expired on {2} and cannot be issued. | Thrown when an issue allocates an expired batch without the INV.BATCH.EXPIREDOVERRIDE permission path (decision B1) (Phase B 054). |
| INV-6011 | QualityGateBlocked | A rejected quality inspection blocks document '{1}' for item '{0}'. | Thrown by QualityGate.CheckOutgoing when a REJECTED outgoing inspection exists for the document — blocks in both gate modes (Phase B 056). |
| INV-6012 | QualityQuarantinedSale | Item '{0}' is in quarantine awaiting quality inspection and cannot be sold in Stop gate mode (document '{1}'). | Thrown by QualityGate.PlanQuarantineDraw when a sale's shortfall exists only in quarantine and QC_GATE_MODE = Stop (Phase B 056). |
| INV-6013 | QualityOutgoingInspectionRequired | Item '{0}' requires an accepted outgoing quality inspection before document '{1}' can be delivered (Stop gate mode). | Thrown by QualityGate.CheckOutgoing in Stop mode when no accepted outgoing inspection exists for the document (Phase B 056, decision Q4). |
| INV-6014 | QualityInspectionStateInvalid | The quality inspection for document '{0}' cannot change state from '{1}'. | Thrown when a completed (non-Draft) inspection is edited or completed again, when a mandatory line is unjudged at completion, or when an inspection does not exist (Phase B 056). |
| INV-6015 | QualityInspectionQtyMismatch | Accepted and rejected quantities for document '{0}' do not add up to the inspected quantity, or the disposition is missing. | Thrown by QualityGate completion when accepted + rejected ≠ total, quantities are negative, or a rejected part has no valid disposition (Phase B 056). |
| INV-6016 | QualityTemplateInvalid | Quality template '{0}' is invalid. | Thrown by QualityService/QualityRepository when a template references an unknown or duplicated parameter, or a line's criteria do not match its parameter kind (Phase B 056). |
| SAL-7011 | StockReservationInvalid | The reservation for '{0}' exceeds the available stock. | Thrown by the stock-reservation flow when a reservation state or consumption quantity is invalid for the item/order line (stock reservation, migration 139). |
| SAL-7030 | StockReservedByOrder | The stock for '{0}' is reserved for sales orders and cannot be issued here. | Thrown by StockValuationEngine when an issue would draw into stock reserved for sales orders beyond the issuing order's own consumption (stock reservation, migration 139). |
| SAL-7031 | CustomerSettlementAccountInvalid | The customer's settlement account '{0}' is not a postable chart account. Fix the account on the customer card before posting. | Thrown by GlPosting.ResolveCustomerAccount when parties.gl_account_code is set but does not resolve to a postable chart account (Stage 2 sales per-customer settlement account). |
| LIC-8001 | LicenseCheckFailed | The license could not be verified. | License check failed (License service). |
| EIN-9001 | EinvoiceNotConfigured | E-invoicing is not configured for this company. | Thrown by EinvSvc when no enabled einvoice_config row exists for the company (Gulf e-invoicing, migration 142). |
| EIN-9002 | EinvoiceInvoiceNotPosted | Only a posted sales invoice can be sent as an e-invoice. | Thrown by EinvSvc when the document is not a posted sales invoice or sales return (Gulf e-invoicing, migration 142). |
| EIN-9003 | EinvoiceValidationFailed | The e-invoice did not pass validation: {0} | Thrown by EinvSvc when local e-invoice validation reports rule failures (Gulf e-invoicing, migration 142). |
| EIN-9004 | EinvoiceSellerVatInvalid | The company VAT number is missing or invalid for e-invoicing. | Thrown by EinvSvc when the seller VAT number fails the country format check (Gulf e-invoicing, migration 142). |
| EIN-9005 | EinvoiceBuyerVatInvalid | The customer VAT number is invalid for a standard e-invoice. | Thrown by EinvSvc when a standard (B2B) e-invoice carries an invalid buyer VAT number (Gulf e-invoicing, migration 142). |
| EIN-9006 | EinvoiceCurrencyUnsupported | E-invoicing requires invoices in {0}. | Thrown by EinvSvc when the invoice currency is not the e-invoice currency (Gulf e-invoicing, migration 142). |
| EIN-9007 | EinvoiceSigningUnavailable | No e-invoice signing certificate is configured. | Thrown by EinvSvc when submission needs a signature but no certificate is available from secure storage (Gulf e-invoicing, migration 142). |
| EIN-9008 | EinvoiceOnboardingRequired | E-invoice onboarding (CSID) is required before submission. | Thrown by EinvSvc when the company has no compliance/production CSID yet (Gulf e-invoicing, migration 142). |
| EIN-9009 | EinvoiceSubmissionFailed | The e-invoice submission failed: {0} | Thrown by EinvSvc when the authority endpoint cannot be reached or returns an unusable response (Gulf e-invoicing, migration 142). |
| EIN-9010 | EinvoiceRejected | The tax authority rejected the e-invoice: {0} | Thrown by EinvSvc when the authority returns a rejection for the submitted e-invoice (Gulf e-invoicing, migration 142). |
| EIN-9011 | EinvoiceAlreadySubmitted | This invoice already has a cleared or reported e-invoice. | Thrown by EinvSvc to refuse a duplicate submission for an already cleared/reported invoice (Gulf e-invoicing, migration 142). |
| EIN-9012 | EinvoiceTotalsMismatch | E-invoice totals do not reconcile with the invoice totals. | Thrown by EinvSvc when generated e-invoice totals differ from the stored invoice totals (Gulf e-invoicing, migration 142). |
| CRM-9001 | CrmLeadAlreadyConverted | Lead '{0}' has already been converted. | Thrown by CrmRepository.ConvertLeadAsync when the lead already carries conversion links (Phase B 057). |
| CRM-9002 | CrmLeadStateInvalid | Lead '{0}' cannot change state as requested. | Thrown when an unqualified lead is converted, a lead is missing, or a status edit tries to forge Converted (Phase B 057). |
| CRM-9003 | CrmOpportunityStageInvalid | Opportunity stage '{0}' is invalid. | Thrown when an opportunity or stage move references a stage/opportunity that does not exist for the company (Phase B 057). |
| CRM-9004 | CrmQuotationPartyMissing | A quotation cannot be created for '{0}'. | Thrown when an opportunity has no customer party, or the company Guid needed for the chain-compatible quotation cannot be resolved (Phase B 057, decision C3). |
| CRM-9005 | CrmActivityTargetInvalid | Activity '{0}' must target exactly one of a lead, an opportunity or a party. | Thrown when an activity carries zero or several targets, or a completion targets a non-planned activity (Phase B 057). |
| CRM-9006 | CrmLostReasonRequired | A lost reason is required when opportunity '{0}' is marked lost. | Thrown by CrmRepository.MoveStageAsync when the target stage is Lost and no lost reason was supplied (Phase B 057). |
| CRM-9007 | CrmDuplicateLeadOrParty | A lead or customer with the same email or phone already exists: '{0}'. | Thrown on lead save when email/phone matches another lead or party. |
| CRM-9008 | CrmOpportunityItemInvalid | Opportunity item '{0}' must have a quantity greater than zero and a non-negative price. | Thrown by opportunity item validation. |
| CRM-9009 | CrmServiceRequestInvalid | Service request '{0}' is invalid. | Thrown by CrmService/CrmRepository for missing party/subject, bad kind/priority/status/dates, unknown warranty/contract link, duplicate number, or changing a Closed/Cancelled request (stage 8, migration 153). |
| MFG-1001 | BomCycleDetected | Bill of items for '{0}' references itself directly or through other bills of items; the cycle must be removed before the BOM can be used. | Thrown by BomRepository explosion / save validation when a BOM references its own finished item directly or transitively (Build 058). |
| MFG-1002 | BomNotFoundOrInactive | Bill of items '{0}' was not found or is not active for this company. | Thrown when an explosion, order fetch or planning run references a missing/inactive BOM version (Build 058). |
| MFG-1003 | MfgOrderStageInvalid | Manufacturing order '{0}' cannot perform this action in status '{1}'. | Thrown by the staged workflow (Confirm/Issue/Finish/Close/Cancel) when the order's status does not allow the transition (Build 058). |
| MFG-1004 | MfgIssueExceedsRequired | Issuing {1} of '{0}' would exceed the required quantity on the order. | Thrown by MfgOrderRepository.IssueAsync when a staged issue exceeds the line's remaining required quantity (Build 058). |
| MFG-1005 | MfgFinishExceedsPlanned | Receiving {1} of '{0}' would exceed the planned production quantity. | Thrown by MfgOrderRepository.FinishAsync when a receipt exceeds the order's remaining planned quantity (Build 058). |
| MFG-1006 | PlanningConversionInvalid | Planning row '{0}' cannot be converted in status '{1}'. | Thrown by PlanningRepository conversions when the row is not Planned/Suggested or was already converted (Build 058). |
| MFG-1007 | WorkCenterNotFound | Work center '{0}' was not found for this company. | Thrown when a BOM routing step references an unknown work center (migration 147). |
| MFG-1008 | JobCardSequenceViolation | Job card step {0} cannot start before the previous step is completed. | Thrown by MfgOpsRepository.StartJobCardAsync (migration 147). |
| MFG-1009 | JobCardQtyExceedsPlanned | Completed plus scrap quantity {1} exceeds the planned quantity {2} on job card '{0}'. | Thrown by MfgOpsRepository.CompleteJobCardAsync (migration 147). |
| MFG-1010 | JobCardStateInvalid | Job card '{0}' cannot perform this action in status '{1}'. | Thrown by job-card actions in the wrong status (migration 147). |
| MFG-1011 | MfgReturnExceedsIssued | Returning {1} of '{0}' would exceed the quantity issued to this order. | Thrown by MfgOrderRepository.ReturnAsync when a item return exceeds the line's consumed quantity (stage 6). |
| HR-1001 | HrEmployeeCodeDuplicate | Employee code '{0}' already exists for this company. | Thrown by HrRepository.SaveEmployeeAsync on a duplicate employee code (Build HR 065). |
| HR-1002 | HrEmployeeInvalid | Employee '{0}' has invalid data and cannot be saved. | Thrown when an employee card fails validation (missing code/name/hire date, terminated without a termination date) (Build HR 065). |
| HR-1003 | HrLeaveBalanceInsufficient | Leave balance is insufficient for '{0}': the requested days exceed the available balance. | Thrown by HrRepository.ApproveLeaveAsync when approval would take the balance negative and the caller holds no HR.LEAVE.OVERRIDE (Build HR 065). |
| HR-1004 | HrLeaveStateInvalid | The leave application cannot change state from '{0}'. | Thrown when approve/reject/cancel targets an application that is not in an actionable status (Build HR 065). |
| HR-1005 | HrPayrollAlreadyPosted | Payroll run '{0}' is already posted. | Thrown when a posted run is regenerated, edited or posted again; reverse it first (Build HR 065). |
| HR-1006 | HrPayrollStateInvalid | Payroll run '{0}' is not in a state that allows this operation. | Thrown for missing/empty/zero runs, un-finalize or reversal of a non-posted run, payslip-line edits on a posted run, system-line tampering, and unpaid deductions that exceed the expense debits (Build HR 065). |
| HR-1007 | HrSalaryStructureInvalid | Salary structure '{0}' is invalid. | Thrown when a structure or assignment fails validation (no lines, bad calc values, missing structure/employee) (Build HR 065). |
| HR-1008 | HrMasterInUse | This record is still referenced by other data and cannot be deleted. | Thrown when deleting a department/designation/employee/leave type that other HR data references; employees with payslips can never be deleted (Build HR 065). |
| HR-1009 | HrEmployeeNotPayable | Employee '{0}' is terminated and cannot receive a salary assignment or payroll. | Thrown by HrService.SaveAssignmentAsync for a terminated employee (Build HR 065). |
| HR-1010 | HrMasterCodeDuplicate | Code '{0}' already exists for this company. | Thrown on duplicate department/designation/leave-type/component/structure codes (Build HR 065). |
| HR-1011 | HrFormulaInvalid | The salary formula is invalid: {0} | Thrown when a bounded payroll formula fails validation or evaluation (migration 148). |
| HR-1012 | HrSlabInvalid | The tax slab table is invalid: {0} | Thrown when slab bands overlap/are out of range or a slab line has no active table (migration 148). |
| HR-1013 | HrPayrollSettingsInvalid | The payroll settings are invalid: {0} | Thrown for an unknown divisor mode or a non-positive custom divisor (migration 148). |
| HR-1014 | HrBankFileInvalid | The bank payment file cannot be created: {0} | Thrown for a non-posted run or a bank-paid employee without bank details (migration 148). |
| HR-1015 | HrLoanInvalid | The employee loan is invalid: {0} | Thrown by HrRepository.CreateLoanAsync/CancelLoanAsync for duplicate numbers, bad amounts/dates/accounts, or cancelling a loan with recoveries (stage 7, migration 152). |
| HR-1016 | HrLeaveOverlap | Employee '{0}' already has approved leave overlapping this period. | Thrown by HrRepository.ApproveLeaveAsync when another approved application overlaps (stage 7). |
| POS-1001 | PosNoOpenSession | No POS session is open for this sale. | Thrown by PosService.RequireSessionForSaleAsync and re-checked by InvRepo.Post inside the posting transaction when a POS context names no open session and session-less mode is off (Build POS 066). |
| POS-1002 | PosSessionAlreadyOpen | Terminal '{0}' already has an open session. | Thrown by PosRepository.OpenSessionAsync on a second open for the same terminal (Build POS 066). |
| POS-1003 | PosSessionStateInvalid | The POS session state does not allow this operation. | Thrown for closing a non-open/missing session and negative opening or counted cash (Build POS 066). |
| POS-1004 | PosTenderMismatch | The tenders do not settle the bill exactly. | Thrown by PosTenderMath.ValidateSaleTenders and InvRepo's POS tender validation when applied tenders ≠ the stored bill total, or paid_amount ≠ collected tenders (Build POS 066). |
| POS-1005 | PosTenderInvalid | A tender is invalid. | Thrown by PosTenderMath for unknown tender types, negative amounts, cash handed over below the cash applied, card over-tender, or on-account for a walk-in (Build POS 066). |
| POS-1006 | PosReturnExceedsSold | The return quantity exceeds what the original bill still has returnable. | Thrown by PosTenderMath.ValidateReturnQuantities when a return line exceeds sold − already returned (Build POS 066). |
| POS-1007 | PosReturnOriginalInvalid | The original POS bill for this return is invalid or was not found. | Thrown when a return targets a missing/non-posted/non-POS bill or a line not on it, and by PosPosting when the post-return settlement adjustment cannot complete (Build POS 066). |
| POS-1008 | PosHeldBillNotFound | The held bill was not found. | Thrown by PosRepository.RecallHeldBillAsync for an unknown held bill (Build POS 066). |
| POS-1009 | PosHeldBillStateInvalid | The held bill is not in a state that allows this operation. | Thrown when recalling/cancelling a bill that is not Held, or holding an empty/invalid bill (Build POS 066). |
| POS-1010 | PosSessionlessNotAllowed | Session-less selling is enabled but this user may not bypass sessions. | Thrown by PosService.RequireSessionForSaleAsync when pos_settings.allow_sessionless is on but the caller lacks POS.SESSION.BYPASS (Build POS 066). |
| POS-1011 | PosHeldBillLimitReached | The held-bills limit of {0} has been reached. | Thrown by PosRepository.HoldBillAsync when the session (or cashier, session-less) already holds pos_settings.held_bills_limit bills (OptWin L4). |
| POS-1012 | PosReturnWindowExpired | This bill is older than the {0}-day returns window and can no longer be returned. | Thrown by PosRepository.GetOriginalBillAsync and the InvRepo POS-return validation when the original sale predates pos_settings.returns_window_days (OptWin L4). |
| POS-1013 | PosSettingsInvalid | The POS settings are invalid: {0} | Thrown by PosService.SaveSettingsAsync when a POS setting is out of range (OptWin L4/L5). |
| POS-1014 | PosLoyaltyInvalid | The loyalty redemption is invalid: {0} | Thrown by the InvRepo POS loyalty validation when loyalty is off, the customer is missing, or redemption exceeds balance, cap or minimum (OptWin L5). |
| POS-1015 | PosPaymentMethodInvalid | The payment method '{0}' is not enabled for POS or needs a reference. | Thrown by the InvRepo POS tender resolution when a tender names a method that is missing, not POS-enabled, or missing its required reference (OptWin L7). |
| POS-1016 | PosCommissionConfigInvalid | Payment method '{0}' charges commission but has no commission account. | Thrown by the InvRepo POS tender resolution when commission_pct > 0 but commission_account_code is empty (OptWin L7). |
| POS-1017 | PosDenominationInvalid | The cash denomination count is invalid: {0} | Thrown by PosRepository.CloseSessionWithDenominationsAsync for empty, negative or duplicate denomination rows (POS X/Z). |
| POS-1018 | PosTerminalTaskInvalid | The terminal task configuration is invalid: {0} | Thrown by PosService/PosRepository terminal task and touch validation (OptWin L6). |
| PUR-1001 | RequisitionNotEditable | A requisition can only be edited before submission or after rejection. | Thrown by PurchaseRequisitionWorkflowService.UpdateDraftAsync when a workflow row exists in any state other than Rejected (P2P A1, migration 107). |
| PUR-1002 | RequisitionCancelBlocked | A requisition that has been converted, closed, or already cancelled cannot be cancelled. | Thrown by PurchaseRequisitionWorkflowRepository.CancelAsync from a terminal state or when any document_links row exists for the requisition (P2P A1, migration 107). |
| PUR-1003 | RequisitionCloseInvalid | Only a fully converted requisition can be closed. | Thrown by PurchaseRequisitionWorkflowRepository.CloseAsync when the workflow is not in the Converted state (P2P A1, migration 107). |
| PUR-1004 | RequisitionStateInvalid | The requisition state does not allow this operation. | Thrown by PurchaseRequisitionWorkflowRepository.SubmitAsync when a workflow row exists in a state other than Rejected (P2P A1, migration 107). |
| PUR-1005 | RequisitionReasonRequired | A reason is required for this requisition action. | Thrown by the requisition service/repository when a cancel is attempted without a reason (P2P A1, migration 107). |
| PUR-1006 | LandedCostAlreadyBookedNeedsAccount | Landed-cost charge '{0}' is marked AlreadyBooked but has no expense account. | Legacy: the AlreadyBooked credit mode was superseded by Linked mode (PUR-1009/1010) in the Critical-1 redesign; new drafts cannot select it. Still thrown by PurchaseLandedCostRepository.PostCore when posting an interim-108 draft whose AlreadyBooked charge carries no expense account (migration 108). |
| PUR-1007 | LandedCostPayeeNotFound | Landed-cost charge '{0}' names payee party {1}, which is not an active party of this company. | Thrown by PurchaseLandedCostRepository.CreateDraftAsync when a charge payee is not an active party (parties.ledger_id) of the company (Landed-cost completion, migration 108). |
| PUR-1008 | LandedCostReceiptSelectionInvalid | The landed-cost voucher selects no eligible receipt lines. | Thrown by PurchaseLandedCostRepository.CreateDraftAsync when the receipt/line selection yields no stock-valued lines (Landed-cost completion, migration 108). |
| PUR-1009 | LandedCostDocumentAlreadyLinked | Supplier document {1} is already consumed by posted landed-cost voucher '{0}'. | Thrown by PurchaseLandedCostRepository when a charge links a supplier document already consumed by another posted (non-reversal) landed-cost voucher — checked at draft creation and again at posting (Critical-1 duplicate-liability prevention, migration 108). |
| PUR-1010 | LandedCostLinkedDocumentInvalid | Charge '{0}' cannot link to supplier document {1}. | Thrown by PurchaseLandedCostRepository.CreateDraftAsync when a Linked charge names a document that is missing/unposted, in another currency, has no unique determinable cost debit in its posted journal, or is smaller than the charge amount (migration 108). |
| PUR-1011 | SupplierBillReferenceDuplicate | Supplier bill '{0}' already exists for this supplier on invoice {1}. | Thrown by BOTH supplier-invoice paths when the (company, supplier, normalized reference) already exists on another purchase invoice: the chain path (OrderDocumentRepository.CreatePurchaseInvoiceAsync, I1) and the manual path (InvRepo.EnsureUniqueSupplierInvoiceReference). Migration 111 adds bill_date; uniqueness itself is mig 084's partial index plus this application check across both company keys. |
| PUR-1012 | AdvancePurchaseOrderMismatch | Supplier advance cannot be applied to '{0}': the purchase order does not match. | Thrown by JournalRepository.PostAsync when an advance-flagged PAY voucher names no live Posted PO of the linked supplier in the company, and by ReconciliationRepository.AllocateAsync when an advance is allocated to an invoice whose document_links ancestry does not contain the advance's PO (P2P B2, migration 110). |
| PUR-1013 | AdvanceReversalBlockedWhileConsumed | Supplier advance '{0}' is partly consumed and cannot be reversed. | Thrown by PartyLedger.UnallocateVoucherPayments (inside the shared journal reversal) while any ADVANCE allocation exists for the advance's party-ledger entry; reverse the advance allocations in PayRecWin first (P2P B2, migration 110). |
| PUR-1014 | WithholdingConfigurationInvalid | Withholding rule '{0}' has no valid withholding payable account. | Thrown by WithholdingTax.Evaluate when a withholding rule (migration 114) is an unreviewed starter rule, carries a rate outside (0, 100], a negative threshold, or points at a missing/non-postable payable account; also thrown by TaxSvc.SaveRule when a withholding rule is saved without a payable account / valid threshold mode (P2P W1). |
| PUR-1015 | WithholdingExceedsPayable | Withholding {1} on invoice '{0}' exceeds the amount payable to the supplier. | Thrown by both supplier-invoice posting paths (InvRepo.Post and OrderDocumentRepository.CreatePurchaseInvoiceAsync) when the computed withholding exceeds the invoice's gross payable (P2P W1, migration 114). |
| PUR-1016 | WithholdingRuleNotFound | Withholding tax code '{0}' has no active withholding rule for this company on the document date. | Thrown by WithholdingTax.Evaluate when an invoice-level or supplier-default withholding code names no active withholding rule at the document date, or the company's tax system is not enabled (P2P W1, migration 114). |
| PUR-1017 | PurchaseReceiptReversalBlocked | Document '{0}' cannot be reversed while downstream purchase documents are linked to it. | Thrown by OrderDocumentRepository.ReversePurchaseReceiptDocumentAsync when an RCV has a matched Draft/Posted purchase invoice, a posted receipt return, posted landed cost, or a QC inspection, or an RCR's source receipt is no longer Posted. |
| PUR-1018 | PurchaseReceiptNotReversible | Document '{0}' cannot be reversed in its current state. | Thrown by OrderDocumentRepository.ReversePurchaseReceiptDocumentAsync for a non-RCV/RCR or non-Posted document, an already-reversed document, incomplete stock-movement history, or a positive total with no live GL entry. |
| SYS-0001 | UnknownError | An unexpected error occurred. | Fallback for any error with no better code; also what an unregistered code resolves to. |
| SYS-0002 | DispatcherUnhandled | An unexpected error interrupted the current operation. | Unhandled exception on the UI dispatcher (global handler fallback). |
| SYS-0003 | AppDomainUnhandled | An unexpected error occurred in the application. | Unhandled AppDomain exception (global handler fallback). |
| SYS-0004 | UnobservedTaskException | A background task failed. | Task exception that was never observed (global handler fallback). |
| SYS-0005 | NonFatalInternalFailure | A non-critical internal operation failed and was recovered. | Default code for non-fatal internal failures caught and reported inside services and helpers. |
| SYS-0006 | ConfigurationLoadFailed | The application configuration could not be loaded. | Application configuration (appset.json) failed to load. |
| SYS-0007 | FileAccessFailed | A file could not be accessed. | File access failure (Classify default for IO/unauthorized-access exceptions). |
| SYS-0009 | StartupFailed | The application could not start. | Failure inside the splash/startup sequence (SplWin, Lang). |
| SYS-0010 | SettingsLoadFailed | Settings could not be loaded; defaults were used. | User/window preferences failed to load (defaults are used). |
| SYS-0011 | SettingsSaveFailed | Settings could not be saved. | User/window preferences failed to save. |
| UI-7001 | WindowOperationFailed | The window operation could not be completed. | Default code for failures caught inside a window's operations. |
| UI-7002 | ShellOperationFailed | A main window operation could not be completed. | Default code for failures caught inside the main shell (MWin) and its view model. |
| UI-7003 | WindowLoadFailed | The window could not be loaded. | Window failed to load (catalogued for window-load paths; wired incrementally). |
| UI-7004 | NavigationFailed | Navigation could not be completed. | Navigation/report routing failed (RptNav). |
| APR-8701 | ApprovalRequired | Document requires approval before posting. | Unified approval gate (migration 176): enabled policy tier applies, no approved request covers the amount. |
| APR-8702 | ApprovalAlreadyPending | A pending approval request already exists. | Duplicate submit refused. |
| APR-8703 | ApprovalSelfDecision | Creator/submitter cannot decide. | Segregation of duties in the approval engine. |
| APR-8704 | ApprovalStepNotYours | Step not assigned to this user / permission missing. | Approver, role, permission or delegation check failed. |
| APR-8705 | ApprovalExpired | Approval request expired. | Expiry window passed before a decision. |
| APR-8706 | ApprovalLimitExceeded | Amount exceeds approver authority limit. | Escalate to a higher tier. |
| APR-8707 | ApprovalPolicyInvalid | Approval policy/request invalid. | Steps, tiers or delegation window malformed. |
| APR-8708 | ApprovalRequestStateInvalid | Request state does not allow the operation. | Deciding a non-pending or missing request. |
| MSG-8801 | MsgNotConfigured | Messaging channel not configured; nothing sent. | Enqueue/dispatch with no provider configured (migration 213). |
| MSG-8802 | MsgRecipientInvalid | Message recipient invalid. | Bad party email/phone or empty body. |
| MSG-8803 | MsgSettingsInvalid | Messaging settings invalid. | Endpoint/payload/port validation in MsgSvc. |
| MSG-8804 | MsgSendFailed | Sending failed; message retries with backoff. | Offline or transport failure in dispatcher/svc worker. |
| MSG-8805 | MsgProviderRejected | Provider rejected the message. | Non-success HTTP from SMS/WhatsApp provider. |
| MSG-8806 | MsgSecretUnreadable | Secret reference cannot be resolved on this device. | DPAPI file missing/unreadable or svc env var unset. |
| MSG-8807 | MsgChannelInvalid | Unknown messaging channel. | Channel other than EMAIL/SMS/WHATSAPP/WEBHOOK. |

## 4. The reporting helper (one line per file)

Any file reports an error from its catch block in one line:

```csharp
catch (Exception ex)
{
    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.SaveAsync");
    // ...existing handling continues unchanged...
}
```

`Report(code, exception, context)` never throws. It resolves the catalog
entry and writes a coded error line (§5) whose message is
`<CatalogName> | <context>`, appending `| UnregisteredCode=<code>` when the
requested code is not in the catalog. The context is always
`File.Operation`, so a log line names the exact file and operation that
failed — this is what makes per-file maintenance practical.

## 5. Log format — logs are compatible with this catalog

`LogServ` (in `Services/Data.cs`) writes `log.log` and mirrors every error
line to `errors.log`. Both files live in the `log` folder next to the
running app (`AppContext.BaseDirectory`), falling back to
`%LOCALAPPDATA%\ShouTech\log` only when the app folder is not writable.
Compatibility with the catalog is **structural**: the
logging API itself takes the code, so no caller can produce an uncoded
error line by forgetting to paste a code into message text.

`ILogServ` has a coded overload:

```csharp
void LogError(string class, string code, string message, Exception? ex = null);
```

Every error line carries a unique incident ID and source metadata:

```
[yyyy-MM-dd HH:mm:ss.fff] [SYS-ERROR] [Class] [Company=001] [User=admin]
[ErrorId=GUID] [Code=AUTH-2002] [Name=AccountLocked]
[Window=LogWin] [SourceFile=LogWin.xaml.cs] [Method=LoginAsync] [Line=142]
<message> | Exception: <type>: <message> | StackTrace: <trace>
```

- `ErrorId` is a new GUID for each occurrence. It identifies one incident,
  not the error type. The same `Code` can therefore have many distinct IDs.
- `Code` is the stable catalog key; `Name` is its language-independent
  technical identifier. Both map directly to the English index.
- `Window`, `SourceFile`, `Method`, and `Line` are recovered from the
  exception stack (or the current stack when no exception exists). Exact
  source line numbers require matching PDB symbols at runtime; otherwise
  the line is 0 and the exception stack remains available.
- Inner exception type/message chains are written up to eight levels deep.
- The standard prefix remains timestamp, level, class, company, and user.
  Error metadata follows it in a fixed, machine-readable position.
- The English catalog in `app/Resources/Errors/En.json` is checked first.
  If an error is not in that catalog, `LogServ` checks the persistent
  `log/error-index.json` index using a stable SHA-256 fingerprint built from the exception type, source
  file, method, and exception message. Only the hash is persisted; the raw
  message is not copied into the index. A match reuses its existing
  `AUTO-NNNNNN` code and increments its occurrence count.
- A genuinely new fingerprint is appended to `log/error-index.json` with
  an English technical name, code, exception type, source, first/last seen
  timestamps, and occurrence count. The new code is then written to
  `errors.log`; the same incident is mirrored to `log.log`.
- Each occurrence still gets a separate `ErrorId` GUID. The catalog code
  identifies the error kind; the incident ID identifies one occurrence.
- The runtime index stores technical metadata in English only. It does not
  copy localized UI messages into the index.
- The pre-existing un-coded `LogError(class, message, ex)` overload
  keeps working for all current call sites: it derives the code from the
  exception (`AppError.Code` when present, otherwise `Classify`) and
  delegates to the coded overload. Un-coded calls therefore still emit
  fully coded lines.
- The exception type, message, and stack trace still follow the message,
  as before.

Example lines:

```
[2026-11-17 09:15:02.441] [SYS-ERROR] [Errors] [Company=001] [User=admin] [Code=AUTH-2002] [Name=AccountLocked] AccountLocked | LogWinVM.LoginAsync
[2026-11-17 09:16:40.102] [SYS-ERROR] [Global] [Company=001] [User=admin] [Code=DB-1005] [Name=DatabaseQueryFailed] Dispatcher unhandled exception. | Exception: Microsoft.Data.Sqlite.SqliteException: ...
```

## 6. The standing rule — every file reports its errors

This is a permanent coding standard for ShouTech (owner directive,
2026-11-17):

1. **Every working file reports the errors that happen in it** through the
   central mechanism: `AppHost.Errors.Report(code, ex, "File.Operation")`
   in the app project; the log line carries the catalog code, the catalog
   name, and the file/operation context.
2. **Silent catches are forbidden.** A `catch` block must report, rethrow,
   or wrap-and-throw. Intentionally non-fatal catches keep their
   log-and-continue behavior — reporting is added, behavior is not changed.
3. **Libraries throw, the app reports.** Code in `src/` (Domain,
   Application, Infrastructure) does not log and does not swallow: it lets
   exceptions propagate or throws `AppError` with a catalog code, and the
   app layer reports them. (The repositories' rollback-and-rethrow pattern
   is exactly this.)
4. **New codes follow §1**: next free number in the domain, constant in
   `ErrorCodes.cs`, entries in the four JSON catalogs, row in the index.

### Documented exemptions (the only non-reporting catches)

- **LogServ's own sink guards** (`Services/Data.cs`: `WriteHeader`,
  `Write`, `TrimIfTooLarge`). The logger cannot report through itself —
  calling `Report` there would recurse into the failing write path. These
  three catches exist so logging can never crash the application.
- **The error catalog's terminal fallback** (`Services/ErrorCatalog.cs`:
  the catch inside `Report` itself, and `SafeLog`'s own guard). Same
  reason: the reporting path cannot report through itself.
- **DatWin** (`Views/DatWin.xaml.cs`, 10 catches): owned by the parallel
  fixes branch (`fix/rtl-and-datwin`); listed in the coverage audit and
  converted there / on merge, not in this branch.

Coverage proof, per file, lives in `docs/ERROR_REPORTING_COVERAGE.md`.
