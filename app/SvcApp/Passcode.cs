// ========================================================================
// FILE: Services/Passcode.cs
// PROJECT: SHOUTECH ERP — Password-only (hide-username) sign-in safety
// Persisted global passcode throttle + password uniqueness enforcement.
// ========================================================================

#nullable enable

using System;
using System.Data.Common;
using System.Globalization;
using System.Threading.Tasks;
using ShouTech.Domain;

namespace ShouTech.App.Services
{
    /// <summary>
    /// Persisted global throttle for password-only (hide-username)
    /// sign-in. A passcode failure cannot be attributed to one account,
    /// so the per-account lockout never engaged on that path and
    /// guessing was bounded only by hash cost. This store keeps one row
    /// per company (migration 198 passcode_login_throttle) in the
    /// company database — both providers — and applies the same
    /// configured limits as the per-account lockout. Username sign-in
    /// is untouched. Failure updates run in a serializable transaction
    /// (SQLite BEGIN IMMEDIATE; PostgreSQL advisory lock + row lock) so
    /// concurrent attempts cannot lose counts.
    /// </summary>
    internal static class PasscodeThrottle
    {
        public static async Task<LoginLockout.State> LoadAsync(
            DbConnection connection, bool isPostgres, string companyCode)
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT failed_count, locked_until FROM passcode_login_throttle WHERE company_code = @company";
            Add(command, "@company", companyCode);
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
                return LoginLockout.Clean;
            var count = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
            var locked = reader.IsDBNull(1) ? null : ParseUtc(reader.GetValue(1));
            return new LoginLockout.State(count, locked);
        }

        public static async Task<LoginLockout.State> RegisterFailureAsync(
            DbConnection connection, bool isPostgres, string companyCode, DateTime nowUtc)
        {
            var (maxAttempts, lockoutMinutes) = LoginLockout.GetConfiguredLimits();
            await using var transaction = await connection.BeginTransactionAsync(
                System.Data.IsolationLevel.Serializable);
            try
            {
                if (isPostgres)
                {
                    await using var advisory = connection.CreateCommand();
                    advisory.Transaction = transaction;
                    advisory.CommandText =
                        "SELECT pg_advisory_xact_lock(hashtext(@key))";
                    Add(advisory, "@key", "passcode-throttle:" + companyCode);
                    await advisory.ExecuteScalarAsync();
                }
                await using (var insert = connection.CreateCommand())
                {
                    insert.Transaction = transaction;
                    insert.CommandText = isPostgres
                        ? "INSERT INTO passcode_login_throttle (company_code, failed_count, locked_until) VALUES (@company, 0, NULL) ON CONFLICT (company_code) DO NOTHING"
                        : "INSERT OR IGNORE INTO passcode_login_throttle (company_code, failed_count, locked_until) VALUES (@company, 0, NULL)";
                    Add(insert, "@company", companyCode);
                    await insert.ExecuteNonQueryAsync();
                }
                LoginLockout.State current;
                await using (var select = connection.CreateCommand())
                {
                    select.Transaction = transaction;
                    select.CommandText =
                        "SELECT failed_count, locked_until FROM passcode_login_throttle WHERE company_code = @company"
                        + (isPostgres ? " FOR UPDATE" : string.Empty);
                    Add(select, "@company", companyCode);
                    await using var reader = await select.ExecuteReaderAsync();
                    await reader.ReadAsync();
                    current = new LoginLockout.State(
                        Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                        reader.IsDBNull(1) ? null : ParseUtc(reader.GetValue(1)));
                }
                // An expired lock restarts the count instead of locking
                // again on the first failure after the wait.
                if (current.LockedUntilUtc is { } until && until <= nowUtc)
                    current = LoginLockout.Clean;
                var next = LoginLockout.RegisterFailure(
                    current, nowUtc, maxAttempts, lockoutMinutes);
                await using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText =
                        "UPDATE passcode_login_throttle SET failed_count = @count, locked_until = @locked, updated_at = @now WHERE company_code = @company";
                    Add(update, "@count", next.FailedCount);
                    Add(update, "@locked", next.LockedUntilUtc is { } u
                        ? u.ToString("o", CultureInfo.InvariantCulture)
                        : (object)DBNull.Value);
                    Add(update, "@now", nowUtc.ToString("o", CultureInfo.InvariantCulture));
                    Add(update, "@company", companyCode);
                    await update.ExecuteNonQueryAsync();
                }
                await transaction.CommitAsync();
                return next;
            }
            catch
            {
                try { await transaction.RollbackAsync(); }
                catch (Exception rollbackEx)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure,
                        rollbackEx, "PasscodeThrottle.RegisterFailure.Rollback");
                }
                throw;
            }
        }

        public static async Task ResetAsync(
            DbConnection connection, bool isPostgres, string companyCode)
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM passcode_login_throttle WHERE company_code = @company";
            Add(command, "@company", companyCode);
            await command.ExecuteNonQueryAsync();
        }

        private static DateTime? ParseUtc(object? value) => value switch
        {
            null => null,
            DBNull => null,
            DateTime dt => dt.ToUniversalTime(),
            string text when DateTime.TryParse(text, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed) => parsed,
            _ => null
        };

        private static void Add(DbCommand command, string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
    }

    /// <summary>
    /// Password uniqueness across active users of a company.
    /// Password-only sign-in identifies the account by password alone,
    /// so two active users sharing a password silently break both
    /// logins. Every password create/change/reset path must call
    /// <see cref="EnsureUniqueAsync"/> inside the same transaction that
    /// writes the new hash (serializable / advisory-locked by the
    /// caller), which makes the check race-safe as far as the database
    /// allows: hashes are salted, so no unique index can enforce this.
    /// </summary>
    public static class PwdUniqueness
    {
        public static async Task EnsureUniqueAsync(
            DbConnection connection, bool isPostgres, string companyCode,
            string candidatePassword, string? excludeUserId = null,
            string? excludeUsername = null, DbTransaction? transaction = null)
        {
            if (await MatchesAnyAsync(connection, isPostgres, companyCode,
                    candidatePassword, excludeUserId, excludeUsername, transaction))
                throw new AppError(ErrorCodes.PasswordNotUnique,
                    "This password is already used by another active user. " +
                    "Choose a different password: each user must have a unique " +
                    "password so password-only sign-in can identify the account.");
        }

        public static async Task<bool> MatchesAnyAsync(
            DbConnection connection, bool isPostgres, string companyCode,
            string candidatePassword, string? excludeUserId = null,
            string? excludeUsername = null, DbTransaction? transaction = null)
        {
            var truth = isPostgres ? "TRUE" : "1";
            var falsity = isPostgres ? "FALSE" : "0";
            var users = isPostgres ? "public.users" : "users";
            var companies = isPostgres ? "public.companies" : "companies";
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT u.user_id, u.username, u.password_hash, u.password_salt
                FROM {users} u
                INNER JOIN {companies} c ON c.company_id = u.company_id
                WHERE c.company_code = @company
                  AND u.is_active = {truth} AND u.is_deleted = {falsity}
                  AND c.is_active = {truth} AND c.is_deleted = {falsity}
                """;
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@company";
            parameter.Value = companyCode;
            command.Parameters.Add(parameter);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                var userId = reader.GetValue(0)?.ToString() ?? string.Empty;
                var username = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                if (!string.IsNullOrEmpty(excludeUserId)
                    && string.Equals(userId, excludeUserId,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrEmpty(excludeUsername)
                    && string.Equals(username, excludeUsername,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                var hash = reader.IsDBNull(2) ? string.Empty : reader.GetString(2);
                var salt = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                if (PwdHash.Verify(candidatePassword, hash, salt))
                    return true;
            }
            return false;
        }
    }
}
