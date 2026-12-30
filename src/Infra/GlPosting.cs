using System.Data;
using System.Data.Common;
using System.Globalization;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infra;

namespace ShouTech.Infrastructure;

/// <summary>Canonical GL account codes of the seeded chart templates
/// (cod/app/src/Resources/COA/*.shc — every template carries these codes).
/// Per-material acc_* columns override the inventory / sales / COGS legs
/// when they hold an account CODE; these constants are the fallback.</summary>
public static class GlAccounts
{
    public const string Cash = "131";
    public const string Bank = "132";
    public const string Receivable = "1201";
    public const string Inventory = "1203";
    // Stock Delivered But Not Billed (sales cycle B4, migration 094):
    // the delivered-but-unbilled asset a posted delivery note debits and
    // a delivery-linked invoice credits when COGS is released. The plan
    // named this account 1204, but 1204 is "Prepaid Expenses" in every
    // seeded template and chart codes are unique per company, so the
    // first free inventory-family code is used: 1215 (1210 raw materials,
    // 1211 WIP, 1212 finished goods, 1213 spare parts). Only the
    // industrial-family templates carry 1211/1212 and most charts will
    // not carry 1215 until migration 094 reaches them, so posting code
    // resolves it with TryResolveAccount and falls back to Inventory
    // (1203) — the manufacturing optional-leg pattern — and a legacy
    // chart never breaks.
    public const string StockDeliveredNotBilled = "1215";
    public const string InputVat = "1205";
    public const string Payable = "2201";
    // GRNI accrual is carried in the existing accrued-liabilities control (2203).
    public const string GoodsReceivedNotInvoiced = "2203";
    public const string OutputVat = "2205";
    public const string FixedAssets = "1102";
    public const string AccumulatedDepreciation = "1190";
    // Operational posting defaults are role references, not universal account
    // numbers. The role is resolved against chart_of_accounts.account_role;
    // the legacy code is used only when its account type and English name match.
    public const string SalesRevenue = "@ROLE|SALES_REVENUE|301|REVENUE|sales";
    public const string SalesReturns = "@ROLE|SALES_RETURNS|302|REVENUE|sales return";
    public const string SalesDiscounts = "@ROLE|SALES_DISCOUNTS|305|REVENUE|sales discount";
    public const string OtherIncome = "@ROLE|OTHER_INCOME|306|REVENUE|other income";
    public const string Cogs = "@ROLE|COGS|401|EXPENSE|cost of goods sold";
    public const string Purchases = "@ROLE|PURCHASES|402|EXPENSE|purchase";
    public const string PurchaseReturns = "@ROLE|PURCHASE_RETURNS|403|EXPENSE|purchase return";
    public const string PurchaseDiscounts = "@ROLE|PURCHASE_DISCOUNTS|405|EXPENSE|purchase discount";
    public const string ForeignExchangeLosses = "@ROLE|FOREIGN_EXCHANGE_LOSSES|509|EXPENSE|foreign exchange loss";
    public const string PurchasePriceVariance = "@ROLE|PURCHASE_PRICE_VARIANCE|415|EXPENSE|purchase price variance";
    // Supplier advances (migration 110): a PAY- voucher flagged as an
    // advance against a PO debits this current-asset account instead of
    // AP control (2201); allocation of the advance to that PO's invoice
    // clears it (Dr 2201 / Cr 1215). Seeded by migration 110 into
    // existing companies and by the COA templates for new ones.
    public const string SupplierAdvances = "@ROLE|SUPPLIER_ADVANCES|1215|ASSET|supplier advances";
    // Withholding tax (migration 114): the DEFAULT withholding payable
    // (liability) account a withholding tax rule may point at; the rule's
    // configured withholding_account_code is authoritative when set.
    // Seeded by migration 114 into existing companies and by the COA
    // templates for new ones.
    public const string WithholdingPayable = "2215";
    public const string DepreciationExpense = "@ROLE|DEPRECIATION_EXPENSE|505|EXPENSE|depreciation";
    public const string AssetDisposalGain = "@ROLE|ASSET_DISPOSAL_GAIN|3107|REVENUE|gain on disposal";
    public const string AssetDisposalLoss = "@ROLE|ASSET_DISPOSAL_LOSS|5219|EXPENSE|loss on disposal";
    // Manufacturing (Build 058): carried by the industrial / job-orders /
    // continuous-inventory templates. The staged manufacturing posting
    // resolves each with TryResolveAccount and falls back to Inventory
    // (WIP / finished) or COGS (variance / applied overhead) on charts
    // that carry no postable account under the manufacturing code —
    // the same optional-leg pattern as the tax legs.
    public const string WorkInProgress = "@ROLE|WORK_IN_PROGRESS|1211|ASSET|work in progress";
    public const string FinishedGoods = "@ROLE|FINISHED_GOODS|1212|ASSET|finished goods";
    public const string ManufacturingVariance = "@ROLE|MANUFACTURING_VARIANCE|406|EXPENSE|manufacturing variance";
    public const string AppliedManufacturingOverhead = "@ROLE|APPLIED_MANUFACTURING_OVERHEAD|409|EXPENSE|manufacturing overhead";
    // W1 (migration 095): party opening balances post against Retained
    // Earnings — account 32 in every seeded template (CoaWin seed:
    // 31 Capital / 32 Retained Earnings, both postable). There is no
    // dedicated opening-balance account in any template; retained
    // earnings is the standard opening-equity counterpart.
    public const string OpeningBalanceEquity = "32";
}

/// <summary>
/// The ONE document-to-GL posting path (Fix Phase Step 3, sweep J-2).
/// Every operational document — invoice, POS sale, order conversion,
/// manufacturing completion, asset depreciation — posts through here,
/// INSIDE the caller's transaction, so the document and its journal
/// entry commit or roll back together. The entry is created as a draft,
/// its lines are inserted, cost centers are validated and split
/// (ACC-5007/5008/5009/5010), and the entry is then flipped to Posted so
/// the database posting triggers validate the open fiscal period and the
/// postable accounts exactly as they do for hand-typed journals.
/// JournalRepository.PostAsync shares the same cost-center validation
/// (<see cref="ApplyCostCenters"/>), so JrnWin/CshWin inherit J-3 too.
/// </summary>
public static class GlPosting
{
    // ------------------------------------------------------------------
    // Public entry points
    // ------------------------------------------------------------------

    /// <summary>Posts a balanced document entry inside an EXISTING
    /// connection/transaction owned by the caller (the document's own
    /// posting transaction). Synchronous ADO is used deliberately: the
    /// app-layer document repositories (InvRepo) are synchronous, and the
    /// async infrastructure repositories call this inside their async
    /// transaction scope without changing their commit boundary.</summary>
    public static GlPostingResult PostInTransaction(
        DbConnection connection, DbTransaction transaction, string provider,
        GlDocumentRequest request, string userId,
        List<BudgetViolation>? budgetBlockedSink = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(request);
        if (request.CompanyId == Guid.Empty)
            throw new ArgumentException("Company is required.", nameof(request));
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User is required.", nameof(userId));
        var prov = NormalizeProvider(provider);

        var lines = Aggregate(request.Lines);
        var totalDebit = lines.Sum(l => l.Debit);
        var totalCredit = lines.Sum(l => l.Credit);
        if (lines.Count < 2)
            throw new AppError(ErrorCodes.JournalTooFewLines, "A journal entry requires at least two lines.");
        if (totalDebit != totalCredit)
            throw new AppError(ErrorCodes.JournalNotBalanced, "Journal entry debit and credit totals must balance.");
        if (totalDebit == 0)
            throw new AppError(ErrorCodes.JournalZeroAmount, "A journal entry must have a non-zero amount.");

        // Step 7 (J-5): the effective exchange rate is resolved ONCE for
        // the entry — document rate first, currency_rates master where
        // the document carries none, 1 for base-currency documents — and
        // a foreign-currency document with no rate anywhere fails here
        // with ACC-5015, before anything is written. Every line below
        // carries BOTH its transaction amount and its base amount
        // (transaction x effective rate, migration 062).
        var fx = FxRates.Resolve(connection, transaction, prov, request.CompanyId,
            string.IsNullOrWhiteSpace(request.CurrencyCode) ? "SAR" : request.CurrencyCode,
            request.EntryDate, request.ExchangeRate);
        var hasLineBase = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entry_lines", "base_debit");
        var hasHeaderBase = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entries", "base_currency_code");

        // Duplicate guard: one live GL entry per source document.
        using (var dup = CreateCommand(connection, transaction,
            "SELECT COUNT(*) FROM journal_entries WHERE company_id = @company AND source_doc_type = @type AND source_doc_id = @source AND reversal_of_entry_id IS NULL AND status IN (0, 1)"))
        {
            Add(dup, "@company", FormatGuid(prov, request.CompanyId));
            Add(dup, "@type", request.SourceDocType.Trim());
            Add(dup, "@source", request.SourceDocId.Trim());
            if (Convert.ToInt64(dup.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                throw new AppError(ErrorCodes.DocumentAlreadyPostedToGl,
                    $"Document '{request.SourceDocNo}' already has a posted general-ledger entry and cannot be posted twice.", request.SourceDocNo);
        }

        EnsureOpsLock(connection, transaction, prov, request.CompanyId, request.EntryDate, userId);
        var periodId = ResolveOpenPeriod(connection, transaction, prov, request.CompanyId, request.EntryDate);

        // Resolve every account code against the canonical chart.
        var resolved = new List<ResolvedLine>();
        foreach (var line in lines)
        {
            var (accountId, costRequired) = ResolveAccount(connection, transaction, prov, request.CompanyId, line.AccountCode);
            resolved.Add(new ResolvedLine(accountId, line.AccountCode.Trim(), line.Debit, line.Credit,
                string.IsNullOrWhiteSpace(line.CostCenter) ? null : line.CostCenter.Trim(),
                string.IsNullOrWhiteSpace(line.Note) ? null : line.Note.Trim(), costRequired));
        }

        var entryId = Guid.NewGuid();
        var documentNumber = SequenceAllocator.AllocateJournalNumber(
            connection, transaction, prov == "PostgreSQL", request.CompanyId, periodId);

        object entryDateValue = prov == "PostgreSQL"
            ? request.EntryDate
            : request.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

        using (var insert = CreateCommand(connection, transaction,
            hasHeaderBase
                ? "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, fiscal_period_id, reference_number, currency_code, exchange_rate, document_number, source_doc_type, source_doc_id, source_doc_no, base_currency_code) VALUES (@id, @company, @date, @description, 0, @actor, @period, @reference, @currency, @rate, @documentNumber, @sourceType, @sourceId, @sourceNo, @baseCurrency)"
                : "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, fiscal_period_id, reference_number, currency_code, exchange_rate, document_number, source_doc_type, source_doc_id, source_doc_no) VALUES (@id, @company, @date, @description, 0, @actor, @period, @reference, @currency, @rate, @documentNumber, @sourceType, @sourceId, @sourceNo)"))
        {
            Add(insert, "@id", FormatGuid(prov, entryId));
            Add(insert, "@company", FormatGuid(prov, request.CompanyId));
            Add(insert, "@date", entryDateValue);
            Add(insert, "@description", request.Description.Trim());
            Add(insert, "@actor", userId.Trim());
            Add(insert, "@period", prov == "PostgreSQL" ? (object)Guid.Parse(periodId) : periodId);
            Add(insert, "@reference", request.SourceDocNo.Trim());
            Add(insert, "@currency", string.IsNullOrWhiteSpace(request.CurrencyCode) ? "SAR" : request.CurrencyCode.Trim().ToUpperInvariant());
            // The header stores the EFFECTIVE rate (post-resolution), so
            // the header, the lines, and the reports can never disagree
            // about which rate was applied.
            Add(insert, "@rate", fx.Rate);
            Add(insert, "@documentNumber", documentNumber);
            Add(insert, "@sourceType", request.SourceDocType.Trim());
            Add(insert, "@sourceId", request.SourceDocId.Trim());
            Add(insert, "@sourceNo", request.SourceDocNo.Trim());
            if (hasHeaderBase)
                Add(insert, "@baseCurrency", (object?)fx.BaseCurrency ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }

        var snapshots = new List<CostLine>();
        var baseAmounts = FxRates.ConvertBalanced(
            resolved.Select(l => (l.Debit, l.Credit)).ToList(), fx.Rate);
        var lineNumber = 0;
        foreach (var line in resolved)
        {
            lineNumber++;
            using var command = CreateCommand(connection, transaction,
                hasLineBase
                    ? "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note, base_debit, base_credit, exchange_rate) VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note, @baseDebit, @baseCredit, @rate)"
                    : "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note) VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note)");
            Add(command, "@id", FormatGuid(prov, entryId));
            Add(command, "@line", lineNumber);
            Add(command, "@account", FormatGuid(prov, line.AccountId));
            Add(command, "@debit", line.Debit);
            Add(command, "@credit", line.Credit);
            Add(command, "@costCenter", (object?)line.CostCenter ?? DBNull.Value);
            Add(command, "@note", (object?)line.Note ?? DBNull.Value);
            if (hasLineBase)
            {
                Add(command, "@baseDebit", baseAmounts[lineNumber - 1].BaseDebit);
                Add(command, "@baseCredit", baseAmounts[lineNumber - 1].BaseCredit);
                Add(command, "@rate", fx.Rate);
            }
            command.ExecuteNonQuery();
            snapshots.Add(new CostLine(lineNumber, line.AccountId, line.AccountCode, line.Debit, line.Credit, line.CostCenter, line.CostRequired));
        }

        ApplyCostCenters(connection, transaction, prov, request.CompanyId, entryId, request.EntryDate,
            snapshots, enforceValidation: true);

        var classification = ResolveDocumentClassification(request.SourceDocType);
        if (classification is not null)
            SaveDocumentClassification(connection, transaction, prov, request.CompanyId, entryId, classification);

        // Phase B 055: the budget guard runs in the shared posting core
        // (after the cost splits exist, before the entry flips to
        // Posted), so document postings are guarded exactly like manual
        // journals. A Stop throws ACC-5018/5019 and the caller's whole
        // transaction (document + entry) rolls back; Warn warnings ride
        // back on the result.
        var budgetWarnings = BudgetGuard.Check(connection, transaction, prov,
            request.CompanyId, entryId, userId, budgetBlockedSink);

        using (var post = CreateCommand(connection, transaction,
            "UPDATE journal_entries SET status = 1, posted_by = @actor, posted_at = CURRENT_TIMESTAMP WHERE journal_entry_id = @id AND status = 0"))
        {
            Add(post, "@actor", userId.Trim());
            Add(post, "@id", FormatGuid(prov, entryId));
            if (post.ExecuteNonQuery() != 1)
                throw new AppError(ErrorCodes.JournalPostingFailed, "The journal entry could not be posted.");
        }
        AddAudit(connection, transaction, prov, entryId, 1, userId, "Document posting created");
        AddAudit(connection, transaction, prov, entryId, 2, userId, $"Posted from {request.SourceDocType} {request.SourceDocNo}");
        return new GlPostingResult(entryId, documentNumber) { BudgetWarnings = budgetWarnings };
    }

    private static AccountingClassificationResult? ResolveDocumentClassification(string sourceDocType)
    {
        var source = (sourceDocType ?? string.Empty).Trim().ToUpperInvariant();
        var sourceKind = source switch
        {
            "SAL" or "POS" => AccountingSourceKind.SalesInvoice,
            "SRT" => AccountingSourceKind.SalesReturn,
            "PUR" => AccountingSourceKind.PurchaseInvoice,
            "PRT" => AccountingSourceKind.PurchaseReturn,
            "AST-DEP" or "AST-DEP-RUN" => AccountingSourceKind.Depreciation,
            _ => (AccountingSourceKind?)null
        };
        return sourceKind is { } kind
            ? AccountingTransactionClassifier.Classify(new AccountingClassificationRequest(kind))
            : null;
    }

    private static void SaveDocumentClassification(
        DbConnection connection,
        DbTransaction transaction,
        string provider,
        Guid companyId,
        Guid journalEntryId,
        AccountingClassificationResult classification)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "journal_entry_classifications"))
            throw new InvalidOperationException("Accounting classification schema is missing. Apply migration 170_source_aware_accounting_classification.sql.");

        using var insert = CreateCommand(connection, transaction, """
            INSERT INTO journal_entry_classifications
                (journal_entry_id, company_id, source_kind, transaction_nature, report_class,
                 affects_profit_loss, included_in_sales_report, included_in_purchases_report, is_settlement,
                 settlement_source_type, settlement_source_id, settlement_source_number)
            VALUES
                (@journalId, @company, @sourceKind, @nature, @reportClass,
                 @profitLoss, @sales, @purchases, @settlement, NULL, NULL, NULL)
            """);
        Add(insert, "@journalId", FormatGuid(provider, journalEntryId));
        Add(insert, "@company", FormatGuid(provider, companyId));
        Add(insert, "@sourceKind", classification.SourceKind.ToString());
        Add(insert, "@nature", classification.Nature.ToString());
        Add(insert, "@reportClass", classification.ReportClass.ToString());
        Add(insert, "@profitLoss", classification.AffectsProfitOrLoss);
        Add(insert, "@sales", classification.IncludedInSalesReport);
        Add(insert, "@purchases", classification.IncludedInPurchasesReport);
        Add(insert, "@settlement", classification.IsSettlement);
        insert.ExecuteNonQuery();
    }

    /// <summary>Finds the live (posted, non-reversal) GL entry created for
    /// a source document, or null when the document never posted to GL.</summary>
    public static Guid? FindEntryBySource(
        DbConnection connection, DbTransaction? transaction, string provider,
        Guid companyId, string sourceDocType, string sourceDocId)
    {
        var prov = NormalizeProvider(provider);
        using var command = transaction is null
            ? CreateCommand(connection, null, "SELECT journal_entry_id FROM journal_entries WHERE company_id = @company AND source_doc_type = @type AND source_doc_id = @source AND reversal_of_entry_id IS NULL AND status = 1")
            : CreateCommand(connection, transaction, "SELECT journal_entry_id FROM journal_entries WHERE company_id = @company AND source_doc_type = @type AND source_doc_id = @source AND reversal_of_entry_id IS NULL AND status = 1");
        Add(command, "@company", FormatGuid(prov, companyId));
        Add(command, "@type", sourceDocType.Trim());
        Add(command, "@source", sourceDocId.Trim());
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!);
    }

    /// <summary>
    /// Reverses a posted entry INSIDE the caller's transaction — the same
    /// semantics as JournalRepository.ReverseAsync (which delegates here):
    /// the reversal mirrors the source lines with debit/credit swapped,
    /// is posted in the source entry's (still open) fiscal period, the
    /// source is marked Reversed, source-document columns are copied to
    /// the reversal so the GL-to-document trace survives, and cost splits
    /// are recorded without re-validating master data that may have
    /// changed since the original posting.
    /// </summary>
    /// <summary>
    /// Recalculates a customer installment from its posted receipt vouchers.
    /// The receipt journal's INS:<schedule-id> reference is the durable link.
    /// This method must run in the same transaction as posting or reversal.
    /// </summary>
    internal static void SyncInstallmentScheduleFromReceipt(
        DbConnection connection,
        DbTransaction transaction,
        string provider,
        Guid journalEntryId,
        string actor,
        bool reversing)
    {
        var prov = NormalizeProvider(provider);
        string companyIdText;
        string? referenceNumber;
        string? sourceType;
        string currencyCode;
        int status;
        using (var header = CreateCommand(connection, transaction,
            "SELECT company_id, reference_number, source_doc_type, currency_code, status FROM journal_entries WHERE journal_entry_id = @id"))
        {
            Add(header, "@id", FormatGuid(prov, journalEntryId));
            using var reader = header.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("The installment receipt journal could not be found.");
            companyIdText = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
            referenceNumber = reader.IsDBNull(1) ? null : reader.GetString(1);
            sourceType = reader.IsDBNull(2) ? null : reader.GetString(2);
            currencyCode = reader.IsDBNull(3) ? string.Empty : reader.GetString(3).Trim().ToUpperInvariant();
            status = Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture);
        }

        if (string.IsNullOrWhiteSpace(referenceNumber))
            return;
        var isReceipt = referenceNumber.StartsWith("INS:", StringComparison.Ordinal);
        var isRefund = referenceNumber.StartsWith("INS-RETURN:", StringComparison.Ordinal);
        var isRefundCancellation = referenceNumber.StartsWith("INS-RETURN-CANCEL:", StringComparison.Ordinal);
        if (!isReceipt && !isRefund && !isRefundCancellation)
            return;
        if (reversing)
            throw new InvalidOperationException("Installment receipt and refund corrections must use a separate opposite customer voucher, not direct journal reversal.");
        if ((isReceipt && !string.Equals(sourceType, "RCV", StringComparison.OrdinalIgnoreCase))
            || (isRefund && !string.Equals(sourceType, "PAY", StringComparison.OrdinalIgnoreCase))
            || (isRefundCancellation && !string.Equals(sourceType, "RCV", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Installment collections and refund cancellations must use customer receipt vouchers; refunds must use customer payment vouchers.");
        if ((!reversing && status != (int)JournalEntryStatus.Posted)
            || (reversing && status != (int)JournalEntryStatus.Reversed))
            throw new InvalidOperationException("The installment voucher is not in the expected posted or reversed state.");

        var referencePrefix = isReceipt
            ? "INS:"
            : isRefundCancellation ? "INS-RETURN-CANCEL:" : "INS-RETURN:";
        var referenceTail = referenceNumber[referencePrefix.Length..];
        var scheduleId = isReceipt ? referenceTail.Trim() : referenceTail.Split(':', 2)[0].Trim();
        var originalReceiptNo = isRefund
            ? referenceTail.Split(':', 2).Skip(1).FirstOrDefault()?.Trim()
            : null;
        var originalRefundNo = isRefundCancellation
            ? referenceTail.Split(':', 2).Skip(1).FirstOrDefault()?.Trim()
            : null;
        if (scheduleId.Length == 0)
            throw new InvalidOperationException("The installment receipt reference does not contain a schedule identity.");
        var companyId = Guid.Parse(companyIdText);
        string companyCode;
        using (var company = CreateCommand(connection, transaction,
            "SELECT company_code FROM companies WHERE CAST(company_id AS TEXT) = @company"))
        {
            Add(company, "@company", FormatGuid(prov, companyId));
            companyCode = Convert.ToString(company.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new InvalidOperationException("The installment receipt company could not be resolved.");

        decimal scheduleAmount;
        decimal previousPaid;
        string previousStatus;
        string planId;
        string partyCode;
        string planCurrency;
        string planStatus;
        string sourceDocTable;
        long sourceDocId;
        string sourceDocKind;
        string sourceDocNo;
        var deletedValue = prov == "PostgreSQL" ? "FALSE" : "0";
        using (var schedule = CreateCommand(connection, transaction,
            $@"SELECT s.amount, s.paid_amount, s.status, i.id, i.party_code, i.currency_code, i.status,
                      i.source_doc_table, i.source_doc_id, i.source_doc_kind, i.source_doc_no
               FROM installment_schedule s
               INNER JOIN installments i ON i.id = s.installment_id AND i.company_id = s.company_id
               WHERE s.company_id = @company AND s.id = @schedule
                 AND i.is_deleted = {deletedValue}"))
        {
            Add(schedule, "@company", companyCode);
            Add(schedule, "@schedule", scheduleId);
            using var reader = schedule.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("The installment schedule row was not found in the receipt's company.");
            scheduleAmount = Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture);
            previousPaid = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
            previousStatus = Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? ScheduleStatuses.Due;
            planId = Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty;
            partyCode = Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? string.Empty;
            planCurrency = Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture)?.Trim().ToUpperInvariant() ?? string.Empty;
            planStatus = Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? string.Empty;
            sourceDocTable = reader.IsDBNull(7) ? string.Empty : Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture) ?? string.Empty;
            sourceDocId = reader.IsDBNull(8) ? 0L : Convert.ToInt64(reader.GetValue(8), CultureInfo.InvariantCulture);
            sourceDocKind = reader.IsDBNull(9) ? string.Empty : Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture) ?? string.Empty;
            sourceDocNo = reader.IsDBNull(10) ? string.Empty : Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        if (string.Equals(planStatus, InstallmentStatuses.Cancelled, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("A cancelled installment plan cannot receive or retain posted collections.");
        if (planCurrency.Length != 3 || !string.Equals(planCurrency, currencyCode, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The receipt currency must match the installment plan currency.");

        string linkCompany;
        string linkKind;
        string linkDocKind;
        long linkParty;
        decimal linkAmount;
        string linkCurrency;
        using (var link = CreateCommand(connection, transaction,
            "SELECT company_id, party_kind, party_id, doc_kind, amount, currency_code FROM voucher_party_links WHERE journal_entry_id = @id"))
        {
            Add(link, "@id", FormatGuid(prov, journalEntryId));
            using var reader = link.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("An installment receipt must retain its customer party link.");
            linkCompany = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
            linkKind = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
            linkParty = Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture);
            linkDocKind = Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty;
            linkAmount = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture);
            linkCurrency = reader.IsDBNull(5) ? string.Empty : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture)?.Trim().ToUpperInvariant() ?? string.Empty;
        }
        var expectedDocKind = isReceipt || isRefundCancellation ? "RCV" : "PAY";
        if (!string.Equals(linkCompany, companyCode, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(linkKind, "C", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(linkDocKind, expectedDocKind, StringComparison.OrdinalIgnoreCase)
            || linkAmount <= 0m
            || !string.Equals(linkCurrency, planCurrency, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The installment voucher must be a positive customer settlement for the plan currency and company.");

        var expectedParty = PartyLedger.ResolveLedgerId(connection, transaction, prov, companyCode, "C", partyCode);
        if (expectedParty is null || expectedParty.Value != linkParty)
            throw new InvalidOperationException("The receipt customer does not match the customer assigned to this installment plan.");

        if (!string.Equals(sourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
            || sourceDocId <= 0
            || sourceDocKind is not ("SAL" or "POS")
            || string.IsNullOrWhiteSpace(sourceDocNo))
            throw new InvalidOperationException(
                "This installment plan has no verified source invoice. Link it to a posted customer invoice before posting collections.");

        string documentCompanyId;
        using (var sourceDocument = CreateCommand(connection, transaction,
            $"""
            SELECT CAST(company_id AS TEXT), doc_no
            FROM sales_documents
            WHERE CAST(company_id AS TEXT) IN (@company, @companyCode)
              AND doc_id = @doc
              AND doc_kind = @kind
              AND status = 'Posted'
              AND is_deleted = {deletedValue}
            """))
        {
            Add(sourceDocument, "@company", FormatGuid(prov, companyId));
            Add(sourceDocument, "@companyCode", companyCode);
            Add(sourceDocument, "@doc", sourceDocId);
            Add(sourceDocument, "@kind", sourceDocKind);
            using var reader = sourceDocument.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("The installment source invoice is no longer posted or is outside the active company.");
            documentCompanyId = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
            var currentDocNo = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
            if (!string.Equals(currentDocNo, sourceDocNo, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The installment source invoice reference changed. Reload the plan before collecting.");
        }

        var reconciliation = new ReconciliationRepository(
            prov, connection.ConnectionString ?? throw new InvalidOperationException("The posting connection has no connection string."));
        
        if (isRefund)
        {
            if (string.IsNullOrWhiteSpace(originalReceiptNo))
                throw new InvalidOperationException("The installment refund must reference its original receipt voucher number.");
            decimal originalReceiptAmount;
            Guid originalReceiptJournalId;
            using (var original = CreateCommand(connection, transaction,
                @"SELECT j.journal_entry_id, v.amount
                  FROM journal_entries j
                  INNER JOIN voucher_party_links v ON v.journal_entry_id = j.journal_entry_id
                  WHERE j.company_id = @company AND j.source_doc_type = 'RCV'
                    AND j.source_doc_no = @receiptNo AND j.reference_number = @receiptReference
                    AND j.status = @posted AND j.reversal_of_entry_id IS NULL
                    AND v.company_id = @companyCode AND v.party_kind = 'C'
                    AND v.doc_kind = 'RCV' AND v.party_id = @party
                    AND v.currency_code = @currency
                  LIMIT 1"))
            {
                Add(original, "@company", FormatGuid(prov, companyId));
                Add(original, "@receiptNo", originalReceiptNo);
                Add(original, "@receiptReference", "INS:" + scheduleId);
                Add(original, "@posted", (int)JournalEntryStatus.Posted);
                Add(original, "@companyCode", companyCode);
                Add(original, "@party", linkParty);
                Add(original, "@currency", planCurrency);
                using var reader = original.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException("The referenced original receipt is not a posted receipt for this installment and customer.");
                originalReceiptJournalId = Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
                originalReceiptAmount = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
            }
            decimal alreadyRefunded;
            using (var refunded = CreateCommand(connection, transaction,
                @"SELECT COALESCE(SUM(v.amount), 0)
                  FROM journal_entries j
                  INNER JOIN voucher_party_links v ON v.journal_entry_id = j.journal_entry_id
                  WHERE j.company_id = @company AND j.source_doc_type = 'PAY'
                    AND j.reference_number = @refundReference AND j.status = @posted
                    AND j.journal_entry_id <> @currentJournal
                    AND v.company_id = @companyCode AND v.party_kind = 'C'
                    AND v.doc_kind = 'PAY' AND v.party_id = @party
                    AND v.currency_code = @currency
                    AND EXISTS (
                        SELECT 1 FROM installment_allocation_refunds ar
                        WHERE ar.company_id = @companyCode
                          AND ar.schedule_id = @schedule
                          AND ar.refund_journal_id = j.journal_entry_id
                          AND ar.reversal_journal_id IS NULL
                    )"))
            {
                Add(refunded, "@company", FormatGuid(prov, companyId));
                Add(refunded, "@refundReference", "INS-RETURN:" + scheduleId + ":" + originalReceiptNo);
                Add(refunded, "@schedule", scheduleId);
                Add(refunded, "@posted", (int)JournalEntryStatus.Posted);
                Add(refunded, "@currentJournal", FormatGuid(prov, journalEntryId));
                Add(refunded, "@companyCode", companyCode);
                Add(refunded, "@party", linkParty);
                Add(refunded, "@currency", planCurrency);
                alreadyRefunded = Convert.ToDecimal(refunded.ExecuteScalar() ?? 0m, CultureInfo.InvariantCulture);
            }
            if (alreadyRefunded + linkAmount > originalReceiptAmount + 0.005m)
                throw new InvalidOperationException("The refund amount exceeds the unrefunded amount of the referenced receipt voucher.");

            long originalReceiptLedgerId;
            using (var paymentLedger = CreateCommand(connection, transaction,
                """
                SELECT ledger_id
                FROM party_ledger
                WHERE company_id = @companyCode
                  AND CAST(journal_entry_id AS TEXT) = @journal
                  AND party_kind = 'C'
                  AND doc_kind = 'INS'
                  AND credit > 0
                ORDER BY ledger_id
                LIMIT 2
                """))
            {
                Add(paymentLedger, "@companyCode", companyCode);
                Add(paymentLedger, "@journal", FormatGuid(prov, originalReceiptJournalId));
                using var reader = paymentLedger.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException("The original installment receipt has no customer ledger payment row.");
                originalReceiptLedgerId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                if (reader.Read())
                    throw new InvalidOperationException("The original installment receipt has multiple customer payment rows.");
            }

            reconciliation.ReleaseInstallmentAllocationForRefundInTransaction(
                connection, transaction, companyCode, documentCompanyId,
                scheduleId, sourceDocKind, originalReceiptLedgerId, sourceDocId,
                journalEntryId, originalReceiptJournalId, linkAmount, actor);
        }
        else if (isRefundCancellation)
        {
            if (string.IsNullOrWhiteSpace(originalRefundNo))
                throw new InvalidOperationException("The installment refund cancellation must reference its original payment voucher number.");

            Guid originalRefundJournalId;
            decimal originalRefundAmount;
            using (var originalRefund = CreateCommand(connection, transaction,
                """
                SELECT j.journal_entry_id, v.amount
                FROM journal_entries j
                INNER JOIN voucher_party_links v ON v.journal_entry_id = j.journal_entry_id
                WHERE j.company_id = @company
                  AND j.source_doc_type = 'PAY'
                  AND j.source_doc_no = @refundNo
                  AND j.reference_number LIKE @refundPrefix
                  AND j.status = @posted
                  AND j.reversal_of_entry_id IS NULL
                  AND v.company_id = @companyCode
                  AND v.party_kind = 'C'
                  AND v.doc_kind = 'PAY'
                  AND v.party_id = @party
                  AND v.currency_code = @currency
                LIMIT 1
                """))
            {
                Add(originalRefund, "@company", FormatGuid(prov, companyId));
                Add(originalRefund, "@refundNo", originalRefundNo);
                Add(originalRefund, "@refundPrefix", "INS-RETURN:" + scheduleId + ":%");
                Add(originalRefund, "@posted", (int)JournalEntryStatus.Posted);
                Add(originalRefund, "@companyCode", companyCode);
                Add(originalRefund, "@party", linkParty);
                Add(originalRefund, "@currency", planCurrency);
                using var reader = originalRefund.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException("The referenced installment refund is not a posted customer payment for this schedule.");
                originalRefundJournalId = Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
                originalRefundAmount = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
            }

            decimal refundableAuditAmount;
            using (var refundAudit = CreateCommand(connection, transaction,
                """
                SELECT amount
                FROM installment_allocation_refunds
                WHERE company_id = @company
                  AND schedule_id = @schedule
                  AND refund_journal_id = @refundJournal
                  AND reversal_journal_id IS NULL
                """))
            {
                Add(refundAudit, "@company", companyCode);
                Add(refundAudit, "@schedule", scheduleId);
                Add(refundAudit, "@refundJournal", FormatGuid(prov, originalRefundJournalId));
                var value = refundAudit.ExecuteScalar();
                if (value is null or DBNull)
                    throw new InvalidOperationException("The original refund has no active invoice-allocation release to restore.");
                refundableAuditAmount = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
            }

            if (Math.Abs(originalRefundAmount - refundableAuditAmount) > 0.005m
                || Math.Abs(linkAmount - refundableAuditAmount) > 0.005m)
                throw new InvalidOperationException("A refund cancellation must equal the full amount of its original posted refund voucher.");

            reconciliation.RestoreInstallmentAllocationForRefundCancellationInTransaction(
                connection, transaction, companyCode, documentCompanyId,
                scheduleId, sourceDocKind, sourceDocId, originalRefundJournalId,
                journalEntryId, linkAmount, actor, sourceDocNo);
        }
        else if (isReceipt && !reversing)
        {
            long receiptLedgerId;
            using (var paymentLedger = CreateCommand(connection, transaction,
                """
                SELECT ledger_id
                FROM party_ledger
                WHERE company_id = @companyCode
                  AND CAST(journal_entry_id AS TEXT) = @journal
                  AND party_kind = 'C'
                  AND doc_kind = 'INS'
                  AND credit > 0
                ORDER BY ledger_id
                LIMIT 2
                """))
            {
                Add(paymentLedger, "@companyCode", companyCode);
                Add(paymentLedger, "@journal", FormatGuid(prov, journalEntryId));
                using var reader = paymentLedger.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException("The installment receipt has no customer ledger payment row.");
                receiptLedgerId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                if (reader.Read())
                    throw new InvalidOperationException("The installment receipt has multiple customer payment rows.");
            }

            reconciliation.AllocateInstallmentReceiptInTransaction(
                connection, transaction, companyCode, receiptLedgerId,
                sourceDocId, linkAmount, actor);
        }



        decimal paidTotal;
        DateOnly? paidDate = null;
        using (var totals = CreateCommand(connection, transaction,
            @"SELECT COALESCE(SUM(CASE WHEN j.source_doc_type = 'RCV' THEN v.amount ELSE -v.amount END), 0),
                     MAX(CASE WHEN j.source_doc_type = 'RCV' THEN j.entry_date END)
              FROM journal_entries j
              INNER JOIN voucher_party_links v ON v.journal_entry_id = j.journal_entry_id
              WHERE j.company_id = @company
                AND ((j.reference_number = @receiptReference AND j.source_doc_type = 'RCV')
                  OR (j.reference_number LIKE @refundPrefix AND j.source_doc_type = 'PAY')
                  OR (j.reference_number LIKE @refundCancelPrefix AND j.source_doc_type = 'RCV'))
                AND j.status = @posted
                AND v.company_id = @companyCode AND v.party_kind = 'C'
                AND v.doc_kind = CASE WHEN j.source_doc_type = 'RCV' THEN 'RCV' ELSE 'PAY' END
                AND v.party_id = @party
                AND v.currency_code = @currency"))
        {
            Add(totals, "@company", FormatGuid(prov, companyId));
            Add(totals, "@receiptReference", "INS:" + scheduleId);
            Add(totals, "@refundPrefix", "INS-RETURN:" + scheduleId + ":%");
            Add(totals, "@refundCancelPrefix", "INS-RETURN-CANCEL:" + scheduleId + ":%");
            Add(totals, "@posted", (int)JournalEntryStatus.Posted);
            Add(totals, "@companyCode", companyCode);
            Add(totals, "@party", linkParty);
            Add(totals, "@currency", planCurrency);
            using var reader = totals.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("Unable to calculate the installment's posted receipt total.");
            paidTotal = Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (!reader.IsDBNull(1))
            {
                var dateText = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
                if (!string.IsNullOrWhiteSpace(dateText))
                    paidDate = DateOnly.Parse(dateText, CultureInfo.InvariantCulture);
            }
        }

        if (paidTotal < -0.005m || paidTotal > scheduleAmount + 0.005m)
            throw new InvalidOperationException("Net posted collections cannot be negative or exceed the installment amount; the voucher transaction has been rolled back.");
        paidTotal = Math.Max(0m, paidTotal);
        if (!reversing && isReceipt && previousPaid > paidTotal + 0.005m)
            throw new InvalidOperationException("This installment contains a legacy collection without a linked posted receipt. Reconcile it before posting another receipt.");

        var normalizedPaid = Math.Min(paidTotal, scheduleAmount);
        if (normalizedPaid <= 0.005m)
            paidDate = null;
        var newStatus = normalizedPaid <= 0m
            ? ScheduleStatuses.Due
            : normalizedPaid + 0.005m >= scheduleAmount
                ? ScheduleStatuses.Paid
                : ScheduleStatuses.Partial;
        using (var update = CreateCommand(connection, transaction,
            @"UPDATE installment_schedule
              SET paid_amount = @paid, paid_date = @date, status = @status,
                  updated_by = @actor, updated_at = CURRENT_TIMESTAMP
              WHERE company_id = @company AND id = @schedule
                AND paid_amount = @oldPaid AND status = @oldStatus"))
        {
            Add(update, "@paid", normalizedPaid);
            Add(update, "@date", (object?)(prov == "PostgreSQL" ? paidDate : paidDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)) ?? DBNull.Value);
            Add(update, "@status", newStatus);
            Add(update, "@actor", actor.Trim());
            Add(update, "@company", companyCode);
            Add(update, "@schedule", scheduleId);
            Add(update, "@oldPaid", previousPaid);
            Add(update, "@oldStatus", previousStatus);
            if (update.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The installment changed during receipt posting or reversal. Reload and retry; the voucher transaction was rolled back.");
        }

        var remainingRows = Convert.ToInt64(
            ExecuteScalar(connection, transaction,
                "SELECT COUNT(*) FROM installment_schedule WHERE company_id = @company AND installment_id = @plan AND status <> 'Paid'",
                ("@company", companyCode), ("@plan", planId)),
            CultureInfo.InvariantCulture);
        using var planUpdate = CreateCommand(connection, transaction,
            $@"UPDATE installments
               SET status = @status, updated_by = @actor, updated_at = CURRENT_TIMESTAMP
               WHERE company_id = @company AND id = @plan AND status <> 'Cancelled' AND is_deleted = {deletedValue}");
        Add(planUpdate, "@status", remainingRows == 0 ? InstallmentStatuses.Completed : InstallmentStatuses.Active);
        Add(planUpdate, "@actor", actor.Trim());
        Add(planUpdate, "@company", companyCode);
        Add(planUpdate, "@plan", planId);
        planUpdate.ExecuteNonQuery();
    }

    public static Guid ReverseInTransaction(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid journalEntryId, string userId, string? details = null)
    {
        var prov = NormalizeProvider(provider);
        var hasLineBase = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entry_lines", "base_debit");
        var hasHeaderBase = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entries", "base_currency_code");
        string companyIdText;
        DateOnly entryDate;
        string description;
        string periodId;
        string? referenceNumber;
        string currencyCode;
        decimal exchangeRate;
        int status;
        string? sourceType, sourceId, sourceNo;
        string? baseCurrencyCode = null;
        using (var header = CreateCommand(connection, transaction,
            "SELECT company_id, entry_date, description, status, fiscal_period_id, reference_number, currency_code, exchange_rate, source_doc_type, source_doc_id, source_doc_no"
            + (hasHeaderBase ? ", base_currency_code" : "")
            + " FROM journal_entries WHERE journal_entry_id = @id"))
        {
            Add(header, "@id", FormatGuid(prov, journalEntryId));
            using var reader = header.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("Journal entry was not found.");
            companyIdText = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!;
            entryDate = prov == "PostgreSQL"
                ? reader.GetFieldValue<DateOnly>(1)
                : DateOnly.Parse(Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
            description = reader.GetString(2);
            status = Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture);
            periodId = reader.IsDBNull(4) ? string.Empty : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture)!;
            referenceNumber = reader.IsDBNull(5) ? null : reader.GetString(5);
            currencyCode = reader.GetString(6);
            exchangeRate = Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture);
            sourceType = reader.IsDBNull(8) ? null : reader.GetString(8);
            sourceId = reader.IsDBNull(9) ? null : reader.GetString(9);
            sourceNo = reader.IsDBNull(10) ? null : reader.GetString(10);
            if (hasHeaderBase)
                baseCurrencyCode = reader.IsDBNull(11) ? null : reader.GetString(11);
        }
        if ((string.Equals(sourceType, "RCV", StringComparison.OrdinalIgnoreCase)
                || string.Equals(sourceType, "PAY", StringComparison.OrdinalIgnoreCase))
            && (referenceNumber?.StartsWith("INS:", StringComparison.Ordinal) == true
                || referenceNumber?.StartsWith("INS-RETURN:", StringComparison.Ordinal) == true
                || referenceNumber?.StartsWith("INS-RETURN-CANCEL:", StringComparison.Ordinal) == true))
            throw new InvalidOperationException(
                "Installment receipt, refund, and refund-cancellation vouchers cannot be directly reversed. Post a separate opposite customer voucher referencing the original voucher number.");
        if (status != 1)
            throw new InvalidOperationException("Only an existing posted journal entry can be reversed.");
        if (string.IsNullOrWhiteSpace(periodId))
            throw new InvalidOperationException("The source journal has no fiscal period. Assign it to a valid period before reversal.");
        var companyId = Guid.Parse(companyIdText);
        var openPredicate = prov == "PostgreSQL" ? "fy.is_closed = false" : "fy.is_closed = 0";
        using (var periodCheck = CreateCommand(connection, transaction,
            "SELECT COUNT(*) FROM fiscal_periods fp JOIN fiscal_years fy ON fy.fiscal_year_id=fp.fiscal_year_id WHERE fp.fiscal_period_id=@period AND fp.company_id=@company AND fp.status='OPEN' AND " + openPredicate))
        {
            Add(periodCheck, "@period", prov == "PostgreSQL" ? (object)Guid.Parse(periodId) : periodId);
            Add(periodCheck, "@company", prov == "PostgreSQL" ? (object)companyId : companyIdText);
            if (Convert.ToInt64(periodCheck.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("The original fiscal period is closed. Reversal in a closed period is blocked; use an approved open-period adjustment workflow.");
        }

        var sourceLines = new List<CostLine>();
        var sourceBase = new List<(decimal BaseDebit, decimal BaseCredit)>();
        using (var lines = CreateCommand(connection, transaction,
            "SELECT l.line_number, l.account_id, a.account_code, l.debit, l.credit, l.cost_center, l.note, COALESCE(a.cost_required, 0)"
            + (hasLineBase ? ", l.base_debit, l.base_credit" : "")
            + " FROM journal_entry_lines l LEFT JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = @company WHERE l.journal_entry_id = @id ORDER BY l.line_number"))
        {
            Add(lines, "@company", FormatGuid(prov, companyId));
            Add(lines, "@id", FormatGuid(prov, journalEntryId));
            using var reader = lines.ExecuteReader();
            while (reader.Read())
            {
                sourceLines.Add(new CostLine(
                    Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Guid.Parse(Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!),
                    reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                    Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture)));
                // note (index 6) is not needed for the reversal lines beyond mirroring; read below via second pass is avoided — note is mirrored from this reader:
                sourceLines[^1] = sourceLines[^1] with { Note = reader.IsDBNull(6) ? null : reader.GetString(6) };
                // Step 7: the reversal mirrors the STORED base amounts
                // (swapped), never a recomputation at today's rate — the
                // pair nets to zero in base exactly, even if the master
                // rate has moved since the original posting. Legacy rows
                // the 062 backfill could not reach fall back to the
                // header rate.
                if (hasLineBase)
                {
                    var line = sourceLines[^1];
                    sourceBase.Add((
                        reader.IsDBNull(8) ? FxRates.ToBase(line.Debit, exchangeRate) : Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
                        reader.IsDBNull(9) ? FxRates.ToBase(line.Credit, exchangeRate) : Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture)));
                }
            }
        }
        if (sourceLines.Count < 2 || sourceLines.Sum(x => x.Debit) <= 0 || sourceLines.Sum(x => x.Debit) != sourceLines.Sum(x => x.Credit))
            throw new InvalidOperationException("The source journal is not balanced and cannot be reversed safely.");

        var reversalId = Guid.NewGuid();
        var reversalDescription = $"Reversal: {description}";
        if (reversalDescription.Length > 500) reversalDescription = reversalDescription[..500];
        using (var insert = CreateCommand(connection, transaction,
            hasHeaderBase
                ? "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, reversal_of_entry_id, fiscal_period_id, reference_number, currency_code, exchange_rate, document_number, source_doc_type, source_doc_id, source_doc_no, base_currency_code) VALUES (@id, @company, @date, @description, 0, @actor, @source, @period, @reference, @currency, @rate, @documentNumber, @sourceType, @sourceId, @sourceNo, @baseCurrency)"
                : "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, reversal_of_entry_id, fiscal_period_id, reference_number, currency_code, exchange_rate, document_number, source_doc_type, source_doc_id, source_doc_no) VALUES (@id, @company, @date, @description, 0, @actor, @source, @period, @reference, @currency, @rate, @documentNumber, @sourceType, @sourceId, @sourceNo)"))
        {
            Add(insert, "@id", FormatGuid(prov, reversalId));
            Add(insert, "@company", prov == "PostgreSQL" ? (object)companyId : companyIdText);
            Add(insert, "@date", prov == "PostgreSQL" ? (object)entryDate : entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(insert, "@description", reversalDescription);
            Add(insert, "@actor", userId.Trim());
            Add(insert, "@source", FormatGuid(prov, journalEntryId));
            Add(insert, "@period", prov == "PostgreSQL" ? (object)Guid.Parse(periodId) : periodId);
            Add(insert, "@reference", (object?)referenceNumber ?? DBNull.Value);
            Add(insert, "@currency", currencyCode);
            Add(insert, "@rate", exchangeRate);
            Add(insert, "@documentNumber", SequenceAllocator.AllocateJournalNumber(
                connection, transaction, prov == "PostgreSQL", companyId, periodId));
            Add(insert, "@sourceType", (object?)sourceType ?? DBNull.Value);
            Add(insert, "@sourceId", (object?)sourceId ?? DBNull.Value);
            Add(insert, "@sourceNo", (object?)sourceNo ?? DBNull.Value);
            if (hasHeaderBase)
                Add(insert, "@baseCurrency", (object?)baseCurrencyCode ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }

        var lineNumber = 0;
        var reversalSnapshots = new List<CostLine>();
        foreach (var line in sourceLines)
        {
            lineNumber++;
            using var insertLine = CreateCommand(connection, transaction,
                hasLineBase
                    ? "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note, base_debit, base_credit, exchange_rate) VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note, @baseDebit, @baseCredit, @rate)"
                    : "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note) VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note)");
            Add(insertLine, "@id", FormatGuid(prov, reversalId));
            Add(insertLine, "@line", lineNumber);
            Add(insertLine, "@account", FormatGuid(prov, line.AccountId));
            Add(insertLine, "@debit", line.Credit);
            Add(insertLine, "@credit", line.Debit);
            Add(insertLine, "@costCenter", (object?)line.CostCenter ?? DBNull.Value);
            Add(insertLine, "@note", (object?)line.Note ?? DBNull.Value);
            if (hasLineBase)
            {
                var source = sourceBase[lineNumber - 1];
                Add(insertLine, "@baseDebit", source.BaseCredit);
                Add(insertLine, "@baseCredit", source.BaseDebit);
                Add(insertLine, "@rate", exchangeRate);
            }
            insertLine.ExecuteNonQuery();
            reversalSnapshots.Add(new CostLine(lineNumber, line.AccountId, line.AccountCode, line.Credit, line.Debit, line.CostCenter, line.CostRequired));
        }

        using (var postReversal = CreateCommand(connection, transaction,
            "UPDATE journal_entries SET status = 1, posted_by = @actor, posted_at = CURRENT_TIMESTAMP WHERE journal_entry_id = @id AND status = 0"))
        {
            Add(postReversal, "@actor", userId.Trim());
            Add(postReversal, "@id", FormatGuid(prov, reversalId));
            if (postReversal.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Reversal journal could not be posted under fiscal-period controls.");
        }
        using (var updateOriginal = CreateCommand(connection, transaction,
            "UPDATE journal_entries SET status = 2, reversed_by = @actor, reversed_at = CURRENT_TIMESTAMP WHERE journal_entry_id = @id AND status = 1"))
        {
            Add(updateOriginal, "@actor", userId.Trim());
            Add(updateOriginal, "@id", FormatGuid(prov, journalEntryId));
            if (updateOriginal.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Journal entry changed while reversal was being created.");
        }

        ApplyCostCenters(connection, transaction, prov, companyId, reversalId, entryDate,
            reversalSnapshots, enforceValidation: false);

        if (PartyLedger.TableExists(connection, transaction, prov, "journal_entry_classifications"))
        {
            using var classificationCopy = CreateCommand(connection, transaction, """
                INSERT INTO journal_entry_classifications
                    (journal_entry_id, company_id, source_kind, transaction_nature, report_class,
                     affects_profit_loss, included_in_sales_report, included_in_purchases_report, is_settlement,
                     settlement_source_type, settlement_source_id, settlement_source_number)
                SELECT @reversalId, company_id, source_kind, transaction_nature, report_class,
                       affects_profit_loss, included_in_sales_report, included_in_purchases_report, is_settlement,
                       settlement_source_type, settlement_source_id, settlement_source_number
                FROM journal_entry_classifications
                WHERE company_id = @company AND journal_entry_id = @sourceId
                """);
            Add(classificationCopy, "@reversalId", FormatGuid(prov, reversalId));
            Add(classificationCopy, "@company", FormatGuid(prov, companyId));
            Add(classificationCopy, "@sourceId", FormatGuid(prov, journalEntryId));
            classificationCopy.ExecuteNonQuery();
        }

        AddAudit(connection, transaction, prov, journalEntryId, 3, userId, details ?? $"Reversed by journal {reversalId:D}");
        AddAudit(connection, transaction, prov, reversalId, 2, userId, $"Reversal of journal {journalEntryId:D}");

        // Step 4 settlement symmetry: a cash voucher's party_ledger
        // settlement rows carry the journal entry id (migration 061);
        // reversing the voucher mirrors them in this same transaction so
        // the party balance restores exactly. Documents that reverse via
        // return documents have no journal-linked rows and are untouched.
        PartyLedger.MirrorForJournalReversal(connection, transaction, prov,
            companyId, journalEntryId, reversalId,
            entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), userId);
        SyncInstallmentScheduleFromReceipt(connection, transaction, prov, journalEntryId, userId, reversing: true);
        return reversalId;
    }

    // ------------------------------------------------------------------
    // Cost-center validation + splits (J-3) — shared with JournalRepository
    // ------------------------------------------------------------------

    /// <summary>One journal line as the cost-center engine sees it.</summary>
    public sealed record CostLine(
        int LineNumber, Guid AccountId, string AccountCode,
        decimal Debit, decimal Credit, string? CostCenter, bool CostRequired)
    {
        public string? Note { get; init; }
    }

    /// <summary>
    /// Validates cost centers and records journal_line_cost_splits inside
    /// the caller's transaction. J-3 rules (enforceValidation = true):
    /// - a line whose account is flagged cost_required MUST carry a cost
    ///   center (ACC-5010);
    /// - a cost-center code matching NO master row fails the posting
    ///   (ACC-5009) — the pre-Step-3 free-text escape is closed;
    /// - a group or inactive center fails (ACC-5008), and an allocation
    ///   that does not total 100 or targets a non-leaf fails (ACC-5007) —
    ///   unchanged from Phase A2;
    /// - a valid allocation splits the line amounts exactly across its
    ///   targets; otherwise the line maps 100% to its own leaf center.
    /// With enforceValidation = false (reversals mirroring an already
    /// posted entry) nothing is blocked and unknown centers simply record
    /// no split, preserving the pre-Step-3 reversal behavior.
    /// Cost centers are keyed by company CODE in the master tables; the
    /// journal world keys by company Guid, resolved through companies.
    /// </summary>
    public static void ApplyCostCenters(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, Guid journalEntryId, DateOnly entryDate,
        IReadOnlyList<CostLine> lines, bool enforceValidation)
    {
        var prov = NormalizeProvider(provider);
        var boolTrue = prov == "PostgreSQL" ? "true" : "1";
        var boolFalse = prov == "PostgreSQL" ? "false" : "0";

        string? companyCode;
        using (var company = CreateCommand(connection, transaction,
            "SELECT company_code FROM companies WHERE company_id = @company"))
        {
            Add(company, "@company", FormatGuid(prov, companyId));
            var value = company.ExecuteScalar();
            companyCode = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        if (string.IsNullOrWhiteSpace(companyCode))
            return;

        using (var clear = CreateCommand(connection, transaction,
            "DELETE FROM journal_line_cost_splits WHERE journal_entry_id = @id"))
        {
            Add(clear, "@id", FormatGuid(prov, journalEntryId));
            clear.ExecuteNonQuery();
        }

        void InsertSplit(int lineNumber, string centerId, string centerCode, decimal percentage, decimal debitShare, decimal creditShare)
        {
            using var insert = CreateCommand(connection, transaction,
                "INSERT INTO journal_line_cost_splits (id, company_id, journal_entry_id, line_number, cost_center_id, cost_center_code, percentage, debit_amount, credit_amount) VALUES (@id, @company, @entry, @line, @center, @code, @pct, @debit, @credit)");
            Add(insert, "@id", FormatGuid(prov, Guid.NewGuid()));
            Add(insert, "@company", companyCode);
            Add(insert, "@entry", FormatGuid(prov, journalEntryId));
            Add(insert, "@line", lineNumber);
            Add(insert, "@center", prov == "PostgreSQL" ? (object)Guid.Parse(centerId) : centerId);
            Add(insert, "@code", centerCode);
            Add(insert, "@pct", percentage);
            Add(insert, "@debit", debitShare);
            Add(insert, "@credit", creditShare);
            insert.ExecuteNonQuery();
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.CostCenter))
            {
                if (enforceValidation && line.CostRequired)
                    throw new AppError(ErrorCodes.CostCenterRequired,
                        $"Account '{line.AccountCode}' requires a cost center; the journal line has none.", line.AccountCode);
                continue;
            }
            var code = line.CostCenter.Trim();

            string centerId;
            bool isGroup, isActive;
            bool found;
            using (var center = CreateCommand(connection, transaction,
                $"SELECT id, is_group, is_active FROM cost_centers WHERE company_id = @company AND code = @code AND is_deleted = {boolFalse}"))
            {
                Add(center, "@company", companyCode);
                Add(center, "@code", code);
                using var reader = center.ExecuteReader();
                found = reader.Read();
                if (!found)
                {
                    centerId = string.Empty; isGroup = false; isActive = false;
                }
                else
                {
                    centerId = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!;
                    isGroup = Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
                    isActive = Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture);
                }
            }
            if (!found)
            {
                if (enforceValidation)
                    throw new AppError(ErrorCodes.CostCenterUnknown,
                        $"Cost center '{code}' does not match any active cost center for this company and cannot be posted.", code);
                continue; // reversal mirror: legacy free-text, no split
            }

            string? allocationId = null;
            using (var allocation = CreateCommand(connection, transaction,
                $"""
                SELECT a.id FROM cost_center_allocations a
                JOIN cost_centers main ON main.id = a.main_cost_center_id
                WHERE a.company_id = @company AND main.code = @code
                  AND a.is_active = {boolTrue} AND a.is_deleted = {boolFalse} AND main.is_deleted = {boolFalse}
                  AND a.valid_from <= @date
                ORDER BY a.valid_from DESC LIMIT 1
                """))
            {
                Add(allocation, "@company", companyCode);
                Add(allocation, "@code", code);
                Add(allocation, "@date", entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                var value = allocation.ExecuteScalar();
                allocationId = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
            }

            var allocationApplied = false;
            if (allocationId is not null)
            {
                var targets = new List<(string Id, string Code, decimal Percentage, bool Valid)>();
                using (var loadTargets = CreateCommand(connection, transaction,
                    """
                    SELECT c.id, c.code, l.percentage, c.is_group, c.is_active, c.is_deleted
                    FROM cost_center_allocation_lines l
                    JOIN cost_centers c ON c.id = l.cost_center_id
                    WHERE l.allocation_id = @allocation
                    """))
                {
                    Add(loadTargets, "@allocation", prov == "PostgreSQL" ? (object)Guid.Parse(allocationId) : allocationId);
                    using var reader = loadTargets.ExecuteReader();
                    while (reader.Read())
                    {
                        var targetIsGroup = Convert.ToBoolean(reader.GetValue(3), CultureInfo.InvariantCulture);
                        var targetIsActive = Convert.ToBoolean(reader.GetValue(4), CultureInfo.InvariantCulture);
                        var targetIsDeleted = Convert.ToBoolean(reader.GetValue(5), CultureInfo.InvariantCulture);
                        targets.Add((Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!,
                            reader.GetString(1),
                            Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                            !targetIsGroup && targetIsActive && !targetIsDeleted));
                    }
                }

                var totalPercentage = targets.Sum(t => t.Percentage);
                var allocationValid = targets.Count > 0
                    && targets.All(t => t.Valid)
                    && Math.Abs(totalPercentage - 100m) <= 0.01m;
                if (!allocationValid)
                {
                    if (enforceValidation)
                        throw new AppError(ErrorCodes.CostCenterAllocationInvalid,
                            $"The allocation for cost center '{code}' is invalid: its percentages must total 100 and every target must be an active leaf cost center.", code);
                }
                else
                {
                    var ordered = targets.OrderByDescending(t => t.Percentage).ToList();
                    var debitAssigned = 0m;
                    var creditAssigned = 0m;
                    for (var i = 1; i < ordered.Count; i++)
                    {
                        var target = ordered[i];
                        var debitShare = Math.Round(line.Debit * target.Percentage / 100m, 4, MidpointRounding.AwayFromZero);
                        var creditShare = Math.Round(line.Credit * target.Percentage / 100m, 4, MidpointRounding.AwayFromZero);
                        debitAssigned += debitShare;
                        creditAssigned += creditShare;
                        InsertSplit(line.LineNumber, target.Id, target.Code, target.Percentage, debitShare, creditShare);
                    }
                    var largest = ordered[0];
                    InsertSplit(line.LineNumber, largest.Id, largest.Code, largest.Percentage,
                        line.Debit - debitAssigned, line.Credit - creditAssigned);
                    allocationApplied = true;
                }
            }

            if (allocationApplied)
                continue;

            if (enforceValidation && (isGroup || !isActive))
                throw new AppError(ErrorCodes.CostCenterNotLeaf,
                    $"Cost center '{code}' is a group or inactive cost center and cannot receive postings.", code);

            InsertSplit(line.LineNumber, centerId, code, 100m, line.Debit, line.Credit);
        }
    }

    /// <summary>Resolves an account code to its Guid + cost_required flag
    /// against the canonical chart; ACC-5011 when missing / inactive /
    /// deleted / not postable.</summary>
    public static (Guid AccountId, bool CostRequired) ResolveAccount(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string accountCode)
    {
        var trimmedCode = accountCode.Trim();
        if (trimmedCode.StartsWith("@ROLE|", StringComparison.OrdinalIgnoreCase))
        {
            var parts = trimmedCode.Split('|');
            if (parts.Length != 5)
                throw new ArgumentException("Invalid operational account reference.", nameof(accountCode));
            var resolvedCode = ResolveAccountCodeByRole(connection, transaction, provider, companyId,
                parts[1], parts[2], parts[3], parts[4]);
            return ResolveAccount(connection, transaction, provider, companyId, resolvedCode);
        }

        var prov = NormalizeProvider(provider);
        var activePredicate = prov == "PostgreSQL"
            ? "is_active=true AND is_deleted=false AND is_postable=true"
            : "is_active=1 AND is_deleted=0 AND is_postable=1";
        using var command = CreateCommand(connection, transaction,
            $"SELECT account_id, COALESCE(cost_required, 0) FROM chart_of_accounts WHERE company_id=@company AND account_code=@code AND {activePredicate}");
        Add(command, "@company", FormatGuid(prov, companyId));
        Add(command, "@code", accountCode.Trim());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new AppError(ErrorCodes.DocumentPostingAccountMissing,
                $"Document posting account '{accountCode.Trim()}' is missing, inactive, deleted, or not postable for this company.", accountCode.Trim());
        return (Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!),
            Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture));
    }

    /// <summary>Resolves a code only when a postable account exists;
    /// otherwise null (used for the OPTIONAL tax leg: the seeded charts
    /// carry the VAT codes as non-postable group accounts, so tax is
    /// split out only when the company configured a postable tax
    /// account — otherwise the tax stays inside the revenue/purchase
    /// leg, exactly as the pre-Step-3 totals did).</summary>
    public static Guid? TryResolveAccount(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string accountCode)
    {
        try { return ResolveAccount(connection, transaction, provider, companyId, accountCode).AccountId; }
        catch (AppError ex) when (ex.Code == ErrorCodes.DocumentPostingAccountMissing) { return null; }
    }

    /// <summary>
    /// Resolves a company's configured operational account role. New chart templates
    /// use account_role so posting does not depend on one universal account number.
    /// A legacy code is accepted only when its account type and name still match.
    /// </summary>
    public static string? TryResolveAccountCodeByRole(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string accountRole, string fallbackCode,
        string expectedAccountType, string legacyNameContains)
    {
        if (string.IsNullOrWhiteSpace(accountRole))
            throw new ArgumentException("An operational account role is required.", nameof(accountRole));

        var prov = NormalizeProvider(provider);
        var role = accountRole.Trim().ToUpperInvariant();
        var type = expectedAccountType.Trim().ToUpperInvariant();

        using (var roleCommand = CreateCommand(connection, transaction, """
            SELECT account_code
            FROM chart_of_accounts
            WHERE company_id = @company
              AND UPPER(COALESCE(account_role, '')) = @role
              AND UPPER(COALESCE(account_type, '')) = @type
              AND is_postable = TRUE
              AND is_active = TRUE
              AND CAST(is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY account_code;
            """))
        {
            Add(roleCommand, "@company", FormatGuid(prov, companyId));
            Add(roleCommand, "@role", role);
            Add(roleCommand, "@type", type);
            using var reader = roleCommand.ExecuteReader();
            if (reader.Read())
            {
                var code = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
                if (reader.Read())
                    throw new InvalidOperationException(
                        $"Operational account role '{role}' is assigned to more than one active posting account.");
                return code;
            }
        }

        if (string.IsNullOrWhiteSpace(fallbackCode) || string.IsNullOrWhiteSpace(legacyNameContains))
            return null;

        using var fallbackCommand = CreateCommand(connection, transaction, """
            SELECT account_code
            FROM chart_of_accounts
            WHERE company_id = @company
              AND account_code = @code
              AND UPPER(COALESCE(account_type, '')) = @type
              AND (COALESCE(account_role, '') = '' OR UPPER(account_role) = @role)
              AND (
                    LOWER(COALESCE(account_name, '')) LIKE @name
                    OR UPPER(TRIM(COALESCE(account_name, ''))) = @legacy_alias
                  )
              AND is_postable = TRUE
              AND is_active = TRUE
              AND CAST(is_deleted AS TEXT) IN ('0', 'false')
            LIMIT 1;
            """);
        Add(fallbackCommand, "@company", FormatGuid(prov, companyId));
        Add(fallbackCommand, "@code", fallbackCode.Trim());
        Add(fallbackCommand, "@type", type);
        Add(fallbackCommand, "@role", role);
        Add(fallbackCommand, "@name", "%" + legacyNameContains.Trim().ToLowerInvariant() + "%");
        // Older charts and test fixtures commonly label the COGS control
        // simply "COGS". Accept the exact operational role label as a
        // guarded legacy alias while retaining the code, type, status,
        // and postability checks above.
        Add(fallbackCommand, "@legacy_alias", role);
        var fallback = fallbackCommand.ExecuteScalar();
        return fallback is null or DBNull
            ? null
            : Convert.ToString(fallback, CultureInfo.InvariantCulture);
    }

    public static string ResolveAccountCodeByRole(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string accountRole, string fallbackCode,
        string expectedAccountType, string legacyNameContains)
    {
        var code = TryResolveAccountCodeByRole(connection, transaction, provider, companyId,
            accountRole, fallbackCode, expectedAccountType, legacyNameContains);
        if (!string.IsNullOrWhiteSpace(code))
            return code;

        throw new AppError(ErrorCodes.DocumentPostingAccountMissing,
            $"No active postable account is assigned the operational role '{accountRole}', and no compatible legacy account '{fallbackCode}' exists.",
            accountRole, fallbackCode);
    }

    /// <summary>
    /// The ONE per-customer settlement-account resolver (Stage 2 sales):
    /// the customer's configured <c>parties.gl_account_code</c> when it
    /// resolves to a postable chart account, otherwise the receivables
    /// control account (1201) when no account is configured. A configured
    /// code that is missing / inactive / deleted / not postable — or
    /// ambiguous across duplicate party rows — refuses with SAL-7031
    /// instead of silently posting to 1201, so a customer whose card
    /// names its own account can never drift onto the control account.
    /// Party identity is the stable ledger id (falling back to the party
    /// code only when no ledger id is carried); a document whose party
    /// has no card row keeps the historical 1201 behavior. Runs inside
    /// the caller's transaction on both providers.
    /// </summary>
    public static string ResolveCustomerAccount(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string? companyCode, long? partyLedgerId, string? partyCode)
    {
        var prov = NormalizeProvider(provider);
        if ((partyLedgerId is null or <= 0) && string.IsNullOrWhiteSpace(partyCode))
            return GlAccounts.Receivable;
        if (!PartyLedger.TableExists(connection, transaction, prov, "parties")
            || !PartyLedger.ColumnExists(connection, transaction, prov, "parties", "gl_account_code"))
            return GlAccounts.Receivable;

        var code = string.IsNullOrWhiteSpace(companyCode)
            ? PartyLedger.ResolveCompanyCode(connection, transaction, prov, companyId.ToString("D"))
            : companyCode.Trim();
        var hasLedgerId = PartyLedger.ColumnExists(connection, transaction, prov, "parties", "ledger_id");
        var identity = partyLedgerId is > 0 && hasLedgerId
            ? "ledger_id = @party"
            : "code = @partyCode";
        var configured = new List<string>();
        using (var command = CreateCommand(connection, transaction,
            $"""
            SELECT gl_account_code FROM parties
            WHERE kind = 'C' AND {PartyLedger.NotDeleted(prov)}
              AND (company_id = @companyCode OR CAST(company_id AS TEXT) = @companyGuid)
              AND {identity}
            """))
        {
            Add(command, "@companyCode", code);
            Add(command, "@companyGuid", companyId.ToString("D"));
            if (partyLedgerId is > 0 && hasLedgerId)
                Add(command, "@party", partyLedgerId.Value);
            else
                Add(command, "@partyCode", (partyCode ?? string.Empty).Trim());
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0))
                {
                    var value = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)?.Trim();
                    if (!string.IsNullOrWhiteSpace(value))
                        configured.Add(value);
                }
            }
        }
        if (configured.Count == 0)
            return GlAccounts.Receivable;
        var distinct = configured.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count != 1
            || TryResolveAccount(connection, transaction, prov, companyId, distinct[0]) is null)
            throw new AppError(ErrorCodes.CustomerSettlementAccountInvalid,
                $"The customer's settlement account '{distinct[0]}' is not a postable chart account. Fix the account on the customer card before posting.",
                distinct[0]);
        return distinct[0];
    }

    /// <summary>
    /// Resolves a free-text header account field (party_account_name /
    /// goods_account_name) to exactly one postable chart account code, or
    /// null when the text is blank or does not match exactly one account.
    /// Accepts the "code - name" display form, a bare code, an exact
    /// account name (either language), a unique partial match, and the
    /// legacy "Cash Account" / "Bank Account" labels. This is the shared
    /// form of the resolver the native invoice path always used, so the
    /// chain path honors header accounts identically.
    /// </summary>
    public static string? ResolveHeaderAccount(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var prov = NormalizeProvider(provider);
        var needle = text.Trim();
        var separatorIndex = needle.IndexOf(" - ", StringComparison.Ordinal);
        var isLegacyCashLabel = string.Equals(needle, "Cash Account", StringComparison.OrdinalIgnoreCase);
        var isLegacyBankLabel = string.Equals(needle, "Bank Account", StringComparison.OrdinalIgnoreCase);
        var displayCode = isLegacyCashLabel ? GlAccounts.Cash
            : isLegacyBankLabel ? GlAccounts.Bank
            : separatorIndex >= 0 ? needle[..separatorIndex].Trim() : needle;
        var postable = prov == "PostgreSQL" ? "is_postable = TRUE" : "is_postable = 1";
        var active = prov == "PostgreSQL" ? "is_active = TRUE" : "is_active = 1";
        var notDeleted = prov == "PostgreSQL" ? "is_deleted = FALSE" : "is_deleted = 0";
        var candidates = new List<(string Code, string Name, string NameAr)>();
        using (var command = CreateCommand(connection, transaction,
            $"""
            SELECT account_code, account_name, COALESCE(name, '')
            FROM chart_of_accounts
            WHERE CAST(company_id AS TEXT) = @company AND {postable} AND {active} AND {notDeleted}
            ORDER BY account_code
            """))
        {
            Add(command, "@company", companyId.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                candidates.Add((
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty));
            }
        }
        var exactByDisplayCode = candidates.Where(a =>
            string.Equals(a.Code, displayCode, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exactByDisplayCode.Count == 1)
            return exactByDisplayCode[0].Code;
        if (exactByDisplayCode.Count > 1)
            return null;

        if (isLegacyCashLabel || isLegacyBankLabel)
        {
            var term = isLegacyCashLabel ? "cash" : "bank";
            var arabicTerms = isLegacyCashLabel
                ? new[] { "\u0635\u0646\u062F\u0648\u0642", "\u0646\u0642\u062F\u064A\u0629" }
                : new[] { "\u0628\u0646\u0643", "\u0645\u0635\u0631\u0641" };
            var legacyMatches = candidates.Where(a =>
                a.NameAr.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                a.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                arabicTerms.Any(arabicTerm =>
                    a.NameAr.Contains(arabicTerm, StringComparison.OrdinalIgnoreCase) ||
                    a.Name.Contains(arabicTerm, StringComparison.OrdinalIgnoreCase))).ToList();
            return legacyMatches.Count == 1 ? legacyMatches[0].Code : null;
        }

        var exact = candidates.Where(a =>
            string.Equals(a.Code, needle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.Name, needle, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(a.NameAr, needle, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1)
            return exact[0].Code;
        if (exact.Count > 1)
            return null;
        var partial = candidates.Where(a =>
            a.Code.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            a.Name.Contains(needle, StringComparison.OrdinalIgnoreCase) ||
            a.NameAr.Contains(needle, StringComparison.OrdinalIgnoreCase)).ToList();
        return partial.Count == 1 ? partial[0].Code : null;
    }

    // ------------------------------------------------------------------
    // Internals
    // ------------------------------------------------------------------

    private sealed record ResolvedLine(
        Guid AccountId, string AccountCode, decimal Debit, decimal Credit,
        string? CostCenter, string? Note, bool CostRequired);

    private static List<GlLineRequest> Aggregate(IReadOnlyList<GlLineRequest> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var map = new Dictionary<(string Code, string? Cc, bool IsDebit), GlLineRequest>();
        var order = new List<(string, string?, bool)>();
        foreach (var line in lines)
        {
            if (line.Debit < 0 || line.Credit < 0 || (line.Debit > 0 && line.Credit > 0))
                throw new ArgumentException("A GL line cannot be negative or carry both debit and credit.");
            if (line.Debit == 0 && line.Credit == 0) continue;
            var isDebit = line.Debit > 0;
            var key = (line.AccountCode.Trim(), string.IsNullOrWhiteSpace(line.CostCenter) ? null : line.CostCenter.Trim(), isDebit);
            if (!map.TryGetValue(key, out var existing))
            {
                map[key] = line;
                order.Add(key);
            }
            else
            {
                map[key] = isDebit
                    ? existing with { Debit = existing.Debit + line.Debit }
                    : existing with { Credit = existing.Credit + line.Credit };
            }
        }
        return order.Select(k => map[k]).ToList();
    }

    /// <summary>
    /// Operations fixing/lock date guard (migration 144
    /// company_options; docs/ALAMEEN_OPTIONS_STUDY.md): refuses
    /// posting for entry dates before the company lock date
    /// (minus grace days) with ACC-5031. A manager actor (the
    /// admin user or a SYS.ADMIN holder) bypasses only when the
    /// company option does not enforce the lock on the manager.
    /// Companies without a lock date (or without migration 144
    /// applied yet) post exactly as before.
    /// </summary>
    public static void EnsureOpsLock(
        DbConnection connection, DbTransaction? transaction, string prov,
        Guid companyId, DateOnly entryDate, string? actor)
    {
        DateOnly? lockDate;
        int graceDays;
        bool enforceManager;
        try
        {
            // company_options is keyed by company CODE (the
            // CoOptSvc/PrintSetSvc convention); resolve it from
            // the posting company id.
            var companyKey = FormatGuid(prov, companyId)?.ToString() ?? string.Empty;
            using (var codeCmd = CreateCommand(connection, transaction,
                       "SELECT company_code FROM companies WHERE company_id=@guid"))
            {
                Add(codeCmd, "@guid", companyKey);
                var code = codeCmd.ExecuteScalar();
                if (code is not null and not DBNull)
                    companyKey = Convert.ToString(code, CultureInfo.InvariantCulture) ?? companyKey;
            }
            using var cmd = CreateCommand(connection, transaction,
                "SELECT ops_lock_date, ops_lock_grace_days, ops_lock_enforce_manager FROM company_options WHERE company_id=@company");
            Add(cmd, "@company", companyKey);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return;
            var raw = reader.GetValue(0);
            if (raw is null or DBNull) return;
            lockDate = raw switch
            {
                DateOnly d => d,
                DateTime dt => DateOnly.FromDateTime(dt),
                _ => DateOnly.TryParse(Convert.ToString(raw, CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var p) ? p : null
            };
            if (lockDate is null) return;
            graceDays = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
            var enforceRaw = reader.GetValue(2);
            enforceManager = enforceRaw is bool b ? b
                : Convert.ToInt64(enforceRaw, CultureInfo.InvariantCulture) != 0;
        }
        catch (Exception ex) when (ex.GetType().Name.Contains("Sqlite") || ex.GetType().Name.Contains("Postgres") || ex.GetType().Name.Contains("Npgsql"))
        {
            // company_options not migrated yet on this database:
            // no lock exists, posting proceeds as before.
            return;
        }

        var isManager = !enforceManager && IsManagerActor(connection, transaction, prov, companyId, actor);
        if (new OpsLock(lockDate, graceDays, enforceManager).IsLocked(entryDate, isManager))
            throw new AppError(ErrorCodes.OperationsLocked,
                $"Operations are locked before {lockDate:yyyy-MM-dd}; posting dated {entryDate:yyyy-MM-dd} is refused.",
                lockDate!.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
    }

    private static bool IsManagerActor(
        DbConnection connection, DbTransaction? transaction, string prov, Guid companyId, string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor)) return false;
        if (string.Equals(actor.Trim(), "admin", StringComparison.OrdinalIgnoreCase)) return true;
        try
        {
            using var cmd = CreateCommand(connection, transaction, """
                SELECT COUNT(*) FROM users u
                WHERE u.company_id=@company AND u.username=@actor AND (
                    EXISTS (SELECT 1 FROM user_roles ur
                            JOIN role_permissions rp ON rp.role_id=ur.role_id
                            JOIN permissions p ON p.permission_id=rp.permission_id
                            WHERE ur.user_id=u.user_id AND p.permission_code='SYS.ADMIN')
                    OR EXISTS (SELECT 1 FROM user_permissions up
                            JOIN permissions p ON p.permission_id=up.permission_id
                            WHERE up.user_id=u.user_id AND p.permission_code='SYS.ADMIN' AND up.effect=1))
                """);
            Add(cmd, "@company", FormatGuid(prov, companyId));
            Add(cmd, "@actor", actor.Trim());
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }
        catch
        {
            return false;
        }
    }

    public static string ResolveOpenPeriod(
        DbConnection connection, DbTransaction transaction, string prov, Guid companyId, DateOnly entryDate)
    {
        object entryDateValue = prov == "PostgreSQL"
            ? entryDate
            : entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        using var period = CreateCommand(connection, transaction,
            "SELECT fp.fiscal_period_id FROM fiscal_periods fp JOIN fiscal_years fy ON fy.fiscal_year_id=fp.fiscal_year_id WHERE fp.company_id=@company AND @date BETWEEN fp.start_date AND fp.end_date AND fp.status='OPEN' AND fy.is_closed=" + (prov == "PostgreSQL" ? "false" : "0"));
        Add(period, "@company", FormatGuid(prov, companyId));
        Add(period, "@date", entryDateValue);
        var value = period.ExecuteScalar();
        if (value is null || value is DBNull)
        {
            // Distinguish "no period is defined for this date" (the historic
            // refusal, kept) from "the period covering this date is closed"
            // — the latter is a catalog error that NAMES the period
            // (ACC-5021, docs/PERIOD_CLOSE_STUDY.md SS3).
            var covering = FindCoveringPeriod(connection, transaction, prov, companyId, entryDateValue);
            if (covering is not null)
                throw PeriodClosedError(covering.Value);
            throw new InvalidOperationException("No open fiscal period matches the document date and company.");
        }
        return Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }

    /// <summary>
    /// The period-close guard for posting paths that do NOT resolve a GL
    /// period (the stock engine's stock-only documents — study SS3): refuses
    /// with ACC-5021 when the date falls inside a CLOSED/LOCKED period (or a
    /// closed fiscal year). Where NO period covers the date the guard stays
    /// silent — companies that never defined fiscal years keep posting
    /// stock exactly as before; the GL resolver above keeps its stricter
    /// refusal for journal-bearing postings.
    /// </summary>
    public static void EnsureOpenPeriodForDate(
        DbConnection connection, DbTransaction? transaction, string prov, Guid companyId, DateOnly entryDate)
    {
        // Stock-only documents carry no actor here, so the ops
        // lock enforces for every poster on this path.
        EnsureOpsLock(connection, transaction, prov, companyId, entryDate, null);
        object entryDateValue = prov == "PostgreSQL"
            ? entryDate
            : entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var covering = FindCoveringPeriod(connection, transaction, prov, companyId, entryDateValue);
        if (covering is null)
            return;
        if (covering.Value.Status != "OPEN" || covering.Value.YearClosed)
            throw PeriodClosedError(covering.Value);
    }

    private readonly record struct CoveringPeriod(string Name, string StartDate, string EndDate, string Status, bool YearClosed);

    private static CoveringPeriod? FindCoveringPeriod(
        DbConnection connection, DbTransaction? transaction, string prov, Guid companyId, object entryDateValue)
    {
        using var command = CreateCommand(connection, transaction,
            "SELECT fp.period_name, fp.start_date, fp.end_date, fp.status, fy.is_closed FROM fiscal_periods fp JOIN fiscal_years fy ON fy.fiscal_year_id=fp.fiscal_year_id WHERE fp.company_id=@company AND @date BETWEEN fp.start_date AND fp.end_date ORDER BY fp.start_date");
        Add(command, "@company", FormatGuid(prov, companyId));
        Add(command, "@date", entryDateValue);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return null;
        return new CoveringPeriod(
            Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
            FormatDateValue(reader.GetValue(1)),
            FormatDateValue(reader.GetValue(2)),
            Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty,
            Convert.ToBoolean(reader.GetValue(4), CultureInfo.InvariantCulture));
    }

    private static string FormatDateValue(object value) => value switch
    {
        DateTime dt => dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
    };

    private static AppError PeriodClosedError(CoveringPeriod period)
    {
        var effectiveStatus = period.YearClosed && period.Status == "OPEN" ? "CLOSED" : period.Status;
        // AppError convention: canonical English message (identical to the
        // catalog text) + the format args the catalog resolution applies.
        return new AppError(ErrorCodes.PeriodClosedPosting,
            string.Format(CultureInfo.InvariantCulture,
                "Posting is not allowed: fiscal period {0} ({1} to {2}) is {3}.",
                period.Name, period.StartDate, period.EndDate, effectiveStatus),
            period.Name, period.StartDate, period.EndDate, effectiveStatus);
    }

    private static void AddAudit(DbConnection connection, DbTransaction transaction, string prov,
        Guid entryId, int eventType, string actor, string? details)
    {
        using var command = CreateCommand(connection, transaction,
            "INSERT INTO journal_audit_events (journal_entry_id, event_type, actor, details) VALUES (@id, @type, @actor, @details)");
        Add(command, "@id", FormatGuid(prov, entryId));
        Add(command, "@type", eventType);
        Add(command, "@actor", actor.Trim());
        Add(command, "@details", (object?)details ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    internal static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };

    internal static object FormatGuid(string prov, Guid value) => prov == "PostgreSQL" ? value : value.ToString("D");

    private static object? ExecuteScalar(
        DbConnection connection,
        DbTransaction transaction,
        string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters)
            Add(command, name, value);
        return command.ExecuteScalar();
    }

    internal static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction is not null) command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    internal static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
