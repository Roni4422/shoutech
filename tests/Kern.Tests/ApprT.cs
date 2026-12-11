using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>Unified approval engine (migration 176): default-off gate,
/// amount tiers with sequential steps, segregation of duties,
/// permission/role/delegation checks, edit invalidation, expiry and
/// escalation, against a fully migrated SQLite database.</summary>
public sealed class ApprT
{
    private const string Company = "TST";
    private static readonly Func<string, bool> AllPerms = _ => true;
    private static readonly Func<string, bool> NoPerms = _ => false;

    private static async Task<(string Dir, string Cs)> MigratedDbAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "appr-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "appr.db");
        var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
        Assert.True(migration.Success, migration.Message);
        var again = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
        Assert.True(again.Success && again.AppliedCount == 0,
            "migration rerun must be a no-op");
        return (dir, $"Data Source={dbPath};");
    }

    private static void Cleanup(string dir)
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(dir, recursive: true); } catch { /* temp cleanup */ }
    }

    private static Task<T> Tx<T>(string cs, Func<System.Data.Common.DbConnection, System.Data.Common.DbTransaction, Task<T>> work)
        => ApprSvc.InTransactionAsync("SQLite", cs, work);

    [Fact]
    public async Task GateIsOffByDefaultAndTiersDecideSequentially()
    {
        var (dir, cs) = await MigratedDbAsync();
        try
        {
            // No policy: gate passes, submit is NotRequired.
            await Tx(cs, async (c, tx) =>
            {
                await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 999999m, "clerk");
                var none = await ApprSvc.SubmitAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7",
                    999999m, "SAR", "clerk", "clerk");
                Assert.Equal(ApprStatus.NotRequired, none.Status);
                return true;
            });

            // Two tiers: step 1 from 0 (limit 1000, named approver),
            // step 2 from 1000 (permission). Amount 500 -> step 1 only;
            // amount 5000 -> escalates past step 1's limit to step 2.
            await Tx(cs, (c, tx) => ApprSvc.SavePolicyAsync(c, tx, "SQLite", Company, "PUR",
                true, escalationHours: 1, expiryHours: 0,
                new[]
                {
                    new ApprStep(1, 0m, 1000m, "boss", null, null),
                    new ApprStep(2, 1000m, null, null, null, ApprPerms.Decide),
                }, "admin", AllPerms));

            var small = await Tx(cs, (c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
                "PUR", "7", "PUR-7", 500m, "SAR", "clerk", "clerk"));
            Assert.Equal(ApprStatus.Pending, small.Status);
            Assert.Equal(1, small.TotalSteps);

            // Gate blocks before approval; duplicate submit refused.
            await Assert.ThrowsAsync<AppError>(() => Tx(cs, async (c, tx) =>
            {
                await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 500m, "clerk");
                return true;
            }));
            var dup = await Assert.ThrowsAsync<AppError>(() => Tx(cs, (c, tx) =>
                ApprSvc.SubmitAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7",
                    500m, "SAR", "clerk", "clerk")));
            Assert.Equal(ErrorCodes.ApprovalAlreadyPending, dup.Code);

            // SoD: creator/submitter cannot decide; wrong approver cannot.
            var sod = await Assert.ThrowsAsync<AppError>(() => Tx(cs, (c, tx) =>
                ApprSvc.DecideAsync(c, tx, "SQLite", small.RequestId!, "clerk", true, null, AllPerms)));
            Assert.Equal(ErrorCodes.ApprovalSelfDecision, sod.Code);
            var wrong = await Assert.ThrowsAsync<AppError>(() => Tx(cs, (c, tx) =>
                ApprSvc.DecideAsync(c, tx, "SQLite", small.RequestId!, "other", true, null, AllPerms)));
            Assert.Equal(ErrorCodes.ApprovalStepNotYours, wrong.Code);
            var noPerm = await Assert.ThrowsAsync<AppError>(() => Tx(cs, (c, tx) =>
                ApprSvc.DecideAsync(c, tx, "SQLite", small.RequestId!, "boss", true, null, NoPerms)));
            Assert.Equal(ErrorCodes.ApprovalStepNotYours, noPerm.Code);

            var decided = await Tx(cs, (c, tx) => ApprSvc.DecideAsync(
                c, tx, "SQLite", small.RequestId!, "boss", true, null, AllPerms));
            Assert.Equal(ApprStatus.Approved, decided.Status);

            // Gate passes at the approved amount, blocks a changed one.
            await Tx(cs, async (c, tx) =>
            {
                await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 500m, "clerk");
                return true;
            });
            await Assert.ThrowsAsync<AppError>(() => Tx(cs, async (c, tx) =>
            {
                await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 501m, "clerk");
                return true;
            }));

            // Edit invalidation voids the approval.
            var invalidated = await Tx(cs, (c, tx) => ApprSvc.InvalidateAsync(
                c, tx, "SQLite", Company, "PUR", "7", "PUR-7", "clerk"));
            Assert.Equal(1, invalidated);
            await Assert.ThrowsAsync<AppError>(() => Tx(cs, async (c, tx) =>
            {
                await ApprSvc.GateAsync(c, tx, "SQLite", Company, "PUR", "7", "PUR-7", 500m, "clerk");
                return true;
            }));

            // Large amount: only step 2 applies (step 1 limit escalated past).
            var large = await Tx(cs, (c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
                "PUR", "8", "PUR-8", 5000m, "SAR", "clerk", "clerk"));
            Assert.Equal(1, large.TotalSteps);
            var largeDecided = await Tx(cs, (c, tx) => ApprSvc.DecideAsync(
                c, tx, "SQLite", large.RequestId!, "finance", true, null, AllPerms));
            Assert.Equal(ApprStatus.Approved, largeDecided.Status);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task DelegationExpiryAndEscalation()
    {
        var (dir, cs) = await MigratedDbAsync();
        try
        {
            await Tx(cs, (c, tx) => ApprSvc.SavePolicyAsync(c, tx, "SQLite", Company, "PAY",
                true, escalationHours: 0, expiryHours: 1,
                new[] { new ApprStep(1, 0m, null, "boss", null, null) },
                "admin", AllPerms));

            var request = await Tx(cs, (c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
                "PAY", "voucher-1", "PAY-1", 250m, "SAR", "clerk", "clerk"));

            // Expired delegation does not authorize; active one does.
            await Tx(cs, (c, tx) => ApprSvc.SaveDelegationAsync(c, tx, "SQLite", Company,
                "boss", "deputy", "PAY",
                DateTime.UtcNow.AddDays(-2), DateTime.UtcNow.AddDays(-1), "boss", AllPerms));
            var expired = await Assert.ThrowsAsync<AppError>(() => Tx(cs, (c, tx) =>
                ApprSvc.DecideAsync(c, tx, "SQLite", request.RequestId!, "deputy", true, null, AllPerms)));
            Assert.Equal(ErrorCodes.ApprovalStepNotYours, expired.Code);

            await Tx(cs, (c, tx) => ApprSvc.SaveDelegationAsync(c, tx, "SQLite", Company,
                "boss", "deputy", "PAY",
                DateTime.UtcNow.AddHours(-1), DateTime.UtcNow.AddDays(1), "boss", AllPerms));
            var decided = await Tx(cs, (c, tx) => ApprSvc.DecideAsync(
                c, tx, "SQLite", request.RequestId!, "deputy", true, null, AllPerms));
            Assert.Equal(ApprStatus.Approved, decided.Status);

            // Request expiry: backdate expires_at, decision marks Expired.
            var stale = await Tx(cs, (c, tx) => ApprSvc.SubmitAsync(c, tx, "SQLite", Company,
                "PAY", "voucher-2", "PAY-2", 250m, "SAR", "clerk", "clerk"));
            using (var c = new SqliteConnection(cs))
            {
                c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = "UPDATE appr_requests SET expires_at = '2000-01-01T00:00:00.000Z', due_at = '2000-01-01T00:00:00.000Z' WHERE request_id = @id";
                var p = cmd.CreateParameter(); p.ParameterName = "@id"; p.Value = stale.RequestId;
                cmd.Parameters.Add(p);
                cmd.ExecuteNonQuery();
            }
            var escalated = await Tx(cs, (c, tx) => ApprSvc.EscalateOverdueAsync(
                c, tx, "SQLite", Company, "admin"));
            Assert.Equal(1, escalated);
            var expiredResult = await Tx(cs, (c, tx) => ApprSvc.DecideAsync(
                c, tx, "SQLite", stale.RequestId!, "boss", true, null, AllPerms));
            Assert.Equal(ApprStatus.Expired, expiredResult.Status);

            // Audit rows were written for the transitions.
            using var check = new SqliteConnection(cs);
            check.Open();
            using var count = check.CreateCommand();
            count.CommandText = "SELECT COUNT(*) FROM security_audit_log WHERE event_type LIKE 'APPROVAL_%'";
            Assert.True(Convert.ToInt64(count.ExecuteScalar()) >= 5);
        }
        finally { Cleanup(dir); }
    }

    [Fact]
    public async Task PolicyValidationAndPermission()
    {
        var (dir, cs) = await MigratedDbAsync();
        try
        {
            var denied = await Assert.ThrowsAsync<AppError>(() => Tx(cs, (c, tx) =>
                ApprSvc.SavePolicyAsync(c, tx, "SQLite", Company, "JRN", true, 0, 0,
                    new[] { new ApprStep(1, 0m, null, "boss", null, null) }, "admin", NoPerms)));
            Assert.Equal(ErrorCodes.ApprovalStepNotYours, denied.Code);

            var invalid = await Assert.ThrowsAsync<AppError>(() => Tx(cs, (c, tx) =>
                ApprSvc.SavePolicyAsync(c, tx, "SQLite", Company, "JRN", true, 0, 0,
                    new[] { new ApprStep(1, 0m, null, null, null, null) }, "admin", AllPerms)));
            Assert.Equal(ErrorCodes.ApprovalPolicyInvalid, invalid.Code);

            // Disabled policy with steps: gate still passes (default OFF).
            await Tx(cs, (c, tx) => ApprSvc.SavePolicyAsync(c, tx, "SQLite", Company, "JRN",
                false, 0, 0,
                new[] { new ApprStep(1, 0m, null, "boss", null, null) }, "admin", AllPerms));
            await Tx(cs, async (c, tx) =>
            {
                await ApprSvc.GateAsync(c, tx, "SQLite", Company, "JRN", "j-1", "JV-1", 100m, "clerk");
                return true;
            });
        }
        finally { Cleanup(dir); }
    }
}
