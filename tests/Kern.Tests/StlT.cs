using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests
{
    /// <summary>
    /// Inventory settlement — تسوية جردية (owner definition
    /// 2026-12-18): difference = program count − actual count.
    /// Positive difference (program &gt; actual) issues ONLY a stock
    /// exit invoice; negative (program &lt; actual) ONLY a stock
    /// entry invoice; mixed issues both; zero issues none. Save is
    /// atomic (both invoices + settlement record, rollback all),
    /// stock entry/exit carry NO journal voucher, reversal is a
    /// compensating settlement, service materials never enter, and
    /// the counting unit converts by its equivalent.
    /// </summary>
    public class InventorySettlementTests
    {
        private const string Company = "TEST-SETTLE";

        private static StlSvc.Line LineA(decimal program, decimal actual)
            => new(1, "MAT-A", "Material A", "kg", 1m, program, actual, 8m);

        private static StlSvc.Line LineB(decimal program, decimal actual)
            => new(2, "MAT-B", "Material B", "kg", 1m, program, actual, 4m);

        private static StlSvc.Request Request(params StlSvc.Line[] lines)
            => new(1, "Main warehouse", new DateTime(2026, 1, 5),
                new DateTime(2026, 1, 1), new DateTime(2026, 1, 5),
                string.Empty, "Physical count settlement", lines);

        [Fact]
        public void Plan_PositiveDifferenceIsExit_NegativeIsEntry_ZeroIsNeither()
        {
            var (entry, exit) = StlSvc.Plan(new[]
            {
                LineA(10m, 7m),   // +3 shortage -> exit
                LineB(5m, 9m),    // -4 surplus  -> entry
                LineA(3m, 3m)     //  0          -> neither
            });
            Assert.Single(exit);
            Assert.Equal(3m, exit[0].Difference);
            Assert.Single(entry);
            Assert.Equal(-4m, entry[0].Difference);
        }

        [Fact]
        public void Save_PositiveDifference_IssuesExitInvoiceOnly()
        {
            using var ctx = CreateContext();
            var result = StlSvc.Save(Request(LineA(10m, 7m)));

            Assert.Null(result.EntryDocId);
            Assert.NotNull(result.ExitDocId);
            Assert.Equal(7m, ctx.Balance(1));
            Assert.Equal(1m, ctx.Scalar(
                "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind='EXT' AND status='Posted'"));
            Assert.Equal(0m, ctx.Scalar(
                "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind='ENT'"));
            Assert.Equal(3m, ctx.Scalar(
                "SELECT qty_out FROM material_stock_movements WHERE document_no='" +
                result.ExitDocNo + "'"));
            AssertNoJournal(ctx, result.ExitDocId!.Value);
        }

        [Fact]
        public void Save_NegativeDifference_IssuesEntryInvoiceOnly()
        {
            using var ctx = CreateContext();
            var result = StlSvc.Save(Request(LineB(5m, 9m)));

            Assert.NotNull(result.EntryDocId);
            Assert.Null(result.ExitDocId);
            Assert.Equal(9m, ctx.Balance(2));
            Assert.Equal(1m, ctx.Scalar(
                "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind='ENT' AND status='Posted'"));
            Assert.Equal(0m, ctx.Scalar(
                "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind='EXT'"));
            Assert.Equal(4m, ctx.Scalar(
                "SELECT qty_in FROM material_stock_movements WHERE document_no='" +
                result.EntryDocNo + "'"));
            AssertNoJournal(ctx, result.EntryDocId!.Value);
        }

        [Fact]
        public void Save_MixedDifferences_IssuesBothInvoicesAtomically()
        {
            using var ctx = CreateContext();
            var result = StlSvc.Save(Request(LineA(10m, 7m), LineB(5m, 9m)));

            Assert.NotNull(result.EntryDocId);
            Assert.NotNull(result.ExitDocId);
            Assert.Equal(7m, ctx.Balance(1));
            Assert.Equal(9m, ctx.Balance(2));
            Assert.Equal(1m, ctx.Scalar(
                "SELECT COUNT(*) FROM inventory_settlements WHERE settlement_no='" +
                result.SettlementNo + "' AND entry_doc_id IS NOT NULL AND exit_doc_id IS NOT NULL"));
            Assert.Equal(2m, ctx.Scalar(
                "SELECT COUNT(*) FROM inventory_settlement_lines"));
            Assert.Equal(1m, ctx.Scalar(
                "SELECT COUNT(*) FROM inventory_settlement_events WHERE event_type='Created'"));
            AssertNoJournal(ctx, result.EntryDocId!.Value);
            AssertNoJournal(ctx, result.ExitDocId!.Value);
        }

        [Fact]
        public void Save_ZeroDifferences_IssuesNoInvoiceButRecordsSettlement()
        {
            using var ctx = CreateContext();
            var result = StlSvc.Save(Request(LineA(10m, 10m), LineB(5m, 5m)));

            Assert.Null(result.EntryDocId);
            Assert.Null(result.ExitDocId);
            Assert.Equal(10m, ctx.Balance(1));
            Assert.Equal(5m, ctx.Balance(2));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM purchase_documents"));
            Assert.Equal(1m, ctx.Scalar("SELECT COUNT(*) FROM inventory_settlements"));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM material_stock_movements"));
        }

        [Fact]
        public void Save_ExitExceedingLiveStock_RollsBackEntryInvoiceAndSettlement()
        {
            using var ctx = CreateContext();
            // Entry line (B surplus) posts first inside the
            // transaction; the exit line then demands 50 of A while
            // live stock is 10, so EVERYTHING must roll back.
            Assert.ThrowsAny<Exception>(() =>
                StlSvc.Save(Request(LineB(5m, 9m), LineA(60m, 10m))));

            Assert.Equal(10m, ctx.Balance(1));
            Assert.Equal(5m, ctx.Balance(2));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM purchase_documents"));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM inventory_settlements"));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM inventory_settlement_lines"));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM material_stock_movements"));
        }

        [Fact]
        public void Reverse_CreatesCompensatingSettlementAndRestoresStock()
        {
            using var ctx = CreateContext();
            var saved = StlSvc.Save(Request(LineA(10m, 7m), LineB(5m, 9m)));
            Assert.Equal(7m, ctx.Balance(1));
            Assert.Equal(9m, ctx.Balance(2));

            var reversal = StlSvc.Reverse(saved.SettlementId, "Count was wrong");

            // Entry/exit swap: A comes back in, B goes back out.
            Assert.NotNull(reversal.EntryDocId);
            Assert.NotNull(reversal.ExitDocId);
            Assert.Equal(10m, ctx.Balance(1));
            Assert.Equal(5m, ctx.Balance(2));
            Assert.Equal(1m, ctx.Scalar(
                "SELECT COUNT(*) FROM inventory_settlements WHERE settlement_id='" +
                saved.SettlementId + "' AND status='Reversed' AND reversed_by_id='" +
                reversal.SettlementId + "'"));
            Assert.Equal(1m, ctx.Scalar(
                "SELECT COUNT(*) FROM inventory_settlements WHERE settlement_id='" +
                reversal.SettlementId + "' AND reversal_of_id='" + saved.SettlementId + "'"));
            // Original invoices are kept, never edited or deleted.
            Assert.Equal(2m, ctx.Scalar(
                "SELECT COUNT(*) FROM purchase_documents WHERE doc_id IN (" +
                saved.EntryDocId + "," + saved.ExitDocId + ") AND status='Posted'"));
            Assert.ThrowsAny<Exception>(() =>
                StlSvc.Reverse(saved.SettlementId, "Again"));
        }

        [Fact]
        public void Save_ServiceMaterial_NeverEntersSettlementLines()
        {
            using var ctx = CreateContext();
            var service = new StlSvc.Line(3, "SVC-1", "Service", "kg", 1m, 0m, 5m, 1m);
            Assert.ThrowsAny<Exception>(() => StlSvc.Save(Request(service)));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM purchase_documents"));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM inventory_settlements"));
        }

        [Fact]
        public void Save_CountingUnit_ConvertsByEquivalent()
        {
            using var ctx = CreateContext();
            // Counted in g250 (equivalent 0.25 of 1 kg): program
            // 40 x g250 = 10 kg, actual 32 x g250 = 8 kg, difference
            // +8 x g250 exits exactly 2 kg of base stock.
            var line = new StlSvc.Line(1, "MAT-A", "Material A", "g250",
                0.25m, 40m, 32m, 8m);
            var result = StlSvc.Save(Request(line));

            Assert.NotNull(result.ExitDocId);
            Assert.Equal(8m, ctx.Balance(1));
            Assert.Equal(2m, ctx.Scalar(
                "SELECT qty_out FROM material_stock_movements WHERE document_no='" +
                result.ExitDocNo + "'"));
        }

        [Fact]
        public void Save_WithoutPermission_IsRefusedInServiceLayer()
        {
            using var ctx = CreateContext();
            Assert.ThrowsAny<Exception>(() => StlSvc.Save(
                Request(LineA(10m, 7m)), hasPermission: _ => false));
            Assert.Equal(10m, ctx.Balance(1));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM inventory_settlements"));
        }

        private static void AssertNoJournal(Context ctx, long docId)
        {
            // Stock entry/exit are inventory-only: no journal voucher
            // number on the document and no journal entry at all.
            Assert.Equal(1m, ctx.Scalar(
                "SELECT COUNT(*) FROM purchase_documents WHERE doc_id=" + docId +
                " AND COALESCE(journal_doc_no,'')=''"));
            Assert.Equal(0m, ctx.Scalar("SELECT COUNT(*) FROM journal_entries"));
        }

        private sealed class Context : IDisposable
        {
            private readonly string _path;
            private readonly FieldInfo _settingsField;
            private readonly object? _oldSettings;
            private readonly string? _oldCompany;

            public Context(string path, FieldInfo settingsField,
                object? oldSettings, string? oldCompany)
            {
                _path = path;
                _settingsField = settingsField;
                _oldSettings = oldSettings;
                _oldCompany = oldCompany;
            }

            public decimal Scalar(string sql)
            {
                using var connection = new SqliteConnection($"Data Source={_path}");
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                return Convert.ToDecimal(cmd.ExecuteScalar(),
                    System.Globalization.CultureInfo.InvariantCulture);
            }

            public decimal Balance(long materialId) => Scalar(
                "SELECT available_qty FROM material_stock_balances " +
                $"WHERE warehouse_id=1 AND material_id={materialId}");

            public void Dispose()
            {
                _settingsField.SetValue(null, _oldSettings);
                AppState.CurrentCompanyCode = _oldCompany;
                SqliteConnection.ClearAllPools();
                if (File.Exists(_path)) File.Delete(_path);
            }
        }

        private static Context CreateContext()
        {
            var path = Path.Combine(Path.GetTempPath(),
                $"shoutech-settle-{Guid.NewGuid():N}.sqlite3");
            var settingsField = typeof(AppCfgSvc).GetField("_settings",
                BindingFlags.NonPublic | BindingFlags.Static)!;
            var oldSettings = settingsField.GetValue(null);
            var oldCompany = AppState.CurrentCompanyCode;
            try
            {
                settingsField.SetValue(null, new AppSetng
                {
                    Database = new DatabaseSettings { DefaultProvider = "Sqlite" },
                    ConnectionStrings = new Dictionary<string, ConnectionStringSettings>
                    {
                        ["Default"] = new()
                        {
                            Provider = "Sqlite",
                            ConnectionString = $"Data Source={path};"
                        }
                    }
                });
                AppState.CurrentCompanyCode = Company;
                TstMig.ApplySqliteMigrations(path);
                typeof(StkPost).Assembly
                    .GetType("ShouTech.App.Services.MatRepo")!
                    .GetMethod("EnsureSchema", BindingFlags.Public | BindingFlags.Static)!
                    .Invoke(null, null);

                using var connection = new SqliteConnection($"Data Source={path}");
                connection.Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = """
                    INSERT INTO warehouses
                      (warehouse_id, company_id, warehouse_code, warehouse_name_ar, is_active, is_deleted)
                    VALUES (1, 'TEST-SETTLE', 1, 'Main warehouse', 1, 0);
                    INSERT INTO materials
                      (material_id, company_id, code, name, is_stocked, is_service, allow_negative,
                       unit1, unit1_factor, unit2, unit2_factor, units_json)
                    VALUES
                      (1, 'TEST-SETTLE', 'MAT-A', 'Material A', 1, 0, 0, 'kg', 1, 'g250', 0.25,
                       '[{"UnitName":"kg","Factor":1},{"UnitName":"g250","Factor":0.25}]'),
                      (2, 'TEST-SETTLE', 'MAT-B', 'Material B', 1, 0, 0, 'kg', 1, NULL, NULL, '[]'),
                      (3, 'TEST-SETTLE', 'SVC-1', 'Service', 0, 1, 0, 'kg', 1, NULL, NULL, '[]');
                    INSERT INTO material_stock_balances
                      (company_id, warehouse_id, material_id, available_qty, reserved_qty,
                       average_cost, last_cost, is_deleted)
                    VALUES
                      ('TEST-SETTLE', 1, 1, 10, 0, 8, 8, 0),
                      ('TEST-SETTLE', 1, 2, 5, 0, 4, 4, 0);
                    """;
                cmd.ExecuteNonQuery();
                return new Context(path, settingsField, oldSettings, oldCompany);
            }
            catch
            {
                settingsField.SetValue(null, oldSettings);
                AppState.CurrentCompanyCode = oldCompany;
                throw;
            }
        }
    }
}
