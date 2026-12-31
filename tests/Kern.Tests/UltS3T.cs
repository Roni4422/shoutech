using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Stage 3 (2026-12-30) acceptance: POS activity audit before/after
/// with full history filters and service permission, installment
/// service permission context, explicit rejection of an advanced
/// voucher beyond the plan obligation (no silent clipping), and
/// source guards for the reset-leak / //unit / unsigned-sender fixes.
/// </summary>
public sealed class UltS3T
{
    private const string Company = "S3CO";

    private static (string Cs, Action Cleanup) MigratedDb()
    {
        var path = Path.Combine(Path.GetTempPath(), $"shoutech-s3-{Guid.NewGuid():N}.sqlite3");
        TstMig.ApplySqliteMigrations(path);
        return ($"Data Source={path};", () =>
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        });
    }

    [Fact]
    public async Task PosActivity_BeforeAfterHistory_FilteredAndPermissionGated()
    {
        var (cs, cleanup) = MigratedDb();
        try
        {
            var repo = new PosRepository("SQLite", cs);
            var writer = new PosService(repo, _ => true);
            await writer.RecordActivityAsync(Company, new PosActivityEvent
            {
                SessionId = "ses-1", SessionNo = "SES-1", TerminalCode = "T1",
                UserId = "cashier1", EventType = PosActivityTypes.PriceChange,
                CartKey = "cart-1", ItemCode = "A1", ItemName = "Tea",
                BeforeValue = "10", AfterValue = "8",
                TotalBefore = 20m, TotalAfter = 16m,
                AtUtc = "2026-12-30T08:00:00.000Z"
            });
            await writer.RecordActivityAsync(Company, new PosActivityEvent
            {
                SessionId = "ses-1", TerminalCode = "T1", UserId = "cashier1",
                EventType = PosActivityTypes.LineVoid, CartKey = "cart-1",
                ItemCode = "B2", ItemName = "Sugar",
                BeforeValue = "2 x 5 (pcs)", TotalBefore = 16m, TotalAfter = 6m,
                AtUtc = "2026-12-30T08:01:00.000Z"
            });
            await writer.RecordActivityAsync(Company, new PosActivityEvent
            {
                SessionId = "ses-2", TerminalCode = "T2", UserId = "cashier2",
                EventType = PosActivityTypes.SalePosted, DocNo = "POS-9",
                TotalBefore = 6m, TotalAfter = 0m,
                AtUtc = "2026-12-30T09:00:00.000Z"
            });

            var all = await writer.ListActivityAsync(Company);
            Assert.Equal(3, all.Count);
            Assert.Equal(PosActivityTypes.SalePosted, all[0].EventType); // newest first

            var session = await writer.ListActivityAsync(Company, sessionId: "ses-1");
            Assert.Equal(2, session.Count);
            var price = Assert.Single(session, e => e.EventType == PosActivityTypes.PriceChange);
            Assert.Equal("10", price.BeforeValue);
            Assert.Equal("8", price.AfterValue);
            Assert.Equal(20m, price.TotalBefore);
            Assert.Equal(16m, price.TotalAfter);

            var byUserType = await writer.ListActivityAsync(Company,
                userId: "cashier1", eventType: PosActivityTypes.LineVoid);
            Assert.Single(byUserType);
            var period = await writer.ListActivityAsync(Company,
                fromUtc: "2026-12-30T08:30:00.000Z", toUtc: "2026-12-30T23:59:59.999Z");
            Assert.Single(period);

            // History reads are manager work at the service entry.
            var denied = new PosService(repo, _ => false);
            await Assert.ThrowsAnyAsync<Exception>(() => denied.ListActivityAsync(Company));
            // Unknown event kinds and anonymous rows never enter.
            await Assert.ThrowsAnyAsync<Exception>(() => writer.RecordActivityAsync(Company,
                new PosActivityEvent { UserId = "x", EventType = "Nope" }));
            await Assert.ThrowsAnyAsync<Exception>(() => writer.RecordActivityAsync(Company,
                new PosActivityEvent { UserId = "", EventType = PosActivityTypes.LineVoid }));
        }
        finally { cleanup(); }
    }

    [Fact]
    public async Task Installments_ServicePermissionContext_ManageWritesViewReads()
    {
        var (cs, cleanup) = MigratedDb();
        try
        {
            var repo = new DefinitionRepository("SQLite", cs);
            var noPerm = new DefinitionService(repo, _ => false);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noPerm.ListInstallmentsAsync(Company));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noPerm.CreateInstallmentAsync(Company, new InstallmentPlan
                {
                    PartyCode = "501", TotalAmount = 100m, InstallmentCount = 2,
                    StartDate = new DateOnly(2026, 3, 1)
                }, "tester"));

            var viewOnly = new DefinitionService(repo,
                code => code == DefinitionService.InstallmentViewPermission);
            Assert.Empty(await viewOnly.ListInstallmentsAsync(Company));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                viewOnly.DeleteInstallmentAsync(Company, "x", "tester"));

            // Fail-closed (2026-12-31): no session predicate at all
            // refuses every installment door, alerts/source/search
            // included — a forgotten context is not authority.
            var noContext = new DefinitionService(repo);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noContext.ListInstallmentsAsync(Company));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noContext.ListInstallmentDueAlertsAsync(Company, new DateOnly(2026, 3, 1)));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noContext.GetInstallmentSourceAsync(Company, "SALES", 1));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noContext.SearchInstallmentPartiesAsync(Company, "Customer", "x"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                noPerm.ListInstallmentDueAlertsAsync(Company, new DateOnly(2026, 3, 1)));
        }
        finally { cleanup(); }
    }

    [Fact]
    public async Task Installments_AdvancedVoucherExcess_RejectedWhole_ExactCapacityReflects()
    {
        var (cs, cleanup) = MigratedDb();
        try
        {
            await using var connection = new SqliteConnection(cs);
            await connection.OpenAsync();
            await using (var seed = connection.CreateCommand())
            {
                seed.CommandText = """
                    INSERT INTO installments
                        (id, company_id, party_code, total_amount, down_payment,
                         installment_count, start_date, status, mode,
                         source_doc_table, source_doc_kind, source_doc_id,
                         down_payment_covered, currency_code)
                    VALUES ('plan-1', $company, '501', 1000, 0, 2, '2026-03-01',
                            'Active', 'Advanced', 'SALES', 'SAL', 7001, 1, 'KWD');
                    INSERT INTO installment_schedule
                        (id, company_id, installment_id, seq, due_date, amount, paid_amount, status)
                    VALUES ('row-1', $company, 'plan-1', 1, '2026-03-01', 500, 200, 'Partial'),
                           ('row-2', $company, 'plan-1', 2, '2026-04-01', 500, 0, 'Due');
                    INSERT INTO installment_collections
                        (id, company_id, installment_id, schedule_id, amount, paid_date,
                         cash_account_code, currency_code, status, created_by,
                         collection_kind, allocation_target, released_amount)
                    VALUES ('col-0', $company, 'plan-1', 'row-1', 200, '2026-03-01',
                            '', 'KWD', 'Posted', 'tester', 'AdvancedVoucher', 'Schedule', 0);
                    """;
                seed.Parameters.AddWithValue("$company", Company);
                await seed.ExecuteNonQueryAsync();
            }

            // Remaining obligation = 300 + 500 = 800. An advanced
            // voucher of 800.01 is rejected whole, before any write.
            await using (var tx = await connection.BeginTransactionAsync())
            {
                var ex = Assert.Throws<InvalidOperationException>(() =>
                    PartyLedger.ReflectInstallmentAllocation(
                        connection, tx, "SQLite", Company, "alloc-excess",
                        "SALES", 7001, 800.01m, null, null, "RCV", "RCV-1",
                        new DateOnly(2026, 3, 2), "KWD", 1m, "tester",
                        "AdvancedVoucher", "row-1"));
                Assert.Contains("exceeds", ex.Message);
                await tx.RollbackAsync();
            }
            await using (var check = connection.CreateCommand())
            {
                check.CommandText = "SELECT COUNT(*) FROM installment_collections WHERE company_id = $company";
                check.Parameters.AddWithValue("$company", Company);
                Assert.Equal(1L, Convert.ToInt64(await check.ExecuteScalarAsync())); // only the prior 200
            }

            // Exactly the remaining obligation reflects fully:
            // row-1 completes (300), row-2 completes (500).
            await using (var tx = await connection.BeginTransactionAsync())
            {
                var reflected = PartyLedger.ReflectInstallmentAllocation(
                    connection, tx, "SQLite", Company, "alloc-exact",
                    "SALES", 7001, 800m, null, null, "RCV", "RCV-2",
                    new DateOnly(2026, 3, 2), "KWD", 1m, "tester",
                    "AdvancedVoucher", "row-1");
                Assert.Equal(800m, reflected);
                await tx.CommitAsync();
            }
            await using (var check = connection.CreateCommand())
            {
                check.CommandText =
                    "SELECT COALESCE(SUM(paid_amount),0) FROM installment_schedule WHERE company_id = $company";
                check.Parameters.AddWithValue("$company", Company);
                Assert.Equal(1000m, Convert.ToDecimal(await check.ExecuteScalarAsync()));
            }
        }
        finally { cleanup(); }
    }

    [Fact]
    public async Task Installments_AdvancedVoucher_NoPlanOrWrongRow_Rejected_DatedFxStored()
    {
        var (cs, cleanup) = MigratedDb();
        try
        {
            await using var connection = new SqliteConnection(cs);
            await connection.OpenAsync();
            await using (var seed = connection.CreateCommand())
            {
                seed.CommandText = """
                    INSERT INTO installments
                        (id, company_id, party_code, total_amount, down_payment,
                         installment_count, start_date, status, mode,
                         source_doc_table, source_doc_kind, source_doc_id,
                         down_payment_covered, currency_code)
                    VALUES ('plan-fx', $company, '501', 1000, 0, 1, '2026-03-01',
                            'Active', 'Advanced', 'SALES', 'SAL', 7002, 1, 'USD');
                    INSERT INTO installment_schedule
                        (id, company_id, installment_id, seq, due_date, amount, paid_amount, status)
                    VALUES ('row-fx', $company, 'plan-fx', 1, '2026-03-01', 1000, 0, 'Due');
                    INSERT INTO currency_rates (id, company_id, currency_code, rate_date, rate)
                    VALUES ('rate-1', $company, 'USD', '2026-02-01', 0.30),
                           ('rate-2', $company, 'USD', '2026-04-01', 0.99);
                    """;
                seed.Parameters.AddWithValue("$company", Company);
                await seed.ExecuteNonQueryAsync();
            }

            // No active plan for the invoice: an advanced voucher
            // must reject, never post unreflected.
            await using (var tx = await connection.BeginTransactionAsync())
            {
                Assert.Throws<InvalidOperationException>(() =>
                    PartyLedger.ReflectInstallmentAllocation(
                        connection, tx, "SQLite", Company, "alloc-noplan",
                        "SALES", 7999, 100m, null, null, "RCV", "RCV-9",
                        new DateOnly(2026, 3, 2), "USD", 0m, "tester",
                        "AdvancedVoucher", "row-fx"));
                await tx.RollbackAsync();
            }
            // A schedule row that is not in the plan rejects too.
            await using (var tx = await connection.BeginTransactionAsync())
            {
                Assert.Throws<InvalidOperationException>(() =>
                    PartyLedger.ReflectInstallmentAllocation(
                        connection, tx, "SQLite", Company, "alloc-wrongrow",
                        "SALES", 7002, 100m, null, null, "RCV", "RCV-10",
                        new DateOnly(2026, 3, 2), "USD", 0m, "tester",
                        "AdvancedVoucher", "row-other"));
                await tx.RollbackAsync();
            }
            // No document rate: the strict dated master rate on or
            // before the paid date (0.30), never the future 0.99
            // and never a silent 1.
            await using (var tx = await connection.BeginTransactionAsync())
            {
                var reflected = PartyLedger.ReflectInstallmentAllocation(
                    connection, tx, "SQLite", Company, "alloc-fx",
                    "SALES", 7002, 400m, null, null, "RCV", "RCV-11",
                    new DateOnly(2026, 3, 2), "USD", 0m, "tester",
                    "AdvancedVoucher", "row-fx");
                Assert.Equal(400m, reflected);
                await tx.CommitAsync();
            }
            await using (var check = connection.CreateCommand())
            {
                check.CommandText =
                    "SELECT exchange_rate FROM installment_collections WHERE company_id = $company AND payment_allocation_id = 'alloc-fx'";
                check.Parameters.AddWithValue("$company", Company);
                Assert.Equal(0.30m, Convert.ToDecimal(await check.ExecuteScalarAsync()));
            }
        }
        finally { cleanup(); }
    }

    [Fact]
    public void SourceGuards_ResetLeak_UnitShortcut_UnsignedSender_PlanGuard()
    {
        var root = RepoRoot();
        var posWin = File.ReadAllText(Path.Combine(root, "app/Views/PosWin.cs"));
        // One shared reset for posted and cleared sales, clearing
        // customer/rep/payment/balances (the after-sale leak).
        Assert.Contains("private void ResetSaleState()", posWin);
        Assert.Equal(2, CountOccurrences(posWin, "ResetSaleState();"));
        Assert.Contains("_partyId = null", posWin);
        Assert.Contains("_selectedPaymentMethod = _paymentMethods", posWin);
        // //number unit command (second slash consumed).
        Assert.Contains("\"//number\" selects the unit", posWin);
        // Activity audit wired at the sensitive doors.
        foreach (var kind in new[] { "LineVoid", "PriceChange", "QuantityChange", "UnitChange", "SaleCleared", "SalePosted" })
            Assert.Contains($"PosActivityTypes.{kind}", posWin);

        var sync = File.ReadAllText(Path.Combine(root, "app/SvcApp/PosSync.cs"));
        Assert.Contains("refusing to send unsigned", sync);
        Assert.DoesNotContain("deliveries then go unsigned", sync);

        var invRepo = File.ReadAllText(Path.Combine(root, "app/SvcApp/InvRepo.cs"));
        Assert.Contains("GuardAdvancedInstallmentPlan(", invRepo);
        // Completed advanced plans block source reversal too.
        Assert.Contains("status <> 'Cancelled'", invRepo);
        Assert.True(CountOccurrences(invRepo, "GuardAdvancedInstallmentPlan(") >= 3);
    }

    private static int CountOccurrences(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Repo root not found.");
    }
}
