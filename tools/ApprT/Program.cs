// ApprHarness — unified approval engine (176), headless twin of
// tests/Kern.Tests/ApprT.cs for Linux runs.
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

const string Company = "TST";
Func<string, bool> all = _ => true;
Func<string, bool> none = _ => false;
var root = Path.Combine(Path.GetTempPath(), "appr-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "appr.db");
var cs = $"Data Source={dbPath};";
var pass = 0; var fail = 0;
void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}
Task<T> Tx<T>(Func<DbConnection, DbTransaction, Task<T>> work)
    => ApprSvc.InTransactionAsync("SQLite", cs, work);
async Task<string?> ThrowsCode(Func<Task> work)
{
    try { await work(); return null; }
    catch (AppError ex) { return ex.Code; }
}
long Scalar(string sql)
{
    using var c = new SqliteConnection(cs); c.Open();
    using var cmd = c.CreateCommand(); cmd.CommandText = sql;
    var v = cmd.ExecuteScalar();
    return v is null or DBNull ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);
}

var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A0 fresh schema migrates through 176", migration.Success, migration.Message);
var again = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A1 rerun applies nothing", again.Success && again.AppliedCount == 0,
    $"{again.AppliedCount} {again.Message}");
Check("A2 approval permissions seeded",
    Scalar("SELECT COUNT(*) FROM permissions WHERE permission_code LIKE 'APPROVAL.%'") == 4);
Check("A3 no policy seeded (default OFF)",
    Scalar("SELECT COUNT(*) FROM appr_policies") == 0);

// Default off: gate passes, submit NotRequired.
await Tx(async (c, tx) =>
{
    await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 999999m, "clerk");
    var r = await ApprSvc.SubmitAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7",
        999999m, "SAR", "clerk", "clerk");
    Check("B0 no policy = NotRequired", r.Status == ApprStatus.NotRequired);
    return true;
});

await Tx((c, tx) => ApprSvc.SavePolicyAsync(c, tx, "SQLite", Company, "PUR",
    true, 1, 0,
    new[]
    {
        new ApprStep(1, 0m, 1000m, "boss", null, null),
        new ApprStep(2, 1000m, null, null, null, ApprPerms.Decide),
    }, "admin", all));

var small = await Tx((c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
    "PUR", "7", "PUR-7", 500m, "SAR", "clerk", "clerk"));
Check("B1 small amount = 1 step", small.Status == ApprStatus.Pending && small.TotalSteps == 1);
Check("B2 gate blocks unapproved", await ThrowsCode(() => Tx(async (c, tx) =>
{
    await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 500m, "clerk");
    return true;
})) == ErrorCodes.ApprovalRequired);
Check("B3 duplicate submit refused", await ThrowsCode(() => Tx((c, tx) =>
    ApprSvc.SubmitAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 500m, "SAR", "clerk", "clerk")))
    == ErrorCodes.ApprovalAlreadyPending);
Check("B4 SoD blocks creator", await ThrowsCode(() => Tx((c, tx) =>
    ApprSvc.DecideAsync(c, tx, "SQLite", small.RequestId!, "clerk", true, null, all)))
    == ErrorCodes.ApprovalSelfDecision);
Check("B5 wrong approver refused", await ThrowsCode(() => Tx((c, tx) =>
    ApprSvc.DecideAsync(c, tx, "SQLite", small.RequestId!, "other", true, null, all)))
    == ErrorCodes.ApprovalStepNotYours);
Check("B6 missing permission refused", await ThrowsCode(() => Tx((c, tx) =>
    ApprSvc.DecideAsync(c, tx, "SQLite", small.RequestId!, "boss", true, null, none)))
    == ErrorCodes.ApprovalStepNotYours);

var decided = await Tx((c, tx) => ApprSvc.DecideAsync(
    c, tx, "SQLite", small.RequestId!, "boss", true, null, all));
Check("B7 named approver approves", decided.Status == ApprStatus.Approved);
await Tx(async (c, tx) =>
{
    await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 500m, "clerk");
    Check("B8 gate passes at approved amount", true);
    return true;
});
Check("B9 gate blocks changed amount", await ThrowsCode(() => Tx(async (c, tx) =>
{
    await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 501m, "clerk");
    return true;
})) == ErrorCodes.ApprovalRequired);
var invalidated = await Tx((c, tx) => ApprSvc.InvalidateAsync(
    c, tx, "SQLite", Company, "PUR", "7", "PUR-7", "clerk"));
Check("B10 edit invalidates approval", invalidated == 1);
Check("B11 gate blocks after invalidation", await ThrowsCode(() => Tx(async (c, tx) =>
{
    await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 500m, "clerk");
    return true;
})) == ErrorCodes.ApprovalRequired);

var large = await Tx((c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
    "PUR", "8", "PUR-8", 5000m, "SAR", "clerk", "clerk"));
Check("C0 large amount escalates past step-1 limit", large.TotalSteps == 1);
var largeDecided = await Tx((c, tx) => ApprSvc.DecideAsync(
    c, tx, "SQLite", large.RequestId!, "finance", true, null, all));
Check("C1 tier-2 approver approves", largeDecided.Status == ApprStatus.Approved);

// Sequential two-step chain (both tiers apply).
await Tx((c, tx) => ApprSvc.SavePolicyAsync(c, tx, "SQLite", Company, "JRN",
    true, 0, 0,
    new[]
    {
        new ApprStep(1, 0m, null, "boss", null, null),
        new ApprStep(2, 100m, null, "finance", null, null),
    }, "admin", all));
var chain = await Tx((c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
    "JRN", "j-1", "JV-1", 500m, "SAR", "clerk", "clerk"));
Check("C2 sequential chain has 2 steps", chain.TotalSteps == 2);
Check("C3 step 2 cannot decide first", await ThrowsCode(() => Tx((c, tx) =>
    ApprSvc.DecideAsync(c, tx, "SQLite", chain.RequestId!, "finance", true, null, all)))
    == ErrorCodes.ApprovalStepNotYours);
var step1 = await Tx((c, tx) => ApprSvc.DecideAsync(
    c, tx, "SQLite", chain.RequestId!, "boss", true, null, all));
Check("C4 step 1 advances chain", step1.Status == ApprStatus.Pending && step1.CurrentStep == 2);
var step2 = await Tx((c, tx) => ApprSvc.DecideAsync(
    c, tx, "SQLite", chain.RequestId!, "finance", true, null, all));
Check("C5 step 2 completes chain", step2.Status == ApprStatus.Approved);

// Delegation + expiry + escalation.
await Tx((c, tx) => ApprSvc.SavePolicyAsync(c, tx, "SQLite", Company, "PAY",
    true, 0, 1,
    new[] { new ApprStep(1, 0m, null, "boss", null, null) }, "admin", all));
var pay = await Tx((c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
    "PAY", "voucher-1", "PAY-1", 250m, "SAR", "clerk", "clerk"));
await Tx((c, tx) => ApprSvc.SaveDelegationAsync(c, tx, "SQLite", Company,
    "boss", "deputy", "PAY", DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-1), "boss", all));
Check("D0 expired delegation refused", await ThrowsCode(() => Tx((c, tx) =>
    ApprSvc.DecideAsync(c, tx, "SQLite", pay.RequestId!, "deputy", true, null, all)))
    == ErrorCodes.ApprovalStepNotYours);
await Tx((c, tx) => ApprSvc.SaveDelegationAsync(c, tx, "SQLite", Company,
    "boss", "deputy", "PAY", DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddDays(1), "boss", all));
var delegated = await Tx((c, tx) => ApprSvc.DecideAsync(
    c, tx, "SQLite", pay.RequestId!, "deputy", true, null, all));
Check("D1 active delegation approves", delegated.Status == ApprStatus.Approved);
Check("D2 on_behalf_of recorded",
    Scalar("SELECT COUNT(*) FROM appr_decisions WHERE actor='deputy' AND on_behalf_of='boss'") == 1);

var stale = await Tx((c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
    "PAY", "voucher-2", "PAY-2", 250m, "SAR", "clerk", "clerk"));
using (var c = new SqliteConnection(cs))
{
    c.Open();
    using var cmd = c.CreateCommand();
    cmd.CommandText = "UPDATE appr_requests SET expires_at='2000-01-01T00:00:00.000Z', due_at='2000-01-01T00:00:00.000Z' WHERE request_id=@id";
    var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.Value = stale.RequestId;
    cmd.Parameters.Add(p);
    cmd.ExecuteNonQuery();
}
var escalated = await Tx((c, tx) => ApprSvc.EscalateOverdueAsync(c, tx, "SQLite", Company, "admin"));
Check("D3 overdue escalated", escalated == 1);
var expiredResult = await Tx((c, tx) => ApprSvc.DecideAsync(
    c, tx, "SQLite", stale.RequestId!, "boss", true, null, all));
Check("D4 expired request marked Expired", expiredResult.Status == ApprStatus.Expired);
Check("D5 audit rows written",
    Scalar("SELECT COUNT(*) FROM security_audit_log WHERE event_type LIKE 'APPROVAL_%'") >= 8);
using (var verifyConn = new SqliteConnection(cs))
{
    verifyConn.Open();
    Check("D6 audit chain verifies",
        AuditChain.Verify(verifyConn, "SQLite", AuditChain.StreamSecurity).Ok);
}

// E: consumer proof — journal posting gate (JRN) and payment
// voucher policy separation (PAY), through the real repository.
{
    var companyId = Guid.NewGuid();
    using (var c = new SqliteConnection(cs))
    {
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES (@id, 'TST', 'TST', 'TST')";
        var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.Value = companyId.ToString("D");
        cmd.Parameters.Add(p);
        cmd.ExecuteNonQuery();
    }
    var structure = new AccountingStructureRepository("SQLite", cs);
    await structure.CreateFiscalYearAsync(companyId, 2026, "admin");
    var cash = await structure.CreateAccountAsync(companyId, "1101", "Cash", "ASSET");
    var sales = await structure.CreateAccountAsync(companyId, "4101", "Sales", "REVENUE");
    var journals = new JournalRepository("SQLite", cs);

    async Task<Guid> Draft(string docNo, decimal amount)
    {
        var entry = new JournalEntry(new DateOnly(2026, 10, 16), "approval consumer", documentNumber: docNo);
        entry.AddLine(cash, amount, 0m);
        entry.AddLine(sales, 0m, amount);
        await journals.SaveDraftAsync(companyId, entry, "clerk");
        return entry.Id;
    }

    // JRN policy from earlier section C is enabled (boss -> finance).
    var jrnId = await Draft("JV-APPR-1", 500m);
    Check("E0 journal post blocked without approval",
        await ThrowsCode(() => journals.PostAsync(jrnId, "clerk")) == ErrorCodes.ApprovalRequired);
    var jrnReq = await Tx((c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
        "JRN", jrnId.ToString("D"), "JV-APPR-1", 500m, "SAR", "clerk", "clerk"));
    await Tx((c, tx) => ApprSvc.DecideAsync(c, tx, "SQLite", jrnReq.RequestId!, "boss", true, null, all));
    await Tx((c, tx) => ApprSvc.DecideAsync(c, tx, "SQLite", jrnReq.RequestId!, "finance", true, null, all));
    await journals.PostAsync(jrnId, "clerk");
    Check("E1 journal posts after chain approval",
        Scalar($"SELECT COUNT(*) FROM journal_entries WHERE journal_entry_id='{jrnId:D}' AND status=1") == 1);

    // PAY voucher: its own policy (boss) governs, JRN approval does not.
    var payId = await Draft("PAY-APPR-1", 250m);
    Check("E2 payment voucher blocked by PAY policy",
        await ThrowsCode(() => journals.PostAsync(payId, "clerk")) == ErrorCodes.ApprovalRequired);
    var payReq = await Tx((c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
        "PAY", payId.ToString("D"), "PAY-APPR-1", 250m, "SAR", "clerk", "clerk"));
    await Tx((c, tx) => ApprSvc.DecideAsync(c, tx, "SQLite", payReq.RequestId!, "boss", true, null, all));
    await journals.PostAsync(payId, "clerk");
    Check("E3 payment voucher posts after PAY approval",
        Scalar($"SELECT COUNT(*) FROM journal_entries WHERE journal_entry_id='{payId:D}' AND status=1") == 1);
}

Console.WriteLine($"RESULT {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
