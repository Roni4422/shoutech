// AudHarness — audit hash chain (175).
//   A: fresh migration + rerun no-op + schema/permission objects.
//   B: populated pre-175 upgrade (legacy rows survive, chain starts).
//   C: chained writes via AuditTx + DocEvents, verify both streams.
//   D: tamper detection: edit, middle delete, tail truncate, fork,
//      unchained row after chain start; rollback leaves no trace.
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Infrastructure;

var root = Path.Combine(Path.GetTempPath(), "aud-harness-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var dbPath = Path.Combine(root, "aud.db");
var cs = $"Data Source={dbPath};";
var pass = 0; var fail = 0;
void Check(string name, bool condition, string detail = "")
{
    Console.WriteLine($"{(condition ? "PASS" : "FAIL")} - {name}{(condition || detail.Length == 0 ? "" : " | " + detail)}");
    if (condition) pass++; else fail++;
}
void Exec(string sql)
{
    using var c = new SqliteConnection(cs); c.Open();
    using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery();
}
long Scalar(string sql)
{
    using var c = new SqliteConnection(cs); c.Open();
    using var cmd = c.CreateCommand(); cmd.CommandText = sql;
    var v = cmd.ExecuteScalar();
    return v is null or DBNull ? 0 : Convert.ToInt64(v, CultureInfo.InvariantCulture);
}
AuditChainResult Verify(string stream)
{
    using var c = new SqliteConnection(cs); c.Open();
    return AuditChain.Verify(c, "SQLite", stream);
}

var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A0 fresh schema migrates through 175", migration.Success, migration.Message);
var again = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("A1 rerun applies nothing", again.Success && again.AppliedCount == 0,
    $"{again.AppliedCount} {again.Message}");
Check("A2 head seeded for both streams",
    Scalar("SELECT COUNT(*) FROM audit_chain_head WHERE last_seq = 0") == 2);
Check("A3 verify permission seeded sensitive",
    Scalar("SELECT COUNT(*) FROM permissions WHERE permission_code='AUDIT.CHAIN.VERIFY' AND is_sensitive=1") == 1);

// B: simulate a populated pre-175 database, then upgrade in place.
Exec("""
    DROP INDEX ux_security_audit_chain_seq; DROP INDEX ux_security_audit_prev_hash;
    DROP INDEX ux_security_audit_row_hash; DROP INDEX ux_sau_doc_events_chain_seq;
    DROP INDEX ux_sau_doc_events_prev_hash; DROP INDEX ux_sau_doc_events_row_hash;
    ALTER TABLE security_audit_log DROP COLUMN chain_seq;
    ALTER TABLE security_audit_log DROP COLUMN prev_hash;
    ALTER TABLE security_audit_log DROP COLUMN row_hash;
    ALTER TABLE sau_document_events DROP COLUMN chain_seq;
    ALTER TABLE sau_document_events DROP COLUMN prev_hash;
    ALTER TABLE sau_document_events DROP COLUMN row_hash;
    DROP TABLE audit_chain_head;
    DELETE FROM schema_migrations WHERE migration_id = '175_audit_hash_chain.sql';
    INSERT INTO companies(company_id, company_code, company_name_ar, company_name_en)
    VALUES ('aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', 'LEG', 'Legacy', 'Legacy');
    INSERT INTO roles(company_id, role_code, role_name)
    VALUES ('aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa', 'ROLE_ADMINISTRATOR', 'Administrator');
    DELETE FROM permissions WHERE permission_code = 'AUDIT.CHAIN.VERIFY';
    INSERT INTO security_audit_log(company_id, user_id, username, event_type, details, occurred_at)
    VALUES (NULL, NULL, 'legacy-admin', 'LOGIN_SUCCESS', 'before chain', '2026-01-01 08:00:00');
    INSERT INTO sau_document_events(event_id, company_id, doc_side, doc_kind, doc_id, doc_no, event_type, actor, details, created_at)
    VALUES ('11111111-1111-4111-8111-111111111111', 'LEG', 'SALES', 'SAL', 7, 'S-7', 'Posted', 'legacy-admin', NULL, '2026-01-01 08:05:00');
    """);
var upgrade = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("B0 populated pre-175 upgrade applies 175 only",
    upgrade.Success && upgrade.AppliedCount == 1, $"{upgrade.AppliedCount} {upgrade.Message}");
Check("B1 legacy rows preserved unchained",
    Scalar("SELECT COUNT(*) FROM security_audit_log WHERE chain_seq IS NULL") == 1
    && Scalar("SELECT COUNT(*) FROM sau_document_events WHERE chain_seq IS NULL") == 1);
var rerun = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
Check("B2 upgrade rerun is a no-op", rerun.Success && rerun.AppliedCount == 0);
Check("B3 upgrade grants verify to existing administrator role",
    Scalar("SELECT COUNT(*) FROM role_permissions rp JOIN roles r ON r.role_id=rp.role_id JOIN permissions p ON p.permission_id=rp.permission_id WHERE r.role_code='ROLE_ADMINISTRATOR' AND p.permission_code='AUDIT.CHAIN.VERIFY'") == 1);

// C: real writers.
async Task WriteSec(string actor, string evt, string details)
{
    using var c = new SqliteConnection(cs); c.Open();
    using var tx = c.BeginTransaction();
    await AuditTx.WriteAsync(c, tx, "SQLite", null, actor, evt, details);
    tx.Commit();
}
await WriteSec("admin", "PERIOD_REOPEN", "period=2026-11");
await WriteSec("admin", "BACKUP_RESTORE_DRILL", "ok");
await WriteSec("auditor", "AUDIT_CHAIN_VERIFIED", "manual");
using (var c = new SqliteConnection(cs))
{
    c.Open();
    using var tx = c.BeginTransaction();
    DocEvents.Write(c, tx, "SQLite", "LEG", "SALES", "SAL", 8, "S-8", "Posted", "admin", "total=10");
    DocEvents.Write(c, tx, "SQLite", "LEG", "SALES", "SAL", 8, "S-8", "Allocated", "admin", null);
    tx.Commit();
}
var sec = Verify(AuditChain.StreamSecurity);
Check("C0 SEC chain verifies (3 chained, 1 legacy)",
    sec.Ok && sec.ChainedRows == 3 && sec.LegacyRows == 1 && sec.HeadSeq == 3, sec.Reason ?? "");
var doc = Verify(AuditChain.StreamDocument);
Check("C1 DOC chain verifies (2 chained, 1 legacy)",
    doc.Ok && doc.ChainedRows == 2 && doc.LegacyRows == 1 && doc.HeadSeq == 2, doc.Reason ?? "");
Check("C2 genesis link + linkage stored",
    Scalar($"SELECT COUNT(*) FROM security_audit_log WHERE chain_seq=1 AND prev_hash='{AuditChain.Genesis}'") == 1
    && Scalar("SELECT COUNT(*) FROM security_audit_log a JOIN security_audit_log b ON b.chain_seq=a.chain_seq+1 WHERE b.prev_hash=a.row_hash") == 2);

// D: tamper cases, each restored exactly afterwards.
Exec("CREATE TABLE bak_sec_harness AS SELECT * FROM security_audit_log");
Exec("UPDATE security_audit_log SET details='forged' WHERE chain_seq=2");
var edited = Verify(AuditChain.StreamSecurity);
Check("D0 edited row detected at its seq", !edited.Ok && edited.FirstBrokenSeq == 2, edited.Reason ?? "");
Exec("DELETE FROM security_audit_log; INSERT INTO security_audit_log SELECT * FROM bak_sec_harness");
Check("D1 restore verifies again", Verify(AuditChain.StreamSecurity).Ok);

Exec("DELETE FROM security_audit_log WHERE chain_seq=2");
var deleted = Verify(AuditChain.StreamSecurity);
Check("D2 middle deletion detected", !deleted.Ok, deleted.Reason ?? "");
Exec("DELETE FROM security_audit_log; INSERT INTO security_audit_log SELECT * FROM bak_sec_harness");

Exec("DELETE FROM security_audit_log WHERE chain_seq=3");
var truncated = Verify(AuditChain.StreamSecurity);
Check("D3 tail truncation detected via head", !truncated.Ok, truncated.Reason ?? "");
Exec("DELETE FROM security_audit_log; INSERT INTO security_audit_log SELECT * FROM bak_sec_harness");

var forkRefused = false;
try
{
    Exec("INSERT INTO security_audit_log(username,event_type,occurred_at,chain_seq,prev_hash,row_hash) " +
         $"VALUES ('mallory','LOGIN_SUCCESS','2026-12-11 00:00:00.000000',99,'{AuditChain.Genesis}','aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa')");
}
catch (SqliteException) { forkRefused = true; }
Check("D4 forked insert refused by unique prev_hash", forkRefused);

Exec("INSERT INTO security_audit_log(username,event_type,details,occurred_at) " +
     "VALUES ('mallory','LOGIN_SUCCESS','unchained','2999-01-01 00:00:00')");
var late = Verify(AuditChain.StreamSecurity);
Check("D5 unchained row after chain start detected", !late.Ok, late.Reason ?? "");
Exec("DELETE FROM security_audit_log WHERE username='mallory'");
Check("D6 cleanup verifies again", Verify(AuditChain.StreamSecurity).Ok);

// Rollback: audit row + head advance roll back with the business tx.
using (var c = new SqliteConnection(cs))
{
    c.Open();
    using var tx = c.BeginTransaction();
    await AuditTx.WriteAsync(c, tx, "SQLite", null, "admin", "PERIOD_REOPEN", "rolled back");
    tx.Rollback();
}
var afterRollback = Verify(AuditChain.StreamSecurity);
Check("D7 rolled-back audit leaves chain untouched",
    afterRollback.Ok && afterRollback.ChainedRows == 3, afterRollback.Reason ?? "");

Console.WriteLine($"== {pass} passed, {fail} failed");
return fail == 0 ? 0 : 1;
