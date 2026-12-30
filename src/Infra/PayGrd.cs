using System.Data.Common;
using System.Globalization;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.Infrastructure;

/// <summary>
/// Three-way-match payment guard for money leaving the company to a
/// supplier WITHOUT an invoice allocation: payment vouchers (PAY) and
/// outgoing / endorsed cheques. Allocation itself is guarded per
/// invoice in ReconciliationRepository, but a voucher or cheque debits
/// the payable account and puts cash in the supplier's hands before any
/// allocation exists — paying first and allocating later (or never)
/// bypassed the Blocked decision entirely, including the mandatory
/// default (receipt match required, warn above 1%, block above 5%,
/// no-receipt inventory invoice blocked until an auditor releases it).
///
/// Rule: while the company policy is enabled, a supplier payment may
/// not exceed what could still be allocated to ELIGIBLE payables of
/// that supplier in that currency:
///   open amount of posted purchase invoices whose latest evaluation
///   (under the current policy version) is Pass or Warning, or Blocked
///   with an audited release,
///   + net opening-balance payable (OPN credit),
///   - net purchase-return debits (PRT),
///   - unallocated payment/installment debits already in party_ledger,
///   - cheques already committed to the same supplier: issued AND
///     cleared outgoing cheques, plus incoming cheques endorsed to
///     the supplier. A cleared/endorsed cheque has already paid the
///     supplier but writes no party-ledger row and does not reduce
///     any invoice's open amount, so counting only Issued cheques
///     freed the eligible room at collection and let a second payment
///     settle a Blocked invoice with the same room.
/// Anything above that remainder can only settle a Blocked,
/// unevaluated, or stale-policy invoice, so it is refused with
/// PUR-1022 before any GL or ledger write commits. An explicitly
/// disabled policy preserves the pre-control behavior, exactly as in
/// allocation. Supplier advances (PAY flagged IsAdvance against a PO)
/// are NOT guarded here: the money is a prepayment asset, and applying
/// it to an invoice is allocation-guarded.
///
/// Cheques carry no party id, only a GL account and a free-text party
/// name. An outgoing cheque is a supplier payment when its debit
/// account is the payable account (2201 or the PAYABLE role account)
/// or a supplier's configured gl_account_code. The supplier is then
/// resolved exactly: a supplier-specific account identifies its
/// supplier; otherwise the party name must match exactly one supplier
/// (code, English name, or Arabic name). An unidentifiable supplier
/// payment fails closed — typing a name that matches nobody must not
/// be a way around the block.
/// </summary>
public static class PurchaseMatchPaymentGuard
{
    private const decimal Tolerance = 0.005m;

    /// <summary>True when the mandatory three-way-match policy governs
    /// this company: an enabled stored policy, or no stored policy at
    /// all (the mandatory default). Only an explicitly disabled stored
    /// policy returns false. Missing control tables fail closed.</summary>
    public static bool PolicyEnabled(
        DbConnection connection, DbTransaction? transaction, string provider, string companyCode)
        => ReadPolicy(connection, transaction, provider, companyCode).Enabled;

    private static (bool Enabled, int Version) ReadPolicy(
        DbConnection connection, DbTransaction? transaction, string provider, string companyCode)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "purchase_match_policies")
            || !PartyLedger.TableExists(connection, transaction, provider, "purchase_match_evaluations")
            || !PartyLedger.TableExists(connection, transaction, provider, "purchase_match_overrides"))
            throw new AppError(ErrorCodes.PurchaseMatchPaymentBlocked,
                "Purchase three-way-match controls are not installed; the supplier payment cannot be made safely.",
                companyCode.Trim(), "0", "0", string.Empty);
        // PostgreSQL: lock the policy row for the caller's
        // transaction so two concurrent supplier payments cannot both
        // read the same eligible room and both post (the allocation
        // gate serializes on the invoice row the same way). SQLite
        // serializes writers at the database level.
        var lockClause = transaction is not null && PartyLedger.IsPostgres(provider)
            ? " FOR UPDATE" : string.Empty;
        using var command = Create(connection, transaction,
            "SELECT is_enabled, policy_version FROM purchase_match_policies WHERE company_code = @company" + lockClause);
        Add(command, "@company", companyCode.Trim());
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            return (true, 1);
        return (Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture));
    }

    /// <summary>Refuses a supplier payment (voucher or cheque) that
    /// exceeds the supplier's eligible payable remainder. No-op when
    /// the policy is explicitly disabled.</summary>
    public static void EnsureSupplierPaymentAllowed(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, Guid companyGuid, long supplierLedgerId,
        decimal amount, string currencyCode, string paymentLabel,
        Guid? excludeChequeId = null)
    {
        if (amount <= 0m) return;
        var policy = ReadPolicy(connection, transaction, provider, companyCode);
        if (!policy.Enabled) return;
        var currency = NormalizeCurrency(currencyCode);
        var eligible = EligibleInvoiceOpen(connection, transaction, provider,
                companyCode, companyGuid, supplierLedgerId, currency, policy.Version)
            + NetLedgerSide(connection, transaction, provider, companyCode,
                supplierLedgerId, currency, "OPN", creditSide: true)
            - NetLedgerSide(connection, transaction, provider, companyCode,
                supplierLedgerId, currency, "PRT", creditSide: false)
            - UnallocatedPayments(connection, transaction, provider, companyCode,
                supplierLedgerId, currency)
            - CommittedCheques(connection, transaction, provider, companyCode,
                companyGuid, supplierLedgerId, currency, excludeChequeId);
        if (amount > eligible + Tolerance)
            throw new AppError(ErrorCodes.PurchaseMatchPaymentBlocked,
                $"Supplier payment '{paymentLabel}' of {amount:N2} {currency} exceeds the {Math.Max(eligible, 0m):N2} {currency} still payable on three-way-matched invoices (Pass/Warning or audited release). The remainder would settle a blocked, unevaluated, or no-receipt invoice; re-evaluate it or obtain an authorized release before paying.",
                paymentLabel,
                amount.ToString("N2", CultureInfo.InvariantCulture),
                Math.Max(eligible, 0m).ToString("N2", CultureInfo.InvariantCulture),
                currency);
    }

    /// <summary>Guards a batch of outgoing cheques (and, with a single
    /// synthetic row, an endorsement to a supplier account): cheques
    /// debiting a non-supplier account pass untouched; supplier
    /// cheques are grouped by resolved supplier + currency so a batch
    /// cannot split one blocked payment into passing pieces.</summary>
    public static void EnsureChequePaymentsAllowed(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, Guid companyGuid, IReadOnlyList<Cheque> cheques)
    {
        // Resolve first: a batch with no supplier-payable cheque never
        // touches the match tables (legacy/minimal databases issuing
        // ordinary expense cheques keep working).
        var groups = new Dictionary<(long Supplier, string Currency), (decimal Amount, string Label)>();
        Cheque? unresolved = null;
        string unresolvedAccount = string.Empty;
        foreach (var cheque in cheques)
        {
            var account = cheque.PartyAccountCode?.Trim() ?? string.Empty;
            if (account.Length == 0) continue;
            var supplier = ResolveChequeSupplier(connection, transaction, provider,
                companyCode, companyGuid, account, cheque.PartyName ?? cheque.DrawerName,
                out var isSupplierPayment);
            if (!isSupplierPayment) continue;
            if (supplier is null)
            {
                unresolved ??= cheque;
                unresolvedAccount = account;
                continue;
            }
            var key = (supplier.Value, NormalizeCurrency(cheque.CurrencyCode));
            groups.TryGetValue(key, out var group);
            groups[key] = (group.Amount + cheque.Amount,
                group.Label is null ? cheque.ChequeNo : group.Label + ", " + cheque.ChequeNo);
        }
        if (groups.Count == 0 && unresolved is null) return;
        if (!PolicyEnabled(connection, transaction, provider, companyCode)) return;
        if (unresolved is not null)
            throw new AppError(ErrorCodes.PurchaseMatchPaymentBlocked,
                $"Cheque '{unresolved.ChequeNo}' debits supplier payable account '{unresolvedAccount}' but its party name does not identify exactly one supplier, so the three-way-match payment block cannot be verified. Name the supplier exactly (code or registered name) or pay through a payment voucher linked to the supplier.",
                unresolved.ChequeNo,
                unresolved.Amount.ToString("N2", CultureInfo.InvariantCulture),
                "0", NormalizeCurrency(unresolved.CurrencyCode));
        foreach (var ((supplier, currency), (amount, label)) in groups)
            EnsureSupplierPaymentAllowed(connection, transaction, provider,
                companyCode, companyGuid, supplier, amount, currency, label);
    }

    /// <summary>Resolves the supplier an outgoing cheque pays, or null
    /// when the debit account is a supplier-payable account but no
    /// single supplier can be identified. <paramref name="isSupplierPayment"/>
    /// is false when the account is neither the payable account nor any
    /// supplier's configured GL account (an ordinary expense cheque).</summary>
    public static long? ResolveChequeSupplier(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, Guid companyGuid, string accountCode, string? partyName,
        out bool isSupplierPayment)
    {
        var account = accountCode.Trim();
        var payableCodes = PayableAccountCodes(connection, transaction, provider, companyGuid);
        var glSuppliers = SuppliersByGlAccount(connection, transaction, provider, companyCode, account);
        isSupplierPayment = payableCodes.Contains(account) || glSuppliers.Count > 0;
        if (!isSupplierPayment) return null;
        if (glSuppliers.Count == 1) return glSuppliers[0].LedgerId;
        var candidates = glSuppliers.Count > 1
            ? glSuppliers
            : AllSuppliers(connection, transaction, provider, companyCode);
        var name = partyName?.Trim() ?? string.Empty;
        if (name.Length == 0) return null;
        var matches = candidates.Where(s =>
            string.Equals(s.Code, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.NameEn, name, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.NameAr, name, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count == 1 ? matches[0].LedgerId : null;
    }

    /// <summary>Every GL account whose debit pays a supplier: the
    /// payable control account (2201 / PAYABLE role) plus each
    /// supplier's configured gl_account_code. Manual journal vouchers
    /// debiting any of these are supplier payments for guard purposes
    /// even when they name no supplier.</summary>
    public static HashSet<string> SupplierPaymentAccountCodes(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, Guid companyGuid)
    {
        var codes = PayableAccountCodes(connection, transaction, provider, companyGuid);
        if (PartyLedger.TableExists(connection, transaction, provider, "parties")
            && PartyLedger.ColumnExists(connection, transaction, provider, "parties", "gl_account_code"))
        {
            using var command = Create(connection, transaction,
                $"SELECT DISTINCT gl_account_code FROM parties WHERE company_id = @company AND kind = 'S' AND gl_account_code IS NOT NULL AND gl_account_code <> '' AND {PartyLedger.NotDeleted(provider)}");
            Add(command, "@company", companyCode.Trim());
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var code = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)?.Trim();
                if (!string.IsNullOrWhiteSpace(code)) codes.Add(code);
            }
        }
        return codes;
    }

    private sealed record SupplierRow(long LedgerId, string Code, string? NameEn, string? NameAr);

    private static HashSet<string> PayableAccountCodes(
        DbConnection connection, DbTransaction? transaction, string provider, Guid companyGuid)
    {
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { GlAccounts.Payable };
        if (companyGuid != Guid.Empty && transaction is not null)
        {
            var roleCode = GlPosting.TryResolveAccountCodeByRole(
                connection, transaction, provider, companyGuid, GlPosting.Roles.Payable);
            if (!string.IsNullOrWhiteSpace(roleCode)) codes.Add(roleCode.Trim());
        }
        return codes;
    }

    private static List<SupplierRow> SuppliersByGlAccount(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, string accountCode)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "parties")
            || !PartyLedger.ColumnExists(connection, transaction, provider, "parties", "gl_account_code"))
            return new List<SupplierRow>();
        return ReadSuppliers(connection, transaction, provider,
            $"SELECT ledger_id, code, name_en, name_ar FROM parties WHERE company_id = @company AND kind = 'S' AND gl_account_code = @account AND {PartyLedger.NotDeleted(provider)}",
            companyCode, accountCode);
    }

    private static List<SupplierRow> AllSuppliers(
        DbConnection connection, DbTransaction? transaction, string provider, string companyCode)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "parties"))
            return new List<SupplierRow>();
        return ReadSuppliers(connection, transaction, provider,
            $"SELECT ledger_id, code, name_en, name_ar FROM parties WHERE company_id = @company AND kind = 'S' AND {PartyLedger.NotDeleted(provider)}",
            companyCode, null);
    }

    private static List<SupplierRow> ReadSuppliers(
        DbConnection connection, DbTransaction? transaction, string provider,
        string sql, string companyCode, string? accountCode)
    {
        var rows = new List<SupplierRow>();
        using var command = Create(connection, transaction, sql);
        Add(command, "@company", companyCode.Trim());
        if (accountCode is not null) Add(command, "@account", accountCode);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (reader.IsDBNull(0)) continue;
            rows.Add(new SupplierRow(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                reader.IsDBNull(2) ? null : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture),
                reader.IsDBNull(3) ? null : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture)));
        }
        return rows;
    }

    /// <summary>Open amount of posted purchase invoices that may be
    /// paid now: latest evaluation under the current policy version is
    /// Pass/Warning, or Blocked with an audited release for that exact
    /// evaluation. Mirrors the allocation gate in RecRp.</summary>
    private static decimal EligibleInvoiceOpen(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, Guid companyGuid, long supplierLedgerId,
        string currency, int policyVersion)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "purchase_documents"))
            return 0m;
        var withholding = PartyLedger.ColumnExists(connection, transaction, provider,
                "purchase_documents", "withholding_amount")
            ? "COALESCE(d.withholding_amount, 0)" : "0";
        using var command = Create(connection, transaction, $"""
            SELECT COALESCE(SUM(d.grand_total - {withholding} - d.paid_amount), 0)
            FROM purchase_documents d
            JOIN purchase_match_evaluations e
              ON e.company_code = @company AND e.invoice_doc_id = d.doc_id
             AND e.policy_version = @policyVersion
             AND e.evaluation_version = (
                    SELECT MAX(e2.evaluation_version) FROM purchase_match_evaluations e2
                    WHERE e2.company_code = @company AND e2.invoice_doc_id = d.doc_id)
            WHERE CAST(d.company_id AS TEXT) IN (@company, @companyGuid)
              AND d.doc_kind = 'PUR' AND d.status = 'Posted'
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND d.party_id = @supplier
              AND COALESCE(NULLIF(d.currency_code, ''), @companyCurrency) = @currency
              AND d.grand_total - {withholding} - d.paid_amount > 0
              AND (e.decision IN ('Pass', 'Warning')
                   OR (e.decision = 'Blocked' AND EXISTS (
                        SELECT 1 FROM purchase_match_overrides o
                        WHERE o.company_code = @company
                          AND o.invoice_doc_id = d.doc_id
                          AND o.evaluation_id = e.evaluation_id)))
            """);
        Add(command, "@company", companyCode.Trim());
        Add(command, "@companyGuid", companyGuid.ToString("D"));
        Add(command, "@policyVersion", policyVersion);
        Add(command, "@supplier", supplierLedgerId);
        Add(command, "@currency", currency);
        Add(command, "@companyCurrency", CoCur.Resolve(connection, transaction, provider, companyCode) ?? string.Empty);
        return ScalarDecimal(command);
    }

    /// <summary>Net party-ledger side for one document kind (OPN
    /// credit opening payable, PRT debit purchase returns), excluding
    /// rows whose journal was reversed — the mirror row of a reversal
    /// carries the opposite side and must not double-count.</summary>
    private static decimal NetLedgerSide(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, long supplierLedgerId, string currency,
        string docKind, bool creditSide)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "party_ledger"))
            return 0m;
        var side = creditSide ? "l.credit - l.debit" : "l.debit - l.credit";
        using var command = Create(connection, transaction, $"""
            SELECT COALESCE(SUM({side}), 0) FROM party_ledger l
            WHERE l.company_id = @company AND l.party_kind = 'S'
              AND l.party_id = @supplier AND l.doc_kind = @kind
              AND COALESCE(NULLIF(l.currency_code, ''), @companyCurrency) = @currency
              {ActiveJournalPredicate(connection, transaction, provider)}
            """);
        Add(command, "@company", companyCode.Trim());
        Add(command, "@supplier", supplierLedgerId);
        Add(command, "@kind", docKind);
        Add(command, "@currency", currency);
        Add(command, "@companyCurrency", CoCur.Resolve(connection, transaction, provider, companyCode) ?? string.Empty);
        return ScalarDecimal(command);
    }

    /// <summary>Payment/installment debits already handed to the
    /// supplier but not yet allocated: they consume eligible room
    /// first, so a second voucher cannot spend the same room again.</summary>
    private static decimal UnallocatedPayments(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, long supplierLedgerId, string currency)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "party_ledger"))
            return 0m;
        var allocated = PartyLedger.TableExists(connection, transaction, provider, "payment_allocations")
            ? """
              - COALESCE((SELECT SUM(a.amount) FROM payment_allocations a
                          WHERE a.company_id = l.company_id
                            AND a.payment_ledger_id = l.ledger_id
                            AND COALESCE(a.source_kind, 'PAYMENT') = 'PAYMENT'), 0)
              """
            : string.Empty;
        using var command = Create(connection, transaction, $"""
            SELECT COALESCE(SUM(l.debit {allocated}), 0) FROM party_ledger l
            WHERE l.company_id = @company AND l.party_kind = 'S'
              AND l.party_id = @supplier AND l.doc_kind IN ('PAY', 'INS')
              AND l.debit > 0
              AND COALESCE(NULLIF(l.currency_code, ''), @companyCurrency) = @currency
              {ActiveJournalPredicate(connection, transaction, provider)}
            """);
        Add(command, "@company", companyCode.Trim());
        Add(command, "@supplier", supplierLedgerId);
        Add(command, "@currency", currency);
        Add(command, "@companyCurrency", CoCur.Resolve(connection, transaction, provider, companyCode) ?? string.Empty);
        return ScalarDecimal(command);
    }

    private static string ActiveJournalPredicate(
        DbConnection connection, DbTransaction? transaction, string provider)
        => PartyLedger.ColumnExists(connection, transaction, provider, "party_ledger", "journal_entry_id")
            && PartyLedger.TableExists(connection, transaction, provider, "journal_entries")
            ? """
              AND (l.journal_entry_id IS NULL OR NOT EXISTS (
                    SELECT 1 FROM journal_entries j
                    JOIN companies c
                      ON CAST(c.company_id AS TEXT) = CAST(j.company_id AS TEXT)
                    WHERE c.company_code = l.company_id
                      AND CAST(j.journal_entry_id AS TEXT) = CAST(l.journal_entry_id AS TEXT)
                      AND j.status = 2))
              """
            : string.Empty;

    /// <summary>Cheques already committed to this supplier
    /// (identified the same way as a new cheque): outgoing cheques
    /// that are Issued (committed, not yet collected) or Cleared
    /// (collected — the supplier has the money), and incoming
    /// cheques Endorsed to a supplier account. None of these writes
    /// a party-ledger row or reduces an invoice's open amount, so
    /// without this term the eligible room a cheque consumed would
    /// be freed at collection/endorsement and a second payment
    /// could spend it on a Blocked invoice. Cancelled cheques are
    /// excluded: their issue GL was reversed, so the room is
    /// genuinely back. The cheque being cleared right now is
    /// excluded by id — the clearance guard re-checks its own
    /// amount against the room left by everything else.</summary>
    private static decimal CommittedCheques(
        DbConnection connection, DbTransaction? transaction, string provider,
        string companyCode, Guid companyGuid, long supplierLedgerId,
        string currency, Guid? excludeChequeId)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "cheques"))
            return 0m;
        var hasEndorsed = PartyLedger.ColumnExists(
            connection, transaction, provider, "cheques", "endorsed_to_account_code");
        var rows = new List<(string Id, string Account, string? Name, decimal Amount)>();
        using (var command = Create(connection, transaction, $"""
            SELECT id, direction, status, party_account_code,
                   {(hasEndorsed ? "endorsed_to_account_code" : "NULL")},
                   party_name, drawer_name, amount
            FROM cheques
            WHERE company_id = @company
              AND ((direction = 'OUT' AND status IN ('Issued', 'Cleared'))
                   OR (direction = 'IN' AND status = 'Endorsed'))
              AND COALESCE(NULLIF(currency_code, ''), @companyCurrency) = @currency
              AND {PartyLedger.NotDeleted(provider)}
            """))
        {
            Add(command, "@company", companyCode.Trim());
            Add(command, "@currency", currency);
        Add(command, "@companyCurrency", CoCur.Resolve(connection, transaction, provider, companyCode) ?? string.Empty);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var direction = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
                // An endorsed incoming cheque pays through its
                // endorsed-to account; its party account is the
                // customer's receivable. The drawer name is the
                // customer, never the supplier, so only a
                // supplier-specific account can attribute it —
                // the same rule the endorsement guard applies.
                var endorsed = direction == "IN";
                rows.Add((
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                    reader.IsDBNull(endorsed ? 4 : 3) ? string.Empty
                        : Convert.ToString(reader.GetValue(endorsed ? 4 : 3), CultureInfo.InvariantCulture) ?? string.Empty,
                    endorsed ? null
                        : reader.IsDBNull(5)
                            ? (reader.IsDBNull(6) ? null : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture))
                            : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture)));
            }
        }
        var total = 0m;
        foreach (var row in rows)
        {
            if (excludeChequeId is Guid excluded
                && string.Equals(row.Id, excluded.ToString("D"), StringComparison.OrdinalIgnoreCase))
                continue;
            if (row.Account.Trim().Length == 0) continue;
            var supplier = ResolveChequeSupplier(connection, transaction, provider,
                companyCode, companyGuid, row.Account, row.Name, out _);
            if (supplier == supplierLedgerId) total += row.Amount;
        }
        return total;
    }

    private static string NormalizeCurrency(string? currencyCode)
        => CoCur.Normalize(currencyCode);

    private static decimal ScalarDecimal(DbCommand command)
    {
        var value = command.ExecuteScalar();
        return value is null or DBNull
            ? 0m
            : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static DbCommand Create(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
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
