# ShouTech ERP — Error Catalog (the index)

Every error in ShouTech has a stable **code**. The catalog is the index that
maps a code to the error's name and its localized message. At runtime the code
is looked up in the catalog and the right error — in the user's current
language — is shown and logged. Support and maintenance work from the code:
any error dialog and any error log line carries it, and this document is the
human-readable index behind it.

- Catalog files: `app/Resources/Errors/{En,Ar,Fr,Tr}.json`
  (separate from the Lang UI catalogs on purpose, to avoid merge conflicts).
- Service: `ErrorCatalogSvc` (`app/SvcApp/ErrorCatalog.cs`),
  exposed as `AppHost.Errors`.
- Exception type: `AppError` (`src/Dom/AppError.cs`) with the
  code constants in `src/Dom/ErrorCodes.cs`.
- A legacy, unrelated in-app helper also exists
  `app/LocRes/ErrorCatalog.cs` + `app/Resources/Errors/Errors.json`, with 143
  historical grid/spreadsheet codes across APP, EXL, INV, SYS and USR domains.
  The old `INV-CNT-001` through `INV-CNT-003` stock-count identifiers remain
  indexed there for log-history compatibility; active stock-count paths now
  report the primary `INV-6022` through `INV-6024` codes. It is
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
2. Add a constant to `src/Dom/ErrorCodes.cs`.
3. Add the entry to all four `app/Resources/Errors/{En,Ar,Fr,Tr}.json` files (at minimum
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

`AppError` and `ErrorCodes` live in `src/Dom`, which has no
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
| ACC-5020 | Party blacklisted | The party is blacklisted and cannot be used on new documents. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The party is blacklisted and cannot be used on new documents. |
| ACC-5021 | Period closed for posting | Posting is not allowed: fiscal period {0} ({1} to {2}) is {3}. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Posting is not allowed: fiscal period {0} ({1} to {2}) is {3}. Guidance: Post the document in an open period, or ask a user with the period-reopen permission to reopen the period. |
| ACC-5022 | Period has unposted items | Fiscal period {0} cannot be closed because {1} unposted item(s) are still dated inside it. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Fiscal period {0} cannot be closed because {1} unposted item(s) are still dated inside it. Guidance: Post or delete the listed drafts and documents, then close the period again. |
| ACC-5023 | Earlier period still open | Fiscal period {0} cannot be closed while the earlier period {1} is still open. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Fiscal period {0} cannot be closed while the earlier period {1} is still open. Guidance: Close the periods in chronological order. |
| ACC-5024 | Period cannot be closed | Fiscal period {0} cannot be closed from its current state ({1}). | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Fiscal period {0} cannot be closed from its current state ({1}). Guidance: Only an open period of the current company can be closed. |
| ACC-5025 | Reopen reason required | Reopening fiscal period {0} requires a recorded reason. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Reopening fiscal period {0} requires a recorded reason. Guidance: Type the reason for reopening; it is stored in the period event ledger and the security audit log. |
| ACC-5026 | Unbalanced journals in period | Fiscal period {0} cannot be closed because {1} posted journal(s) in it are not balanced. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Fiscal period {0} cannot be closed because {1} posted journal(s) in it are not balanced. Guidance: Correct the unbalanced journals, then close the period again. |
| ACC-5027 | BankImportParseFailed | The bank statement file could not be read: {0}. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The bank statement file could not be read: {0}. Guidance: Check the file format and column mapping, fix the reported line, and import again. Nothing was imported. |
| ACC-5028 | BankImportEmpty | The bank statement file contains no importable lines. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The bank statement file contains no importable lines. Guidance: Choose a statement file that contains at least one dated movement. |
| ACC-5029 | BankImportTargetInvalid | The import target statement is missing, closed, or belongs to another company. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The import target statement is missing, closed, or belongs to another company. Guidance: Save or reopen a statement for this company and account, then import again. |
| ACC-5030 | BankImportMappingInvalid | The statement column mapping is incomplete: {0}. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The statement column mapping is incomplete: {0}. Guidance: Map the date and amount (or debit/credit) columns, then preview again. |
| ACC-5031 | Operations locked | Posting is not allowed: operations are locked before {0}. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Posting is not allowed: operations are locked before {0}. Guidance: Post with a date on or after the lock date, or ask the file manager to move the lock. |
| ACC-5032 | InvoiceTotalNotPositive | Invoice '{0}' total {1} must be greater than zero. A cash or credit invoice cannot be saved or posted with a zero or negative account total. | A cash, credit, checks, or card financial invoice (sales, purchase, or POS) was saved, posted, converted, reposted, or imported with a zero or negative account total — thrown by InvoiceTotalGuard. Stock entry/exit documents are exempt because they affect inventory only and create no journal voucher. |
| AUTH-2001 | InvalidCredentials | The username or password is incorrect | Sign-in failed. Internal code for every generic credential failure; the user only ever sees the generic message. |
| AUTH-2002 | AccountLocked | This account is locked. Sign-in was refused. | Sign-in refused because the account is locked (internal code; not shown to the user). |
| AUTH-2003 | AccountLockedNow | The account was locked after repeated failed sign-in attempts. | The sign-in attempt that caused the account to lock (internal code; not shown to the user). |
| AUTH-2004 | PasswordPolicyViolation | Administrator password does not meet the password policy: {0} | Administrator password refused at company creation by the enterprise password policy (CoCreateSvc). |
| AUTH-2005 | PermissionDenied | You do not have permission to perform this operation. | A permission-gated window or destructive action was refused because the signed-in user's loaded permission set lacks the required catalog permission (RBAC gates: PrmWin open, BkpWin create/restore, ComWin permanent delete, BinWin purge, RestoreCoWin restore). Reported via AppHost.Errors at every denial; the user sees the localized denial message. |
| AUTH-2006 | PermissionLoadFailed | The signed-in user's permissions could not be loaded. | Loading the signed-in user's effective permissions into the session failed after a successful sign-in (AuthServ session wiring). Non-administrators continue with an empty permission set (fail closed); administrators fall back to the full catalog so a loader failure can never lock an administrator out. |
| BIN-8201 | BinItemNotFound | The item was not found in the recycle bin. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The item was not found in the recycle bin. Guidance: Refresh the recycle bin and try again; the item may already have been restored or permanently deleted. |
| BIN-8202 | BinBlockedByAllocations | This document cannot be moved to the recycle bin because payments are allocated to it. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: This document cannot be moved to the recycle bin because payments are allocated to it. Guidance: Unallocate the payments in the reconciliation window first, then delete the document. |
| BIN-8203 | BinBlockedByLinks | This document cannot be moved to the recycle bin because other documents are linked to it. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: This document cannot be moved to the recycle bin because other documents are linked to it. Guidance: Undo or delete the linked documents (deliveries, receipts, returns) through their own windows first. |
| BIN-8204 | BinKindExcluded | This kind of document cannot be moved to the recycle bin. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: This kind of document cannot be moved to the recycle bin. Guidance: POS sales are corrected inside the POS session flow (returns and voids), not through the recycle bin. |
| BIN-8205 | BinPostedJournalPurgeBlocked | A posted journal entry cannot be permanently deleted. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A posted journal entry cannot be permanently deleted. Guidance: Restore it from the bin instead; posted journals are part of the accounting audit trail. |
| BIN-8206 | BinRestoreConflict | The item cannot be restored because a live record already uses the same code. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The item cannot be restored because a live record already uses the same code. Guidance: Rename or remove the conflicting live record first, then restore. |
| BIN-8207 | BinPurgeStillReferenced | The item cannot be permanently deleted because other records still reference it. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The item cannot be permanently deleted because other records still reference it. Guidance: Remove or reassign the referencing records first, then delete it permanently. |
| BIN-8208 | BinStateConflict | The item's recycle-bin state does not allow this operation. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The item's recycle-bin state does not allow this operation. Guidance: Refresh the recycle bin; the item may already have been deleted or restored. |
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
| CRM-9001 | CrmLeadAlreadyConverted | Lead '{0}' has already been converted. | Thrown by CrmRepository.ConvertLeadAsync when the lead already carries conversion links (Phase B 057). |
| CRM-9002 | CrmLeadStateInvalid | Lead '{0}' cannot change state as requested. | Thrown when an unqualified lead is converted, a lead is missing, or a status edit tries to forge Converted (Phase B 057). |
| CRM-9003 | CrmOpportunityStageInvalid | Opportunity stage '{0}' is invalid. | Thrown when an opportunity or stage move references a stage/opportunity that does not exist for the company (Phase B 057). |
| CRM-9004 | CrmQuotationPartyMissing | A quotation cannot be created for '{0}'. | Thrown when an opportunity has no customer party, or the company Guid needed for the chain-compatible quotation cannot be resolved (Phase B 057, decision C3). |
| CRM-9005 | CrmActivityTargetInvalid | Activity '{0}' must target exactly one of a lead, an opportunity or a party. | Thrown when an activity carries zero or several targets, or a completion targets a non-planned activity (Phase B 057). |
| CRM-9006 | CrmLostReasonRequired | A lost reason is required when opportunity '{0}' is marked lost. | Thrown by CrmRepository.MoveStageAsync when the target stage is Lost and no lost reason was supplied (Phase B 057). |
| CRM-9007 | CrmDuplicateLeadOrParty | A lead or customer with the same email or phone already exists: '{0}'. | Thrown on lead save when email/phone matches another lead or party. |
| CRM-9008 | CrmOpportunityItemInvalid | Opportunity item '{0}' must have a quantity greater than zero and a non-negative price. | Thrown by opportunity item validation. |
| CRM-9009 | CrmServiceRequestInvalid | Service request '{0}' is invalid. | Thrown by CrmService/CrmRepository for missing party/subject, bad kind/priority/status/dates, unknown warranty/contract link, duplicate number, or changing a Closed/Cancelled request (stage 8, migration 153). |
| DATA-4001 | ExportPermissionDenied | You do not have permission to export data (DATA.EXPORT). | *Reserved* — DatWin export refused for missing DATA.EXPORT permission. The gate lives in DatWin, which is owned by the parallel fixes branch; conversion lands with that branch. |
| DATA-4002 | ExportFailed | The export could not be completed. | Export failed (DataExportSvc and export paths). |
| DATA-4003 | ImportFailed | The import could not be completed. | Import failed (catalogued for the import paths; wired incrementally). |
| DATA-4004 | ImportPermissionDenied | You do not have permission to import data (DATA.IMPORT). | Step 10 — every data-exchange import (STEI package, dataset package, Excel, .shx) refused by the service-layer gate in DataExchangeGuard when DATA.IMPORT is missing; the denial is also written to the security audit log (DATA_IMPORT_DENIED). |
| DATA-4005 | BalanceImportNotAllowed | Balances and stock quantities cannot be imported from a spreadsheet. They change only through posted stock movements. | Step 10 — Excel import of an engine-owned balance dataset (opening stock / cost layers) refused; balance columns on master datasets are stripped and reported instead of overwriting live balances. |
| DATA-4006 | DocumentImportRequiresPackage | Documents and journal entries cannot be imported from a spreadsheet. Exchange them as an encrypted .stei dataset package. | Step 10 — Excel import of a transactional dataset (sales/purchase documents and lines, stock movements, journal entries and lines, production orders, cheques) refused; the .stei dataset-package path (insert-ignore, never overwrites) remains the exchange route. |
| DB-1001 | DatabaseConnectionFailed | Could not connect to the database. | Database connection could not be opened (also Classify default for timeouts). |
| DB-1002 | DatabaseFileMissing | Company database file not found. | Company database file does not exist (ComWin company-open verification). |
| DB-1003 | MigrationFailed | A database migration failed. | Schema migration failed (SchMig). |
| DB-1004 | DatabaseNotInitialized | Company database file is not properly initialized. | Company database exists but is not initialized (no companies table; ComWin verification). |
| DB-1005 | DatabaseQueryFailed | A database operation failed. | A database query failed (Classify default for DB exceptions; dashboard collectors in DataServ). |
| DB-1006 | UnsupportedDatabaseProvider | Unsupported database provider. | Configured database provider is not supported (ComWin company-open). |
| DB-1007 | PostgresAuthFailed | PostgreSQL sign-in failed. | PostgreSQL rejected the user name or password (SQLSTATE 28P01/28000) during wizard test-connection, database creation, or company open; the password is the one chosen when PostgreSQL was installed. |
| DSG-8101 | DesignFileInvalid | The file '{0}' is not a valid ShouTech design file, or it has been modified or corrupted. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The file '{0}' is not a valid ShouTech design file, or it has been modified or corrupted. Guidance: Export the design again from its designer window, and make sure the file was not changed after export. |
| DSG-8102 | DesignFileKindMismatch | The design file '{0}' belongs to a different designer and cannot be imported here. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The design file '{0}' belongs to a different designer and cannot be imported here. Guidance: Open the designer that matches the file type (.strd report, .stid invoice, .stld label) and import the file there. |
| DSG-8103 | DesignPayloadInvalid | The design file '{0}' was read but its contents are not a usable design. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The design file '{0}' was read but its contents are not a usable design. Guidance: Re-export the design from a current version of the program, then import it again. |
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
| INF-8401 | InfoEntityNotFound | The selected item was not found. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The selected item was not found. Guidance: It may have been deleted or belongs to another company. Refresh and select again. |
| INF-8402 | InfoLoadFailed | The information could not be loaded. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The information could not be loaded. Guidance: Check the database connection and try again. |
| INV-6001 | InventoryOperationFailed | The inventory operation could not be completed. | Default code for inventory operation failures (Inventory service and repositories). |
| INV-6002 | StockValuationFailed | Stock valuation failed for material '{0}'. | Thrown by StockValuationEngine when a movement cannot be valued (e.g. an issue exceeds the available quantity for a material that does not allow negative stock) (Step 6, Phase B 053). |
| INV-6003 | RecalculationFailed | The Recalculate Costs job failed. | Thrown by StockRecalculationService when a replay fails; the job row in stock_revaluation_jobs is marked Failed with the error (Step 6, Phase B 053). |
| INV-6004 | RecalculationClosedPeriod | Recalculate Costs cannot rewrite movements in a closed fiscal period (from date '{0}'). | Thrown by StockRecalculationService when the replay range touches a closed/locked fiscal period or a closed fiscal year (Step 6, Phase B 053). |
| INV-6005 | BatchSerialRequired | Batch or serial data is required to post material '{0}'. | Thrown by the batch/serial allocator (StockValuationEngine path) when a batch/serial-tracked material is posted without the required batch or serial data (Phase B 054). |
| INV-6006 | BatchStockInsufficient | Batch '{0}' does not hold enough stock for material '{1}'. | Thrown when an issue allocation exceeds the chosen batch's balance at the warehouse, or FEFO/FIFO auto-allocation cannot cover the issue from batch balances (Phase B 054). |
| INV-6007 | SerialUnavailable | Serial '{0}' is not available in stock for material '{1}'. | Thrown when an issued serial does not exist, is not InStock, or sits at another warehouse; also on a double issue of the same serial (Phase B 054). |
| INV-6008 | SerialDuplicate | Serial '{0}' already exists for material '{1}'. | Thrown when a receipt tries to create a serial number that already exists for the material (database UNIQUE is the backstop) (Phase B 054). |
| INV-6009 | BatchAllocationMismatch | The batch/serial allocations do not match the movement quantity for material '{0}'. | Thrown when batch allocations do not sum to the movement quantity, the serial count differs from the quantity, or a serial quantity is not a whole number (Phase B 054). |
| INV-6010 | BatchExpired | Batch '{0}' for material '{1}' expired on {2} and cannot be issued. | Thrown when an issue allocates an expired batch without the INV.BATCH.EXPIREDOVERRIDE permission path (decision B1) (Phase B 054). |
| INV-6011 | QualityGateBlocked | A rejected quality inspection blocks document '{1}' for material '{0}'. | Thrown by QualityGate.CheckOutgoing when a REJECTED outgoing inspection exists for the document — blocks in both gate modes (Phase B 056). |
| INV-6012 | QualityQuarantinedSale | Material '{0}' is in quarantine awaiting quality inspection and cannot be sold in Stop gate mode (document '{1}'). | Thrown by QualityGate.PlanQuarantineDraw when a sale's shortfall exists only in quarantine and QC_GATE_MODE = Stop (Phase B 056). |
| INV-6013 | QualityOutgoingInspectionRequired | Material '{0}' requires an accepted outgoing quality inspection before document '{1}' can be delivered (Stop gate mode). | Thrown by QualityGate.CheckOutgoing in Stop mode when no accepted outgoing inspection exists for the document (Phase B 056, decision Q4). |
| INV-6014 | QualityInspectionStateInvalid | The quality inspection for document '{0}' cannot change state from '{1}'. | Thrown when a completed (non-Draft) inspection is edited or completed again, when a mandatory line is unjudged at completion, or when an inspection does not exist (Phase B 056). |
| INV-6015 | QualityInspectionQtyMismatch | Accepted and rejected quantities for document '{0}' do not add up to the inspected quantity, or the disposition is missing. | Thrown by QualityGate completion when accepted + rejected ≠ total, quantities are negative, or a rejected part has no valid disposition (Phase B 056). |
| INV-6016 | QualityTemplateInvalid | Quality template '{0}' is invalid. | Thrown by QualityService/QualityRepository when a template references an unknown or duplicated parameter, or a line's criteria do not match its parameter kind (Phase B 056). |
| INV-6017 | RecalculationChangedSincePreview | Stock data changed after the preview was calculated, so nothing was posted. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Stock data changed after the preview was calculated, so nothing was posted. Guidance: Run the preview again, review the fresh figures, then approve. |
| INV-6018 | RecalculationMovementsAfterRange | Stock movements exist after the range end date (latest movement '{0}'), so this range cannot be recalculated on its own. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Stock movements exist after the range end date (latest movement '{0}'), so this range cannot be recalculated on its own. Guidance: Extend the end date to cover the latest movement, then preview again. |
| INV-6019 | DuplicateMaterialName | A material with this name already exists. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A material with this name already exists. Guidance: Use a different material name or open the existing material. |
| INV-6020 | ServiceMaterialNotStockable | A service / non-stock material cannot move stock. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A service / non-stock material cannot move stock. Guidance: Remove the material from the stock document, or change its card to a stocked material. |
| INV-6021 | MaterialUnitInvalid | Unit '{0}' is not configured for this material. | Thrown during stock posting when a material has unit metadata but the document line selects an unknown unit or a non-positive conversion factor; the posting transaction rolls back before any stock movement is committed. |
| INV-6022 | StockCountValidationFailed | Stock count input is invalid. | WhsWin.OpenStockCount validation rejects a missing reason, empty material set, or invalid counted quantity/unit cost; the event is centrally reported before the warning is shown. |
| INV-6023 | StockCountLoadFailed | The stock count could not be loaded. | WhsWin.OpenStockCount fails while loading the initial or newly selected warehouse rows; centrally reported with the warehouse context. |
| INV-6024 | StockCountPostFailed | The stock count could not be posted. | WhsWin.OpenStockCount catches a failure from StkPost.PostCount and centrally reports the exception with the warehouse context. |
| LIC-8001 | LicenseCheckFailed | The license could not be verified. | License check failed (License service). |
| LIC-8002 | ModuleNotLicensed | Module '{0}' is not included in this license. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Module '{0}' is not included in this license. Guidance: The module remains available in view-only mode. Contact your vendor to add it to the license. |
| LIC-8003 | LicenseExpired | The license expired on {0} and the grace period has ended. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The license expired on {0} and the grace period has ended. Guidance: The program runs in view-only mode. Renew the license to restore full function. |
| LIC-8004 | LicenseNotFound | No license was found for this installation. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: No license was found for this installation. Guidance: The program runs in view-only mode. Import a signed license file from the License window. |
| LIC-8005 | DongleNotFound | The license is bound to a dongle that was not detected. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The license is bound to a dongle that was not detected. Guidance: Connect the license dongle and restart, or contact your vendor. |
| LIC-8006 | LicenseBindingMismatch | The license does not match this device. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The license does not match this device. Guidance: Licenses are bound to the device fingerprint. Contact your vendor to re-register this device. |
| LIC-8007 | LicenseSignatureInvalid | The license file signature is invalid. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The license file signature is invalid. Guidance: The license file was altered or is not genuine. Import an original signed license file. |
| LIC-8008 | LicenseReadOnly | This operation is not allowed while the program is in view-only mode. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: This operation is not allowed while the program is in view-only mode. Guidance: Viewing, printing and exporting remain available. Restore a valid license to make changes. |
| LIC-8009 | LicenseGracePeriod | The license is in its grace period until {0}. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The license is in its grace period until {0}. Guidance: Renew the license before the grace period ends to avoid view-only mode. |
| LIC-8010 | TrialExpired | The trial has ended (15 days or 100 journal vouchers). | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The trial has ended (15 days or 100 journal vouchers). Guidance: Your data is preserved. Activate a license to continue working. |
| LIC-8011 | TrialTampered | The trial record could not be verified. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The trial record could not be verified. Guidance: The trial record was altered or damaged. Activate a license to continue working. |
| LIC-8012 | ActivationRequestInvalid | The activation request could not be verified. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The activation request could not be verified. Guidance: Create a new activation request from the License window and send it to your supplier. |
| MFG-1001 | BomCycleDetected | Bill of materials for '{0}' references itself directly or through other bills of materials; the cycle must be removed before the BOM can be used. | Thrown by BomRepository explosion / save validation when a BOM references its own finished material directly or transitively (Build 058). |
| MFG-1002 | BomNotFoundOrInactive | Bill of materials '{0}' was not found or is not active for this company. | Thrown when an explosion, order fetch or planning run references a missing/inactive BOM version (Build 058). |
| MFG-1003 | MfgOrderStageInvalid | Manufacturing order '{0}' cannot perform this action in status '{1}'. | Thrown by the staged workflow (Confirm/Issue/Finish/Close/Cancel) when the order's status does not allow the transition (Build 058). |
| MFG-1004 | MfgIssueExceedsRequired | Issuing {1} of '{0}' would exceed the required quantity on the order. | Thrown by MfgOrderRepository.IssueAsync when a staged issue exceeds the line's remaining required quantity (Build 058). |
| MFG-1005 | MfgFinishExceedsPlanned | Receiving {1} of '{0}' would exceed the planned production quantity. | Thrown by MfgOrderRepository.FinishAsync when a receipt exceeds the order's remaining planned quantity (Build 058). |
| MFG-1006 | PlanningConversionInvalid | Planning row '{0}' cannot be converted in status '{1}'. | Thrown by PlanningRepository conversions when the row is not Planned/Suggested or was already converted (Build 058). |
| MFG-1007 | WorkCenterNotFound | Work center '{0}' was not found for this company. | Thrown when a BOM routing step references an unknown work center (migration 147). |
| MFG-1008 | JobCardSequenceViolation | Job card step {0} cannot start before the previous step is completed. | Thrown by MfgOpsRepository.StartJobCardAsync (migration 147). |
| MFG-1009 | JobCardQtyExceedsPlanned | Completed plus scrap quantity {1} exceeds the planned quantity {2} on job card '{0}'. | Thrown by MfgOpsRepository.CompleteJobCardAsync (migration 147). |
| MFG-1010 | JobCardStateInvalid | Job card '{0}' cannot perform this action in status '{1}'. | Thrown by job-card actions in the wrong status (migration 147). |
| MFG-1011 | MfgReturnExceedsIssued | Returning {1} of '{0}' would exceed the quantity issued to this order. | Thrown by MfgOrderRepository.ReturnAsync when a material return exceeds the line's consumed quantity (stage 6). |
| NUM-8301 | NumberingLimitReached | The number sequence has reached its supported limit. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The number sequence has reached its supported limit. |
| NUM-8302 | NumberingInvalidConfig | The numbering configuration for this series is invalid. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The numbering configuration for this series is invalid. |
| NUM-8303 | NumberingAllocationFailed | A new number could not be allocated. Check the database connection and retry. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A new number could not be allocated. Check the database connection and retry. |
| ONL-8501 | VerdictSignatureInvalid | A server verdict was discarded because its signature is invalid. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A server verdict was discarded because its signature is invalid. |
| ONL-8502 | VerdictReplayIgnored | A server verdict was ignored because it is not newer than the last applied verdict. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A server verdict was ignored because it is not newer than the last applied verdict. |
| ONL-8503 | UploadHashMismatch | The server reported a hash mismatch for an uploaded backup part. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The server reported a hash mismatch for an uploaded backup part. |
| ONL-8504 | FingerprintCollectionFailed | One or more device fingerprint components could not be collected. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: One or more device fingerprint components could not be collected. |
| ONL-8505 | CheckInFailed | The compliance check-in could not be completed. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The compliance check-in could not be completed. |
| ONL-8506 | BackupUploadFailed | The daily backup upload could not be completed. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The daily backup upload could not be completed. |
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
| POS-1019 | PosEntryPasswordInvalid | The POS entry password is invalid: {0} | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The POS entry password is invalid: {0} Guidance: Use a password different from every permitted user's application password and from other POS terminals. |
| POS-1020 | PosIdempotencyConflict | The POS checkout attempt conflicts with an earlier attempt: {0} | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The POS checkout attempt conflicts with an earlier attempt: {0} Guidance: Retry the same sale to get the original document, or clear the cart to start a new sale with a new attempt. |
| PRM-8501 | PermissionTemplateLoadFailed | The permission templates could not be loaded. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The permission templates could not be loaded. Guidance: Check the database connection and try again. |
| PRM-8502 | PermissionTemplateSaveFailed | The permission template could not be saved. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The permission template could not be saved. Guidance: Check the database connection and try again. |
| PRM-8503 | PermissionTemplateCodeDuplicate | A permission template with this code already exists. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A permission template with this code already exists. Guidance: Choose a different template code. |
| PRM-8504 | PermissionTemplateSystemImmutable | System templates cannot be changed or deleted. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: System templates cannot be changed or deleted. Guidance: Copy the system template to create an editable company template. |
| PRM-8505 | PermissionTemplateCompanyMismatch | A template can only be assigned to users of its own company. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A template can only be assigned to users of its own company. Guidance: Select users that belong to the template's company. |
| PRM-8506 | PermissionTemplateNotFound | The permission template was not found. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The permission template was not found. Guidance: It may have been deleted. Refresh the list and try again. |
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
| SAL-7001 | ChainSourceNotPosted | The source document '{0}' must be posted before it can be converted. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The source document '{0}' must be posted before it can be converted. Guidance: Post the source document, then convert it. |
| SAL-7002 | ChainQuantityExceedsRemaining | The requested quantity for '{0}' exceeds the remaining quantity on the source document. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The requested quantity for '{0}' exceeds the remaining quantity on the source document. Guidance: Reduce the quantity to the remaining amount shown on the source document. |
| SAL-7003 | ChainSourceFullyFulfilled | The source document '{0}' is already fully fulfilled. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The source document '{0}' is already fully fulfilled. Guidance: Choose another source document, or close this one. |
| SAL-7004 | ChainTransitionNotAllowed | Documents cannot be converted from '{0}' to '{1}'. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Documents cannot be converted from '{0}' to '{1}'. Guidance: Follow the chain: quotation to order, order to delivery, delivery to invoice. |
| SAL-7005 | ChainReversalBlockedDownstream | Document '{0}' cannot be reversed while posted downstream documents are linked to it. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Document '{0}' cannot be reversed while posted downstream documents are linked to it. Guidance: Reverse or cancel the downstream documents first. |
| SAL-7006 | ChainReversalBlockedPayments | Document '{0}' cannot be reversed while payments are allocated to it. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Document '{0}' cannot be reversed while payments are allocated to it. Guidance: Unallocate the payments first, then reverse the document. |
| SAL-7007 | ChainDocumentNotReversible | Document '{0}' cannot be reversed in its current state. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Document '{0}' cannot be reversed in its current state. Guidance: Only a posted delivery note or sales invoice in the document chain can be reversed. |
| SAL-7008 | QuotationExpired | Quotation '{0}' expired on {1} and can no longer be converted. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Quotation '{0}' expired on {1} and can no longer be converted. Guidance: Create a new quotation, or extend the validity of this one before it expires. |
| SAL-7009 | DeliveryCostAllocationFailed | The delivery cost for document '{0}' could not be allocated to this invoice. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The delivery cost for document '{0}' could not be allocated to this invoice. Guidance: Check that the delivery is posted and its stock movements carry cost, then post again. |
| SAL-7010 | AllocationExceedsOpenAmount | The allocation exceeds the open amount of document '{0}'. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The allocation exceeds the open amount of document '{0}'. Guidance: Reduce the allocation to the open amount shown for the document. |
| SAL-7011 | StockReservationInvalid | The reservation for '{0}' exceeds the available stock. | Thrown by the stock-reservation flow when a reservation state or consumption quantity is invalid for the material/order line (stock reservation, migration 139). |
| SAL-7012 | PickingExceedsRemaining | The picked quantity for '{0}' exceeds the remaining quantity to deliver. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The picked quantity for '{0}' exceeds the remaining quantity to deliver. Guidance: Reduce the picked quantity to the remaining amount on the order. |
| SAL-7013 | CommissionPolicyInvalid | Commission policy '{0}' is invalid or incomplete. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Commission policy '{0}' is invalid or incomplete. Guidance: Complete the policy basis, rate and validity period, then save again. |
| SAL-7014 | CommissionSettlementInvalid | Commission settlement '{0}' cannot be processed in its current state. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Commission settlement '{0}' cannot be processed in its current state. Guidance: Approve the commission entries before settling them. |
| SAL-7015 | ContractQuantityExceeded | The quantity for '{0}' exceeds the remaining contracted quantity. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The quantity for '{0}' exceeds the remaining contracted quantity. Guidance: Reduce the quantity to the remaining amount under the contract. |
| SAL-7016 | ApprovalStateInvalid | Document '{0}' cannot change approval state from its current state. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Document '{0}' cannot change approval state from its current state. Guidance: Refresh the document and check its approval status before acting. |
| SAL-7017 | Document revision conflict | The document was changed by a newer revision; reload it before saving. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The document was changed by a newer revision; reload it before saving. |
| SAL-7018 | Price below minimum | The selling price is below the material's minimum price and no authorized override was supplied. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The selling price is below the material's minimum price and no authorized override was supplied. |
| SAL-7019 | Margin below minimum | The selling price yields a margin below the material's target margin and no authorized override was supplied. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The selling price yields a margin below the material's target margin and no authorized override was supplied. |
| SAL-7020 | Discount exceeds limit | The discount exceeds the material's maximum discount percentage and no authorized override was supplied. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The discount exceeds the material's maximum discount percentage and no authorized override was supplied. |
| SAL-7021 | Return quantity exceeded | The returned quantity exceeds the remaining returnable quantity on the source document line. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The returned quantity exceeds the remaining returnable quantity on the source document line. |
| SAL-7022 | Return inspection required | This return requires an inspection decision before it can be posted. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: This return requires an inspection decision before it can be posted. |
| SAL-7023 | Contract inactive or expired | The sales contract is not active for this document date; expired, suspended or not-yet-effective contracts cannot be drawn down. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The sales contract is not active for this document date; expired, suspended or not-yet-effective contracts cannot be drawn down. |
| SAL-7024 | Recurring schedule invalid | The recurring schedule is invalid: a template document, a positive interval and a next-run date are required. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The recurring schedule is invalid: a template document, a positive interval and a next-run date are required. |
| SAL-7025 | RMA state invalid | The RMA request is not in a state that allows this operation. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The RMA request is not in a state that allows this operation. |
| SAL-7026 | Warranty claim invalid | The warranty claim is invalid: the warranty is expired, void, or does not cover this claim. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The warranty claim is invalid: the warranty is expired, void, or does not cover this claim. |
| SAL-7027 | Settlement discount invalid | The settlement discount is invalid: it exceeds the document's open amount or was not authorized. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The settlement discount is invalid: it exceeds the document's open amount or was not authorized. |
| SAL-7028 | Cross-currency allocation invalid | The cross-currency allocation is invalid: the document amount, payment amount or exchange rates are inconsistent. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The cross-currency allocation is invalid: the document amount, payment amount or exchange rates are inconsistent. |
| SAL-7029 | Consolidation mismatch | The deliveries cannot be consolidated into one invoice: party, currency or exchange rate differ, or a source is not a delivery. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The deliveries cannot be consolidated into one invoice: party, currency or exchange rate differ, or a source is not a delivery. |
| SAL-7030 | StockReservedByOrder | The stock for '{0}' is reserved for sales orders and cannot be issued here. | Thrown by StockValuationEngine when an issue would draw into stock reserved for sales orders beyond the issuing order's own consumption (stock reservation, migration 139). |
| SAL-7031 | CustomerSettlementAccountInvalid | The customer's settlement account '{0}' is not a postable chart account. Fix the account on the customer card before posting. | Thrown by GlPosting.ResolveCustomerAccount when parties.gl_account_code is set but does not resolve to a postable chart account (Stage 2 sales per-customer settlement account). |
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
| TLS-8501 | ToolsSettingsNotPersisted | The tools settings could not be saved. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The tools settings could not be saved. Guidance: No configuration file is loaded, so changes cannot be stored. Restore the configuration file (cfg/appset.json) and try again. |
| TLS-8502 | ToolsHealthCheckFailed | A health check could not be completed. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: A health check could not be completed. Guidance: Check the database connection and try again. |
| TLS-8503 | ToolsBackupActionFailed | The backup action failed. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: The backup action failed. Guidance: Check the backup folder and available disk space, then try again. |
| TLS-8504 | SettingsResetFailed | Your settings could not be reset. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Your settings could not be reset. Guidance: Close other ShouTech windows and try again. |
| TLS-8505 | SettingsResetRestartFailed | Your settings were reset, but the app could not restart. | Registered in ErrorCodes.cs and all four language catalogs. Runtime call-site coverage has not yet been individually verified. Catalog message: Your settings were reset, but the app could not restart. Guidance: Close ShouTech and open it again. |
| UI-7001 | WindowOperationFailed | The window operation could not be completed. | Default code for failures caught inside a window's operations. |
| UI-7002 | ShellOperationFailed | A main window operation could not be completed. | Default code for failures caught inside the main shell (MWin) and its view model. |
| UI-7003 | WindowLoadFailed | The window could not be loaded. | Window failed to load (catalogued for window-load paths; wired incrementally). |
| UI-7004 | NavigationFailed | Navigation could not be completed. | Navigation/report routing failed (RptNav). |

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

`LogServ` (in `app/SvcApp/Data.cs`) writes `log.log` and mirrors every error
line to `errors.log`. Both files live in the `log` folder next to the
running app (`AppContext.BaseDirectory`), falling back to
`%LOCALAPPDATA%\ShouTech\log` only when the app folder is not writable.
Compatibility with the catalog is **structural**: the
logging API itself takes the code, so no caller can produce an uncoded
error line by forgetting to paste a code into message text.

`ILogServ` has a coded overload:

```csharp
void LogError(string category, string code, string message, Exception? ex = null);
```

Every error line carries a unique incident ID and source metadata:

```
[yyyy-MM-dd HH:mm:ss.fff] [SYS-ERROR] [Category] [Company=001] [User=admin]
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
- The standard prefix remains timestamp, level, category, company, and user.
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
- The pre-existing un-coded `LogError(category, message, ex)` overload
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

- **LogServ's own sink guards** (`app/SvcApp/Data.cs`: `WriteHeader`,
  `Write`, `TrimIfTooLarge`). The logger cannot report through itself —
  calling `Report` there would recurse into the failing write path. These
  three catches exist so logging can never crash the application.
- **The error catalog's terminal fallback** (`app/SvcApp/ErrorCatalog.cs`:
  the catch inside `Report` itself, and `SafeLog`'s own guard). Same
  reason: the reporting path cannot report through itself.
- **DatWin** (`app/Views/DatWin.xaml.cs`, 10 catches): owned by the parallel
  fixes branch (`fix/rtl-and-datwin`); listed in the coverage audit and
  converted there / on merge, not in this branch.

Coverage proof, per file, lives in `docs/ERROR_REPORTING_COVERAGE.md`.

## 7. Legacy grid and spreadsheet error catalog

`app/LocRes/ErrorCatalog.cs` loads `app/Resources/Errors/Errors.json`. This is a separate legacy catalog used by older grid and spreadsheet workflows; it is not loaded by `ErrorCatalogSvc`. Its codes are listed separately below and must not be silently migrated or renumbered. The four-language main catalog above remains the canonical catalog for `AppError` and `AppHost.Errors`.

The legacy catalog currently contains **143 registered codes**. Its definitions include the category, stable name, default message, severity, and catalog reference where supplied.

| Code | Type | Name | Message | Severity | Catalog reference |
|---|---|---|---|---|---|
| APP-2010 | System | WindowPersistenceUnavailable | This window does not yet support database persistence. | Error | APPLICATION.PERSISTENCE.010 |
| APP-2011 | System | WindowOperationUnavailable | This operation is not implemented in the current window. | Error | APPLICATION.OPERATION.011 |
| EXL-3000 | User | ClipboardDataEmpty | Clipboard Data Empty | Warning | EXCEL.CLIPBOARD.001 |
| EXL-3001 | User | PasteRowTypeUnavailable | Paste Row Type Unavailable | Error | EXCEL.PASTE.001 |
| EXL-3002 | User | PasteTooManyColumns | Paste Too Many Columns | Error | EXCEL.PASTE.002 |
| EXL-3003 | User | PasteColumnReadOnly | Paste Column Read Only | Error | EXCEL.PASTE.003 |
| EXL-3004 | User | PasteInvalidValue | Paste Invalid Value | Error | EXCEL.PASTE.004 |
| EXL-3005 | User | PasteInsertNotSupported | Paste Insert Not Supported | Error | EXCEL.PASTE.005 |
| EXL-3006 | User | ExcelImportFailed | Excel Import Failed | Error | EXCEL.IMPORT.001 |
| EXL-3007 | User | ExcelMapInvalid | Excel Map Invalid | Error | EXCEL.IMPORT.002 |
| EXL-3008 | User | ExcelFieldNotMapped | Excel Field Not Mapped | Error | EXCEL.IMPORT.003 |
| EXL-3009 | User | ExcelCellInvalid | Excel Cell Invalid | Error | EXCEL.IMPORT.004 |
| EXL-3010 | User | ExcelDuplicateIdentity | Excel Duplicate Identity | Error | EXCEL.IMPORT.005 |
| EXL-3011 | System | ExcelExportFailed | Excel Export Failed | Error | EXCEL.EXPORT.001 |
| EXL-3012 | System | ErrorCatalogUnavailable | Error Catalog Unavailable | Critical | CATALOG.001 |
| INV-CNT-001 | User | InvalidStockCountInput | Invalid Stock Count Input | Warning | INVENTORY.COUNT.001 |
| INV-CNT-002 | System | StockCountLoadFailed | Stock Count Load Failed | Error | INVENTORY.COUNT.002 |
| INV-CNT-003 | System | StockCountPostingFailed | Stock Count Posting Failed | Error | INVENTORY.COUNT.003 |
| INV-MRG-001 | User | InvalidMaterialHistoryMove | Invalid Material History Move | Warning | INVENTORY.MATERIAL_MOVE.001 |
| INV-MRG-002 | System | MaterialHistoryMoveContextUnavailable | Material History Move Context Unavailable | Error | INVENTORY.MATERIAL_MOVE.002 |
| INV-MRG-003 | User | MaterialHistoryUnitMismatch | Material History Unit Mismatch | Warning | INVENTORY.MATERIAL_MOVE.003 |
| INV-MRG-004 | User | MaterialHistoryNotFound | Material History Not Found | Warning | INVENTORY.MATERIAL_MOVE.004 |
| INV-MRG-005 | System | MaterialHistoryMoveFailed | Material History Move Failed | Error | INVENTORY.MATERIAL_MOVE.005 |
| INV-TRF-001 | User | InvalidStockTransfer | Invalid Stock Transfer | Warning | INVENTORY.TRANSFER.001 |
| INV-TRF-002 | System | StockTransferContextUnavailable | Stock Transfer Context Unavailable | Error | INVENTORY.TRANSFER.002 |
| INV-TRF-003 | System | StockTransferLoadFailed | Stock Transfer Load Failed | Error | INVENTORY.TRANSFER.003 |
| INV-TRF-004 | User | StockTransferInsufficientQuantity | Stock Transfer Insufficient Quantity | Warning | INVENTORY.TRANSFER.004 |
| INV-TRF-005 | System | StockTransferPostingFailed | Stock Transfer Posting Failed | Error | INVENTORY.TRANSFER.005 |
| SYS-1000 | System | UnknownSystemError | Unknown System Error | Error |  |
| SYS-1001 | System | UnhandledException | Unhandled Exception | Error |  |
| SYS-1002 | System | UnobservedTaskException | Unobserved Task Exception | Error |  |
| SYS-1003 | System | DispatcherException | Dispatcher Exception | Error |  |
| SYS-1004 | System | StartupInitializationFailed | Startup Initialization Failed | Error |  |
| SYS-1010 | System | ConfigFileLoadFailed | Config File Load Failed | Error |  |
| SYS-1011 | System | UserPrefFileLoadFailed | User Pref File Load Failed | Error |  |
| SYS-1012 | System | ConfigFileWriteFailed | Config File Write Failed | Error |  |
| SYS-1013 | System | ConfigFileCorrupted | Config File Corrupted | Error |  |
| SYS-1014 | System | ResourceFileMissing | Resource File Missing | Error |  |
| SYS-1020 | System | DatabaseConnectionFailed | Database Connection Failed | Error |  |
| SYS-1021 | System | DatabaseQueryFailed | Database Query Failed | Error |  |
| SYS-1022 | System | DatabaseIntegrityCheckFailed | Database Integrity Check Failed | Error |  |
| SYS-1023 | System | DatabaseTimeout | Database Timeout | Error |  |
| SYS-1024 | System | DatabaseMigrationFailed | Database Migration Failed | Error |  |
| SYS-1030 | System | BackupFileInvalid | Backup File Invalid | Error |  |
| SYS-1031 | System | BackupSignatureInvalid | Backup Signature Invalid | Error |  |
| SYS-1032 | System | RestoreFailed | Restore Failed | Error |  |
| SYS-1033 | System | ExportFailed | Export Failed | Error |  |
| SYS-1034 | System | ImportFailed | Import Failed | Error |  |
| SYS-1040 | System | LicenseFileInvalid | License File Invalid | Error |  |
| SYS-1041 | System | SecurityIntegrityViolation | Security Integrity Violation | Error |  |
| SYS-1042 | System | LicenseExpired | License Expired | Error |  |
| SYS-1043 | System | EncryptionKeyMissing | Encryption Key Missing | Error |  |
| SYS-1044 | System | DecryptionFailed | Decryption Failed | Error |  |
| SYS-1050 | System | WindowLoadFailed | Window Load Failed | Error |  |
| SYS-1051 | System | LanguageResourceLoadFailed | Language Resource Load Failed | Error |  |
| SYS-1052 | System | ThemeResourceMissing | Theme Resource Missing | Error |  |
| SYS-1053 | System | XamlParseFailed | Xaml Parse Failed | Error |  |
| SYS-1054 | System | NavigationFailed | Navigation Failed | Error |  |
| SYS-1060 | System | NetworkUnavailable | Network Unavailable | Error |  |
| SYS-1061 | System | CloudSyncFailed | Cloud Sync Failed | Error |  |
| SYS-1062 | System | ApiRequestFailed | Api Request Failed | Error |  |
| SYS-1063 | System | ApiTimeout | Api Timeout | Error |  |
| SYS-1064 | System | ServerUnreachable | Server Unreachable | Error |  |
| SYS-1070 | System | ReportGenerationFailed | Report Generation Failed | Error |  |
| SYS-1071 | System | ReportTemplateMissing | Report Template Missing | Error |  |
| SYS-1072 | System | PrintSpoolerError | Print Spooler Error | Error |  |
| SYS-1073 | System | PrinterNotFound | Printer Not Found | Error |  |
| SYS-1074 | System | PdfExportFailed | Pdf Export Failed | Error |  |
| SYS-1080 | System | ScheduledBackupFailed | Scheduled Backup Failed | Error |  |
| SYS-1081 | System | RestorePointNotFound | Restore Point Not Found | Error |  |
| SYS-1082 | System | ArchiveExtractionFailed | Archive Extraction Failed | Error |  |
| SYS-1083 | System | BackupTargetPathUnreachable | Backup Target Path Unreachable | Error |  |
| SYS-1084 | System | BackupCreationFailed | Backup Creation Failed | Error |  |
| SYS-1090 | System | DependencyInjectionResolutionFailed | Dependency Injection Resolution Failed | Error |  |
| SYS-1091 | System | ThreadingDeadlockDetected | Threading Deadlock Detected | Error |  |
| SYS-1092 | System | DiskSpaceInsufficient | Disk Space Insufficient | Error |  |
| SYS-1093 | System | FileAccessDenied | File Access Denied | Error |  |
| SYS-1094 | System | TempFileCreationFailed | Temp File Creation Failed | Error |  |
| USR-2000 | User | UnknownUserError | Unknown User Error | Error |  |
| USR-2001 | User | InvalidLogin | Invalid Login | Error |  |
| USR-2002 | User | SessionExpired | Session Expired | Error |  |
| USR-2003 | User | AccountLocked | Account Locked | Error |  |
| USR-2004 | User | PasswordExpired | Password Expired | Error |  |
| USR-2005 | User | TooManyFailedAttempts | Too Many Failed Attempts | Error |  |
| USR-2006 | User | UserInactive | User Inactive | Error |  |
| USR-2007 | User | TwoFactorRequired | Two Factor Required | Error |  |
| USR-2010 | User | RequiredFieldMissing | Required Field Missing | Error |  |
| USR-2011 | User | InvalidFieldFormat | Invalid Field Format | Error |  |
| USR-2012 | User | DuplicateRecord | Duplicate Record | Error |  |
| USR-2013 | User | RecordNotFound | Record Not Found | Error |  |
| USR-2014 | User | ValueOutOfRange | Value Out Of Range | Error |  |
| USR-2015 | User | InvalidDateRange | Invalid Date Range | Error |  |
| USR-2016 | User | InvalidEmailFormat | Invalid Email Format | Error |  |
| USR-2017 | User | FieldTooLong | Field Too Long | Error |  |
| USR-2020 | User | PermissionDenied | Permission Denied | Error |  |
| USR-2021 | User | ActionBlockedByRole | Action Blocked By Role | Error |  |
| USR-2022 | User | ModuleAccessDenied | Module Access Denied | Error |  |
| USR-2023 | User | CompanyAccessDenied | Company Access Denied | Error |  |
| USR-2024 | User | ReadOnlyModeActive | Read Only Mode Active | Error |  |
| USR-2025 | User | CannotDeleteProtectedRecord | Cannot Delete Protected Record | Error |  |
| USR-2026 | User | ApprovalRequired | Approval Required | Error |  |
| USR-2030 | User | InvalidCompanySelection | Invalid Company Selection | Error |  |
| USR-2031 | User | CompanyCodeAlreadyExists | Company Code Already Exists | Error |  |
| USR-2032 | User | InvalidTaxNumber | Invalid Tax Number | Error |  |
| USR-2033 | User | DatabasePathInvalid | Database Path Invalid | Error |  |
| USR-2034 | User | AdminAccountAlreadyExists | Admin Account Already Exists | Error |  |
| USR-2035 | User | InvalidLicenseKeyEntered | Invalid License Key Entered | Error |  |
| USR-2040 | User | UnbalancedJournalEntry | Unbalanced Journal Entry | Error |  |
| USR-2041 | User | FiscalPeriodClosed | Fiscal Period Closed | Error |  |
| USR-2042 | User | AccountAlreadyExists | Account Already Exists | Error |  |
| USR-2043 | User | NegativeBalanceNotAllowed | Negative Balance Not Allowed | Error |  |
| USR-2044 | User | CurrencyMismatch | Currency Mismatch | Error |  |
| USR-2045 | User | CannotDeletePostedEntry | Cannot Delete Posted Entry | Error |  |
| USR-2046 | User | InvalidExchangeRate | Invalid Exchange Rate | Error |  |
| USR-2050 | User | InsufficientStock | Insufficient Stock | Error |  |
| USR-2051 | User | InvalidItemCode | Invalid Item Code | Error |  |
| USR-2052 | User | DuplicateItemCode | Duplicate Item Code | Error |  |
| USR-2053 | User | NegativeQuantityNotAllowed | Negative Quantity Not Allowed | Error |  |
| USR-2054 | User | WarehouseNotSelected | Warehouse Not Selected | Error |  |
| USR-2055 | User | UnitConversionInvalid | Unit Conversion Invalid | Error |  |
| USR-2056 | User | BarcodeAlreadyAssigned | Barcode Already Assigned | Error |  |
| USR-2060 | User | InvoiceAlreadyPaid | Invoice Already Paid | Error |  |
| USR-2061 | User | InvalidDiscountValue | Invalid Discount Value | Error |  |
| USR-2062 | User | CustomerCreditLimitExceeded | Customer Credit Limit Exceeded | Error |  |
| USR-2063 | User | CashDrawerMismatch | Cash Drawer Mismatch | Error |  |
| USR-2064 | User | ShiftAlreadyOpen | Shift Already Open | Error |  |
| USR-2065 | User | ShiftNotOpen | Shift Not Open | Error |  |
| USR-2066 | User | ReturnPeriodExpired | Return Period Expired | Error |  |
| USR-2070 | User | SupplierNotSelected | Supplier Not Selected | Error |  |
| USR-2071 | User | PurchaseOrderAlreadyClosed | Purchase Order Already Closed | Error |  |
| USR-2072 | User | ReceivedQuantityMismatch | Received Quantity Mismatch | Error |  |
| USR-2073 | User | InvalidPurchasePrice | Invalid Purchase Price | Error |  |
| USR-2074 | User | DuplicateSupplierInvoiceNumber | Duplicate Supplier Invoice Number | Error |  |
| USR-2080 | User | EmployeeAlreadyExists | Employee Already Exists | Error |  |
| USR-2081 | User | InvalidNationalId | Invalid National Id | Error |  |
| USR-2082 | User | LeaveBalanceInsufficient | Leave Balance Insufficient | Error |  |
| USR-2083 | User | PayrollAlreadyProcessed | Payroll Already Processed | Error |  |
| USR-2084 | User | InvalidSalaryStructure | Invalid Salary Structure | Error |  |
| USR-2090 | User | CustomerAlreadyExists | Customer Already Exists | Error |  |
| USR-2091 | User | LeadAlreadyConverted | Lead Already Converted | Error |  |
| USR-2092 | User | DuplicateOpportunity | Duplicate Opportunity | Error |  |
| USR-2100 | User | BomNotDefined | Bom Not Defined | Error |  |
| USR-2101 | User | InsufficientRawMaterial | Insufficient Raw Material | Error |  |

## 8. Runtime-discovered errors

Errors that do not yet have a registered domain code can receive a fingerprint-based `AUTO-NNNNNN` identifier in `log/error-index.json` when first encountered. These entries are created from observed failures at runtime, so they cannot be exhaustively listed in this source-controlled catalog in advance. The runtime index records the technical identity and occurrence metadata; it is not a replacement for assigning a permanent domain code when the failure is understood and becomes a supported application condition.
