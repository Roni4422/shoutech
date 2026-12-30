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
    /// <summary>RBAC code gating drawer movements at this service
    /// entry (the window passes its session predicate).</summary>
    public const string DrawerMovementPermission = "POS.EXPENSE.MANAGE";

    /// <summary>RBAC code gating shift-close reversal (reopen) at
    /// this service entry; sensitive in the permission catalog.</summary>
    public const string SessionReopenPermission = "POS.SESSION.REOPEN";

    /// <summary>RBAC code gating POS activity-history reads
    /// (migration 220, sensitive): writing audit rows is the till's
    /// duty, reading another cashier's trail is manager work.</summary>
    public const string ActivityViewPermission = "POS.ACTIVITY.VIEW";

    private readonly IPosRepository _repository;
    private readonly Func<string, bool>? _hasPermission;

    /// <param name="hasPermission">Session predicate from the
    /// composition root; when supplied, drawer movements and
    /// session reopen gate here, not only in windows. Null only for
    /// trusted internal/test hosts.</param>
    public PosService(IPosRepository repository, Func<string, bool>? hasPermission = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _hasPermission = hasPermission;
    }

    /// <summary>Best-effort activity-audit append for session and
    /// drawer events (migration 220): the money operation already
    /// committed in its own transaction; a failed audit append
    /// surfaces to the caller instead of vanishing silently only
    /// when it is the operation itself — here it is recorded after
    /// success and any failure propagates as a declared error.</summary>
    private async Task AuditAsync(string companyId, string eventType,
        Guid? sessionId, string? sessionNo, string? terminalCode,
        string userId, string? before, string? after,
        decimal? totalBefore, decimal? totalAfter, string? reason,
        CancellationToken cancellationToken)
        => await _repository.RecordActivityAsync(companyId, new PosActivityEvent
        {
            SessionId = sessionId?.ToString("D"),
            SessionNo = sessionNo,
            TerminalCode = terminalCode ?? string.Empty,
            UserId = userId,
            EventType = eventType,
            BeforeValue = before,
            AfterValue = after,
            TotalBefore = totalBefore,
            TotalAfter = totalAfter,
            Reason = reason
        }, cancellationToken).ConfigureAwait(false);

    private void RequireDrawerPermission()
    {
        if (_hasPermission is not null && !_hasPermission(DrawerMovementPermission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{DrawerMovementPermission}' permission.");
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
        var session = await _repository.OpenSessionAsync(companyId, terminalCode.Trim(), cashier ?? string.Empty, warehouseId, currencyCode, openingCash, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        await AuditAsync(companyId, PosActivityTypes.SessionOpened, session.Id,
            session.SessionNo, session.TerminalCode, RequireUser(userId),
            null, openingCash.ToString(System.Globalization.CultureInfo.InvariantCulture),
            null, openingCash, null, cancellationToken).ConfigureAwait(false);
        return session;
    }

    public Task<PosSession?> GetOpenSessionAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
        => _repository.GetOpenSessionAsync(RequireCompany(companyId), terminalCode, cancellationToken);

    public Task<int?> GetTerminalWarehouseIdAsync(string companyId, string terminalCode, CancellationToken cancellationToken = default)
        => _repository.GetTerminalWarehouseIdAsync(RequireCompany(companyId), terminalCode, cancellationToken);

    public Task<PosSession?> GetSessionAsync(string companyId, Guid sessionId, CancellationToken cancellationToken = default)
        => _repository.GetSessionAsync(RequireCompany(companyId), sessionId, cancellationToken);

    public Task<IReadOnlyList<PosSession>> GetSessionsAsync(string companyId, CancellationToken cancellationToken = default)
        => _repository.GetSessionsAsync(RequireCompany(companyId), cancellationToken);

    public async Task<PosZReport> CloseSessionAsync(string companyId, Guid sessionId, decimal countedCash, string userId, CancellationToken cancellationToken = default)
    {
        if (countedCash < 0)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "The counted cash cannot be negative.");
        var z = await _repository.CloseSessionAsync(RequireCompany(companyId), sessionId, countedCash, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        await AuditAsync(companyId, PosActivityTypes.SessionClosed, z.SessionId,
            z.SessionNo, z.TerminalCode, RequireUser(userId),
            z.ExpectedCash.ToString(System.Globalization.CultureInfo.InvariantCulture),
            countedCash.ToString(System.Globalization.CultureInfo.InvariantCulture),
            z.ExpectedCash, countedCash,
            z.Variance is null ? null : $"variance {z.Variance.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            cancellationToken).ConfigureAwait(false);
        return z;
    }

    public async Task<PosZReport> CloseSessionWithDenominationsAsync(string companyId, Guid sessionId,
        IReadOnlyList<PosCashDenomination> denominations, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(denominations);
        PosCashCountMath.Validate(denominations);
        var z = await _repository.CloseSessionWithDenominationsAsync(RequireCompany(companyId), sessionId, denominations, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        await AuditAsync(companyId, PosActivityTypes.SessionClosed, z.SessionId,
            z.SessionNo, z.TerminalCode, RequireUser(userId),
            z.ExpectedCash.ToString(System.Globalization.CultureInfo.InvariantCulture),
            z.CountedCash?.ToString(System.Globalization.CultureInfo.InvariantCulture),
            z.ExpectedCash, z.CountedCash,
            z.Variance is null ? null : $"variance {z.Variance.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            cancellationToken).ConfigureAwait(false);
        return z;
    }

    /// <summary>Reverses a shift close: POS.SESSION.REOPEN and a
    /// mandatory reason are required; the repository reverses the
    /// PCL close journal and reopens the session atomically.</summary>
    public async Task<PosSession> ReopenSessionAsync(string companyId, Guid sessionId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        if (_hasPermission is not null && !_hasPermission(SessionReopenPermission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{SessionReopenPermission}' permission.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A reason is required to reopen a closed POS session.");
        if (reason.Trim().Length > 1000)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "The reopen reason cannot exceed 1000 characters.");
        var reopened = await _repository.ReopenSessionAsync(RequireCompany(companyId), sessionId, reason.Trim(), RequireUser(userId), cancellationToken).ConfigureAwait(false);
        await AuditAsync(companyId, PosActivityTypes.SessionReopened, reopened.Id,
            reopened.SessionNo, reopened.TerminalCode, RequireUser(userId),
            PosSessionStatuses.Closed, PosSessionStatuses.Open, null, null,
            reason.Trim(), cancellationToken).ConfigureAwait(false);
        return reopened;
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

    /// <summary>Canonical till shortcut, or null when the text is
    /// not a usable one. Only an F-key the shell does not already
    /// claim (F1 help, F2 scan, F3 search, F5 customer, F6 Total,
    /// F7 item, F9 information, F11 journal, F12 checkout are
    /// reserved) or Ctrl+digit may be assigned: a plain letter or
    /// digit would steal scan-box typing, and a reserved key
    /// would silently never reach the task.</summary>
    public static string? CanonicalPosShortcut(string? shortcut)
    {
        if (string.IsNullOrWhiteSpace(shortcut))
            return null;
        var parts = shortcut.Split('+',
            StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);
        if (parts.Length == 2 &&
            string.Equals(parts[0], "Ctrl", StringComparison.OrdinalIgnoreCase) &&
            parts[1].Length == 1 && char.IsDigit(parts[1][0]))
            return "Ctrl+" + parts[1];
        if (parts.Length == 1 && parts[0].Length >= 2 &&
            (parts[0][0] is 'F' or 'f') &&
            int.TryParse(parts[0][1..], out var fKey) &&
            fKey is >= 1 and <= 12 &&
            fKey is not (1 or 2 or 3 or 5 or 6 or 7 or 9 or 11 or 12))
            return "F" + fKey;
        return null;
    }

    /// <summary>Shortcut conflict prevention at the service layer
    /// (not only in the terminal editor): every assigned shortcut
    /// must be usable, no two tasks of the terminal may share
    /// one, and a task may not take a payment method's shortcut —
    /// at the till the task check runs first, so the payment key
    /// would silently die. Canonical forms are written back.</summary>
    public static void ValidateTerminalTaskShortcuts(
        IReadOnlyList<PosTerminalTask> tasks,
        IEnumerable<string?> paymentMethodShortcuts)
    {
        var paymentKeys = new HashSet<string>(
            paymentMethodShortcuts
                .Select(CanonicalPosShortcut)
                .Where(k => k is not null)
                .Select(k => k!),
            StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            if (string.IsNullOrWhiteSpace(task.Shortcut))
            {
                task.Shortcut = null;
                continue;
            }
            var canonical = CanonicalPosShortcut(task.Shortcut)
                ?? throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                    $"Shortcut '{task.Shortcut}' is not usable at the till; use F4, F8, F10 or Ctrl+digit (F1, F2, F3, F5, F6 Total, F7, F9, F11 and F12 are reserved).",
                    task.Shortcut);
            if (!seen.Add(canonical))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                    $"Shortcut '{canonical}' is assigned to two POS tasks on this terminal.",
                    canonical);
            if (paymentKeys.Contains(canonical))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid,
                    $"Shortcut '{canonical}' already belongs to a payment method; choose another key for this POS task.",
                    canonical);
            task.Shortcut = canonical;
        }
    }

    public async Task SaveTerminalTasksAsync(string companyId, string terminalCode, IReadOnlyList<PosTerminalTask> tasks, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var task in tasks)
        {
            if (!PosTaskOperations.All.Contains(task.OperationKey, StringComparer.OrdinalIgnoreCase))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, $"POS task operation '{task.OperationKey}' is not implemented by the POS window.", task.OperationKey);
            if (!seen.Add(task.OperationKey))
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, $"POS task operation '{task.OperationKey}' appears twice for this terminal.", task.OperationKey);
            if (task.SortOrder is < 0 or > 10000)
                throw new AppError(ErrorCodes.PosTerminalTaskInvalid, "A POS task sort order must be between 0 and 10000.");
        }
        var methods = await _repository.GetPosPaymentMethodsAsync(
            RequireCompany(companyId), cancellationToken)
            .ConfigureAwait(false);
        ValidateTerminalTaskShortcuts(tasks,
            methods.Select(m => m.Shortcut));
        await _repository.SaveTerminalTasksAsync(RequireCompany(companyId), terminalCode, tasks, RequireUser(userId), cancellationToken)
            .ConfigureAwait(false);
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
        RequireDrawerPermission();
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
    public async Task<PosSessionExpense> RecordSessionDrawerMovementAsync(string companyId, Guid sessionId, string movementKind, decimal amount, string reason, string? referenceNo, string userId, CancellationToken cancellationToken = default)
    {
        RequireDrawerPermission();
        RequireCompany(companyId);
        var kind = (movementKind ?? string.Empty).Trim().ToUpperInvariant();
        if (!PosDrawerMovementKinds.IsValid(kind))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, $"Unknown drawer movement kind '{movementKind}'.", movementKind ?? string.Empty);
        if (amount <= 0)
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A drawer movement amount must be positive.");
        if (string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.PosSessionStateInvalid, "A drawer movement needs a reason.");
        var movement = await _repository.RecordSessionDrawerMovementAsync(companyId, sessionId, kind, amount, reason.Trim(), referenceNo, RequireUser(userId), cancellationToken).ConfigureAwait(false);
        await AuditAsync(companyId, PosActivityTypes.DrawerMovement, sessionId,
            null, null, RequireUser(userId), null,
            $"{kind} {amount.ToString(System.Globalization.CultureInfo.InvariantCulture)}",
            null, amount, reason.Trim(), cancellationToken).ConfigureAwait(false);
        return movement;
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

    /// <summary>Records one before/after till event (migration
    /// 220). Fire-and-record from the window: the event type must be
    /// a known kind and the actor is required, so no anonymous row
    /// can enter the trail.</summary>
    public Task RecordActivityAsync(string companyId, PosActivityEvent activity, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(activity);
        RequireUser(activity.UserId);
        if (!PosActivityTypes.All.Contains(activity.EventType))
            throw new AppError(ErrorCodes.PosSessionStateInvalid,
                $"Unknown POS activity type '{activity.EventType}'.");
        return _repository.RecordActivityAsync(companyId, activity, cancellationToken);
    }

    /// <summary>Full POS activity history (migration 220), gated by
    /// POS.ACTIVITY.VIEW at this service entry when a session
    /// predicate is supplied.</summary>
    public Task<IReadOnlyList<PosActivityEvent>> ListActivityAsync(string companyId,
        string? sessionId = null, string? terminalCode = null, string? userId = null,
        string? eventType = null, string? fromUtc = null, string? toUtc = null,
        int limit = 500, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (_hasPermission is not null && !_hasPermission(ActivityViewPermission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{ActivityViewPermission}' permission.");
        return _repository.ListActivityAsync(companyId, sessionId, terminalCode,
            userId, eventType, fromUtc, toUtc, limit, cancellationToken);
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
