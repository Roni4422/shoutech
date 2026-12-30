using System;
using System.Data.Common;
using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;
using ShouTech.App.Configuration;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Database-backed user-preference store (owner decision
/// 2026-12-30: every user preference lives in a database, never
/// in a %LocalAppData% settings file).
///
/// Two database homes, by scope:
///  - System database (Database/system.db, SQLite): bootstrap
///    preferences needed before a company/user is chosen —
///    language/direction, theme, last company/user, and the
///    global per-Windows-user preference document. It is a
///    database beside the company databases, not a settings
///    file, so startup never depends on %local% JSON.
///  - Company database (user_preferences table, migration 218):
///    company+user scoped state — window geometry/size/state,
///    grid/report column layouts, named window values, report
///    options — so it travels with the company backup and is
///    restored on a clean device, isolated per user and per
///    company by construction (one database per company).
///
/// Secrets never belong here: passwords, keys and connection
/// details stay in their protected stores.
/// </summary>
public static class PrefDb
{
    public const string GlobalScope = "global";
    public const string CompanyScope = "company";

    private static readonly object Gate = new();

    /// <summary>Test seam: point the system database elsewhere.</summary>
    internal static string? SystemDbPathOverride { get; set; }

    // Owner 2026-12-30: only the company database and log.log
    // keep understandable names; the system preference database
    // is an opaque encrypted file (sys.stc), legacy system.db
    // moved once and never recreated.
    public static string SystemDbPath => SystemDbPathOverride
        ?? Path.Combine(AppPaths.Database, "sys.stc");

    /// <summary>Owner key for bootstrap/global preferences: the
    /// Windows user, so two Windows users on one machine keep
    /// separate language/theme/last-company choices.</summary>
    public static string GlobalOwner =>
        string.IsNullOrWhiteSpace(Environment.UserName)
            ? "default" : Environment.UserName.Trim().ToLowerInvariant();

    private const string CreateTableSql =
        "CREATE TABLE IF NOT EXISTS user_preferences (" +
        "scope TEXT NOT NULL, owner_key TEXT NOT NULL, " +
        "pref_key TEXT NOT NULL, value_json TEXT NOT NULL, " +
        "updated_utc TEXT NOT NULL, " +
        "PRIMARY KEY (scope, owner_key, pref_key))";

    // ---------------- system database ----------------

    private static SqliteConnection OpenSystem()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SystemDbPath)!);
        if (SystemDbPathOverride is null)
        {
            var legacy = Path.Combine(AppPaths.Database, "system.db");
            if (!File.Exists(SystemDbPath) && File.Exists(legacy))
            {
                SqliteConnection.ClearAllPools();
                File.Move(legacy, SystemDbPath);
            }
            else if (File.Exists(legacy))
                SecSt.DeleteLegacy(legacy);
            // Encrypted like a company database; key first so a
            // fresh file is created encrypted, plaintext legacy
            // rekeys with DbEnc's verified migration.
            DbEnc.EnsureEncrypted(SystemDbPath);
        }
        var connection = new SqliteConnection(
            DatabaseRuntime.NormalizeSqliteConnectionString(SystemDbPath));
        connection.Open();
        // Always ensure the table: the system database path can
        // change (test seam, relocated Database folder), and a
        // process-wide ready flag would skip creation in the new
        // file and lose every preference read/write.
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = CreateTableSql;
            cmd.ExecuteNonQuery();
        }
        return connection;
    }

    public static string? GetGlobal(string key) =>
        Get(GlobalScope, GlobalOwner, key, company: false);

    public static void SetGlobal(string key, string valueJson) =>
        Set(GlobalScope, GlobalOwner, key, valueJson, company: false);

    public static void DeleteGlobal(string key) =>
        Delete(GlobalScope, GlobalOwner, key, company: false);

    // ---------------- company database ----------------

    /// <summary>True when a company database connection is
    /// configured (a company has been selected).</summary>
    public static bool CompanyAvailable =>
        !string.IsNullOrWhiteSpace(DatabaseRuntime.GetConnectionString());

    public static string? GetCompany(string ownerKey, string key) =>
        Get(CompanyScope, ownerKey, key, company: true);

    public static void SetCompany(string ownerKey, string key, string valueJson) =>
        Set(CompanyScope, ownerKey, key, valueJson, company: true);

    public static void DeleteCompany(string ownerKey, string key) =>
        Delete(CompanyScope, ownerKey, key, company: true);

    /// <summary>Deletes every company-scoped preference row of one
    /// owner (settings reset). Other users are untouched.</summary>
    public static void DeleteCompanyOwner(string ownerKey)
    {
        lock (Gate)
        {
            using var connection = OpenCompany();
            if (connection is null) return;
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                "DELETE FROM user_preferences WHERE scope=@s AND owner_key=@o";
            AddParam(cmd, "@s", CompanyScope);
            AddParam(cmd, "@o", ownerKey);
            cmd.ExecuteNonQuery();
        }
    }

    private static DbConnection? OpenCompany()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            return null;
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
            : new SqliteConnection(
                DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        // Migration 218 creates the table; this guard keeps a
        // not-yet-migrated company database working instead of
        // losing preferences until the migrator runs.
        using var cmd = connection.CreateCommand();
        cmd.CommandText = CreateTableSql;
        cmd.ExecuteNonQuery();
        return connection;
    }

    // ---------------- shared row operations ----------------

    private static string? Get(string scope, string owner, string key, bool company)
    {
        lock (Gate)
        {
            using var connection = company ? OpenCompany() : OpenSystem();
            if (connection is null) return null;
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                "SELECT value_json FROM user_preferences " +
                "WHERE scope=@s AND owner_key=@o AND pref_key=@k";
            AddParam(cmd, "@s", scope);
            AddParam(cmd, "@o", owner);
            AddParam(cmd, "@k", key);
            return cmd.ExecuteScalar() as string;
        }
    }

    private static void Set(string scope, string owner, string key, string valueJson, bool company)
    {
        lock (Gate)
        {
            using var connection = company ? OpenCompany() : OpenSystem();
            if (connection is null) return;
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                "INSERT INTO user_preferences(scope,owner_key,pref_key,value_json,updated_utc) " +
                "VALUES(@s,@o,@k,@v,@u) " +
                "ON CONFLICT(scope,owner_key,pref_key) DO UPDATE SET " +
                "value_json=excluded.value_json, updated_utc=excluded.updated_utc";
            AddParam(cmd, "@s", scope);
            AddParam(cmd, "@o", owner);
            AddParam(cmd, "@k", key);
            AddParam(cmd, "@v", valueJson);
            AddParam(cmd, "@u", AppClock.UtcNow.ToString("o", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
    }

    private static void Delete(string scope, string owner, string key, bool company)
    {
        lock (Gate)
        {
            using var connection = company ? OpenCompany() : OpenSystem();
            if (connection is null) return;
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                "DELETE FROM user_preferences " +
                "WHERE scope=@s AND owner_key=@o AND pref_key=@k";
            AddParam(cmd, "@s", scope);
            AddParam(cmd, "@o", owner);
            AddParam(cmd, "@k", key);
            cmd.ExecuteNonQuery();
        }
    }

    private static void AddParam(DbCommand cmd, string name, string value)
    {
        var parameter = cmd.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        cmd.Parameters.Add(parameter);
    }

    /// <summary>
    /// One-time migration of a legacy %local% preference file
    /// into the database: when the database has no value for the
    /// key yet and the legacy file exists, its content is stored
    /// and the plaintext file is deleted (owner 2026-12-30: no
    /// visible settings file, not even a .migrated.bak archive;
    /// never written again). Returns the migrated content, or null
    /// when there was nothing to migrate.
    /// </summary>
    public static string? MigrateLegacyFile(
        string legacyPath, Func<string?> readCurrent, Action<string> store)
    {
        try
        {
            if (readCurrent() is not null)
            {
                // Already in the database: the plaintext legacy
                // file must not remain visible (owner 2026-12-30).
                ArchiveLegacyFile(legacyPath);
                return null;
            }
            if (!File.Exists(legacyPath))
                return null;
            var content = File.ReadAllText(legacyPath);
            if (string.IsNullOrWhiteSpace(content))
                return null;
            store(content);
            ArchiveLegacyFile(legacyPath);
            return content;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ErrorCodes.SettingsLoadFailed, ex, "PrefDb.MigrateLegacyFile");
            return null;
        }
    }

    /// <summary>Deletes a legacy preference file after its
    /// content reached the database (owner 2026-12-30: no
    /// plaintext settings file remains visible, not even a
    /// .migrated.bak archive). Best effort: a locked file is
    /// retried on the next load.</summary>
    public static void ArchiveLegacyFile(string legacyPath)
    {
        try
        {
            if (File.Exists(legacyPath))
                File.Delete(legacyPath);
            var archive = legacyPath + ".migrated.bak";
            if (File.Exists(archive))
                File.Delete(archive);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ErrorCodes.SettingsSaveFailed, ex, "PrefDb.ArchiveLegacyFile");
        }
    }
}
