using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Issue 41 — security, permissions, audit and backup. Source guards
/// for the internally-doable gaps closed in this stage (behavioral
/// coverage lives with the owning suites: RbacPermissionTests for the
/// permission-change audit row, RptDesT for CSV formula cells):
///   * LOGOUT / backup lifecycle / permission changes / access
///     denials are in the hash-chained security log, not only the
///     file log.
///   * The admin-only voucher monitor is refused at the service
///     boundary, not only hidden in the ribbon/window.
///   * Reading a permission matrix is privileged at the service.
///   * CSV/TXT export neutralizes spreadsheet formula cells.
///   * Workbook import refuses oversized/malformed files with a
///     localized message instead of hanging.
///   * The threat model separates external blockers (certificate,
///     EULA, obfuscator, servers, penetration test, MFA) and never
///     claims them done; the settled 4-character password minimum
///     is not raised.
/// </summary>
public sealed class Sec41T
{
    [Fact]
    public void AuditCompleteness_SessionBackupPermissionDenial()
    {
        var auth = Read("app", "SvcApp", "Auth.cs");
        foreach (var ev in new[]
                 {
                     "\"LOGOUT\"", "\"BACKUP_CREATED\"", "\"BACKUP_CREATE_FAILED\"",
                     "\"BACKUP_RESTORED\"", "\"BACKUP_RESTORE_FAILED\"",
                     "\"BACKUP_DENIED\"", "\"PERMISSION_CHANGED\"", "\"ACCESS_DENIED\""
                 })
            Assert.Contains(ev, auth, StringComparison.Ordinal);
        // Logout audits before the session is cleared.
        var logout = auth.IndexOf("public async Task LogoutAsync()", StringComparison.Ordinal);
        Assert.True(logout >= 0);
        var body = auth.Substring(logout, 1200);
        Assert.True(body.IndexOf("SecurityAuditLog.Logout", StringComparison.Ordinal)
                    < body.IndexOf("_currentUser = null", StringComparison.Ordinal));

        var backup = Read("app", "SvcApp", "Backup.cs");
        foreach (var ev in new[]
                 {
                     "SecurityAuditLog.BackupCreated", "SecurityAuditLog.BackupRestored",
                     "SecurityAuditLog.BackupCreateFailed",
                     "SecurityAuditLog.BackupRestoreFailed",
                     "SecurityAuditLog.BackupDenied"
                 })
            Assert.Contains(ev, backup, StringComparison.Ordinal);

        var perms = Read("app", "SvcApp", "Permissions.cs");
        Assert.Contains("SecurityAuditLog.PermissionChanged", perms, StringComparison.Ordinal);
        Assert.Contains("AuditPermissionChangeSqliteAsync", perms, StringComparison.Ordinal);
        Assert.Contains("AuditPermissionChangePostgresAsync", perms, StringComparison.Ordinal);
        Assert.Contains("EnsurePermissionViewer()", perms, StringComparison.Ordinal);
    }

    [Fact]
    public void VoucherMonitor_RefusedAtServiceBoundary()
    {
        var rpt = Read("app", "SvcApp", "Rpt.cs");
        var start = rpt.IndexOf("VoucherMonitorAsync(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        var body = rpt.Substring(start, 1600);
        Assert.Contains("if (!UsrSession.IsAdministrator)", body, StringComparison.Ordinal);
        Assert.Contains("SecurityAuditLog.AccessDenied", body, StringComparison.Ordinal);
        Assert.Contains("throw new UnauthorizedAccessException", body, StringComparison.Ordinal);
    }

    [Fact]
    public void ExportFormulaCells_AndImportLimits()
    {
        var xpt = Read("app", "SvcApp", "XptServ.cs");
        Assert.Contains("NeutralizeFormulaCell", xpt, StringComparison.Ordinal);
        Assert.Contains("RenderCsvBytes", xpt, StringComparison.Ordinal);

        var dtex = Read("app", "SvcApp", "DtExS.cs");
        foreach (var limit in new[]
                 {
                     "MaxWorkbookFileBytes", "MaxWorkbookEntryBytes",
                     "MaxWorkbookRows", "MaxWorkbookColumns",
                     "MaxWorkbookCellChars", "WorkbookTooLarge"
                 })
            Assert.Contains(limit, dtex, StringComparison.Ordinal);
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"ImportTooLarge\"", json, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ThreatModel_ExternalBlockersNotClaimedDone()
    {
        var doc = Read("docs", "SECURITY_THREAT_MODEL.md");
        foreach (var item in new[]
                 {
                     "Authenticode", "EULA", "obfuscator", "penetration test",
                     "MFA", "remote approval", "clean-device",
                     "not sale-ready", "4 characters"
                 })
            Assert.Contains(item, doc, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("penetration test passed", doc, StringComparison.OrdinalIgnoreCase);
    }

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}
