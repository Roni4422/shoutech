using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>
/// The party-ledger primitives shared by every posting path (Fix Phase
/// Step 4, migration 061). After unification there is ONE party master —
/// <c>parties</c> (031) — and every operational reference
/// (<c>party_ledger.party_id</c>, document <c>party_id</c>,
/// <c>payment_allocations.party_id</c>) carries the party's stable integer
/// identity, <c>parties.ledger_id</c>.
///
/// Rules enforced here and by every caller:
/// - Resolution is ALWAYS (company, kind, code) -> ledger_id against
///   <c>parties</c>. A party code is never parsed as a number (sweep C-2:
///   code "1" inherited a stranger's 777 balance), and no query in this
///   area runs without a company predicate (sweep G-1).
/// - <c>party_ledger.company_id</c> is the company CODE. Callers that hold
///   the company Guid (chain / order repositories) resolve it through
///   <see cref="ResolveCompanyCode"/>; migration 061 normalized the rows
///   historical writers stored under the Guid (sweep B-06).
/// - Settlement entries (money that settles a party balance) are always
///   CREDIT for a customer and DEBIT for a supplier — the mirror of the
///   invoice entries (customer debit / supplier credit).
/// </summary>
public static class PartyLedger
{
    public static bool IsPostgres(string provider)
        => provider.Trim().ToLowerInvariant() is "postgres" or "postgresql" or "npgsql";

    public static string NotDeleted(string provider)
        => IsPostgres(provider) ? "is_deleted = false" : "is_deleted = 0";

    /// <summary>
    /// Resolves a company key that may be the company CODE (app layer) or
    /// the company Guid (journal-side repositories) to the company CODE
    /// that party_ledger rows carry. Unknown keys pass through unchanged
    /// (repositories whose fixtures never seeded a companies row keep
    /// working with their own key, consistently for writer and reader).
    /// </summary>
    public static string ResolveCompanyCode(DbConnection connection, DbTransaction? transaction, string provider, string companyKey)
    {
        if (string.IsNullOrWhiteSpace(companyKey))
            return companyKey;
        using var command = Create(connection, transaction,
            "SELECT company_code FROM companies WHERE company_code = @key OR CAST(company_id AS TEXT) = @key");
        Add(command, "@key", companyKey.Trim());
        var value = command.ExecuteScalar();
        return value is null or DBNull ? companyKey.Trim() : Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }

    public static async Task<string> ResolveCompanyCodeAsync(DbConnection connection, DbTransaction? transaction, string provider, string companyKey, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyKey))
            return companyKey;
        await using var command = Create(connection, transaction,
            "SELECT company_code FROM companies WHERE company_code = @key OR CAST(company_id AS TEXT) = @key");
        Add(command, "@key", companyKey.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? companyKey.Trim() : Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }

    /// <summary>
    /// Exact (company, kind, code) resolution to the party's ledger id.
    /// Returns null when no live party matches — never a numeric guess.
    /// </summary>
    public static long? ResolveLedgerId(DbConnection connection, DbTransaction? transaction, string provider, string companyCode, string partyKind, string partyCode)
    {
        using var command = Create(connection, transaction,
            $"SELECT ledger_id FROM parties WHERE company_id = @company AND kind = @kind AND code = @code AND {NotDeleted(provider)}");
        Add(command, "@company", companyCode.Trim());
        Add(command, "@kind", partyKind.Trim().ToUpperInvariant());
        Add(command, "@code", partyCode.Trim());
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public static async Task<long?> ResolveLedgerIdAsync(DbConnection connection, DbTransaction? transaction, string provider, string companyCode, string partyKind, string partyCode, CancellationToken cancellationToken = default)
    {
        await using var command = Create(connection, transaction,
            $"SELECT ledger_id FROM parties WHERE company_id = @company AND kind = @kind AND code = @code AND {NotDeleted(provider)}");
        Add(command, "@company", companyCode.Trim());
        Add(command, "@kind", partyKind.Trim().ToUpperInvariant());
        Add(command, "@code", partyCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Inserts one party_ledger row inside the caller's transaction and
    /// returns its ledger_id. All values are parameters; the caller owns
    /// the debit/credit decision and the transaction boundary.
    /// </summary>
    public static long WriteEntry(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, string partyKind, long partyId,
        string? docKind, long? docId, string? docNo, string entryDate,
        decimal debit, decimal credit, string currencyCode, string? note,
        string? journalEntryId = null,
        decimal exchangeRate = 0m,
        decimal? baseDebit = null,
        decimal? baseCredit = null)
    {
        // journal_entry_id exists from migration 061; hand-built fixtures
        // predating it keep working with the original column list.
        var hasJournal = ColumnExists(connection, transaction, provider, "party_ledger", "journal_entry_id");
        // Step 7 (migration 062): base amounts exist from 062; fixtures
        // predating it keep working with the original column list.
        var hasBase = ColumnExists(connection, transaction, provider, "party_ledger", "base_debit");
        var columns = "company_id, party_kind, party_id, doc_kind, doc_id, doc_no, entry_date, debit, credit, currency_code, note";
        var values = "@company, @kind, @party, @docKind, @doc, @docNo, @date, @debit, @credit, @currency, @note";
        if (hasJournal) { columns += ", journal_entry_id"; values += ", @journal"; }
        if (hasBase) { columns += ", base_debit, base_credit, exchange_rate"; values += ", @baseDebit, @baseCredit, @rate"; }
        var sql = IsPostgres(provider)
            ? $"INSERT INTO party_ledger ({columns}) VALUES ({values}) RETURNING ledger_id"
            : $"INSERT INTO party_ledger ({columns}) VALUES ({values}); SELECT last_insert_rowid();";
        using var command = Create(connection, transaction, sql);
        Add(command, "@company", companyCode.Trim());
        Add(command, "@kind", partyKind.Trim().ToUpperInvariant());
        Add(command, "@party", partyId);
        Add(command, "@docKind", (object?)docKind ?? DBNull.Value);
        Add(command, "@doc", (object?)docId ?? DBNull.Value);
        Add(command, "@docNo", (object?)docNo ?? DBNull.Value);
        Add(command, "@date", entryDate);
        Add(command, "@debit", debit);
        Add(command, "@credit", credit);
        Add(command, "@currency", CoCur.ResolveOrCompany(connection, transaction, provider, companyCode, currencyCode));
        Add(command, "@note", (object?)note ?? DBNull.Value);
        if (hasJournal)
            Add(command, "@journal", (object?)journalEntryId ?? DBNull.Value);
        if (hasBase)
        {
            // Base amounts: explicit overrides win (reversal mirrors pass
            // the original row's stored base, swapped). Otherwise the
            // effective rate is resolved through the ONE path (FxRates):
            // caller-supplied document rate first, currency_rates master
            // where absent, 1 for the base currency — and a foreign
            // amount with no rate anywhere fails with ACC-5015 instead
            // of silently landing at face value.
            decimal rate;
            decimal bd, bc;
            if (baseDebit.HasValue && baseCredit.HasValue)
            {
                rate = exchangeRate;
                bd = baseDebit.Value;
                bc = baseCredit.Value;
            }
            else
            {
                var date = DateOnly.TryParse(entryDate, CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : DateOnly.FromDateTime(AppClock.Today);
                var fx = FxRates.ResolveByCompanyCode(connection, transaction, provider,
                    companyCode, CoCur.Normalize(currencyCode),
                    date, exchangeRate);
                rate = fx.Rate;
                bd = FxRates.ToBase(debit, rate);
                bc = FxRates.ToBase(credit, rate);
            }
            Add(command, "@baseDebit", bd);
            Add(command, "@baseCredit", bc);
            Add(command, "@rate", rate);
        }
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Settlement side for a party kind: money that settles a balance is a
    /// CREDIT for customers and a DEBIT for suppliers. Returns the
    /// (debit, credit) pair for a positive settlement amount.
    /// </summary>
    public static (decimal Debit, decimal Credit) SettlementSides(string partyKind, decimal amount)
        => partyKind.Trim().ToUpperInvariant() == "C" ? (0m, amount) : (amount, 0m);

    /// <summary>
    /// Mirrors every party_ledger row written for a journal entry (the
    /// cash-voucher settlement link, migration 061) into the entry's
    /// reversal, inside the reversal transaction: debit/credit swap, the
    /// mirror row points at the reversal entry. Rows of documents that
    /// reverse through return documents carry no journal link and are
    /// never touched here. A second reversal of the same entry is blocked
    /// by the journal engine itself, so mirrors cannot duplicate.
    /// </summary>
    public static void MirrorForJournalReversal(
        DbConnection connection, DbTransaction transaction, string provider,
        Guid companyGuid, Guid originalEntryId, Guid reversalEntryId, string reversalDate, string userId)
    {
        if (!TableExists(connection, transaction, provider, "party_ledger"))
            return;
        // journal_entry_id was added by migration 061; older test fixtures
        // that hand-build party_ledger without it simply have no links.
        if (!ColumnExists(connection, transaction, provider, "party_ledger", "journal_entry_id"))
            return;

        var companyCode = TableExists(connection, transaction, provider, "companies")
            ? ResolveCompanyCode(connection, transaction, provider, companyGuid.ToString("D"))
            : companyGuid.ToString("D");
        // Customer advance refund (migration 165): reversing the
        // refund journal flips its refund row to Reversed in this
        // same transaction, restoring the advance's available
        // balance exactly as the mirrored party-ledger debit does.
        foreach (var refundTable in new[] { "customer_advance_refunds", "supplier_advance_refunds" })
        {
            if (!TableExists(connection, transaction, provider, refundTable))
                continue;
            using var flip = Create(connection, transaction, $"""
                UPDATE {refundTable}
                SET status = 'Reversed', reversed_by = @user, reversed_at = CURRENT_TIMESTAMP
                WHERE journal_entry_id = @journal AND status = 'Posted'
                """);
            Add(flip, "@user", userId.Trim());
            Add(flip, "@journal", originalEntryId.ToString("D"));
            flip.ExecuteNonQuery();
        }
        var hasBase = ColumnExists(connection, transaction, provider, "party_ledger", "base_debit");
        var originals = new List<(string Company, string Kind, long Party, string? DocKind, long? DocId, string? DocNo, string Date, decimal Debit, decimal Credit, string Currency, string? Note, decimal? BaseDebit, decimal? BaseCredit, decimal Rate)>();
        using (var load = Create(connection, transaction,
            "SELECT company_id, party_kind, party_id, doc_kind, doc_id, doc_no, entry_date, debit, credit, currency_code, note"
            + (hasBase ? ", base_debit, base_credit, exchange_rate" : "")
            + " FROM party_ledger WHERE journal_entry_id = @journal"))
        {
            Add(load, "@journal", originalEntryId.ToString("D"));
            using var reader = load.ExecuteReader();
            while (reader.Read())
            {
                originals.Add((
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!,
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!,
                    Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    reader.IsDBNull(3) ? null : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture),
                    reader.IsDBNull(4) ? null : Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture),
                    reader.IsDBNull(5) ? null : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture)!,
                    Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
                    reader.IsDBNull(9) ? string.Empty : Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture)!,
                    reader.IsDBNull(10) ? null : Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture),
                    hasBase && !reader.IsDBNull(11) ? Convert.ToDecimal(reader.GetValue(11), CultureInfo.InvariantCulture) : null,
                    hasBase && !reader.IsDBNull(12) ? Convert.ToDecimal(reader.GetValue(12), CultureInfo.InvariantCulture) : null,
                    hasBase && !reader.IsDBNull(13) ? Convert.ToDecimal(reader.GetValue(13), CultureInfo.InvariantCulture) : 0m));
            }
        }

        foreach (var row in originals)
        {
            // The mirror belongs to the same company the original row was
            // written under; when that is the journal's company (the normal
            // case) it is exactly the resolved code.
            var company = string.Equals(row.Company, companyGuid.ToString("D"), StringComparison.OrdinalIgnoreCase)
                ? companyCode
                : row.Company;
            // Step 7: the mirror swaps the STORED base amounts (never a
            // recomputation at today's rate), so the pair nets to zero
            // in base exactly. Rows without stored base fall through to
            // rate resolution at the original row's rate.
            if (row.DocKind is "RCV" or "PAY" or "ADV" or "INS" or "CHQ")
                UnallocateVoucherPayments(connection, transaction, provider, row.Company, company, originalEntryId, reversalEntryId, userId);

            WriteEntry(connection, transaction, provider, company, row.Kind, row.Party,
                row.DocKind, row.DocId, row.DocNo,
                reversalDate,
                row.Credit, row.Debit, row.Currency,
                $"Reversal of journal settlement {originalEntryId:D}",
                reversalEntryId.ToString("D"),
                exchangeRate: row.Rate,
                baseDebit: row.BaseCredit,
                baseCredit: row.BaseDebit);
        }
    }

    /// <summary>
    /// Releases every allocation made from a cash receipt/payment voucher
    /// before its party-ledger mirror is written. This keeps document
    /// paid_amount and payment availability consistent when a voucher is
    /// reversed; the caller owns the transaction, so a partial release can
    /// never commit.
    /// </summary>
    private static void UnallocateVoucherPayments(
        DbConnection connection, DbTransaction transaction, string provider,
        string ledgerCompanyId, string companyCode, Guid journalEntryId, Guid reversalJournalId, string userId)
    {
        if (!TableExists(connection, transaction, provider, "payment_allocations")
            || !ColumnExists(connection, transaction, provider, "party_ledger", "journal_entry_id"))
            return;

        long paymentLedgerId;
        using (var payment = Create(connection, transaction,
            "SELECT ledger_id FROM party_ledger WHERE company_id = @company AND journal_entry_id = @journal AND doc_kind IN ('RCV','PAY','ADV','INS','CHQ')"
            + (IsPostgres(provider) ? " FOR UPDATE" : "")))
        {
            Add(payment, "@company", ledgerCompanyId);
            Add(payment, "@journal", journalEntryId.ToString("D"));
            var value = payment.ExecuteScalar();
            if (value is null or DBNull) return;
            paymentLedgerId = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        ReleaseAllocationsCore(connection, transaction, provider, companyCode,
            paymentLedgerId, reversalJournalId, userId);
    }

    /// <summary>
    /// Releases every allocation made from one payment ledger row
    /// (cheque bounce/cancel/endorse clawbacks and installment
    /// collection reversal, where the funding journal is compensated
    /// rather than reversed): invoice paid_amount is restored, a
    /// migration-079 audit row preserves provenance, discount/FX
    /// allocation journals are mirrored, and the allocation rows are
    /// deleted so the invoices reopen. Caller owns the transaction.
    /// </summary>
    public static void ReleaseAllocationsForLedger(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, long paymentLedgerId, Guid reversalJournalId, string userId)
    {
        if (!TableExists(connection, transaction, provider, "payment_allocations"))
            return;
        ReleaseAllocationsCore(connection, transaction, provider, companyCode.Trim(),
            paymentLedgerId, reversalJournalId, userId);
    }

    private static void ReleaseAllocationsCore(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, long paymentLedgerId, Guid reversalJournalId, string userId)
    {
        // Customer advance (migration 165): a posted refund already
        // paid part of the advance back out, so reversing the advance
        // voucher would return the same money twice. Block until the
        // refund journal itself is reversed (which flips the refund
        // row and restores the balance).
        foreach (var refundTable in new[] { "customer_advance_refunds", "supplier_advance_refunds" })
        {
            if (!TableExists(connection, transaction, provider, refundTable))
                continue;
            using var refunds = Create(connection, transaction,
                $"SELECT COUNT(*) FROM {refundTable} WHERE company_id = @company AND advance_ledger_id = @payment AND status = 'Posted'");
            Add(refunds, "@company", companyCode);
            Add(refunds, "@payment", paymentLedgerId);
            if (Convert.ToInt64(refunds.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                throw new AppError(ErrorCodes.AdvanceReversalBlockedWhileConsumed,
                    "This advance is partly refunded and cannot be reversed until the refund is reversed.",
                    paymentLedgerId.ToString(CultureInfo.InvariantCulture));
        }

        var hasDocumentCompany = ColumnExists(connection, transaction, provider,
            "payment_allocations", "document_company_id");
        var companyExpression = hasDocumentCompany
            ? "COALESCE(document_company_id, company_id)"
            : "company_id";
        // Supplier advances (migration 110): an advance allocation is
        // NOT released by reversing the advance voucher — the clearing
        // journal (Dr AP / Cr Advances) belongs to the allocation, so a
        // consumed advance blocks the voucher reversal until each
        // advance allocation is itself reversed in PayRecWin
        // (ReconciliationRepository.UnallocateAsync).
        var hasSourceKind = ColumnExists(connection, transaction, provider,
            "payment_allocations", "source_kind");
        // Migration 165: release exactly what each allocation settled
        // (document-currency amount + settlement discount) and mirror
        // its discount/FX journal, instead of leaving those legs
        // posted after the voucher reversal.
        var hasAllocationJournal = ColumnExists(connection, transaction, provider,
            "payment_allocations", "allocation_journal_id");
        var settledExpression = ColumnExists(connection, transaction, provider,
            "payment_allocations", "doc_amount")
            ? "COALESCE(doc_amount, amount) + COALESCE(discount_amount, 0)"
            : "amount";
        var allocations = new List<(string AllocationId, string Table, long DocumentId,
            string DocumentCompany, decimal Amount, string? AllocatedBy, string? Note,
            decimal Settled, string? AllocationJournalId)>();
        using (var load = Create(connection, transaction,
            $"""
            SELECT allocation_id, doc_table, doc_id, {companyExpression}, amount, allocated_by, note
            {(hasSourceKind ? ", source_kind" : ", NULL")},
            {settledExpression}
            {(hasAllocationJournal ? ", allocation_journal_id" : ", NULL")}
            FROM payment_allocations
            WHERE company_id = @company AND payment_ledger_id = @payment
            ORDER BY allocation_id
            """))
        {
            Add(load, "@company", companyCode);
            Add(load, "@payment", paymentLedgerId);
            using var reader = load.ExecuteReader();
            while (reader.Read())
            {
                var table = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
                if (table is not ("SALES" or "PURCHASE"))
                    throw new InvalidOperationException($"Unsupported allocated document table '{table}' during voucher reversal.");
                if (hasSourceKind && !reader.IsDBNull(7)
                    && string.Equals(Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture), "ADVANCE", StringComparison.OrdinalIgnoreCase))
                    throw new AppError(ErrorCodes.AdvanceReversalBlockedWhileConsumed,
                        "This advance is partly consumed by invoice allocations and cannot be reversed until those allocations are reversed.",
                        paymentLedgerId.ToString(CultureInfo.InvariantCulture));
                allocations.Add((
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                    table,
                    Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? companyCode,
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    reader.IsDBNull(5) ? null : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture),
                    reader.IsDBNull(6) ? null : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
                    reader.IsDBNull(9) ? null : Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture)));
            }
        }

        if (allocations.Count == 0) return;
        if (!TableExists(connection, transaction, provider, "payment_allocation_reversal_audit"))
            throw new InvalidOperationException(
                "Payment-allocation reversal audit schema is missing. Apply database migrations before reversing this allocated voucher.");

        var isPg = IsPostgres(provider);
        foreach (var allocation in allocations)
        {
            // Mirror the allocation's discount/FX journal (165) so
            // those legs do not outlive the voucher reversal.
            if (!string.IsNullOrWhiteSpace(allocation.AllocationJournalId)
                && Guid.TryParse(allocation.AllocationJournalId, out var allocationJournalGuid))
                GlPosting.ReverseInTransaction(connection, transaction, provider, allocationJournalGuid, userId,
                    $"Allocation {allocation.AllocationId} discount/FX reversed with voucher");
            var auditId = Guid.NewGuid();
            using (var audit = Create(connection, transaction, """
                INSERT INTO payment_allocation_reversal_audit
                    (audit_id, company_id, allocation_id, payment_ledger_id, doc_table, doc_id,
                     document_company_id, amount, allocated_by, note, released_by, reversal_journal_id)
                VALUES
                    (@audit, @company, @allocation, @payment, @table, @doc,
                     @documentCompany, @amount, @allocatedBy, @note, @releasedBy, @reversal)
                """))
            {
                Add(audit, "@audit", isPg ? (object)auditId : auditId.ToString("D"));
                Add(audit, "@company", companyCode);
                Add(audit, "@allocation", isPg
                    ? (object)Guid.Parse(allocation.AllocationId)
                    : allocation.AllocationId);
                Add(audit, "@payment", paymentLedgerId);
                Add(audit, "@table", allocation.Table);
                Add(audit, "@doc", allocation.DocumentId);
                Add(audit, "@documentCompany", allocation.DocumentCompany);
                Add(audit, "@amount", allocation.Amount);
                Add(audit, "@allocatedBy", (object?)allocation.AllocatedBy ?? DBNull.Value);
                Add(audit, "@note", (object?)allocation.Note ?? DBNull.Value);
                Add(audit, "@releasedBy", userId.Trim());
                Add(audit, "@reversal", isPg ? (object)reversalJournalId : reversalJournalId.ToString("D"));
                audit.ExecuteNonQuery();
            }

            var documentTable = allocation.Table == "SALES" ? "sales_documents" : "purchase_documents";
            string actualDocumentCompany;
            decimal currentPaidAmount;
            bool documentDeleted;
            using (var inspect = Create(connection, transaction,
                $"""
                SELECT CAST(company_id AS TEXT), paid_amount, is_deleted
                FROM {documentTable}
                WHERE CAST(company_id AS TEXT) IN (@documentCompany, @company) AND doc_id = @doc
                """))
            {
                Add(inspect, "@documentCompany", allocation.DocumentCompany);
                Add(inspect, "@company", companyCode);
                Add(inspect, "@doc", allocation.DocumentId);
                using var reader = inspect.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException(
                        $"Could not find {allocation.Table} document {allocation.DocumentId} for company keys '{allocation.DocumentCompany}' or '{companyCode}' while reversing the payment voucher.");
                actualDocumentCompany = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
                currentPaidAmount = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
                documentDeleted = !reader.IsDBNull(2)
                    && Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture);
            }

            if (documentDeleted || currentPaidAmount + 0.005m < allocation.Settled)
                throw new InvalidOperationException(
                    $"Cannot release {allocation.Settled} from {allocation.Table} document {allocation.DocumentId}: paid amount is {currentPaidAmount}, deleted={documentDeleted}, company='{actualDocumentCompany}'.");

            using var release = Create(connection, transaction,
                $"""
                UPDATE {documentTable}
                SET paid_amount = CASE
                    WHEN CAST(paid_amount AS NUMERIC) <= CAST(@amount AS NUMERIC) + 0.005 THEN 0
                    ELSE CAST(paid_amount AS NUMERIC) - CAST(@amount AS NUMERIC)
                END
                WHERE CAST(company_id AS TEXT) = @documentCompany
                  AND doc_id = @doc
                  AND CAST(paid_amount AS NUMERIC) + 0.005 >= CAST(@amount AS NUMERIC)
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                """);
            Add(release, "@amount", allocation.Settled);
            Add(release, "@documentCompany", actualDocumentCompany);
            Add(release, "@doc", allocation.DocumentId);
            if (release.ExecuteNonQuery() != 1)
                throw new InvalidOperationException(
                    $"Could not release the {allocation.Settled} allocation from {allocation.Table} document {allocation.DocumentId} (company '{actualDocumentCompany}', paid amount {currentPaidAmount}) while reversing the payment voucher.");
        }

        // Migration 217: releasing the allocation also releases its
        // installment reflection (released_amount subtracted by every
        // total, schedule restored, completed plan reopened).
        foreach (var allocation in allocations)
            ReleaseInstallmentAllocation(connection, transaction, provider,
                companyCode, allocation.AllocationId, userId,
                "Released with voucher reversal");

        using var delete = Create(connection, transaction,
            "DELETE FROM payment_allocations WHERE company_id = @company AND payment_ledger_id = @payment");
        Add(delete, "@company", companyCode);
        Add(delete, "@payment", paymentLedgerId);
        delete.ExecuteNonQuery();
    }

    /// <summary>
    /// Allocates a fresh settlement ledger row (installment collection
    /// INS, cheque CHQ) FIFO against the party's open same-currency
    /// invoices inside the caller's transaction, so the invoices settle
    /// immediately and the same money cannot settle them again by cash.
    /// Oldest due date first; a preferred document number (the
    /// installment plan's doc_ref) is settled first when it names an
    /// open invoice of this party. Purchase invoices blocked by the
    /// three-way-match control are skipped, never allocated around the
    /// block. Any remainder stays as an unallocated party credit/debit
    /// for PayRecWin. Returns the allocated total.
    /// </summary>
    public static decimal AllocateFifo(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, string partyKind, long partyId, long paymentLedgerId,
        decimal amount, string currencyCode, string userId, string note,
        string? preferredDocNo = null)
    {
        if (amount <= 0 || partyId <= 0 || paymentLedgerId <= 0)
            return 0m;
        if (!TableExists(connection, transaction, provider, "payment_allocations"))
            return 0m;
        var kind = partyKind.Trim().ToUpperInvariant();
        var docTable = kind == "C" ? "SALES" : "PURCHASE";
        var table = kind == "C" ? "sales_documents" : "purchase_documents";
        if (!TableExists(connection, transaction, provider, table))
            return 0m;
        var kindFilter = kind == "C" ? "d.doc_kind IN ('SAL', 'POS')" : "d.doc_kind = 'PUR'";
        var hasWithholding = kind == "S"
            && ColumnExists(connection, transaction, provider, table, "withholding_amount");
        var withholdingExpr = hasWithholding ? "COALESCE(d.withholding_amount, 0)" : "0";
        var dueExpr = kind == "C" && ColumnExists(connection, transaction, provider, table, "due_date")
            ? "COALESCE(d.due_date, d.doc_date)"
            : "d.doc_date";
        var companyGuid = ResolveCompanyGuidText(connection, transaction, provider, companyCode);

        var docs = new List<(long DocId, string DocNo, string DocKind, string DocCompany, decimal Open)>();
        using (var load = Create(connection, transaction, $"""
            SELECT d.doc_id, d.doc_no, d.doc_kind, CAST(d.company_id AS TEXT),
                   d.grand_total - {withholdingExpr} - d.paid_amount AS open_amount
            FROM {table} d
            WHERE CAST(d.company_id AS TEXT) IN (@company, @guid)
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND d.status = 'Posted' AND d.party_id = @party
              AND {kindFilter}
              AND UPPER(COALESCE(d.currency_code, @currency)) = @currency
              AND d.grand_total - {withholdingExpr} - d.paid_amount > 0.005
            ORDER BY CASE WHEN CAST(@preferred AS TEXT) IS NOT NULL AND d.doc_no = CAST(@preferred AS TEXT) THEN 0 ELSE 1 END,
                     {dueExpr}, d.doc_id
            """ + (IsPostgres(provider) ? " FOR UPDATE" : "")))
        {
            Add(load, "@company", companyCode.Trim());
            Add(load, "@guid", companyGuid);
            Add(load, "@party", partyId);
            Add(load, "@currency", currencyCode.Trim().ToUpperInvariant());
            Add(load, "@preferred", string.IsNullOrWhiteSpace(preferredDocNo)
                ? DBNull.Value : preferredDocNo.Trim());
            using var reader = load.ExecuteReader();
            while (reader.Read())
                docs.Add((
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(1) ? string.Empty : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                    reader.IsDBNull(2) ? string.Empty : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? companyCode.Trim(),
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture)));
        }

        var optional = new[]
        {
            "document_company_id", "discount_amount", "doc_amount", "fx_amount",
            "source_kind", "advance_po_doc_id", "clearing_journal_id", "allocation_journal_id"
        }.Where(col => ColumnExists(connection, transaction, provider, "payment_allocations", col)).ToList();

        var remaining = amount;
        var allocated = 0m;
        foreach (var doc in docs)
        {
            if (remaining <= 0.005m)
                break;
            if (kind == "S" && PurchaseAllocationBlocked(
                    connection, transaction, provider, companyCode, doc.DocId))
                continue;
            var settle = Math.Min(remaining, doc.Open);
            if (settle <= 0.005m)
                continue;
            var columns = new List<string>
            {
                "allocation_id", "company_id", "party_kind", "party_id",
                "payment_ledger_id", "doc_table", "doc_id", "doc_no",
                "amount", "allocated_by", "note"
            };
            var values = new List<string>
            {
                "@id", "@company", "@kind", "@party", "@payment",
                "@docTable", "@doc", "@docNo", "@amount", "@user", "@note"
            };
            foreach (var col in optional)
            {
                columns.Add(col);
                values.Add("@" + col);
            }
            var allocationId = Guid.NewGuid();
            using (var insert = Create(connection, transaction,
                $"INSERT INTO payment_allocations ({string.Join(", ", columns)}) VALUES ({string.Join(", ", values)})"))
            {
                Add(insert, "@id", IsPostgres(provider) ? (object)allocationId : allocationId.ToString("D"));
                Add(insert, "@company", companyCode.Trim());
                Add(insert, "@kind", kind);
                Add(insert, "@party", partyId);
                Add(insert, "@payment", paymentLedgerId);
                Add(insert, "@docTable", docTable);
                Add(insert, "@doc", doc.DocId);
                Add(insert, "@docNo", doc.DocNo);
                Add(insert, "@amount", settle);
                Add(insert, "@user", userId.Trim());
                Add(insert, "@note", note);
                foreach (var col in optional)
                {
                    object value = col switch
                    {
                        "document_company_id" => doc.DocCompany,
                        "discount_amount" => 0m,
                        "fx_amount" => 0m,
                        "source_kind" => "PAYMENT",
                        _ => DBNull.Value
                    };
                    Add(insert, "@" + col, value);
                }
                insert.ExecuteNonQuery();
            }
            using (var settleCmd = Create(connection, transaction,
                $"UPDATE {table} SET paid_amount = paid_amount + @amount WHERE CAST(company_id AS TEXT) = @docCompany AND doc_id = @doc AND CAST(is_deleted AS TEXT) IN ('0', 'false')"))
            {
                Add(settleCmd, "@amount", settle);
                Add(settleCmd, "@docCompany", doc.DocCompany);
                Add(settleCmd, "@doc", doc.DocId);
                if (settleCmd.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(
                        $"Document {doc.DocNo} could not be settled by allocation (missing or deleted).");
            }
            DocEvents.Write(connection, transaction, provider,
                companyGuid, docTable, doc.DocKind, doc.DocId, doc.DocNo,
                DocEventTypes.Allocated, userId,
                $"payment_ledger_id={paymentLedgerId}; amount={settle.ToString(CultureInfo.InvariantCulture)} {currencyCode.Trim().ToUpperInvariant()}; fifo=1");
            // Migration 217: a settlement allocated to an invoice with
            // an active advanced plan reflects into its schedule in
            // this same transaction; no second money posting.
            ReflectInstallmentAllocation(connection, transaction, provider,
                companyCode.Trim(), allocationId.ToString("D"), docTable, doc.DocId,
                settle, paymentLedgerId, null, null, null,
                DateOnly.FromDateTime(AppClock.UtcNow), currencyCode, 0m, userId,
                "ExternalVoucher");
            remaining -= settle;
            allocated += settle;
        }
        return allocated;
    }

    // ---------------------------------------------------- installments (217)

    private static bool HasInstallmentSourceSchema(
        DbConnection connection, DbTransaction transaction, string provider)
        => TableExists(connection, transaction, provider, "installments")
           && ColumnExists(connection, transaction, provider, "installments", "mode")
           && TableExists(connection, transaction, provider, "installment_collections")
           && ColumnExists(connection, transaction, provider, "installment_collections", "collection_kind")
           && ColumnExists(connection, transaction, provider, "installment_collections", "released_amount");

    /// <summary>
    /// Reflects ONE payment allocation against a source invoice into
    /// that invoice's active advanced installment plan, inside the
    /// caller's transaction (Man 2026-12-30). The voucher money has
    /// already posted exactly once (GL + party ledger + invoice
    /// paid_amount); this writes only installment allocation rows and
    /// schedule state, never a second journal or ledger entry.
    /// An uncovered manual down payment is covered first (or after a
    /// specifically opened schedule row), then schedule rows oldest
    /// due first. An AdvancedVoucher beyond the plan obligation is
    /// rejected whole (no silent clipping); an external voucher's
    /// excess stays allocated to the invoice only. Re-running for
    /// the same payment
    /// allocation is a no-op. Returns the amount reflected.
    /// </summary>
    public static decimal ReflectInstallmentAllocation(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, string paymentAllocationId, string docTable, long docId,
        decimal settledAmount, long? paymentLedgerId, string? journalEntryId,
        string? voucherDocKind, string? voucherDocNo, DateOnly paidDate,
        string currencyCode, decimal exchangeRate, string actor,
        string collectionKind, string? preferredScheduleId = null)
    {
        if (settledAmount <= 0 || docId <= 0
            || docTable is not ("SALES" or "PURCHASE")
            || !HasInstallmentSourceSchema(connection, transaction, provider))
            return 0m;
        var company = companyCode.Trim();

        // Idempotency: one payment allocation reflects at most once.
        using (var existing = Create(connection, transaction,
            "SELECT COALESCE(SUM(amount - released_amount), 0) FROM installment_collections "
            + "WHERE company_id = @company AND payment_allocation_id = @allocation AND status = 'Posted'"))
        {
            Add(existing, "@company", company);
            Add(existing, "@allocation", paymentAllocationId);
            var already = Convert.ToDecimal(existing.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (already > 0)
                return already;
        }

        string planId;
        decimal downPayment;
        bool downCovered;
        string? planCurrency;
        using (var plan = Create(connection, transaction,
            "SELECT id, down_payment, down_payment_covered, currency_code FROM installments "
            + "WHERE company_id = @company AND mode = 'Advanced' AND status = 'Active' "
            + $"AND {NotDeleted(provider)} AND source_doc_table = @table AND source_doc_id = @doc"
            + (IsPostgres(provider) ? " FOR UPDATE" : "")))
        {
            Add(plan, "@company", company);
            Add(plan, "@table", docTable);
            Add(plan, "@doc", docId);
            using var reader = plan.ExecuteReader();
            if (!reader.Read())
            {
                // A voucher opened from a schedule row whose plan was
                // completed, cancelled or deleted meanwhile must not
                // post unreflected (2026-12-31): reject whole so the
                // caller transaction rolls back. External vouchers
                // simply have nothing to reflect.
                if (string.Equals(collectionKind, "AdvancedVoucher", StringComparison.Ordinal))
                    throw new InvalidOperationException(
                        "The advanced installment plan for this invoice is no longer active; refresh the installments and open the voucher again.");
                return 0m;
            }
            planId = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
            downPayment = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
            downCovered = !reader.IsDBNull(2)
                && Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture);
            planCurrency = reader.IsDBNull(3)
                ? null
                : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture);
        }
        if (!string.IsNullOrWhiteSpace(planCurrency)
            && !string.Equals(planCurrency.Trim(), currencyCode.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Installment plan currency {planCurrency} does not match the source invoice currency {currencyCode}; the voucher allocation cannot reflect into the plan.");

        var rows = new List<(string Id, decimal Amount, decimal Paid)>();
        using (var schedule = Create(connection, transaction,
            "SELECT id, amount, paid_amount FROM installment_schedule "
            + "WHERE company_id = @company AND installment_id = @plan ORDER BY due_date, seq"
            + (IsPostgres(provider) ? " FOR UPDATE" : "")))
        {
            Add(schedule, "@company", company);
            Add(schedule, "@plan", planId);
            using var reader = schedule.ExecuteReader();
            while (reader.Read())
                rows.Add((
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture)));
        }

        decimal downAlreadyCovered = 0m;
        if (!downCovered && downPayment > 0)
        {
            using var covered = Create(connection, transaction,
                "SELECT COALESCE(SUM(amount - released_amount), 0) FROM installment_collections "
                + "WHERE company_id = @company AND installment_id = @plan "
                + "AND allocation_target = 'DownPayment' AND status = 'Posted'");
            Add(covered, "@company", company);
            Add(covered, "@plan", planId);
            downAlreadyCovered = Convert.ToDecimal(covered.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        // Stage 3 residual (Man 2026-12-30): a voucher opened from
        // the installment plan itself (AdvancedVoucher) that exceeds
        // the plan's whole remaining obligation is REJECTED whole,
        // never silently clipped to the schedule with the excess
        // parked on the invoice. The throw rolls back the voucher
        // transaction, so no partial money posts. An external
        // voucher may still overpay the invoice beyond the plan;
        // only the plan part reflects (documented behaviour).
        if (string.Equals(collectionKind, "AdvancedVoucher", StringComparison.Ordinal))
        {
            var capacity = rows.Sum(r => Math.Max(0m, r.Amount - r.Paid))
                + (!downCovered && downPayment > downAlreadyCovered
                    ? downPayment - downAlreadyCovered : 0m);
            if (settledAmount > capacity)
                throw new InvalidOperationException(
                    $"Voucher amount {settledAmount} exceeds the installment plan's remaining obligation {capacity}; split the voucher or reduce it — the excess is not clipped silently.");
        }

        // Dated FX (issue 37): a reflection carrying no document
        // rate is valued at the strict master rate on/before the
        // paid date, never a future rate and never a silent 1 for a
        // foreign currency. A supplied document rate wins.
        var effectiveRate = exchangeRate;
        if (effectiveRate <= 0)
        {
            var baseCurrency = FxRates.ResolveBaseCurrencyByCode(
                connection, transaction, provider, company);
            var currency = currencyCode.Trim().ToUpperInvariant();
            if (baseCurrency is not null
                && string.Equals(currency, baseCurrency, StringComparison.OrdinalIgnoreCase))
                effectiveRate = 1m;
            else
                effectiveRate = FxRates.LookupDatedRate(
                        connection, transaction, provider,
                        new[] { company }, currency, paidDate)
                    ?? throw new InvalidOperationException(
                        $"No dated exchange rate for {currency} on or before {paidDate:yyyy-MM-dd}; add the rate before posting this installment voucher.");
        }

        var remaining = settledAmount;
        var reflected = 0m;
        string? firstCollectionId = null;
        string? firstScheduleId = null;

        void Apply(string scheduleId, string target, decimal capacity)
        {
            if (remaining <= 0 || capacity <= 0)
                return;
            var amount = Math.Min(remaining, capacity);
            var collectionId = Guid.NewGuid().ToString("D");
            using (var insert = Create(connection, transaction, """
                INSERT INTO installment_collections
                    (id, company_id, installment_id, schedule_id, amount, paid_date,
                     cash_account_code, currency_code, exchange_rate, party_ledger_id,
                     journal_entry_id, status, created_by, collection_kind,
                     allocation_target, source_doc_table, source_doc_id, source_doc_no,
                     payment_allocation_id, voucher_doc_kind, voucher_doc_no, released_amount)
                VALUES
                    (@id, @company, @plan, @schedule, @amount, @date,
                     '', @currency, @rate, @ledger,
                     @journal, 'Posted', @actor, @kind,
                     @target, @table, @doc, @docNo,
                     @allocation, @voucherKind, @voucherNo, 0)
                """))
            {
                Add(insert, "@id", collectionId);
                Add(insert, "@company", company);
                Add(insert, "@plan", planId);
                Add(insert, "@schedule", scheduleId);
                Add(insert, "@amount", amount);
                Add(insert, "@date", paidDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(insert, "@currency", currencyCode.Trim().ToUpperInvariant());
                Add(insert, "@rate", effectiveRate);
                Add(insert, "@ledger", (object?)paymentLedgerId ?? DBNull.Value);
                Add(insert, "@journal", (object?)journalEntryId ?? DBNull.Value);
                Add(insert, "@actor", actor.Trim());
                Add(insert, "@kind", collectionKind);
                Add(insert, "@target", target);
                Add(insert, "@table", docTable);
                Add(insert, "@doc", docId);
                Add(insert, "@docNo", DBNull.Value);
                Add(insert, "@allocation", paymentAllocationId);
                Add(insert, "@voucherKind", (object?)voucherDocKind ?? DBNull.Value);
                Add(insert, "@voucherNo", (object?)voucherDocNo ?? DBNull.Value);
                insert.ExecuteNonQuery();
            }
            firstCollectionId ??= collectionId;
            if (target == "Schedule")
            {
                firstScheduleId ??= scheduleId;
                RecomputeInstallmentSchedule(connection, transaction, provider, company, scheduleId, actor);
            }
            remaining -= amount;
            reflected += amount;
        }

        // A voucher opened from one schedule row pays that row first;
        // an external voucher covers an uncovered down payment first.
        if (!string.IsNullOrWhiteSpace(preferredScheduleId))
        {
            var preferred = rows.FirstOrDefault(r => r.Id == preferredScheduleId);
            if (preferred.Id is null
                && string.Equals(collectionKind, "AdvancedVoucher", StringComparison.Ordinal))
                throw new InvalidOperationException(
                    "The installment schedule row this voucher was opened from no longer belongs to the active plan; refresh the installments and open the voucher again.");
            if (preferred.Id is not null)
                Apply(preferred.Id, "Schedule", preferred.Amount - preferred.Paid);
        }
        if (!downCovered && downPayment > downAlreadyCovered)
            Apply(string.Empty, "DownPayment", downPayment - downAlreadyCovered);
        foreach (var row in rows)
        {
            if (row.Id == preferredScheduleId)
                continue;
            Apply(row.Id, "Schedule", row.Amount - row.Paid);
        }

        if (reflected > 0
            && TableExists(connection, transaction, provider, "payment_allocations")
            && ColumnExists(connection, transaction, provider, "payment_allocations", "installment_plan_id"))
        {
            using var link = Create(connection, transaction,
                "UPDATE payment_allocations SET installment_plan_id = @plan, "
                + "installment_schedule_id = @schedule, installment_collection_id = @collection "
                + "WHERE company_id = @company AND CAST(allocation_id AS TEXT) = @allocation");
            Add(link, "@plan", planId);
            Add(link, "@schedule", (object?)firstScheduleId ?? DBNull.Value);
            Add(link, "@collection", (object?)firstCollectionId ?? DBNull.Value);
            Add(link, "@company", company);
            Add(link, "@allocation", paymentAllocationId);
            link.ExecuteNonQuery();
        }
        RecomputeInstallmentPlanStatus(connection, transaction, provider, company, planId, actor);
        return reflected;
    }

    /// <summary>
    /// Releases every installment reflection of one payment
    /// allocation (voucher reversal / advance unallocation) inside
    /// the caller's transaction: released_amount is set to the full
    /// amount and the row is marked Reversed, so every total that
    /// subtracts released_amount drops it, schedule rows restore
    /// from the remaining posted collections, and a completed plan
    /// reopens. The compensating journal itself is the caller's.
    /// </summary>
    public static decimal ReleaseInstallmentAllocation(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, string paymentAllocationId, string actor, string reason)
    {
        if (!HasInstallmentSourceSchema(connection, transaction, provider))
            return 0m;
        var company = companyCode.Trim();
        var affected = new List<(string PlanId, string ScheduleId, decimal Net)>();
        using (var load = Create(connection, transaction,
            "SELECT installment_id, schedule_id, amount - released_amount "
            + "FROM installment_collections WHERE company_id = @company "
            + "AND payment_allocation_id = @allocation AND status = 'Posted'"
            + (IsPostgres(provider) ? " FOR UPDATE" : "")))
        {
            Add(load, "@company", company);
            Add(load, "@allocation", paymentAllocationId);
            using var reader = load.ExecuteReader();
            while (reader.Read())
                affected.Add((
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                    reader.IsDBNull(1) ? string.Empty : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture)));
        }
        if (affected.Count == 0)
            return 0m;
        using (var release = Create(connection, transaction,
            "UPDATE installment_collections SET released_amount = amount, status = 'Reversed', "
            + "reversed_by = @actor, reversed_at = CURRENT_TIMESTAMP, reversal_reason = @reason, "
            + "idempotency_key = NULL WHERE company_id = @company "
            + "AND payment_allocation_id = @allocation AND status = 'Posted'"))
        {
            Add(release, "@actor", actor.Trim());
            Add(release, "@reason", reason);
            Add(release, "@company", company);
            Add(release, "@allocation", paymentAllocationId);
            release.ExecuteNonQuery();
        }
        foreach (var scheduleId in affected.Select(a => a.ScheduleId)
                     .Where(id => id.Length > 0).Distinct(StringComparer.Ordinal))
            RecomputeInstallmentSchedule(connection, transaction, provider, company, scheduleId, actor);
        foreach (var planId in affected.Select(a => a.PlanId).Distinct(StringComparer.Ordinal))
            RecomputeInstallmentPlanStatus(connection, transaction, provider, company, planId, actor);
        return affected.Sum(a => a.Net);
    }

    /// <summary>Restores one schedule row from its posted, unreleased
    /// collections (tracking, legacy and voucher reflections alike).</summary>
    public static void RecomputeInstallmentSchedule(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, string scheduleId, string actor)
    {
        if (!HasInstallmentSourceSchema(connection, transaction, provider))
            return;
        decimal amount, paid;
        string? lastPaid;
        using (var load = Create(connection, transaction,
            "SELECT s.amount, "
            + "COALESCE((SELECT SUM(c.amount - c.released_amount) FROM installment_collections c "
            + "WHERE c.company_id = @company AND c.schedule_id = s.id AND c.status = 'Posted'), 0), "
            + "(SELECT MAX(c.paid_date) FROM installment_collections c "
            + "WHERE c.company_id = @company AND c.schedule_id = s.id AND c.status = 'Posted' "
            + "AND c.amount > c.released_amount) "
            + "FROM installment_schedule s WHERE s.company_id = @company AND s.id = @schedule"))
        {
            Add(load, "@company", companyCode.Trim());
            Add(load, "@schedule", scheduleId);
            using var reader = load.ExecuteReader();
            if (!reader.Read())
                return;
            amount = Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture);
            paid = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
            lastPaid = reader.IsDBNull(2)
                ? null
                : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture);
        }
        var status = paid >= amount ? "Paid" : paid > 0 ? "Partial" : "Due";
        using var update = Create(connection, transaction,
            "UPDATE installment_schedule SET paid_amount = @paid, paid_date = @date, status = @status, "
            + "updated_by = @actor, updated_at = CURRENT_TIMESTAMP "
            + "WHERE company_id = @company AND id = @schedule");
        Add(update, "@paid", paid);
        Add(update, "@date", paid > 0 && lastPaid is not null ? lastPaid[..Math.Min(10, lastPaid.Length)] : DBNull.Value);
        Add(update, "@status", status);
        Add(update, "@actor", actor.Trim());
        Add(update, "@company", companyCode.Trim());
        Add(update, "@schedule", scheduleId);
        update.ExecuteNonQuery();
    }

    /// <summary>Completes a plan only when every schedule row is paid
    /// AND an uncovered down payment has been covered; reopens a
    /// completed plan when a release makes either untrue. A cancelled
    /// plan is never resurrected.</summary>
    public static void RecomputeInstallmentPlanStatus(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, string planId, string actor)
    {
        if (!HasInstallmentSourceSchema(connection, transaction, provider))
            return;
        string status;
        decimal downPayment, downCoveredAmount;
        bool downCovered;
        long unpaidRows;
        using (var load = Create(connection, transaction,
            "SELECT i.status, i.down_payment, i.down_payment_covered, "
            + "(SELECT COUNT(*) FROM installment_schedule s WHERE s.company_id = @company "
            + "AND s.installment_id = i.id AND s.status <> 'Paid'), "
            + "COALESCE((SELECT SUM(c.amount - c.released_amount) FROM installment_collections c "
            + "WHERE c.company_id = @company AND c.installment_id = i.id "
            + "AND c.allocation_target = 'DownPayment' AND c.status = 'Posted'), 0) "
            + "FROM installments i WHERE i.company_id = @company AND i.id = @plan"))
        {
            Add(load, "@company", companyCode.Trim());
            Add(load, "@plan", planId);
            using var reader = load.ExecuteReader();
            if (!reader.Read())
                return;
            status = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "Active";
            downPayment = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
            downCovered = !reader.IsDBNull(2)
                && Convert.ToBoolean(reader.GetValue(2), CultureInfo.InvariantCulture);
            unpaidRows = Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture);
            downCoveredAmount = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture);
        }
        if (status == "Cancelled")
            return;
        var complete = unpaidRows == 0
            && (downCovered || downCoveredAmount >= downPayment);
        var next = complete ? "Completed" : "Active";
        if (next == status)
            return;
        using var update = Create(connection, transaction,
            "UPDATE installments SET status = @status, updated_by = @actor, "
            + "updated_at = CURRENT_TIMESTAMP WHERE company_id = @company AND id = @plan");
        Add(update, "@status", next);
        Add(update, "@actor", actor.Trim());
        Add(update, "@company", companyCode.Trim());
        Add(update, "@plan", planId);
        update.ExecuteNonQuery();
    }

    /// <summary>Three-way-match gate for FIFO purchase allocation,
    /// mirroring ReconciliationRepository: policy enabled (the default
    /// when no policy row exists) requires a current Pass/Warning
    /// evaluation or an audited release; anything else is skipped.</summary>
    private static bool PurchaseAllocationBlocked(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyCode, long docId)
    {
        if (!TableExists(connection, transaction, provider, "purchase_match_policies")
            || !TableExists(connection, transaction, provider, "purchase_match_evaluations"))
            return false;
        var policyEnabled = true;
        var policyVersion = 1;
        using (var policy = Create(connection, transaction,
            "SELECT is_enabled, policy_version FROM purchase_match_policies WHERE company_code = @company"))
        {
            Add(policy, "@company", companyCode.Trim());
            using var reader = policy.ExecuteReader();
            if (reader.Read())
            {
                policyEnabled = Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture);
                policyVersion = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
            }
        }
        if (!policyEnabled)
            return false;
        string? evaluationId = null;
        string? decision = null;
        var evaluationVersion = 0;
        using (var evaluation = Create(connection, transaction, """
            SELECT evaluation_id, decision, policy_version
            FROM purchase_match_evaluations
            WHERE company_code = @company AND invoice_doc_id = @doc
            ORDER BY evaluation_version DESC LIMIT 1
            """))
        {
            Add(evaluation, "@company", companyCode.Trim());
            Add(evaluation, "@doc", docId);
            using var reader = evaluation.ExecuteReader();
            if (reader.Read())
            {
                evaluationId = reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                decision = reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
                evaluationVersion = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
            }
        }
        if (evaluationId is null || evaluationVersion != policyVersion)
            return true;
        if (decision is "Pass" or "Warning")
            return false;
        if (!TableExists(connection, transaction, provider, "purchase_match_overrides"))
            return true;
        using var release = Create(connection, transaction, """
            SELECT COUNT(*) FROM purchase_match_overrides
            WHERE company_code = @company AND invoice_doc_id = @doc AND evaluation_id = @evaluation
            """);
        Add(release, "@company", companyCode.Trim());
        Add(release, "@doc", docId);
        Add(release, "@evaluation", evaluationId);
        return Convert.ToInt64(release.ExecuteScalar(), CultureInfo.InvariantCulture) == 0;
    }

    private static string ResolveCompanyGuidText(
        DbConnection connection, DbTransaction transaction, string provider, string companyCode)
    {
        if (!TableExists(connection, transaction, provider, "companies"))
            return companyCode.Trim();
        using var command = Create(connection, transaction,
            "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @company");
        Add(command, "@company", companyCode.Trim());
        var value = command.ExecuteScalar();
        return value is null or DBNull
            ? companyCode.Trim()
            : Convert.ToString(value, CultureInfo.InvariantCulture) ?? companyCode.Trim();
    }

    /// <summary>
    /// Due date for a party document (W1, migration 095): doc_date + the
    /// party's credit_days from the canonical card (resolved by ledger id
    /// in the resolved company). Null when the party or its credit_days
    /// cannot be resolved — due dates are then left unset and aging
    /// falls back to the entry date.
    /// </summary>
    public static DateOnly? ComputeDueDate(DbConnection connection, DbTransaction? transaction, string provider, string companyKey, long partyId, DateOnly docDate)
    {
        if (partyId <= 0)
            return null;
        var companyCode = ResolveCompanyCode(connection, transaction, provider, companyKey);
        using var command = Create(connection, transaction,
            $"SELECT credit_days FROM parties WHERE company_id = @company AND ledger_id = @party AND {NotDeleted(provider)}");
        Add(command, "@company", companyCode);
        Add(command, "@party", partyId);
        var value = command.ExecuteScalar();
        if (value is null or DBNull)
            return null;
        var days = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        return docDate.AddDays(Math.Max(days, 0));
    }

    public static async Task<DateOnly?> ComputeDueDateAsync(DbConnection connection, DbTransaction? transaction, string provider, string companyKey, long partyId, DateOnly docDate, CancellationToken cancellationToken = default)
    {
        if (partyId <= 0)
            return null;
        var companyCode = await ResolveCompanyCodeAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        await using var command = Create(connection, transaction,
            $"SELECT credit_days FROM parties WHERE company_id = @company AND ledger_id = @party AND {NotDeleted(provider)}");
        Add(command, "@company", companyCode);
        Add(command, "@party", partyId);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull)
            return null;
        var days = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        return docDate.AddDays(Math.Max(days, 0));
    }

    public static bool TableExists(DbConnection connection, DbTransaction? transaction, string provider, string table)
    {
        var sql = IsPostgres(provider)
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = @name"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name";
        using var command = Create(connection, transaction, sql);
        Add(command, "@name", table);
        return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    public static bool ColumnExists(DbConnection connection, DbTransaction? transaction, string provider, string table, string column)
    {
        if (IsPostgres(provider))
        {
            using var command = Create(connection, transaction,
                "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = @table AND column_name = @column");
            Add(command, "@table", table);
            Add(command, "@column", column);
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }

        // SQLite: read the table's DDL from sqlite_master (table/column are
        // internal constants at every call site, never user input).
        using var ddl = Create(connection, transaction,
            "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = @table");
        Add(ddl, "@table", table);
        var sql = Convert.ToString(ddl.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
        return sql.Contains(column, StringComparison.OrdinalIgnoreCase);
    }

    private static DbCommand Create(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction is not null)
            command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
