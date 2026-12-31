// Error codes and the application error type.
// Merged 2026-12-25 (architecture/file-budget stage): ErrorCodes.cs, AppError.cs.
// Types, namespaces and behaviour are unchanged; sections keep their former file names.

// ========== ErrorCodes.cs ==========
namespace ShouTech.Domain
{
/// <summary>
/// The single source of truth for error-catalog code strings. The matching
/// names/messages/hints live in the per-language catalog files
/// (cod/app/src/Resources/Errors/{En,Ar,Fr,Tr}.json) and are indexed in
/// docs/ERROR_CATALOG.md.
///
/// Numbering scheme (domain prefix + 4 digits):
///   SYS  0001-0999  system / unhandled / configuration
///   DB   1000-1999  database, migration, company database files
///   AUTH 2000-2999  sign-in, lockout, password policy
///   CO   3000-3999  company open / create / switch
///   DATA 4000-4999  data export / import
///   ACC  5000-5999  accounting: journal, posting, reconciliation
///   INV  6000-6999  inventory / orders
///   UI   7000-7999  windows / shell
///   LIC  8000-8999  licensing
///   CRM  9000-9999  customer relationship management
///
/// RULE: codes are immutable once assigned. A retired code is never
/// reused; a changed meaning gets a new code.
/// </summary>
public static class ErrorCodes
{
    // ---- SYS 0001-0999 -------------------------------------------------
    public const string Unknown = "SYS-0001";
    public const string DispatcherUnhandled = "SYS-0002";
    public const string AppDomainUnhandled = "SYS-0003";
    public const string UnobservedTaskException = "SYS-0004";
    public const string NonFatalInternalFailure = "SYS-0005";
    public const string ConfigurationLoadFailed = "SYS-0006";
    public const string FileAccessFailed = "SYS-0007";
    public const string StartupFailed = "SYS-0009";
    public const string SettingsLoadFailed = "SYS-0010";
    public const string SettingsSaveFailed = "SYS-0011";
    public const string AuditChainBroken = "SYS-0012";

    // ---- DB 1000-1999 --------------------------------------------------
    public const string DatabaseConnectionFailed = "DB-1001";
    public const string DatabaseFileMissing = "DB-1002";
    public const string MigrationFailed = "DB-1003";
    public const string DatabaseNotInitialized = "DB-1004";
    public const string DatabaseQueryFailed = "DB-1005";
    public const string UnsupportedDatabaseProvider = "DB-1006";
    public const string PostgresAuthFailed = "DB-1007";

    // ---- AUTH 2000-2999 ------------------------------------------------
    public const string InvalidCredentials = "AUTH-2001";
    public const string AccountLocked = "AUTH-2002";
    public const string AccountLockedNow = "AUTH-2003";
    public const string PasswordPolicyViolation = "AUTH-2004";
    public const string PermissionDenied = "AUTH-2005";
    public const string PermissionLoadFailed = "AUTH-2006";
    // Password-only (hide-username) sign-in identifies the account by
    // password alone, so passwords must be unique across active users;
    // a legacy duplicate is reported, never silently refused.
    public const string PasswordNotUnique = "AUTH-2007";
    public const string PasscodeAmbiguous = "AUTH-2008";

    // ---- CO 3000-3999 --------------------------------------------------
    public const string CompanyRecordNotFound = "CO-3001";
    public const string CompanyDatabasePathMissing = "CO-3002";
    public const string PostgresDatabaseNameMissing = "CO-3003";
    public const string PostgresConnectionMissing = "CO-3004";
    public const string CompanyLoadFailed = "CO-3005";
    public const string CompanyOpenFailed = "CO-3006";
    public const string CompanyCoaTemplateNotFound = "CO-3007";
    public const string PostgresSettingsRequired = "CO-3009";
    public const string PostgresCredentialFailed = "CO-3010";
    public const string PostgresBundleFailed = "CO-3011";
    public const string PostgresVendorActivationRequired = "CO-3012";
    // Owner 2026-12-30: an unencrypted local PostgreSQL company is
    // never created or sold; no upgrade request, no acceptance.
    public const string PostgresEncryptionRequired = "CO-3013";
    // Company database file held by another ShouTech copy/process:
    // localized, numbered, never raw OS text (owner 2026-12-30).
    public const string CompanyDatabaseLocked = "CO-3014";
    // Company creation failed with a known cause ({0}); the partial
    // unregistered database is removed so retrying is safe.
    public const string CompanyCreationFailed = "CO-3015";

    // ---- DATA 4000-4999 ------------------------------------------------
    public const string ExportPermissionDenied = "DATA-4001";
    public const string ExportFailed = "DATA-4002";
    public const string ImportFailed = "DATA-4003";
    public const string ImportPermissionDenied = "DATA-4004";
    public const string BalanceImportNotAllowed = "DATA-4005";
    public const string DocumentImportRequiresPackage = "DATA-4006";
    public const string PostingOwnedDatasetImportNotAllowed = "DATA-4007";
    // Backup key safety: an unreadable key is never silently replaced
    // (that would orphan every earlier backup); recovery goes through
    // the user-held exported recovery key.
    public const string BackupKeyUnreadable = "DATA-4008";
    public const string BackupRecoveryKeyInvalid = "DATA-4009";
    // Double-clicked backup file (owner 2026-12-31): tampered,
    // wrong-version or non-backup package refused before any restore.
    public const string BackupFileInvalid = "DATA-4010";
    // Restore target is not the backup's company (existing-company
    // path) or no ready/new company was chosen.
    public const string BackupTargetMismatch = "DATA-4011";

    // ---- ACC 5000-5999 -------------------------------------------------
    public const string JournalNotBalanced = "ACC-5001";
    public const string JournalTooFewLines = "ACC-5002";
    public const string JournalZeroAmount = "ACC-5003";
    public const string JournalPostingFailed = "ACC-5004";
    public const string JournalEntryNotEditable = "ACC-5005";
    public const string CreditLimitExceeded = "ACC-5006";
    public const string CostCenterAllocationInvalid = "ACC-5007";
    public const string CostCenterNotLeaf = "ACC-5008";
    public const string CostCenterUnknown = "ACC-5009";
    public const string CostCenterRequired = "ACC-5010";
    public const string DocumentPostingAccountMissing = "ACC-5011";
    public const string DocumentAlreadyPostedToGl = "ACC-5012";
    public const string DocumentTotalMismatch = "ACC-5013";
    public const string DocumentKindNotPostable = "ACC-5014";
    public const string ExchangeRateMissing = "ACC-5015";
    public const string BankStatementNotReconciled = "ACC-5016";
    public const string StatementLineAlreadyMatched = "ACC-5017";
    // Phase B 055 (Budgets): the design proposed ACC-5009/5010 for the
    // budget guard, but Fix Phase Step 3 consumed those two codes for
    // cost-center validation (CostCenterUnknown / CostCenterRequired),
    // so the guard takes the next free ACC codes instead.
    public const string BudgetExceededAnnual = "ACC-5018";
    public const string BudgetExceededMonthly = "ACC-5019";
    public const string PartyBlacklisted = "ACC-5020";
    // Period close (migration 127, docs/PERIOD_CLOSE_STUDY.md): the posting
    // guard names the closed period; the close engine maps its refusals to
    // catalog codes instead of raw exception text.
    public const string PeriodClosedPosting = "ACC-5021";
    public const string PeriodCloseUnpostedItems = "ACC-5022";
    public const string PeriodCloseOutOfOrder = "ACC-5023";
    public const string PeriodNotClosable = "ACC-5024";
    public const string PeriodReopenReasonRequired = "ACC-5025";
    public const string PeriodCloseUnbalancedJournals = "ACC-5026";
    // Bank statement import (migration 141): parse failure, empty
    // file, unusable import target (missing/closed/other company),
    // and an incomplete column mapping.
    public const string BankImportParseFailed = "ACC-5027";
    public const string BankImportEmpty = "ACC-5028";
    public const string BankImportTargetInvalid = "ACC-5029";
    public const string BankImportMappingInvalid = "ACC-5030";
    // Operations fixing/lock date (migration 144 company_options):
    // posting refused for entry dates before the company lock date.
    public const string OperationsLocked = "ACC-5031";
    // Financial invoices (sales / purchase / POS) must carry a positive
    // account total; stock entry/exit documents are exempt because they
    // create no journal voucher.
    public const string InvoiceTotalNotPositive = "ACC-5032";
    // P1 bank/cheque integrity: a closed bank statement is immutable
    // (reopen is a separate permissioned, audited transition), a book
    // line already matched to one statement line can never be stolen
    // by another, and a collected-cheque bounce needs its clearance
    // GL present before the clawback can post.
    public const string BankStatementClosed = "ACC-5033";
    public const string BookLineAlreadyMatched = "ACC-5034";
    public const string ChequeBounceInvalid = "ACC-5035";
    public const string BankStatementReopenReasonRequired = "ACC-5036";
    // Installment-collection (INS) and cheque (CHQ-*) journals carry
    // schedule/cheque state that only their dedicated reversal paths
    // restore; direct journal reversal is refused (ACC-5037).
    public const string SettlementJournalDirectReversalBlocked = "ACC-5037";
    // Project dimension (migration 223): a GL line naming a project
    // that is unknown, deleted, or closed/cancelled for the company
    // is refused, never silently dropped (docs/PROJECTS_DIMENSION_GAP.md).
    public const string ProjectUnknownOrInactive = "ACC-5038";

    // ---- INV 6000-6999 -------------------------------------------------
    public const string InventoryOperationFailed = "INV-6001";
    public const string StockValuationFailed = "INV-6002";
    public const string RecalculationFailed = "INV-6003";
    public const string RecalculationClosedPeriod = "INV-6004";
    public const string BatchSerialRequired = "INV-6005";
    public const string BatchStockInsufficient = "INV-6006";
    public const string SerialUnavailable = "INV-6007";
    public const string SerialDuplicate = "INV-6008";
    public const string BatchAllocationMismatch = "INV-6009";
    public const string BatchExpired = "INV-6010";
    // Phase B 056 (Quality): the QC gate and inspection lifecycle take
    // the next free INV codes. INV is the design's family for the gate
    // ("coded error (INV range)").
    public const string QualityGateBlocked = "INV-6011";
    public const string QualityQuarantinedSale = "INV-6012";
    public const string QualityOutgoingInspectionRequired = "INV-6013";
    public const string QualityInspectionStateInvalid = "INV-6014";
    public const string QualityInspectionQtyMismatch = "INV-6015";
    public const string QualityTemplateInvalid = "INV-6016";
    // Recalculate Costs GL restatement (feat/recalc-costs-gl): the
    // preview/approve flow takes the next free INV codes. 6017 fires
    // when the data moved between preview and approval (nothing is
    // posted); 6018 when stock movements exist after the chosen range
    // end, which would make a bounded recalculation incoherent.
    public const string RecalculationChangedSincePreview = "INV-6017";
    public const string RecalculationMovementsAfterRange = "INV-6018";
    // Company file options: duplicate item names refused when
    // AllowDuplicateItemName is off.
    public const string DuplicateItemName = "INV-6019";
    // Stage 4 inventory: the valuation engine (the one stock choke
    // point) refuses any movement for a service / non-stock item,
    // including a legacy row whose item_type is Service while its
    // flags disagree (owner service-item rule, 2026-11-17).
    public const string ServiceItemNotStockable = "INV-6020";
    // Stock document reversal (ENT/EXT/OPN, docs/REVERSAL_MATRIX.md
    // gap 1): 6021 = the document itself is not reversible (kind,
    // status, already reversed, incomplete movement history); 6022 =
    // downstream state blocks the reversal (QC inspection, reversing
    // a reversal, exact-cost residue at zero quantity).
    public const string StockDocumentNotReversible = "INV-6021";
    public const string StockDocumentReversalBlocked = "INV-6022";
    // Warehouse bins / putaway / goods in transit (migration 166):
    // 6023 bin missing/inactive/foreign warehouse, 6024 bin balance
    // insufficient, 6025 bin capacity exceeded, 6026 putaway rule
    // invalid, 6027 in-transit state invalid, 6028 bin mandatory.
    public const string BinInvalid = "INV-6023";
    public const string BinStockInsufficient = "INV-6024";
    public const string BinCapacityExceeded = "INV-6025";
    public const string PutawayRuleInvalid = "INV-6026";
    public const string InTransitStateInvalid = "INV-6027";
    public const string BinMandatory = "INV-6028";
    // Bin FEFO lots / bin-level reservation (migration 171): 6029 =
    // the requested bin quantity is held by another owner and is not
    // pickable; 6030 = the bin reservation request itself is invalid
    // (no owner, non-positive quantity, storage unavailable).
    public const string BinReserved = "INV-6029";
    public const string BinReservationInvalid = "INV-6030";
    // Item replenishment levels invalid (negative level, or
    // maximum below the effective reorder level).
    public const string ItemLevelsInvalid = "INV-6031";
    // Invoice payment-method allocations (migration 189) do not settle
    // the invoice total exactly, or apply to a kind with no payment leg.
    public const string InvoicePaymentAllocationInvalid = "INV-6032";
    // An allocation names a payment method that is missing, inactive,
    // or missing its required reference / commission account.
    public const string InvoicePaymentMethodInvalid = "INV-6033";

    // ---- UI 7000-7999 --------------------------------------------------
    public const string WindowOperationFailed = "UI-7001";
    public const string ShellOperationFailed = "UI-7002";
    public const string WindowLoadFailed = "UI-7003";
    public const string NavigationFailed = "UI-7004";

    // ---- LIC 8000-8999 -------------------------------------------------
    public const string LicenseCheckFailed = "LIC-8001";
    // Entitlement/trial gate codes (licensing build; design §3.3).
    public const string ModuleNotLicensed = "LIC-8002";
    public const string LicenseExpired = "LIC-8003";
    public const string LicenseNotFound = "LIC-8004";
    public const string DongleNotFound = "LIC-8005";
    public const string LicenseBindingMismatch = "LIC-8006";
    public const string LicenseSignatureInvalid = "LIC-8007";
    public const string LicenseReadOnly = "LIC-8008";
    public const string LicenseGracePeriod = "LIC-8009";
    public const string TrialExpired = "LIC-8010";
    public const string TrialTampered = "LIC-8011";
    public const string ActivationRequestInvalid = "LIC-8012";
    public const string LicenseCredentialsInvalid = "LIC-8013";
    public const string VerdictSignatureInvalid = "ONL-8501";
    public const string VerdictReplayIgnored = "ONL-8502";
    public const string UploadHashMismatch = "ONL-8503";
    public const string FingerprintCollectionFailed = "ONL-8504";
    public const string CheckInFailed = "ONL-8505";
    public const string BackupUploadFailed = "ONL-8506";

    // ---- CRM 9000-9999 -------------------------------------------------
    // Phase B 057 (CRM): conversion / pipeline / activity state
    // violations. The design asked for "a small CRM error range
    // registered in ErrorCodes.cs (precedent: LIC range)"; CRM takes
    // the next free prefix block, 9000-9999.
    public const string CrmLeadAlreadyConverted = "CRM-9001";
    public const string CrmLeadStateInvalid = "CRM-9002";
    public const string CrmOpportunityStageInvalid = "CRM-9003";
    public const string CrmQuotationPartyMissing = "CRM-9004";
    public const string CrmActivityTargetInvalid = "CRM-9005";
    public const string CrmLostReasonRequired = "CRM-9006";
    // Sales-cycle upgrade (feat/sales-cycle-erpnext): duplicate detection
    // and opportunity-item validation.
    public const string CrmDuplicateLeadOrParty = "CRM-9007";
    public const string CrmOpportunityItemInvalid = "CRM-9008";
    // Stage 8 (migration 153): service-request state/link violations.
    public const string CrmServiceRequestInvalid = "CRM-9009";
    // Audit fix: opportunity<->document link integrity (company, kind,
    // deletion, duplicates) and quotation validity-window gate.
    public const string CrmDocumentLinkInvalid = "CRM-9010";
    public const string CrmQuotationInvalid = "CRM-9011";

    // ---- EIN 9000-9099 (Gulf e-invoicing, migration 142) ---------------
    // Saudi ZATCA / UAE e-invoice generation, validation and submission.
    public const string EinvoiceNotConfigured = "EIN-9001";
    public const string EinvoiceInvoiceNotPosted = "EIN-9002";
    public const string EinvoiceValidationFailed = "EIN-9003";
    public const string EinvoiceSellerVatInvalid = "EIN-9004";
    public const string EinvoiceBuyerVatInvalid = "EIN-9005";
    public const string EinvoiceCurrencyUnsupported = "EIN-9006";
    public const string EinvoiceSigningUnavailable = "EIN-9007";
    public const string EinvoiceOnboardingRequired = "EIN-9008";
    public const string EinvoiceSubmissionFailed = "EIN-9009";
    public const string EinvoiceRejected = "EIN-9010";
    public const string EinvoiceAlreadySubmitted = "EIN-9011";
    public const string EinvoiceTotalsMismatch = "EIN-9012";

    // ---- MFG 1001-1999 (manufacturing build-out, migration 058) --------
    // The manufacturing module takes its own prefix block. Codes are
    // immutable once assigned, like every other range above.
    public const string BomCycleDetected = "MFG-1001";
    public const string BomNotFoundOrInactive = "MFG-1002";
    public const string MfgOrderStageInvalid = "MFG-1003";
    public const string MfgIssueExceedsRequired = "MFG-1004";
    public const string MfgFinishExceedsPlanned = "MFG-1005";
    public const string PlanningConversionInvalid = "MFG-1006";
    // Manufacturing operations (migration 147).
    public const string WorkCenterNotFound = "MFG-1007";
    public const string JobCardSequenceViolation = "MFG-1008";
    public const string JobCardQtyExceedsPlanned = "MFG-1009";
    public const string JobCardStateInvalid = "MFG-1010";
    // Stage 6 item return (de-issue of unused issued item).
    public const string MfgReturnExceedsIssued = "MFG-1011";
    // Audit fix: the legacy one-step Post is retired for orders whose
    // costs it cannot value consistently (non-RAW lines, overhead,
    // service items) — those must use the staged workflow.
    public const string MfgOneStepPostNotAllowed = "MFG-1012";
    // P1: a BOM version referenced by manufacturing orders is history;
    // it cannot be deleted (edits fork a new version instead).
    public const string BomVersionInUse = "MFG-1013";

    // ---- HR 1001-1999 (HR/Payroll build, migration 065) ----------------
    // The HR module takes its own prefix block, like MFG. (The legacy
    // catalog promises "Leave Balance Insufficient" etc. predate the
    // module; HR-1003 is that promise kept under the module's codes.)
    public const string HrEmployeeCodeDuplicate = "HR-1001";
    public const string HrEmployeeInvalid = "HR-1002";
    public const string HrLeaveBalanceInsufficient = "HR-1003";
    public const string HrLeaveStateInvalid = "HR-1004";
    public const string HrPayrollAlreadyPosted = "HR-1005";
    public const string HrPayrollStateInvalid = "HR-1006";
    public const string HrSalaryStructureInvalid = "HR-1007";
    public const string HrMasterInUse = "HR-1008";
    public const string HrEmployeeNotPayable = "HR-1009";
    public const string HrMasterCodeDuplicate = "HR-1010";
    public const string HrFormulaInvalid = "HR-1011";
    public const string HrSlabInvalid = "HR-1012";
    public const string HrPayrollSettingsInvalid = "HR-1013";
    public const string HrBankFileInvalid = "HR-1014";
    // Stage 7 employee loans/advances + leave overlap guard (migration 152).
    public const string HrLoanInvalid = "HR-1015";
    public const string HrLeaveOverlap = "HR-1016";
    // P1 end-of-service / final settlement (migration 173).
    public const string HrSettlementInvalid = "HR-1017";
    public const string HrSettlementStateInvalid = "HR-1018";
    // P1 payroll integrity: attendance is frozen once its period's
    // payroll is posted; loan recovery can never exceed principal.
    public const string HrAttendancePostedPeriod = "HR-1019";
    public const string HrLoanOverRecovery = "HR-1020";

    // ---- PUR 1001-1999 (purchase requisition completion, migration 107) --
    // The purchasing workflow module takes its own prefix block, like
    // MFG / HR / POS. Budget overruns at requisition submit reuse the
    // BudgetGuard codes ACC-5018/5019 (identical Stop semantics).
    public const string RequisitionNotEditable = "PUR-1001";
    public const string RequisitionCancelBlocked = "PUR-1002";
    public const string RequisitionCloseInvalid = "PUR-1003";
    public const string RequisitionStateInvalid = "PUR-1004";
    public const string RequisitionReasonRequired = "PUR-1005";
    // Landed-cost completion (migration 108). Renumbered 1006-1010 at
    // integration: 1001-1005 were already taken by the requisition codes.
    public const string LandedCostAlreadyBookedNeedsAccount = "PUR-1006";
    public const string LandedCostPayeeNotFound = "PUR-1007";
    public const string LandedCostReceiptSelectionInvalid = "PUR-1008";
    public const string LandedCostDocumentAlreadyLinked = "PUR-1009";
    public const string LandedCostLinkedDocumentInvalid = "PUR-1010";
    // B1 chain completion (migration 111): the supplier bill reference is
    // unique per (company, supplier, normalized reference) on BOTH the
    // chain and the manual invoice paths.
    public const string SupplierBillReferenceDuplicate = "PUR-1011";
    // Supplier advances (migration 110).
    public const string AdvancePurchaseOrderMismatch = "PUR-1012";
    public const string AdvanceReversalBlockedWhileConsumed = "PUR-1013";
    // Withholding tax / TDS (migration 114, W1).
    public const string WithholdingConfigurationInvalid = "PUR-1014";
    public const string WithholdingExceedsPayable = "PUR-1015";
    public const string WithholdingRuleNotFound = "PUR-1016";
    // Purchase receipt / receipt-return reversal (reversal matrix gap 1).
    public const string PurchaseReceiptReversalBlocked = "PUR-1017";
    public const string PurchaseReceiptNotReversible = "PUR-1018";
    // P1 supplier-advance refund (migration 182) + PO-cancel guard.
    public const string SupplierAdvanceInvalid = "PUR-1019";
    public const string SupplierAdvanceRefundExceedsAvailable = "PUR-1020";
    public const string PurchaseOrderCancelBlockedByAdvance = "PUR-1021";
    // Three-way-match payment guard: a supplier payment voucher or
    // cheque that would settle a Blocked / unevaluated / no-receipt
    // invoice (allocation alone was already guarded in RecRp).
    public const string PurchaseMatchPaymentBlocked = "PUR-1022";

    // ---- DSG 8101-8199 (designer template files, reduce services phase)
    // Encrypted proprietary design files (.strd/.stid/.stld): the file
    // is foreign, corrupted or tampered (AES-GCM integrity failure).
    public const string DesignFileInvalid = "DSG-8101";
    // The file is a valid ShouTech design file of another designer kind.
    public const string DesignFileKindMismatch = "DSG-8102";
    // The file decrypted but its payload is not a usable design.
    public const string DesignPayloadInvalid = "DSG-8103";

    // ---- BIN 8201-8299 (recycle bin completion, SOFT_DELETE_STUDY) -----
    // The bin item (document, journal or card) was not found, or is not
    // in the recycle bin where the operation requires it to be.
    public const string BinItemNotFound = "BIN-8201";
    // Soft delete blocked: the document still has payment allocations.
    public const string BinBlockedByAllocations = "BIN-8202";
    // Soft delete blocked: the document participates in downstream chain
    // links or a completed reversal pair.
    public const string BinBlockedByLinks = "BIN-8203";
    // The document kind is excluded from the recycle bin (POS sales are
    // corrected inside the POS session flow, never binned).
    public const string BinKindExcluded = "BIN-8204";
    // A posted journal entry can be restored from the bin but never
    // permanently deleted; only draft journals purge completely.
    public const string BinPostedJournalPurgeBlocked = "BIN-8205";
    // Restore would collide with a live row reusing the same unique key.
    public const string BinRestoreConflict = "BIN-8206";
    // Permanent delete blocked: other records still reference this row.
    public const string BinPurgeStillReferenced = "BIN-8207";
    // Bin state conflict: already binned / not binned (exactly-once guard).
    public const string BinStateConflict = "BIN-8208";
    // Number sequence reached its supported limit.
    public const string NumberingLimitReached = "NUM-8301";
    // Stored series configuration is invalid (prefix/padding/start).
    public const string NumberingInvalidConfig = "NUM-8302";
    // Allocation returned an invalid value / failed.
    public const string NumberingAllocationFailed = "NUM-8303";

    // ---- INF 8401-8499 (global Information Window, INFO_WINDOW_STUDY) ----
    // The entity selected for the Information Window no longer exists
    // (deleted, or in another company).
    public const string InfoEntityNotFound = "INF-8401";
    // The information sheet could not be loaded from the data stores.
    public const string InfoLoadFailed = "INF-8402";

    // ---- TLS 8501-8599 (unified Tools window, TOOLS_WINDOW_STUDY) -------
    // Tools settings could not be persisted because no configuration
    // file is loaded (the app is running on built-in defaults).
    public const string ToolsSettingsNotPersisted = "TLS-8501";
    // A Tools window health check failed to read its data store.
    public const string ToolsHealthCheckFailed = "TLS-8502";
    // A backup action launched from the Tools window failed.
    public const string ToolsBackupActionFailed = "TLS-8503";
    // The user's settings could not be reset to defaults.
    public const string SettingsResetFailed = "TLS-8504";
    // The settings were reset but the application could not restart.
    public const string SettingsResetRestartFailed = "TLS-8505";
    // ---- PRM 8501-8599 (permission templates, PERMISSIONS_STUDY) --------
    // The permission-template data could not be loaded.
    public const string PermissionTemplateLoadFailed = "PRM-8501";
    // The permission-template change could not be saved.
    public const string PermissionTemplateSaveFailed = "PRM-8502";
    // A template with the same code already exists in this company.
    public const string PermissionTemplateCodeDuplicate = "PRM-8503";
    // Seeded system templates are immutable; copy one to adapt it.
    public const string PermissionTemplateSystemImmutable = "PRM-8504";
    // A template may only be assigned to users of its own company.
    public const string PermissionTemplateCompanyMismatch = "PRM-8505";
    // The permission template no longer exists.
    public const string PermissionTemplateNotFound = "PRM-8506";

    // ---- POS 1001-1999 (POS full build, migration 066) ------------------
    // The POS module takes its own prefix block, like MFG / HR.
    public const string PosNoOpenSession = "POS-1001";
    public const string PosSessionAlreadyOpen = "POS-1002";
    public const string PosSessionStateInvalid = "POS-1003";
    public const string PosTenderMismatch = "POS-1004";
    public const string PosTenderInvalid = "POS-1005";
    public const string PosReturnExceedsSold = "POS-1006";
    public const string PosReturnOriginalInvalid = "POS-1007";
    public const string PosHeldBillNotFound = "POS-1008";
    public const string PosHeldBillStateInvalid = "POS-1009";
    public const string PosSessionlessNotAllowed = "POS-1010";
    // OptWin L4-L7 + X/Z (migrations 136-138).
    public const string PosHeldBillLimitReached = "POS-1011";
    public const string PosReturnWindowExpired = "POS-1012";
    public const string PosSettingsInvalid = "POS-1013";
    public const string PosLoyaltyInvalid = "POS-1014";
    public const string PosPaymentMethodInvalid = "POS-1015";
    public const string PosCommissionConfigInvalid = "POS-1016";
    public const string PosDenominationInvalid = "POS-1017";
    public const string PosTerminalTaskInvalid = "POS-1018";
    public const string PosEntryPasswordInvalid = "POS-1019";
    // POS idempotency + cart draft recovery (migration 159): a retry
    // whose key names a cancelled / still-posting document, or an
    // invalid key, is refused instead of posting a second sale.
    public const string PosIdempotencyConflict = "POS-1020";

    // ---- SAL 7001-7999 (sales cycle upgrade, feat/sales-cycle-erpnext) --
    // Chain conversion / progress / reversal violations for the
    // QUO -> SO -> DLV -> SAL document chain and payment allocation.
    public const string ChainSourceNotPosted = "SAL-7001";
    public const string ChainQuantityExceedsRemaining = "SAL-7002";
    public const string ChainSourceFullyFulfilled = "SAL-7003";
    public const string ChainTransitionNotAllowed = "SAL-7004";
    public const string ChainReversalBlockedDownstream = "SAL-7005";
    public const string ChainReversalBlockedPayments = "SAL-7006";
    public const string ChainDocumentNotReversible = "SAL-7007";
    public const string QuotationExpired = "SAL-7008";
    public const string DeliveryCostAllocationFailed = "SAL-7009";
    public const string AllocationExceedsOpenAmount = "SAL-7010";
    // Phase 2 (owner sales spec): reservation / picking / commissions /
    // contracts / approvals.
    public const string StockReservationInvalid = "SAL-7011";
    public const string PickingExceedsRemaining = "SAL-7012";
    public const string CommissionPolicyInvalid = "SAL-7013";
    public const string CommissionSettlementInvalid = "SAL-7014";
    public const string ContractQuantityExceeded = "SAL-7015";
    public const string ApprovalStateInvalid = "SAL-7016";
    public const string DocumentRevisionConflict = "SAL-7017";
    public const string PriceBelowMinimum = "SAL-7018";
    public const string MarginBelowMinimum = "SAL-7019";
    public const string DiscountExceedsLimit = "SAL-7020";
    public const string ReturnQuantityExceeded = "SAL-7021";
    public const string ReturnInspectionRequired = "SAL-7022";
    public const string ContractInactive = "SAL-7023";
    public const string RecurringScheduleInvalid = "SAL-7024";
    public const string RmaStateInvalid = "SAL-7025";
    public const string WarrantyClaimInvalid = "SAL-7026";
    public const string SettlementDiscountInvalid = "SAL-7027";
    public const string CrossCurrencyAllocationInvalid = "SAL-7028";
    public const string ConsolidationMismatch = "SAL-7029";
    public const string StockReservedByOrder = "SAL-7030";
    // Stage 2 sales: the customer's configured settlement account
    // (parties.gl_account_code) does not resolve to exactly one
    // postable chart account, so sales posting refuses instead of
    // silently falling back to the 1201 control account.
    public const string CustomerSettlementAccountInvalid = "SAL-7031";
    // Customer advances (migration 165): the advance voucher/refund is
    // malformed (wrong party kind, missing 2206 liability account, or a
    // refund target that is not a live customer advance).
    public const string CustomerAdvanceInvalid = "SAL-7032";
    // Customer advance refund exceeds the unapplied, unrefunded
    // remainder — allocated or already-refunded money cannot be paid
    // back out.
    public const string CustomerAdvanceRefundExceedsAvailable = "SAL-7033";
    // ---- ARC 8601-8699 (document archiving / retention / legal hold,
    // migration 170) ---------------------------------------------------
    // An active legal hold suspends disposition: purge (and binning,
    // which neutralizes effects) is refused until release.
    public const string LegalHoldBlocksPurge = "ARC-8601";
    // The company retention floor (doc_retention_days) has not been
    // reached for this record's date, so purge is refused.
    public const string RetentionNotReached = "ARC-8602";
    // Archive/hold state does not allow the operation (already
    // archived/held, not archived/held, draft or binned archive).
    public const string ArchiveStateConflict = "ARC-8603";
    // The archive subject does not exist in this company.
    public const string ArchiveSubjectNotFound = "ARC-8604";
    // A legal hold must carry a reason.
    public const string LegalHoldReasonRequired = "ARC-8605";
    // The user lacks the archive / legal-hold permission.
    public const string ArchivePermissionDenied = "ARC-8606";
    // P1: a legal hold freezes the record itself, not only its
    // disposition: edit / cancel / reverse are refused until release.
    public const string LegalHoldBlocksMutation = "ARC-8607";

    // ---- APR 8701-8799 (unified approval engine, migration 176) -------
    // Posting gate: an enabled policy tier applies and no approved
    // request covers this document at its current amount.
    public const string ApprovalRequired = "APR-8701";
    // A pending request already exists for the document.
    public const string ApprovalAlreadyPending = "APR-8702";
    // Segregation of duties: creator/submitter may not decide.
    public const string ApprovalSelfDecision = "APR-8703";
    // The deciding user does not satisfy the current step (named
    // approver / role / permission, delegation included).
    public const string ApprovalStepNotYours = "APR-8704";
    // The request expired before a decision was taken.
    public const string ApprovalExpired = "APR-8705";
    // The amount exceeds the current approver's authority limit.
    public const string ApprovalLimitExceeded = "APR-8706";
    // Policy definition is invalid (steps, tiers, delegation window).
    public const string ApprovalPolicyInvalid = "APR-8707";
    // Request state does not allow the operation.
    public const string ApprovalRequestStateInvalid = "APR-8708";

    // ---- MSG 8801-8899 (messaging infrastructure, migration 213) --
    // No provider configured for the channel: enqueue refuses instead
    // of pretending a send happened.
    public const string MsgNotConfigured = "MSG-8801";
    // Recipient address/phone invalid or body empty.
    public const string MsgRecipientInvalid = "MSG-8802";
    // Provider settings invalid (endpoint, payload template, port).
    public const string MsgSettingsInvalid = "MSG-8803";
    // Transport failed (offline, SMTP/HTTP error); message requeues
    // with backoff until max attempts.
    public const string MsgSendFailed = "MSG-8804";
    // Provider answered with a non-success HTTP status.
    public const string MsgProviderRejected = "MSG-8805";
    // Secret reference cannot be resolved on this device.
    public const string MsgSecretUnreadable = "MSG-8806";
    // Unknown messaging channel.
    public const string MsgChannelInvalid = "MSG-8807";
}
}

// ========== AppError.cs ==========
namespace ShouTech.Domain
{
/// <summary>
/// A cataloged application error. Every deliberate failure raised by the
/// library layers (Domain / Application / Infrastructure) is an
/// <see cref="AppError"/> carrying a stable code from the central error
/// catalog (see docs/ERROR_CATALOG.md and <see cref="ErrorCodes"/>).
///
/// The app layer never shows <see cref="Exception.Message"/> of an
/// <see cref="AppError"/> directly to the user as the primary text: it
/// resolves <see cref="Code"/> through the error catalog service, which
/// returns the localized message and hint for the current language.
/// The message passed to the constructor is the canonical English text
/// (identical to the catalog's English message) so logs stay readable
/// even before the catalog is consulted.
///
/// Codes are immutable once assigned: never renumber, never reuse a
/// retired code for a different meaning.
/// </summary>
public sealed class AppError : Exception
{
    /// <summary>Stable catalog code, e.g. "ACC-5001".</summary>
    public string Code { get; }

    /// <summary>Optional format arguments for the catalog message ({0}, {1}, ...).</summary>
    public IReadOnlyList<object> Args { get; }

    public AppError(string code, string message, params object[] args)
        : base(message)
    {
        Code = string.IsNullOrWhiteSpace(code) ? ErrorCodes.Unknown : code.Trim();
        Args = args ?? Array.Empty<object>();
    }

    public AppError(string code, string message, Exception innerException, params object[] args)
        : base(message, innerException)
    {
        Code = string.IsNullOrWhiteSpace(code) ? ErrorCodes.Unknown : code.Trim();
        Args = args ?? Array.Empty<object>();
    }
}
}
