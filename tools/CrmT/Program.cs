// CrmServiceHarness — CRM service requests proof (stage 8,
// migration 153): numbering, supplier party, linked follow-up,
// summary/overdue, duplicate + bad-link refusal (CRM-9009),
// resolution completing the follow-up, terminal guard, delete.
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

var pass = 0;
var fail = 0;
void Report(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}

const string CO = "CRM8";
const string Actor = "crm-harness";
var root = Path.Combine(Path.GetTempPath(), "crm-svc-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "crm.db");
var cs = $"Data Source={dbPath};";
try
{
    var migrated = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
    Report("migrator fresh success", migrated.Success);
    var again = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
    Report("migrator idempotent", again.Success);

    var partyId = Guid.NewGuid();
    using (var c = new SqliteConnection(cs))
    {
        c.Open();
        void Exec(string sql)
        {
            using var cmd = c.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        Exec($"INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ('{Guid.NewGuid():D}', '{CO}', 'CRM8', 'CRM8');");
        Exec($"INSERT INTO parties (id, company_id, kind, code, name_en, ledger_id) VALUES ('{partyId:D}', '{CO}', 'S', 'SUP-8', 'Service Supplier', 8801);");
    }
    long Scalar(string sql)
    {
        using var c = new SqliteConnection(cs);
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    var crm = new CrmService(new CrmRepository("SQLite", cs));
    Report("supplier in service party options",
        (await crm.GetAllPartyOptionsAsync(CO)).Any(p => p.Id == partyId));
    Report("supplier not in customer options",
        (await crm.GetPartyOptionsAsync(CO)).All(p => p.Id != partyId));
    Report("service permissions seeded",
        Scalar("SELECT COUNT(*) FROM permissions WHERE permission_code IN ('CRM.SERVICE.VIEW','CRM.SERVICE.EDIT')") == 2);

    var today = DateTime.Today;
    var request = new CrmServiceRequest
    {
        PartyId = partyId,
        Subject = "Pump repair",
        Description = "Seal leaking",
        Kind = CrmServiceKinds.Repair,
        Priority = CrmServicePriorities.Urgent,
        ContactName = "Omar",
        ContactPhone = "+300-8",
        AssignedTo = "REP-1",
        OpenedDate = today.AddDays(-5).ToString("yyyy-MM-dd"),
        DueDate = today.AddDays(-1).ToString("yyyy-MM-dd")
    };
    await crm.SaveServiceRequestAsync(CO, request, Actor);
    Report("number allocated SR-year-0001", request.RequestNo == $"SR-{today.Year}-0001", request.RequestNo);
    var saved = (await crm.GetServiceRequestsAsync(CO, openOnly: true)).Single();
    Report("round-trip party/subject", saved.PartyName == "Service Supplier" && saved.Subject == "Pump repair");
    Report("overdue derived", saved.IsOverdue(today.ToString("yyyy-MM-dd")));
    var summary = await crm.GetServiceSummaryAsync(CO, today.ToString("yyyy-MM-dd"));
    Report("summary 1/1/1/1/0", summary == new CrmServiceSummary(1, 1, 1, 1, 0), summary.ToString());
    Report("linked planned follow-up",
        Scalar($"SELECT COUNT(*) FROM crm_activities WHERE service_request_id = '{request.Id:D}' AND status = 'Planned'") == 1);

    async Task<string?> CodeOf(Func<Task> action)
    {
        try { await action(); return null; }
        catch (AppError ex) { return ex.Code; }
    }
    Report("duplicate number CRM-9009", await CodeOf(() => crm.SaveServiceRequestAsync(CO, new CrmServiceRequest
    {
        PartyId = partyId, Subject = "Copy", RequestNo = request.RequestNo,
        OpenedDate = request.OpenedDate, DueDate = request.DueDate
    }, Actor)) == ErrorCodes.CrmServiceRequestInvalid);
    Report("unknown warranty CRM-9009", await CodeOf(() => crm.SaveServiceRequestAsync(CO, new CrmServiceRequest
    {
        PartyId = partyId, Subject = "Bad link", WarrantyId = 999999,
        OpenedDate = request.OpenedDate, DueDate = request.DueDate
    }, Actor)) == ErrorCodes.CrmServiceRequestInvalid);
    Report("unknown party CRM-9009", await CodeOf(() => crm.SaveServiceRequestAsync(CO, new CrmServiceRequest
    {
        PartyId = Guid.NewGuid(), Subject = "No party",
        OpenedDate = request.OpenedDate, DueDate = request.DueDate
    }, Actor)) == ErrorCodes.CrmServiceRequestInvalid);

    saved.Status = CrmServiceStatuses.Resolved;
    Report("resolve without notes CRM-9009",
        await CodeOf(() => crm.SaveServiceRequestAsync(CO, saved, Actor)) == ErrorCodes.CrmServiceRequestInvalid);
    saved.ResolutionNotes = "Seal replaced";
    await crm.SaveServiceRequestAsync(CO, saved, Actor);
    Report("follow-up completed on resolve",
        Scalar($"SELECT COUNT(*) FROM crm_activities WHERE service_request_id = '{request.Id:D}' AND status = 'Done'") == 1);
    Report("open list empty after resolve", (await crm.GetServiceRequestsAsync(CO, openOnly: true)).Count == 0);

    saved.Status = CrmServiceStatuses.Closed;
    await crm.SaveServiceRequestAsync(CO, saved, Actor);
    saved.Status = CrmServiceStatuses.Open;
    Report("closed is terminal CRM-9009",
        await CodeOf(() => crm.SaveServiceRequestAsync(CO, saved, Actor)) == ErrorCodes.CrmServiceRequestInvalid);

    await crm.DeleteServiceRequestAsync(CO, request.Id, Actor);
    Report("delete removes request and follow-up",
        (await crm.GetServiceRequestsAsync(CO)).Count == 0
        && Scalar($"SELECT COUNT(*) FROM crm_activities WHERE service_request_id = '{request.Id:D}' AND is_deleted = 0") == 0);
}
catch (Exception ex)
{
    Report("harness executes", false, ex.GetType().Name + ": " + ex.Message);
}
finally
{
    SqliteConnection.ClearAllPools();
    try { Directory.Delete(root, recursive: true); } catch (IOException) { }
}
Console.WriteLine($"CrmServiceHarness: {pass} PASS / {fail} FAIL");
return fail == 0 ? 0 : 1;
