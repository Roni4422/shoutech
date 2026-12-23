using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.Infrastructure;

/// <summary>
/// Unified approval engine (migration 176): one policy service for every
/// document kind, modelled on Dynamics 365 Business Central approval
/// workflows (amount limits, sequential approver chains, delegation)
/// and ERPNext workflows, adapted as ShouTech's own.
///
/// Contract:
/// - Default OFF: no policy row, a disabled policy, or no amount tier
///   applying means <see cref="GateAsync"/> passes and posting behaves
///   exactly as before migration 176. A pre-176 database (tables
///   absent) also passes.
/// - Amounts are BASE-currency amounts; consumers convert first.
/// - A step joins the chain when amount &gt;= min_amount and amount
///   &lt;= max_amount (the approver's authority limit; larger amounts
///   escalate past that step to higher tiers). Steps decide strictly
///   in step_no order; the applicable steps are snapshotted on the
///   request at submit, so later policy edits never rewrite a chain.
/// - Segregation of duties: neither the document creator nor the
///   submitter may decide, directly or as a delegate.
/// - Every named step constraint (approver user, role, permission)
///   must hold for the actor or for a delegator with an active,
///   unexpired delegation to the actor. Permission checks are supplied
///   by the service layer (<c>hasPermission</c>) and enforced here,
///   never only by UI enablement.
/// - Edit-after-approval invalidates: consumers call
///   <see cref="InvalidateAsync"/> on draft edit, and the gate also
///   re-checks the approved amount snapshot, so an approval can never
///   cover a changed total even if an edit path missed the hook.
/// - Every transition writes its audit row in the caller's transaction
///   (AuditTx hash chain; DocEvents too for commercial documents).
/// </summary>
public static class ApprSvc
{
    private static readonly JsonSerializerOptions JsonOpts = new();

    // ------------------------------------------------------------- gate

    /// <summary>Posting gate. Throws APR-8701 when an enabled policy
    /// tier applies and no approved request covers this document at
    /// exactly this amount.</summary>
    public static async Task GateAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string docKind, string docKey, string? docNo,
        decimal amountBase, string actor, CancellationToken cancellationToken = default)
    {
        var policy = await LoadPolicyAsync(connection, transaction, provider,
            companyKey, docKind, cancellationToken).ConfigureAwait(false);
        if (policy is null || !policy.IsEnabled) return;
        var steps = ApplicableSteps(policy, amountBase);
        if (steps.Count == 0) return;

        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        await using var command = Cmd(connection, transaction, """
            SELECT status, amount FROM appr_requests
            WHERE company_key = @company AND doc_kind = @kind AND doc_key = @doc
              AND status IN ('Approved', 'Pending')
            ORDER BY submitted_at DESC
            """);
        Add(command, "@company", company);
        Add(command, "@kind", ApprKinds.Normalize(docKind));
        Add(command, "@doc", docKey.Trim());
        string? pendingState = null;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var status = reader.GetString(0);
            var approvedAmount = Dec(reader.GetValue(1));
            if (status == ApprStatus.Approved && Round2(approvedAmount) == Round2(amountBase))
                return;
            pendingState ??= status;
        }
        throw new AppError(ErrorCodes.ApprovalRequired,
            $"Document '{docNo ?? docKey}' requires approval before posting under the {ApprKinds.Normalize(docKind)} policy; no approved request covers amount {Round2(amountBase).ToString(CultureInfo.InvariantCulture)}.",
            docNo ?? docKey, ApprKinds.Normalize(docKind),
            pendingState ?? ApprStatus.NotRequired);
    }

    // ----------------------------------------------------------- submit

    public static async Task<ApprSubmitResult> SubmitAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string docKind, string docKey, string? docNo,
        decimal amountBase, string currencyCode, string submitter, string creator,
        CancellationToken cancellationToken = default)
    {
        RequireUser(submitter, "Submitter");
        var kind = RequireKind(docKind);
        if (string.IsNullOrWhiteSpace(docKey))
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid, "Approval document key is required.", kind);
        if (amountBase < 0)
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid, "Approval amount cannot be negative.", kind);

        var policy = await LoadPolicyAsync(connection, transaction, provider,
            companyKey, kind, cancellationToken).ConfigureAwait(false);
        if (policy is null || !policy.IsEnabled)
            return new ApprSubmitResult(ApprStatus.NotRequired, null, 0);
        var steps = ApplicableSteps(policy, amountBase);
        if (steps.Count == 0)
            return new ApprSubmitResult(ApprStatus.NotRequired, null, 0);

        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        var existing = await FindOpenAsync(connection, transaction, company, kind, docKey.Trim(), cancellationToken).ConfigureAwait(false);
        if (existing is { Status: ApprStatus.Pending })
            throw new AppError(ErrorCodes.ApprovalAlreadyPending,
                $"Document '{docNo ?? docKey}' already has a pending approval request.",
                docNo ?? docKey, kind);
        if (existing is { Status: ApprStatus.Approved } && Round2(existing.Amount) == Round2(amountBase))
            return new ApprSubmitResult(ApprStatus.Approved, existing.RequestId, existing.TotalSteps);

        var now = DateTime.UtcNow;
        var requestId = Guid.NewGuid().ToString("D");
        await using (var insert = Cmd(connection, transaction, """
            INSERT INTO appr_requests
                (request_id, company_key, doc_kind, doc_key, doc_no, amount, currency_code,
                 status, current_step, total_steps, submitter, creator, submitted_at,
                 due_at, expires_at, escalated, policy_id, steps_json)
            VALUES (@id, @company, @kind, @doc, @docNo, @amount, @currency,
                    'Pending', 1, @total, @submitter, @creator, @at,
                    @due, @expires, @escalated, @policy, @steps)
            """))
        {
            Add(insert, "@id", requestId);
            Add(insert, "@company", company);
            Add(insert, "@kind", kind);
            Add(insert, "@doc", docKey.Trim());
            Add(insert, "@docNo", docNo?.Trim() ?? string.Empty);
            Add(insert, "@amount", Round2(amountBase));
            Add(insert, "@currency", (currencyCode ?? string.Empty).Trim().ToUpperInvariant());
            Add(insert, "@total", steps.Count);
            Add(insert, "@submitter", submitter.Trim());
            Add(insert, "@creator", (creator ?? string.Empty).Trim());
            Add(insert, "@at", Iso(now));
            Add(insert, "@due", policy.EscalationHours > 0
                ? Iso(now.AddHours(policy.EscalationHours)) : DBNull.Value);
            Add(insert, "@expires", policy.ExpiryHours > 0
                ? Iso(now.AddHours(policy.ExpiryHours)) : DBNull.Value);
            Add(insert, "@escalated", Bool(provider, false));
            Add(insert, "@policy", policy.PolicyId);
            Add(insert, "@steps", JsonSerializer.Serialize(steps, JsonOpts));
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await AuditAsync(connection, transaction, provider, company, kind, docKey.Trim(), docNo,
            DocEventTypes.Submitted, submitter,
            $"approval submitted amount={Round2(amountBase).ToString(CultureInfo.InvariantCulture)} steps={steps.Count} request={requestId}",
            cancellationToken).ConfigureAwait(false);
        return new ApprSubmitResult(ApprStatus.Pending, requestId, steps.Count);
    }

    // ----------------------------------------------------------- decide

    public static async Task<ApprDecideResult> DecideAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string requestId, string actor, bool approve, string? reason,
        Func<string, bool> hasPermission, CancellationToken cancellationToken = default)
    {
        RequireUser(actor, "Approver");
        ArgumentNullException.ThrowIfNull(hasPermission);
        if (!approve && string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                "A rejection reason is required.", requestId);

        var request = await LoadRequestAsync(connection, transaction, requestId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.ApprovalRequestStateInvalid,
                "Approval request was not found.", requestId);
        if (request.Status != ApprStatus.Pending)
            throw new AppError(ErrorCodes.ApprovalRequestStateInvalid,
                $"Approval request for '{request.DocNo}' is '{request.Status}' and cannot be decided.",
                request.DocNo, request.Status);

        var now = DateTime.UtcNow;
        if (request.ExpiresAt is not null && ParseIso(request.ExpiresAt) <= now)
        {
            await UpdateRequestAsync(connection, transaction, request.RequestId,
                ApprStatus.Expired, request.CurrentStep, actor, reason, now, cancellationToken).ConfigureAwait(false);
            await AuditAsync(connection, transaction, provider, request.CompanyKey, request.DocKind,
                request.DocKey, request.DocNo, DocEventTypes.Rejected, actor,
                $"approval expired request={request.RequestId}", cancellationToken).ConfigureAwait(false);
            return new ApprDecideResult(ApprStatus.Expired, request.CurrentStep, request.TotalSteps);
        }

        // Segregation of duties, before any step check.
        if (SameUser(actor, request.Creator) || SameUser(actor, request.Submitter))
            throw new AppError(ErrorCodes.ApprovalSelfDecision,
                $"Document '{request.DocNo}' cannot be decided by its creator or submitter '{actor.Trim()}'.",
                request.DocNo, actor.Trim());

        var steps = await LoadStepsSnapshotAsync(connection, transaction, request.RequestId, cancellationToken).ConfigureAwait(false);
        if (request.CurrentStep < 1 || request.CurrentStep > steps.Count)
            throw new AppError(ErrorCodes.ApprovalRequestStateInvalid,
                $"Approval request for '{request.DocNo}' has no current step.",
                request.DocNo, request.Status);
        var step = steps[request.CurrentStep - 1];

        if (approve && step.MaxAmount is decimal limit && request.Amount > limit)
        {
            await using var flag = Cmd(connection, transaction,
                "UPDATE appr_requests SET escalated = @on WHERE request_id = @id AND status = 'Pending'");
            Add(flag, "@on", Bool(provider, true));
            Add(flag, "@id", request.RequestId);
            await flag.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            throw new AppError(ErrorCodes.ApprovalLimitExceeded,
                $"Amount {request.Amount.ToString(CultureInfo.InvariantCulture)} exceeds the approver limit {limit.ToString(CultureInfo.InvariantCulture)} for step {step.StepNo}.",
                request.DocNo, limit.ToString(CultureInfo.InvariantCulture));
        }

        var onBehalfOf = await AuthorizeStepAsync(connection, transaction, provider,
            request, step, actor, hasPermission, cancellationToken).ConfigureAwait(false);

        await using (var decision = Cmd(connection, transaction, """
            INSERT INTO appr_decisions (decision_id, request_id, step_no, actor, on_behalf_of, action, reason, created_at)
            VALUES (@id, @request, @step, @actor, @behalf, @action, @reason, @at)
            """))
        {
            Add(decision, "@id", Guid.NewGuid().ToString("D"));
            Add(decision, "@request", request.RequestId);
            Add(decision, "@step", step.StepNo);
            Add(decision, "@actor", actor.Trim());
            Add(decision, "@behalf", (object?)onBehalfOf ?? DBNull.Value);
            Add(decision, "@action", approve ? ApprStatus.Approved : ApprStatus.Rejected);
            Add(decision, "@reason", (object?)NullIfBlank(reason) ?? DBNull.Value);
            Add(decision, "@at", Iso(now));
            await decision.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        string newStatus;
        int newStep = request.CurrentStep;
        if (!approve)
            newStatus = ApprStatus.Rejected;
        else if (request.CurrentStep >= steps.Count)
            newStatus = ApprStatus.Approved;
        else
        {
            newStatus = ApprStatus.Pending;
            newStep = request.CurrentStep + 1;
        }
        await UpdateRequestAsync(connection, transaction, request.RequestId,
            newStatus, newStep, actor, reason, now, cancellationToken).ConfigureAwait(false);
        await AuditAsync(connection, transaction, provider, request.CompanyKey, request.DocKind,
            request.DocKey, request.DocNo,
            approve ? DocEventTypes.Approved : DocEventTypes.Rejected, actor,
            $"approval step {step.StepNo}/{steps.Count} {(approve ? "approved" : "rejected")}" +
            (onBehalfOf is null ? string.Empty : $" on behalf of {onBehalfOf}") +
            $" request={request.RequestId}",
            cancellationToken).ConfigureAwait(false);
        return new ApprDecideResult(newStatus, newStep, steps.Count);
    }

    /// <summary>Returns the delegator the actor acts for, or null for a
    /// direct decision. Throws APR-8704 when no identity satisfies the
    /// step. Permission is checked against the ACTOR's own grants (a
    /// delegate must personally hold the decide permission); named-user
    /// and role constraints may be satisfied by the delegator.</summary>
    private static async Task<string?> AuthorizeStepAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        ApprRequest request, ApprStep step, string actor,
        Func<string, bool> hasPermission, CancellationToken cancellationToken)
    {
        var permission = NullIfBlank(step.PermissionCode) ?? ApprPerms.Decide;
        if (!hasPermission(permission))
            throw new AppError(ErrorCodes.ApprovalStepNotYours,
                $"Deciding step {step.StepNo} of '{request.DocNo}' requires the '{permission}' permission.",
                request.DocNo, permission);

        var identities = new List<string?> { null };
        identities.AddRange(await DelegatorsForAsync(connection, transaction, provider,
            request.CompanyKey, request.DocKind, actor, cancellationToken).ConfigureAwait(false));

        foreach (var delegator in identities)
        {
            var identity = delegator ?? actor.Trim();
            if (SameUser(identity, request.Creator) || SameUser(identity, request.Submitter))
                continue;
            if (step.ApproverUser is not null && !SameUser(identity, step.ApproverUser))
                continue;
            if (step.RoleCode is not null
                && !await HasRoleAsync(connection, transaction, provider,
                    request.CompanyKey, identity, step.RoleCode, cancellationToken).ConfigureAwait(false))
                continue;
            return delegator;
        }
        throw new AppError(ErrorCodes.ApprovalStepNotYours,
            $"Step {step.StepNo} of '{request.DocNo}' is not assigned to '{actor.Trim()}'.",
            request.DocNo, step.StepNo.ToString(CultureInfo.InvariantCulture));
    }

    // ------------------------------------------------- invalidate/escalate

    /// <summary>Edit-after-approval: pending and approved requests for
    /// the document are invalidated in the edit transaction. No-op on a
    /// pre-176 database or when nothing is open.</summary>
    public static async Task<int> InvalidateAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string docKind, string docKey, string? docNo,
        string actor, CancellationToken cancellationToken = default)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "appr_requests"))
            return 0;
        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        var kind = ApprKinds.Normalize(docKind);
        var ids = new List<string>();
        await using (var read = Cmd(connection, transaction, """
            SELECT request_id FROM appr_requests
            WHERE company_key = @company AND doc_kind = @kind AND doc_key = @doc
              AND status IN ('Pending', 'Approved')
            """))
        {
            Add(read, "@company", company);
            Add(read, "@kind", kind);
            Add(read, "@doc", docKey.Trim());
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                ids.Add(reader.GetString(0));
        }
        foreach (var id in ids)
        {
            await using var update = Cmd(connection, transaction, """
                UPDATE appr_requests SET status = 'Invalidated', decided_at = @at, decided_by = @actor
                WHERE request_id = @id AND status IN ('Pending', 'Approved')
                """);
            Add(update, "@at", Iso(DateTime.UtcNow));
            Add(update, "@actor", (actor ?? string.Empty).Trim());
            Add(update, "@id", id);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await AuditAsync(connection, transaction, provider, company, kind, docKey.Trim(), docNo,
                DocEventTypes.Modified, actor,
                $"approval invalidated by edit request={id}", cancellationToken).ConfigureAwait(false);
        }
        return ids.Count;
    }

    /// <summary>Flags pending requests past their escalation due time.
    /// Returns how many were newly escalated.</summary>
    public static async Task<int> EscalateOverdueAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string actor, CancellationToken cancellationToken = default)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "appr_requests"))
            return 0;
        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        var now = Iso(DateTime.UtcNow);
        var overdue = new List<(string Id, string Kind, string DocKey, string DocNo)>();
        await using (var read = Cmd(connection, transaction, $"""
            SELECT request_id, doc_kind, doc_key, doc_no FROM appr_requests
            WHERE company_key = @company AND status = 'Pending'
              AND due_at IS NOT NULL AND due_at <= @now AND escalated = {(PartyLedger.IsPostgres(provider) ? "false" : "0")}
            """))
        {
            Add(read, "@company", company);
            Add(read, "@now", now);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                overdue.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        }
        foreach (var item in overdue)
        {
            await using var update = Cmd(connection, transaction,
                "UPDATE appr_requests SET escalated = @on WHERE request_id = @id AND status = 'Pending'");
            Add(update, "@on", Bool(provider, true));
            Add(update, "@id", item.Id);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await AuditAsync(connection, transaction, provider, company, item.Kind, item.DocKey, item.DocNo,
                DocEventTypes.Submitted, actor,
                $"approval escalated (overdue) request={item.Id}", cancellationToken).ConfigureAwait(false);
        }
        return overdue.Count;
    }

    // ------------------------------------------------------------ policy

    public static async Task<ApprPolicy> SavePolicyAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string docKind, bool isEnabled,
        int escalationHours, int expiryHours, IReadOnlyList<ApprStep> steps,
        string actor, Func<string, bool> hasPermission,
        CancellationToken cancellationToken = default)
    {
        RequireUser(actor, "Actor");
        ArgumentNullException.ThrowIfNull(hasPermission);
        ArgumentNullException.ThrowIfNull(steps);
        if (!hasPermission(ApprPerms.PolicyManage))
            throw new AppError(ErrorCodes.ApprovalStepNotYours,
                $"Managing approval policies requires the '{ApprPerms.PolicyManage}' permission.",
                ApprPerms.PolicyManage);
        var kind = RequireKind(docKind);
        if (escalationHours < 0 || expiryHours < 0)
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                "Escalation and expiry hours cannot be negative.", kind);
        var ordered = steps.OrderBy(s => s.StepNo).ToList();
        if (isEnabled && ordered.Count == 0)
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                "An enabled approval policy needs at least one step.", kind);
        for (var i = 0; i < ordered.Count; i++)
        {
            var step = ordered[i];
            if (step.StepNo != i + 1)
                throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                    "Approval steps must be numbered sequentially from 1.", kind);
            if (step.MinAmount < 0 || (step.MaxAmount is decimal max && max <= step.MinAmount))
                throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                    $"Approval step {step.StepNo} has an invalid amount tier.", kind);
            if (NullIfBlank(step.ApproverUser) is null && NullIfBlank(step.RoleCode) is null
                && NullIfBlank(step.PermissionCode) is null)
                throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                    $"Approval step {step.StepNo} must name an approver, a role, or a permission.", kind);
        }

        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        var existing = await LoadPolicyAsync(connection, transaction, provider, company, kind, cancellationToken).ConfigureAwait(false);
        var policyId = existing?.PolicyId ?? Guid.NewGuid().ToString("D");
        var now = Iso(DateTime.UtcNow);
        if (existing is null)
        {
            await using var insert = Cmd(connection, transaction, """
                INSERT INTO appr_policies
                    (policy_id, company_key, doc_kind, is_enabled, escalation_hours, expiry_hours,
                     created_by, updated_by, created_at, updated_at)
                VALUES (@id, @company, @kind, @enabled, @esc, @exp, @actor, @actor, @at, @at)
                """);
            Add(insert, "@id", policyId);
            Add(insert, "@company", company);
            Add(insert, "@kind", kind);
            Add(insert, "@enabled", Bool(provider, isEnabled));
            Add(insert, "@esc", escalationHours);
            Add(insert, "@exp", expiryHours);
            Add(insert, "@actor", actor.Trim());
            Add(insert, "@at", now);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await using var update = Cmd(connection, transaction, """
                UPDATE appr_policies
                SET is_enabled = @enabled, escalation_hours = @esc, expiry_hours = @exp,
                    updated_by = @actor, updated_at = @at
                WHERE policy_id = @id
                """);
            Add(update, "@enabled", Bool(provider, isEnabled));
            Add(update, "@esc", escalationHours);
            Add(update, "@exp", expiryHours);
            Add(update, "@actor", actor.Trim());
            Add(update, "@at", now);
            Add(update, "@id", policyId);
            await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            await using var delete = Cmd(connection, transaction,
                "DELETE FROM appr_steps WHERE policy_id = @id");
            Add(delete, "@id", policyId);
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        foreach (var step in ordered)
        {
            await using var insert = Cmd(connection, transaction, """
                INSERT INTO appr_steps
                    (step_id, policy_id, step_no, min_amount, max_amount, approver_user, role_code, permission_code)
                VALUES (@id, @policy, @no, @min, @max, @user, @role, @perm)
                """);
            Add(insert, "@id", Guid.NewGuid().ToString("D"));
            Add(insert, "@policy", policyId);
            Add(insert, "@no", step.StepNo);
            Add(insert, "@min", Round2(step.MinAmount));
            Add(insert, "@max", step.MaxAmount is decimal m ? Round2(m) : DBNull.Value);
            Add(insert, "@user", (object?)NullIfBlank(step.ApproverUser) ?? DBNull.Value);
            Add(insert, "@role", (object?)NullIfBlank(step.RoleCode)?.ToUpperInvariant() ?? DBNull.Value);
            Add(insert, "@perm", (object?)NullIfBlank(step.PermissionCode)?.ToUpperInvariant() ?? DBNull.Value);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await AuditTx.WriteAsync(connection, transaction, provider, company, actor,
            "APPROVAL_POLICY_SAVED",
            $"kind={kind} enabled={isEnabled} steps={ordered.Count} escalationHours={escalationHours} expiryHours={expiryHours}",
            cancellationToken).ConfigureAwait(false);
        return new ApprPolicy(policyId, company, kind, isEnabled, escalationHours, expiryHours, ordered);
    }

    public static async Task<IReadOnlyList<ApprPolicy>> ListPoliciesAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, CancellationToken cancellationToken = default)
    {
        var result = new List<ApprPolicy>();
        if (!PartyLedger.TableExists(connection, transaction, provider, "appr_policies"))
            return result;
        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        var kinds = new List<string>();
        await using (var read = Cmd(connection, transaction,
            "SELECT doc_kind FROM appr_policies WHERE company_key = @company ORDER BY doc_kind"))
        {
            Add(read, "@company", company);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                kinds.Add(reader.GetString(0));
        }
        foreach (var kind in kinds)
        {
            var policy = await LoadPolicyAsync(connection, transaction, provider, company, kind, cancellationToken).ConfigureAwait(false);
            if (policy is not null) result.Add(policy);
        }
        return result;
    }

    public static async Task<IReadOnlyList<ApprRequest>> ListPendingAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, CancellationToken cancellationToken = default)
    {
        var result = new List<ApprRequest>();
        if (!PartyLedger.TableExists(connection, transaction, provider, "appr_requests"))
            return result;
        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        await using var read = Cmd(connection, transaction, RequestSelect + " " + """
             WHERE company_key = @company AND status = 'Pending'
             ORDER BY due_at IS NULL, due_at, submitted_at
             """);
        Add(read, "@company", company);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(ReadRequest(reader));
        return result;
    }

    // -------------------------------------------------------- delegation

    public static async Task<ApprDelegation> SaveDelegationAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string delegator, string delegateUser, string? docKind,
        DateTime validFromUtc, DateTime validToUtc, string actor,
        Func<string, bool> hasPermission, CancellationToken cancellationToken = default)
    {
        RequireUser(actor, "Actor");
        RequireUser(delegator, "Delegator");
        RequireUser(delegateUser, "Delegate");
        ArgumentNullException.ThrowIfNull(hasPermission);
        if (!SameUser(actor, delegator) && !hasPermission(ApprPerms.DelegateManage))
            throw new AppError(ErrorCodes.ApprovalStepNotYours,
                $"Delegating for another user requires the '{ApprPerms.DelegateManage}' permission.",
                ApprPerms.DelegateManage);
        if (SameUser(delegator, delegateUser))
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                "A user cannot delegate approval authority to themselves.", delegator.Trim());
        if (validToUtc <= validFromUtc)
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                "Delegation end must be after its start.", delegator.Trim());
        var kind = NullIfBlank(docKind) is null ? null : RequireKind(docKind!);
        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        var delegation = new ApprDelegation(
            Guid.NewGuid().ToString("D"), company, delegator.Trim(), delegateUser.Trim(),
            kind, Iso(validFromUtc), Iso(validToUtc), true);
        await using var insert = Cmd(connection, transaction, """
            INSERT INTO appr_delegations
                (delegation_id, company_key, delegator, delegate_user, doc_kind,
                 valid_from, valid_to, is_active, created_by, created_at)
            VALUES (@id, @company, @delegator, @delegate, @kind, @from, @to, @active, @actor, @at)
            """);
        Add(insert, "@id", delegation.DelegationId);
        Add(insert, "@company", company);
        Add(insert, "@delegator", delegation.Delegator);
        Add(insert, "@delegate", delegation.DelegateUser);
        Add(insert, "@kind", (object?)kind ?? DBNull.Value);
        Add(insert, "@from", delegation.ValidFrom);
        Add(insert, "@to", delegation.ValidTo);
        Add(insert, "@active", Bool(provider, true));
        Add(insert, "@actor", actor.Trim());
        Add(insert, "@at", Iso(DateTime.UtcNow));
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await AuditTx.WriteAsync(connection, transaction, provider, company, actor,
            "APPROVAL_DELEGATION_SAVED",
            $"delegator={delegation.Delegator} delegate={delegation.DelegateUser} kind={kind ?? "ALL"} {delegation.ValidFrom}..{delegation.ValidTo}",
            cancellationToken).ConfigureAwait(false);
        return delegation;
    }

    public static async Task RevokeDelegationAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string delegationId, string actor, Func<string, bool> hasPermission,
        CancellationToken cancellationToken = default)
    {
        RequireUser(actor, "Actor");
        ArgumentNullException.ThrowIfNull(hasPermission);
        string? delegator = null, company = null;
        await using (var read = Cmd(connection, transaction,
            "SELECT delegator, company_key FROM appr_delegations WHERE delegation_id = @id"))
        {
            Add(read, "@id", delegationId);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                delegator = reader.GetString(0);
                company = reader.GetString(1);
            }
        }
        if (delegator is null)
            throw new AppError(ErrorCodes.ApprovalRequestStateInvalid,
                "Delegation was not found.", delegationId);
        if (!SameUser(actor, delegator) && !hasPermission(ApprPerms.DelegateManage))
            throw new AppError(ErrorCodes.ApprovalStepNotYours,
                $"Revoking another user's delegation requires the '{ApprPerms.DelegateManage}' permission.",
                ApprPerms.DelegateManage);
        await using var update = Cmd(connection, transaction,
            "UPDATE appr_delegations SET is_active = @off WHERE delegation_id = @id");
        Add(update, "@off", Bool(provider, false));
        Add(update, "@id", delegationId);
        await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await AuditTx.WriteAsync(connection, transaction, provider, company, actor,
            "APPROVAL_DELEGATION_REVOKED", $"delegation={delegationId} delegator={delegator}",
            cancellationToken).ConfigureAwait(false);
    }

    public static async Task<IReadOnlyList<ApprDelegation>> ListDelegationsAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, CancellationToken cancellationToken = default)
    {
        var result = new List<ApprDelegation>();
        if (!PartyLedger.TableExists(connection, transaction, provider, "appr_delegations"))
            return result;
        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        await using var read = Cmd(connection, transaction, """
            SELECT delegation_id, company_key, delegator, delegate_user, doc_kind,
                   valid_from, valid_to, is_active
            FROM appr_delegations WHERE company_key = @company
            ORDER BY valid_to DESC
            """);
        Add(read, "@company", company);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new ApprDelegation(
                reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetString(5), reader.GetString(6), BoolValue(reader.GetValue(7))));
        return result;
    }

    // ------------------------------------------- standalone (own transaction)

    /// <summary>Runs work in its own transaction on a fresh connection —
    /// the UI/service entry point. The in-transaction overloads above are
    /// what posting consumers call.</summary>
    public static async Task<T> InTransactionAsync<T>(
        string provider, string connectionString,
        Func<DbConnection, DbTransaction, Task<T>> work,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        var prov = GlPosting.NormalizeProvider(provider);
        await using DbConnection connection = prov == "PostgreSQL"
            ? new GuardedPgConnection(connectionString)
            : new SqliteConnection(connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await work(connection, transaction).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    // ------------------------------------------------------------- helpers

    public static IReadOnlyList<ApprStep> ApplicableSteps(ApprPolicy policy, decimal amountBase)
        => policy.Steps
            .Where(s => amountBase >= s.MinAmount
                        && (s.MaxAmount is null || amountBase <= s.MaxAmount.Value))
            .OrderBy(s => s.StepNo)
            .ToList();

    private const string RequestSelect = """
        SELECT request_id, company_key, doc_kind, doc_key, doc_no, amount, currency_code,
               status, current_step, total_steps, submitter, creator, submitted_at,
               due_at, expires_at, escalated, decided_by, reason
        FROM appr_requests
        """;

    private static async Task<ApprPolicy?> LoadPolicyAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, string docKind, CancellationToken cancellationToken)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "appr_policies"))
            return null;
        var company = await CompanyKeyAsync(connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
        string policyId;
        bool enabled;
        int escalation, expiry;
        await using (var read = Cmd(connection, transaction, """
            SELECT policy_id, is_enabled, escalation_hours, expiry_hours
            FROM appr_policies WHERE company_key = @company AND doc_kind = @kind
            """))
        {
            Add(read, "@company", company);
            Add(read, "@kind", ApprKinds.Normalize(docKind));
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;
            policyId = reader.GetString(0);
            enabled = BoolValue(reader.GetValue(1));
            escalation = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
            expiry = Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture);
        }
        var steps = new List<ApprStep>();
        await using (var read = Cmd(connection, transaction, """
            SELECT step_no, min_amount, max_amount, approver_user, role_code, permission_code
            FROM appr_steps WHERE policy_id = @policy ORDER BY step_no
            """))
        {
            Add(read, "@policy", policyId);
            await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                steps.Add(new ApprStep(
                    Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Dec(reader.GetValue(1)),
                    reader.IsDBNull(2) ? null : Dec(reader.GetValue(2)),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5)));
        }
        return new ApprPolicy(policyId, company, ApprKinds.Normalize(docKind),
            enabled, escalation, expiry, steps);
    }

    private static async Task<ApprRequest?> FindOpenAsync(
        DbConnection connection, DbTransaction transaction,
        string company, string kind, string docKey, CancellationToken cancellationToken)
    {
        await using var read = Cmd(connection, transaction, RequestSelect + " " + """
             WHERE company_key = @company AND doc_kind = @kind AND doc_key = @doc
               AND status IN ('Pending', 'Approved')
             ORDER BY submitted_at DESC
             """);
        Add(read, "@company", company);
        Add(read, "@kind", kind);
        Add(read, "@doc", docKey);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRequest(reader) : null;
    }

    private static async Task<ApprRequest?> LoadRequestAsync(
        DbConnection connection, DbTransaction transaction, string requestId,
        CancellationToken cancellationToken)
    {
        await using var read = Cmd(connection, transaction,
            RequestSelect + " WHERE request_id = @id");
        Add(read, "@id", requestId);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            ? ReadRequest(reader) : null;
    }

    private static async Task<IReadOnlyList<ApprStep>> LoadStepsSnapshotAsync(
        DbConnection connection, DbTransaction transaction, string requestId,
        CancellationToken cancellationToken)
    {
        await using var read = Cmd(connection, transaction,
            "SELECT steps_json FROM appr_requests WHERE request_id = @id");
        Add(read, "@id", requestId);
        var json = Convert.ToString(
            await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        if (string.IsNullOrWhiteSpace(json)) return Array.Empty<ApprStep>();
        return JsonSerializer.Deserialize<List<ApprStep>>(json, JsonOpts) ?? new List<ApprStep>();
    }

    private static async Task UpdateRequestAsync(
        DbConnection connection, DbTransaction transaction, string requestId,
        string status, int currentStep, string actor, string? reason, DateTime now,
        CancellationToken cancellationToken)
    {
        await using var update = Cmd(connection, transaction, """
            UPDATE appr_requests
            SET status = @status, current_step = @step,
                decided_at = CASE WHEN @status = 'Pending' THEN decided_at ELSE @at END,
                decided_by = CASE WHEN @status = 'Pending' THEN decided_by ELSE @actor END,
                reason = COALESCE(@reason, reason)
            WHERE request_id = @id AND status = 'Pending'
            """);
        Add(update, "@status", status);
        Add(update, "@step", currentStep);
        Add(update, "@at", Iso(now));
        Add(update, "@actor", actor.Trim());
        Add(update, "@reason", (object?)NullIfBlank(reason) ?? DBNull.Value);
        Add(update, "@id", requestId);
        if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new AppError(ErrorCodes.ApprovalRequestStateInvalid,
                "Approval request changed concurrently; the decision was not applied.", requestId);
    }

    private static async Task<IReadOnlyList<string>> DelegatorsForAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string company, string kind, string actor, CancellationToken cancellationToken)
    {
        var result = new List<string>();
        var now = Iso(DateTime.UtcNow);
        await using var read = Cmd(connection, transaction, $"""
            SELECT delegator FROM appr_delegations
            WHERE company_key = @company AND lower(delegate_user) = lower(@actor)
              AND is_active = {(PartyLedger.IsPostgres(provider) ? "true" : "1")}
              AND (doc_kind IS NULL OR doc_kind = @kind)
              AND valid_from <= @now AND valid_to > @now
            """);
        Add(read, "@company", company);
        Add(read, "@actor", actor.Trim());
        Add(read, "@kind", kind);
        Add(read, "@now", now);
        await using var reader = await read.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(reader.GetString(0));
        return result;
    }

    private static async Task<bool> HasRoleAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string company, string username, string roleCode, CancellationToken cancellationToken)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, "user_roles"))
            return false;
        var active = PartyLedger.IsPostgres(provider) ? "true" : "1";
        var deleted = PartyLedger.IsPostgres(provider) ? "false" : "0";
        await using var read = Cmd(connection, transaction, $"""
            SELECT COUNT(*) FROM users u
            JOIN user_roles ur ON ur.user_id = u.user_id
            JOIN roles r ON r.role_id = ur.role_id
            WHERE lower(u.username) = lower(@user) AND upper(r.role_code) = upper(@role)
              AND u.is_active = {active} AND u.is_deleted = {deleted}
              AND r.is_active = {active} AND r.is_deleted = {deleted}
            """);
        Add(read, "@user", username.Trim());
        Add(read, "@role", roleCode.Trim());
        var count = Convert.ToInt64(
            await read.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);
        return count > 0;
    }

    private static async Task AuditAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string company, string kind, string docKey, string? docNo,
        string eventType, string? actor, string details, CancellationToken cancellationToken)
    {
        await AuditTx.WriteAsync(connection, transaction, provider, company, actor,
            "APPROVAL_" + eventType.ToUpperInvariant(),
            $"kind={kind} doc={docNo ?? docKey} {details}", cancellationToken).ConfigureAwait(false);
        // Commercial documents also land in the per-document event log
        // (its doc_side CHECK admits only SALES/PURCHASE, so journal and
        // voucher kinds rely on the security audit row above).
        var side = kind switch
        {
            ApprKinds.SalesInvoice or ApprKinds.SalesOrder or ApprKinds.SalesQuotation => "SALES",
            ApprKinds.PurchaseInvoice or ApprKinds.PurchaseOrder
                or ApprKinds.PurchaseRequisition or ApprKinds.PurchaseReturn => "PURCHASE",
            _ => null,
        };
        if (side is not null && long.TryParse(docKey, NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var docId))
            DocEvents.Write(connection, transaction, provider, company, side, kind,
                docId, docNo, eventType, actor ?? string.Empty, details);
    }

    private static async Task<string> CompanyKeyAsync(
        DbConnection connection, DbTransaction transaction, string provider,
        string companyKey, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(companyKey))
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid, "Company is required for approval.");
        if (!PartyLedger.TableExists(connection, transaction, provider, "companies"))
            return companyKey.Trim();
        return await PartyLedger.ResolveCompanyCodeAsync(
            connection, transaction, provider, companyKey, cancellationToken).ConfigureAwait(false);
    }

    private static ApprRequest ReadRequest(DbDataReader reader) => new(
        reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
        reader.GetString(4), Dec(reader.GetValue(5)), reader.GetString(6), reader.GetString(7),
        Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
        Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
        reader.GetString(10), reader.GetString(11), reader.GetString(12),
        reader.IsDBNull(13) ? null : reader.GetString(13),
        reader.IsDBNull(14) ? null : reader.GetString(14),
        BoolValue(reader.GetValue(15)),
        reader.IsDBNull(16) ? null : reader.GetString(16),
        reader.IsDBNull(17) ? null : reader.GetString(17));

    private static string RequireKind(string docKind)
    {
        var kind = ApprKinds.Normalize(docKind);
        if (!ApprKinds.IsKnown(kind))
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid,
                $"Unknown approval document kind '{docKind}'.", docKind ?? string.Empty);
        return kind;
    }

    private static void RequireUser(string? user, string label)
    {
        if (string.IsNullOrWhiteSpace(user))
            throw new AppError(ErrorCodes.ApprovalPolicyInvalid, $"{label} is required.");
    }

    private static bool SameUser(string? a, string? b)
        => !string.IsNullOrWhiteSpace(a) && !string.IsNullOrWhiteSpace(b)
           && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static decimal Round2(decimal value)
        => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal Dec(object value)
        => Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static bool BoolValue(object value)
        => value is bool b ? b : Convert.ToInt32(value, CultureInfo.InvariantCulture) != 0;

    private static object Bool(string provider, bool value)
        => PartyLedger.IsPostgres(provider) ? value : value ? 1 : 0;

    private static string Iso(DateTime utc)
        => utc.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);

    private static DateTime ParseIso(string value)
        => DateTime.Parse(value, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);

    private static DbCommand Cmd(DbConnection connection, DbTransaction transaction, string sql)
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
