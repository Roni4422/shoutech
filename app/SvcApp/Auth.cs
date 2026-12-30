// ========================================================================
// FILE: Services/Auth.cs
// PROJECT: SHOUTECH ERP — Authentication, session, password hashing
// Merged: UsrAccLvl, IAuthSvc, UsrSession, SessionManager, PwdHash, AuthServ
// ========================================================================

#nullable enable

using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Common;
using ShouTech.App.Configuration;

using ShouTech.Domain;
using ShouTech.Infrastructure;
namespace ShouTech.App.Services
{

    // ========== UsrAccLvl.cs ==========
public enum UsrAccLvl
    {
        Viewer = 0,
        User = 1,
        Administrator = 2
    }

    // ========== IAuthSvc.cs ==========
public interface IAuthSvc
    {
        Task<AuthResult> LoginAsync(string username, string password);
        Task LogoutAsync();
        Task<UserInfo?> GetCurrentUserAsync();
        bool IsAuthenticated { get; }
    }

    public class AuthResult
    {
        public bool Success { get; set; }
        public string Message { get; set; } = string.Empty;
        public UserInfo? User { get; set; }
        public string? Token { get; set; }

        /// <summary>
        /// Catalog error code for a failed sign-in (AUTH-2xxx). Carried
        /// for coded logging only: the user-facing message deliberately
        /// stays the generic invalid-credentials text for every failure,
        /// so the code never leaks whether an account exists or is locked.
        /// </summary>
        public string? ErrorCode { get; set; }

        /// <summary>Defined POS terminal code when the different POS
        /// entry password was used; login must open only that POS.</summary>
        public string? PosTerminalCode { get; set; }
    }

    public class UserInfo
    {
        public string Id { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
        public string RoleCode { get; set; } = string.Empty;
        public UsrAccLvl AccessLevel { get; set; } = UsrAccLvl.User;
        public bool IsSuperAdmin { get; set; }
        public string[]? Permissions { get; set; }
        public string? CompanyId { get; set; }
        public string? CompanyName { get; set; }
        public bool IsAuthenticated { get; set; }
        public DateTime LastLogin { get; set; }
        public string? AvatarUrl { get; set; }

        public bool IsAdministrator => AccessLevel == UsrAccLvl.Administrator || IsSuperAdmin;
        public bool IsViewer => AccessLevel == UsrAccLvl.Viewer;
        public bool IsReadOnly => IsViewer;
    }

    // ========== UsrSession.cs ==========
/// <summary>
    /// Application-wide authenticated session snapshot for shell UI and services.
    /// </summary>
    public static class UsrSession
    {
        public static UserInfo? Current { get; private set; }

        public static bool IsAuthenticated => Current?.IsAuthenticated == true;
        public static bool IsAdministrator => Current?.IsAdministrator == true;
        public static bool IsViewer => Current?.IsViewer == true;
        public static bool IsReadOnly => Current?.IsReadOnly == true;

        public static void Apply(UserInfo? user) => Current = user;

        public static void Clear() => Current = null;
    }

    // ========== SessionManager.cs ==========
/// <summary>
    /// </summary>
    public class SessionManager : ISessionManager
    {
        public string? CurrentUser { get; set; }
        public bool IsLoggedIn => !string.IsNullOrEmpty(CurrentUser);

        public void Login(string username)
        {
            CurrentUser = username;
            AppHost.Logging.LogInfo("Session", $"✅ User session started: {username}");
        }

        public void Logout()
        {
            if (CurrentUser != null)
            {
                AppHost.Logging.LogInfo("Session", $"🚪 User session ended: {CurrentUser}");
                CurrentUser = null;
            }
        }
    }

    // ========== PwdHash.cs ==========
/// <summary>
    /// Enterprise password hashing service.
    ///
    /// This class is intentionally stateless and thread-safe.
    /// </summary>
    public static class PwdHash
    {
        // --------------------------------------------------------------------
        // Current algorithm
        // --------------------------------------------------------------------

        private const string CurrentAlgorithm = "PBKDF2-SHA512";
        private const string CurrentVersion = "v1";

        // 64 bytes = 512 bits.
        private const int SaltSizeBytes = 64;
        private const int HashSizeBytes = 64;

        // PBKDF2 work factor.
        //
        // This value is deliberately centralized so it can be increased
        // in a future migration without changing the public API.
        private const int DefaultIterations = 600_000;

        // Maximum accepted work factor when reading a stored versioned hash.
        //
        // This prevents a corrupted/tampered database value from forcing the
        // application to perform an absurd amount of CPU work.
        private const int MaximumAcceptedIterations = 2_000_000;

        // --------------------------------------------------------------------
        // Public API
        // --------------------------------------------------------------------

        /// <summary>
        /// Creates a secure password hash and salt.
        ///
        /// The resulting values are intended to be stored separately in:
        ///
        ///     PasswordHash
        ///     PasswordSalt
        ///
        /// The returned hash is versioned so future algorithms can be
        /// introduced without breaking existing accounts.
        /// </summary>
        public static PasswordHashResult Create(
            string password,
            int iterations = DefaultIterations)
        {
            ValidatePassword(password);

            if (iterations < 100_000)
                throw new ArgumentOutOfRangeException(
                    nameof(iterations),
                    "Password hashing iterations are too low.");

            if (iterations > MaximumAcceptedIterations)
                throw new ArgumentOutOfRangeException(
                    nameof(iterations),
                    "Password hashing iterations exceed the allowed maximum.");

            var salt = RandomNumberGenerator.GetBytes(SaltSizeBytes);

            var derivedKey = Rfc2898DeriveBytes.Pbkdf2(
                password: password,
                salt: salt,
                iterations: iterations,
                hashAlgorithm: HashAlgorithmName.SHA512,
                outputLength: HashSizeBytes);

            var hashBase64 = Convert.ToBase64String(derivedKey);
            var saltBase64 = Convert.ToBase64String(salt);

            // Store algorithm/version/iterations with the hash.
            //
            // Example:
            //
            // v1$PBKDF2-SHA512$600000$<hash>
            //
            var versionedHash =
                string.Join(
                    "$",
                    CurrentVersion,
                    CurrentAlgorithm,
                    iterations.ToString(CultureInfo.InvariantCulture),
                    hashBase64);

            return new PasswordHashResult(
                Hash: versionedHash,
                Salt: saltBase64,
                Algorithm: CurrentAlgorithm,
                Version: CurrentVersion,
                Iterations: iterations);
        }

        /// <summary>
        /// Verifies a password against the stored hash and salt.
        ///
        /// This method never throws for an invalid credential value.
        /// It returns false instead.
        /// </summary>
        public static bool Verify(
            string password,
            string storedHash,
            string storedSalt)
        {
            if (string.IsNullOrEmpty(password))
                return false;

            if (string.IsNullOrWhiteSpace(storedHash))
                return false;

            if (string.IsNullOrWhiteSpace(storedSalt))
                return false;

            try
            {
                // Current enterprise versioned format.
                if (TryParseVersionedHash(
                        storedHash,
                        out var algorithm,
                        out var iterations,
                        out var expectedHash))
                {
                    if (!string.Equals(
                            algorithm,
                            CurrentAlgorithm,
                            StringComparison.Ordinal))
                    {
                        return false;
                    }

                    if (iterations < 100_000 ||
                        iterations > MaximumAcceptedIterations)
                    {
                        return false;
                    }

                    var salt = Convert.FromBase64String(storedSalt);

                    if (salt.Length < 16)
                        return false;

                    var actualHash = Rfc2898DeriveBytes.Pbkdf2(
                        password: password,
                        salt: salt,
                        iterations: iterations,
                        hashAlgorithm: HashAlgorithmName.SHA512,
                        outputLength: expectedHash.Length);

                    return CryptographicOperations.FixedTimeEquals(
                        actualHash,
                        expectedHash);
                }

                // ----------------------------------------------------------------
                // Legacy compatibility
                // ----------------------------------------------------------------
                //
                // IMPORTANT:
                // We intentionally keep this conservative.
                //
                // The old project did not provide PwdHash.cs, therefore we do
                // not assume the exact legacy algorithm.
                //
                // A legacy database must be migrated only after its actual
                // hash format is identified.
                //
                // We do NOT guess an algorithm here.
                // ----------------------------------------------------------------

                return VerifyKnownLegacyFormat(
                    password,
                    storedHash,
                    storedSalt);
            }
            catch (FormatException exL298)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL298, "Auth.Verify");
                return false;
            }
            catch (CryptographicException exL302)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL302, "Auth.Verify");
                return false;
            }
            catch (ArgumentException exL306)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL306, "Auth.Verify");
                return false;
            }
        }

        /// <summary>
        /// Determines whether the stored password should be upgraded.
        ///
        /// Currently:
        ///     true  = legacy / obsolete / lower work factor
        ///     false = current secure format
        /// </summary>
        public static bool NeedsRehash(
            string storedHash,
            int desiredIterations = DefaultIterations)
        {
            if (string.IsNullOrWhiteSpace(storedHash))
                return true;

            if (!TryParseVersionedHash(
                    storedHash,
                    out var algorithm,
                    out var iterations,
                    out _))
            {
                // Unknown/legacy format.
                return true;
            }

            return !string.Equals(
                       algorithm,
                       CurrentAlgorithm,
                       StringComparison.Ordinal)
                   || iterations < desiredIterations;
        }

        /// <summary>
        /// Generates a new password hash after a successful login when the
        /// existing hash needs upgrading.
        /// </summary>
        public static PasswordHashResult Rehash(
            string password,
            int iterations = DefaultIterations)
        {
            return Create(password, iterations);
        }

        // --------------------------------------------------------------------
        // Validation
        // --------------------------------------------------------------------

        private static void ValidatePassword(string password)
		{
			ArgumentNullException.ThrowIfNull(password);

			if (password.Length == 0)
				throw new ArgumentException(
					"Password cannot be empty.",
					nameof(password));

			// Do not impose an unnecessarily small maximum.
			//
			// 1024 characters is more than enough for normal ERP accounts
			// while preventing pathological input sizes.
			if (password.Length > 1024)
				throw new ArgumentException(
					"Password exceeds the maximum supported length.",
					nameof(password));
		}
        // --------------------------------------------------------------------
        // Versioned hash parsing
        // --------------------------------------------------------------------

        private static bool TryParseVersionedHash(
            string storedHash,
            out string algorithm,
            out int iterations,
            out byte[] expectedHash)
        {
            algorithm = string.Empty;
            iterations = 0;
            expectedHash = Array.Empty<byte>();

            var parts = storedHash.Split('$');

            if (parts.Length != 4)
                return false;

            if (!string.Equals(
                    parts[0],
                    CurrentVersion,
                    StringComparison.Ordinal))
            {
                return false;
            }

            algorithm = parts[1];

            if (!int.TryParse(
                    parts[2],
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out iterations))
            {
                return false;
            }

            if (iterations < 100_000 ||
                iterations > MaximumAcceptedIterations)
            {
                return false;
            }

            try
            {
                expectedHash = Convert.FromBase64String(parts[3]);
            }
            catch (FormatException exL424)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL424, "Auth.TryParseVersionedHash");
                return false;
            }

            if (expectedHash.Length != HashSizeBytes)
                return false;

            return true;
        }

        // --------------------------------------------------------------------
        // Legacy handling
        // --------------------------------------------------------------------

        private static bool VerifyKnownLegacyFormat(
            string password,
            string storedHash,
            string storedSalt)
        {
            /*
             * SECURITY NOTE
             * -------------
             *
             * The existing AuthServ referenced PwdHash.Verify(), but the actual
             * implementation was not present in the supplied Services files.
             *
             * Therefore we deliberately DO NOT guess whether the old system
             * used:
             *
             *     SHA256
             *     SHA512
             *     PBKDF2
             *     BCrypt
             *     another custom format
             *
             * Guessing here could silently authenticate against an incorrect
             * representation.
             *
             * Once the existing database hash format is confirmed, this method
             * can be implemented as an explicit migration adapter.
             */

            _ = password;
            _ = storedHash;
            _ = storedSalt;

            return false;
        }
    }

    // =========================================================================
    // Result object
    // =========================================================================

    /// <summary>
    /// Complete password hash metadata.
    /// </summary>
    public sealed record PasswordHashResult(
        string Hash,
        string Salt,
        string Algorithm,
        string Version,
        int Iterations);

    // ========== PwdPolicy.cs (Phase 4) ==========
/// <summary>
/// Central password policy enforcement. Company administrator passwords
/// must contain at least four characters; users choose the characters and
/// may use letters, digits, symbols, or any combination. A maximum length
/// still protects storage and hashing operations. Validation never throws
/// for a weak password.
/// </summary>
public static class PwdPolicy
{
    public static IReadOnlyList<string> Validate(string? password, PasswordPolicySettings policy, string? username = null)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var errors = new List<string>();

        if (string.IsNullOrEmpty(password))
        {
            errors.Add("Password is required.");
            return errors;
        }

        // Honor the configured minimum while keeping the product safety
        // floor and documented maximum. Character composition remains optional.
        var minLength = Math.Clamp(policy.MinLength, 4, 128);
        var maxLength = Math.Clamp(policy.MaxLength, minLength, 128);
        if (password.Length < minLength)
            errors.Add($"Password must be at least {minLength} characters long.");
        if (password.Length > maxLength)
            errors.Add($"Password must not exceed {maxLength} characters.");
        if (policy.RequireUppercase && !password.Any(char.IsUpper))
            errors.Add("Password must contain at least one uppercase letter.");
        if (policy.RequireLowercase && !password.Any(char.IsLower))
            errors.Add("Password must contain at least one lowercase letter.");
        if (policy.RequireDigit && !password.Any(char.IsDigit))
            errors.Add("Password must contain at least one digit.");
        if (policy.RequireSpecialChar && !password.Any(ch => !char.IsLetterOrDigit(ch)))
            errors.Add("Password must contain at least one special character.");

        return errors;
    }

    /// <summary>Validates against the configured policy (AppCfgSvc Security section).</summary>
    public static IReadOnlyList<string> ValidateConfigured(string? password, string? username = null)
        => Validate(password, AppCfgSvc.Current?.Security?.PasswordPolicy ?? new PasswordPolicySettings(), username);
}

    // ========== LoginLockout.cs (Phase 4) ==========
/// <summary>
/// Pure lockout state machine (Phase 4). AuthServ persists
/// <see cref="State"/> on the users row (failed_login_count / locked_until)
/// and on the local company-admin record; this type owns the transitions so
/// they are unit-testable without a database:
///   failure below threshold  → count + 1, no lock
///   failure at threshold     → locked until now + lockout minutes
///   success                  → clean state
///   locked and not expired   → login is refused before password verification
/// </summary>
public static class LoginLockout
{
    public readonly record struct State(int FailedCount, DateTime? LockedUntilUtc);

    public static readonly State Clean = new(0, null);

    public static bool IsLocked(State state, DateTime nowUtc)
        => state.LockedUntilUtc is { } until && until > nowUtc;

    public static State RegisterFailure(State state, DateTime nowUtc, int maxAttempts, int lockoutMinutes)
    {
        maxAttempts = Math.Max(1, maxAttempts);
        lockoutMinutes = Math.Max(1, lockoutMinutes);
        var count = state.FailedCount + 1;
        return count >= maxAttempts
            ? new State(count, nowUtc.AddMinutes(lockoutMinutes))
            : new State(count, null);
    }

    public static State RegisterSuccess() => Clean;

    /// <summary>Configured limits (SecuritySettings; defaults 5 attempts / 15 minutes).</summary>
    public static (int MaxAttempts, int LockoutMinutes) GetConfiguredLimits()
    {
        var security = AppCfgSvc.Current?.Security;
        return (Math.Max(1, security?.MaxLoginAttempts ?? 5),
                Math.Max(1, security?.LockoutDurationMinutes ?? 15));
    }
}

    // ========== SecurityAuditLog.cs (Phase 4) ==========
/// <summary>
/// Durable security audit writer (Phase 4): inserts into the
/// security_audit_log table (migration 029) in the active company database.
/// Best-effort by design — an audit failure must never change an
/// authentication outcome — but failures are logged. Passwords are never
/// written. Also used by DatWin for data-export governance events.
/// </summary>
public static class SecurityAuditLog
{
    public const string LoginSuccess = "LOGIN_SUCCESS";
    public const string LoginFailure = "LOGIN_FAILURE";
    public const string AccountLocked = "ACCOUNT_LOCKED";
    public const string LoginLocked = "LOGIN_LOCKED";
    public const string DataExport = "DATA_EXPORT";
    public const string DataExportDenied = "DATA_EXPORT_DENIED";
    public const string DataImport = "DATA_IMPORT";
    public const string DataImportDenied = "DATA_IMPORT_DENIED";
    public const string BackupRestoreDrill = "BACKUP_RESTORE_DRILL";
    // Issue 41 audit-completeness additions: session end, backup
    // lifecycle and per-user permission changes were previously only
    // in the file log (or nowhere), so the chained security log could
    // not answer who logged out, who took/restored a backup, or who
    // changed a user's permissions.
    public const string Logout = "LOGOUT";
    public const string BackupCreated = "BACKUP_CREATED";
    public const string BackupCreateFailed = "BACKUP_CREATE_FAILED";
    public const string BackupRestored = "BACKUP_RESTORED";
    public const string BackupRestoreFailed = "BACKUP_RESTORE_FAILED";
    public const string BackupDenied = "BACKUP_DENIED";
    public const string PermissionChanged = "PERMISSION_CHANGED";
    public const string AccessDenied = "ACCESS_DENIED";
    public const string TaxSettingsEnabled = "TAX_SETTINGS_ENABLED";
    public const string TaxSettingsDisabled = "TAX_SETTINGS_DISABLED";
    public const string TaxRuleSaved = "TAX_RULE_SAVED";
    public const string TaxProgramSaved = "TAX_PROGRAM_SAVED";
    public const string LicenseValidated = "LICENSE_VALIDATED";
    public const string LicenseBlocked = "LICENSE_BLOCKED";
    public const string LicenseImported = "LICENSE_IMPORTED";
    public const string LicenseProviderFallthrough = "LICENSE_PROVIDER_FALLTHROUGH";
    public const string DemoModeEntered = "DEMO_MODE_ENTERED";
    public const string DemoModeCleared = "DEMO_MODE_CLEARED";
    public const string TrialStarted = "TRIAL_STARTED";
    public const string LicenseDeviceDifference = "LICENSE_DEVICE_DIFFERENCE";
    public const string PrintDesignSaved = "PRINT_DESIGN_SAVED";
    public const string PosEntryPasswordSet = "POS_ENTRY_PASSWORD_SET";
    public const string PosEntryPasswordCleared = "POS_ENTRY_PASSWORD_CLEARED";
    public const string PosDirectLogin = "POS_DIRECT_LOGIN";
    public const string EulaAccepted = "EULA_ACCEPTED";
    public const string EinvoiceConfigSaved = "EINVOICE_CONFIG_SAVED";
    public const string EinvoiceGenerated = "EINVOICE_GENERATED";
    public const string EinvoiceSubmitClaimed = "EINVOICE_SUBMIT_CLAIMED";
    public const string EinvoiceSubmitted = "EINVOICE_SUBMITTED";
    public const string EinvoiceOutcomeUnknown = "EINVOICE_OUTCOME_UNKNOWN";
    // Report row audit marks (migration 219, RptAudit service).
    public const string ReportRowAuditMark = "REPORT_ROW_AUDIT_MARK";
    public const string ReportRowAuditClear = "REPORT_ROW_AUDIT_CLEAR";
    public const string EinvoiceOnboarding = "EINVOICE_ONBOARDING";

    /// <summary>
    /// Synchronous best-effort audit entry for synchronous business services.
    /// Call only after the business transaction commits; audit failure must not
    /// roll back a completed business operation.
    /// </summary>
    public static void Write(string? companyCode, object? userId, string username, string eventType, string? details = null)
    {
        try
        {
            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            var isPostgreSql = DatabaseRuntime.IsPostgreSql();
            using DbConnection connection = isPostgreSql
                ? new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString))
                : new SqliteConnection(connectionString);
            connection.Open();

            using (var exists = connection.CreateCommand())
            {
                exists.CommandText = isPostgreSql
                    ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'security_audit_log'"
                    : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'security_audit_log'";
                if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                    return;
            }

            // Migration 179: the row is hash-chained (AuditChain SEC)
            // in its own transaction so the head lock, the row and the
            // head advance commit together; pre-179 keeps legacy shape.
            using var tx = connection.BeginTransaction();
            var provider = isPostgreSql ? "PostgreSQL" : "SQLite";
            var companyGuid = ResolveCompanyGuid(connection, tx, companyCode);
            var userGuid = ConvertUserGuid(userId);
            var user = string.IsNullOrWhiteSpace(username) ? "(unknown)" : username.Trim();
            var stamp = AuditChain.Begin(connection, tx, provider, AuditChain.StreamSecurity);
            var rowHash = stamp is null ? null : AuditChain.Hash(
                AuditChain.StreamSecurity, stamp,
                AuditChain.NormalizeId(companyGuid), AuditChain.NormalizeId(userGuid),
                user, eventType, details);
            using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = stamp is null
                ? """
                  INSERT INTO security_audit_log (company_id, user_id, username, event_type, details)
                  VALUES (@company, @uid, @user, @event, @details)
                  """
                : """
                  INSERT INTO security_audit_log
                      (company_id, user_id, username, event_type, details,
                       occurred_at, chain_seq, prev_hash, row_hash)
                  VALUES (@company, @uid, @user, @event, @details,
                          @at, @seq, @prev, @hash)
                  """;
            Add(command, "@company", IdParameter(companyGuid, isPostgreSql));
            Add(command, "@uid", IdParameter(userGuid, isPostgreSql));
            Add(command, "@user", user);
            Add(command, "@event", eventType);
            Add(command, "@details", (object?)details ?? DBNull.Value);
            if (stamp is not null)
            {
                Add(command, "@at", AuditChain.AtParameter(provider, stamp.At));
                Add(command, "@seq", stamp.Seq);
                Add(command, "@prev", stamp.PrevHash);
                Add(command, "@hash", rowHash!);
            }
            command.ExecuteNonQuery();
            if (stamp is not null)
                AuditChain.Advance(connection, tx, provider, AuditChain.StreamSecurity, stamp, rowHash!);
            tx.Commit();
        }
        catch (Exception ex)
        {
            try { AppHost.Logging.LogWarning("SecurityAudit", $"Security audit write failed ({eventType}): {ex.Message}"); }
            catch { /* audit logging must never break a committed business operation */ }
        }
    }

    public static async Task WriteAsync(string? companyCode, object? userId, string username, string eventType, string? details = null)
    {
        try
        {
            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            var isPostgreSql = DatabaseRuntime.IsPostgreSql();
            await using var connection = isPostgreSql
                ? (DbConnection)new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString))
                : new SqliteConnection(connectionString);
            await connection.OpenAsync();

            if (!await TableExistsAsync(connection, isPostgreSql))
                return;

            await using var tx = await connection.BeginTransactionAsync();
            var provider = isPostgreSql ? "PostgreSQL" : "SQLite";
            var companyGuid = ResolveCompanyGuid(connection, tx, companyCode);
            var userGuid = ConvertUserGuid(userId);
            var user = string.IsNullOrWhiteSpace(username) ? "(unknown)" : username.Trim();
            var stamp = await AuditChain.BeginAsync(connection, tx, provider, AuditChain.StreamSecurity);
            var rowHash = stamp is null ? null : AuditChain.Hash(
                AuditChain.StreamSecurity, stamp,
                AuditChain.NormalizeId(companyGuid), AuditChain.NormalizeId(userGuid),
                user, eventType, details);
            await using var command = connection.CreateCommand();
            command.Transaction = tx;
            command.CommandText = stamp is null
                ? """
                  INSERT INTO security_audit_log (company_id, user_id, username, event_type, details)
                  VALUES (@company, @uid, @user, @event, @details)
                  """
                : """
                  INSERT INTO security_audit_log
                      (company_id, user_id, username, event_type, details,
                       occurred_at, chain_seq, prev_hash, row_hash)
                  VALUES (@company, @uid, @user, @event, @details,
                          @at, @seq, @prev, @hash)
                  """;
            Add(command, "@company", IdParameter(companyGuid, isPostgreSql));
            Add(command, "@uid", IdParameter(userGuid, isPostgreSql));
            Add(command, "@user", user);
            Add(command, "@event", eventType);
            Add(command, "@details", (object?)details ?? DBNull.Value);
            if (stamp is not null)
            {
                Add(command, "@at", AuditChain.AtParameter(provider, stamp.At));
                Add(command, "@seq", stamp.Seq);
                Add(command, "@prev", stamp.PrevHash);
                Add(command, "@hash", rowHash!);
            }
            await command.ExecuteNonQueryAsync();
            if (stamp is not null)
                await AuditChain.AdvanceAsync(connection, tx, provider, AuditChain.StreamSecurity, stamp, rowHash!);
            await tx.CommitAsync();
        }
        catch (Exception ex)
        {
            try { AppHost.Logging.LogWarning("SecurityAudit", $"Security audit write failed ({eventType}): {ex.Message}"); }
            catch { /* logging must never throw into an auth path */ }
        }
    }

    private static Guid? ConvertUserGuid(object? userId)
        => userId is not null && Guid.TryParse(userId.ToString(), out var guid) ? guid : null;

    private static object IdParameter(Guid? id, bool isPostgreSql)
        => id is null ? DBNull.Value : isPostgreSql ? id.Value : id.Value.ToString("D");

    private static Guid? ResolveCompanyGuid(DbConnection connection, DbTransaction tx, string? companyCode)
    {
        if (string.IsNullOrWhiteSpace(companyCode)) return null;
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = "SELECT company_id FROM companies WHERE company_code = @code";
        Add(command, "@code", companyCode.Trim());
        var value = command.ExecuteScalar();
        if (value is null or DBNull) return null;
        return value is Guid guid
            ? guid
            : Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var parsed)
                ? parsed : null;
    }

    private static async Task<bool> TableExistsAsync(DbConnection connection, bool isPostgreSql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = isPostgreSql
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'security_audit_log'"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'security_audit_log'";
        var result = await command.ExecuteScalarAsync();
        return Convert.ToInt64(result, CultureInfo.InvariantCulture) > 0;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}

    // ========== AuthServ.cs ==========
public sealed class AuthServ : IAuthSvc
{
    private sealed record DbUserCredential(
        string UserId,
        string Username,
        string PasswordHash,
        string PasswordSalt,
        string FullName,
        string Email,
        string CompanyCode,
        string CompanyName,
        string RoleCode,
        string RoleName,
        int FailedLoginCount,
        DateTime? LockedUntilUtc);

    /// <summary>Outcome of a database credential check (Phase 4 lockout/audit).</summary>
    private enum DbLoginKind
    {
        Success,
        BadCredentials,
        NotFound,
        /// <summary>Account was already locked; the password was not evaluated.</summary>
        Locked,
        /// <summary>This failure reached the threshold and locked the account.</summary>
        LockedNow,
        /// <summary>Legacy duplicate: the passcode matches more than one
        /// active account, so it cannot identify the user.</summary>
        AmbiguousPasscode
    }

    private sealed record DbLoginAttempt(UserInfo? User, DbLoginKind Kind, string? UserId)
    {
        public static readonly DbLoginAttempt NotFound = new(null, DbLoginKind.NotFound, null);
        public static DbLoginAttempt BadCredentials(string? userId) => new(null, DbLoginKind.BadCredentials, userId);
    }

    private UserInfo? _currentUser;

    public bool IsAuthenticated => _currentUser?.IsAuthenticated == true;

    public async Task<AuthResult> LoginAsync(string username, string password)
    {
        var normalizedUser = username?.Trim() ?? string.Empty;
        var hasUsername = !string.IsNullOrWhiteSpace(normalizedUser);

        if (string.IsNullOrWhiteSpace(password))
            return Failed();

        var companyCode = AppState.CurrentCompanyCode ?? string.Empty;
        if (string.IsNullOrWhiteSpace(companyCode))
            return Failed();

        if (hasUsername)
        {
            var localCompany = await CoLocalStore.FindUserCompanyAsync(companyCode, normalizedUser, password);
            if (localCompany != null)
            {
                await SecurityAuditLog.WriteAsync(companyCode, null, normalizedUser,
                    SecurityAuditLog.LoginSuccess, "Local company administrator sign-in.");
                return await SucceedAsync(BuildCompanyAdminUser(normalizedUser, localCompany));
            }

            string? posTerminal = null;
            try { posTerminal = PosTermRepo.FindEntryTerminalCode(normalizedUser, password); }
            catch (Exception exPos)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exPos, "Auth.LoginAsync.PosDirectLookup");
            }
            if (!string.IsNullOrWhiteSpace(posTerminal))
            {
                var posAttempt = await TryPosDirectLoginAsync(companyCode, normalizedUser);
                if (posAttempt.Kind == DbLoginKind.Success)
                {
                    var posResult = await SucceedAsync(posAttempt.User!, posTerminal);
                    await SecurityAuditLog.WriteAsync(companyCode, posAttempt.UserId, normalizedUser,
                        posResult.Success ? SecurityAuditLog.PosDirectLogin : SecurityAuditLog.LoginFailure,
                        posResult.Success
                            ? $"Direct POS entry for defined terminal {posTerminal}."
                            : $"Direct POS entry denied for defined terminal {posTerminal}: no POS selling permission.");
                    return posResult;
                }
                if (posAttempt.Kind == DbLoginKind.Locked)
                {
                    await SecurityAuditLog.WriteAsync(companyCode, posAttempt.UserId, normalizedUser,
                        SecurityAuditLog.LoginLocked, "Direct POS entry refused: account is locked.");
                    return Failed(ErrorCodes.AccountLocked);
                }
                await SecurityAuditLog.WriteAsync(companyCode, posAttempt.UserId, normalizedUser,
                    SecurityAuditLog.LoginFailure, "Direct POS entry refused: user not found or inactive.");
                return Failed();
            }

            var attempt = await TryLoginFromDatabaseAsync(companyCode, normalizedUser, password);
            switch (attempt.Kind)
            {
                case DbLoginKind.Success:
                    await SecurityAuditLog.WriteAsync(companyCode, attempt.UserId, normalizedUser,
                        SecurityAuditLog.LoginSuccess, "Database sign-in.");
                    return await SucceedAsync(attempt.User!);
                case DbLoginKind.Locked:
                    await SecurityAuditLog.WriteAsync(companyCode, attempt.UserId, normalizedUser,
                        SecurityAuditLog.LoginLocked, "Sign-in refused: account is locked.");
                    AuditSecurityViolation("LoginLocked", $"Locked account sign-in attempt | user={normalizedUser} | company={companyCode}", normalizedUser);
                    return Failed(ErrorCodes.AccountLocked);
                case DbLoginKind.LockedNow:
                    await SecurityAuditLog.WriteAsync(companyCode, attempt.UserId, normalizedUser,
                        SecurityAuditLog.AccountLocked, "Account locked after repeated failed sign-ins.");
                    AuditSecurityViolation("AccountLocked", $"Account locked after repeated failed sign-ins | user={normalizedUser} | company={companyCode}", normalizedUser);
                    return Failed(ErrorCodes.AccountLockedNow);
                default:
                    await SecurityAuditLog.WriteAsync(companyCode, attempt.UserId, normalizedUser,
                        SecurityAuditLog.LoginFailure,
                        attempt.Kind == DbLoginKind.BadCredentials ? "Invalid password." : "User not found or inactive.");
                    return Failed();
            }
        }
        else
        {
            return await LoginByPasscodeThrottledAsync(companyCode, password);
        }
    }

    /// <summary>
    /// Password-only sign-in behind the persisted global throttle
    /// (PasscodeThrottle, migration 198): a locked throttle refuses
    /// before any password verification, every failure counts, and a
    /// success clears the count. Username sign-in never touches this.
    /// If the company database cannot be reached the throttle cannot
    /// be read; the attempt proceeds (database passcode sign-in will
    /// fail on its own) and the gap is reported, never silent.
    /// </summary>
    private static async Task<AuthResult> LoginByPasscodeThrottledAsync(
        string companyCode, string password)
    {
        var isPostgres = !DatabaseRuntime.IsSqlite(DatabaseRuntime.GetProvider());
        var connectionString = DatabaseRuntime.GetConnectionString();
        DbConnection? throttleConnection = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                throttleConnection = isPostgres
                    ? new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString))
                    : new SqliteConnection(connectionString);
                await throttleConnection.OpenAsync();
                var state = await PasscodeThrottle.LoadAsync(
                    throttleConnection, isPostgres, companyCode);
                if (LoginLockout.IsLocked(state, AppClock.UtcNow))
                {
                    await SecurityAuditLog.WriteAsync(companyCode, null, "(passcode)",
                        SecurityAuditLog.LoginLocked,
                        "Passcode sign-in refused: global passcode throttle is locked.");
                    await throttleConnection.DisposeAsync();
                    return Failed(ErrorCodes.AccountLocked,
                        "Password-only sign-in is temporarily locked after repeated " +
                        "failed attempts. Wait for the lockout to end, sign in with " +
                        "your username, or ask an administrator for help.");
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                "Auth.LoginByPasscodeThrottledAsync.Load");
            throttleConnection?.Dispose();
            throttleConnection = null;
        }

        var result = await LoginByPasscodeAsync(companyCode, password);

        if (throttleConnection is not null)
        {
            try
            {
                if (result.Success)
                {
                    await PasscodeThrottle.ResetAsync(
                        throttleConnection, isPostgres, companyCode);
                }
                else
                {
                    var next = await PasscodeThrottle.RegisterFailureAsync(
                        throttleConnection, isPostgres, companyCode, AppClock.UtcNow);
                    if (next.LockedUntilUtc is not null)
                    {
                        await SecurityAuditLog.WriteAsync(companyCode, null, "(passcode)",
                            SecurityAuditLog.AccountLocked,
                            "Global passcode throttle locked after repeated failed passcode attempts.");
                        AuditSecurityViolation("PasscodeThrottleLocked",
                            $"Passcode throttle locked | company={companyCode}", "(passcode)");
                    }
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                    "Auth.LoginByPasscodeThrottledAsync.Record");
            }
            finally
            {
                await throttleConnection.DisposeAsync();
            }
        }
        return result;
    }

    private static async Task<AuthResult> LoginByPasscodeAsync(string companyCode, string password)
    {
            var localCompany = await CoLocalStore.FindCompanyAdminByPasswordAsync(companyCode, password);
            if (localCompany != null && !string.IsNullOrWhiteSpace(localCompany.AdminUsername))
            {
                // Legacy duplicate: the same password also belongs to a
                // different database user, so it cannot identify the
                // administrator. Guide to a reset instead of silently
                // signing in as the administrator.
                if (await PasscodeMatchesOtherDbUserAsync(
                        companyCode, password, localCompany.AdminUsername.Trim()))
                {
                    await SecurityAuditLog.WriteAsync(companyCode, null, "(passcode)",
                        SecurityAuditLog.LoginFailure,
                        "Passcode matches the local administrator and another active account (duplicate passwords).");
                    return AmbiguousPasscodeFailed();
                }
                await SecurityAuditLog.WriteAsync(companyCode, null, localCompany.AdminUsername.Trim(),
                    SecurityAuditLog.LoginSuccess, "Local company administrator passcode sign-in.");
                return await SucceedAsync(BuildCompanyAdminUser(localCompany.AdminUsername.Trim(), localCompany));
            }

            // Password-only direct POS entry: the defined
            // terminal's different password identifies the till and
            // its one permitted cashier (hide-username login).
            (string TerminalCode, string Username)? posOnly = null;
            try { posOnly = PosTermRepo.FindEntryByPasswordOnly(password); }
            catch (Exception exPosOnly)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exPosOnly, "Auth.LoginAsync.PosDirectPasswordOnlyLookup");
            }
            if (posOnly is { } posEntry)
            {
                // Legacy duplicate: a terminal entry password that also
                // belongs to a different user cannot identify the till.
                if (await PasscodeMatchesOtherDbUserAsync(
                        companyCode, password, posEntry.Username))
                {
                    await SecurityAuditLog.WriteAsync(companyCode, null, "(passcode)",
                        SecurityAuditLog.LoginFailure,
                        "Passcode matches a POS terminal and another active account (duplicate passwords).");
                    return AmbiguousPasscodeFailed();
                }
                var posAttempt = await TryPosDirectLoginAsync(companyCode, posEntry.Username);
                if (posAttempt.Kind == DbLoginKind.Success)
                {
                    var posResult = await SucceedAsync(posAttempt.User!, posEntry.TerminalCode);
                    await SecurityAuditLog.WriteAsync(companyCode, posAttempt.UserId, posEntry.Username,
                        posResult.Success ? SecurityAuditLog.PosDirectLogin : SecurityAuditLog.LoginFailure,
                        posResult.Success
                            ? $"Direct POS entry (password only) for defined terminal {posEntry.TerminalCode}."
                            : $"Direct POS entry denied for defined terminal {posEntry.TerminalCode}: no POS selling permission.");
                    return posResult;
                }
                if (posAttempt.Kind == DbLoginKind.Locked)
                {
                    await SecurityAuditLog.WriteAsync(companyCode, posAttempt.UserId, posEntry.Username,
                        SecurityAuditLog.LoginLocked, "Direct POS entry refused: account is locked.");
                    return Failed(ErrorCodes.AccountLocked);
                }
                await SecurityAuditLog.WriteAsync(companyCode, posAttempt.UserId, posEntry.Username,
                    SecurityAuditLog.LoginFailure, "Direct POS entry refused: user not found or inactive.");
                return Failed();
            }

            var attempt = await TryLoginFromDatabaseByPasscodeAsync(companyCode, password);
            switch (attempt.Kind)
            {
                case DbLoginKind.Success:
                    await SecurityAuditLog.WriteAsync(companyCode, attempt.UserId, attempt.User!.Username,
                        SecurityAuditLog.LoginSuccess, "Database passcode sign-in.");
                    return await SucceedAsync(attempt.User!);
                case DbLoginKind.Locked:
                    await SecurityAuditLog.WriteAsync(companyCode, attempt.UserId, "(passcode)",
                        SecurityAuditLog.LoginLocked, "Passcode sign-in refused: matched account is locked.");
                    return Failed(ErrorCodes.AccountLocked);
                case DbLoginKind.AmbiguousPasscode:
                    // Legacy duplicate passwords: guide the user to an
                    // administrator reset instead of silently failing.
                    await SecurityAuditLog.WriteAsync(companyCode, null, "(passcode)",
                        SecurityAuditLog.LoginFailure,
                        "Passcode matches more than one active account (duplicate passwords).");
                    return AmbiguousPasscodeFailed();
                default:
                    // The global passcode throttle counts this failure
                    // (LoginByPasscodeThrottledAsync); a matched-but-locked
                    // account is refused above, so this path cannot be
                    // used to bypass a lockout.
                    await SecurityAuditLog.WriteAsync(companyCode, null, "(passcode)",
                        SecurityAuditLog.LoginFailure, "Passcode did not match an active account.");
                    return Failed();
            }
    }

    public async Task LogoutAsync()
    {
        // Issue 41: the session end belongs in the chained security
        // log next to LOGIN_SUCCESS — captured BEFORE the session is
        // cleared. Best-effort inside SecurityAuditLog; logout itself
        // must never fail because the audit write could not land.
        var leaving = _currentUser ?? AppState.CurrentUser;
        if (leaving is not null)
            await SecurityAuditLog.WriteAsync(
                AppState.CurrentCompanyCode ?? string.Empty, leaving.Id,
                leaving.Username, SecurityAuditLog.Logout, "Session ended.");
        _currentUser = null;
        UsrSession.Clear();
        AppState.CurrentUser = null;
        // Permissions are per company database: leaving a session must
        // drop the loaded set, or the next company session would inherit
        // the previous company's grants (company switch routes through
        // this method via ComWin).
        AppHost.Permissions.Clear();
    }

    public Task<UserInfo?> GetCurrentUserAsync() => Task.FromResult(_currentUser);

    public void SetCurrentUser(UserInfo user)
    {
        _currentUser = user ?? throw new ArgumentNullException(nameof(user));
        SyncSession(user);
        _ = LoadPermissionsForSessionAsync(user);
    }

    private static void AuditSecurityViolation(string eventType, string details, string? username)
    {
        try
        {
            if (AppHost.Audit is { } audit)
                _ = audit.LogSecurityViolationAsync(eventType, details, username);
        }
        catch (Exception exL813)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL813, "Auth.AuditSecurityViolation");
        }
    }

    private static async Task<AuthResult> SucceedAsync(UserInfo user, string? posTerminalCode = null)
    {
        SyncSession(user);
        await LoadPermissionsForSessionAsync(user).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(posTerminalCode)
            && !user.IsAdministrator
            && !AppHost.Permissions.Has(PermCat.Documents.PosPost)
            && !AppHost.Permissions.Has(PermCat.Pos.InvoiceCreate))
        {
            UsrSession.Clear();
            AppState.CurrentUser = null;
            AppHost.Permissions.Clear();
            return Failed();
        }
        return new AuthResult
        {
            Success = true,
            Message = "Login succeeded",
            User = user,
            PosTerminalCode = posTerminalCode
        };
    }

    /// <summary>True when the passcode also matches an active database
    /// user other than <paramref name="excludeUsername"/> (the local
    /// administrator's own database row shares the password by design).</summary>
    private static async Task<bool> PasscodeMatchesOtherDbUserAsync(
        string companyCode, string password, string excludeUsername)
    {
        try
        {
            var isPostgres = !DatabaseRuntime.IsSqlite(DatabaseRuntime.GetProvider());
            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString))
                return false;
            await using DbConnection connection = isPostgres
                ? new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString))
                : new SqliteConnection(connectionString);
            await connection.OpenAsync();
            return await PwdUniqueness.MatchesAnyAsync(
                connection, isPostgres, companyCode, password,
                excludeUsername: excludeUsername);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                "Auth.PasscodeMatchesOtherDbUserAsync");
            return false;
        }
    }

    /// <summary>Loads the named active user after PosTermRepo has
    /// verified the defined terminal's different entry password.
    /// The application password is not evaluated on this route;
    /// account lockout still applies and success clears failures.</summary>
    private static async Task<DbLoginAttempt> TryPosDirectLoginAsync(string companyCode, string username)
    {
        try
        {
            var isPostgres = !DatabaseRuntime.IsSqlite(DatabaseRuntime.GetProvider());
            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString)) return DbLoginAttempt.NotFound;
            await using DbConnection connection = isPostgres
                ? new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString))
                : new SqliteConnection(connectionString);
            await connection.OpenAsync();
            var users = isPostgres ? "public.users" : "users";
            var companies = isPostgres ? "public.companies" : "companies";
            var userRoles = isPostgres ? "public.user_roles" : "user_roles";
            var roles = isPostgres ? "public.roles" : "roles";
            var truth = isPostgres ? "TRUE" : "1";
            var falsity = isPostgres ? "FALSE" : "0";
            await using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT u.user_id, u.full_name_ar, u.email, c.company_name_ar,
                       u.failed_login_count, u.locked_until,
                       COALESCE(r.role_code, 'ROLE_USER'), COALESCE(r.role_name, 'User')
                FROM {users} u
                INNER JOIN {companies} c ON c.company_id = u.company_id
                LEFT JOIN {userRoles} ur ON ur.user_id = u.user_id
                LEFT JOIN {roles} r ON r.role_id = ur.role_id
                    AND r.is_active = {truth} AND r.is_deleted = {falsity}
                WHERE c.company_code = @company AND u.username = @username
                  AND u.is_active = {truth} AND u.is_deleted = {falsity}
                  AND c.is_active = {truth} AND c.is_deleted = {falsity}
                ORDER BY CASE r.role_code
                    WHEN 'ROLE_ADMINISTRATOR' THEN 0
                    WHEN 'ROLE_USER' THEN 1
                    WHEN 'ROLE_VIEWER' THEN 2 ELSE 9 END
                LIMIT 1;
                """;
            AddDbParameter(command, "@company", companyCode);
            AddDbParameter(command, "@username", username);
            string userId, fullName, email, companyName, roleCode, roleName;
            int failedCount;
            DateTime? lockedUntil;
            await using (var reader = await command.ExecuteReaderAsync())
            {
                if (!await reader.ReadAsync()) return DbLoginAttempt.NotFound;
                userId = reader.GetValue(0)?.ToString() ?? string.Empty;
                fullName = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                email = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                companyName = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                failedCount = Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture);
                lockedUntil = ParseLockedUntil(reader.GetValue(5));
                roleCode = reader.IsDBNull(6) ? "ROLE_USER" : reader.GetString(6);
                roleName = reader.IsDBNull(7) ? "User" : reader.GetString(7);
            }
            if (LoginLockout.IsLocked(new LoginLockout.State(failedCount, lockedUntil), AppClock.UtcNow))
                return new DbLoginAttempt(null, DbLoginKind.Locked, userId);
            if (failedCount > 0 || lockedUntil is not null)
            {
                await using var reset = connection.CreateCommand();
                reset.CommandText = $"UPDATE {users} SET failed_login_count = 0, locked_until = NULL WHERE user_id = @id";
                AddDbParameter(reset, "@id", isPostgres && Guid.TryParse(userId, out var guid) ? guid : userId);
                await reset.ExecuteNonQueryAsync();
            }
            return new DbLoginAttempt(
                BuildDatabaseUser(userId, username, fullName, email, companyCode, companyName, roleCode, roleName),
                DbLoginKind.Success, userId);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "Auth.TryPosDirectLoginAsync");
            return DbLoginAttempt.NotFound;
        }
    }

    private static void AddDbParameter(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    /// <summary>
    /// Session-lifecycle wiring for RBAC: after a successful sign-in the
    /// user's effective permissions are loaded into
    /// <see cref="AppHost.Permissions"/> so every window/action guard
    /// consults the real set for the whole session. (Before this wiring
    /// existed, PermServ.LoadForUserAsync had no callers and every
    /// guarded window deny-closed for every user.)
    ///
    /// Failure policy: a load failure is reported with AUTH-2006 and
    /// never fails the sign-in itself. A non-administrator continues
    /// with an empty set (fail closed — guarded windows deny). An
    /// administrator falls back to the full catalog
    /// (<see cref="IPermServ.GrantAllCatalogPermissions"/>) so a loader
    /// or seed failure can never lock the company administrator out of
    /// the permission administration needed to repair it.
    /// Internal (not private) so Kern.Tests can pin this policy.
    /// </summary>
    internal static async Task LoadPermissionsForSessionAsync(UserInfo user)
    {
        try
        {
            await AppHost.Permissions.LoadForUserAsync(user.Username).ConfigureAwait(false);
            user.Permissions = AppHost.Permissions.GetCurrentPermissions().ToArray();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.PermissionLoadFailed, ex,
                $"Auth.LoadPermissionsForSessionAsync user={user.Username}");
            if (user.IsAdministrator)
            {
                AppHost.Permissions.GrantAllCatalogPermissions(user.Username);
                user.Permissions = AppHost.Permissions.GetCurrentPermissions().ToArray();
                AppHost.Logging?.LogWarning("AuthServ",
                    $"Permission load failed for administrator '{user.Username}'; full catalog granted as fallback.");
            }
            else
            {
                AppHost.Permissions.Clear();
                user.Permissions = Array.Empty<string>();
            }
        }
    }

    private static AuthResult Failed(string errorCode = ErrorCodes.InvalidCredentials) => new()
    {
        Success = false,
        Message = "The username or password is incorrect",
        ErrorCode = errorCode
    };

    private static AuthResult Failed(string errorCode, string message) => new()
    {
        Success = false,
        Message = message,
        ErrorCode = errorCode
    };

    private static AuthResult AmbiguousPasscodeFailed() => Failed(
        ErrorCodes.PasscodeAmbiguous,
        "This password matches more than one active account, so " +
        "password-only sign-in cannot identify you. Sign in with your " +
        "username, then ask an administrator to reset the duplicate " +
        "passwords so each user has a unique password.");

    private static UserInfo BuildCompanyAdminUser(string username, StoredCoRec company) => new()
    {
        Id = company.CompanyId.ToString(),
        Username = username,
        FullName = company.AdminFullName,
        Email = company.Email,
        Role = "Administrator",
        RoleCode = "ROLE_ADMINISTRATOR",
        AccessLevel = UsrAccLvl.Administrator,
        CompanyId = company.Code,
        CompanyName = company.Name,
        IsAuthenticated = true,
        LastLogin = AppClock.LocalNow
    };

    private static DateTime? ParseLockedUntil(object? value) => value switch
    {
        null => null,
        DBNull => null,
        DateTime dt => dt.ToUniversalTime(),
        string text when DateTime.TryParse(text, CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed) => parsed,
        _ => null
    };

    // ------------------------------------------------------------------
    // Username + password paths
    // ------------------------------------------------------------------

    private static async Task<DbLoginAttempt> TryLoginFromDatabaseAsync(string companyCode, string username, string password)
    {
        var provider = DatabaseRuntime.GetProvider();
        if (DatabaseRuntime.IsSqlite(provider))
            return await TryLoginFromSqliteAsync(companyCode, username, password);

        try
        {
            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString)) return DbLoginAttempt.NotFound;

            await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
            await connection.OpenAsync();

            const string sql = """
                SELECT
                    u.user_id, u.username, u.password_hash, u.password_salt,
                    u.full_name_ar, u.email, c.company_code, c.company_name_ar,
                    u.failed_login_count, u.locked_until,
                    COALESCE(r.role_code, 'ROLE_USER') AS role_code,
                    COALESCE(r.role_name, 'User') AS role_name
                FROM public.users u
                INNER JOIN public.companies c ON c.company_id = u.company_id
                LEFT JOIN LATERAL (
                    SELECT r.role_code, r.role_name
                    FROM public.user_roles ur
                    INNER JOIN public.roles r ON r.role_id = ur.role_id
                    WHERE ur.user_id = u.user_id AND r.is_active = TRUE AND r.is_deleted = FALSE
                    ORDER BY CASE r.role_code
                        WHEN 'ROLE_ADMINISTRATOR' THEN 0
                        WHEN 'ROLE_USER' THEN 1
                        WHEN 'ROLE_VIEWER' THEN 2
                        ELSE 9 END
                    LIMIT 1
                ) r ON TRUE
                WHERE c.company_code = @CompanyCode
                  AND u.username = @Username
                  AND u.is_active = TRUE AND u.is_deleted = FALSE
                  AND c.is_active = TRUE AND c.is_deleted = FALSE
                LIMIT 1;
                """;

            string userId, hash, salt, fullName, email, companyName, roleCode, roleName;
            int failedCount;
            DateTime? lockedUntil;
            await using (var command = new NpgsqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@CompanyCode", companyCode);
                command.Parameters.AddWithValue("@Username", username);
                await using var reader = await command.ExecuteReaderAsync();
                if (!await reader.ReadAsync()) return DbLoginAttempt.NotFound;

                userId = reader["user_id"]?.ToString() ?? string.Empty;
                hash = reader["password_hash"]?.ToString() ?? string.Empty;
                salt = reader["password_salt"]?.ToString() ?? string.Empty;
                fullName = reader["full_name_ar"]?.ToString() ?? string.Empty;
                email = reader["email"]?.ToString() ?? string.Empty;
                companyName = reader["company_name_ar"]?.ToString() ?? string.Empty;
                roleCode = reader["role_code"]?.ToString() ?? "ROLE_USER";
                roleName = reader["role_name"]?.ToString() ?? "User";
                failedCount = Convert.ToInt32(reader["failed_login_count"], CultureInfo.InvariantCulture);
                lockedUntil = ParseLockedUntil(reader["locked_until"]);
            }

            if (LoginLockout.IsLocked(new LoginLockout.State(failedCount, lockedUntil), AppClock.UtcNow))
                return new DbLoginAttempt(null, DbLoginKind.Locked, userId);

            if (!PwdHash.Verify(password, hash, salt))
            {
                var kind = await RegisterPostgresFailureAsync(connection, userId, failedCount);
                return new DbLoginAttempt(null, kind, userId);
            }

            await RegisterPostgresSuccessAsync(connection, userId, failedCount, lockedUntil, password, hash);
            return new DbLoginAttempt(
                BuildDatabaseUser(userId, username, fullName, email, companyCode, companyName, roleCode, roleName),
                DbLoginKind.Success, userId);
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogWarning("AuthServ", $"Database authentication failed: {ex.Message}");
            return DbLoginAttempt.NotFound;
        }
    }

    private static async Task<DbLoginAttempt> TryLoginFromSqliteAsync(string companyCode, string username, string password)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return DbLoginAttempt.NotFound;

        await using var db = new SqliteConnection(cs);
        await db.OpenAsync();

        string userId, hash, salt, fullName, email, companyName, roleCode, roleName;
        int failedCount;
        DateTime? lockedUntil;
        await using (var cmd = new SqliteCommand("""
            SELECT u.user_id, u.username, u.password_hash, u.password_salt, u.full_name_ar, u.email,
                   c.company_code, c.company_name_ar, u.failed_login_count, u.locked_until,
                   COALESCE((SELECT r.role_code FROM user_roles ur
                             INNER JOIN roles r ON r.role_id=ur.role_id
                             WHERE ur.user_id=u.user_id AND r.is_active=1 AND r.is_deleted=0
                             ORDER BY CASE r.role_code
                                 WHEN 'ROLE_ADMINISTRATOR' THEN 0
                                 WHEN 'ROLE_USER' THEN 1
                                 WHEN 'ROLE_VIEWER' THEN 2
                                 ELSE 9 END LIMIT 1), 'ROLE_USER') AS role_code,
                   COALESCE((SELECT r.role_name FROM user_roles ur
                             INNER JOIN roles r ON r.role_id=ur.role_id
                             WHERE ur.user_id=u.user_id AND r.is_active=1 AND r.is_deleted=0
                             ORDER BY CASE r.role_code
                                 WHEN 'ROLE_ADMINISTRATOR' THEN 0
                                 WHEN 'ROLE_USER' THEN 1
                                 WHEN 'ROLE_VIEWER' THEN 2
                                 ELSE 9 END LIMIT 1), 'User') AS role_name
            FROM users u INNER JOIN companies c ON c.company_id=u.company_id
            WHERE c.company_code=@company AND u.username=@username
              AND u.is_active=1 AND u.is_deleted=0
              AND c.is_active=1 AND c.is_deleted=0 LIMIT 1
            """, db))
        {
            cmd.Parameters.AddWithValue("@company", companyCode);
            cmd.Parameters.AddWithValue("@username", username);
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return DbLoginAttempt.NotFound;

            userId = reader["user_id"]?.ToString() ?? string.Empty;
            hash = reader["password_hash"]?.ToString() ?? string.Empty;
            salt = reader["password_salt"]?.ToString() ?? string.Empty;
            fullName = reader["full_name_ar"]?.ToString() ?? string.Empty;
            email = reader["email"]?.ToString() ?? string.Empty;
            companyName = reader["company_name_ar"]?.ToString() ?? string.Empty;
            roleCode = reader["role_code"]?.ToString() ?? "ROLE_USER";
            roleName = reader["role_name"]?.ToString() ?? "User";
            failedCount = Convert.ToInt32(reader["failed_login_count"], CultureInfo.InvariantCulture);
            lockedUntil = ParseLockedUntil(reader["locked_until"]);
        }

        if (LoginLockout.IsLocked(new LoginLockout.State(failedCount, lockedUntil), AppClock.UtcNow))
            return new DbLoginAttempt(null, DbLoginKind.Locked, userId);

        if (!PwdHash.Verify(password, hash, salt))
        {
            var kind = await RegisterSqliteFailureAsync(db, userId, failedCount);
            return new DbLoginAttempt(null, kind, userId);
        }

        await RegisterSqliteSuccessAsync(db, userId, failedCount, lockedUntil, password, hash);
        return new DbLoginAttempt(
            BuildDatabaseUser(userId, username, fullName, email, companyCode, companyName, roleCode, roleName),
            DbLoginKind.Success, userId);
    }

    // ------------------------------------------------------------------
    // Passcode-only paths (password identifies the account on its own)
    // ------------------------------------------------------------------

    private static async Task<DbLoginAttempt> TryLoginFromDatabaseByPasscodeAsync(string companyCode, string password)
    {
        var provider = DatabaseRuntime.GetProvider();
        if (DatabaseRuntime.IsSqlite(provider))
            return await TryLoginFromSqliteByPasscodeAsync(companyCode, password);

        try
        {
            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString)) return DbLoginAttempt.NotFound;

            await using var connection = new NpgsqlConnection(DatabaseRuntime.ApplyPostgresSslMode(connectionString));
            await connection.OpenAsync();

            const string sql = """
                SELECT
                    u.user_id, u.username, u.password_hash, u.password_salt,
                    u.full_name_ar, u.email, c.company_code, c.company_name_ar,
                    u.failed_login_count, u.locked_until,
                    COALESCE(r.role_code, 'ROLE_USER') AS role_code,
                    COALESCE(r.role_name, 'User') AS role_name
                FROM public.users u
                INNER JOIN public.companies c ON c.company_id = u.company_id
                LEFT JOIN LATERAL (
                    SELECT r.role_code, r.role_name
                    FROM public.user_roles ur
                    INNER JOIN public.roles r ON r.role_id = ur.role_id
                    WHERE ur.user_id = u.user_id AND r.is_active = TRUE AND r.is_deleted = FALSE
                    ORDER BY CASE r.role_code
                        WHEN 'ROLE_ADMINISTRATOR' THEN 0
                        WHEN 'ROLE_USER' THEN 1
                        WHEN 'ROLE_VIEWER' THEN 2
                        ELSE 9 END
                    LIMIT 1
                ) r ON TRUE
                WHERE c.company_code = @CompanyCode
                  AND u.is_active = TRUE AND u.is_deleted = FALSE
                  AND c.is_active = TRUE AND c.is_deleted = FALSE;
                """;

            var matches = new List<DbUserCredential>();
            await using (var command = new NpgsqlCommand(sql, connection))
            {
                command.Parameters.AddWithValue("@CompanyCode", companyCode);
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync())
                {
                    var hash = reader["password_hash"]?.ToString() ?? string.Empty;
                    var salt = reader["password_salt"]?.ToString() ?? string.Empty;
                    if (!PwdHash.Verify(password, hash, salt)) continue;

                    matches.Add(new DbUserCredential(
                        reader["user_id"]?.ToString() ?? string.Empty,
                        reader["username"]?.ToString() ?? string.Empty,
                        hash, salt,
                        reader["full_name_ar"]?.ToString() ?? string.Empty,
                        reader["email"]?.ToString() ?? string.Empty,
                        reader["company_code"]?.ToString() ?? companyCode,
                        reader["company_name_ar"]?.ToString() ?? GetCompanyName(),
                        reader["role_code"]?.ToString() ?? "ROLE_USER",
                        reader["role_name"]?.ToString() ?? "User",
                        Convert.ToInt32(reader["failed_login_count"], CultureInfo.InvariantCulture),
                        ParseLockedUntil(reader["locked_until"])));
                }
            }

            if (matches.Count > 1)
                return new DbLoginAttempt(null, DbLoginKind.AmbiguousPasscode, null);
            if (matches.Count > 1)
            return new DbLoginAttempt(null, DbLoginKind.AmbiguousPasscode, null);
        if (matches.Count != 1) return DbLoginAttempt.BadCredentials(null);
            var matched = matches[0];

            if (LoginLockout.IsLocked(new LoginLockout.State(matched.FailedLoginCount, matched.LockedUntilUtc), AppClock.UtcNow))
                return new DbLoginAttempt(null, DbLoginKind.Locked, matched.UserId);

            await RegisterPostgresSuccessAsync(connection, matched.UserId, matched.FailedLoginCount, matched.LockedUntilUtc, password, matched.PasswordHash);
            return new DbLoginAttempt(
                BuildDatabaseUser(matched.UserId, matched.Username, matched.FullName, matched.Email,
                    matched.CompanyCode, matched.CompanyName, matched.RoleCode, matched.RoleName),
                DbLoginKind.Success, matched.UserId);
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogWarning("AuthServ", $"Database authentication failed: {ex.Message}");
            return DbLoginAttempt.NotFound;
        }
    }

    private static async Task<DbLoginAttempt> TryLoginFromSqliteByPasscodeAsync(string companyCode, string password)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return DbLoginAttempt.NotFound;

        await using var db = new SqliteConnection(cs);
        await db.OpenAsync();

        var matches = new List<DbUserCredential>();
        await using (var cmd = new SqliteCommand("""
            SELECT u.user_id, u.username, u.password_hash, u.password_salt, u.full_name_ar, u.email,
                   c.company_code, c.company_name_ar, u.failed_login_count, u.locked_until,
                   COALESCE((SELECT r.role_code FROM user_roles ur INNER JOIN roles r ON r.role_id=ur.role_id
                             WHERE ur.user_id=u.user_id AND r.is_active=1 AND r.is_deleted=0
                             ORDER BY CASE r.role_code WHEN 'ROLE_ADMINISTRATOR' THEN 0 WHEN 'ROLE_USER' THEN 1 WHEN 'ROLE_VIEWER' THEN 2 ELSE 9 END LIMIT 1), 'ROLE_USER') AS role_code,
                   COALESCE((SELECT r.role_name FROM user_roles ur INNER JOIN roles r ON r.role_id=ur.role_id
                             WHERE ur.user_id=u.user_id AND r.is_active=1 AND r.is_deleted=0
                             ORDER BY CASE r.role_code WHEN 'ROLE_ADMINISTRATOR' THEN 0 WHEN 'ROLE_USER' THEN 1 WHEN 'ROLE_VIEWER' THEN 2 ELSE 9 END LIMIT 1), 'User') AS role_name
            FROM users u INNER JOIN companies c ON c.company_id=u.company_id
            WHERE c.company_code=@company AND u.is_active=1 AND u.is_deleted=0
              AND c.is_active=1 AND c.is_deleted=0
            """, db))
        {
            cmd.Parameters.AddWithValue("@company", companyCode);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var hash = reader["password_hash"]?.ToString() ?? string.Empty;
                var salt = reader["password_salt"]?.ToString() ?? string.Empty;
                if (!PwdHash.Verify(password, hash, salt))
                    continue;

                matches.Add(new DbUserCredential(
                    reader["user_id"]?.ToString() ?? string.Empty,
                    reader["username"]?.ToString() ?? string.Empty,
                    hash, salt,
                    reader["full_name_ar"]?.ToString() ?? string.Empty,
                    reader["email"]?.ToString() ?? string.Empty,
                    reader["company_code"]?.ToString() ?? companyCode,
                    reader["company_name_ar"]?.ToString() ?? GetCompanyName(),
                    reader["role_code"]?.ToString() ?? "ROLE_USER",
                    reader["role_name"]?.ToString() ?? "User",
                    Convert.ToInt32(reader["failed_login_count"], CultureInfo.InvariantCulture),
                    ParseLockedUntil(reader["locked_until"])));
            }
        }

        if (matches.Count != 1) return DbLoginAttempt.BadCredentials(null);
        var matched = matches[0];

        if (LoginLockout.IsLocked(new LoginLockout.State(matched.FailedLoginCount, matched.LockedUntilUtc), AppClock.UtcNow))
            return new DbLoginAttempt(null, DbLoginKind.Locked, matched.UserId);

        await RegisterSqliteSuccessAsync(db, matched.UserId, matched.FailedLoginCount, matched.LockedUntilUtc, password, matched.PasswordHash);
        return new DbLoginAttempt(
            BuildDatabaseUser(matched.UserId, matched.Username, matched.FullName, matched.Email,
                matched.CompanyCode, matched.CompanyName, matched.RoleCode, matched.RoleName),
            DbLoginKind.Success, matched.UserId);
    }

    // ------------------------------------------------------------------
    // Lockout bookkeeping + transparent hash upgrade (Phase 4)
    // ------------------------------------------------------------------

    private static async Task<DbLoginKind> RegisterSqliteFailureAsync(SqliteConnection db, string userId, int currentFailedCount)
    {
        var (maxAttempts, lockoutMinutes) = LoginLockout.GetConfiguredLimits();
        var state = LoginLockout.RegisterFailure(
            new LoginLockout.State(currentFailedCount, null), AppClock.UtcNow, maxAttempts, lockoutMinutes);

        await using var cmd = new SqliteCommand(
            "UPDATE users SET failed_login_count = @count, locked_until = @locked WHERE user_id = @id", db);
        cmd.Parameters.AddWithValue("@count", state.FailedCount);
        cmd.Parameters.AddWithValue("@locked",
            state.LockedUntilUtc is { } until ? until.ToString("o", CultureInfo.InvariantCulture) : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@id", userId);
        await cmd.ExecuteNonQueryAsync();
        return state.LockedUntilUtc is not null ? DbLoginKind.LockedNow : DbLoginKind.BadCredentials;
    }

    private static async Task RegisterSqliteSuccessAsync(
        SqliteConnection db, string userId, int failedCount, DateTime? lockedUntil, string password, string storedHash)
    {
        // Login bookkeeping (counter reset + transparent hash
        // upgrade) must not break sign-in in read-only license
        // state (slice E allowlist).
        using var system = WriteGate.SystemScope("login bookkeeping");
        var needsReset = failedCount > 0 || lockedUntil is not null;
        var needsRehash = PwdHash.NeedsRehash(storedHash);
        if (!needsReset && !needsRehash)
            return;

        await using var transaction = await db.BeginTransactionAsync();
        if (needsReset)
        {
            await using var cmd = new SqliteCommand(
                "UPDATE users SET failed_login_count = 0, locked_until = NULL WHERE user_id = @id", db, (SqliteTransaction)transaction);
            cmd.Parameters.AddWithValue("@id", userId);
            await cmd.ExecuteNonQueryAsync();
        }
        if (needsRehash)
        {
            // Transparent upgrade: stored iteration metadata is honored by
            // Verify; a successful sign-in rehashes at the current work factor.
            var rehash = PwdHash.Rehash(password);
            await using var cmd = new SqliteCommand(
                "UPDATE users SET password_hash = @hash, password_salt = @salt WHERE user_id = @id", db, (SqliteTransaction)transaction);
            cmd.Parameters.AddWithValue("@hash", rehash.Hash);
            cmd.Parameters.AddWithValue("@salt", rehash.Salt);
            cmd.Parameters.AddWithValue("@id", userId);
            await cmd.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }

    private static async Task<DbLoginKind> RegisterPostgresFailureAsync(NpgsqlConnection connection, string userId, int currentFailedCount)
    {
        var (maxAttempts, lockoutMinutes) = LoginLockout.GetConfiguredLimits();
        var state = LoginLockout.RegisterFailure(
            new LoginLockout.State(currentFailedCount, null), AppClock.UtcNow, maxAttempts, lockoutMinutes);

        await using var cmd = new NpgsqlCommand(
            "UPDATE public.users SET failed_login_count = @count, locked_until = @locked WHERE user_id = @id", connection);
        cmd.Parameters.AddWithValue("@count", state.FailedCount);
        cmd.Parameters.AddWithValue("@locked", state.LockedUntilUtc is { } until ? until : (object)DBNull.Value);
        cmd.Parameters.AddWithValue("@id", Guid.Parse(userId));
        await cmd.ExecuteNonQueryAsync();
        return state.LockedUntilUtc is not null ? DbLoginKind.LockedNow : DbLoginKind.BadCredentials;
    }

    private static async Task RegisterPostgresSuccessAsync(
        NpgsqlConnection connection, string userId, int failedCount, DateTime? lockedUntil, string password, string storedHash)
    {
        var needsReset = failedCount > 0 || lockedUntil is not null;
        var needsRehash = PwdHash.NeedsRehash(storedHash);
        if (!needsReset && !needsRehash)
            return;

        await using var transaction = await connection.BeginTransactionAsync();
        if (needsReset)
        {
            await using var cmd = new NpgsqlCommand(
                "UPDATE public.users SET failed_login_count = 0, locked_until = NULL WHERE user_id = @id", connection, transaction);
            cmd.Parameters.AddWithValue("@id", Guid.Parse(userId));
            await cmd.ExecuteNonQueryAsync();
        }
        if (needsRehash)
        {
            var rehash = PwdHash.Rehash(password);
            await using var cmd = new NpgsqlCommand(
                "UPDATE public.users SET password_hash = @hash, password_salt = @salt WHERE user_id = @id", connection, transaction);
            cmd.Parameters.AddWithValue("@hash", rehash.Hash);
            cmd.Parameters.AddWithValue("@salt", rehash.Salt);
            cmd.Parameters.AddWithValue("@id", Guid.Parse(userId));
            await cmd.ExecuteNonQueryAsync();
        }
        await transaction.CommitAsync();
    }

    private static UserInfo BuildDatabaseUser(object id, object username, object fullName, object email,
        object companyCode, object companyName, object roleCode, object roleName)
    {
        var code = roleCode?.ToString() ?? "ROLE_USER";
        var level = code switch
        {
            "ROLE_ADMINISTRATOR" => UsrAccLvl.Administrator,
            "ROLE_VIEWER" => UsrAccLvl.Viewer,
            _ => UsrAccLvl.User
        };

        return new UserInfo
        {
            Id = id?.ToString() ?? string.Empty,
            Username = username?.ToString() ?? string.Empty,
            FullName = fullName?.ToString() ?? string.Empty,
            Email = email?.ToString() ?? string.Empty,
            Role = roleName?.ToString() ?? code,
            RoleCode = code,
            AccessLevel = level,
            CompanyId = companyCode?.ToString() ?? string.Empty,
            CompanyName = companyName?.ToString() ?? string.Empty,
            IsAuthenticated = true,
            LastLogin = AppClock.LocalNow
        };
    }

    private static void SyncSession(UserInfo user)
    {
        UsrSession.Apply(user);
        AppState.CurrentUser = user;
    }

    private static string GetCompanyName()
    {
        if (!string.IsNullOrWhiteSpace(AppState.CurrentCompanyName))
            return AppState.CurrentCompanyName!;

        if (System.Windows.Application.Current?.Properties["SelectedCompany"] is ShouTech.App.Views.CompanyItem company
            && !string.IsNullOrWhiteSpace(company.Name))
            return company.Name;

        return "Main Company";
    }
}

}
