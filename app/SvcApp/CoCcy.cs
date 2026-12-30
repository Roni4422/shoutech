using System;
using System.Data.Common;
using Microsoft.Data.Sqlite;
using ShouTech.Domain;
using ShouTech.Infrastructure;

namespace ShouTech.App.Services;

/// <summary>
/// Live app-side face of the ONE company-currency source (Man
/// 2026-12-30, Ultimate 2.11): companies.currency_code of the OPEN
/// company, read through Infrastructure.CoCur. Cached only under
/// (company code + connection string), so switching company — or
/// the same code on another database — resolves the new company's
/// currency immediately; Invalidate() drops the cache explicitly on
/// company set/clear. No user preference, company option or app
/// config is consulted here, ever.
/// </summary>
public static class CoCcy
{
    private static readonly object Gate = new();
    private static string? _key;
    private static string? _code;

    public static void Invalidate()
    {
        lock (Gate) { _key = null; _code = null; }
    }

    /// <summary>Open company's currency code, or empty when no
    /// company is open / its currency is unset. Never a hardcoded
    /// currency and never a preference.</summary>
    public static string Code()
    {
        var company = AppState.CurrentCompanyCode;
        if (string.IsNullOrWhiteSpace(company)) return string.Empty;
        string? cs;
        try { cs = DatabaseRuntime.GetConnectionString(); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "CoCcy.Connection");
            return string.Empty;
        }
        if (string.IsNullOrWhiteSpace(cs)) return string.Empty;
        var key = company.Trim() + "\n" + cs;
        lock (Gate)
        {
            if (_key == key && _code is not null) return _code;
        }
        string? resolved = null;
        try
        {
            using DbConnection connection = DatabaseRuntime.IsPostgreSql()
                ? new GuardedPgConnection(cs)
                : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
            connection.Open();
            resolved = CoCur.Resolve(connection, null,
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite", company.Trim());
        }
        catch (Exception ex)
        {
            // Declared, never silent; blank then fails closed at
            // Require() instead of inventing a currency.
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "CoCcy.Resolve");
        }
        var code = CoCur.Normalize(resolved);
        lock (Gate) { _key = key; _code = code; }
        return code;
    }

    /// <summary>Company currency or the declared fail-closed error.</summary>
    public static string Require()
    {
        var code = Code();
        return code.Length > 0 ? code : throw CoCur.Missing();
    }

    /// <summary>Explicit code, else company currency, else blank
    /// (display paths that must not throw before a company opens).</summary>
    public static string Pick(string? code)
        => CoCur.Normalize(code) is { Length: > 0 } explicitCode ? explicitCode : Code();

    /// <summary>Explicit document/party currency wins; blank means
    /// the company currency.</summary>
    public static string OrCompany(string? code)
        => CoCur.Normalize(code) is { Length: > 0 } explicitCode ? explicitCode : Require();
}
