using System.Data;
using System.Data.Common;
using System.Globalization;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infra;

namespace ShouTech.Infrastructure;

/// <summary>Canonical GL account codes of the seeded chart templates
/// (cod/app/src/Resources/COA/*.shc — every template carries these codes).
/// Per-item acc_* columns override the inventory / sales / COGS legs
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
    // first free inventory-family code is used: 1215 (1210 raw items,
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
    public const string SalesRevenue = "301";
    public const string SalesReturns = "302";
    // W8 (migration 103): settlement discounts + realized FX at payment
    // allocation. Every seeded template carries all four codes as
    // postable accounts (verified across cod/app/src/Resources/COA/*.shc):
    // 305 Sales Discounts (debit-balance contra revenue), 405 Purchase
    // Discounts (credit-balance), 509 Foreign Exchange Losses (expense),
    // 306 Other Income (revenue). No template carries a dedicated
    // FX-gain account, so realized FX gains credit Other Income.
    public const string SalesDiscounts = "305";
    public const string OtherIncome = "306";
    public const string PurchaseDiscounts = "405";
    public const string ForeignExchangeLosses = "509";
    public const string Cogs = "401";
    public const string Purchases = "402";
    public const string PurchaseReturns = "403";
    // Landed-cost completion (migration 108): invoice-vs-receipt price
    // variance posts here instead of Purchases (402) so PPV is separately
    // reportable. Seeded by migration 108 into existing companies and by
    // the COA templates (cod/app/src/Resources/COA/*.shc) for new ones.
    public const string PurchasePriceVariance = "415";
    // Supplier advances (migration 110, account split by migration 169):
    // a PAY- voucher flagged as an advance against a PO debits this
    // current-asset account instead of AP control (2201); allocation of
    // the advance to that PO's invoice clears it (Dr 2201 / Cr 1216).
    // 1215 is Stock Delivered But Not Billed only; the two meanings must
    // never share a code again (guarded by tests).
    public const string SupplierAdvances = "1216";
    // Customer advances (migration 165): an RCV voucher flagged as a
    // customer advance credits this current-liability account instead
    // of the receivable control (1201) — the money is owed back (goods,
    // service, or refund) until PayRecWin allocation clears it against
    // a sales invoice (Dr 2206 / Cr receivable) or a refund pays the
    // unapplied remainder out (Dr 2206 / Cr cash/bank). Carried by
    // every COA template; seeded by migration 165 into existing
    // companies that lack it.
    public const string CustomerAdvances = "2206";
    // Withholding tax (migration 114): the DEFAULT withholding payable
    // (liability) account a withholding tax rule may point at; the rule's
    // configured withholding_account_code is authoritative when set.
    // Seeded by migration 114 into existing companies and by the COA
    // templates for new ones.
    public const string WithholdingPayable = "2215";
    public const string DepreciationExpense = "505";
    // Gain on Disposal of Assets: carried by most COA templates
    // (simple/profit-centers charts lack it). Asset disposal resolves
    // it with TryResolveAccount and falls back to Other Income (306)
    // for a gain and Miscellaneous Expenses (518) for a loss; a loss
    // debits this same account when it exists (net gain/loss on
    // disposal presentation — no template carries a loss account).
    public const string GainOnDisposal = "307";
    public const string MiscellaneousExpenses = "518";
    // Card-acquirer commission (K-Net / Visa / ...): a cost of
    // collecting the sale, debited to Bank Charges (508, carried by
    // every seeded template; role BANK_CHARGES from migration 189)
    // while revenue stays gross — the fee is payable to the acquirer,
    // not consideration payable to the customer, so it is a selling
    // expense, not a sales deduction. A payment method may override
    // the account (commission_account_code in Options / payment
    // methods), e.g. to a contra-sales account where company policy
    // presents it that way.
    public const string BankCharges = "508";
    // Manufacturing (Build 058): carried by the industrial / job-orders /
    // continuous-inventory templates. The staged manufacturing posting
    // resolves each with TryResolveAccount and falls back to Inventory
    // (WIP / finished) or COGS (variance / applied overhead) on charts
    // that carry no postable account under the manufacturing code —
    // the same optional-leg pattern as the tax legs.
    public const string WorkInProgress = "1211";
    public const string FinishedGoods = "1212";
    public const string ManufacturingVariance = "406";
    public const string AppliedManufacturingOverhead = "409";
    // Party opening balances post against Retained Earnings — account
    // 2104 in every seeded COA template (app/Resources/COA/*.shc; the
    // empty template receives it from migration 175). The former "32"
    // exists in NO template, so opening balances could never post on a
    // template-seeded company. There is no dedicated opening-balance
    // account in any template; retained earnings is the standard
    // opening-equity counterpart. Charts built before this fix may
    // carry a postable legacy "32" instead: resolve through
    // GlPosting.ResolveOpeningBalanceEquity, which prefers a configured
    // code, then 2104, then the legacy code.
    public const string RetainedEarnings = "2104";
    public const string OpeningBalanceEquity = RetainedEarnings;
    public const string LegacyOpeningBalanceEquity = "32";
    // POS drawer movements (migration 180): a paid-out is a till
    // expense (Dr Miscellaneous Expenses 518 / Cr the terminal's
    // configured cash account, canonical Cash 131 fallback); a
    // paid-in float top-up debits that account against the drawer clearing
    // account 1217 until the float source is reconciled. Seeded by
    // migration 180 into existing companies and carried by the COA
    // templates for new ones.
    public const string PosDrawerClearing = "1217";
    // POS shift close (migration 185): the over/short variance posts
    // against the terminal's configured cash account (canonical
    // Cash 131 fallback) — a shortage debits Miscellaneous Expenses (518,
    // seeded by migration 180), an overage credits Other Income
    // (306, seeded by migration 185 where missing); counted cash
    // transfers to the terminal's closing account when defined.
    // Source document type PCL, source id = the session id.
    public const string PosSessionCloseSource = "PCL";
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
            CoCur.Normalize(request.CurrencyCode),
            request.EntryDate, request.ExchangeRate);
        var hasLineBase = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entry_lines", "base_debit");
        var hasHeaderBase = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entries", "base_currency_code");
        var hasProject = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entry_lines", "project_id");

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
                string.IsNullOrWhiteSpace(line.Note) ? null : line.Note.Trim(), costRequired,
                string.IsNullOrWhiteSpace(line.ProjectId) ? null : line.ProjectId.Trim()));
        }
        ValidateProjects(connection, transaction, prov, request.CompanyId,
            resolved.Select(l => l.ProjectId));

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
            Add(insert, "@currency", CoCur.ResolveOrCompany(connection, transaction, prov, request.CompanyId.ToString("D"), request.CurrencyCode));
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
                (hasLineBase
                    ? "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note, base_debit, base_credit, exchange_rate"
                    : "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note")
                + (hasProject ? ", project_id" : string.Empty)
                + (hasLineBase ? ") VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note, @baseDebit, @baseCredit, @rate" : ") VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note")
                + (hasProject ? ", @project" : string.Empty) + ")");
            Add(command, "@id", FormatGuid(prov, entryId));
            Add(command, "@line", lineNumber);
            Add(command, "@account", FormatGuid(prov, line.AccountId));
            Add(command, "@debit", line.Debit);
            Add(command, "@credit", line.Credit);
            Add(command, "@costCenter", (object?)line.CostCenter ?? DBNull.Value);
            Add(command, "@note", (object?)line.Note ?? DBNull.Value);
            if (hasProject)
                Add(command, "@project", ProjectValue(prov, line.ProjectId));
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
    /// the source is marked Reversed, source-document columns are copied
    /// to the reversal so the GL-to-document trace survives, and cost
    /// splits are recorded without re-validating master data that may
    /// have changed since the original posting. By default the reversal
    /// is posted in the source entry's (still open) fiscal period; when
    /// <paramref name="reversalDate"/> is supplied (P1: document
    /// reversals such as a goods-receipt reversal) the compensating
    /// entry is dated that day and posted into ITS open fiscal period
    /// instead of backdating into the original period — the original
    /// period may be closed by then, and a backdated reversal would
    /// rewrite a reported period. A journal under legal hold cannot be
    /// reversed at all (ARC-8607). A POS shift-close entry (PCL) may
    /// only be reversed through the session reopen, which restores
    /// the session in the same transaction; the generic journal path
    /// is refused (POS-1003) unless the caller is that reopen
    /// (<paramref name="allowPosSessionCloseReversal"/>).
    /// </summary>
    public static Guid ReverseInTransaction(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid journalEntryId, string userId, string? details = null,
        DateOnly? reversalDate = null, bool allowPosSessionCloseReversal = false,
        bool allowSettlementReversal = false)
    {
        var prov = NormalizeProvider(provider);
        var hasLineBase = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entry_lines", "base_debit");
        var hasHeaderBase = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entries", "base_currency_code");
        var hasProject = PartyLedger.ColumnExists(connection, transaction, prov, "journal_entry_lines", "project_id");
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
        if (status != 1)
            throw new InvalidOperationException("Only an existing posted journal entry can be reversed.");
        if (!allowPosSessionCloseReversal
            && string.Equals(sourceType, GlAccounts.PosSessionCloseSource, StringComparison.Ordinal))
            throw new AppError(ErrorCodes.PosSessionStateInvalid,
                "A POS shift-close journal cannot be reversed directly; reopen the POS session instead, so the session and its journal reverse together.",
                sourceNo ?? string.Empty);
        // Installment-collection and cheque journals carry schedule /
        // cheque lifecycle state that only their dedicated reversal
        // paths restore (ACC-5037); a direct journal reversal would
        // desync schedule, party ledger and allocations.
        if (!allowSettlementReversal && sourceType is not null
            && (string.Equals(sourceType, "INS", StringComparison.Ordinal)
                || sourceType.StartsWith("CHQ-", StringComparison.Ordinal)))
            throw new AppError(ErrorCodes.SettlementJournalDirectReversalBlocked,
                $"Journal '{sourceNo}' is an installment-collection or cheque entry and cannot be reversed directly.",
                sourceNo ?? string.Empty);
        if (string.IsNullOrWhiteSpace(periodId))
            throw new InvalidOperationException("The source journal has no fiscal period. Assign it to a valid period before reversal.");
        var companyId = Guid.Parse(companyIdText);
        // P1 legal hold: a held journal is frozen — reversal would
        // neutralize exactly the record the hold preserves.
        DocArchive.GuardMutation(connection, transaction, prov,
            companyIdText, DocArchive.JournalTable,
            journalEntryId.ToString("D"));
        var openPredicate = prov == "PostgreSQL" ? "fy.is_closed = false" : "fy.is_closed = 0";
        // With an explicit reversal date the compensating entry posts
        // into that date's open period (resolved below); the ORIGINAL
        // period being closed no longer blocks — that is the point of
        // not backdating. Without one, the historical rule stands.
        if (reversalDate is null || reversalDate.Value == entryDate)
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
            "SELECT l.line_number, l.account_id, a.account_code, l.debit, l.credit, l.cost_center, l.note, COALESCE(a.cost_required, FALSE)"
            + (hasLineBase ? ", l.base_debit, l.base_credit" : "")
            + (hasProject ? ", l.project_id" : "")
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
                sourceLines[^1] = sourceLines[^1] with
                {
                    Note = reader.IsDBNull(6) ? null : reader.GetString(6),
                    ProjectId = hasProject && !reader.IsDBNull(hasLineBase ? 10 : 8)
                        ? Convert.ToString(reader.GetValue(hasLineBase ? 10 : 8), CultureInfo.InvariantCulture)
                        : null
                };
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
        // Effective reversal date/period: the supplied date's open
        // period, else the source entry's own (validated open above).
        var effectiveDate = entryDate;
        var effectivePeriodId = periodId;
        if (reversalDate is DateOnly requested && requested != entryDate)
        {
            effectiveDate = requested;
            using var periodLookup = CreateCommand(connection, transaction,
                "SELECT fp.fiscal_period_id FROM fiscal_periods fp JOIN fiscal_years fy ON fy.fiscal_year_id=fp.fiscal_year_id WHERE fp.company_id=@company AND fp.status='OPEN' AND " + openPredicate
                + " AND fp.start_date <= @date AND fp.end_date >= @date ORDER BY fp.start_date LIMIT 1");
            Add(periodLookup, "@company", prov == "PostgreSQL" ? (object)companyId : companyIdText);
            Add(periodLookup, "@date", prov == "PostgreSQL" ? (object)requested : requested.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var found = periodLookup.ExecuteScalar();
            if (found is null or DBNull)
                throw new InvalidOperationException(
                    $"No open fiscal period covers the reversal date {requested:yyyy-MM-dd}. Open that period before reversing.");
            effectivePeriodId = Convert.ToString(found, CultureInfo.InvariantCulture)!;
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
            Add(insert, "@date", prov == "PostgreSQL" ? (object)effectiveDate : effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(insert, "@description", reversalDescription);
            Add(insert, "@actor", userId.Trim());
            Add(insert, "@source", FormatGuid(prov, journalEntryId));
            Add(insert, "@period", prov == "PostgreSQL" ? (object)Guid.Parse(effectivePeriodId) : effectivePeriodId);
            Add(insert, "@reference", (object?)referenceNumber ?? DBNull.Value);
            Add(insert, "@currency", currencyCode);
            Add(insert, "@rate", exchangeRate);
            Add(insert, "@documentNumber", SequenceAllocator.AllocateJournalNumber(
                connection, transaction, prov == "PostgreSQL", companyId, effectivePeriodId));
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
                (hasLineBase
                    ? "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note, base_debit, base_credit, exchange_rate"
                    : "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note")
                + (hasProject ? ", project_id" : string.Empty)
                + (hasLineBase ? ") VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note, @baseDebit, @baseCredit, @rate" : ") VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note")
                + (hasProject ? ", @project" : string.Empty) + ")");
            Add(insertLine, "@id", FormatGuid(prov, reversalId));
            Add(insertLine, "@line", lineNumber);
            Add(insertLine, "@account", FormatGuid(prov, line.AccountId));
            Add(insertLine, "@debit", line.Credit);
            Add(insertLine, "@credit", line.Debit);
            Add(insertLine, "@costCenter", (object?)line.CostCenter ?? DBNull.Value);
            Add(insertLine, "@note", (object?)line.Note ?? DBNull.Value);
            if (hasProject)
                Add(insertLine, "@project", ProjectValue(prov, line.ProjectId));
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

        ApplyCostCenters(connection, transaction, prov, companyId, reversalId, effectiveDate,
            reversalSnapshots, enforceValidation: false);

        AddAudit(connection, transaction, prov, journalEntryId, 3, userId, details ?? $"Reversed by journal {reversalId:D}");
        AddAudit(connection, transaction, prov, reversalId, 2, userId, $"Reversal of journal {journalEntryId:D}");

        // Step 4 settlement symmetry: a cash voucher's party_ledger
        // settlement rows carry the journal entry id (migration 061);
        // reversing the voucher mirrors them in this same transaction so
        // the party balance restores exactly. Documents that reverse via
        // return documents have no journal-linked rows and are untouched.
        PartyLedger.MirrorForJournalReversal(connection, transaction, prov,
            companyId, journalEntryId, reversalId,
            effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), userId);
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
        /// <summary>Project dimension (migration 226), mirrored on reversal.</summary>
        public string? ProjectId { get; init; }
    }

    /// <summary>Binds a project dimension value in the master's own
    /// type: TEXT on SQLite, uuid on PostgreSQL; null stays null.</summary>
    public static object ProjectValue(string provider, string? projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
            return DBNull.Value;
        var prov = NormalizeProvider(provider);
        return prov == "PostgreSQL" && Guid.TryParse(projectId.Trim(), out var id)
            ? id
            : projectId.Trim();
    }

    /// <summary>Resolve a human-typed project CODE (manufacturing
    /// order field) to the canonical projects.project_id the journal
    /// dimension carries. Unknown, deleted, completed or cancelled
    /// projects refuse with ACC-5038 — cost must not land on a closed
    /// project. Null/blank code resolves to null (no dimension).</summary>
    public static string? ResolveProjectIdByCode(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string? projectCode)
    {
        if (string.IsNullOrWhiteSpace(projectCode))
            return null;
        var prov = NormalizeProvider(provider);
        string? companyCode;
        using (var company = CreateCommand(connection, transaction,
            "SELECT company_code FROM companies WHERE company_id = @company"))
        {
            Add(company, "@company", FormatGuid(prov, companyId));
            var value = company.ExecuteScalar();
            companyCode = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        var notDeleted = prov == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
        using var check = CreateCommand(connection, transaction,
            $"""
            SELECT project_id FROM projects
            WHERE project_code = @code AND company_id IN (@companyCode, @guid)
              AND {notDeleted} AND status NOT IN ('Completed', 'Cancelled')
            """);
        Add(check, "@code", projectCode.Trim());
        Add(check, "@companyCode", (object?)companyCode ?? DBNull.Value);
        Add(check, "@guid", companyId.ToString("D"));
        var found = check.ExecuteScalar();
        if (found is null or DBNull)
            throw new AppError(ErrorCodes.ProjectUnknown,
                $"Project '{projectCode.Trim()}' is unknown, deleted, completed or cancelled for this company and cannot take cost.",
                projectCode.Trim());
        return Convert.ToString(found, CultureInfo.InvariantCulture);
    }

    /// <summary>Project dimension validation (migration 226): every
    /// project named on a line must be a live project of this company
    /// (projects are keyed by company CODE, the guid form is accepted
    /// too, matching BudgetRepository.CompanyKeys). An unknown or
    /// deleted project refuses the posting with ACC-5038, exactly as
    /// an unknown cost center refuses with ACC-5009. Lines without a
    /// project are untouched.</summary>
    public static void ValidateProjects(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, IEnumerable<string?> projectIds)
    {
        var prov = NormalizeProvider(provider);
        var wanted = projectIds
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (wanted.Count == 0)
            return;
        if (!PartyLedger.ColumnExists(connection, transaction, prov, "journal_entry_lines", "project_id"))
            throw new AppError(ErrorCodes.ProjectUnknown,
                $"Project '{wanted[0]}' cannot be posted before migration 226 is applied.", wanted[0]);
        string? companyCode;
        using (var company = CreateCommand(connection, transaction,
            "SELECT company_code FROM companies WHERE company_id = @company"))
        {
            Add(company, "@company", FormatGuid(prov, companyId));
            var value = company.ExecuteScalar();
            companyCode = value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        var notDeleted = prov == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
        foreach (var projectId in wanted)
        {
            if (!Guid.TryParse(projectId, out var parsed) || parsed == Guid.Empty)
                throw new AppError(ErrorCodes.ProjectUnknown,
                    $"Project '{projectId}' does not match any live project for this company and cannot be posted.", projectId);
            using var check = CreateCommand(connection, transaction,
                $"SELECT COUNT(*) FROM projects WHERE project_id = @project AND company_id IN (@code, @guid) AND {notDeleted}");
            Add(check, "@project", ProjectValue(prov, parsed.ToString("D")));
            Add(check, "@code", (object?)companyCode ?? DBNull.Value);
            Add(check, "@guid", companyId.ToString("D"));
            if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                throw new AppError(ErrorCodes.ProjectUnknown,
                    $"Project '{projectId}' does not match any live project for this company and cannot be posted.", projectId);
        }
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
        var prov = NormalizeProvider(provider);
        var activePredicate = prov == "PostgreSQL"
            ? "is_active=true AND is_deleted=false AND is_postable=true"
            : "is_active=1 AND is_deleted=0 AND is_postable=1";
        using var command = CreateCommand(connection, transaction,
            $"SELECT account_id, COALESCE(cost_required, FALSE) FROM chart_of_accounts WHERE company_id=@company AND account_code=@code AND {activePredicate}");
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

    /// <summary>Operational account roles (migration 183). Meaning lives
    /// in the role, not the number: a renumbered chart keeps posting to
    /// the account that carries the role.</summary>
    public static class Roles
    {
        public const string Cash = "CASH";
        public const string Bank = "BANK";
        public const string Receivable = "RECEIVABLE";
        public const string Inventory = "INVENTORY";
        public const string DeliveredNotBilled = "DELIVERED_NOT_BILLED";
        public const string SupplierAdvances = "SUPPLIER_ADVANCES";
        public const string WorkInProgress = "WORK_IN_PROGRESS";
        public const string FinishedGoods = "FINISHED_GOODS";
        public const string Payable = "PAYABLE";
        public const string Grni = "GRNI";
        public const string CustomerAdvances = "CUSTOMER_ADVANCES";
        public const string RetainedEarnings = "RETAINED_EARNINGS";
        public const string SalesRevenue = "SALES_REVENUE";
        public const string Cogs = "COGS";
        public const string BankCharges = "BANK_CHARGES";
    }

    /// <summary>Resolves an operational role to the postable account
    /// code carrying it. Duplicate live roles are a hard error (meaning
    /// must be unique); no role row returns null so callers fall back
    /// to the legacy canonical code. Pre-183 databases (no column)
    /// also return null.</summary>
    public static string? TryResolveAccountCodeByRole(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string role)
    {
        var prov = NormalizeProvider(provider);
        if (!PartyLedger.ColumnExists(connection, transaction, prov, "chart_of_accounts", "account_role"))
            return null;
        var activePredicate = prov == "PostgreSQL"
            ? "is_active=true AND is_deleted=false AND is_postable=true"
            : "is_active=1 AND is_deleted=0 AND is_postable=1";
        using var command = CreateCommand(connection, transaction,
            $"SELECT account_code FROM chart_of_accounts WHERE company_id=@company AND account_role=@role AND {activePredicate}");
        Add(command, "@company", FormatGuid(prov, companyId));
        Add(command, "@role", role.Trim());
        using var reader = command.ExecuteReader();
        string? found = null;
        while (reader.Read())
        {
            var code = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
            if (found is not null)
                throw new AppError(ErrorCodes.DocumentPostingAccountMissing,
                    $"Operational account role '{role.Trim()}' is carried by more than one postable account ('{found}', '{code}'); assign the role to exactly one account.", role.Trim());
            found = code;
        }
        return found;
    }

    /// <summary>Role-first code resolution with legacy numeric fallback:
    /// the role wins when assigned; otherwise the canonical template
    /// code is used exactly as before migration 183.</summary>
    public static string ResolveAccountCodeByRole(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string role, string legacyCode)
        => TryResolveAccountCodeByRole(connection, transaction, provider, companyId, role)
           ?? legacyCode;

    /// <summary>
    /// Resolves the opening-balance equity (retained earnings) account
    /// for a company: an explicitly configured code when one is given
    /// (it must resolve to a postable account — a configured code that
    /// does not resolve fails loudly instead of silently posting
    /// elsewhere), otherwise the canonical template code 2104, otherwise
    /// the legacy "32" some pre-template charts carry. Throws when none
    /// resolves, naming the account to create.
    /// </summary>
    public static string ResolveOpeningBalanceEquity(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string? configuredCode = null)
    {
        var prov = NormalizeProvider(provider);
        if (!string.IsNullOrWhiteSpace(configuredCode))
        {
            var configured = configuredCode.Trim();
            if (TryResolveAccount(connection, transaction, prov, companyId, configured) is null)
                throw new AppError(ErrorCodes.DocumentPostingAccountMissing,
                    $"Configured opening-balance equity account '{configured}' is missing, inactive, deleted, or not postable for this company.",
                    configured);
            return configured;
        }
        if (TryResolveAccount(connection, transaction, prov, companyId, GlAccounts.OpeningBalanceEquity) is not null)
            return GlAccounts.OpeningBalanceEquity;
        if (TryResolveAccount(connection, transaction, prov, companyId, GlAccounts.LegacyOpeningBalanceEquity) is not null)
            return GlAccounts.LegacyOpeningBalanceEquity;
        throw new AppError(ErrorCodes.DocumentPostingAccountMissing,
            $"Opening-balance equity account '{GlAccounts.OpeningBalanceEquity}' (Retained Earnings) is missing, inactive, deleted, or not postable for this company.",
            GlAccounts.OpeningBalanceEquity);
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
    /// Resolves the supplier's configured payable account, falling back
    /// to the company's payable control account (2201) when none is set.
    /// Uses the stable party ledger identity and runs inside the caller's
    /// transaction on both supported database providers.
    /// </summary>
    public static string ResolveSupplierAccount(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyId, string? companyCode, long? partyLedgerId, string? partyCode)
    {
        var prov = NormalizeProvider(provider);
        if ((partyLedgerId is null or <= 0) && string.IsNullOrWhiteSpace(partyCode))
            return GlAccounts.Payable;
        if (!PartyLedger.TableExists(connection, transaction, prov, "parties")
            || !PartyLedger.ColumnExists(connection, transaction, prov, "parties", "gl_account_code"))
            return GlAccounts.Payable;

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
            WHERE kind = 'S' AND {PartyLedger.NotDeleted(prov)}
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
            return GlAccounts.Payable;

        var distinct = configured.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (distinct.Count != 1
            || TryResolveAccount(connection, transaction, prov, companyId, distinct[0]) is null)
            throw new AppError(ErrorCodes.DocumentPostingAccountMissing,
                $"The supplier's settlement account '{distinct[0]}' is not a postable chart account. Fix the account on the supplier card before posting.",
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
            SELECT account_code, account_name, COALESCE(name_ar, '')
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
        string? CostCenter, string? Note, bool CostRequired, string? ProjectId = null);

    private static List<GlLineRequest> Aggregate(IReadOnlyList<GlLineRequest> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);
        var map = new Dictionary<(string Code, string? Cc, string? Project, bool IsDebit), GlLineRequest>();
        var order = new List<(string, string?, string?, bool)>();
        foreach (var line in lines)
        {
            if (line.Debit < 0 || line.Credit < 0 || (line.Debit > 0 && line.Credit > 0))
                throw new ArgumentException("A GL line cannot be negative or carry both debit and credit.");
            if (line.Debit == 0 && line.Credit == 0) continue;
            var isDebit = line.Debit > 0;
            var key = (line.AccountCode.Trim(), string.IsNullOrWhiteSpace(line.CostCenter) ? null : line.CostCenter.Trim(),
                string.IsNullOrWhiteSpace(line.ProjectId) ? null : line.ProjectId.Trim(), isDebit);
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
            var companyKey = companyId.ToString("D");
            using (var codeCmd = CreateCommand(connection, transaction,
                       "SELECT company_code FROM companies WHERE company_id=@guid"))
            {
                // Typed Guid on PostgreSQL: a text parameter against
                // the uuid column errors, and the catch below would
                // leave the caller's transaction aborted (25P02).
                Add(codeCmd, "@guid", FormatGuid(prov, companyId));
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
            var effectTrue = prov == "PostgreSQL" ? "true" : "1";
            using var cmd = CreateCommand(connection, transaction, $"""
                SELECT COUNT(*) FROM users u
                WHERE u.company_id=@company AND u.username=@actor AND (
                    EXISTS (SELECT 1 FROM user_roles ur
                            JOIN role_permissions rp ON rp.role_id=ur.role_id
                            JOIN permissions p ON p.permission_id=rp.permission_id
                            WHERE ur.user_id=u.user_id AND p.permission_code='SYS.ADMIN')
                    OR EXISTS (SELECT 1 FROM user_permissions up
                            JOIN permissions p ON p.permission_id=up.permission_id
                            WHERE up.user_id=u.user_id AND p.permission_code='SYS.ADMIN' AND up.effect={effectTrue}))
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
    /// Period-close guard for stock-only operations that do not create a GL
    /// entry. If a company has configured fiscal years, every operational
    /// movement must belong to an existing OPEN period. A missing covering
    /// period is not a bypass: it is outside the company's approved fiscal
    /// coverage and is refused. Legacy companies with no fiscal-year setup
    /// retain their pre-period behavior until fiscal periods are configured.
    /// </summary>
    public static void EnsureOpenPeriodForDate(
        DbConnection connection, DbTransaction? transaction, string prov, Guid companyId, DateOnly entryDate)
    {
        EnsureOpsLock(connection, transaction, prov, companyId, entryDate, null);
        object entryDateValue = prov == "PostgreSQL"
            ? entryDate
            : entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var covering = FindCoveringPeriod(connection, transaction, prov, companyId, entryDateValue);
        if (covering is not null)
        {
            if (covering.Value.Status != "OPEN" || covering.Value.YearClosed)
                throw PeriodClosedError(covering.Value);
            return;
        }

        using var configured = CreateCommand(connection, transaction,
            "SELECT COUNT(*) FROM fiscal_years WHERE CAST(company_id AS TEXT) = @company");
        Add(configured, "@company", companyId.ToString("D"));
        if (Convert.ToInt64(configured.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
        {
            var date = entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            throw new AppError(ErrorCodes.PeriodClosedPosting,
                $"Posting is not allowed: no open fiscal period covers {date}.",
                "OUTSIDE COVERAGE", date, date, "NOT CONFIGURED");
        }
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
