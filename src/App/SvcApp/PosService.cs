using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Application.Services;

/// <summary>
/// POS application service (migration 066, docs/BUILD_POS.md). All
/// invariants are validated here before the repository is touched (the
/// repository re-checks state inside its transactions, and the posting
/// path re-checks the session inside ITS transaction):
///   * a session opens with a non-negative counted float, on one
///     terminal, for one cashier (POS-1002 on a second open);
///   * sale tenders must settle the bill exactly — over-tendered cash
///     is change, on-account needs a named party (POS-1004/1005, the
///     pure PosTenderMath);
///   * a sale outside an open session is refused with POS-1001 unless
///     the company EXPLICITLY enabled session-less mode in pos_settings
///     AND the caller holds the bypass permission (POS-1010);
///   * return quantities never exceed what the original bill still
///     has returnable (POS-1006).
/// </summary>
public sealed class PosService
{
    private readonly IPosRepository _repository;

    public PosService(IPosRepository repository)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
    }

    internal IPosRepository Repository => _repository;

    // ---- Sessions -------------------------------------------------------
    public async Task<PosSession> OpenSessionAsync(string companyId, string terminalCode, string cashier, int? warehouseId, string currencyCode, decimal openingCash, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (string.IsNullOrWhiteSpace(terminalCode))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A terminal code is required to open a POS session.");
        if (!warehouseId.HasValue || warehouseId.Value <= 0)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "An active warehouse is required to open a POS session.");
        if (openingCash < 0)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "The opening cash count cannot be negative.");
        return await _repository.OpenSessionAsync(companyId, terminalCode.Trim(), cashier ?? string.Empty, warehouseId, currencyCode, openingCash, RequireUser(userId), cancellationToken).ConfigureAwait(false);
    }

    public Task<PosSession?> GetOpenSessionAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
        => _repository.GetOpenSessionAsync(RequireCompany(companyId), terminalCode, cancellationToken);

    public Task<int?> GetTerminalWarehouseIdAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
        => _repository.GetTerminalWarehouseIdAsync(RequireCompany(companyId), terminalCode, cancellationToken);

    public Task<PosSession?> GetSessionAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
        => _repository.GetSessionAsync(RequireCompany(companyId), sessionId, cancellationToken);

    public Task<IReadOnlyList<PosSession>> GetSessionsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetSessionsAsync(RequireCompany(companyId), cancellationToken);

    public Task<PosZReport> CloseSessionAsync(string companyId, Guid sessionId, decimal countedCash, string userId, CancellationToken cancellationToken = default)
    {
        if (countedCash < 0)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "The counted cash cannot be negative.");
        return _repository.CloseSessionAsync(RequireCompany(companyId), sessionId, countedCash, RequireUser(userId), cancellationToken);
    }

    public Task<PosZReport> CloseSessionWithDenominationsAsync(string companyId, Guid sessionId,
        IReadOnlyList<PosCashDenomination> denominations, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(denominations);
        PosCashCountMath.Validate(denominations);
        return _repository.CloseSessionWithDenominationsAsync(RequireCompany(companyId), sessionId, denominations, RequireUser(userId), cancellationToken);
    }

    /// <summary>The posting gate every POS sale/return passes through:
    /// returns the open session for the terminal, or — only when the
    /// company enabled session-less mode AND the caller may bypass —
    /// null (an explicit session-less sale). Anything else is POS-1001
    /// (no session, mode off) or POS-1010 (mode on, no bypass right).</summary>
    public async Task<PosSession?> RequireSessionForSaleAsync(string companyId, string terminalCode, bool callerMayBypassSession, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var open = await _repository.GetOpenSessionAsync(companyId, terminalCode, cancellationToken).ConfigureAwait(false);
        if (open is not null) return open;
        var settings = await _repository.GetSettingsAsync(companyId, cancellationToken).ConfigureAwait(false);
        if (!settings.AllowSessionless)
            throw new AppError(ErrorCodes.PosNoOpenSession,
                $"No POS session is open on terminal '{terminalCode}' and this company has not enabled session-less selling. Open a session before selling.", terminalCode);
        if (!callerMayBypassSession)
            throw new AppError(ErrorCodes.PosSessionlessNotAllowed,
                "Session-less selling is enabled for this company, but this user does not hold the POS.SESSION.BYPASS permission.", terminalCode);
        return null;
    }

    // ---- Settings ---------------------------------------------------------
    public Task<PosSettings> GetSettingsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetSettingsAsync(RequireCompany(companyId), cancellationToken);

    public Task SaveSettingsAsync(string companyId, PosSettings settings, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ValidateSettings(settings);
        return _repository.SaveSettingsAsync(RequireCompany(companyId), settings, RequireUser(userId), cancellationToken);
    }

    /// <summary>L4/L5 settings validation (POS-1013): every saved
    /// value must be consumable by its named consumer — receipt
    /// geometry the printer can lay out, loyalty rates the posting
    /// path can apply. Loyalty enabled with both rates at zero is a
    /// dead configuration and is refused, never saved silently.</summary>
    public static void ValidateSettings(PosSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.HeldBillsLimit is < 0 or > 1000)
            throw new AppError(ErrorCodes.PosSettingsInvalid, "The held-bills limit must be between 0 and 1000.");
        if (settings.ReturnsWindowDays is < 0 or > 3650)
            throw new AppError(ErrorCodes.PosSettingsInvalid, "The returns window must be between 0 and 3650 days (0 means no limit).");
        if (settings.ReceiptWidthMm is < 40 or > 120)
            throw new AppError(ErrorCodes.PosSettingsInvalid, "The receipt width must be between 40 and 120 mm.");
        if (settings.ReceiptMarginRightMm < 0 || settings.ReceiptMarginLeftMm < 0 || settings.ReceiptMarginTopMm < 0 ||
            settings.ReceiptMarginRightMm + settings.ReceiptMarginLeftMm >= settings.ReceiptWidthMm)
            throw new AppError(ErrorCodes.PosSettingsInvalid, "Receipt margins must be non-negative and leave printable width inside the receipt.");
        if ((settings.ReceiptHeaderText?.Length ?? 0) > 500 || (settings.ReceiptFooterText?.Length ?? 0) > 500)
            throw new AppError(ErrorCodes.PosSettingsInvalid, "Receipt header and footer text are limited to 500 characters each.");
        if (settings.LoyaltyEarnPct is < 0 or > 100 || settings.LoyaltyRedeemPct is < 0 or > 100)
            throw new AppError(ErrorCodes.PosSettingsInvalid, "Loyalty earn and redeem percentages must be between 0 and 100.");
        if (settings.LoyaltyMinPoints < 0)
            throw new AppError(ErrorCodes.PosSettingsInvalid, "The minimum loyalty points to redeem cannot be negative.");
        if (settings.LoyaltyEnabled && settings.LoyaltyEarnPct <= 0 && settings.LoyaltyRedeemPct <= 0)
            throw new AppError(ErrorCodes.PosSettingsInvalid, "Loyalty is enabled but both the earn and redeem rates are zero; set a rate or disable loyalty.");
    }

    // ---- Products -----------------------------------------------------------
    public Task<IReadOnlyList<PosProduct>> SearchProductsAsync(string companyId, string? term, int? warehouseId = null, int limit = 60, CancellationToken cancellationToken = default)
        => _repository.SearchProductsAsync(RequireCompany(companyId), term, warehouseId, limit, cancellationToken);

    // ---- Tenders ----------------------------------------------------------------
    /// <summary>Validates a sale's tenders (pure math) and returns the
    /// change due. The windows call this before posting; the posting
    /// path re-validates inside its transaction.</summary>
    public decimal ValidateSaleTenders(decimal billTotal, IReadOnlyList<PosTender> tenders, bool hasParty)
        => PosTenderMath.ValidateSaleTenders(billTotal, tenders, hasParty);

    public Task<IReadOnlyList<PosTender>> GetTendersForDocAsync(string companyId, long docId, string docKind, CancellationToken cancellationToken = default)
        => _repository.GetTendersForDocAsync(RequireCompany(companyId), docId, docKind, cancellationToken);

    // ---- Held bills ---------------------------------------------------------------
    public Task<PosHeldBill> HoldBillAsync(string companyId, PosHeldBill bill, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(bill);
        if (bill.Lines.Count == 0)
            throw new AppError(ErrorCodes.PosHeldBillStateInvalid, "A held bill needs at least one line.");
        if (bill.Lines.Any(l => l.Qty <= 0 || l.UnitPrice < 0))
            throw new AppError(ErrorCodes.PosHeldBillStateInvalid, "Every held line needs a positive quantity and a non-negative price.");
        if (bill.BillDiscount < 0)
            throw new AppError(ErrorCodes.PosHeldBillStateInvalid, "A bill discount cannot be negative.");
        return _repository.HoldBillAsync(companyId, bill, RequireUser(userId), cancellationToken);
    }

    public Task<IReadOnlyList<PosHeldBill>> GetHeldBillsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetHeldBillsAsync(RequireCompany(companyId), cancellationToken);

    public Task<PosHeldBill> RecallHeldBillAsync(string companyId, Guid heldId, string userId, CancellationToken cancellationToken = default)
        => _repository.RecallHeldBillAsync(RequireCompany(companyId), heldId, RequireUser(userId), cancellationToken);

    public Task CancelHeldBillAsync(string companyId, Guid heldId, string userId, CancellationToken cancellationToken = default)
        => _repository.CancelHeldBillAsync(RequireCompany(companyId), heldId, RequireUser(userId), cancellationToken);

    // ---- Returns / Z ---------------------------------------------------------------
    public async Task<PosOriginalBill> GetOriginalBillAsync(string companyId, string docNo, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        return await _repository.GetOriginalBillAsync(companyId, docNo, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.PosReturnOriginalInvalid,
                $"No posted POS bill '{docNo}' exists for this company.", docNo ?? string.Empty);
    }

    /// <summary>Validates a return selection against the original bill
    /// (POS-1006) — the posting path re-validates against fresh data.</summary>
    public void ValidateReturnQuantities(PosOriginalBill original, IReadOnlyDictionary<int, decimal> qtyByLineNo)
        => PosTenderMath.ValidateReturnQuantities(original, qtyByLineNo);

    public Task<PosZReport> GetZReportAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
        => _repository.GetZReportAsync(RequireCompany(companyId), sessionId, cancellationToken);

    public Task<PosZReport> GetXReportAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
        => _repository.GetXReportAsync(RequireCompany(companyId), sessionId, cancellationToken);

    public Task<IReadOnlyList<decimal>> GetDenominationTemplateAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
        => _repository.GetDenominationTemplateAsync(RequireCompany(companyId), terminalCode, cancellationToken);

    // ---- Payment methods / terminal tasks / touch (migrations 136-137) -------------
    public Task<IReadOnlyList<PosPaymentMethod>> GetPosPaymentMethodsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetPosPaymentMethodsAsync(RequireCompany(companyId), cancellationToken);

    public Task<IReadOnlyList<PosTerminalTask>> GetTerminalTasksAsync(string companyId, string terminalCode, string userId, CancellationToken cancellationToken = default)
        => _repository.GetTerminalTasksAsync(RequireCompany(companyId), terminalCode, RequireUser(userId), cancellationToken);

    public async Task SaveTerminalTasksAsync(string companyId, string terminalCode, IReadOnlyList<PosTerminalTask> tasks, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var requiredCompany = RequireCompany(companyId);
        var requiredUser = RequireUser(userId);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var shortcuts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            if (!PosTaskOperations.All.Contains(task.OperationKey, StringComparer.OrdinalIgnoreCase))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, $"POS task operation '{task.OperationKey}' is not implemented by the POS window.", task.OperationKey);
            if (!seen.Add(task.OperationKey))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, $"POS task operation '{task.OperationKey}' appears twice for this terminal.", task.OperationKey);
            if (!string.IsNullOrWhiteSpace(task.Shortcut))
            {
                var shortcut = string.Concat(task.Shortcut.Where(character => !char.IsWhiteSpace(character)));
                var validShortcut = shortcut.Equals("F6", StringComparison.OrdinalIgnoreCase)
                    || shortcut.Equals("F7", StringComparison.OrdinalIgnoreCase)
                    || shortcut.Equals("F8", StringComparison.OrdinalIgnoreCase)
                    || (shortcut.Length == 6
                        && shortcut.StartsWith("Ctrl+", StringComparison.OrdinalIgnoreCase)
                        && shortcut[5] is >= '0' and <= '9');
                if (!validShortcut)
                    throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                        $"Shortcut '{task.Shortcut}' is not supported. Use F6-F8 or Ctrl+digit.", task.Shortcut);
                if (!shortcuts.Add(shortcut))
                    throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                        $"POS shortcut '{task.Shortcut}' is assigned to more than one task on this terminal.", task.Shortcut);
            }
            if (task.SortOrder is < 0 or > 10000)
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, "A POS task sort order must be between 0 and 10000.");
        }

        // A shortcut is a single command namespace at the till. Enforce
        // task/payment uniqueness here as well as in the terminal editor,
        // so imports and non-UI callers cannot create ambiguous actions.
        var paymentMethods = await _repository.GetPosPaymentMethodsAsync(requiredCompany, cancellationToken);
        var paymentShortcuts = paymentMethods
            .Where(method => !string.IsNullOrWhiteSpace(method.Shortcut))
            .Select(method => string.Concat(method.Shortcut!.Where(character => !char.IsWhiteSpace(character))))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var conflictingTask = tasks.FirstOrDefault(task =>
            !string.IsNullOrWhiteSpace(task.Shortcut) &&
            paymentShortcuts.Contains(string.Concat(task.Shortcut.Where(character => !char.IsWhiteSpace(character)))));
        if (conflictingTask is not null)
            throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                $"POS shortcut '{conflictingTask.Shortcut}' is already assigned to a payment method. Assign a different shortcut to this task.",
                conflictingTask.Shortcut ?? string.Empty);

        await _repository.SaveTerminalTasksAsync(requiredCompany, terminalCode, tasks, requiredUser, cancellationToken);
    }

    public Task<PosTerminalTouch> GetTerminalTouchAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
        => _repository.GetTerminalTouchAsync(RequireCompany(companyId), terminalCode, cancellationToken);

    public Task SaveTerminalTouchAsync(string companyId, PosTerminalTouch touch, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(touch);
        if (touch.ProductButtonWidth is < 60 or > 400 || touch.ProductButtonHeight is < 40 or > 300)
            throw new AppError(ErrorCodes.PosTerminalTaskInvalid, "POS product-button size must be 60-400 px wide and 40-300 px high.");
        return _repository.SaveTerminalTouchAsync(RequireCompany(companyId), touch, RequireUser(userId), cancellationToken);
    }

    // ---- Session paid-outs (migration 104) --------------------------------------
    /// <summary>Records a drawer paid-out: positive amount, a reason,
    /// an open session (the repository re-checks state in its
    /// transaction). The paid-out reduces the session's expected
    /// cash; it is a reconciliation record, not a GL posting —
    /// sessions journal nothing at close (066 model).</summary>
    public Task<PosSessionExpense> RecordSessionExpenseAsync(string companyId, Guid sessionId, decimal amount, string reason, string? referenceNo, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (amount <= 0)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A paid-out amount must be positive.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A paid-out needs a reason.");
        return _repository.RecordSessionExpenseAsync(companyId, sessionId, amount, reason.Trim(), referenceNo, RequireUser(userId), cancellationToken);
    }

    /// <summary>Records a drawer paid-in or paid-out (migration 150):
    /// same positive-amount, reason and open-session rules; IN adds
    /// to expected cash, OUT subtracts. Unknown kinds are refused
    /// with the cataloged session-state error.</summary>
    public Task<PosSessionExpense> RecordSessionDrawerMovementAsync(string companyId, Guid sessionId, string movementKind, decimal amount, string reason, string? referenceNo, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var kind = (movementKind ?? string.Empty).Trim().ToUpperInvariant();
        if (!PosDrawerMovementKinds.IsValid(kind))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, $"Unknown drawer movement kind '{movementKind}'.", movementKind ?? string.Empty);
        if (amount <= 0)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A drawer movement amount must be positive.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A drawer movement needs a reason.");
        return _repository.RecordSessionDrawerMovementAsync(companyId, sessionId, kind, amount, reason.Trim(), referenceNo, RequireUser(userId), cancellationToken);
    }

    public Task<IReadOnlyList<PosSessionExpense>> GetSessionExpensesAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
        => _repository.GetSessionExpensesAsync(RequireCompany(companyId), sessionId, cancellationToken);

    // ---- Discount limits (migration 104) ------------------------------------------
    public Task<decimal?> GetDiscountLimitPctAsync(string companyId, string username, CancellationToken cancellationToken = default)
        => _repository.GetDiscountLimitPctAsync(RequireCompany(companyId), username, cancellationToken);

    public Task SaveDiscountLimitAsync(string companyId, string subjectKind, string subjectKey, decimal maxDiscountPct, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        return _repository.SaveDiscountLimitAsync(companyId, subjectKind, subjectKey, maxDiscountPct, RequireUser(userId), cancellationToken);
    }

    // ---- Performance (migration 104) --------------------------------------------------
    public Task<IReadOnlyList<PosPerformanceRow>> GetPerformanceAsync(string companyId, DateTime from, DateTime to, string? terminalCode, string? cashier, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (to < from)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "The performance period ends before it starts.");
        return _repository.GetPerformanceAsync(companyId, from, to, terminalCode, cashier, cancellationToken);
    }

    private static string RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
        return companyId;
    }

    private static string RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User is required.", nameof(userId));
        return userId;
    }
}
