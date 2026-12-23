using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Infrastructure;

namespace ShouTech.App.Services;

/// <summary>
/// App-layer entry to document archiving, retention and legal hold
/// (migration 170). All rules live centrally in
/// <see cref="DocArchive"/>; this service only binds the live company
/// database, the actor and the permission gate, in one transaction
/// (the BinRepo pattern). Archive/unarchive and the retention sweep
/// require SYS.ARCHIVE.MANAGE, placing or releasing a legal hold
/// requires the separate sensitive SYS.ARCHIVE.LEGAL_HOLD, and
/// reading archive state requires SYS.ARCHIVE.VIEW - enforced here
/// at the service layer, not only by hiding window buttons.
/// </summary>
public static class DocArcSvc
{
    public static DocArchive.State Archive(string subjectTable, string subjectKey, string? reason = null)
    {
        Require(PermCat.System.ArchiveManage);
        return Run((connection, transaction, provider, company, keys) =>
            DocArchive.ArchiveAsync(connection, transaction, provider, company, keys,
                subjectTable, subjectKey, Actor(), reason).GetAwaiter().GetResult());
    }

    public static DocArchive.State Unarchive(string subjectTable, string subjectKey, string? reason = null)
    {
        Require(PermCat.System.ArchiveManage);
        return Run((connection, transaction, provider, company, keys) =>
            DocArchive.UnarchiveAsync(connection, transaction, provider, company, keys,
                subjectTable, subjectKey, Actor(), reason).GetAwaiter().GetResult());
    }

    public static DocArchive.State PlaceHold(string subjectTable, string subjectKey, string reason)
    {
        Require(PermCat.System.ArchiveLegalHold);
        return Run((connection, transaction, provider, company, keys) =>
            DocArchive.PlaceHoldAsync(connection, transaction, provider, company, keys,
                subjectTable, subjectKey, Actor(), reason).GetAwaiter().GetResult());
    }

    public static DocArchive.State ReleaseHold(string subjectTable, string subjectKey, string? reason = null)
    {
        Require(PermCat.System.ArchiveLegalHold);
        return Run((connection, transaction, provider, company, keys) =>
            DocArchive.ReleaseHoldAsync(connection, transaction, provider, company, keys,
                subjectTable, subjectKey, Actor(), reason).GetAwaiter().GetResult());
    }

    public static DocArchive.State? GetState(string subjectTable, string subjectKey)
    {
        Require(PermCat.System.ArchiveView);
        return Run((connection, transaction, provider, company, _) =>
            DocArchive.GetStateAsync(connection, transaction, provider, company,
                subjectTable, subjectKey).GetAwaiter().GetResult());
    }

    public static IReadOnlyList<DocArchive.State> ListArchived()
    {
        Require(PermCat.System.ArchiveView);
        return Run((connection, transaction, provider, company, _) =>
            DocArchive.ListStatesAsync(connection, transaction, provider, company,
                archivedOnly: true).GetAwaiter().GetResult());
    }

    public static IReadOnlyList<DocArchive.State> ListHeld()
    {
        Require(PermCat.System.ArchiveView);
        return Run((connection, transaction, provider, company, _) =>
            DocArchive.ListStatesAsync(connection, transaction, provider, company,
                heldOnly: true).GetAwaiter().GetResult());
    }

    public static IReadOnlyList<DocArchive.Eligible> ListArchiveEligible()
    {
        Require(PermCat.System.ArchiveView);
        return Run((connection, transaction, provider, company, keys) =>
        {
            var policy = DocArchive.LoadPolicyAsync(connection, transaction, provider, company)
                .GetAwaiter().GetResult();
            return DocArchive.ListArchiveEligibleAsync(connection, transaction, provider,
                company, keys, policy, DateOnly.FromDateTime(DateTime.UtcNow))
                .GetAwaiter().GetResult();
        });
    }

    public static IReadOnlyList<DocArchive.Eligible> ListPurgeEligible()
    {
        Require(PermCat.System.ArchiveView);
        return Run((connection, transaction, provider, company, keys) =>
        {
            var policy = DocArchive.LoadPolicyAsync(connection, transaction, provider, company)
                .GetAwaiter().GetResult();
            return DocArchive.ListPurgeEligibleAsync(connection, transaction, provider,
                company, keys, policy, DateOnly.FromDateTime(DateTime.UtcNow))
                .GetAwaiter().GetResult();
        });
    }

    /// <summary>Runs the retention archive sweep for the open
    /// company: archives every posted record older than the
    /// company's doc_archive_after_days (bounded batch). Zero when
    /// the policy leg is off.</summary>
    public static int ArchiveEligible()
    {
        Require(PermCat.System.ArchiveManage);
        return Run((connection, transaction, provider, company, keys) =>
        {
            var policy = DocArchive.LoadPolicyAsync(connection, transaction, provider, company)
                .GetAwaiter().GetResult();
            return DocArchive.ArchiveEligibleAsync(connection, transaction, provider,
                company, keys, policy, DateOnly.FromDateTime(DateTime.UtcNow), Actor())
                .GetAwaiter().GetResult();
        });
    }

    private static void Require(string permission)
    {
        if (!AppHost.Permissions.Require(permission, "SYSTEM"))
            throw new AppError(ErrorCodes.ArchivePermissionDenied,
                "You do not have permission for this archive or legal-hold action.",
                permission);
    }

    private static string Actor() => AppState.CurrentUser?.Username ?? "system";

    private static T Run<T>(
        Func<DbConnection, DbTransaction, string, string, IReadOnlyList<string>, T> work)
    {
        var company = AppState.CurrentCompanyCode
            ?? throw new InvalidOperationException("No company is open.");
        using var connection = Open();
        using var transaction = connection is SqliteConnection sqlite
            ? sqlite.BeginTransaction(deferred: false)
            : connection.BeginTransaction();
        try
        {
            var keys = CompanyKeys(connection, transaction, company);
            var result = work(connection, transaction,
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite", company, keys);
            transaction.Commit();
            return result;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    /// <summary>Documents key the company by code or by Guid text
    /// depending on the writer; journals by Guid. The registry keys
    /// by company code, subject lookups accept both.</summary>
    private static List<string> CompanyKeys(
        DbConnection connection, DbTransaction transaction, string company)
    {
        var keys = new List<string> { company };
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @company;";
        var parameter = command.CreateParameter();
        parameter.ParameterName = "@company";
        parameter.Value = company;
        command.Parameters.Add(parameter);
        var value = command.ExecuteScalar();
        var guid = value is null or DBNull
            ? null
            : Convert.ToString(value, CultureInfo.InvariantCulture);
        if (!string.IsNullOrWhiteSpace(guid)
            && !keys.Contains(guid, StringComparer.OrdinalIgnoreCase))
            keys.Add(guid);
        return keys;
    }

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("The active company database is not configured.");
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        connection.Open();
        return connection;
    }
}
