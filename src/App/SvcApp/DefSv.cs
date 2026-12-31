using System.Globalization;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Application.Services;

/// <summary>
/// Generic definition-set service plus the dedicated installment, loyalty and
/// delivery workflows (ribbon completion F1). All invariants are validated
/// here before the repository is touched; the repository re-checks
/// uniqueness, status transitions and balances inside its transactions as a
/// second line of defence. No fake saves: every method persists for real.
/// </summary>
public sealed class DefinitionService
{
    /// <summary>RBAC codes gating installment reads/writes at this
    /// service entry (stage 3 residual): the window check alone is
    /// not authority — every caller through the composition root
    /// carries the session predicate.</summary>
    public const string InstallmentViewPermission = "VCH.INSTALLMENT.VIEW";
    public const string InstallmentManagePermission = "VCH.INSTALLMENT.MANAGE";

    private readonly IDefinitionRepository _repository;
    private readonly Func<string, bool>? _hasPermission;

    /// <param name="hasPermission">Session predicate from the
    /// composition root. Installment access is fail-closed
    /// (2026-12-31): without a predicate every installment read and
    /// write is refused, so a caller that forgets the session
    /// context can never bypass RBAC. Generic definition sets are
    /// unaffected.</param>
    public DefinitionService(IDefinitionRepository repository, Func<string, bool>? hasPermission = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasPermission = hasPermission;
    }

    private void RequireInstallmentManage()
    {
        if (_hasPermission is null || !_hasPermission(InstallmentManagePermission))
            throw new InvalidOperationException(
                $"This operation requires the '{InstallmentManagePermission}' permission.");
    }

    private void RequireInstallmentView()
    {
        if (_hasPermission is null
            || (!_hasPermission(InstallmentViewPermission)
                && !_hasPermission(InstallmentManagePermission)))
            throw new InvalidOperationException(
                $"This operation requires the '{InstallmentViewPermission}' permission.");
    }

    internal IDefinitionRepository Repository => _repository;

    // ------------------------------------------------------------ generic sets

    public static DefSet ResolveSet(string setKey) => DefSets.Get(setKey);

    public Task<IReadOnlyList<DefRow>> ListAsync(string setKey, string companyId, CancellationToken cancellationToken = default)
        => _repository.ListAsync(ResolveSet(setKey), RequireCompany(companyId), cancellationToken);

    public async Task<string> SaveAsync(string setKey, string companyId, string? id, IReadOnlyDictionary<string, object?> values, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireActor(actor);
        ArgumentNullException.ThrowIfNull(values);
        var set = ResolveSet(setKey);
        var normalized = NormalizeValues(set, values);
        return await _repository.SaveAsync(set, companyId, id, normalized, actor, cancellationToken).ConfigureAwait(false);
    }

    public Task SoftDeleteAsync(string setKey, string companyId, string id, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireActor(actor);
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Row id is required.", nameof(id));
        return _repository.SoftDeleteAsync(ResolveSet(setKey), companyId, id, actor, cancellationToken);
    }

    public Task SetActiveAsync(string setKey, string companyId, string id, bool isActive, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireActor(actor);
        if (string.IsNullOrWhiteSpace(id))
            throw new ArgumentException("Row id is required.", nameof(id));
        return _repository.SetActiveAsync(ResolveSet(setKey), companyId, id, isActive, actor, cancellationToken);
    }

    /// <summary>
    /// Validates a raw editor value dictionary against the set descriptor:
    /// unknown columns are rejected, required columns must be non-blank,
    /// numeric/integer/date values must parse, allowed-value lists are
    /// enforced, and known range rules (percentages, amounts, weekday) hold.
    /// Returns a normalized copy (trimmed strings, parsed numbers/dates).
    /// </summary>
    public static IReadOnlyDictionary<string, object?> NormalizeValues(DefSet set, IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(values);
        var known = new HashSet<string>(set.Columns.Select(c => c.Name), StringComparer.OrdinalIgnoreCase) { "is_active" };
        foreach (var key in values.Keys)
            if (!known.Contains(key))
                throw new InvalidOperationException($"Column '{key}' is not part of definition set '{set.Key}'.");

        var result = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in set.Columns)
        {
            values.TryGetValue(column.Name, out var raw);
            result[column.Name] = NormalizeValue(set, column, raw);
        }
        if (values.TryGetValue("is_active", out var active))
            result["is_active"] = ToBool(active);
        if (string.Equals(set.Key, DefSets.PaymentMethods, StringComparison.OrdinalIgnoreCase))
            ValidatePaymentMethod(result);
        // Doc-type sets (voucher/security/payment/invoice/order types):
        // the code is a document series prefix, stored upper-case so
        // movement matching (JV-1, RCV-1) is exact, and a name in
        // either language suffices — name_en is NOT NULL in the
        // schema, so an Arabic-only name mirrors into it.
        if (result.ContainsKey("name_en") && result.ContainsKey("name_ar"))
        {
            var nameEn = result["name_en"] as string;
            var nameAr = result["name_ar"] as string;
            if (string.IsNullOrWhiteSpace(nameEn) && string.IsNullOrWhiteSpace(nameAr))
                throw new InvalidOperationException(
                    $"A name (Arabic or English) is required in set '{set.Key}'.");
            if (string.IsNullOrWhiteSpace(nameEn))
                result["name_en"] = nameAr;
        }
        if (string.Equals(set.Key, DefSets.VoucherTypes, StringComparison.OrdinalIgnoreCase)
            && result.TryGetValue("code", out var codeRaw) && codeRaw is string voucherCode)
            result["code"] = voucherCode.Trim().ToUpperInvariant();
        return result;
    }

    /// <summary>
    /// Payment-method cross-field rules (Tools → Payment Methods,
    /// owner 2026-12-17): the code is stored upper-case (tenders match
    /// it), a bank method (Card / BankTransfer / Cheque) must name its
    /// deposit account, and a method charging commission (fixed amount
    /// or percent) must name the commission expense account — posting
    /// refuses commission with nowhere to go, so the definition must
    /// refuse it first. Shortcut uniqueness across the effective
    /// (global + company) set is enforced by the repository, which can
    /// see the other rows.
    /// </summary>
    private static void ValidatePaymentMethod(Dictionary<string, object?> result)
    {
        string? Text(string key) => result.TryGetValue(key, out var v) ? v as string : null;
        decimal Num(string key) => result.TryGetValue(key, out var v) && v is decimal d ? d : 0m;

        if (Text("code") is { } code)
            result["code"] = code.Trim().ToUpperInvariant();
        if (Text("shortcut") is { } shortcut)
        {
            // Canonical shortcut shape: "Ctrl+8", "F7" — spaces around
            // the plus are typing noise, never a distinct shortcut.
            var canonical = string.Join("+",
                shortcut.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            result["shortcut"] = canonical.Length == 0 ? null : canonical;
        }

        var kind = Text("kind") ?? string.Empty;
        var isBankMethod = kind.Equals("Card", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("BankTransfer", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("Cheque", StringComparison.OrdinalIgnoreCase);
        if (isBankMethod && string.IsNullOrWhiteSpace(Text("gl_account_code")))
            throw new InvalidOperationException(
                $"A {kind} payment method requires a deposit (bank) account.");
        if ((Num("commission_pct") > 0m || Num("commission_fixed") > 0m)
            && string.IsNullOrWhiteSpace(Text("commission_account_code")))
            throw new InvalidOperationException(
                "A payment method charging commission requires a commission expense account.");
    }

    private static object? NormalizeValue(DefSet set, DefColumn column, object? raw)
    {
        var text = raw switch
        {
            null => null,
            string s => string.IsNullOrWhiteSpace(s) ? null : s.Trim(),
            _ => Convert.ToString(raw, CultureInfo.InvariantCulture)
        };
        if (text is null)
        {
            if (column.Required)
                throw new InvalidOperationException($"Field '{column.Name}' is required in set '{set.Key}'.");
            // Bool columns are switches backed by NOT NULL columns: never null.
            // Columns flagged HasDefault are NOT NULL with a schema default:
            // an unset value normalizes to the type zero instead of null.
            return column.Type switch
            {
                DefColumnType.Bool => false,
                DefColumnType.Number when column.HasDefault => 0m,
                DefColumnType.Integer when column.HasDefault => 0L,
                DefColumnType.Text when column.HasDefault => string.Empty,
                _ => null
            };
        }
        switch (column.Type)
        {
            case DefColumnType.Text:
                if (column.AllowedValues is { Count: > 0 } && !column.AllowedValues.Contains(text, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Value '{text}' is not allowed for '{column.Name}' in set '{set.Key}'. Allowed: {string.Join(", ", column.AllowedValues)}.");
                return text;
            case DefColumnType.Number:
            {
                if (!decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number) &&
                    !decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out number))
                    throw new InvalidOperationException($"Field '{column.Name}' must be a number.");
                ValidateRange(column.Name, number);
                return number;
            }
            case DefColumnType.Integer:
            {
                if (!long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
                    throw new InvalidOperationException($"Field '{column.Name}' must be a whole number.");
                ValidateRange(column.Name, integer);
                return integer;
            }
            case DefColumnType.Bool:
                return ToBool(raw);
            case DefColumnType.Date:
            {
                var candidate = text.Length >= 10 ? text[..10] : text;
                if (!DateOnly.TryParse(candidate, CultureInfo.InvariantCulture, out var date))
                    throw new InvalidOperationException($"Field '{column.Name}' must be a date (yyyy-MM-dd).");
                return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            default:
                return text;
        }
    }

    private static void ValidateRange(string columnName, decimal value)
    {
        switch (columnName)
        {
            case "discount_pct":
            case "commission_pct":
                if (value < 0 || value > 100)
                    throw new InvalidOperationException($"Field '{columnName}' must be between 0 and 100.");
                break;
            case "commission_fixed":
            case "commission_cap":
                if (value < 0)
                    throw new InvalidOperationException($"Field '{columnName}' cannot be negative.");
                break;
            case "target_amount":
            case "price":
            case "min_qty":
            case "min_order":
            case "pos_sort_order":
                if (columnName != "pos_sort_order" && value < 0)
                    throw new InvalidOperationException($"Field '{columnName}' cannot be negative.");
                break;
            case "weekday":
                if (value < 0 || value > 6)
                    throw new InvalidOperationException("Field 'weekday' must be between 0 (Sunday) and 6 (Saturday).");
                break;
            case "visit_order":
            case "sort_order":
            case "item_id":
                if (value < 0)
                    throw new InvalidOperationException($"Field '{columnName}' cannot be negative.");
                break;
        }
    }

    private static bool ToBool(object? value) => value switch
    {
        null => false,
        bool b => b,
        long l => l != 0,
        int i => i != 0,
        string s when bool.TryParse(s, out var parsed) => parsed,
        string s => s == "1",
        _ => Convert.ToBoolean(value, CultureInfo.InvariantCulture)
    };

    // ------------------------------------------------------------ installments

    /// <summary>
    /// Builds the schedule for a plan: the financed amount (total - down
    /// payment) is split into equal monthly installments rounded to cents,
    /// with the rounding remainder carried by the LAST row, so the schedule
    /// always sums exactly to the financed amount. Due dates advance monthly
    /// from the start date.
    /// </summary>
    public static IReadOnlyList<InstallmentScheduleRow> BuildSchedule(decimal totalAmount, decimal downPayment, int installmentCount, DateOnly startDate, string? frequency = null)
    {
        if (totalAmount <= 0)
            throw new InvalidOperationException("Installment total must be positive.");
        if (downPayment < 0 || downPayment >= totalAmount)
            throw new InvalidOperationException("Down payment must be at least 0 and less than the total amount.");
        if (installmentCount <= 0)
            throw new InvalidOperationException("Installment count must be positive.");
        // Money is cent-exact (ERPNext/Odoo currency precision): a
        // sub-cent total could never sum to collectable rows.
        if (decimal.Round(totalAmount, 2) != totalAmount
            || decimal.Round(downPayment, 2) != downPayment)
            throw new InvalidOperationException(
                "Installment total and down payment must be exact to the cent.");
        var financed = totalAmount - downPayment;
        // Every row must carry at least one cent: a zero/negative row
        // could never be collected and the plan could never complete.
        if (financed < installmentCount * 0.01m)
            throw new InvalidOperationException(
                "The financed amount is too small for that many installments; each installment must be at least 0.01.");
        var baseAmount = Math.Round(financed / installmentCount, 2, MidpointRounding.AwayFromZero);
        var rows = new List<InstallmentScheduleRow>(installmentCount);
        for (var i = 0; i < installmentCount; i++)
        {
            var amount = i == installmentCount - 1
                ? financed - baseAmount * (installmentCount - 1)
                : baseAmount;
            rows.Add(new InstallmentScheduleRow
            {
                Id = Guid.NewGuid().ToString(),
                Seq = i + 1,
                DueDate = InstallmentFrequencies.Advance(startDate, frequency, i),
                Amount = amount,
                PaidAmount = 0m,
                Status = ScheduleStatuses.Due
            });
        }
        return rows;
    }

    /// <summary>Source-invoice query behind the invoice Installments
    /// button: stable identity in, authoritative remaining amount,
    /// party, currency, due date and active plan out. Opening the
    /// window never creates a plan by itself (Man 2026-12-30).</summary>
    public Task<InstallmentSourceDocument?> GetInstallmentSourceAsync(
        string companyId, string docTable, long docId, CancellationToken cancellationToken = default)
    {
        if (docTable is not ("SALES" or "PURCHASE"))
            throw new ArgumentException("Source document table must be SALES or PURCHASE.", nameof(docTable));
        if (docId <= 0)
            throw new ArgumentException("A saved source invoice is required.", nameof(docId));
        RequireInstallmentView();
        return _repository.GetInstallmentSourceAsync(RequireCompany(companyId), docTable, docId, cancellationToken);
    }

    public async Task<string> CreateInstallmentAsync(string companyId, InstallmentPlan plan, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireInstallmentManage();
        RequireActor(actor);
        ArgumentNullException.ThrowIfNull(plan);
        var schedule = ValidateInstallmentPlan(plan);
        if (string.IsNullOrWhiteSpace(plan.Id))
            plan.Id = Guid.NewGuid().ToString();
        return await _repository.CreateInstallmentAsync(companyId, plan, schedule, actor, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Edits an existing plan (the window's Edit/Save). Only
    /// a plan with no collections may change; the repository enforces
    /// that inside the transaction.</summary>
    public async Task UpdateInstallmentAsync(string companyId, InstallmentPlan plan, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireInstallmentManage();
        RequireActor(actor);
        ArgumentNullException.ThrowIfNull(plan);
        if (string.IsNullOrWhiteSpace(plan.Id))
            throw new InvalidOperationException("Select an installment plan to edit.");
        var schedule = ValidateInstallmentPlan(plan);
        await _repository.UpdateInstallmentAsync(companyId, plan, schedule, actor, cancellationToken).ConfigureAwait(false);
    }

    private static IReadOnlyList<InstallmentScheduleRow> ValidateInstallmentPlan(InstallmentPlan plan)
    {
        if (string.IsNullOrWhiteSpace(plan.PartyCode))
            throw new InvalidOperationException("Party code is required for an installment plan.");
        if (!InstallmentPartyTypes.All.Contains(plan.PartyType))
            plan.PartyType = InstallmentPartyTypes.Customer;
        if (!InstallmentFrequencies.All.Contains(plan.Frequency))
            plan.Frequency = InstallmentFrequencies.Monthly;
        if (plan.AlertDaysBefore is < 0 or > 365)
            throw new InvalidOperationException("Alert lead must be between 0 (same day) and 365 days.");
        if ((plan.PartyType is InstallmentPartyTypes.Employee or InstallmentPartyTypes.Account)
            && string.IsNullOrWhiteSpace(plan.AccountCode))
            throw new InvalidOperationException("A GL account is required for an employee-advance or account installment plan.");
        // Man 2026-12-30: exactly two modes. Independent tracking
        // must carry no source identity at all, so it can never be
        // mistaken for (or silently become) a linked plan. Advanced
        // requires the stable source identity; the repository then
        // re-reads the invoice inside the creation transaction and
        // validates party, currency and live remaining amount.
        if (!InstallmentModes.All.Contains(plan.Mode))
            throw new InvalidOperationException("Installment mode must be Independent or Advanced.");
        if (plan.IsAdvanced)
        {
            if (plan.SourceDocTable is not ("SALES" or "PURCHASE") || plan.SourceDocId is not > 0)
                throw new InvalidOperationException(
                    "An advanced installment plan requires a saved source invoice.");
            // The source invoice is authoritative for party type:
            // a sales source is a customer plan, a purchase source
            // a supplier plan, whatever default the caller carried.
            plan.PartyType = plan.SourceDocTable == "SALES"
                ? InstallmentPartyTypes.Customer
                : InstallmentPartyTypes.Supplier;
        }
        else
        {
            plan.SourceDocTable = null;
            plan.SourceDocKind = null;
            plan.SourceDocId = null;
            plan.SourceDocNo = null;
            plan.SourcePartyId = null;
            plan.SourceTotalAmount = null;
            plan.SourcePaidAtCreation = null;
            plan.SourceDueDate = null;
            // An independent down payment is a manual calculation
            // input only; it posts nothing and is owed to no voucher.
            plan.DownPaymentCovered = true;
        }
        var schedule = BuildSchedule(plan.TotalAmount, plan.DownPayment, plan.InstallmentCount, plan.StartDate, plan.Frequency);
        plan.PartyCode = plan.PartyCode.Trim();
        if (!InstallmentStatuses.All.Contains(plan.Status))
            plan.Status = InstallmentStatuses.Active;
        return schedule;
    }

    public Task<IReadOnlyList<InstallmentPlan>> ListInstallmentsAsync(string companyId, string? partyCode = null, string? status = null, CancellationToken cancellationToken = default)
    {
        RequireInstallmentView();
        return _repository.ListInstallmentsAsync(RequireCompany(companyId), partyCode, status, cancellationToken);
    }

    public Task<IReadOnlyList<InstallmentScheduleRow>> ListScheduleAsync(string companyId, string installmentId, CancellationToken cancellationToken = default)
    {
        RequireInstallmentView();
        if (string.IsNullOrWhiteSpace(installmentId))
            throw new ArgumentException("Installment plan is required.", nameof(installmentId));
        return _repository.ListScheduleAsync(RequireCompany(companyId), installmentId, cancellationToken);
    }

    public Task DeleteInstallmentAsync(string companyId, string installmentId, string actor, CancellationToken cancellationToken = default)
    {
        RequireActor(actor);
        RequireInstallmentManage();
        if (string.IsNullOrWhiteSpace(installmentId))
            throw new ArgumentException("Installment plan is required.", nameof(installmentId));
        return _repository.SoftDeleteInstallmentAsync(RequireCompany(companyId), installmentId, actor, cancellationToken);
    }

    /// <summary>Marks one independent schedule row as tracked-paid.
    /// No cash account, journal, party ledger or invoice allocation
    /// is involved; advanced rows settle through vouchers only.</summary>
    public Task<InstallmentCollectionResult> CollectInstallmentAsync(string companyId, string scheduleId, decimal amount, DateOnly paidDate, string cashAccountCode, string actor, string? idempotencyKey = null, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireInstallmentManage();
        RequireActor(actor);
        if (string.IsNullOrWhiteSpace(scheduleId))
            throw new ArgumentException("Schedule row is required.", nameof(scheduleId));
        if (amount <= 0)
            throw new InvalidOperationException("Collection amount must be positive.");
        if (decimal.Round(amount, 2) != amount)
            throw new InvalidOperationException("Collection amount must be exact to the cent.");
        return _repository.CollectInstallmentAsync(companyId, scheduleId, amount, paidDate, cashAccountCode?.Trim() ?? string.Empty, actor, string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim(), cancellationToken);
    }

    public Task<IReadOnlyList<InstallmentCollection>> ListInstallmentCollectionsAsync(string companyId, string installmentId, CancellationToken cancellationToken = default)
    {
        RequireInstallmentView();
        if (string.IsNullOrWhiteSpace(installmentId))
            throw new ArgumentException("Installment plan is required.", nameof(installmentId));
        return _repository.ListInstallmentCollectionsAsync(RequireCompany(companyId), installmentId, cancellationToken);
    }

    public Task ReverseInstallmentCollectionAsync(string companyId, string collectionId, DateOnly reversalDate, string reason, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireInstallmentManage();
        RequireActor(actor);
        if (string.IsNullOrWhiteSpace(collectionId))
            throw new ArgumentException("Collection is required.", nameof(collectionId));
        if (string.IsNullOrWhiteSpace(reason))
            throw new InvalidOperationException("A reason is required to reverse an installment collection.");
        return _repository.ReverseInstallmentCollectionAsync(companyId, collectionId, reversalDate, reason.Trim(), actor, cancellationToken);
    }

    /// <summary>Due-installment alerts for today: every active plan
    /// row whose alert day (due date minus the user-entered lead:
    /// same day, 1, 2, a week...) has arrived and that still owes
    /// money, not already alerted today.</summary>
    public Task<IReadOnlyList<InstallmentDueAlert>> ListInstallmentDueAlertsAsync(string companyId, DateOnly today, CancellationToken cancellationToken = default)
    {
        RequireInstallmentView();
        return _repository.ListInstallmentDueAlertsAsync(RequireCompany(companyId), today, cancellationToken);
    }

    public Task MarkInstallmentAlertsShownAsync(string companyId, IReadOnlyList<string> scheduleIds, DateOnly today, CancellationToken cancellationToken = default)
    {
        RequireInstallmentView();
        return _repository.MarkInstallmentAlertsShownAsync(RequireCompany(companyId), scheduleIds, today, cancellationToken);
    }

    /// <summary>Account-name search for the plan header: typing part
    /// of a customer / supplier / employee / account name resolves
    /// it (multi-part, any order).</summary>
    public Task<IReadOnlyList<InstallmentPartyMatch>> SearchInstallmentPartiesAsync(string companyId, string partyType, string text, CancellationToken cancellationToken = default)
    {
        RequireInstallmentView();
        return _repository.SearchInstallmentPartiesAsync(RequireCompany(companyId), partyType, text?.Trim() ?? string.Empty, cancellationToken);
    }

    // ----------------------------------------------------------------- loyalty

    public Task<IReadOnlyList<LoyaltyAccount>> ListLoyaltyAccountsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.ListLoyaltyAccountsAsync(RequireCompany(companyId), cancellationToken);

    public Task<IReadOnlyList<LoyaltyEntry>> ListLoyaltyEntriesAsync(string companyId, string accountId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(accountId))
            throw new ArgumentException("Loyalty account is required.", nameof(accountId));
        return _repository.ListLoyaltyEntriesAsync(RequireCompany(companyId), accountId, cancellationToken);
    }

    public Task<decimal> EarnPointsAsync(string companyId, string partyCode, decimal points, string? docRef, string? notes, string actor, CancellationToken cancellationToken = default)
    {
        if (points <= 0)
            throw new InvalidOperationException("Earned points must be positive.");
        RequireActor(actor);
        return _repository.AdjustLoyaltyAsync(RequireCompany(companyId), partyCode, points, docRef, notes, actor, cancellationToken);
    }

    /// <summary>Redeems points; the repository rejects the redemption inside its transaction when the balance is insufficient.</summary>
    public Task<decimal> RedeemPointsAsync(string companyId, string partyCode, decimal points, string? docRef, string? notes, string actor, CancellationToken cancellationToken = default)
    {
        if (points <= 0)
            throw new InvalidOperationException("Redeemed points must be positive.");
        RequireActor(actor);
        return _repository.AdjustLoyaltyAsync(RequireCompany(companyId), partyCode, -points, docRef, notes, actor, cancellationToken);
    }

    // ---------------------------------------------------------------- delivery

    public Task<IReadOnlyList<DeliveryRequest>> ListDeliveryRequestsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.ListDeliveryRequestsAsync(RequireCompany(companyId), cancellationToken);

    public async Task<string> SaveDeliveryRequestAsync(string companyId, DeliveryRequest request, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireActor(actor);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Amount < 0)
            throw new InvalidOperationException("Delivery request amount cannot be negative.");
        if (request.DocNo < 0)
            throw new InvalidOperationException("Delivery request number cannot be negative.");
        if (!DeliveryStatuses.All.Contains(request.Status))
            throw new InvalidOperationException($"Unknown delivery status '{request.Status}'.");
        return await _repository.SaveDeliveryRequestAsync(companyId, request, actor, cancellationToken).ConfigureAwait(false);
    }

    public Task SetDeliveryStatusAsync(string companyId, string requestId, string newStatus, string? driverCode, string actor, CancellationToken cancellationToken = default, string? receivedBy = null, byte[]? signatureImage = null)
    {
        RequireCompany(companyId);
        RequireActor(actor);
        if (string.IsNullOrWhiteSpace(requestId))
            throw new ArgumentException("Delivery request is required.", nameof(requestId));
        if (!DeliveryStatuses.All.Contains(newStatus))
            throw new InvalidOperationException($"Unknown delivery status '{newStatus}'.");
        return _repository.SetDeliveryStatusAsync(companyId, requestId, newStatus, driverCode, actor, cancellationToken, receivedBy, signatureImage);
    }

    /// <summary>
    /// Proof-of-delivery completion (sales cycle W4): the Delivered
    /// transition REQUIRES the receiver's name; the repository stamps
    /// delivered_at automatically and stores the optional signature.
    /// </summary>
    public Task DeliverWithProofAsync(string companyId, string requestId, string receivedBy, byte[]? signatureImage, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireActor(actor);
        if (string.IsNullOrWhiteSpace(requestId))
            throw new ArgumentException("Delivery request is required.", nameof(requestId));
        if (string.IsNullOrWhiteSpace(receivedBy))
            throw new InvalidOperationException("The name of the person who received the delivery is required (proof of delivery).");
        return _repository.SetDeliveryStatusAsync(
            companyId, requestId, DeliveryStatuses.Delivered, null, actor, cancellationToken,
            receivedBy.Trim(), signatureImage);
    }

    public Task DeleteDeliveryRequestAsync(string companyId, string requestId, string actor, CancellationToken cancellationToken = default)
    {
        RequireActor(actor);
        if (string.IsNullOrWhiteSpace(requestId))
            throw new ArgumentException("Delivery request is required.", nameof(requestId));
        return _repository.SoftDeleteDeliveryRequestAsync(RequireCompany(companyId), requestId, actor, cancellationToken);
    }

    public Task<IReadOnlyList<DriverSettlement>> ListDriverSettlementsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.ListDriverSettlementsAsync(RequireCompany(companyId), cancellationToken);

    public Task<string> CloseDriverCashAsync(string companyId, string driverCode, DateOnly settleDate, decimal collectedAmount, decimal feesAmount, string actor, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        RequireActor(actor);
        if (string.IsNullOrWhiteSpace(driverCode))
            throw new InvalidOperationException("Driver code is required to close driver cash.");
        if (collectedAmount < 0)
            throw new InvalidOperationException("Collected amount cannot be negative.");
        if (feesAmount < 0)
            throw new InvalidOperationException("Fees cannot be negative.");
        if (feesAmount > collectedAmount)
            throw new InvalidOperationException("Fees cannot exceed the collected amount.");
        return _repository.CloseDriverCashAsync(companyId, driverCode.Trim(), settleDate, collectedAmount, feesAmount, actor, cancellationToken);
    }

    // ------------------------------------------------------------------ guards

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static string RequireActor(string actor)
    {
        if (string.IsNullOrWhiteSpace(actor))
            throw new InvalidOperationException("A current user is required for audited writes.");
        return actor;
    }
}
