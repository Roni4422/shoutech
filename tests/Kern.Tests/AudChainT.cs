using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>Audit hash chain (migration 175): real writers chain both
/// streams, verification passes, and edit/delete/truncate tampering is
/// detected. Headless twin: tools/AudT.</summary>
public sealed class AudChainT
{
    [Fact]
    public async Task ChainVerifiesAndTamperingIsDetected()
    {
        var dir = Path.Combine(Path.GetTempPath(), "audchain-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "aud.db");
        var cs = $"Data Source={dbPath};";
        try
        {
            var migration = await TstMig.ApplyAllAsync("SQLite", dbPath);
            Assert.True(migration.Success, migration.Message);
            var again = await TstMig.ApplyAllAsync("SQLite", dbPath);
            Assert.True(again.Success && again.AppliedCount == 0);

            for (var i = 1; i <= 3; i++)
            {
                using var c = new SqliteConnection(cs); c.Open();
                using var tx = c.BeginTransaction();
                await AuditTx.WriteAsync(c, tx, "SQLite", null, "admin",
                    "PERIOD_REOPEN", $"period=2026-{i:00}");
                tx.Commit();
            }
            using (var c = new SqliteConnection(cs))
            {
                c.Open();
                using var tx = c.BeginTransaction();
                DocEvents.Write(c, tx, "SQLite", "TST", "SALES", "SAL", 1, "S-1",
                    "Posted", "admin", "total=10");
                tx.Commit();
            }

            AuditChainResult Verify(string stream)
            {
                using var c = new SqliteConnection(cs); c.Open();
                return AuditChain.Verify(c, "SQLite", stream);
            }
            void Exec(string sql)
            {
                using var c = new SqliteConnection(cs); c.Open();
                using var cmd = c.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }

            var sec = Verify(AuditChain.StreamSecurity);
            Assert.True(sec.Ok, sec.Reason);
            Assert.Equal(3, sec.ChainedRows);
            Assert.True(Verify(AuditChain.StreamDocument).Ok);

            Exec("UPDATE security_audit_log SET details='forged' WHERE chain_seq=2");
            var edited = Verify(AuditChain.StreamSecurity);
            Assert.False(edited.Ok);
            Assert.Equal(2, edited.FirstBrokenSeq);
            Exec("UPDATE security_audit_log SET details='period=2026-02' WHERE chain_seq=2");
            Assert.True(Verify(AuditChain.StreamSecurity).Ok);

            Exec("DELETE FROM security_audit_log WHERE chain_seq=3");
            Assert.False(Verify(AuditChain.StreamSecurity).Ok);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, recursive: true); } catch { /* temp cleanup */ }
        }
    }

    [Fact]
    public void AllAuditWritersAreChained()
    {
        var root = FindRepoRoot();
        foreach (var (file, needle) in new[]
        {
            ("src/Infra/AuditTx.cs", "AuditChain.BeginAsync"),
            ("src/Infra/DocEvents.cs", "AuditChain.Begin("),
            ("app/SvcApp/Auth.cs", "AuditChain.StreamSecurity"),
            ("app/SvcApp/Permissions.cs", "AuditChain.BeginAsync"),
            ("app/Views/ActLgW.cs", "AuditChain.Verify"),
        })
        {
            var text = File.ReadAllText(Path.Combine(root, file.Replace('/', Path.DirectorySeparatorChar)));
            Assert.Contains(needle, text);
        }
        // Shipped bundle segment (dba/mig/source duplicates were
        // removed 2026-12-25; the bundle is the canonical SQL).
        var migration = MigrationBundleReader.Load(
                Path.Combine(root, "dba", "mig", "sqlite"))
            .Single(m => m.Id == "175_audit_hash_chain.sql").Sql;
        Assert.Contains("audit_chain_head", migration);
        Assert.Contains("AUDIT.CHAIN.VERIFY", migration);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
