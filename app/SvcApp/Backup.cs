// ========================================================================
// FILE: Services/Backup.cs
// PROJECT: SHOUTECH ERP — Backup service + STEI encrypted packages
// Merged: BkpFileInfo, IBkpSvc, SteiModels, SteiCrypto, SteiSvc, BkpServ
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Data.Common;
using System.Data;
using System.IO.Compression;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using System.Threading.Tasks;
using System.Threading;
using System;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using System.Globalization;

using ShouTech.Domain;
namespace ShouTech.App.Services
{

    // ========== BkpFileInfo.cs ==========
/// <summary>
/// Presentation-neutral information about a local ShouTech backup package.
/// </summary>
public sealed class BkpFileInfo
{
    public string FilePath { get; init; } = string.Empty;
    public string FileName { get; init; } = string.Empty;
    public DateTime LastWriteUtc { get; init; }
    public long SizeBytes { get; init; }
    public bool IsValid { get; set; }
    public string Status { get; set; } = string.Empty;
}

    // ========== IBkpSvc.cs ==========
public class BackupResult
    {
        public bool Success { get; set; }
        public string? LocalPath { get; set; }
        public bool Uploaded { get; set; }
        public string? Message { get; set; }
    }

        public class BackupValidationDetail
    {
        public bool IsValid { get; set; }
        public string? FailureReason { get; set; }
    }

    /// <summary>
    /// Accounting control totals compared by the restore drill: journal
    /// entry/line counts and debit/credit sums, plus sales/purchase
    /// document counts and grand-total sums. The same shape is measured
    /// on the decrypted package, on the temporary database the package
    /// was actually restored into, and on the live source database, so
    /// the three can be compared exactly.
    /// </summary>
    public sealed class BackupDrillMetrics
    {
        public long JournalEntries { get; init; }
        public long JournalLines { get; init; }
        public decimal JournalDebit { get; init; }
        public decimal JournalCredit { get; init; }
        public long SalesDocuments { get; init; }
        public decimal SalesTotal { get; init; }
        public long PurchaseDocuments { get; init; }
        public decimal PurchaseTotal { get; init; }

        // Counts must match exactly. Money sums allow half a cent:
        // SQLite stores NUMERIC amounts as REAL, so a restored SUM can
        // carry binary floating-point noise the exact decimal package
        // sum does not — that noise must not fail a sound backup, while
        // a real cent-level loss still does.
        public bool Matches(BackupDrillMetrics other) =>
            JournalEntries == other.JournalEntries
            && JournalLines == other.JournalLines
            && Math.Abs(JournalDebit - other.JournalDebit) <= 0.005m
            && Math.Abs(JournalCredit - other.JournalCredit) <= 0.005m
            && SalesDocuments == other.SalesDocuments
            && Math.Abs(SalesTotal - other.SalesTotal) <= 0.005m
            && PurchaseDocuments == other.PurchaseDocuments
            && Math.Abs(PurchaseTotal - other.PurchaseTotal) <= 0.005m;

        public override string ToString() =>
            $"journalEntries={JournalEntries} journalLines={JournalLines} " +
            $"debit={JournalDebit.ToString(CultureInfo.InvariantCulture)} " +
            $"credit={JournalCredit.ToString(CultureInfo.InvariantCulture)} " +
            $"salesDocs={SalesDocuments} salesTotal={SalesTotal.ToString(CultureInfo.InvariantCulture)} " +
            $"purchaseDocs={PurchaseDocuments} purchaseTotal={PurchaseTotal.ToString(CultureInfo.InvariantCulture)}";
    }

    /// <summary>
    /// Outcome of a real restore drill (Microsoft-friend review item 8):
    /// the package was decrypted, restored into a throwaway migrated
    /// database, integrity- and foreign-key-checked there, and its
    /// control totals compared with the package contents and with the
    /// live source database. The temporary database is always deleted;
    /// <see cref="TempCleanedUp"/> proves it. Success requires the
    /// restored totals to match the PACKAGE — an older backup
    /// legitimately differs from today's live source, so
    /// <see cref="RestoredMatchesSource"/> is reported, not required,
    /// except implicitly at creation time where the two are expected
    /// to agree and a mismatch is logged as a warning.
    /// </summary>
    public sealed class BackupRestoreDrillResult
    {
        public bool Success { get; init; }
        public string Message { get; init; } = string.Empty;
        public bool IntegrityOk { get; init; }
        public bool ForeignKeysOk { get; init; }
        public BackupDrillMetrics Package { get; init; } = new();
        public BackupDrillMetrics Restored { get; init; } = new();
        public BackupDrillMetrics Source { get; init; } = new();
        public bool RestoredMatchesPackage { get; init; }
        public bool RestoredMatchesSource { get; init; }
        public long RowsRestored { get; init; }
        public int TablesRestored { get; init; }
        // Set by the drill after its finally-cleanup runs, so it is
        // deliberately not init-only.
        public bool TempCleanedUp { get; set; }
        public long ElapsedMs { get; init; }
        public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
    }

    /// <summary>Verified facts about a double-clicked backup file,
    /// shown in the Restore Backup window before any restore is
    /// offered (owner 2026-12-31).</summary>
    public sealed record ExternalBackupInfo(
        string CompanyCode, string CompanyName, string ExportedLocal,
        string ApplicationVersion, string Provider,
        int Tables, long Rows, bool Complete);

    public interface IBkpServ
    {
        Task<ExternalBackupInfo> InspectExternalBackupAsync(string backupFilePath, CancellationToken ct = default);
        Task RestoreExternalBackupAsync(string backupFilePath, bool userConfirmedWarning, bool isNewCompanyShell, CancellationToken ct = default);
        Task<string> CreateBackupAsync(string companyCode, CancellationToken ct = default);
	Task<string> CreateBackupAsync(string companyCode, string notes);
        Task RestoreBackupAsync(string backupFilePath, CancellationToken ct = default);
        Task<bool> ValidateBackupAsync(string backupFilePath, CancellationToken ct = default);
        void PerformBackup();
        BackupResult PerformRotatedBackup();
        bool IsBackupDue();
        Task<BackupResult> RunOnlineBackupCycleAsync(bool force = false, CancellationToken ct = default);
        Task<bool> TryUploadRotatedBackupsAsync(CancellationToken ct = default);

        List<BkpFileInfo> ListBackups(string companyCode);
        Task<BackupValidationDetail> ValidateBackupDetailedAsync(string backupFilePath, CancellationToken ct = default);

        /// <summary>
        /// Real restore drill: restores the package into a temporary
        /// migrated database (never the live one), runs integrity and
        /// foreign-key checks, compares journal/document control totals
        /// against the package and the live source, then deletes the
        /// temporary database. Governed by BACKUP.VERIFY. A corrupt or
        /// unrestorable package returns Success=false with the reason;
        /// it does not throw and never touches live data.
        /// </summary>
        Task<BackupRestoreDrillResult> RunRestoreDrillAsync(string backupFilePath, CancellationToken ct = default);
        string GetBackupDirectory(string companyCode);
    }

    // ========== SteiModels.cs ==========
internal sealed class SteiManifest
{
    public string Format { get; set; } = "SHOUTECH-STEI";
    public int FormatVersion { get; set; } = 1;
    public int SchemaVersion { get; set; } = 1;
    public string PackageId { get; set; } = Guid.NewGuid().ToString("D");
    public string ExportedAtUtc { get; set; } = AppClock.UtcNowOffset.ToString("O");
    public string ExportedLocal { get; set; } = AppClock.LocalNowOffset.ToString("O");
    public string ExportedByUserId { get; set; } = "";
    public string ExportedByUserName { get; set; } = "";
    public string SourceCompanyId { get; set; } = "";
    public string SourceCompanyCode { get; set; } = "";
    public string SourceCompanyName { get; set; } = "";
    public string SourceDatabaseName { get; set; } = "";
    public string SourceDatabaseProvider { get; set; } = "";
    public string TargetDatabaseName { get; set; } = "";
    public string TargetDatabaseProvider { get; set; } = "";
    public string ApplicationVersion { get; set; } = "";
    // Backup kind (owner 2026-12-30). "LocalPortable": the local
    // backup the same program version opens on ANY device — not
    // bound to a device or DPAPI. Null on legacy packages (device
    // key + pinned fingerprint) and on data-exchange packages.
    // The vendor daily backup is a different kind entirely: sealed
    // to the vendor public key, developer private key only
    // (VndBkp.cs). Omitted when null so legacy signatures verify.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BackupKind { get; set; }
    public string DataScope { get; set; } = "CompanyData";
    public int TableCount { get; set; }
    public long RowCount { get; set; }
    public string PayloadHash { get; set; } = "";
    public string SignatureAlgorithm { get; set; } = "RSA-PSS-SHA256";
    public string Signature { get; set; } = "";
    public string SigningKeyFingerprint { get; set; } = "";
    public string EncryptionAlgorithm { get; set; } = "AES-256-GCM";
    public string KeyDerivation { get; set; } = "PBKDF2-SHA256";
    public string Salt { get; set; } = "";
    public int Iterations { get; set; } = 310_000;
    public string Nonce { get; set; } = "";
    public List<string> ExcludedTables { get; set; } = new();
    // Secret-bearing columns whose values were redacted from the
    // payload (migration-178 backup hardening): cert_ref names a
    // DPAPI secure-store entry on the source machine and password
    // hashes/salts are credential item — neither travels, even
    // inside the encrypted package. Restore leaves them blank; the
    // company re-onboards / re-sets them on the target.
    public List<string> RedactedColumns { get; set; } = new();
    public int AttachmentCount { get; set; }
    public long AttachmentBytes { get; set; }
    // Complete-backup inventory (DataScope=CompanyBackup): every
    // classified table in the source schema, including empty ones,
    // with its row count, plus the external stores carried as files
    // and the declared exclusions. The signed manifest therefore
    // proves what "complete" meant for this package; a table that
    // appears in a future schema is classified by scope at export
    // time, never silently omitted by a hand-maintained list.
    public bool CompleteBackup { get; set; }
    public List<string> IncludedTables { get; set; } = new();
    public Dictionary<string, long> TableRowCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> IncludedStores { get; set; } = new();
    public List<string> ExcludedStores { get; set; } = new();
    public int FileCount { get; set; }
    public long FileBytes { get; set; }
    public string SourceSchemaTopMigration { get; set; } = "";
}

internal sealed class SteiPackage
{
    public SteiManifest Manifest { get; set; } = new();
    public Dictionary<string, List<Dictionary<string, JsonElement>>> Tables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<SteiAttachment> Attachments { get; set; } = new();
    public List<SteiFile> Files { get; set; } = new();
}

/// <summary>One external store file inside a complete backup payload
/// (company registry record, preferences, design files). The logical
/// path is an allowlisted relative path under the app data roots;
/// bytes are hash-checked before anything is written on restore.</summary>
internal sealed class SteiFile
{
    public string Store { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long ByteLength { get; set; }
    public string ContentBase64 { get; set; } = "";
    /// <summary>External item files only: the source machine path the
    /// items row pointed at, so restore can rewrite it to the
    /// restored copy. Empty for every other store.</summary>
    public string OriginalPath { get; set; } = "";
}

/// <summary>One attachment file inside the encrypted payload: bytes travel
/// with the metadata rows so restore never leaves dangling pointers.</summary>
internal sealed class SteiAttachment
{
    public string CompanyId { get; set; } = "";
    public string StorageKey { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long ByteLength { get; set; }
    public string ContentBase64 { get; set; } = "";
}

internal sealed record SteiResult(bool Success, bool Partial, long Rows, long FailedRows, int Tables, int FailedTables, IReadOnlyList<string> Errors, string Message, long SkippedDuplicates = 0);

    // ========== SteiCrypto.cs ==========
internal static class SteiCrypto
{
    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private const int SaltSize = 16;
    private const int Iterations = 310_000;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    public static (byte[] Cipher, byte[] Salt, byte[] Nonce, byte[] Tag) Encrypt(byte[] plain, string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var nonce = RandomNumberGenerator.GetBytes(NonceSize);
        var key = DeriveKey(password, salt, Iterations);
        try
        {
            var cipher = new byte[plain.Length];
            var tag = new byte[TagSize];
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(nonce, plain, cipher, tag);
            return (cipher, salt, nonce, tag);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] Decrypt(byte[] cipher, string password, byte[] salt, byte[] nonce, byte[] tag)
    {
        var key = DeriveKey(password, salt, Iterations);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    public static byte[] DeriveKey(string password, byte[] salt, int iterations)
        => Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, KeySize);

    public static RSA LoadSigningKey()
    {
        var dir = AppPaths.Settings;
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "sgn.stc");
        // Legacy Security folder fallback if the layout migration
        // could not move the protected key yet.
        var legacyPath = File.Exists(Path.Combine(dir, "stei-signing.key"))
            ? Path.Combine(dir, "stei-signing.key")
            : Path.Combine(AppPaths.Root, "Security", "stei-signing.key");
        var readPath = File.Exists(path) ? path
            : File.Exists(legacyPath) ? legacyPath : path;
        var rsa = RSA.Create(3072);
        if (File.Exists(readPath))
        {
            byte[]? blob = null;
            try
            {
                var protectedBlob = File.ReadAllBytes(readPath);
                blob = ProtectedData.Unprotect(protectedBlob, null, DataProtectionScope.CurrentUser);
                rsa.ImportPkcs8PrivateKey(blob, out _);
                return rsa;
            }
            catch
            {
                rsa.Dispose();
                throw;
            }
            finally
            {
                if (blob is not null)
                    CryptographicOperations.ZeroMemory(blob);
            }
        }

        byte[]? pkcs8 = null;
        try
        {
            pkcs8 = rsa.ExportPkcs8PrivateKey();
            var protectedKey = ProtectedData.Protect(pkcs8, null, DataProtectionScope.CurrentUser);
            var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllBytes(tempPath, protectedKey);
                File.Move(tempPath, path, overwrite: false);
            }
            finally
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            return rsa;
        }
        catch
        {
            rsa.Dispose();
            throw;
        }
        finally
        {
            if (pkcs8 is not null)
                CryptographicOperations.ZeroMemory(pkcs8);
        }
    }

    public static byte[] ExportPublicKey(RSA rsa) => rsa.ExportSubjectPublicKeyInfo();

    public static byte[] Sign(RSA rsa, byte[] data)
        => rsa.SignData(data, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);

    public static bool Verify(byte[] publicKey, byte[] data, byte[] signature)
    {
        using var rsa = RSA.Create();
        rsa.ImportSubjectPublicKeyInfo(publicKey, out _);
        return rsa.VerifyData(data, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pss);
    }

    public static string Fingerprint(byte[] publicKey)
        => Convert.ToHexString(SHA256.HashData(publicKey)).ToLowerInvariant();

    public static byte[] Serialize(object value) => JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
}

    // ========== SteiSvc.cs ==========
internal static class SteiSvc
{
    private const string Magic = "SHOUTECH-STEI\n";
    private static readonly JsonSerializerOptions ManifestJsonOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);
    // Never exported: identity/security tables (companies, users, roles and
    // their permission bindings are installation-local and must never travel
    // between databases), the journal audit trail (regenerated by posting),
    // seeded role-center profiles (migration reference data, present in
    // every database), and engine bookkeeping (sqlite_sequence,
    // schema_migrations, audit_chain_head — the target's own migration
    // and audit-chain state are local facts, not company data; a
    // foreign chain head without its audit rows would break chain
    // verification, and every migrated database already seeds its own).
    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "sqlite_sequence", "schema_migrations", "companies", "users", "roles", "permissions", "user_roles", "role_permissions",
        "permission_groups", "user_permissions", "journal_audit_events", "role_center_profiles", "audit_chain_head"
    };

    // A complete company BACKUP is not a data-exchange package. The
    // exchange package above deliberately never carries identity, so
    // importing it into another company cannot plant users or
    // permissions there. A backup, by contrast, must restore the
    // company on a clean device with the same users, password
    // hashes/salts, roles, permission bindings, audit trail and
    // settings — omitting them (the old behavior, because backup
    // reused the exchange export) silently produced a backup that
    // could not log its own users in. Only engine bookkeeping is
    // excluded from a backup: sqlite_sequence is rebuilt by inserts
    // and schema_migrations belongs to the target's migrator (the
    // manifest records the source top migration and restore refuses
    // a package from a newer schema than the target understands).
    private static readonly HashSet<string> BackupExcluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "sqlite_sequence", "schema_migrations",
        // Clock tamper guard: restoring an older high-water mark
        // would weaken it; the target keeps its own.
        "clock_guard"
    };

    internal const string BackupScope = "CompanyBackup";
    internal const string ExchangeScope = "CompanyData";

    internal static bool IsBackupScope(SteiManifest manifest) =>
        manifest.CompleteBackup
        || string.Equals(manifest.DataScope, BackupScope, StringComparison.Ordinal);

    /// <summary>Declared classification of every table a backup can
    /// meet. Scope-derived categories (company / child / global) are
    /// computed from the live schema, so a future table is classified
    /// automatically; only the small explicit sets below are named.</summary>
    internal static string ClassifyTable(
        string table, bool hasCompanyScope, bool hasCompanyParent)
    {
        if (BackupExcluded.Contains(table)) return "engine-excluded";
        if (table is "companies" or "users" or "roles" or "user_roles"
            or "role_permissions" or "user_permissions"
            or "permission_templates" or "permission_template_grants"
            or "user_permission_templates" or "user_role_center")
            return "identity";
        if (table is "permissions" or "permission_groups" or "role_center_profiles")
            return "reference-catalog";
        if (table is "security_audit_log" or "journal_audit_events"
            or "audit_chain_head" or "sau_document_events")
            return "audit";
        if (hasCompanyScope) return "company";
        if (hasCompanyParent) return "child";
        return "global-reference";
    }

    /// <summary>Secret-bearing columns never exported with values
    /// (see SteiManifest.RedactedColumns). Name-based so a future
    /// credential column is redacted by default; the must-change
    /// flag is not a secret and stays.</summary>
    internal static bool IsSecretColumn(string column)
    {
        var name = column.Trim().ToLowerInvariant();
        if (name is "cert_ref" or "must_change_password")
            return name == "cert_ref";
        return name.Contains("password", StringComparison.Ordinal)
            || name.Contains("secret", StringComparison.Ordinal)
            || name.Contains("private_key", StringComparison.Ordinal)
            || name.Contains("api_key", StringComparison.Ordinal)
            || name.Contains("access_token", StringComparison.Ordinal)
            || name.Contains("refresh_token", StringComparison.Ordinal)
            || name.Contains("credential", StringComparison.Ordinal);
    }

    /// <summary>Secret columns a complete backup must carry (inside
    /// the AES-256-GCM package only) for restored users/terminals to
    /// log in with their existing passwords, plus secret *references*
    /// whose DPAPI-bound secret files are declared exclusions and are
    /// re-entered on the target. Any other secret-bearing column is
    /// unclassified: backup creation fails closed instead of silently
    /// redacting data the restore would then lack.</summary>
    internal static bool IsBackupSecretColumn(string column)
    {
        var name = column.Trim().ToLowerInvariant();
        return name is "password_hash" or "password_salt"
            or "entry_password_hash" or "entry_password_salt"
            or "cert_ref"
            || name.EndsWith("_secret_ref", StringComparison.Ordinal);
    }

    private static readonly JsonElement RedactedValue =
        JsonSerializer.SerializeToElement(string.Empty);

    /// <summary>Complete company backup entry point: identity, audit,
    /// empty tables, secret hashes and external stores all travel
    /// inside the encrypted package. Restore is the only consumer;
    /// ordinary data-exchange import refuses this scope.</summary>
    internal static Task<SteiResult> ExportBackupAsync(
        string outputPath, string password,
        IProgress<(long done, long total)>? progress = null,
        CancellationToken ct = default)
        => ExportAsync(outputPath, password, progress, completeBackup: true, ct);

    public static async Task<SteiResult> ExportAsync(string outputPath, string password, IProgress<(long done, long total)>? progress = null, bool completeBackup = false, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("A package password is required.", nameof(password));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output path is required.", nameof(outputPath));

        var provider = DatabaseRuntime.GetProvider();
        var cs = DatabaseRuntime.GetConnectionString() ?? throw new InvalidOperationException("The current database connection is not configured.");
        await using var db = CreateConnection(provider, cs);
        await db.OpenAsync(ct);

        var manifest = BuildManifest(provider);
        if (completeBackup)
        {
            manifest.DataScope = BackupScope;
            manifest.CompleteBackup = true;
            manifest.BackupKind = LocalBackupKey.Kind;
        }
        var package = new SteiPackage { Manifest = manifest };
        var total = 0L;
        var errors = new List<string>();
        var redacted = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        // Consistent snapshot: every table (and the attachment file
        // reads, hash-checked against the snapshot rows) is read
        // inside ONE read transaction, so a concurrent posting can
        // never tear the package across tables (header without its
        // lines, journal without its document). PostgreSQL gets a
        // repeatable-read read-only transaction; SQLite's deferred
        // transaction pins the read snapshot at the first SELECT.
        await using var snapshot = DatabaseRuntime.IsPostgreSql(provider)
            ? await db.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct)
            : await db.BeginTransactionAsync(ct);
        if (DatabaseRuntime.IsPostgreSql(provider))
        {
            await using var readOnly = db.CreateCommand();
            readOnly.Transaction = snapshot;
            readOnly.CommandText = "SET TRANSACTION READ ONLY;";
            await readOnly.ExecuteNonQueryAsync(ct);
        }
        var tables = await GetTablesAsync(db, provider, ct, snapshot);

        var excluded = completeBackup ? BackupExcluded : Excluded;
        foreach (var table in tables)
        {
            ct.ThrowIfCancellationRequested();
            if (excluded.Contains(table))
                continue;
            // Step 10: a database that still carries a dropped legacy
            // table (pre-059/061/063, not yet migrated) must not export
            // it — the rows belong to a store the current schema
            // replaced, and re-importing them elsewhere would recreate
            // an orphan legacy table (Step 2 flag F-3).
            if (DataExchangeGuard.IsLegacyDroppedTable(table))
                continue;
            var columns = await GetColumnsAsync(db, provider, table, ct, snapshot);
            if (columns.Count == 0)
                continue;
            foreach (var column in columns.Where(IsSecretColumn))
            {
                if (!completeBackup)
                    redacted.Add(table + "." + column);
                else if (!IsBackupSecretColumn(column))
                    throw new InvalidDataException(
                        $"Backup refused: column {table}.{column} is secret-bearing and not classified for complete backup. " +
                        "Classify it explicitly instead of silently omitting it.");
            }
            var rows = await ReadRowsAsync(
                db, provider, table, columns, progress, total, ct, snapshot,
                includeSecrets: completeBackup);
            // A complete backup records empty tables too: restore must
            // clear target rows in a table that was empty at backup
            // time, not merge yesterday's rows back in.
            if (rows.Count == 0 && !completeBackup)
                continue;
            package.Tables[table] = rows;
            total += rows.Count;
        }

        if (completeBackup)
        {
            // The company row and at least one user must be present,
            // or the package cannot restore a loginnable company.
            if (!package.Tables.TryGetValue("companies", out var companyRows)
                || companyRows.Count == 0
                || !package.Tables.TryGetValue("users", out var userRows)
                || userRows.Count == 0)
                throw new InvalidDataException(
                    "Backup refused: the active company or its users were not found in the database snapshot.");
            manifest.IncludedTables = package.Tables.Keys
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
            manifest.TableRowCounts = package.Tables.ToDictionary(
                pair => pair.Key, pair => (long)pair.Value.Count,
                StringComparer.OrdinalIgnoreCase);
            manifest.SourceSchemaTopMigration =
                await ReadTopMigrationAsync(db, provider, ct, snapshot);
            package.Files = CollectExternalFiles(manifest, package.Tables,
                out var externalExclusions);
            manifest.FileCount = package.Files.Count;
            manifest.FileBytes = package.Files.Sum(f => f.ByteLength);
            manifest.IncludedStores = new List<string>
            {
                "company-database", "users-and-permissions", "audit-trail",
                "attachments", "company-registry-record", "preferences",
                "design-files", "external-item-files"
            };
            manifest.ExcludedStores = new List<string>
            {
                "schema_migrations (target migrator state)",
                "sqlite_sequence (rebuilt by restore)",
                "license-and-trial-device-state (re-activate on target)",
                "local-backup-portable (same program version opens it on any device; new database key generated on restore)",
                "signing-private-key (signature verified from package; tamper refused)",
                "dpapi-secret-files (re-enter messaging/certificate secrets)",
                "clock-guard (target keeps its own high-water mark)",
                "device-identity-and-logs"
            };
            manifest.ExcludedStores.AddRange(externalExclusions);
        }

        manifest.TableCount = package.Tables.Count;
        manifest.RowCount = total;
        manifest.ExcludedTables = excluded.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        manifest.RedactedColumns = redacted.ToList();
        package.Attachments = CollectAttachments(package.Tables);
        // Snapshot fully materialized in memory; release it before
        // the (potentially slow) encrypt/sign/write steps.
        await snapshot.CommitAsync(ct);
        manifest.AttachmentCount = package.Attachments.Count;
        manifest.AttachmentBytes = package.Attachments.Sum(a => a.ByteLength);
        var payload = SteiCrypto.Serialize(new
        {
            tables = package.Tables,
            attachments = package.Attachments,
            files = package.Files
        });
        manifest.PayloadHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

        using var signingKey = SteiCrypto.LoadSigningKey();
        var publicKey = SteiCrypto.ExportPublicKey(signingKey);
        manifest.SigningKeyFingerprint = SteiCrypto.Fingerprint(publicKey);

        // Encryption metadata is part of the signed manifest. Populate it first.
        var encrypted = SteiCrypto.Encrypt(payload, password);
        manifest.Salt = Convert.ToBase64String(encrypted.Salt);
        manifest.Nonce = Convert.ToBase64String(encrypted.Nonce);
        manifest.Iterations = 310_000;

        var signatureData = BuildSignatureData(manifest, payload);
        manifest.Signature = Convert.ToBase64String(SteiCrypto.Sign(signingKey, signatureData));

        if (package.Tables.Count == 0)
        {
            errors.Add("No table rows were exported. Check that the database contains data and that the active company matches company_id values.");
            return new SteiResult(false, false, 0, 0, 0, 0, errors, "Export produced an empty package.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        await WriteContainerAsync(outputPath, manifest, encrypted.Cipher, encrypted.Tag, publicKey, ct);
        progress?.Report((total, total));
        await SecurityAuditLog.WriteAsync(
            AppState.CurrentCompanyCode, AppState.CurrentUser?.Id,
            DataExchangeGuard.CurrentUserName(), SecurityAuditLog.DataExport,
            $"operation=STEI full package | company={manifest.SourceCompanyCode} | tables={package.Tables.Count} | rows={total} | attachments={package.Attachments.Count} | redactedColumns={manifest.RedactedColumns.Count}");
        return new SteiResult(true, false, total, 0, package.Tables.Count, 0, errors, completeBackup
                ? $"Local backup completed successfully. The same program version ({manifest.ApplicationVersion}) opens it on any device."
                : $"Export completed successfully. Signing key fingerprint: {manifest.SigningKeyFingerprint}.");
    }

    public static async Task<SteiResult> ExportDatasetAsync(
        string outputPath,
        string password,
        string datasetKey,
        string tableName,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        IReadOnlyList<string> fields,
        IProgress<(long done, long total)>? progress = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("A package password is required.", nameof(password));
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("An output path is required.", nameof(outputPath));
        if (string.IsNullOrWhiteSpace(datasetKey) || string.IsNullOrWhiteSpace(tableName))
            throw new ArgumentException("A dataset key and table name are required.");
        if (rows.Count == 0 || fields.Count == 0)
            throw new InvalidOperationException("The selected dataset has no exportable records.");
        // Symmetric with the import gate: never mint a single-table
        // package of posting-owned data that import must refuse.
        DataExchangeGuard.RequireSingleTableImportAllowed(datasetKey, tableName, "STEI dataset export");

        var provider = DatabaseRuntime.GetProvider();
        var manifest = BuildManifest(provider);
        manifest.DataScope = $"Dataset:{datasetKey}";
        var tableRows = rows.Select(row => fields.ToDictionary(
            field => field,
            field => IsSecretColumn(field)
                ? RedactedValue
                : ToJsonElement(row.TryGetValue(field, out var value) ? value : null),
            StringComparer.OrdinalIgnoreCase)).ToList();
        manifest.RedactedColumns = fields.Where(IsSecretColumn)
            .Select(f => tableName + "." + f).ToList();
        var tables = new Dictionary<string, List<Dictionary<string, JsonElement>>>(StringComparer.OrdinalIgnoreCase)
        {
            [tableName] = tableRows
        };
        manifest.TableCount = 1;
        manifest.RowCount = tableRows.Count;
        var payload = SteiCrypto.Serialize(tables);
        manifest.PayloadHash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

        using var signingKey = SteiCrypto.LoadSigningKey();
        var publicKey = SteiCrypto.ExportPublicKey(signingKey);
        manifest.SigningKeyFingerprint = SteiCrypto.Fingerprint(publicKey);
        var encrypted = SteiCrypto.Encrypt(payload, password);
        manifest.Salt = Convert.ToBase64String(encrypted.Salt);
        manifest.Nonce = Convert.ToBase64String(encrypted.Nonce);
        manifest.Iterations = 310_000;
        manifest.Signature = Convert.ToBase64String(
            SteiCrypto.Sign(signingKey, BuildSignatureData(manifest, payload)));

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
        await WriteContainerAsync(outputPath, manifest, encrypted.Cipher, encrypted.Tag, publicKey, ct);
        progress?.Report((tableRows.Count, tableRows.Count));
        await SecurityAuditLog.WriteAsync(
            AppState.CurrentCompanyCode, AppState.CurrentUser?.Id,
            DataExchangeGuard.CurrentUserName(), SecurityAuditLog.DataExport,
            $"operation=STEI dataset package '{datasetKey}' | company={manifest.SourceCompanyCode} | rows={tableRows.Count} | redactedColumns={manifest.RedactedColumns.Count}");
        return new SteiResult(true, false, tableRows.Count, 0, 1, 0, Array.Empty<string>(), $"Dataset export completed successfully. Signing key fingerprint: {manifest.SigningKeyFingerprint} (pin this fingerprint on another installation before importing there).");
    }

    public static Task<SteiResult> ImportDatasetAsync(
        string inputPath,
        string password,
        string datasetKey,
        string tableName,
        bool simulation = false,
        IProgress<(long done, long total)>? progress = null,
        CancellationToken ct = default)
        => ImportCoreAsync(inputPath, password, simulation, datasetKey, tableName, enforceImportGate: true, progress, ct: ct);

    public static Task<SteiResult> ImportAsync(
        string inputPath,
        string password,
        bool simulation,
        IProgress<(long done, long total)>? progress = null,
        CancellationToken ct = default)
        => ImportCoreAsync(inputPath, password, simulation, null, null, enforceImportGate: true, progress, ct: ct);

    /// <summary>
    /// Backup-restore entry point (Step 10): identical engine, but the
    /// governing permission is BACKUP.RESTORE, enforced by BkpServ
    /// before it calls here — NOT DATA.IMPORT. A simulation run never
    /// writes, so it is ungated on every entry point.
    /// </summary>
    internal static Task<SteiResult> ValidateForRestoreAsync(
        string inputPath,
        string password,
        CancellationToken ct = default)
        => ImportCoreAsync(inputPath, password, simulation: true, null, null, enforceImportGate: false, progress: null, replaceExisting: true, ct: ct);

    /// <summary>
    /// Creation-time simulation check for the package BkpServ has just
    /// written to its temporary path. That file is deliberately named
    /// *.stb.tmp so an interrupted creation never appears in the backup
    /// table, so this internal entry point must not apply the external
    /// import extension gate to it. Selected backup files and ordinary
    /// imports still require .stb/.stei through ValidateForRestoreAsync
    /// and ImportAsync.
    /// </summary>
    internal static Task<SteiResult> ValidateCreatedBackupAsync(
        string temporaryPath,
        string password,
        CancellationToken ct = default)
        => ImportCoreAsync(
            temporaryPath, password, simulation: true, null, null,
            enforceImportGate: false, progress: null, replaceExisting: true,
            allowTemporaryExtension: true, ct: ct);

    internal static Task<SteiResult> ImportForRestoreAsync(
        string inputPath,
        string password,
        IProgress<(long done, long total)>? progress = null,
        bool seedCompany = false,
        CancellationToken ct = default)
        => ImportCoreAsync(inputPath, password, simulation: false, null, null, enforceImportGate: false, progress, replaceExisting: true, seedDrillCompany: seedCompany, ct: ct);

    /// <summary>Measured outcome of <see cref="DrillRestoreAsync"/>.</summary>
    internal sealed record SteiDrillOutcome(
        SteiResult Restore,
        BackupDrillMetrics Package,
        BackupDrillMetrics Restored,
        bool IntegrityOk,
        bool ForeignKeysOk,
        IReadOnlyList<string> IntegrityProblems);

    /// <summary>
    /// Real restore drill (review item 8): restores the package into the
    /// caller-provided throwaway SQLite database — which the caller has
    /// already migrated to the current schema — using the exact restore
    /// engine and replace semantics of a live restore, then proves the
    /// result: PRAGMA integrity_check, PRAGMA foreign_key_check, and
    /// journal/document control totals of the restored database against
    /// the decrypted package itself. The live database is never opened
    /// for writing here; the DATA_IMPORT audit row is suppressed (the
    /// caller records BACKUP_RESTORE_DRILL instead). Identity tables
    /// (companies/users/roles) are excluded from packages by design, so
    /// the drill seeds the one company row the package's foreign keys
    /// need — exactly the row a live restore already has.
    /// </summary>
    internal static async Task<SteiDrillOutcome> DrillRestoreAsync(
        string inputPath,
        string password,
        string tempDbPath,
        bool allowTemporaryExtension = false,
        CancellationToken ct = default)
    {
        BackupDrillMetrics? package = null;
        var restore = await ImportCoreAsync(
            inputPath, password, simulation: false, null, null,
            enforceImportGate: false, progress: null, replaceExisting: true,
            allowTemporaryExtension: allowTemporaryExtension,
            targetProviderOverride: "SQLite",
            targetConnectionStringOverride: tempDbPath,
            seedDrillCompany: true,
            writeImportAudit: false,
            onPackageDecoded: (_, tables) => package = MeasurePackage(tables),
            ct: ct);

        var problems = new List<string>();
        var integrityOk = false;
        var foreignKeysOk = false;
        var restored = new BackupDrillMetrics();
        if (restore.Success)
        {
            await using var db = CreateConnection("SQLite", tempDbPath);
            await db.OpenAsync(ct);

            await using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "PRAGMA integrity_check;";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var lines = new List<string>();
                while (await reader.ReadAsync(ct))
                    lines.Add(reader.IsDBNull(0) ? string.Empty : reader.GetString(0));
                integrityOk = lines.Count == 1
                    && string.Equals(lines[0], "ok", StringComparison.OrdinalIgnoreCase);
                if (!integrityOk)
                    problems.AddRange(lines.Take(20).Select(line => $"integrity_check: {line}"));
            }

            await using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = "PRAGMA foreign_key_check;";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                var violations = 0;
                while (await reader.ReadAsync(ct))
                {
                    violations++;
                    if (violations <= 20)
                        problems.Add(
                            $"foreign_key_check: table={reader.GetString(0)} rowid={reader.GetValue(1)} parent={reader.GetString(2)}");
                }
                foreignKeysOk = violations == 0;
            }

            restored = await MeasureDatabaseAsync(db, scopedToActiveCompany: false, ct);
        }

        return new SteiDrillOutcome(
            restore,
            package ?? new BackupDrillMetrics(),
            restored,
            integrityOk,
            foreignKeysOk,
            problems);
    }

    /// <summary>
    /// Seeds the single companies row a drill database needs. Packages
    /// deliberately exclude identity tables; without this row every
    /// company-scoped foreign key would fail in the throwaway database
    /// even though the same restore succeeds live, where the company
    /// row already exists. The id is the active company's id (package
    /// rows are remapped to it during import), falling back to the
    /// package's source id/code.
    /// </summary>
    private static async Task SeedDrillCompanyAsync(
        DbConnection db, string provider, SteiManifest manifest, CancellationToken ct)
    {
        var companyId = AppState.CurrentUser?.CompanyId?.Trim();
        if (string.IsNullOrWhiteSpace(companyId))
            companyId = manifest.SourceCompanyId?.Trim();
        if (string.IsNullOrWhiteSpace(companyId))
            companyId = manifest.SourceCompanyCode?.Trim();
        var companyCode = manifest.SourceCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(companyId) || string.IsNullOrWhiteSpace(companyCode))
            throw new InvalidDataException(
                "The backup does not identify its company, so a restore drill cannot seed the temporary database.");
        var name = string.IsNullOrWhiteSpace(manifest.SourceCompanyName)
            ? companyCode
            : manifest.SourceCompanyName.Trim();

        var columns = await GetColumnsAsync(db, provider, "companies", ct);
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["company_id"] = companyId,
            ["company_code"] = companyCode,
            ["company_name_ar"] = name,
            ["company_name_en"] = name,
            ["currency_code"] = "USD",
            ["language_code"] = "en",
            ["is_active"] = 1,
            ["is_deleted"] = 0,
            ["created_at"] = AppClock.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture)
        };
        var selected = columns.Where(values.ContainsKey).ToList();
        var prefix = DatabaseRuntime.IsSqlite(provider) ? "INSERT OR IGNORE" : "INSERT";
        var suffix = DatabaseRuntime.IsPostgreSql(provider) ? " ON CONFLICT DO NOTHING" : string.Empty;
        await using var cmd = db.CreateCommand();
        cmd.CommandText =
            $"{prefix} INTO {Quote("companies")} ({string.Join(",", selected.Select(Quote))}) " +
            $"VALUES ({string.Join(",", selected.Select((_, i) => "@p" + i))}){suffix};";
        for (var i = 0; i < selected.Count; i++)
            AddParameter(cmd, "@p" + i, values[selected[i]]);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Control totals of the decrypted package tables.</summary>
    internal static BackupDrillMetrics MeasurePackage(
        IReadOnlyDictionary<string, List<Dictionary<string, JsonElement>>> tables)
    {
        List<Dictionary<string, JsonElement>> Rows(string table) =>
            tables.TryGetValue(table, out var rows)
                ? rows
                : new List<Dictionary<string, JsonElement>>();

        decimal Sum(List<Dictionary<string, JsonElement>> rows, string column)
        {
            var total = 0m;
            foreach (var row in rows)
            {
                foreach (var pair in row)
                {
                    if (!string.Equals(pair.Key, column, StringComparison.OrdinalIgnoreCase))
                        continue;
                    total += pair.Value.ValueKind switch
                    {
                        JsonValueKind.Number when pair.Value.TryGetDecimal(out var n) => n,
                        JsonValueKind.String when decimal.TryParse(
                            pair.Value.GetString(), NumberStyles.Number,
                            CultureInfo.InvariantCulture, out var t) => t,
                        _ => 0m
                    };
                }
            }
            return total;
        }

        var journalLines = Rows("journal_entry_lines");
        var sales = Rows("sales_documents");
        var purchases = Rows("purchase_documents");
        return new BackupDrillMetrics
        {
            JournalEntries = Rows("journal_entries").Count,
            JournalLines = journalLines.Count,
            JournalDebit = Sum(journalLines, "debit"),
            JournalCredit = Sum(journalLines, "credit"),
            SalesDocuments = sales.Count,
            SalesTotal = Sum(sales, "grand_total"),
            PurchaseDocuments = purchases.Count,
            PurchaseTotal = Sum(purchases, "grand_total")
        };
    }

    /// <summary>
    /// Control totals of a database. When
    /// <paramref name="scopedToActiveCompany"/> is set (the live source),
    /// rows are scoped exactly as the export scopes them — company code
    /// or company id — so the source totals are comparable with the
    /// package. The drill database holds only the restored company, so
    /// it is measured unscoped.
    /// </summary>
    internal static async Task<BackupDrillMetrics> MeasureDatabaseAsync(
        DbConnection db, bool scopedToActiveCompany, CancellationToken ct)
    {
        var code = AppState.CurrentCompanyCode?.Trim();
        var guid = AppState.CurrentUser?.CompanyId?.Trim();
        string Scope(string alias)
        {
            if (!scopedToActiveCompany)
                return string.Empty;
            var column = $"CAST({alias}.\"company_id\" AS TEXT)";
            if (!string.IsNullOrWhiteSpace(code) && !string.IsNullOrWhiteSpace(guid)
                && !string.Equals(code, guid, StringComparison.OrdinalIgnoreCase))
                return $" WHERE ({column} = @companyCode OR {column} = @companyGuid)";
            if (!string.IsNullOrWhiteSpace(code))
                return $" WHERE {column} = @companyCode";
            if (!string.IsNullOrWhiteSpace(guid))
                return $" WHERE {column} = @companyGuid";
            return string.Empty;
        }

        async Task<(long Count, decimal Total)> MeasureAsync(string sql)
        {
            await using var cmd = db.CreateCommand();
            cmd.CommandText = sql;
            if (sql.Contains("@companyCode", StringComparison.Ordinal))
                AddParameter(cmd, "@companyCode", code);
            if (sql.Contains("@companyGuid", StringComparison.Ordinal))
                AddParameter(cmd, "@companyGuid", guid);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
                return (0, 0m);
            var count = reader.IsDBNull(0) ? 0 : Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            var total = reader.FieldCount > 1 && !reader.IsDBNull(1)
                ? Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture)
                : 0m;
            return (count, total);
        }

        var entries = await MeasureAsync(
            $"SELECT COUNT(*) FROM \"journal_entries\" je{Scope("je")};");
        var lines = await MeasureAsync(
            "SELECT COUNT(*), COALESCE(SUM(jel.\"debit\"), 0) FROM \"journal_entry_lines\" jel " +
            $"JOIN \"journal_entries\" je ON je.\"journal_entry_id\" = jel.\"journal_entry_id\"{Scope("je")};");
        var credits = await MeasureAsync(
            "SELECT COUNT(*), COALESCE(SUM(jel.\"credit\"), 0) FROM \"journal_entry_lines\" jel " +
            $"JOIN \"journal_entries\" je ON je.\"journal_entry_id\" = jel.\"journal_entry_id\"{Scope("je")};");
        var sales = await MeasureAsync(
            $"SELECT COUNT(*), COALESCE(SUM(sd.\"grand_total\"), 0) FROM \"sales_documents\" sd{Scope("sd")};");
        var purchases = await MeasureAsync(
            $"SELECT COUNT(*), COALESCE(SUM(pd.\"grand_total\"), 0) FROM \"purchase_documents\" pd{Scope("pd")};");

        return new BackupDrillMetrics
        {
            JournalEntries = entries.Count,
            JournalLines = lines.Count,
            JournalDebit = lines.Total,
            JournalCredit = credits.Total,
            SalesDocuments = sales.Count,
            SalesTotal = sales.Total,
            PurchaseDocuments = purchases.Count,
            PurchaseTotal = purchases.Total
        };
    }

    /// <summary>Control totals of the live source database.</summary>
    internal static async Task<BackupDrillMetrics> MeasureSourceAsync(CancellationToken ct = default)
    {
        var provider = DatabaseRuntime.GetProvider();
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("The current database connection is not configured.");
        await using var db = CreateConnection(provider, cs);
        await db.OpenAsync(ct);
        return await MeasureDatabaseAsync(db, scopedToActiveCompany: true, ct);
    }

    internal static void ValidateRestoreTarget(
        SteiManifest manifest,
        string targetProvider,
        string targetCompanyCode)
    {
        if (!string.Equals(manifest.DataScope, ExchangeScope, StringComparison.Ordinal)
            && !IsBackupScope(manifest))
            throw new InvalidDataException("Only a full company backup can be restored.");

        if (string.IsNullOrWhiteSpace(manifest.SourceDatabaseProvider))
            throw new InvalidDataException("The backup does not identify its source database provider.");

        var sourceIsSqlite = DatabaseRuntime.IsSqlite(manifest.SourceDatabaseProvider);
        var sourceIsPostgreSql = DatabaseRuntime.IsPostgreSql(manifest.SourceDatabaseProvider);
        var targetIsSqlite = DatabaseRuntime.IsSqlite(targetProvider);
        var targetIsPostgreSql = DatabaseRuntime.IsPostgreSql(targetProvider);

        if ((!sourceIsSqlite && !sourceIsPostgreSql)
            || (!targetIsSqlite && !targetIsPostgreSql)
            || sourceIsSqlite != targetIsSqlite
            || sourceIsPostgreSql != targetIsPostgreSql)
            throw new InvalidDataException(
                "The backup database provider does not match the active company. Use StDbConv for a provider migration.");

        if (string.IsNullOrWhiteSpace(manifest.SourceCompanyCode)
            || string.IsNullOrWhiteSpace(targetCompanyCode)
            || !string.Equals(manifest.SourceCompanyCode.Trim(), targetCompanyCode.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                "The backup belongs to a different or unidentified company. Restore was blocked to protect the active company.");
    }


    /// <summary>Decodes a package for the DatWin check/preview
    /// without writing anything: password, hash and signature are
    /// verified exactly as on import; the caller shows the tables
    /// and the check result before the user confirms.</summary>
    internal static async Task<(SteiManifest Manifest,
        Dictionary<string, List<Dictionary<string, JsonElement>>> Tables)>
        DecodePackageAsync(string path, string password, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("A package password is required.", nameof(password));
        var container = await ReadContainerAsync(path, ct);
        var manifest = container.Manifest;
        ValidateManifest(manifest);
        var fingerprint = SteiCrypto.Fingerprint(container.PublicKey);
        if (!string.Equals(fingerprint, manifest.SigningKeyFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("The STEI signing key fingerprint does not match the manifest.");
        var payload = SteiCrypto.Decrypt(container.Cipher, password,
            Convert.FromBase64String(manifest.Salt),
            Convert.FromBase64String(manifest.Nonce), container.Tag);
        var hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(hash), Encoding.UTF8.GetBytes(manifest.PayloadHash)))
            throw new CryptographicException("The STEI payload hash does not match the manifest.");
        if (!SteiCrypto.Verify(container.PublicKey,
                BuildSignatureData(manifest, payload),
                Convert.FromBase64String(manifest.Signature)))
            throw new CryptographicException("The STEI digital signature is invalid.");
        using var doc = JsonDocument.Parse(payload);
        Dictionary<string, List<Dictionary<string, JsonElement>>> tables;
        if (doc.RootElement.ValueKind == JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("tables", out var tablesElement))
            tables = tablesElement.Deserialize<Dictionary<string, List<Dictionary<string, JsonElement>>>>()
                ?? throw new InvalidDataException("The STEI payload is empty or invalid.");
        else
            tables = JsonSerializer.Deserialize<Dictionary<string, List<Dictionary<string, JsonElement>>>>(payload)
                ?? throw new InvalidDataException("The STEI payload is empty or invalid.");
        return (manifest, tables);
    }

    /// <summary>Reads a backup package's signed manifest for display
    /// (company, date, version, completeness, included/excluded
    /// stores) without decrypting company data. Legacy packages that
    /// excluded users report CompleteBackup=false — never "complete".</summary>
    internal static async Task<SteiManifest> ReadManifestAsync(
        string path, bool allowTemporaryExtension = false,
        CancellationToken ct = default)
    {
        var container = await ReadContainerAsync(path, ct, allowTemporaryExtension);
        ValidateManifest(container.Manifest);
        return container.Manifest;
    }

    private static async Task<SteiResult> ImportCoreAsync(
        string inputPath,
        string password,
        bool simulation,
        string? expectedDatasetKey,
        string? expectedTableName,
        bool enforceImportGate,
        IProgress<(long done, long total)>? progress = null,
        bool replaceExisting = false,
        bool allowTemporaryExtension = false,
        string? targetProviderOverride = null,
        string? targetConnectionStringOverride = null,
        bool seedDrillCompany = false,
        bool writeImportAudit = true,
        Action<SteiManifest, IReadOnlyDictionary<string, List<Dictionary<string, JsonElement>>>>? onPackageDecoded = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(password))
            throw new ArgumentException("A package password is required.", nameof(password));
        // Step 10 (DX-03): service-layer DATA.IMPORT gate — runs before
        // the container is even opened, so a denied import writes
        // nothing and reads nothing.
        if (!simulation && enforceImportGate)
            DataExchangeGuard.RequireImportPermission(
                expectedDatasetKey == null ? "STEI full package" : $"STEI dataset package '{expectedDatasetKey}'");
        // Posting ownership (DATA-4007): a single-table dataset package
        // inserts rows directly, with none of the companion tables a
        // posting needs (lines, journal, stock movements/balances), so
        // only master-data tables may land this way — checked against
        // the allowlist here, in the engine, so no caller can bypass it
        // by naming a transactional table directly. Full-package import
        // and backup restore (expectedDatasetKey == null) carry every
        // companion table in one transaction and are unaffected. A
        // simulation of a refused import refuses too, rather than
        // reporting that it would succeed.
        if (expectedDatasetKey != null)
            DataExchangeGuard.RequireSingleTableImportAllowed(expectedDatasetKey, expectedTableName);
        var container = await ReadContainerAsync(inputPath, ct, allowTemporaryExtension);
        var manifest = container.Manifest;
        ValidateManifest(manifest);
        if (replaceExisting)
            ValidateRestoreTarget(manifest, targetProviderOverride ?? DatabaseRuntime.GetProvider(), AppState.CurrentCompanyCode ?? string.Empty);

        var publicKey = container.PublicKey;
        var fingerprint = SteiCrypto.Fingerprint(publicKey);
        if (!string.Equals(fingerprint, manifest.SigningKeyFingerprint, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("The STEI signing key fingerprint does not match the manifest.");
        // Portability (owner rule 2026-12-23): a DatWin exchange
        // file works on several devices with the same program
        // version, so import is gated by the package password, the
        // signature/hash integrity checks below, the DATA.IMPORT
        // permission and the pre-import check + confirmation — not
        // by this device's signing key. Backup RESTORE (replacing
        // the active company) keeps the stricter trust anchor:
        // its fingerprint must be this installation's own or pinned
        // out-of-band, checked before decryption.
        if (replaceExisting && LocalBackupKey.IsPortable(manifest))
        {
            // Local portable backup (owner 2026-12-30): the same
            // program version opens it on any device — no device
            // key, no DPAPI, no pinned fingerprint. Integrity is
            // the signature + payload hash verified below; a
            // different program version is refused.
            LocalBackupKey.RequireSameProgramVersion(manifest);
        }
        else if (replaceExisting)
        {
            // Legacy device-bound backup: stricter trust anchor.
            RequireTrustedSigningKey(fingerprint);
        }

        var payload = SteiCrypto.Decrypt(container.Cipher, password, Convert.FromBase64String(manifest.Salt), Convert.FromBase64String(manifest.Nonce), container.Tag);
        var hash = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(hash), Encoding.UTF8.GetBytes(manifest.PayloadHash)))
            throw new CryptographicException("The STEI payload hash does not match the manifest.");
        var signatureData = BuildSignatureData(manifest, payload);
        if (!SteiCrypto.Verify(publicKey, signatureData, Convert.FromBase64String(manifest.Signature)))
            throw new CryptographicException("The STEI digital signature is invalid.");

        Dictionary<string, List<Dictionary<string, JsonElement>>> tables;
        var packageAttachments = new List<SteiAttachment>();
        var packageFiles = new List<SteiFile>();
        using (var payloadDoc = JsonDocument.Parse(payload))
        {
            if (payloadDoc.RootElement.ValueKind == JsonValueKind.Object
                && payloadDoc.RootElement.TryGetProperty("tables", out var tablesElement))
            {
                tables = tablesElement.Deserialize<Dictionary<string, List<Dictionary<string, JsonElement>>>>()
                         ?? throw new InvalidDataException("The STEI payload is empty or invalid.");
                if (payloadDoc.RootElement.TryGetProperty("attachments", out var attElement))
                    packageAttachments = attElement.Deserialize<List<SteiAttachment>>(WebJsonOptions) ?? new();
                if (payloadDoc.RootElement.TryGetProperty("files", out var filesElement))
                    packageFiles = filesElement.Deserialize<List<SteiFile>>(WebJsonOptions) ?? new();
            }
            else
            {
                // Legacy payload: tables only, no attachment bytes.
                tables = JsonSerializer.Deserialize<Dictionary<string, List<Dictionary<string, JsonElement>>>>(payload)
                         ?? throw new InvalidDataException("The STEI payload is empty or invalid.");
            }
        }
        var completeBackup = IsBackupScope(manifest);
        if (completeBackup && !replaceExisting)
            throw new InvalidDataException(
                "This is a complete company backup containing users and permissions. Restore it from the Backup window; ordinary data import cannot land it.");
        if (expectedDatasetKey == null)
        {
            if (manifest.DataScope.StartsWith("Dataset:", StringComparison.Ordinal))
                throw new InvalidDataException("This is a dataset-specific package. Select its matching dataset type before importing.");
        }
        else if (!string.Equals(manifest.DataScope, $"Dataset:{expectedDatasetKey}", StringComparison.Ordinal) ||
                 string.IsNullOrWhiteSpace(expectedTableName) ||
                 tables.Count != 1 ||
                 !tables.ContainsKey(expectedTableName))
        {
            throw new InvalidDataException("The encrypted package does not match the selected dataset type.");
        }

        // Manifest/payload consistency: the signed manifest declares
        // the table/row/attachment counts the exporter wrote. A
        // payload that does not match its own signed manifest was
        // assembled by hand or truncated, whatever its signature
        // says. (Zero counts are a legacy manifest that declared
        // nothing; completeness validation below still applies.)
        var payloadRows = tables.Values.Sum(rows => (long)rows.Count);
        if ((manifest.TableCount > 0 && manifest.TableCount != tables.Count)
            || (manifest.RowCount > 0 && manifest.RowCount != payloadRows)
            || (manifest.AttachmentCount > 0 && manifest.AttachmentCount != packageAttachments.Count)
            || (manifest.FileCount > 0 && manifest.FileCount != packageFiles.Count))
            throw new InvalidDataException(
                $"The STEI payload does not match its signed manifest (manifest: {manifest.TableCount} tables, {manifest.RowCount} rows, {manifest.AttachmentCount} attachments; payload: {tables.Count} tables, {payloadRows} rows, {packageAttachments.Count} attachments). The package was refused.");

        // Step 10 (Step 2 flag F-3): govern the package against the
        // current schema. Tables dropped by the unification migrations
        // (accounts / customers / suppliers / bank_accounts) are SKIPPED
        // — never recreated, never counted as failures — and named in
        // the result message and the import audit row. Any other table
        // the target does not have keeps the honest failure behavior
        // below (the whole import rolls back).
        var skippedLegacyTables = new List<string>();
        foreach (var legacyName in tables.Keys.Where(DataExchangeGuard.IsLegacyDroppedTable).ToList())
        {
            skippedLegacyTables.Add($"{legacyName} ({tables[legacyName].Count} rows)");
            tables.Remove(legacyName);
        }
        // Identity/engine tables never travel in an EXCHANGE package
        // (see Excluded): a hand-assembled exchange package must not
        // land users or permissions in another company. A complete
        // backup is the opposite contract — identity must travel —
        // and only engine bookkeeping is skipped there.
        var skippedExcludedTables = new List<string>();
        var importExcluded = completeBackup ? BackupExcluded : Excluded;
        foreach (var excludedName in tables.Keys.Where(importExcluded.Contains).ToList())
        {
            skippedExcludedTables.Add($"{excludedName} ({tables[excludedName].Count} rows)");
            tables.Remove(excludedName);
        }

        var provider = targetProviderOverride ?? DatabaseRuntime.GetProvider();
        var cs = targetConnectionStringOverride
            ?? DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("The target database connection is not configured.");
        await using var db = CreateConnection(provider, cs);
        await db.OpenAsync(ct);

        if (seedDrillCompany)
            await SeedDrillCompanyAsync(db, provider, manifest, ct);

        if (replaceExisting && completeBackup
            && !string.IsNullOrWhiteSpace(manifest.SourceSchemaTopMigration))
        {
            var targetTop = await ReadTopMigrationAsync(db, provider, ct);
            static long MigrationNumber(string id)
            {
                var digits = new string(id.TakeWhile(char.IsDigit).ToArray());
                return long.TryParse(digits, out var n) ? n : 0;
            }
            if (MigrationNumber(manifest.SourceSchemaTopMigration)
                > MigrationNumber(targetTop))
                throw new InvalidDataException(
                    $"The backup was taken on a newer database schema ({manifest.SourceSchemaTopMigration}) than this program understands ({targetTop}). Update ShouTech, then restore.");
        }

        // Defense in depth for packages written before the
        // company_code scoping / secret redaction fixes: a full
        // company package must never land another company's rows or
        // credential item, even if the source export leaked them.
        // Foreign rows are dropped and counted (named in the result
        // and audit), secret columns are blanked.
        var droppedForeignRows = 0L;
        if (expectedDatasetKey == null)
        {
            var sourceKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in new[] { manifest.SourceCompanyId, manifest.SourceCompanyCode,
                         AppState.CurrentUser?.CompanyId, AppState.CurrentCompanyCode })
                if (!string.IsNullOrWhiteSpace(key))
                    sourceKeys.Add(key.Trim());
            // Dual-key identity: rows key company_id by Guid in some
            // tables and by code in others, while the manifest/user
            // may carry only one shape. Resolve every known key
            // through the target companies table so the OTHER shape
            // of the same company is not dropped as "foreign" (a
            // Guid-keyed brands row in a code-keyed package).
            await ExpandCompanyIdentityKeysAsync(db, sourceKeys, ct);
            foreach (var pair in tables)
            {
                var kept = new List<Dictionary<string, JsonElement>>(pair.Value.Count);
                foreach (var row in pair.Value)
                {
                    if (!completeBackup)
                        foreach (var column in row.Keys.Where(IsSecretColumn).ToList())
                            row[column] = RedactedValue;
                    var foreign = false;
                    foreach (var scopeColumn in new[] { "company_code", "company_id" })
                    {
                        var key = row.Keys.FirstOrDefault(k =>
                            string.Equals(k, scopeColumn, StringComparison.OrdinalIgnoreCase));
                        if (key is null || row[key].ValueKind != JsonValueKind.String)
                            continue;
                        var value = row[key].GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(value) && sourceKeys.Count > 0
                            && !sourceKeys.Contains(value))
                            foreign = true;
                    }
                    if (foreign) droppedForeignRows++;
                    else kept.Add(row);
                }
                pair.Value.Clear();
                pair.Value.AddRange(kept);
            }
            // Attachments of another company never materialize here.
            if (!string.IsNullOrWhiteSpace(manifest.SourceCompanyId))
            {
                var before = packageAttachments.Count;
                packageAttachments.RemoveAll(a =>
                    !string.Equals(a.CompanyId, manifest.SourceCompanyId, StringComparison.OrdinalIgnoreCase));
                droppedForeignRows += before - packageAttachments.Count;
            }
        }
        var strippedEngineColumns = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        if (expectedDatasetKey != null)
        {
            foreach (var pair in tables)
            {
                // Engine-owned balance columns on a master table (a
                // item's qty_on_hand/avg_cost, a party's opening-
                // balance marker, ...) are stripped, never written:
                // they change only through posting, and a single-table
                // package carries no journal/stock facts to justify
                // them. The stripped names are reported in the result
                // message and the import audit row. A full package
                // keeps them — its companion tables land with them.
                var engineColumns = DataExchangeGuard.EngineOwnedColumnsByTable
                    .TryGetValue(pair.Key, out var cols) ? cols : [];
                foreach (var row in pair.Value)
                {
                    foreach (var column in row.Keys.Where(IsSecretColumn).ToList())
                        row[column] = RedactedValue;
                    foreach (var column in row.Keys
                                 .Where(k => engineColumns.Contains(k, StringComparer.OrdinalIgnoreCase))
                                 .ToList())
                    {
                        row.Remove(column);
                        strippedEngineColumns.Add(pair.Key + "." + column);
                    }
                }
            }
        }

        // Completeness (full company packages): a CompanyData
        // package is imported by direct row insertion, bypassing
        // the posting engines, on the claim that every companion
        // table a posting produced travels with it. That claim is
        // now verified before anything is written: a posted
        // invoice must carry its lines, its linked balanced
        // journal entry, its party-ledger row, and stock movements
        // for stocked items — a handcrafted package of posted
        // invoices alone (no GL, no stock, no ledger) is refused
        // whole instead of landing unposted-in-effect documents.
        // Simulation reports the problems as errors instead of
        // throwing, keeping its result contract.
        var completenessProblems = expectedDatasetKey == null
            ? ValidateCompanyPackageCompleteness(tables)
            : new List<string>();
        if (completenessProblems.Count > 0 && !simulation)
        {
            _ = SecurityAuditLog.WriteAsync(
                AppState.CurrentCompanyCode ?? string.Empty,
                AppState.CurrentUser?.Id, DataExchangeGuard.CurrentUserName(),
                SecurityAuditLog.DataImportDenied,
                $"operation=STEI full package | sourceCompany={manifest.SourceCompanyCode} | incomplete package refused: {string.Join("; ", completenessProblems.Take(10))}");
            throw new InvalidDataException(
                "The STEI package is incomplete and was refused; no rows were imported. "
                + string.Join(" ", completenessProblems.Take(10))
                + (completenessProblems.Count > 10
                    ? $" (+{completenessProblems.Count - 10} more problems)"
                    : string.Empty));
        }

        // Restore-drill hook: the caller measures the decrypted package
        // itself (control totals) before a single row is written, so the
        // restored database can be compared against the package, not
        // merely against today's live data.
        onPackageDecoded?.Invoke(manifest, tables);

        var targetTables = new HashSet<string>(await GetTablesAsync(db, provider, ct), StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        var done = 0L;
        var total = 0L;
        foreach (var rows in tables.Values)
            total += rows.Count;
        var failedRows = 0L;
        var failedTables = 0;

        if (simulation)
        {
            foreach (var problem in completenessProblems)
            {
                failedRows++;
                errors.Add("Incomplete package: " + problem);
            }
            foreach (var pair in tables)
            {
                ct.ThrowIfCancellationRequested();
                if (!targetTables.Contains(pair.Key))
                {
                    failedTables++;
                    errors.Add($"Table not found in target database: {pair.Key}");
                    continue;
                }
                var columns = await GetColumnsAsync(db, provider, pair.Key, ct);
                foreach (var row in pair.Value)
                {
                    if (row.Keys.Any(k => !columns.Contains(k, StringComparer.OrdinalIgnoreCase)))
                    {
                        failedRows++;
                        errors.Add($"Column mismatch in table {pair.Key}.");
                    }
                    try
                    {
                        // A backup/restore mirror must preserve the
                        // company's existing history, including a legacy
                        // invoice created before the positive-total entry
                        // rule. Ordinary imports still enforce that rule.
                        if (!replaceExisting)
                            ValidateImportedInvoiceTotal(pair.Key, row);
                    }
                    catch (Exception ex)
                    {
                        failedRows++;
                        errors.Add($"{pair.Key}: {ex.Message}");
                    }
                    done++;
                    progress?.Report((done, total));
                }
            }
            if (packageAttachments.Count > 0)
            {
                try { ValidateAttachments(packageAttachments); }
                catch (Exception ex) when (ex is InvalidDataException or FormatException)
                {
                    failedRows++;
                    errors.Add($"attachments: {ex.Message}");
                }
            }
            if (packageFiles.Count > 0)
            {
                try { ValidateSteiFiles(packageFiles); }
                catch (Exception ex) when (ex is InvalidDataException or FormatException)
                {
                    failedRows++;
                    errors.Add($"files: {ex.Message}");
                }
            }
            if (completeBackup
                && (!tables.TryGetValue("users", out var simUsers) || simUsers.Count == 0))
            {
                failedRows++;
                errors.Add("Complete backup carries no users; restored company could not log in.");
            }
            var partialSim = failedRows > 0 || failedTables > 0;
            var simMessage = partialSim ? "Simulation found issues." : "Simulation completed successfully.";
            if (skippedLegacyTables.Count > 0)
                simMessage += $" Legacy tables skipped (dropped by the current schema): {string.Join(", ", skippedLegacyTables)}.";
            if (skippedExcludedTables.Count > 0)
                simMessage += $" Identity/engine tables skipped (never imported): {string.Join(", ", skippedExcludedTables)}.";
            if (strippedEngineColumns.Count > 0)
                simMessage += $" Engine-owned balance columns stripped (never imported): {string.Join(", ", strippedEngineColumns)}.";
            return new SteiResult(!partialSim, partialSim, total, failedRows, tables.Count, failedTables, errors, simMessage);
        }

        // FK-safe insertion order: parents before children, derived from the
        // TARGET database's foreign-key graph. (The package's alphabetical
        // table order is NOT insertable: e.g. fiscal_periods sorts before
        // fiscal_years, sales_document_lines before sales_documents.)
        var orderedTables = await OrderTablesForImportAsync(db, provider, tables.Keys, ct);
        var insertedRows = 0L;
        var skippedDuplicates = 0L;

        await using var tx = await db.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        AttachmentStage? attachmentStage = null;
        AttachmentStage? fileStage = null;
        try
        {
            // The journal posting triggers are workflow guards for
            // interactive posting (an entry must be created as a draft and
            // posted through the application so its lines, accounts and
            // period are validated at post time). A package restore
            // re-inserts history that was already validated when it was
            // originally posted; leaving the guards active makes every
            // posted entry uninsertable and therefore makes restore
            // impossible. They are suspended for the duration of THIS
            // transaction only and restored before commit — DDL is
            // transactional on both providers, so a rolled-back import
            // leaves the target schema untouched.
            var suspendedTriggers = await SuspendJournalPostingTriggersAsync(db, tx, provider, ct);
            try
            {
                if (replaceExisting)
                {
                    // Restore means return to the backup state, not
                    // merge: remove the current company's rows from
                    // every packaged table (children first) inside the
                    // same transaction, then insert the backup rows.
                    // Tables with a company scope column are cleared
                    // for this company only; global tables are cleared
                    // whole. A failure anywhere rolls the deletes back.
                    var targetCompanyId = AppState.CurrentUser?.CompanyId;
                    var targetCompanyCode = AppState.CurrentCompanyCode;
                    foreach (var tableName in orderedTables.AsEnumerable().Reverse())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (!targetTables.Contains(tableName))
                            continue;
                        // Complete backup: the company row is updated
                        // in place (its id anchors every FK), and the
                        // seeded reference catalogs are preserved and
                        // mapped by code, never cleared for one company.
                        if (completeBackup && tableName is "companies" or "permissions"
                            or "permission_groups" or "role_center_profiles")
                            continue;
                        var columns = await GetColumnsAsync(db, provider, tableName, ct, tx);
                        await using var delete = db.CreateCommand();
                        delete.Transaction = tx;
                        if (columns.Contains("company_id", StringComparer.OrdinalIgnoreCase))
                        {
                            // Rows key company_id by Guid in some
                            // tables and by code in others; clear
                            // both shapes or the restore merge leaves
                            // the old code-keyed rows behind.
                            var predicates = new List<string>();
                            if (!string.IsNullOrWhiteSpace(targetCompanyId))
                            {
                                predicates.Add("CAST(company_id AS TEXT) = @companyGuid");
                                AddParameter(delete, "@companyGuid", targetCompanyId);
                            }
                            if (!string.IsNullOrWhiteSpace(targetCompanyCode)
                                && !string.Equals(targetCompanyCode, targetCompanyId, StringComparison.OrdinalIgnoreCase))
                            {
                                predicates.Add("CAST(company_id AS TEXT) = @companyCode");
                                AddParameter(delete, "@companyCode", targetCompanyCode);
                            }
                            if (predicates.Count == 0)
                                throw new InvalidOperationException($"Restore cannot safely scope table '{tableName}' without an active company identity.");
                            delete.CommandText = $"DELETE FROM {Quote(tableName)} WHERE ({string.Join(" OR ", predicates)})";
                            if (columns.Contains("company_code", StringComparer.OrdinalIgnoreCase)
                                && !string.IsNullOrWhiteSpace(targetCompanyCode))
                            {
                                // Both-keys table (einvoice_config):
                                // also clear by code so a row whose
                                // id shape changed is still replaced.
                                delete.CommandText += " OR company_code = @companyCodeOnly";
                                AddParameter(delete, "@companyCodeOnly", targetCompanyCode);
                            }
                        }
                        else if (columns.Contains("company_code", StringComparer.OrdinalIgnoreCase))
                        {
                            if (string.IsNullOrWhiteSpace(targetCompanyCode))
                                throw new InvalidOperationException($"Restore cannot safely scope table '{tableName}' without an active company code.");
                            delete.CommandText = $"DELETE FROM {Quote(tableName)} WHERE company_code = @companyCode";
                            AddParameter(delete, "@companyCode", targetCompanyCode);
                        }
                        else
                        {
                            // Company-less detail tables are scoped through their
                            // parent document. Truly global tables are preserved:
                            // clearing them during a single-company restore could
                            // erase shared reference data for every other company.
                            var childScope = await BuildChildScopeWhereAsync(
                                db, provider, tableName, targetCompanyId, targetCompanyCode, ct, tx);
                            if (childScope is null)
                            {
                                // The audit chain head belongs to this
                                // company database and travels with its
                                // audit rows; replace it whole.
                                if (completeBackup && tableName is "audit_chain_head"
                                    // Preferences live in this company's
                                    // database keyed by scope/owner, not
                                    // company_id: replace whole so stale
                                    // preferences never survive a restore.
                                    or "user_preferences")
                                    delete.CommandText = $"DELETE FROM {Quote(tableName)}";
                                else
                                    continue;
                            }
                            else
                            {

                                delete.CommandText = $"DELETE FROM {Quote(tableName)}{childScope}";
                                if (childScope.Contains("@companyGuid", StringComparison.Ordinal))
                                    AddParameter(delete, "@companyGuid", targetCompanyId);
                                if (childScope.Contains("@companyCode", StringComparison.Ordinal))
                                    AddParameter(delete, "@companyCode", targetCompanyCode);
                            }
                        }
                        await delete.ExecuteNonQueryAsync(ct);
                    }
                }
                if (completeBackup && replaceExisting)
                {
                    await ApplyCompanyRowAsync(db, tx, provider, tables, manifest, ct);
                    await RemapIdentityIdsAsync(db, tx, provider, tables, ct);
                }
                var pending = new List<PendingRow>();
                foreach (var tableName in orderedTables)
                {
                    ct.ThrowIfCancellationRequested();
                    var rows = tables[tableName];
                    if (!targetTables.Contains(tableName))
                    {
                        failedTables++;
                        errors.Add($"Table not found in target database: {tableName}");
                        continue;
                    }
                    var columns = await GetColumnsAsync(db, provider, tableName, ct, tx);
                    if (columns.Count == 0)
                    {
                        failedTables++;
                        errors.Add($"No compatible columns found: {tableName}");
                        continue;
                    }

                    if (completeBackup && tableName is "companies" or "permissions"
                        or "permission_groups" or "role_center_profiles")
                    {
                        done += rows.Count;
                        progress?.Report((done, total));
                        continue;
                    }
                    foreach (var row in rows)
                    {
                        try
                        {
                            var valid = row.Keys.All(k => columns.Contains(k, StringComparer.OrdinalIgnoreCase));
                            if (!valid) throw new InvalidDataException($"Column mismatch in {tableName}.");
                            if (!replaceExisting)
                                ValidateImportedInvoiceTotal(tableName, row);
                            RemapCompanyId(row, manifest.SourceCompanyId, AppState.CurrentUser?.CompanyId);
                            var affected = await InsertIgnoreAsync(db, tx, provider, tableName, row, columns, ct);
                            if (affected > 0) insertedRows++; else skippedDuplicates++;
                        }
                        catch (Exception ex) when (IsForeignKeyViolation(ex))
                        {
                            // Parent row may land later (self-referencing
                            // tables, residual ordering edges): retry after
                            // the first pass instead of failing the row.
                            pending.Add(new PendingRow(tableName, row, columns, ex.Message));
                        }
                        catch (Exception ex)
                        {
                            failedRows++;
                            errors.Add($"{tableName}: {ex.Message}");
                        }
                        done++;
                        progress?.Report((done, total));
                    }
                }

                // Retry passes: each pass inserts the rows whose parents have
                // since landed. Ends when a full pass resolves nothing.
                while (pending.Count > 0)
                {
                    var remaining = new List<PendingRow>();
                    var resolved = 0;
                    foreach (var item in pending)
                    {
                        ct.ThrowIfCancellationRequested();
                        try
                        {
                            var affected = await InsertIgnoreAsync(db, tx, provider, item.Table, item.Row, item.Columns, ct);
                            if (affected > 0) insertedRows++; else skippedDuplicates++;
                            resolved++;
                        }
                        catch (Exception ex) when (IsForeignKeyViolation(ex))
                        {
                            remaining.Add(item with { LastError = ex.Message });
                        }
                        catch (Exception ex)
                        {
                            failedRows++;
                            errors.Add($"{item.Table}: {ex.Message}");
                            resolved++;
                        }
                    }
                    pending = remaining;
                    if (resolved == 0)
                        break;
                }

                foreach (var item in pending)
                {
                    failedRows++;
                    errors.Add($"{item.Table}: {item.LastError}");
                }
            }
            finally
            {
                await RestoreJournalPostingTriggersAsync(db, tx, provider, suspendedTriggers, ct);
            }

            if (failedRows > 0 || failedTables > 0)
            {
                await tx.RollbackAsync(ct);
            }
            else
            {
                // Step 10 (DX-10): PostgreSQL identity sequences are not
                // advanced by explicit-id inserts, so the next ordinary
                // insert into an imported table could collide with an
                // imported id. Advance every imported table's sequence
                // past its max id, inside the same transaction. A repair
                // failure is reported, never silently swallowed, and does
                // not roll back an otherwise-valid import.
                if (DatabaseRuntime.IsPostgreSql(provider))
                {
                    // Imported explicit IDs are not reflected in PostgreSQL
                    // identity sequences. If any sequence cannot be advanced,
                    // committing would leave the next normal insert able to
                    // collide with imported data. Fail closed: the outer
                    // handler rolls the data transaction back. A sequence
                    // already advanced by setval may retain a harmless gap.
                    await RepairPostgresSequencesAsync(db, tx, orderedTables, ct);
                }
                // Attachments land INSIDE the restore transaction
                // boundary, under the TARGET company's folder (the
                // metadata rows were remapped to it; the old code
                // wrote them after commit under the SOURCE company,
                // so a failure left committed rows pointing at
                // missing files in the wrong folder). Files are
                // staged and swapped in before commit with backups
                // of anything replaced; a commit failure rolls the
                // files back too. The restore drill validates the
                // bytes only — it must not touch live attachment
                // storage for a throwaway database.
                if (packageAttachments.Count > 0)
                {
                    if (seedDrillCompany)
                        ValidateAttachments(packageAttachments);
                    else
                    {
                        attachmentStage = StageAttachments(packageAttachments, manifest);
                        attachmentStage.Apply();
                    }
                }
                if (packageFiles.Count > 0)
                {
                    if (seedDrillCompany)
                        ValidateSteiFiles(packageFiles);
                    else
                    {
                        fileStage = StageSteiFiles(packageFiles);
                        fileStage.Apply();
                        // External item files landed under
                        // Data ext- files; point the restored
                        // items rows at the copies, inside the same
                        // transaction, so no row keeps a source-machine
                        // path. The drill never rewrites live rows.
                        await RewriteExternalItemPathsAsync(
                            db, tx, packageFiles, ct);
                    }
                }
                await tx.CommitAsync(ct);
                try { attachmentStage?.Commit(); fileStage?.Commit(); }
                catch (Exception ex)
                {
                    // Database is committed; a leftover .bak/.tmp
                    // cleanup failure must not roll files back.
                    AppHost.Logging?.LogError("SteiSvc.AttachmentStage.Commit",
                        "Attachment backup cleanup failed after restore commit", ex);
                }
            }
        }
        catch
        {
            attachmentStage?.Rollback();
            fileStage?.Rollback();
            await tx.RollbackAsync(CancellationToken.None);
            throw;
        }

        var partial = failedRows > 0 || failedTables > 0;
        var message = partial
            ? "Import completed with issues; no database changes were committed."
            : skippedDuplicates > 0
                ? $"Import completed successfully. {skippedDuplicates} row(s) already existed and were skipped — import never overwrites existing rows."
                : "Import completed successfully.";
        if (skippedLegacyTables.Count > 0)
            message += $" Legacy tables skipped (dropped by the current schema): {string.Join(", ", skippedLegacyTables)}.";
        if (skippedExcludedTables.Count > 0)
            message += $" Identity/engine tables skipped (never imported): {string.Join(", ", skippedExcludedTables)}.";
        if (droppedForeignRows > 0)
            message += $" {droppedForeignRows} foreign-company row(s)/attachment(s) in the package were dropped, not imported.";
        if (strippedEngineColumns.Count > 0)
            message += $" Engine-owned balance columns stripped (never imported): {string.Join(", ", strippedEngineColumns)}.";
        // Step 10 (DX-06): durable security-audit row for every import —
        // who, which package scope, honest counts, legacy skips.
        if (writeImportAudit)
        await DataExchangeGuard.WriteImportAuditAsync(
            $"operation={(expectedDatasetKey == null ? "STEI full package" : $"STEI dataset package '{expectedDatasetKey}'")} | sourceCompany={manifest.SourceCompanyCode} | tables={tables.Count} | inserted={(partial ? 0 : insertedRows)} | skippedDuplicates={skippedDuplicates} | failedRows={failedRows} | failedTables={failedTables} | legacySkipped={(skippedLegacyTables.Count == 0 ? "-" : string.Join(", ", skippedLegacyTables))} | excludedSkipped={(skippedExcludedTables.Count == 0 ? "-" : string.Join(", ", skippedExcludedTables))} | droppedForeign={droppedForeignRows} | strippedEngineColumns={(strippedEngineColumns.Count == 0 ? "-" : string.Join(", ", strippedEngineColumns))} | partial={partial}");
        // Rows reports rows actually inserted by THIS import (0 when the
        // transaction rolled back) — never the package's row count.
        return new SteiResult(!partial, partial, partial ? 0 : insertedRows, failedRows, tables.Count, failedTables, errors, message, skippedDuplicates);
    }

    /// <summary>Complete-backup company row: update the target row
    /// (matched by code, keeping its company_id anchor) with the
    /// backup profile. A clean-device shell company therefore becomes
    /// the backed-up company without breaking foreign keys.</summary>
    private static async Task ApplyCompanyRowAsync(
        DbConnection db, DbTransaction tx, string provider,
        Dictionary<string, List<Dictionary<string, JsonElement>>> tables,
        SteiManifest manifest, CancellationToken ct)
    {
        if (!tables.TryGetValue("companies", out var rows) || rows.Count == 0)
            return;
        var row = rows[0];
        var columns = await GetColumnsAsync(db, provider, "companies", ct, tx);
        var assignments = columns
            .Where(c => row.ContainsKey(c)
                && !string.Equals(c, "company_id", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(c, "company_code", StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (assignments.Count == 0)
            return;
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            $"UPDATE {Quote("companies")} SET " +
            string.Join(",", assignments.Select((c, i) => $"{Quote(c)}=@p{i}")) +
            " WHERE company_code=@code;";
        for (var i = 0; i < assignments.Count; i++)
            AddParameter(cmd, "@p" + i, FromJson(row[assignments[i]]));
        AddParameter(cmd, "@code", manifest.SourceCompanyCode);
        var affected = await cmd.ExecuteNonQueryAsync(ct);
        if (affected == 0)
            throw new InvalidDataException(
                "Restore target company row was not found; create/open the company first, then restore its backup.");
    }

    /// <summary>Identity id remapping for complete restore: permission
    /// ids are mapped by permission_code into the target catalog
    /// (inserting a missing catalog row), and role/template ids that
    /// collide with another company's rows in the same database are
    /// reallocated, rewriting every referencing row in the package.</summary>
    private static async Task RemapIdentityIdsAsync(
        DbConnection db, DbTransaction tx, string provider,
        Dictionary<string, List<Dictionary<string, JsonElement>>> tables,
        CancellationToken ct)
    {
        static string? Text(Dictionary<string, JsonElement> row, string column) =>
            row.TryGetValue(column, out var v) && v.ValueKind == JsonValueKind.String
                ? v.GetString() : v.ToString();
        static long? Number(Dictionary<string, JsonElement> row, string column) =>
            row.TryGetValue(column, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt64(out var n) ? n : null;
        void Rewrite(string table, string column, Dictionary<long, long> map)
        {
            if (!tables.TryGetValue(table, out var rows)) return;
            foreach (var row in rows)
                if (Number(row, column) is { } old && map.TryGetValue(old, out var mapped))
                    row[column] = JsonSerializer.SerializeToElement(mapped);
        }

        // Permissions: map by code.
        if (tables.TryGetValue("permissions", out var packagePermissions))
        {
            var targetByCode = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = db.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT permission_id, permission_code FROM permissions;";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    targetByCode[reader.GetString(1)] =
                        Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            }
            var columns = await GetColumnsAsync(db, provider, "permissions", ct, tx);
            foreach (var row in packagePermissions)
            {
                var code = Text(row, "permission_code");
                if (string.IsNullOrWhiteSpace(code) || targetByCode.ContainsKey(code))
                    continue;
                var insertColumns = columns
                    .Where(c => !string.Equals(c, "permission_id", StringComparison.OrdinalIgnoreCase))
                    .ToList();
                await InsertIgnoreAsync(db, tx, provider, "permissions", row, insertColumns, ct);
            }
            await using (var cmd = db.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT permission_id, permission_code FROM permissions;";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    targetByCode[reader.GetString(1)] =
                        Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            }
            var map = new Dictionary<long, long>();
            foreach (var row in packagePermissions)
                if (Number(row, "permission_id") is { } old
                    && Text(row, "permission_code") is { } code
                    && targetByCode.TryGetValue(code, out var target))
                    map[old] = target;
            Rewrite("role_permissions", "permission_id", map);
            Rewrite("user_permissions", "permission_id", map);
            Rewrite("permission_template_grants", "permission_id", map);
        }

        // Roles and permission templates: reallocate colliding ids.
        foreach (var (table, idColumn, references) in new[]
        {
            ("roles", "role_id", new[] { "user_roles", "role_permissions" }),
            ("permission_templates", "template_id",
                new[] { "permission_template_grants", "user_permission_templates" })
        })
        {
            if (!tables.TryGetValue(table, out var rows) || rows.Count == 0)
                continue;
            var existing = new HashSet<long>();
            long max = 0;
            await using (var cmd = db.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"SELECT {Quote(idColumn)} FROM {Quote(table)};";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    var id = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                    existing.Add(id);
                    if (id > max) max = id;
                }
            }
            var map = new Dictionary<long, long>();
            foreach (var row in rows)
            {
                if (Number(row, idColumn) is not { } old || !existing.Contains(old))
                    continue;
                var allocated = ++max;
                map[old] = allocated;
                row[idColumn] = JsonSerializer.SerializeToElement(allocated);
            }
            foreach (var reference in references)
                Rewrite(reference, idColumn, map);
        }
    }

    /// <summary>A row whose insert is deferred because a foreign-key parent has not landed yet.</summary>
    private sealed record PendingRow(string Table, Dictionary<string, JsonElement> Row, List<string> Columns, string LastError);


    private static async Task<string> ReadTopMigrationAsync(
        DbConnection db, string provider, CancellationToken ct, DbTransaction? tx = null)
    {
        try
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = DatabaseRuntime.IsSqlite(provider)
                ? "SELECT migration_id FROM schema_migrations ORDER BY migration_id DESC LIMIT 1;"
                : "SELECT migration_id FROM schema_migrations ORDER BY migration_id DESC LIMIT 1;";
            var value = await cmd.ExecuteScalarAsync(ct);
            return value?.ToString() ?? string.Empty;
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("SteiSvc.ReadTopMigration",
                "Top migration could not be read for the backup manifest", ex);
            return string.Empty;
        }
    }

    /// <summary>External stores a complete backup carries as files:
    /// the sanitized company registry record (profile + local admin
    /// hash; never DPAPI blobs or machine paths), transitional
    /// preference files until preferences live in the database (the
    /// database preference tables themselves travel as tables), and
    /// design files. License/trial/device state, backup/signing keys
    /// and DPAPI secret files are declared exclusions in the manifest.</summary>
    private static List<SteiFile> CollectExternalFiles(
        SteiManifest manifest,
        Dictionary<string, List<Dictionary<string, JsonElement>>> tables,
        out List<string> exclusions)
    {
        exclusions = new List<string>();
        var files = new List<SteiFile>();
        void Add(string store, string relativePath, byte[] bytes,
            string originalPath = "")
        {
            files.Add(new SteiFile
            {
                Store = store,
                RelativePath = relativePath.Replace('\\', '/'),
                Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
                ByteLength = bytes.LongLength,
                ContentBase64 = Convert.ToBase64String(bytes),
                OriginalPath = originalPath
            });
        }

        // Company registry record for this company only.
        try
        {
            if (File.Exists(AppPaths.CompaniesIndex))
            {
                var parsed = CoLocalStore.ReadIndexFile(AppPaths.CompaniesIndex);
                var record = parsed?.Companies.FirstOrDefault(c =>
                    string.Equals(c.Code, manifest.SourceCompanyCode,
                        StringComparison.OrdinalIgnoreCase));
                if (record is not null)
                {
                    record.PgPasswordProtected = string.Empty;
                    record.DbPath = string.Empty;
                    record.AltDbPath = string.Empty;
                    record.License = string.Empty;
                    record.AdminFailedLoginCount = 0;
                    record.AdminLockedUntilUtc = null;
                    Add("company-registry-record", "registry/company-record.json",
                        JsonSerializer.SerializeToUtf8Bytes(record, JsonDefs.Indented));
                }
            }
        }
        catch (Exception ex)
        {
            throw new InvalidDataException(
                "Backup refused: the company registry record could not be read.", ex);
        }

        // Preferences live in the database and travel as tables;
        // legacy plaintext preference files are never collected
        // or restored (owner 2026-12-30).
        var settings = AppPaths.Settings;
        if (Directory.Exists(settings))
        {
            DesignFolderSvc.MigrateLegacy();
            var designContainer = Path.Combine(settings, "dsg.stc");
            if (File.Exists(designContainer))
                Add("design-files", "designs/dsg.stc",
                    File.ReadAllBytes(designContainer));
            // The barcode designer's working file lives in Settings
            // itself, not under Designs (stage 5 residual): without
            // it a clean-device restore loses the working label
            // design. The legacy roaming copy is the fallback.
            var barcodeCfg = Path.Combine(settings, "bcd.stc");
            if (!File.Exists(barcodeCfg)
                && File.Exists(Path.Combine(settings, "barcode-design.cfg")))
                barcodeCfg = Path.Combine(settings, "barcode-design.cfg");
            if (!File.Exists(barcodeCfg))
            {
                var legacy = Path.Combine(
                    Environment.GetFolderPath(
                        Environment.SpecialFolder.ApplicationData),
                    "ShouTech", "barcode-design.cfg");
                if (File.Exists(legacy))
                    barcodeCfg = legacy;
            }
            if (File.Exists(barcodeCfg))
                Add("design-files", "settings/barcode-design.cfg",
                    File.ReadAllBytes(barcodeCfg));
        }

        // Legacy external item files (stage 5 residual): items rows
        // whose image/attachment is a machine path outside the
        // database (no image_data blob) would restore as dangling
        // pointers. Embed each distinct existing file once, keyed
        // by content hash; restore rewrites the row path to the
        // restored copy. Missing or oversized files are declared
        // exclusions in the signed manifest, never silent losses.
        if (tables.TryGetValue("items", out var itemRows))
        {
            const long maxExternalBytes = 25L * 1024 * 1024;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var missing = 0;
            var oversized = 0;
            foreach (var row in itemRows)
            {
                foreach (var column in new[]
                         { "image_path", "image_path2", "attachment_path" })
                {
                    if (!row.TryGetValue(column, out var cell)
                        || cell.ValueKind != JsonValueKind.String)
                        continue;
                    var original = cell.GetString();
                    if (string.IsNullOrWhiteSpace(original)
                        || !seen.Add(original))
                        continue;
                    if (!File.Exists(original))
                    {
                        missing++;
                        continue;
                    }
                    var info = new FileInfo(original);
                    if (info.Length > maxExternalBytes)
                    {
                        oversized++;
                        continue;
                    }
                    var bytes = File.ReadAllBytes(original);
                    var hash = Convert.ToHexString(SHA256.HashData(bytes))
                        .ToLowerInvariant();
                    var ext = Path.GetExtension(original).ToLowerInvariant();
                    if (ext.Length > 10
                        || ext.Any(ch => !char.IsAsciiLetterOrDigit(ch)
                                         && ch != '.'))
                        ext = ".bin";
                    Add("external-item-files",
                        "external/" + hash + ext, bytes, original);
                }
            }
            if (missing > 0)
                exclusions.Add(
                    $"external-item-files-missing ({missing} referenced " +
                    "file(s) not found on the source machine)");
            if (oversized > 0)
                exclusions.Add(
                    $"external-item-files-oversized ({oversized} file(s) " +
                    "over 25 MB; copy manually)");
        }
        return files;
    }

    private static byte[] DecodeSteiFile(SteiFile file)
    {
        var relative = (file.RelativePath ?? string.Empty).Replace('\\', '/');
        var allowed = relative.StartsWith("preferences/", StringComparison.Ordinal)
            || relative.StartsWith("designs/", StringComparison.Ordinal)
            || relative.StartsWith("external/", StringComparison.Ordinal)
            || string.Equals(relative, "settings/barcode-design.cfg", StringComparison.Ordinal)
            || string.Equals(relative, "registry/company-record.json", StringComparison.Ordinal);
        if (!allowed || relative.Contains("..", StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
            throw new InvalidDataException($"Invalid backup file entry '{file.RelativePath}'.");
        var bytes = Convert.FromBase64String(file.ContentBase64);
        var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (bytes.LongLength != file.ByteLength
            || !string.Equals(actual, file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(
                $"Backup file '{file.RelativePath}' failed its integrity check on restore.");
        return bytes;
    }

    private static void ValidateSteiFiles(List<SteiFile> files)
    {
        foreach (var file in files)
            _ = DecodeSteiFile(file);
    }

    /// <summary>Stages external-store files for the restore boundary,
    /// reusing the attachment compensating file transaction. The
    /// registry record is merged into the encrypted company index preserving the
    /// target machine's database path/provider/connection fields.</summary>
    private static AttachmentStage StageSteiFiles(List<SteiFile> files)
    {
        var stage = new AttachmentStage();
        try
        {
            foreach (var file in files)
            {
                var bytes = DecodeSteiFile(file);
                var relative = file.RelativePath.Replace('\\', '/');
                string target;
                if (relative.StartsWith("preferences/", StringComparison.Ordinal))
                    // Legacy backup entry: preferences now live in
                    // the database tables restored above; never
                    // resurrect a plaintext preference file.
                    continue;
                else if (relative == "designs/dsg.stc")
                    target = Path.Combine(AppPaths.Settings, "dsg.stc");
                else if (relative.StartsWith("designs/", StringComparison.Ordinal))
                {
                    // Legacy per-window folder entry: into the
                    // opaque container, never back to visible folders.
                    DesignFolderSvc.ImportLegacyEntry(relative, bytes);
                    continue;
                }
                else if (relative == "settings/barcode-design.cfg")
                    target = Path.Combine(AppPaths.Settings, "bcd.stc");
                else if (relative.StartsWith("external/", StringComparison.Ordinal))
                    target = Path.Combine(AppPaths.Data,
                        "ext-" + Path.GetFileName(relative));
                else if (relative == "registry/company-record.json")
                {
                    target = AppPaths.CompaniesIndex;
                    bytes = MergeRegistryRecord(bytes);
                }
                else
                    throw new InvalidDataException($"Invalid backup file entry '{file.RelativePath}'.");
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (File.Exists(target)
                    && File.ReadAllBytes(target).AsSpan().SequenceEqual(bytes))
                    continue;
                var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, bytes);
                stage.Add(temp, target);
            }
            return stage;
        }
        catch
        {
            stage.Rollback();
            throw;
        }
    }

    /// <summary>Rewrites restored items image/attachment paths from
    /// the source machine path to the embedded copy restored under
    /// Data ext- files. Exact-value match on the three path
    /// columns; a path shared by several rows/companies points at
    /// the same content-addressed copy, which is correct.</summary>
    private static async Task RewriteExternalItemPathsAsync(
        DbConnection db, DbTransaction tx, List<SteiFile> files,
        CancellationToken ct)
    {
        foreach (var file in files)
        {
            var relative = file.RelativePath.Replace('\\', '/');
            if (!relative.StartsWith("external/", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(file.OriginalPath))
                continue;
            var restored = Path.Combine(AppPaths.Data,
                "ext-" + Path.GetFileName(relative));
            foreach (var column in new[]
                     { "image_path", "image_path2", "attachment_path" })
            {
                await using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    $"UPDATE items SET {column} = @restored " +
                    $"WHERE {column} = @original";
                AddParameter(cmd, "@restored", restored);
                AddParameter(cmd, "@original", file.OriginalPath);
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
    }

    private static byte[] MergeRegistryRecord(byte[] backupRecordJson)
    {
        var incoming = JsonSerializer.Deserialize<StoredCoRec>(
            backupRecordJson, JsonDefs.AppSetngRead)
            ?? throw new InvalidDataException("The backup company registry record is invalid.");
        var file = new StoredCoFile();
        if (File.Exists(AppPaths.CompaniesIndex))
        {
            try
            {
                file = CoLocalStore.ReadIndexFile(AppPaths.CompaniesIndex);
            }
            catch (Exception ex)
            {
                AppHost.Logging?.LogError("SteiSvc.MergeRegistryRecord",
                    "Existing company registry could not be read; it will be rebuilt with the restored company", ex);
                file = new StoredCoFile();
            }
        }
        var existing = file.Companies.FirstOrDefault(c =>
            string.Equals(c.Code, incoming.Code, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            // Target machine facts survive: where its database lives
            // and how it connects. Everything else (profile, local
            // admin hash, backup schedule) returns to the backup.
            incoming.CompanyId = existing.CompanyId;
            incoming.DbPath = existing.DbPath;
            incoming.AltDbPath = existing.AltDbPath;
            incoming.DatabaseProvider = existing.DatabaseProvider;
            incoming.PgHost = existing.PgHost;
            incoming.PgPort = existing.PgPort;
            incoming.PgDatabase = existing.PgDatabase;
            incoming.PgUsername = existing.PgUsername;
            incoming.PgPasswordProtected = existing.PgPasswordProtected;
            incoming.PgBundled = existing.PgBundled;
            incoming.Enabled = true;
            file.Companies.Remove(existing);
        }
        file.Companies.Add(incoming);
        return CoLocalStore.EncryptIndex(file);
    }

    // Attachments live inside the company folder:
    // Data\<CompanyName>\att\<storage-key> (owner 2026-12-30).
    private static string AttachmentFolderFor(Guid companyId)
        => CoLocalStore.CompanyFolderFor(companyId) is { } dir
            ? Path.Combine(dir, "att")
            : Path.Combine(AppPaths.Data, "Attachments",
                companyId.ToString("N"));

    private static string LegacyAttachmentRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShouTech", "Attachments");

    private static List<SteiAttachment> CollectAttachments(
        Dictionary<string, List<Dictionary<string, JsonElement>>> tables)
    {
        var result = new List<SteiAttachment>();
        if (!tables.TryGetValue("purchase_document_attachments", out var rows))
            return result;
        string? Cell(Dictionary<string, JsonElement> row, string name)
            => row.TryGetValue(name, out var v) && v.ValueKind != JsonValueKind.Null
                ? v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString() : null;
        foreach (var row in rows)
        {
            var key = Cell(row, "storage_key");
            var company = Cell(row, "company_id");
            var sha = Cell(row, "sha256");
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(company)
                || key.Length != 32 || key.Any(c => !Uri.IsHexDigit(c))
                || !Guid.TryParse(company, out var companyGuid))
                continue;
            if (Guid.TryParse(AppState.CurrentUser?.CompanyId, out var activeCompany)
                && companyGuid != activeCompany)
                throw new InvalidDataException(
                    "Attachment metadata belongs to another company; backup refused rather than exporting it.");
            var deleted = Cell(row, "is_deleted") is "1" or "True" or "true";
            var path = Path.Combine(AttachmentFolderFor(companyGuid), key);
            if (!File.Exists(path))
            {
                var legacy = Path.Combine(LegacyAttachmentRoot,
                    companyGuid.ToString("N"), key);
                if (File.Exists(legacy)) path = legacy;
            }
            if (!File.Exists(path))
            {
                if (!deleted)
                    throw new InvalidDataException(
                        $"Attachment '{key}' metadata exists but its file is missing; backup refused rather than producing a restore with dangling attachments.");
                continue;
            }
            var bytes = File.ReadAllBytes(path);
            var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (!string.IsNullOrWhiteSpace(sha) && !string.Equals(actual, sha, StringComparison.OrdinalIgnoreCase))
            {
                if (!deleted)
                    throw new InvalidDataException(
                        $"Attachment '{key}' failed its integrity check; backup refused.");
                continue;
            }
            result.Add(new SteiAttachment
            {
                CompanyId = companyGuid.ToString("D"), StorageKey = key,
                Sha256 = actual, ByteLength = bytes.LongLength,
                ContentBase64 = Convert.ToBase64String(bytes)
            });
        }
        return result;
    }

    /// <summary>Hash/length/key validation of package attachments
    /// without writing anything (simulation + restore drill).</summary>
    private static void ValidateAttachments(List<SteiAttachment> attachments)
    {
        foreach (var att in attachments)
            _ = DecodeAttachment(att);
    }

    private static byte[] DecodeAttachment(SteiAttachment att)
    {
        if (att.StorageKey.Length != 32 || att.StorageKey.Any(c => !Uri.IsHexDigit(c))
            || !Guid.TryParse(att.CompanyId, out _))
            throw new InvalidDataException("Invalid attachment entry in package.");
        var bytes = Convert.FromBase64String(att.ContentBase64);
        var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (bytes.LongLength != att.ByteLength
            || !string.Equals(actual, att.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"Attachment '{att.StorageKey}' failed its integrity check on restore.");
        return bytes;
    }

    /// <summary>
    /// Stages package attachments for the restore transaction: bytes
    /// are verified and written to temp files in the TARGET company's
    /// attachment folder (the active company the metadata rows were
    /// remapped to — never the source company's folder, which may not
    /// exist or may belong to a different company here).
    /// <see cref="AttachmentStage.Apply"/> swaps them in, keeping a
    /// backup of every replaced file; the caller commits the
    /// database transaction and then the stage, or rolls both back.
    /// </summary>
    private static AttachmentStage StageAttachments(
        List<SteiAttachment> attachments, SteiManifest manifest)
    {
        var targetCompany = Guid.TryParse(AppState.CurrentUser?.CompanyId, out var active)
            ? active
            : Guid.TryParse(manifest.SourceCompanyId, out var source)
                ? source
                : throw new InvalidDataException(
                    "Restore cannot place attachments without an active company identity.");
        var folder = AttachmentFolderFor(targetCompany);
        Directory.CreateDirectory(folder);
        var stage = new AttachmentStage();
        try
        {
            foreach (var att in attachments)
            {
                var bytes = DecodeAttachment(att);
                var target = Path.Combine(folder, att.StorageKey);
                if (File.Exists(target)
                    && string.Equals(
                        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target))).ToLowerInvariant(),
                        att.Sha256, StringComparison.OrdinalIgnoreCase))
                    continue;
                var temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllBytes(temp, bytes);
                stage.Add(temp, target);
            }
            return stage;
        }
        catch
        {
            stage.Rollback();
            throw;
        }
    }

    /// <summary>Compensating file transaction for staged
    /// attachments: Apply swaps temp files over targets (backing up
    /// replaced files), Commit drops the backups, Rollback restores
    /// backups and removes files the restore created.</summary>
    private sealed class AttachmentStage
    {
        private readonly List<(string Temp, string Target, string? Backup, bool Applied)> _items = new();

        public void Add(string temp, string target) => _items.Add((temp, target, null, false));

        public void Apply()
        {
            for (var i = 0; i < _items.Count; i++)
            {
                var (temp, target, _, _) = _items[i];
                string? backup = null;
                if (File.Exists(target))
                {
                    backup = target + "." + Guid.NewGuid().ToString("N") + ".bak";
                    File.Move(target, backup);
                }
                try
                {
                    File.Move(temp, target);
                }
                catch
                {
                    if (backup is not null && !File.Exists(target))
                        File.Move(backup, target);
                    throw;
                }
                _items[i] = (temp, target, backup, true);
            }
        }

        public void Commit()
        {
            foreach (var (temp, _, backup, _) in _items)
            {
                if (File.Exists(temp)) File.Delete(temp);
                if (backup is not null && File.Exists(backup)) File.Delete(backup);
            }
            _items.Clear();
        }

        public void Rollback()
        {
            foreach (var (temp, target, backup, applied) in _items.AsEnumerable().Reverse())
            {
                try
                {
                    if (File.Exists(temp)) File.Delete(temp);
                    if (applied && File.Exists(target)) File.Delete(target);
                    if (backup is not null && File.Exists(backup))
                        File.Move(backup, target, overwrite: true);
                }
                catch (Exception ex)
                {
                    AppHost.Logging?.LogError("SteiSvc.AttachmentStage.Rollback",
                        $"Attachment rollback failed for '{target}'", ex);
                }
            }
            _items.Clear();
        }
    }

    private static void ValidateImportedInvoiceTotal(
        string tableName,
        IReadOnlyDictionary<string, JsonElement> row)
    {
        if (!tableName.Equals("sales_documents", StringComparison.OrdinalIgnoreCase)
            && !tableName.Equals("purchase_documents", StringComparison.OrdinalIgnoreCase))
            return;

        JsonElement? Value(string column)
        {
            foreach (var pair in row)
                if (pair.Key.Equals(column, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            return null;
        }

        var kindElement = Value("doc_kind");
        var kind = kindElement is { ValueKind: JsonValueKind.String }
            ? kindElement.Value.GetString()
            : null;
        if (!InvoiceTotalGuard.RequiresPositiveTotal(kind))
            return;

        var totalElement = Value("grand_total")
            ?? throw new InvalidDataException(
                $"Imported financial invoice in {tableName} has no grand_total.");
        decimal total;
        if (totalElement.ValueKind == JsonValueKind.Number
            && totalElement.TryGetDecimal(out var numericTotal))
            total = numericTotal;
        else if (totalElement.ValueKind == JsonValueKind.String
            && decimal.TryParse(totalElement.GetString(), NumberStyles.Number,
                CultureInfo.InvariantCulture, out var textTotal))
            total = textTotal;
        else
            throw new InvalidDataException(
                $"Imported financial invoice in {tableName} has an invalid grand_total.");

        var docNoElement = Value("doc_no");
        var docNo = docNoElement is { ValueKind: JsonValueKind.String }
            ? docNoElement.Value.GetString()
            : null;
        InvoiceTotalGuard.RequirePositiveTotal(kind, total, docNo);
    }

    private static bool IsForeignKeyViolation(Exception ex) =>
        ex is PostgresException pg && pg.SqlState == "23503"
        || ex.Message.Contains("FOREIGN KEY constraint failed", StringComparison.OrdinalIgnoreCase)
        || ex.Message.Contains("violates foreign key constraint", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Orders package tables so that referenced (parent) tables are inserted
    /// before the tables that reference them, using the target database's
    /// own foreign-key metadata. Self-references are ignored here — the
    /// multi-pass inserter resolves them. Alphabetical tie-breaks keep the
    /// order deterministic; a dependency cycle falls back to alphabetical
    /// order for the remaining tables.
    /// </summary>
    private static async Task<List<string>> OrderTablesForImportAsync(DbConnection db, string provider, IEnumerable<string> packageTables, CancellationToken ct)
    {
        var tables = packageTables.ToList();
        var inPackage = new HashSet<string>(tables, StringComparer.OrdinalIgnoreCase);
        var parents = tables.ToDictionary(
            t => t,
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);

        if (DatabaseRuntime.IsSqlite(provider))
        {
            foreach (var table in tables)
            {
                await using var cmd = db.CreateCommand();
                cmd.CommandText = $"PRAGMA foreign_key_list({Quote(table)});";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    // foreign_key_list columns: id, seq, table, from, to, ...
                    var parent = reader.GetString(2);
                    if (inPackage.Contains(parent) && !string.Equals(parent, table, StringComparison.OrdinalIgnoreCase))
                        parents[table].Add(parent);
                }
            }
        }
        else if (DatabaseRuntime.IsPostgreSql(provider))
        {
            await using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT tc.table_name, ccu.table_name
                FROM information_schema.table_constraints tc
                JOIN information_schema.constraint_column_usage ccu
                  ON ccu.constraint_schema = tc.constraint_schema
                 AND ccu.constraint_name = tc.constraint_name
                WHERE tc.constraint_type = 'FOREIGN KEY' AND tc.table_schema = 'public';
                """;
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                var child = reader.GetString(0);
                var parent = reader.GetString(1);
                if (parents.TryGetValue(child, out var set) && inPackage.Contains(parent) &&
                    !string.Equals(parent, child, StringComparison.OrdinalIgnoreCase))
                    set.Add(parent);
            }
        }

        var ordered = new List<string>();
        var remaining = new HashSet<string>(tables, StringComparer.OrdinalIgnoreCase);
        while (remaining.Count > 0)
        {
            var ready = remaining
                .Where(t => parents[t].All(p => !remaining.Contains(p)))
                .OrderBy(t => t, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (ready.Count == 0)
            {
                // Dependency cycle between distinct tables (not present in
                // this schema): emit one table alphabetically and continue;
                // the multi-pass inserter resolves what it can.
                ready = remaining.OrderBy(t => t, StringComparer.OrdinalIgnoreCase).Take(1).ToList();
            }
            foreach (var t in ready)
            {
                ordered.Add(t);
                remaining.Remove(t);
            }
        }
        return ordered;
    }

    /// <summary>
    /// Suspends the journal posting-guard triggers for the import
    /// transaction (see the call site for the rationale). SQLite: captures
    /// each trigger's definition and drops it; the definitions are returned
    /// for restoration. PostgreSQL: DISABLE TRIGGER USER on journal_entries.
    /// </summary>
    private static async Task<List<(string Name, string Sql)>> SuspendJournalPostingTriggersAsync(DbConnection db, DbTransaction tx, string provider, CancellationToken ct)
    {
        var suspended = new List<(string Name, string Sql)>();
        if (DatabaseRuntime.IsSqlite(provider))
        {
            await using (var cmd = db.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT name, sql FROM sqlite_master WHERE type='trigger' AND tbl_name='journal_entries' AND sql IS NOT NULL;";
                await using var reader = await cmd.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    suspended.Add((reader.GetString(0), reader.GetString(1)));
            }
            foreach (var (name, _) in suspended)
            {
                await using var drop = db.CreateCommand();
                drop.Transaction = tx;
                drop.CommandText = $"DROP TRIGGER IF EXISTS {Quote(name)};";
                await drop.ExecuteNonQueryAsync(ct);
            }
        }
        else if (DatabaseRuntime.IsPostgreSql(provider))
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "ALTER TABLE \"journal_entries\" DISABLE TRIGGER USER;";
            await cmd.ExecuteNonQueryAsync(ct);
        }
        return suspended;
    }

    /// <summary>Restores the triggers suspended by <see cref="SuspendJournalPostingTriggersAsync"/>.</summary>
    private static async Task RestoreJournalPostingTriggersAsync(DbConnection db, DbTransaction tx, string provider, List<(string Name, string Sql)> suspended, CancellationToken ct)
    {
        if (DatabaseRuntime.IsSqlite(provider))
        {
            foreach (var (_, sql) in suspended)
            {
                await using var cmd = db.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                await cmd.ExecuteNonQueryAsync(ct);
            }
        }
        else if (DatabaseRuntime.IsPostgreSql(provider))
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "ALTER TABLE \"journal_entries\" ENABLE TRIGGER USER;";
            await cmd.ExecuteNonQueryAsync(ct);
        }
    }

    internal static SteiManifest BuildManifest(string provider)
    {
        var now = AppClock.LocalNowOffset;
        var user = AppState.CurrentUser;
        return new SteiManifest
        {
            ExportedAtUtc = AppClock.UtcNowOffset.ToString("O"),
            ExportedLocal = now.ToString("O"),
            ExportedByUserId = user?.Id ?? "",
            ExportedByUserName = !string.IsNullOrWhiteSpace(user?.FullName) ? user!.FullName : user?.Username ?? Environment.UserName,
            SourceCompanyId = user?.CompanyId ?? "",
            SourceCompanyCode = AppState.CurrentCompanyCode ?? "",
            // Plain state, not CurrentCompanyDisplayName: the backup
            // service must not pull the WPF shell (App.CurrentLanguageCode)
            // into a headless export.
            SourceCompanyName = AppState.CurrentCompanyNameEn
                ?? AppState.CurrentCompanyName
                ?? AppState.CurrentCompanyCode
                ?? string.Empty,
            SourceDatabaseName = GetDatabaseName(provider),
            SourceDatabaseProvider = provider,
            TargetDatabaseName = GetDatabaseName(provider),
            TargetDatabaseProvider = provider,
            ApplicationVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "",
            DataScope = "CompanyData"
        };
    }

    private static byte[] BuildSignatureData(SteiManifest manifest, byte[] payload)
    {
        var original = manifest.Signature;
        manifest.Signature = "";
        var json = SteiCrypto.Serialize(manifest);
        manifest.Signature = original;
        return SHA256.HashData(json.Concat(SHA256.HashData(payload)).ToArray());
    }

    private static async Task WriteContainerAsync(string path, SteiManifest manifest, byte[] cipher, byte[] tag, byte[] publicKey, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true);
        await WriteTextAsync(zip, "manifest.json", JsonSerializer.Serialize(manifest, ManifestJsonOptions), ct);
        await WriteBytesAsync(zip, "payload.bin", cipher, ct);
        await WriteBytesAsync(zip, "payload.tag", tag, ct);
        await WriteBytesAsync(zip, "signing-public.key", publicKey, ct);
        await WriteTextAsync(zip, "format.txt", Magic, ct);
    }

    private static async Task<(SteiManifest Manifest, byte[] Cipher, byte[] Tag, byte[] PublicKey)> ReadContainerAsync(
        string path, CancellationToken ct, bool allowTemporaryExtension = false)
	{
		var ext = Path.GetExtension(path);
        var isCreatedBackupTemporary = allowTemporaryExtension
            && path.EndsWith(".stb.tmp", StringComparison.OrdinalIgnoreCase);
		if (!isCreatedBackupTemporary
            && !string.Equals(ext, ".stei", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(ext, ".stb", StringComparison.OrdinalIgnoreCase))
        throw new InvalidDataException(
            "Only .stei or .stb files are accepted by the ShouTech data exchange engine.");

    using var zip = ZipFile.OpenRead(path);
        var format = await ReadTextAsync(zip, "format.txt", ct);
        if (!string.Equals(format, Magic, StringComparison.Ordinal))
            throw new InvalidDataException("The selected file is not a valid ShouTech STEI package.");
        var manifest = JsonSerializer.Deserialize<SteiManifest>(await ReadTextAsync(zip, "manifest.json", ct)) ?? throw new InvalidDataException("Missing STEI manifest.");
        return (manifest, await ReadBytesAsync(zip, "payload.bin", ct), await ReadBytesAsync(zip, "payload.tag", ct), await ReadBytesAsync(zip, "signing-public.key", ct));
    }

    private static void ValidateManifest(SteiManifest m)
    {
        if (!string.Equals(m.Format, "SHOUTECH-STEI", StringComparison.Ordinal)) throw new InvalidDataException("Invalid STEI format.");
        if (m.FormatVersion != 1) throw new InvalidDataException($"Unsupported STEI format version: {m.FormatVersion}.");
        if (m.SchemaVersion != 1) throw new InvalidDataException($"Unsupported STEI schema version: {m.SchemaVersion}.");
        if (!string.Equals(m.EncryptionAlgorithm, "AES-256-GCM", StringComparison.Ordinal)) throw new CryptographicException("Unsupported STEI encryption.");
        if (!string.Equals(m.SignatureAlgorithm, "RSA-PSS-SHA256", StringComparison.Ordinal)) throw new CryptographicException("Unsupported STEI signature algorithm.");
    }


    /// <summary>Test seam: overrides the pinned-fingerprint trust
    /// file location. Null in production.</summary>
    internal static string? TrustedKeysPathOverride { get; set; }

    internal static string TrustedKeysPath =>
        TrustedKeysPathOverride ?? Path.Combine(AppPaths.Settings, "stei-trusted-keys.txt");

    /// <summary>
    /// The trust anchor for STEI signatures. The package carries
    /// its own public key, so signature verification against that
    /// key alone accepts any self-signed handcrafted package. A
    /// package is accepted only when its signing fingerprint is
    /// trusted outside the package: this installation's own
    /// signing key (same-machine export/backup/restore), or a
    /// fingerprint pinned by an administrator in
    /// Settings/stei-trusted-keys.txt (one hex SHA-256 fingerprint
    /// per line, '#' comments) after verifying it out-of-band
    /// with the exporting installation. Anything else is refused
    /// before decryption.
    /// </summary>
    internal static void RequireTrustedSigningKey(string fingerprint)
    {
        var normalized = NormalizeFingerprint(fingerprint);
        if (normalized.Length == 0)
            throw new CryptographicException("The STEI package carries no signing key fingerprint.");
        if (TrustedSigningFingerprints().Contains(normalized))
            return;
        _ = SecurityAuditLog.WriteAsync(
            AppState.CurrentCompanyCode ?? string.Empty,
            AppState.CurrentUser?.Id, DataExchangeGuard.CurrentUserName(),
            SecurityAuditLog.DataImportDenied,
            $"operation=STEI package | untrusted signing key fingerprint={normalized} refused (self-signed packages are not accepted)");
        throw new CryptographicException(
            $"The STEI package was signed with an untrusted key (fingerprint {normalized}). "
            + "A package cannot vouch for its own signing key, so self-signed packages are refused. "
            + "Import it on the installation that exported it, or verify the fingerprint with that installation "
            + $"out-of-band and pin it in '{TrustedKeysPath}' (one fingerprint per line), then retry.");
    }

    internal static HashSet<string> TrustedSigningFingerprints()
    {
        var trusted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var local = SteiCrypto.LoadSigningKey();
            trusted.Add(NormalizeFingerprint(
                SteiCrypto.Fingerprint(SteiCrypto.ExportPublicKey(local))));
        }
        catch (Exception ex)
        {
            // No usable local key (e.g. DPAPI unavailable): pinned
            // fingerprints can still authorize a package; without
            // either, import fails closed in the caller.
            AppHost.Logging?.LogError("SteiSvc.TrustedSigningFingerprints",
                "Local STEI signing key could not be loaded for trust verification", ex);
        }
        try
        {
            if (File.Exists(TrustedKeysPath))
                foreach (var line in File.ReadAllLines(TrustedKeysPath))
                {
                    var entry = line.Split('#')[0].Trim();
                    if (entry.Length > 0)
                        trusted.Add(NormalizeFingerprint(entry));
                }
        }
        catch (Exception ex)
        {
            AppHost.Logging?.LogError("SteiSvc.TrustedSigningFingerprints",
                "STEI trusted-keys file could not be read", ex);
        }
        return trusted;
    }

    private static string NormalizeFingerprint(string? fingerprint)
        => new((fingerprint ?? string.Empty)
            .Where(Uri.IsHexDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>
    /// Completeness validation for a full company package, run
    /// before any row is written. Direct row insertion bypasses
    /// the posting engines, so the package must prove the
    /// companions posting would have produced:
    ///   * every posted/reversed journal entry has lines and
    ///     balances (debit = credit &gt; 0); no orphan journal lines;
    ///   * every posted financial document (SAL/INV/POS/SRT,
    ///     PUR/PRT) has lines, a linked posted balanced journal
    ///     entry, a party-ledger row on the correct side when it
    ///     names a party, and stock movements for stocked
    ///     items on its lines (service/non-stock lines need
    ///     none);
    ///   * posted stock documents (ENT/EXT/OPN, which have no GL
    ///     by design) have lines and stock movements.
    /// Draft documents need no companions — posting them in the
    /// application creates the companions through the engines.
    /// Returns one problem string per defect; empty = complete.
    /// </summary>
    internal static List<string> ValidateCompanyPackageCompleteness(
        IReadOnlyDictionary<string, List<Dictionary<string, JsonElement>>> tables)
    {
        var problems = new List<string>();
        List<Dictionary<string, JsonElement>> Rows(string table) =>
            tables.TryGetValue(table, out var rows) ? rows : new();

        static JsonElement? Cell(IReadOnlyDictionary<string, JsonElement> row, string column)
        {
            foreach (var pair in row)
                if (string.Equals(pair.Key, column, StringComparison.OrdinalIgnoreCase))
                    return pair.Value;
            return null;
        }
        static string? Text(IReadOnlyDictionary<string, JsonElement> row, string column)
        {
            var value = Cell(row, column);
            return value is null || value.Value.ValueKind == JsonValueKind.Null
                ? null
                : value.Value.ValueKind == JsonValueKind.String
                    ? value.Value.GetString()
                    : value.Value.ToString();
        }
        static decimal Amount(IReadOnlyDictionary<string, JsonElement> row, string column)
        {
            var value = Cell(row, column);
            if (value is null) return 0m;
            if (value.Value.ValueKind == JsonValueKind.Number
                && value.Value.TryGetDecimal(out var number)) return number;
            return value.Value.ValueKind == JsonValueKind.String
                && decimal.TryParse(value.Value.GetString(), NumberStyles.Number,
                    CultureInfo.InvariantCulture, out var text) ? text : 0m;
        }
        static bool Deleted(IReadOnlyDictionary<string, JsonElement> row)
            => Text(row, "is_deleted") is "1" or "True" or "true";

        // ---- journal integrity ----------------------------------
        var journalLines = Rows("journal_entry_lines")
            .GroupBy(row => Text(row, "journal_entry_id") ?? string.Empty,
                StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var journalById = new Dictionary<string, Dictionary<string, JsonElement>>(
            StringComparer.OrdinalIgnoreCase);
        var balancedPostedJournals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Rows("journal_entries"))
        {
            var id = Text(entry, "journal_entry_id") ?? string.Empty;
            if (id.Length > 0) journalById[id] = entry;
            var status = Text(entry, "status");
            if (status is not ("1" or "2")) continue; // draft: no lines required yet
            if (!journalLines.TryGetValue(id, out var lines) || lines.Count == 0)
            {
                problems.Add($"Journal entry '{id}' is posted but the package carries no journal_entry_lines for it.");
                continue;
            }
            var debit = lines.Sum(line => Amount(line, "debit"));
            var credit = lines.Sum(line => Amount(line, "credit"));
            if (debit <= 0m || Math.Abs(debit - credit) > 0.005m)
                problems.Add($"Journal entry '{id}' does not balance in the package (debit {debit:N2}, credit {credit:N2}).");
            else if (status == "1")
                balancedPostedJournals.Add(id);
        }
        foreach (var orphanId in journalLines.Keys.Where(id => !journalById.ContainsKey(id)))
            problems.Add($"journal_entry_lines reference journal entry '{orphanId}', which is not in the package.");

        bool HasLinkedJournal(string docId, string docNo, string kind, string? journalDocNo)
        {
            foreach (var entry in Rows("journal_entries"))
            {
                var id = Text(entry, "journal_entry_id") ?? string.Empty;
                if (!balancedPostedJournals.Contains(id)) continue;
                var sourceId = Text(entry, "source_doc_id");
                var sourceNo = Text(entry, "source_doc_no");
                var sourceType = Text(entry, "source_doc_type");
                if (string.Equals(sourceId, docId, StringComparison.OrdinalIgnoreCase)
                    && (string.Equals(sourceNo, docNo, StringComparison.OrdinalIgnoreCase)
                        || KindAliases(kind).Contains(sourceType ?? string.Empty)))
                    return true;
                if (!string.IsNullOrWhiteSpace(journalDocNo)
                    && (string.Equals(Text(entry, "document_number"), journalDocNo, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(sourceNo, journalDocNo, StringComparison.OrdinalIgnoreCase)))
                    return true;
            }
            return false;
        }

        static HashSet<string> KindAliases(string kind) => kind.ToUpperInvariant() switch
        {
            "SAL" or "INV" => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "SAL", "INV" },
            _ => new HashSet<string>(StringComparer.OrdinalIgnoreCase) { kind }
        };

        // ---- items / stock movements ------------------------
        var items = new Dictionary<string, Dictionary<string, JsonElement>>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var item in Rows("items"))
        {
            var id = Text(item, "item_id") ?? Text(item, "id");
            if (!string.IsNullOrWhiteSpace(id)) items[id] = item;
        }
        var movementDocs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in new[] { "item_stock_movements", "stock_movements" })
            foreach (var movement in Rows(table))
            {
                if (Deleted(movement)) continue;
                var docNo = Text(movement, "document_no");
                if (!string.IsNullOrWhiteSpace(docNo)) movementDocs.Add(docNo);
            }

        bool LineNeedsStock(Dictionary<string, JsonElement> line, string docLabel)
        {
            var itemId = Text(line, "item_id");
            if (string.IsNullOrWhiteSpace(itemId) || itemId == "0")
                return false;
            if (!items.TryGetValue(itemId, out var item))
            {
                problems.Add($"{docLabel} references item '{itemId}', which is not in the package.");
                return false;
            }
            var isService = Text(item, "is_service") is "1" or "True" or "true";
            var isStocked = Text(item, "is_stocked");
            return !isService && isStocked is not ("0" or "False" or "false");
        }

        // A receipt-matched purchase invoice (or delivery-matched
        // sales invoice) does not move stock itself: the linked
        // receipt/delivery document did, under ITS document number.
        // Accept movements carried by a document linked to this
        // one (document_links target, or a line's source_doc_id).
        bool HasLinkedStockMovements(
            string docId, string kind, List<Dictionary<string, JsonElement>> lines)
        {
            var docNoById = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var table in new[] { "sales_documents", "purchase_documents" })
                foreach (var row in Rows(table))
                {
                    var id = Text(row, "doc_id");
                    var no = Text(row, "doc_no");
                    if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(no))
                        docNoById[id] = no;
                }
            foreach (var link in Rows("document_links"))
            {
                if (!string.Equals(Text(link, "target_doc_id"), docId, StringComparison.OrdinalIgnoreCase)
                    || !KindAliases(kind).Contains(Text(link, "target_doc_kind") ?? string.Empty))
                    continue;
                var sourceId = Text(link, "source_doc_id");
                if (sourceId is not null
                    && docNoById.TryGetValue(sourceId, out var sourceNo)
                    && movementDocs.Contains(sourceNo))
                    return true;
            }
            foreach (var line in lines)
            {
                var sourceId = Text(line, "source_doc_id");
                if (!string.IsNullOrWhiteSpace(sourceId)
                    && docNoById.TryGetValue(sourceId, out var sourceNo)
                    && movementDocs.Contains(sourceNo))
                    return true;
            }
            return false;
        }

        // ---- documents ------------------------------------------
        void ValidateDocuments(string table, string linesTable, bool salesSide)
        {
            var linesByDoc = Rows(linesTable)
                .GroupBy(row => Text(row, "doc_id") ?? string.Empty,
                    StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (var doc in Rows(table))
            {
                if (Deleted(doc)) continue;
                if (!string.Equals(Text(doc, "status"), "Posted", StringComparison.OrdinalIgnoreCase))
                    continue;
                var kind = (Text(doc, "doc_kind") ?? string.Empty).Trim().ToUpperInvariant();
                var docId = Text(doc, "doc_id") ?? string.Empty;
                var docNo = Text(doc, "doc_no") ?? docId;
                var label = $"Posted document '{docNo}' ({kind}) in {table}";
                var financial = salesSide
                    ? kind is "SAL" or "INV" or "POS" or "SRT"
                    : kind is "PUR" or "PRT";
                var stockOnly = kind is "ENT" or "EXT" or "OPN";
                if (!financial && !stockOnly) continue;

                if (!linesByDoc.TryGetValue(docId, out var lines) || lines.Count == 0)
                {
                    problems.Add($"{label} has no lines in {linesTable} in the package.");
                    continue;
                }
                if (lines.Any(line => LineNeedsStock(line, label))
                    && !movementDocs.Contains(docNo)
                    && !HasLinkedStockMovements(docId, kind, lines))
                    problems.Add($"{label} has stocked item lines but no stock movements in the package.");
                if (stockOnly) continue;

                // Legacy zero-total history (preserved by backup
                // restore) may have posted with no GL entry at all;
                // the positive-total rule now blocks creating it.
                if (Amount(doc, "grand_total") != 0m
                    && !HasLinkedJournal(docId, docNo, kind, Text(doc, "journal_doc_no")))
                    problems.Add($"{label} has no linked posted balanced journal entry in the package (GL companion missing).");

                var partyId = Text(doc, "party_id");
                var grandTotal = Amount(doc, "grand_total");
                var deliveryReturn = string.Equals(
                    Text(doc, "return_source_kind"), "DLV", StringComparison.OrdinalIgnoreCase);
                if (string.IsNullOrWhiteSpace(partyId) || partyId == "0"
                    || grandTotal == 0m || deliveryReturn)
                    continue;
                var debitSide = kind is "SAL" or "INV" or "POS" or "PRT";
                var expected = grandTotal - Amount(doc, "withholding_amount");
                var ledgerOk = Rows("party_ledger").Any(row =>
                    KindAliases(kind).Contains(Text(row, "doc_kind") ?? string.Empty)
                    && string.Equals(Text(row, "doc_id"), docId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(Text(row, "party_id"), partyId, StringComparison.OrdinalIgnoreCase)
                    && Math.Abs((debitSide ? Amount(row, "debit") : Amount(row, "credit"))
                                - expected) <= 0.01m);
                if (!ledgerOk)
                    problems.Add($"{label} has no party_ledger row for party '{partyId}' of {expected:N2} in the package (ledger companion missing).");
            }
        }
        ValidateDocuments("sales_documents", "sales_document_lines", salesSide: true);
        ValidateDocuments("purchase_documents", "purchase_document_lines", salesSide: false);
        return problems;
    }

    private static DbConnection CreateConnection(string provider, string connectionString)
        => DatabaseRuntime.IsSqlite(provider) ? new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString)) : new ShouTech.Infrastructure.GuardedPgConnection(connectionString);

    private static string GetDatabaseName(string provider)
    {
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (DatabaseRuntime.IsSqlite(provider)) return Path.GetFileName(DatabaseRuntime.GetSqliteDataSource(cs) ?? "-");
            if (DatabaseRuntime.IsPostgreSql(provider)) return new NpgsqlConnectionStringBuilder(cs).Database ?? "-";
        }
        catch (Exception ex) { AppHost.Logging?.LogError("SteiSvc", "Database name resolution failed", ex); }
        return "-";
    }

    private static async Task<List<string>> GetTablesAsync(DbConnection db, string provider, CancellationToken ct, DbTransaction? tx = null)
    {
        var sql = DatabaseRuntime.IsSqlite(provider)
            ? "SELECT name FROM sqlite_master WHERE type='table' AND name NOT LIKE 'sqlite_%' ORDER BY name;"
            : "SELECT table_name FROM information_schema.tables WHERE table_schema='public' AND table_type='BASE TABLE' ORDER BY table_name;";
        return await ReadSingleColumnAsync(db, sql, ct, tx);
    }

    private static async Task<List<string>> GetColumnsAsync(DbConnection db, string provider, string table, CancellationToken ct, DbTransaction? tx = null)
    {
        var sql = DatabaseRuntime.IsSqlite(provider)
            ? "PRAGMA table_info(\"" + table.Replace("\"", "\"\"") + "\");"
            : "SELECT column_name FROM information_schema.columns WHERE table_schema='public' AND table_name=@table ORDER BY ordinal_position;";
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        if (!DatabaseRuntime.IsSqlite(provider)) AddParameter(cmd, "@table", table);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var result = new List<string>();
        while (await reader.ReadAsync(ct)) result.Add(reader.GetString(DatabaseRuntime.IsSqlite(provider) ? 1 : 0));
        return result;
    }

    private static async Task<List<Dictionary<string, JsonElement>>> ReadRowsAsync(DbConnection db, string provider, string table, List<string> columns, IProgress<(long done, long total)>? progress, long done, CancellationToken ct, DbTransaction? tx = null, bool includeSecrets = false)
    {
        var qtable = Quote(table);
        var hasCompanyId = columns.Contains("company_id", StringComparer.OrdinalIgnoreCase);
        var hasCompanyCode = columns.Contains("company_code", StringComparer.OrdinalIgnoreCase);

        // Prefer company code from shell state; CompanyId on the user is often the same code.
        var codeValue = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(codeValue))
            codeValue = AppState.CurrentUser?.CompanyId?.Trim();
        var guidValue = AppState.CurrentUser?.CompanyId?.Trim();

        string where = "";
        if (hasCompanyCode && !hasCompanyId)
        {
            // Company_code-keyed tables (company_tax_settings,
            // company_tax_rules, tax_transactions, tax_programs,
            // stock_reservations, ...): previously unscoped, so EVERY
            // company's tax configuration and register traveled in
            // this company's package. Fail closed when the active
            // company code is unknown.
            where = string.IsNullOrWhiteSpace(codeValue)
                ? " WHERE 1 = 0"
                : " WHERE CAST(company_code AS TEXT)=@companyCode";
        }
        else if (hasCompanyId)
        {
            // CAST to text so INTEGER/TEXT company_id both match the active company code.
            if (!string.IsNullOrWhiteSpace(codeValue) && !string.IsNullOrWhiteSpace(guidValue) &&
                !string.Equals(codeValue, guidValue, StringComparison.OrdinalIgnoreCase))
            {
                where = " WHERE (CAST(company_id AS TEXT)=@companyCode OR CAST(company_id AS TEXT)=@companyGuid)";
            }
            else if (!string.IsNullOrWhiteSpace(codeValue))
            {
                where = " WHERE CAST(company_id AS TEXT)=@companyCode";
            }
            else if (!string.IsNullOrWhiteSpace(guidValue))
            {
                where = " WHERE CAST(company_id AS TEXT)=@companyGuid";
            }
            if (hasCompanyCode && where.Length > 0 && !string.IsNullOrWhiteSpace(codeValue))
            {
                // Both keys (einvoice_config): the row must belong to
                // this company by code too; a blank legacy code is
                // tolerated only when the id already matched.
                where += " AND (CAST(company_code AS TEXT)=@companyCode OR CAST(company_code AS TEXT)='')";
            }
            else if (hasCompanyCode && where.Length == 0)
            {
                where = string.IsNullOrWhiteSpace(codeValue)
                    ? " WHERE 1 = 0"
                    : " WHERE CAST(company_code AS TEXT)=@companyCode";
            }
        }

        // Deliberately NO fallback to an unfiltered read: when the company
        // filter matches zero rows, the active company simply has no rows in
        // this table. Re-reading without the filter (the previous behavior)
        // silently exported OTHER companies' rows into this company's
        // package whenever a table contained only foreign-company data —
        // a cross-company data leak that also made the package unimportable
        // (the leaked rows reference a company that does not exist in the
        // target database and fail its foreign keys).
        if (!hasCompanyId && !hasCompanyCode)
        {
            // Step 10: child tables without a company_id of their own
            // (document lines, journal lines, order lines, project
            // tasks, ...) are scoped THROUGH their parent: a line row
            // travels only when its parent document belongs to the
            // active company. Before, these tables traveled whole — the
            // other companies' lines leaked into the package and then
            // failed their foreign keys on import (their parents are
            // company-filtered out), rolling the whole import back.
            // Tables with no company-scoped parent are global reference
            // data and still travel whole.
            var childWhere = await BuildChildScopeWhereAsync(db, provider, table, guidValue, codeValue, ct, tx);
            if (childWhere != null)
                where = childWhere;
        }
        return await ExecuteSelectRowsAsync(db, qtable, where, guidValue, codeValue, progress, done, ct, tx, includeSecrets);
    }

    /// <summary>
    /// Builds a WHERE clause scoping a company-less child table through
    /// every single-column foreign key whose parent table carries a
    /// company_id. Returns null when the table has no such parent (a
    /// genuinely global table). The parameter names match
    /// <see cref="ExecuteSelectRowsAsync"/>'s binding convention.
    /// </summary>
    private static async Task<string?> BuildChildScopeWhereAsync(DbConnection db, string provider, string table, string? guidValue, string? codeValue, CancellationToken ct, DbTransaction? tx = null)
    {
        var foreignKeys = new List<(string From, string ParentTable, string ParentKey)>();
        if (DatabaseRuntime.IsSqlite(provider))
        {
            await using var cmd = db.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"PRAGMA foreign_key_list({Quote(table)});";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            var byId = new Dictionary<long, List<(string From, string ParentTable, string ParentKey)>>();
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetInt64(0);
                if (!byId.TryGetValue(id, out var group))
                    byId[id] = group = new List<(string, string, string)>();
                group.Add((reader.GetString(3), reader.GetString(2), reader.IsDBNull(4) ? "" : reader.GetString(4)));
            }
            foreach (var group in byId.Values)
                if (group.Count == 1 && !string.IsNullOrWhiteSpace(group[0].ParentKey))
                    foreignKeys.Add(group[0]);
        }
        else if (DatabaseRuntime.IsPostgreSql(provider))
        {
            await using var cmd = db.CreateCommand();
            cmd.CommandText = """
                SELECT kcu.column_name, ccu.table_name, ccu.column_name
                FROM information_schema.table_constraints tc
                JOIN information_schema.key_column_usage kcu
                  ON tc.constraint_name = kcu.constraint_name AND tc.table_schema = kcu.table_schema
                JOIN information_schema.constraint_column_usage ccu
                  ON ccu.constraint_schema = tc.constraint_schema AND ccu.constraint_name = tc.constraint_name
                WHERE tc.constraint_type = 'FOREIGN KEY' AND tc.table_schema = 'public' AND tc.table_name = @table;
                """;
            AddParameter(cmd, "@table", table);
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                foreignKeys.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2)));
        }

        var predicates = new List<string>();
        foreach (var (from, parentTable, parentKey) in foreignKeys)
        {
            if (string.Equals(parentTable, table, StringComparison.OrdinalIgnoreCase))
                continue;
            var parentColumns = await GetColumnsAsync(db, provider, parentTable, ct, tx);
            var parentHasId = parentColumns.Contains("company_id", StringComparer.OrdinalIgnoreCase);
            var parentHasCode = parentColumns.Contains("company_code", StringComparer.OrdinalIgnoreCase);
            if (!parentHasId && !parentHasCode)
                continue;
            var parentPredicate = "";
            if (parentHasCode && !parentHasId)
            {
                if (!string.IsNullOrWhiteSpace(codeValue))
                    parentPredicate = "CAST(company_code AS TEXT)=@companyCode";
            }
            else if (!string.IsNullOrWhiteSpace(codeValue) && !string.IsNullOrWhiteSpace(guidValue) &&
                !string.Equals(codeValue, guidValue, StringComparison.OrdinalIgnoreCase))
                parentPredicate = "(CAST(company_id AS TEXT)=@companyCode OR CAST(company_id AS TEXT)=@companyGuid)";
            else if (!string.IsNullOrWhiteSpace(codeValue))
                parentPredicate = "CAST(company_id AS TEXT)=@companyCode";
            else if (!string.IsNullOrWhiteSpace(guidValue))
                parentPredicate = "CAST(company_id AS TEXT)=@companyGuid";
            if (parentPredicate.Length == 0)
                continue;
            predicates.Add($"CAST({Quote(from)} AS TEXT) IN (SELECT CAST({Quote(parentKey)} AS TEXT) FROM {Quote(parentTable)} WHERE {parentPredicate})");
        }
        return predicates.Count == 0 ? null : " WHERE " + string.Join(" AND ", predicates);
    }

    private static async Task<List<Dictionary<string, JsonElement>>> ExecuteSelectRowsAsync(
        DbConnection db,
        string qtable,
        string where,
        string? guidValue,
        string? codeValue,
        IProgress<(long done, long total)>? progress,
        long done,
        CancellationToken ct,
        DbTransaction? tx = null,
        bool includeSecrets = false)
    {
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"SELECT * FROM {qtable}{where};";
        if (where.Contains("@companyGuid", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(guidValue))
            AddParameter(cmd, "@companyGuid", guidValue);
        if (where.Contains("@companyCode", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(codeValue))
            AddParameter(cmd, "@companyCode", codeValue);

        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var rows = new List<Dictionary<string, JsonElement>>();
        while (await reader.ReadAsync(ct))
        {
            var row = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < reader.FieldCount; i++)
                row[reader.GetName(i)] = IsSecretColumn(reader.GetName(i)) && !includeSecrets
                    ? RedactedValue
                    : ToJsonElement(reader.IsDBNull(i) ? null : reader.GetValue(i));
            rows.Add(row);
            progress?.Report((done + rows.Count, 0));
        }
        return rows;
    }


    /// <summary>Adds both identity shapes (company_id Guid and
    /// company_code) for every company the given keys identify in the
    /// target database. Unknown keys pass through unchanged.</summary>
    private static async Task ExpandCompanyIdentityKeysAsync(
        DbConnection db, HashSet<string> keys, CancellationToken ct)
    {
        if (keys.Count == 0)
            return;
        try
        {
            await using var cmd = db.CreateCommand();
            var names = new List<string>();
            var index = 0;
            foreach (var key in keys.ToList())
            {
                var name = "@k" + index++;
                names.Add(name);
                AddParameter(cmd, name, key);
            }
            var inList = string.Join(", ", names);
            cmd.CommandText =
                $"SELECT CAST(company_id AS TEXT), company_code FROM companies " +
                $"WHERE company_code IN ({inList}) OR CAST(company_id AS TEXT) IN ({inList})";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                for (var i = 0; i < 2; i++)
                {
                    if (reader.IsDBNull(i)) continue;
                    var value = Convert.ToString(reader.GetValue(i),
                        System.Globalization.CultureInfo.InvariantCulture)?.Trim();
                    if (!string.IsNullOrWhiteSpace(value))
                        keys.Add(value);
                }
            }
        }
        catch (Exception ex)
        {
            // A target without a companies table (pre-migration) keeps
            // the manifest keys only; the import itself will surface
            // any real schema problem table by table.
            AppHost.Logging?.LogError("SteiSvc.ExpandCompanyIdentityKeys",
                "Company identity expansion failed; using manifest keys only", ex);
        }
    }

    private static void RemapCompanyId(Dictionary<string, JsonElement> row, string sourceCompanyId, string? targetCompanyId)
    {
        if (string.IsNullOrWhiteSpace(targetCompanyId) || string.IsNullOrWhiteSpace(sourceCompanyId))
            return;
        var key = row.Keys.FirstOrDefault(k => string.Equals(k, "company_id", StringComparison.OrdinalIgnoreCase));
        if (key is null || row[key].ValueKind != JsonValueKind.String)
            return;
        if (string.Equals(row[key].GetString(), sourceCompanyId, StringComparison.OrdinalIgnoreCase))
            row[key] = JsonSerializer.SerializeToElement(targetCompanyId);
    }

    /// <summary>
    /// Advances PostgreSQL identity sequences past the ids an import just
    /// inserted (DX-10). For every imported table, each column whose
    /// default is a sequence (identity / serial) is set to
    /// GREATEST(current sequence value, max(id), 1). Tables without a
    /// sequence-backed column are untouched. PostgreSQL only.
    /// </summary>
    private static async Task RepairPostgresSequencesAsync(DbConnection db, DbTransaction tx, List<string> importedTables, CancellationToken ct)
    {
        foreach (var table in importedTables)
        {
            ct.ThrowIfCancellationRequested();
            var sequenceColumns = new List<string>();
            await using (var probe = db.CreateCommand())
            {
                probe.Transaction = tx;
                probe.CommandText = """
                    SELECT column_name FROM information_schema.columns
                    WHERE table_schema = 'public' AND table_name = @table
                      AND column_default LIKE 'nextval(%'
                    """;
                AddParameter(probe, "@table", table);
                await using var reader = await probe.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                    sequenceColumns.Add(reader.GetString(0));
            }
            foreach (var column in sequenceColumns)
            {
                await using var fix = db.CreateCommand();
                fix.Transaction = tx;
                fix.CommandText = $"""
                    SELECT setval(pg_get_serial_sequence(@table, @column),
                                  GREATEST((SELECT COALESCE(MAX({Quote(column)}), 1) FROM {Quote(table)}), 1))
                    """;
                AddParameter(fix, "@table", table);
                AddParameter(fix, "@column", column);
                await fix.ExecuteScalarAsync(ct);
            }
        }
    }

    /// <summary>
    /// Inserts one row, ignoring primary/unique-key conflicts (import never
    /// overwrites existing rows). Returns the affected-row count so callers
    /// can distinguish an inserted row (1) from a skipped duplicate (0) and
    /// report both honestly.
    /// </summary>
    private static async Task<int> InsertIgnoreAsync(DbConnection db, DbTransaction tx, string provider, string table, Dictionary<string, JsonElement> row, List<string> columns, CancellationToken ct)
    {
        var selected = columns.Where(c => row.ContainsKey(c)).ToList();
        if (selected.Count == 0) return 0;
        var names = string.Join(",", selected.Select(Quote));
        var pars = string.Join(",", selected.Select((_, i) => "@p" + i));
        var prefix = DatabaseRuntime.IsSqlite(provider) ? "INSERT OR IGNORE" : "INSERT";
        var suffix = DatabaseRuntime.IsPostgreSql(provider) ? " ON CONFLICT DO NOTHING" : "";
        await using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"{prefix} INTO {Quote(table)} ({names}) VALUES ({pars}){suffix};";
        for (var i = 0; i < selected.Count; i++) AddParameter(cmd, "@p" + i, FromJson(row[selected[i]]));
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    private static JsonElement ToJsonElement(object? value)
    {
        if (value is byte[] bytes) return JsonSerializer.SerializeToElement(new { __binary = Convert.ToBase64String(bytes) });
        return JsonSerializer.SerializeToElement(value);
    }

    private static object? FromJson(JsonElement e)
    {
        if (e.ValueKind == JsonValueKind.Null) return DBNull.Value;
        if (e.ValueKind == JsonValueKind.Object && e.TryGetProperty("__binary", out var b)) return Convert.FromBase64String(b.GetString() ?? "");
        return e.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Number when e.TryGetInt64(out var l) => l,
            JsonValueKind.Number when e.TryGetDecimal(out var d) => d,
            JsonValueKind.String => e.GetString(),
            _ => e.GetRawText()
        };
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
    private static void AddParameter(DbCommand cmd, string name, object? value) { var p = cmd.CreateParameter(); p.ParameterName = name; p.Value = value ?? DBNull.Value; cmd.Parameters.Add(p); }

    private static async Task<List<string>> ReadSingleColumnAsync(DbConnection db, string sql, CancellationToken ct, DbTransaction? tx = null)
    {
        await using var cmd = db.CreateCommand(); cmd.Transaction = tx; cmd.CommandText = sql;
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var list = new List<string>();
        while (await reader.ReadAsync(ct)) list.Add(reader.GetString(0));
        return list;
    }

    private static async Task WriteTextAsync(ZipArchive zip, string name, string text, CancellationToken ct) => await WriteBytesAsync(zip, name, Encoding.UTF8.GetBytes(text), ct);
    private static async Task WriteBytesAsync(ZipArchive zip, string name, byte[] data, CancellationToken ct)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        await using var s = entry.Open();
        await s.WriteAsync(data, ct);
    }
    private static async Task<string> ReadTextAsync(ZipArchive zip, string name, CancellationToken ct) => Encoding.UTF8.GetString(await ReadBytesAsync(zip, name, ct));
    private static async Task<byte[]> ReadBytesAsync(ZipArchive zip, string name, CancellationToken ct)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"Missing STEI entry: {name}");
        await using var s = entry.Open();
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms, ct);
        return ms.ToArray();
    }
}

    // ========== LocalBackupKey.cs ==========

    /// <summary>
    /// LOCAL backup portability (owner correction 2026-12-30).
    /// A local backup must open in the program on another device
    /// provided the program version is the same. It is therefore
    /// NOT bound to a device and NOT DPAPI-bound: its package key
    /// is derived by the program itself, identically on every
    /// installation of this version. After restore on a new device
    /// a NEW database encryption key is generated for that device
    /// (DbEnc.RotateKeyAfterRestore).
    ///
    /// Honest security limit: because any copy of the program can
    /// open a local backup, this protects against casual reading
    /// and — through the RSA-PSS signature and payload hash —
    /// against tampering; it is NOT absolute secrecy against
    /// someone who owns the program and decompiles it. That is the
    /// owner's stated trade-off for portability.
    ///
    /// Contrast the VENDOR daily backup (VndBkp.cs): sealed to the
    /// vendor company public key, openable only with the developer
    /// private key. The two kinds must never be confused.
    /// </summary>
    internal static class LocalBackupKey
    {
        public const string Kind = "LocalPortable";

        public static bool IsPortable(SteiManifest manifest) =>
            string.Equals(manifest.BackupKind, Kind, StringComparison.Ordinal);

        public static string CurrentProgramVersion =>
            Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "";

        /// <summary>Same-version rule: a local backup restores only
        /// under the program version that created it.</summary>
        public static void RequireSameProgramVersion(SteiManifest manifest)
        {
            if (!string.Equals(manifest.ApplicationVersion, CurrentProgramVersion,
                    StringComparison.Ordinal))
                throw new InvalidDataException(
                    $"This local backup was created by ShouTech version {manifest.ApplicationVersion}, " +
                    $"and this program is version {CurrentProgramVersion}. " +
                    "A local backup opens only with the same program version; " +
                    "install that version to restore it.");
        }

        /// <summary>The portable package password, derived by the
        /// program identically everywhere. Split into parts so it
        /// is not a single searchable literal; this is obfuscation
        /// against casual extraction, not a secrecy claim (see the
        /// class summary for the honest limit).</summary>
        public static string PortablePassword()
        {
            var parts = new[]
            {
                "ShouTech", "Local", "Backup", "Portable",
                "v1", "same-version", "any-device",
            };
            var material = string.Join("|", parts) + "|" + CurrentProgramVersion;
            return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(material))).ToLowerInvariant();
        }

        /// <summary>Password for opening a backup package: portable
        /// key for LocalPortable, the legacy device key otherwise.</summary>
        public static string PasswordFor(SteiManifest manifest) =>
            IsPortable(manifest)
                ? PortablePassword()
                : BackupKeyProvider.GetPackagePassword();
    }

    // ========== BackupKeyProvider.cs ==========

    /// <summary>
    /// Backup package key custody. The 32-byte package key lives in a
    /// DPAPI (CurrentUser) protected file, so it is bound to one Windows
    /// user on one machine. Two rules keep that from orphaning backups:
    ///   1. An existing key file that cannot be read is NEVER silently
    ///      replaced. Loading fails loud (DATA-4008) and the file is
    ///      preserved untouched, because a fresh key would make every
    ///      earlier backup — local and vendor-uploaded — undecryptable.
    ///   2. The user can export a password-protected recovery key file
    ///      (AES-256-GCM + PBKDF2, the STEI crypto) and import it on a
    ///      new machine/user, which re-protects the same key under the
    ///      new profile. Import never destroys an existing key: a
    ///      corrupt key is preserved as a timestamped copy, and a
    ///      different readable key is replaced only on explicit confirm.
    /// The store core takes protect/unprotect delegates and paths so the
    /// logic is testable without Windows DPAPI.
    /// </summary>
    internal static class BackupKeyProvider
    {
        private static readonly object Sync = new();
        private static string? _cachedPassword;
        private static bool _createdThisSession;

        private static string KeyFilePath
        {
            get
            {
                Directory.CreateDirectory(AppPaths.Settings);
                return Path.Combine(AppPaths.Settings, "bky.stc");
            }
        }

        // Pre-consolidation machine-level key location. LayoutMig
        // copies it into Settings; if that copy could not complete,
        // the legacy protected key still loads so existing backups
        // stay readable.
        private static string LegacyKeyFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "ShouTech", "sec", "bkpkey.dat");

        // Marker written when the user exports a recovery key. Until it
        // exists, backup creation warns that backups depend on this
        // Windows profile alone.
        private static string EscrowMarkerPath =>
            Path.Combine(AppPaths.Settings, "esc.stc");

        private static byte[] Protect(byte[] raw) =>
            ProtectedData.Protect(raw, null, DataProtectionScope.CurrentUser);

        private static byte[] Unprotect(byte[] blob) =>
            ProtectedData.Unprotect(blob, null, DataProtectionScope.CurrentUser);

        public static string GetPackagePassword()
        {
            if (_cachedPassword is not null)
                return _cachedPassword;

            lock (Sync)
            {
                if (_cachedPassword is not null)
                    return _cachedPassword;

                var (password, created) = BackupKeyStore.LoadOrCreate(
                    KeyFilePath, LegacyKeyFilePath, Protect, Unprotect);
                _createdThisSession = created;
                _cachedPassword = password;
                return _cachedPassword;
            }
        }

        /// <summary>True while no recovery key has been exported: every
        /// backup then depends on this Windows profile surviving.</summary>
        public static bool RecoveryExportPending =>
            !File.Exists(EscrowMarkerPath);

        /// <summary>True when this session minted the key (first backup
        /// on this profile) — the moment to warn about escrow.</summary>
        public static bool KeyCreatedThisSession => _createdThisSession;

        /// <summary>Short non-secret fingerprint so the user can confirm
        /// two machines hold the same key without seeing the key.</summary>
        public static string KeyFingerprint() =>
            BackupKeyStore.Fingerprint(GetPackagePassword());

        public static void ExportRecoveryKey(string exportPath, string recoveryPassword)
        {
            lock (Sync)
            {
                var password = GetPackagePassword();
                BackupKeyStore.ExportRecoveryKey(password, exportPath, recoveryPassword);
                Directory.CreateDirectory(AppPaths.Settings);
                SecSt.Write(EscrowMarkerPath,
                    AppClock.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    Path.Combine(AppPaths.Settings, "bkpkey.escrowed"));
            }
        }

        /// <summary>Imports a recovery key. Returns false when a
        /// different readable key already exists and
        /// <paramref name="replaceDifferentKey"/> is false (nothing was
        /// changed; the caller confirms with the user and retries).</summary>
        public static bool ImportRecoveryKey(
            string importPath, string recoveryPassword, bool replaceDifferentKey)
        {
            lock (Sync)
            {
                var imported = BackupKeyStore.ImportRecoveryKey(
                    importPath, recoveryPassword, KeyFilePath, LegacyKeyFilePath,
                    Protect, Unprotect, replaceDifferentKey);
                if (!imported)
                    return false;
                _cachedPassword = null;
                _createdThisSession = false;
                // The imported key came from an escrow file, so escrow
                // exists by construction.
                Directory.CreateDirectory(AppPaths.Settings);
                SecSt.Write(EscrowMarkerPath,
                    AppClock.UtcNow.ToString("o", CultureInfo.InvariantCulture),
                    Path.Combine(AppPaths.Settings, "bkpkey.escrowed"));
                return true;
            }
        }
    }

    /// <summary>Path/delegate-parameterized backup key store (testable
    /// on any OS; production passes DPAPI protect/unprotect).</summary>
    internal static class BackupKeyStore
    {
        public const int KeyLength = 32;
        public const string RecoveryFormat = "ShouTechBackupRecoveryKey";
        public const int MinRecoveryPasswordLength = 8;
        private static readonly JsonSerializerOptions RecoveryJsonOptions =
            new() { WriteIndented = true };

        public static (string Password, bool Created) LoadOrCreate(
            string keyPath, string? legacyKeyPath,
            Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect)
        {
            var readPath = File.Exists(keyPath) ? keyPath
                : legacyKeyPath is not null && File.Exists(legacyKeyPath)
                    ? legacyKeyPath : null;
            if (readPath is not null)
            {
                // Existing key: load it or fail loud. Replacing it
                // would orphan every backup made under it.
                var raw = ReadKeyFile(readPath, unprotect);
                try { return (Convert.ToBase64String(raw), false); }
                finally { CryptographicOperations.ZeroMemory(raw); }
            }

            var fresh = RandomNumberGenerator.GetBytes(KeyLength);
            try
            {
                WriteKeyFile(keyPath, fresh, protect);
                return (Convert.ToBase64String(fresh), true);
            }
            finally { CryptographicOperations.ZeroMemory(fresh); }
        }

        private static byte[] ReadKeyFile(string path, Func<byte[], byte[]> unprotect)
        {
            byte[] raw;
            try
            {
                var blob = Convert.FromBase64String(File.ReadAllText(path).Trim());
                raw = unprotect(blob);
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException
                                       or IOException or UnauthorizedAccessException)
            {
                throw new AppError(ErrorCodes.BackupKeyUnreadable,
                    "The backup encryption key on this computer could not be read. " +
                    "It was NOT replaced, so existing backups are not orphaned. " +
                    "Import the exported backup recovery key, or restore the " +
                    "original Windows user profile. Do not delete the key file.",
                    ex);
            }
            if (raw.Length != KeyLength)
            {
                CryptographicOperations.ZeroMemory(raw);
                throw new AppError(ErrorCodes.BackupKeyUnreadable,
                    "The backup encryption key on this computer is damaged. " +
                    "It was NOT replaced, so existing backups are not orphaned. " +
                    "Import the exported backup recovery key.");
            }
            return raw;
        }

        private static void WriteKeyFile(
            string path, byte[] rawKey, Func<byte[], byte[]> protect)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, Convert.ToBase64String(protect(rawKey)));
            File.Move(tmp, path, overwrite: true);
            try { File.SetAttributes(path, FileAttributes.Hidden); }
            catch (Exception ex)
            {
                AppHost.Logging?.LogError("BackupKeyProvider",
                    "Failed to mark the backup key file hidden", ex);
            }
        }

        public static string Fingerprint(string packagePassword)
        {
            var raw = Convert.FromBase64String(packagePassword);
            try
            {
                var hash = SHA256.HashData(raw);
                return Convert.ToHexString(hash, 0, 4);
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }

        /// <summary>Writes the user-held escrow file: the raw key
        /// encrypted under a user-chosen recovery password with the
        /// STEI AES-256-GCM + PBKDF2-SHA256 construction.</summary>
        public static void ExportRecoveryKey(
            string packagePassword, string exportPath, string recoveryPassword)
        {
            if (string.IsNullOrEmpty(recoveryPassword)
                || recoveryPassword.Length < MinRecoveryPasswordLength)
                throw new AppError(ErrorCodes.BackupRecoveryKeyInvalid,
                    $"The recovery password must be at least {MinRecoveryPasswordLength} characters.");
            var raw = Convert.FromBase64String(packagePassword);
            try
            {
                if (raw.Length != KeyLength)
                    throw new AppError(ErrorCodes.BackupKeyUnreadable,
                        "The backup encryption key is damaged and cannot be exported.");
                var (cipher, salt, nonce, tag) = SteiCrypto.Encrypt(raw, recoveryPassword);
                var envelope = new Dictionary<string, object>
                {
                    ["format"] = RecoveryFormat,
                    ["version"] = 1,
                    ["kdf"] = "PBKDF2-SHA256",
                    ["encryption"] = "AES-256-GCM",
                    ["fingerprint"] = Fingerprint(packagePassword),
                    ["salt"] = Convert.ToBase64String(salt),
                    ["nonce"] = Convert.ToBase64String(nonce),
                    ["tag"] = Convert.ToBase64String(tag),
                    ["cipher"] = Convert.ToBase64String(cipher),
                };
                var directory = Path.GetDirectoryName(exportPath);
                if (!string.IsNullOrEmpty(directory))
                    Directory.CreateDirectory(directory);
                var tmp = exportPath + ".tmp";
                File.WriteAllText(tmp,
                    JsonSerializer.Serialize(envelope, RecoveryJsonOptions));
                File.Move(tmp, exportPath, overwrite: true);
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }

        /// <summary>Decrypts an escrow file and installs its key.
        /// Returns false (changing nothing) when a different readable
        /// key exists and replacement was not confirmed. A corrupt
        /// existing key is preserved as a timestamped copy first.</summary>
        public static bool ImportRecoveryKey(
            string importPath, string recoveryPassword,
            string keyPath, string? legacyKeyPath,
            Func<byte[], byte[]> protect, Func<byte[], byte[]> unprotect,
            bool replaceDifferentKey)
        {
            var raw = ReadRecoveryKey(importPath, recoveryPassword);
            try
            {
                var existingPath = File.Exists(keyPath) ? keyPath
                    : legacyKeyPath is not null && File.Exists(legacyKeyPath)
                        ? legacyKeyPath : null;
                if (existingPath is not null)
                {
                    byte[]? existing = null;
                    try { existing = ReadKeyFile(existingPath, unprotect); }
                    catch (AppError)
                    {
                        // Corrupt/unreadable: preserve it for recovery
                        // before installing the imported key.
                        var preserved = existingPath + ".corrupt-" +
                            AppClock.UtcNow.ToString("yyyyMMddHHmmss",
                                CultureInfo.InvariantCulture);
                        File.Copy(existingPath, preserved, overwrite: false);
                    }
                    if (existing is not null)
                    {
                        try
                        {
                            if (CryptographicOperations.FixedTimeEquals(existing, raw))
                                return true; // same key already installed
                            if (!replaceDifferentKey)
                                return false;
                            var preserved = existingPath + ".replaced-" +
                                AppClock.UtcNow.ToString("yyyyMMddHHmmss",
                                    CultureInfo.InvariantCulture);
                            File.Copy(existingPath, preserved, overwrite: false);
                        }
                        finally { CryptographicOperations.ZeroMemory(existing); }
                    }
                }
                WriteKeyFile(keyPath, raw, protect);
                return true;
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }

        private static byte[] ReadRecoveryKey(string importPath, string recoveryPassword)
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(importPath));
                var root = doc.RootElement;
                if (!root.TryGetProperty("format", out var format)
                    || format.GetString() != RecoveryFormat)
                    throw new InvalidDataException("Not a ShouTech backup recovery key file.");
                var cipher = Convert.FromBase64String(root.GetProperty("cipher").GetString()!);
                var salt = Convert.FromBase64String(root.GetProperty("salt").GetString()!);
                var nonce = Convert.FromBase64String(root.GetProperty("nonce").GetString()!);
                var tag = Convert.FromBase64String(root.GetProperty("tag").GetString()!);
                var raw = SteiCrypto.Decrypt(cipher, recoveryPassword, salt, nonce, tag);
                if (raw.Length != KeyLength)
                {
                    CryptographicOperations.ZeroMemory(raw);
                    throw new InvalidDataException("Recovery key has the wrong length.");
                }
                return raw;
            }
            catch (Exception ex) when (ex is CryptographicException or FormatException
                                       or IOException or UnauthorizedAccessException
                                       or InvalidDataException or JsonException
                                       or KeyNotFoundException or InvalidOperationException)
            {
                throw new AppError(ErrorCodes.BackupRecoveryKeyInvalid,
                    "The backup recovery key file could not be imported. " +
                    "Check the recovery password and file, then try again. " +
                    "The current backup key was not changed.", ex);
            }
        }
    }

    // ========== BkpServ.cs ==========

    public sealed class BkpServ : IBkpServ
    {
        private readonly ILicServ? _lic;
        private readonly IPermServ? _perm;
        private readonly ILogServ _log;
        private readonly IDevInfoSv? _devInfo;
        private readonly ISyncServ? _sync;

        public BkpServ(ILicServ lic, IPermServ perm, ILogServ log)
        {
            _lic = lic;
            _perm = perm;
            _log = log;
        }

        public BkpServ(ILogServ log, IDevInfoSv devInfo, ISyncServ sync, IPermServ? perm = null)
        {
            _log = log;
            _devInfo = devInfo;
            _sync = sync;
            // The live AppHost instance passes the session permission
            // service here; without it the permission checks below were
            // dead in production (the old 3-argument construction left
            // _perm null, so any signed-in user could restore a backup
            // over the company database).
            _perm = perm;
        }


        // Issue 41: backup lifecycle in the chained security log —
        // who created/restored (or was refused, or failed), not only
        // the file log. Best-effort inside SecurityAuditLog; the
        // backup outcome never depends on the audit write. A restore
        // audit row lands in the restored database (the import
        // replaces company data, audit tables included by design of
        // the package), which is exactly where the next reader looks.
        private static Task AuditBackupAsync(string companyCode, string eventType, string details)
            => SecurityAuditLog.WriteAsync(
                string.IsNullOrWhiteSpace(companyCode)
                    ? AppState.CurrentCompanyCode ?? string.Empty : companyCode,
                AppState.CurrentUser?.Id,
                DataExchangeGuard.CurrentUserName(), eventType, details);

        public Task<string> CreateBackupAsync(string companyCode, string notes)
            => CreateBackupCoreAsync(companyCode, notes, CancellationToken.None);

        public Task<string> CreateBackupAsync(string companyCode, CancellationToken ct = default)
            => CreateBackupCoreAsync(companyCode, string.Empty, ct);

        // ═══════════════════════════════════════════════════════════
        //   shouteck_backup_dd-MM-yyyy_HH-mm-ss_<CompanyCode>_<Note>.stb
        // ═══════════════════════════════════════════════════════════
        private async Task<string> CreateBackupCoreAsync(
            string companyCode,
            string notes,
            CancellationToken ct)
        {
            if (_lic != null)
                await _lic.EnsureCanExportExistingDataAsync(ct);

            if (_perm != null && !_perm.Has(PermCat.Backup.Create))
            {
                await AuditBackupAsync(companyCode, SecurityAuditLog.BackupDenied,
                    "operation=create | missing=BACKUP.CREATE");
                throw new UnauthorizedAccessException("You do not have permission to create backups (BACKUP.CREATE).");
            }

            if (string.IsNullOrWhiteSpace(companyCode))
                throw new ArgumentException("Company code is required.");

            var root = AppPaths.CompanyBackup(companyCode);
            Directory.CreateDirectory(root);

           
            var fileName = BuildBackupFileName(companyCode, notes);
            var fullPath = ResolveUniqueBackupPath(root, fileName);

            // Local backup = portable (owner 2026-12-30): same
            // program version opens it on any device, no DPAPI.
            var password = LocalBackupKey.PortablePassword();
            var tmpPath = fullPath + ".tmp";

            try
            {
                var result = await SteiSvc.ExportBackupAsync(tmpPath, password, progress: null, ct);
                if (!result.Success)
                {
                    _log.LogError("Backup", $"Export failed: {result.Message}");
                    await AuditBackupAsync(companyCode, SecurityAuditLog.BackupCreateFailed,
                        $"file={fileName} | {result.Message}");
                    throw new InvalidOperationException($"Backup export failed: {result.Message}");
                }

               
                // Real restore drill at creation time, in the service so
                // manual, scheduled, and online backups all prove the
                // package actually restores — into a throwaway migrated
                // database, integrity-checked, control totals compared
                // with the package and the live source — before it
                // becomes the newest retained backup and rotation can
                // prune an older known-good package. A package that
                // cannot be restored is not retained as a backup.
                // PostgreSQL companies keep the simulation check for
                // now: a throwaway PostgreSQL database needs CREATEDB
                // rights the bundled employee-managed server does not
                // grant the app, so the drill reports that gap instead
                // of pretending (see RunRestoreDrillCoreAsync).
                if (DatabaseRuntime.IsSqlite(DatabaseRuntime.GetProvider()))
                {
                    var drill = await RunRestoreDrillCoreAsync(
                        tmpPath, allowTemporaryExtension: true, ct);
                    if (!drill.Success)
                    {
                        _log.LogError("Backup",
                            $"Created backup failed the restore drill: {drill.Message} " +
                            string.Join(" ; ", drill.Errors));
                        await AuditBackupAsync(companyCode, SecurityAuditLog.BackupCreateFailed,
                            $"file={fileName} | restore drill: {drill.Message}");
                        throw new InvalidOperationException(
                            $"Backup restore drill failed: {drill.Message}");
                    }
                    if (!drill.RestoredMatchesSource)
                        _log.LogWarning("Backup",
                            "Created backup restored cleanly but its control totals differ " +
                            $"from the live source (concurrent writes during backup?). " +
                            $"Restored: {drill.Restored} | Source: {drill.Source}");
                }
                else
                {
                    var validation = await SteiSvc.ValidateCreatedBackupAsync(tmpPath, password, ct);
                    if (!validation.Success)
                    {
                        _log.LogError("Backup", $"Created backup failed validation: {validation.Message}");
                        await AuditBackupAsync(companyCode, SecurityAuditLog.BackupCreateFailed,
                            $"file={fileName} | validation: {validation.Message}");
                        throw new InvalidOperationException(
                            $"Backup validation failed: {validation.Message}");
                    }
                }

                File.Move(tmpPath, fullPath, overwrite: false);
                PruneOldBackups(root);

                _log.LogInfo("Backup",
                    $"Encrypted backup created: {fullPath} " +
                    $"({result.Tables} tables, {result.Rows} rows, AES-256-GCM, signed)");
                await AuditBackupAsync(companyCode, SecurityAuditLog.BackupCreated,
                    $"file={Path.GetFileName(fullPath)} | tables={result.Tables} | rows={result.Rows}");
                return fullPath;
            }
            finally
            {
               
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch (Exception ex) { _log.LogError("Backup", "Temporary backup file cleanup failed", ex); }
            }
        }

        private static string BuildBackupFileName(string companyCode, string notes)
        {
            var now = AppClock.LocalNow;

            
            var stamp = now.ToString("dd-MM-yyyy_HH-mm-ss", CultureInfo.InvariantCulture);

            var safeCompany = SanitizeFileNameSegment(companyCode, maxLength: 20);
            var safeNotes   = SanitizeFileNameSegment(notes,        maxLength: 40);

            if (string.IsNullOrWhiteSpace(safeCompany))
                safeCompany = "company";

            if (string.IsNullOrWhiteSpace(safeNotes))
                safeNotes = "manual";

            return $"shouteck_backup_{stamp}_{safeCompany}_{safeNotes}.stb";
        }

        // Two backups in the same second (manual + scheduled, or a
        // retry) must never overwrite each other: the earlier package
        // may be the last known-good restore point.
        internal static string ResolveUniqueBackupPath(string directory, string fileName)
        {
            var candidate = Path.Combine(directory, fileName);
            if (!File.Exists(candidate))
                return candidate;

            var stem = Path.GetFileNameWithoutExtension(fileName);
            var extension = Path.GetExtension(fileName);
            for (var suffix = 2; ; suffix++)
            {
                candidate = Path.Combine(directory, $"{stem}_{suffix}{extension}");
                if (!File.Exists(candidate))
                    return candidate;
            }
        }

   
        private static string SanitizeFileNameSegment(string? input, int maxLength)
        {
            if (string.IsNullOrWhiteSpace(input))
                return string.Empty;

            var invalid = Path.GetInvalidFileNameChars();

            var sb = new StringBuilder(input.Length);
            foreach (var c in input.Trim())
            {
                if (Array.IndexOf(invalid, c) >= 0) continue;
                if (c == ' ' || c == '\t') continue;     
                if (c == '.' || c == '"') continue;      
                sb.Append(c);
            }

            var cleaned = sb.ToString();
            if (cleaned.Length > maxLength)
                cleaned = cleaned.Substring(0, maxLength);

            return cleaned;
        }

        private async Task<string> CreateSafetyBackupAsync(CancellationToken ct)
        {
            var companyCode = AppState.CurrentCompanyCode
                ?? throw new InvalidOperationException("No active company to protect before restore.");
            var root = Path.Combine(AppPaths.CompanyBackup(companyCode), "pre-restore");
            Directory.CreateDirectory(root);
            var fullPath = ResolveUniqueBackupPath(root,
                BuildBackupFileName(companyCode, "before-restore"));
            var tmpPath = fullPath + ".tmp";
            try
            {
                var result = await SteiSvc.ExportBackupAsync(
                    tmpPath, LocalBackupKey.PortablePassword(), progress: null, ct);
                if (!result.Success)
                    throw new InvalidOperationException(
                        $"Pre-restore safety backup failed: {result.Message}");
                File.Move(tmpPath, fullPath, overwrite: false);
                return fullPath;
            }
            finally
            {
                try { if (File.Exists(tmpPath)) File.Delete(tmpPath); }
                catch (Exception ex) { _log.LogError("Backup", "Safety backup temp cleanup failed", ex); }
            }
        }

        public async Task RestoreBackupAsync(string backupFilePath, CancellationToken ct = default)
        {
            if (_lic != null)
                await _lic.EnsureCanWriteAsync(ct);

            if (_perm != null && !_perm.Has(PermCat.Backup.Restore))
            {
                await AuditBackupAsync(string.Empty, SecurityAuditLog.BackupDenied,
                    $"operation=restore | missing=BACKUP.RESTORE | file={Path.GetFileName(backupFilePath)}");
                throw new UnauthorizedAccessException("You do not have permission to restore backups (BACKUP.RESTORE).");
            }

            if (!File.Exists(backupFilePath))
                throw new FileNotFoundException("Backup file not found.", backupFilePath);

          
            var manifest = await SteiSvc.ReadManifestAsync(backupFilePath, ct: ct);
            var password = LocalBackupKey.PasswordFor(manifest);

            // Safety copy of the current company before any row is
            // replaced, in a pre-restore folder rotation never prunes.
            // A restore that cannot first protect the current state
            // does not run.
            var safetyPath = await CreateSafetyBackupAsync(ct);
            _log.LogInfo("Backup", $"Pre-restore safety backup: {safetyPath}");

            // Step 10: restore is governed by BACKUP.RESTORE (checked
            // above), not DATA.IMPORT — use the engine's restore entry.
            var result = await SteiSvc.ImportForRestoreAsync(backupFilePath, password, progress: null, ct: ct);
            if (!result.Success)
            {
                _log.LogError("Backup",
                    $"Restore failed: {result.Message} ({result.FailedTables} tables, {result.FailedRows} rows)");
                await AuditBackupAsync(string.Empty, SecurityAuditLog.BackupRestoreFailed,
                    $"file={Path.GetFileName(backupFilePath)} | {result.Message}");
                throw new InvalidOperationException($"Backup restore failed: {result.Message}");
            }

            // New device, new database key (owner 2026-12-30): the
            // restored SQLite database is rekeyed to a fresh random
            // key generated on THIS device, so no key relationship
            // with the source device survives the restore.
            if (DatabaseRuntime.IsSqlite(DatabaseRuntime.GetProvider()))
            {
                var ds = DatabaseRuntime.GetSqliteDataSource(
                    DatabaseRuntime.GetConnectionString());
                if (!string.IsNullOrWhiteSpace(ds) && ds != ":memory:")
                {
                    var preKey = DbEnc.RotateKeyAfterRestore(ds);
                    _log.LogInfo("Backup",
                        $"New database encryption key generated for this device after restore; pre-rotation copy: {preKey}");
                }
            }

            _log.LogInfo("Backup",
                $"Backup restored: {backupFilePath} ({result.Tables} tables, {result.Rows} rows)");
            await AuditBackupAsync(string.Empty, SecurityAuditLog.BackupRestored,
                $"file={Path.GetFileName(backupFilePath)} | tables={result.Tables} | rows={result.Rows}");
        }


        /// <summary>Verifies a backup file opened from Windows
        /// Explorer: extension, signed manifest, payload hash,
        /// signature, same program version, and that it really is
        /// a full company backup. Reads only - nothing is written
        /// and nothing is restored here. Any failure is the
        /// numbered DATA-4010 refusal.</summary>
        public async Task<ExternalBackupInfo> InspectExternalBackupAsync(
            string backupFilePath, CancellationToken ct = default)
        {
            try
            {
                var ext = Path.GetExtension(backupFilePath);
                if (!File.Exists(backupFilePath)
                    || (!string.Equals(ext, ".stb", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(ext, ".stei", StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidDataException("Not a ShouTech backup file.");
                var manifest = await SteiSvc.ReadManifestAsync(backupFilePath, ct: ct);
                if (!SteiSvc.IsBackupScope(manifest)
                    && !string.Equals(manifest.DataScope, SteiSvc.ExchangeScope, StringComparison.Ordinal))
                    throw new InvalidDataException("Not a full company backup.");
                var password = LocalBackupKey.PasswordFor(manifest);
                if (LocalBackupKey.IsPortable(manifest))
                    LocalBackupKey.RequireSameProgramVersion(manifest);
                // Full decode verifies fingerprint, AES-GCM payload,
                // hash and RSA signature without writing anything.
                var (verified, _) = await SteiSvc.DecodePackageAsync(
                    backupFilePath, password, ct);
                return new ExternalBackupInfo(
                    verified.SourceCompanyCode, verified.SourceCompanyName,
                    verified.ExportedLocal, verified.ApplicationVersion,
                    verified.SourceDatabaseProvider,
                    verified.TableCount, verified.RowCount,
                    verified.CompleteBackup);
            }
            catch (AppError) { throw; }
            catch (Exception ex)
            {
                _log.LogError("Backup",
                    $"External backup refused: {backupFilePath}", ex);
                throw new AppError(ErrorCodes.BackupFileInvalid,
                    "This file is not a valid ShouTech backup, or it was changed after it was created. Nothing was restored.", ex);
            }
        }

        /// <summary>Restore from the double-click Restore Backup
        /// window. The caller has bound the target company (an
        /// existing matching company, or a new receiving shell the
        /// user explicitly chose to create) and the user has
        /// confirmed the full-replacement warning naming that
        /// company - without that confirmation this refuses.
        /// Existing target: mandatory pre-restore safety backup.
        /// New shell: nothing of the user's exists yet to protect,
        /// so no safety copy is made and the company row is seeded
        /// for the package foreign keys. A signed-in user still
        /// needs BACKUP.RESTORE; pre-login, the explicit warning
        /// confirmation in the window is the gate (owner design:
        /// restore first, then the restored company's own
        /// username/password login, never auto-login).</summary>
        public async Task RestoreExternalBackupAsync(
            string backupFilePath, bool userConfirmedWarning,
            bool isNewCompanyShell, CancellationToken ct = default)
        {
            if (!userConfirmedWarning)
                throw new AppError(ErrorCodes.BackupTargetMismatch,
                    "Restore was not confirmed. Nothing was changed.");
            if (_lic != null)
                await _lic.EnsureCanWriteAsync(ct);
            if (AppState.CurrentUser != null && _perm != null
                && !_perm.Has(PermCat.Backup.Restore))
                throw new UnauthorizedAccessException(
                    "You do not have permission to restore backups (BACKUP.RESTORE).");
            if (!File.Exists(backupFilePath))
                throw new AppError(ErrorCodes.BackupFileInvalid,
                    "Backup file not found. Nothing was restored.");
            var manifest = await SteiSvc.ReadManifestAsync(backupFilePath, ct: ct);
            // Target must be the backup's own company: an existing
            // different company is refused, never overwritten.
            if (!string.Equals(manifest.SourceCompanyCode?.Trim(),
                    AppState.CurrentCompanyCode?.Trim(),
                    StringComparison.OrdinalIgnoreCase))
                throw new AppError(ErrorCodes.BackupTargetMismatch,
                    "The selected company is not the company this backup belongs to, so the restore was refused. Nothing was changed.");
            var password = LocalBackupKey.PasswordFor(manifest);
            if (!isNewCompanyShell)
            {
                var safetyPath = await CreateSafetyBackupAsync(ct);
                _log.LogInfo("Backup",
                    $"Pre-restore safety backup (external open): {safetyPath}");
            }
            var result = await SteiSvc.ImportForRestoreAsync(
                backupFilePath, password, progress: null,
                seedCompany: isNewCompanyShell, ct: ct);
            if (!result.Success)
            {
                await AuditBackupAsync(string.Empty,
                    SecurityAuditLog.BackupRestoreFailed,
                    $"operation=external-open | file={Path.GetFileName(backupFilePath)} | {result.Message}");
                throw new AppError(ErrorCodes.BackupFileInvalid,
                    $"Backup restore failed: {result.Message}");
            }
            if (DatabaseRuntime.IsSqlite(DatabaseRuntime.GetProvider()))
            {
                var ds = DatabaseRuntime.GetSqliteDataSource(
                    DatabaseRuntime.GetConnectionString());
                if (!string.IsNullOrWhiteSpace(ds) && ds != ":memory:")
                    DbEnc.RotateKeyAfterRestore(ds);
            }
            _log.LogInfo("Backup",
                $"External backup restored into {AppState.CurrentCompanyCode}: " +
                $"{backupFilePath} ({result.Tables} tables, {result.Rows} rows)");
            await AuditBackupAsync(string.Empty,
                SecurityAuditLog.BackupRestored,
                $"operation=external-open | newShell={isNewCompanyShell} | file={Path.GetFileName(backupFilePath)} | tables={result.Tables} | rows={result.Rows}");
        }

        public async Task<bool> ValidateBackupAsync(string backupFilePath, CancellationToken ct = default)
        {
        
            if (!File.Exists(backupFilePath))
                return false;

            try
            {
                var manifest = await SteiSvc.ReadManifestAsync(backupFilePath, ct: ct);
                var password = LocalBackupKey.PasswordFor(manifest);
                var result = await SteiSvc.ValidateForRestoreAsync(backupFilePath, password, ct);
                return result.Success;
            }
            catch (Exception ex)
            {
                _log.LogError("Backup", $"Backup validation failed: {backupFilePath}", ex);
                return false;
            }
        }


        public async Task<BackupRestoreDrillResult> RunRestoreDrillAsync(
            string backupFilePath, CancellationToken ct = default)
        {
            if (_perm != null && !_perm.Has(PermCat.Backup.Verify))
            {
                await AuditBackupAsync(string.Empty, SecurityAuditLog.BackupDenied,
                    $"operation=verify | missing=BACKUP.VERIFY | file={Path.GetFileName(backupFilePath)}");
                throw new UnauthorizedAccessException(
                    "You do not have permission to verify backups (BACKUP.VERIFY).");
            }
            if (!File.Exists(backupFilePath))
                throw new FileNotFoundException("Backup file not found.", backupFilePath);

            var result = await RunRestoreDrillCoreAsync(
                backupFilePath, allowTemporaryExtension: false, ct);

            // Durable audit trail: who proved (or failed to prove) this
            // backup restorable, with the control totals. Best-effort by
            // design inside SecurityAuditLog; the drill verdict stands
            // even if the audit write cannot.
            await SecurityAuditLog.WriteAsync(
                AppState.CurrentCompanyCode ?? string.Empty,
                AppState.CurrentUser?.Id,
                DataExchangeGuard.CurrentUserName(),
                SecurityAuditLog.BackupRestoreDrill,
                $"file={Path.GetFileName(backupFilePath)} | success={result.Success} | " +
                $"integrity={result.IntegrityOk} | foreignKeys={result.ForeignKeysOk} | " +
                $"matchesPackage={result.RestoredMatchesPackage} | matchesSource={result.RestoredMatchesSource} | " +
                $"restored[{result.Restored}] | source[{result.Source}] | {result.Message}");
            return result;
        }

        /// <summary>
        /// Drill core shared by the BACKUP.VERIFY entry point and by
        /// backup creation (which is already governed by BACKUP.CREATE).
        /// Never throws for a bad package: corruption, a wrong-company
        /// package, an unrestorable row, or a totals mismatch all return
        /// Success=false with the reason, and the temporary database is
        /// deleted on every path. Live data is only read (source control
        /// totals); nothing is written to it.
        /// </summary>
        private async Task<BackupRestoreDrillResult> RunRestoreDrillCoreAsync(
            string backupFilePath, bool allowTemporaryExtension, CancellationToken ct)
        {
            var stopwatch = System.Diagnostics.Stopwatch.StartNew();
            var errors = new List<string>();
            var tempDirectory = Path.Combine(
                AppPaths.Data, "drill-" + Guid.NewGuid().ToString("N"));
            var tempCleanedUp = false;
            BackupRestoreDrillResult? pendingResult = null;

            BackupRestoreDrillResult Finish(
                bool success, string message,
                BackupDrillMetrics? package = null,
                BackupDrillMetrics? restored = null,
                BackupDrillMetrics? source = null,
                bool integrityOk = false, bool foreignKeysOk = false,
                long rowsRestored = 0, int tablesRestored = 0)
            {
                pendingResult = new BackupRestoreDrillResult
                {
                    Success = success,
                    Message = message,
                    IntegrityOk = integrityOk,
                    ForeignKeysOk = foreignKeysOk,
                    Package = package ?? new BackupDrillMetrics(),
                    Restored = restored ?? new BackupDrillMetrics(),
                    Source = source ?? new BackupDrillMetrics(),
                    RestoredMatchesPackage = restored is not null && package is not null
                        && restored.Matches(package),
                    RestoredMatchesSource = restored is not null && source is not null
                        && restored.Matches(source),
                    RowsRestored = rowsRestored,
                    TablesRestored = tablesRestored,
                    TempCleanedUp = tempCleanedUp,
                    ElapsedMs = stopwatch.ElapsedMilliseconds,
                    Errors = errors.ToList()
                };
                return pendingResult;
            }

            try
            {
                if (!DatabaseRuntime.IsSqlite(DatabaseRuntime.GetProvider()))
                {
                    // Honest gap, not a fake pass: a throwaway PostgreSQL
                    // database requires CREATEDB, which the bundled
                    // employee-managed server does not grant the app
                    // role. Simulation validation remains available.
                    var message =
                        "Restore drill is not available for PostgreSQL companies yet: " +
                        "creating a throwaway database needs CREATEDB rights the app " +
                        "does not hold. The package was not drill-restored.";
                    _log.LogWarning("Backup", message);
                    return Finish(false, message);
                }

                Directory.CreateDirectory(tempDirectory);
                var tempDbPath = Path.Combine(tempDirectory, "drill.db");

                var migration = await SchemaMigrator.ApplyAllAsync("SQLite", tempDbPath, ct);
                if (!migration.Success)
                {
                    errors.Add(migration.Message);
                    return Finish(false,
                        $"Restore drill could not prepare a temporary database: {migration.Message}");
                }

                var source = await SteiSvc.MeasureSourceAsync(ct);
                var drillManifest = await SteiSvc.ReadManifestAsync(backupFilePath, allowTemporaryExtension, ct);
                var password = LocalBackupKey.PasswordFor(drillManifest);
                var outcome = await SteiSvc.DrillRestoreAsync(
                    backupFilePath, password, tempDbPath, allowTemporaryExtension, ct);

                errors.AddRange(outcome.Restore.Errors);
                errors.AddRange(outcome.IntegrityProblems);

                if (!outcome.Restore.Success)
                    return Finish(false,
                        $"Restore drill failed: the package did not restore into a clean database. {outcome.Restore.Message}",
                        outcome.Package, outcome.Restored, source,
                        rowsRestored: outcome.Restore.Rows,
                        tablesRestored: outcome.Restore.Tables);
                if (!outcome.IntegrityOk || !outcome.ForeignKeysOk)
                    return Finish(false,
                        "Restore drill failed: the restored database did not pass " +
                        "integrity/foreign-key checks.",
                        outcome.Package, outcome.Restored, source,
                        outcome.IntegrityOk, outcome.ForeignKeysOk,
                        outcome.Restore.Rows, outcome.Restore.Tables);
                if (!outcome.Restored.Matches(outcome.Package))
                {
                    errors.Add(
                        $"Control totals differ. Package: {outcome.Package} | Restored: {outcome.Restored}");
                    return Finish(false,
                        "Restore drill failed: restored journal/document control totals " +
                        "do not match the backup package.",
                        outcome.Package, outcome.Restored, source,
                        outcome.IntegrityOk, outcome.ForeignKeysOk,
                        outcome.Restore.Rows, outcome.Restore.Tables);
                }

                _log.LogInfo("Backup",
                    $"Restore drill passed: {Path.GetFileName(backupFilePath)} restored " +
                    $"({outcome.Restore.Tables} tables, {outcome.Restore.Rows} rows), " +
                    $"integrity ok, totals match package; matches live source: " +
                    $"{outcome.Restored.Matches(source)}. Restored: {outcome.Restored} | Source: {source}");
                return Finish(true,
                    "Restore drill passed: the backup restored into a temporary database, " +
                    "passed integrity and foreign-key checks, and its journal/document " +
                    "control totals match the package.",
                    outcome.Package, outcome.Restored, source,
                    outcome.IntegrityOk, outcome.ForeignKeysOk,
                    outcome.Restore.Rows, outcome.Restore.Tables);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _log.LogError("Backup", $"Restore drill failed: {backupFilePath}", ex);
                errors.Add(ex.Message);
                return Finish(false, $"Restore drill failed: {ex.Message}");
            }
            finally
            {
                tempCleanedUp = TryDeleteDrillDirectory(tempDirectory);
                if (pendingResult is not null)
                    pendingResult.TempCleanedUp = tempCleanedUp;
                if (!tempCleanedUp)
                    _log.LogError("Backup",
                        $"Restore drill temporary directory could not be deleted: {tempDirectory}");
            }
        }

        private static bool TryDeleteDrillDirectory(string directory)
        {
            // Release pooled SQLite handles to the throwaway file first;
            // on Windows an open pool would keep the file locked.
            try
            {
                // Pooled handles were opened under several connection
                // strings (migrator, restore engine, integrity probe);
                // clearing one pool by a reconstructed string misses
                // the others and Windows keeps drill.db locked.
                SqliteConnection.ClearAllPools();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                    "Backup.TryDeleteDrillDirectory");
            }

            for (var attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    if (Directory.Exists(directory))
                        Directory.Delete(directory, recursive: true);
                    return !Directory.Exists(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt == 9)
                    {
                        AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                            "Backup.TryDeleteDrillDirectory");
                        return false;
                    }
                    SqliteConnection.ClearAllPools();
                    Thread.Sleep(200 * (attempt + 1));
                }
            }
            return !Directory.Exists(directory);
        }

        internal static string? ResolveActiveCompanyCode()
        {
            var companyCode = ShouTech.App.AppState.CurrentCompanyCode?.Trim();
            return string.IsNullOrWhiteSpace(companyCode) ? null : companyCode;
        }

        public void PerformBackup()
        {
            var companyCode = ResolveActiveCompanyCode();
            if (companyCode is null)
                return;

            _ = CreateBackupAsync(companyCode);
        }

        public BackupResult PerformRotatedBackup()
        {
            var companyCode = ResolveActiveCompanyCode();
            if (companyCode is null)
                return new BackupResult
                {
                    Success = false,
                    Message = "No active company is selected; backup was not created."
                };

            try
            {
                var path = CreateBackupAsync(companyCode).GetAwaiter().GetResult();
                return new BackupResult { Success = true, LocalPath = path };
            }
            catch (Exception ex)
            {
                _log.LogError("Backup", "PerformRotatedBackup failed", ex);
                return new BackupResult { Success = false, Message = ex.Message };
            }
        }

        public bool IsBackupDue()
        {
            var companyCode = ResolveActiveCompanyCode();
            if (companyCode is null)
                return false;

            try
            {
                var settings = AppCfgSvc.Current.Database.Backup;
                if (!settings.Enabled || !settings.AutoBackup)
                    return false;

                var root = AppPaths.CompanyBackup(companyCode);
                if (!Directory.Exists(root))
                    return true;

                var latest = Directory.EnumerateFiles(root, "*.stb", SearchOption.TopDirectoryOnly)
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .FirstOrDefault();

                if (latest == null)
                    return true;

                var intervalHours = Math.Max(1, settings.BackupIntervalHours);
                return AppClock.UtcNow - latest.LastWriteTimeUtc >= TimeSpan.FromHours(intervalHours);
            }
            catch (Exception ex)
            {
                _log.LogError("Backup", "Unable to determine whether backup is due", ex);
                return false;
            }
        }

        private void PruneOldBackups(string directory)
        {
            try
            {
                var keep = Math.Clamp(AppCfgSvc.Current.Database.Backup.MaxBackups, 1, 1000);
                var files = Directory.EnumerateFiles(directory, "*.stb", SearchOption.TopDirectoryOnly)
                    .Select(path => new FileInfo(path))
                    .OrderByDescending(file => file.LastWriteTimeUtc)
                    .ThenByDescending(file => file.CreationTimeUtc)
                    .ThenByDescending(file => file.Name, StringComparer.Ordinal)
                    .ToList();

                foreach (var obsolete in files.Skip(keep))
                {
                    try { obsolete.Delete(); }
                    catch (Exception ex)
                    {
                        _log.LogError("Backup", $"Could not remove obsolete backup: {obsolete.FullName}", ex);
                    }
                }
            }
            catch (Exception ex)
            {
                _log.LogError("Backup", "Backup retention rotation failed", ex);
            }
        }

        public async Task<BackupResult> RunOnlineBackupCycleAsync(bool force = false, CancellationToken ct = default)
        {
            try
            {
                var companyCode = ResolveActiveCompanyCode();
                if (companyCode is null)
                    return new BackupResult
                    {
                        Success = false,
                        Message = "No active company is selected; backup was not created."
                    };

                var path = await CreateBackupAsync(companyCode, ct);
                return new BackupResult { Success = true, LocalPath = path, Uploaded = false };
            }
            catch (Exception ex)
            {
                _log.LogError("Backup", "RunOnlineBackupCycleAsync failed", ex);
                return new BackupResult { Success = false, Message = ex.Message };
            }
        }

        public Task<bool> TryUploadRotatedBackupsAsync(CancellationToken ct = default)
        {
            return Task.FromResult(false);
        }

        // ═══════════════════════════════════════════════════════════
        // v0.2.0 additions — required by BkpWin (v0.1.7 UI)
        // ═══════════════════════════════════════════════════════════

        public System.Collections.Generic.List<BkpFileInfo> ListBackups(string companyCode)
        {
            var result = new System.Collections.Generic.List<BkpFileInfo>();
            try
            {
                var dir = GetBackupDirectory(companyCode);
                if (!System.IO.Directory.Exists(dir))
                    return result;

                foreach (var fi in System.IO.Directory
                             .EnumerateFiles(dir, "*.stb", System.IO.SearchOption.TopDirectoryOnly)
                             .Select(file => new System.IO.FileInfo(file))
                             .OrderByDescending(file => file.LastWriteTimeUtc)
                             .ThenByDescending(file => file.CreationTimeUtc)
                             .ThenByDescending(file => file.Name, StringComparer.Ordinal))
                {
                    result.Add(new BkpFileInfo
                    {
                        FilePath = fi.FullName,
                        FileName = fi.Name,
                        SizeBytes = fi.Length,
                        LastWriteUtc = fi.LastWriteTimeUtc,
                        IsValid = false,
                        Status = "NotValidated"
                    });
                }
            }
            catch (Exception ex) { _log.LogError("Backup", "Listing backups failed", ex); }
            return result;
        }

        public async System.Threading.Tasks.Task<BackupValidationDetail> ValidateBackupDetailedAsync(
            string backupFilePath,
            System.Threading.CancellationToken ct = default)
        {
            var detail = new BackupValidationDetail();
            try
            {
                if (string.IsNullOrWhiteSpace(backupFilePath) || !System.IO.File.Exists(backupFilePath))
                {
                    detail.IsValid = false;
                    detail.FailureReason = "Backup file not found.";
                    return detail;
                }

                detail.IsValid = await ValidateBackupAsync(backupFilePath, ct);
                if (!detail.IsValid)
                    detail.FailureReason = "Backup integrity validation failed.";
            }
            catch (System.Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "Backup.ValidateBackupDetailedAsync");
                detail.IsValid = false;
                detail.FailureReason = ex.Message;
            }
            return detail;
        }

        public string GetBackupDirectory(string companyCode)
        {
            try
            {
                var dir = AppPaths.CompanyBackup(companyCode);

                System.IO.Directory.CreateDirectory(dir);
                return dir;
            }
            catch (Exception exL1145)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL1145, "Backup.GetBackupDirectory");
                // Never fall back to a second folder: creation, the
                // backup table, and Open Folder must always name the
                // same company directory.
                throw;
            }
        }
		
		
	}

}
