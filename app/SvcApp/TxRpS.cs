using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Views;

namespace ShouTech.App.Services;

/// <summary>
/// Read-only tax-period aggregation over immutable posted tax snapshots
/// JOINED to their posted journal: a snapshot counts only when its
/// journal (or that journal's reversal) exists for the same company
/// with status 1/2 and carries a line on the snapshot's tax account.
/// Reversal journals contribute the snapshot negated, so a reversed
/// tax posting nets to zero here exactly as it does in the GL reports.
/// Amounts remain grouped by currency and direction; no cross-currency
/// totals are produced without an explicit reporting-currency conversion.
/// </summary>
public static class TaxReportingSvc
{
    public sealed record TaxPeriodRow(
        string ProgramCode,
        string TaxCode,
        string TaxType,
        string Treatment,
        decimal Rate,
        string Direction,
        bool IsRecoverable,
        string CurrencyCode,
        int TransactionCount,
        int DocumentCount,
        decimal TaxableAmount,
        decimal TaxAmount,
        decimal BaseTaxAmount);

    public sealed record TaxRegisterRow(
        DateTime DocumentDate,
        string DocumentKind,
        string DocumentNumber,
        int LineNumber,
        string TaxCode,
        string TaxType,
        string Treatment,
        decimal Rate,
        decimal TaxableAmount,
        decimal TaxAmount,
        bool IsRecoverable,
        string Direction,
        string TaxAccountCode,
        string CurrencyCode,
        decimal ExchangeRate,
        decimal BaseTaxAmount,
        string JournalNumber,
        string ProgramCode = "DEFAULT");

    public static IReadOnlyList<TaxPeriodRow> LoadPeriod(DateTime fromDate, DateTime toDate)
    {
        if (fromDate.Date > toDate.Date)
            throw new ArgumentException("Tax period start date cannot be after its end date.");

        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxReportView))
            throw new UnauthorizedAccessException("The current user is not authorized to view tax reports.");

        var company = AppState.CurrentCompanyCode;
        var cs = DatabaseRuntime.GetConnectionString();
        var settings = TaxSvc.LoadSettings();
        if (string.IsNullOrWhiteSpace(company) || string.IsNullOrWhiteSpace(cs) ||
            settings is null)
            throw new InvalidOperationException("Tax settings are not configured for the current company.");

        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        using (connection)
        {
            connection.Open();
            using var command = connection.CreateCommand();
            var dateFrom = DatabaseRuntime.IsPostgreSql() ? "CAST($fromDate AS date)" : "$fromDate";
            var dateTo = DatabaseRuntime.IsPostgreSql() ? "CAST($toDate AS date)" : "$toDate";
            command.CommandText = PostedTaxCte() + $"""
                SELECT COALESCE(t.program_code, 'DEFAULT'), t.tax_code, t.tax_type, t.tax_treatment, t.tax_rate, t.tax_direction,
                       t.is_recoverable, t.currency_code, COUNT(*),
                       COUNT(DISTINCT t.source_doc_kind || ':' || CAST(t.source_doc_id AS TEXT)),
                       COALESCE(SUM(t.taxable_amount * t.sign), 0),
                       COALESCE(SUM(t.tax_amount * t.sign), 0), COALESCE(SUM(t.base_tax_amount * t.sign), 0)
                FROM posted_tax t
                WHERE t.company_code=$company
                  AND t.document_date >= {dateFrom}
                  AND t.document_date <= {dateTo}
                GROUP BY COALESCE(t.program_code, 'DEFAULT'), t.tax_code, t.tax_type, t.tax_treatment, t.tax_rate, t.tax_direction,
                         t.is_recoverable, t.currency_code
                ORDER BY COALESCE(t.program_code, 'DEFAULT'), t.tax_direction, t.tax_code, t.currency_code;
                """;
            Add(command, "$company", company);
            Add(command, "$fromDate", fromDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(command, "$toDate", toDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            var rows = new List<TaxPeriodRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new TaxPeriodRow(
                    Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? "DEFAULT",
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? string.Empty,
                    ToBoolean(reader.GetValue(6)),
                    Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(10), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(11), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(12), CultureInfo.InvariantCulture)));
            }
            return rows.AsReadOnly();
        }
    }

    /// <summary>
    /// Returns the immutable source-line tax register for the selected
    /// company and jurisdiction. The document date, not posting timestamp,
    /// determines the reporting period.
    /// </summary>
    public static IReadOnlyList<TaxRegisterRow> LoadRegister(DateTime fromDate, DateTime toDate)
    {
        if (fromDate.Date > toDate.Date)
            throw new ArgumentException("Tax period start date cannot be after its end date.");

        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxReportView))
            throw new UnauthorizedAccessException("The current user is not authorized to view tax reports.");

        var company = AppState.CurrentCompanyCode;
        var cs = DatabaseRuntime.GetConnectionString();
        var settings = TaxSvc.LoadSettings();
        if (string.IsNullOrWhiteSpace(company) || string.IsNullOrWhiteSpace(cs) ||
            settings is null)
            throw new InvalidOperationException("Tax settings are not configured for the current company.");

        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        using (connection)
        {
            connection.Open();
            using var command = connection.CreateCommand();
            var dateFrom = DatabaseRuntime.IsPostgreSql() ? "CAST($fromDate AS date)" : "$fromDate";
            var dateTo = DatabaseRuntime.IsPostgreSql() ? "CAST($toDate AS date)" : "$toDate";
            command.CommandText = PostedTaxCte() + $"""
                SELECT t.document_date, t.source_doc_kind, t.source_doc_no, t.line_no,
                       t.tax_code, t.tax_type, t.tax_treatment, t.tax_rate, t.taxable_amount * t.sign,
                       t.tax_amount * t.sign, t.is_recoverable, t.tax_direction, t.tax_account_code,
                       t.currency_code, t.exchange_rate, t.base_tax_amount * t.sign, t.posted_journal_no,
                       COALESCE(t.program_code, 'DEFAULT')
                FROM posted_tax t
                WHERE t.company_code=$company
                  AND t.document_date >= {dateFrom}
                  AND t.document_date <= {dateTo}
                ORDER BY t.document_date, t.source_doc_kind, t.source_doc_no, t.line_no, t.tax_code, t.posted_journal_no;
                """;
            Add(command, "$company", company);
            Add(command, "$fromDate", fromDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(command, "$toDate", toDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            var rows = new List<TaxRegisterRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new TaxRegisterRow(
                    ReadDate(reader.GetValue(0)),
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture),
                    ToBoolean(reader.GetValue(10)),
                    Convert.ToString(reader.GetValue(11), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(12), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(13), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(14), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(15), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(16), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToString(reader.GetValue(17), CultureInfo.InvariantCulture) ?? "DEFAULT"));
            }
            return rows.AsReadOnly();
        }
    }

    public sealed record WithholdingRow(
        long SupplierId,
        string SupplierName,
        string TaxCode,
        decimal Rate,
        string CurrencyCode,
        int InvoiceCount,
        decimal TaxableBase,
        decimal AmountWithheld,
        decimal BaseAmountWithheld,
        string CertificateReference,
        string InvoiceReferences);

    /// <summary>
    /// Withholding view (W1): per supplier, per period, straight from
    /// tax_transactions (tax_type 'WITHHOLDING') — no parallel store.
    /// Reversal rows (negative, under the return document) net against
    /// the original withholding. The certificate reference is derived
    /// deterministically from the register rows it summarises:
    /// WHT-&lt;yyyyMM of period end&gt;-&lt;supplier&gt;-&lt;tax code&gt;.
    /// </summary>
    public static IReadOnlyList<WithholdingRow> LoadWithholding(DateTime fromDate, DateTime toDate)
    {
        if (fromDate.Date > toDate.Date)
            throw new ArgumentException("Tax period start date cannot be after its end date.");

        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxReportView))
            throw new UnauthorizedAccessException("The current user is not authorized to view tax reports.");

        var company = AppState.CurrentCompanyCode;
        var cs = DatabaseRuntime.GetConnectionString();
        var settings = TaxSvc.LoadSettings();
        if (string.IsNullOrWhiteSpace(company) || string.IsNullOrWhiteSpace(cs) ||
            settings is null)
            throw new InvalidOperationException("Tax settings are not configured for the current company.");

        var isPg = DatabaseRuntime.IsPostgreSql();
        DbConnection connection = isPg
            ? new ShouTech.Infrastructure.GuardedPgConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        using (connection)
        {
            connection.Open();
            using var command = connection.CreateCommand();
            var dateFrom = isPg ? "CAST($fromDate AS date)" : "$fromDate";
            var dateTo = isPg ? "CAST($toDate AS date)" : "$toDate";
            var refsExpr = isPg
                ? "string_agg(DISTINCT t.source_doc_no, ', ')"
                : "GROUP_CONCAT(DISTINCT t.source_doc_no)";
            command.CommandText = PostedTaxCte() + $"""
                SELECT COALESCE(d.party_id, 0), COALESCE(d.party_name, ''),
                       t.tax_code, t.tax_rate, t.currency_code,
                       COUNT(DISTINCT t.source_doc_kind || ':' || CAST(t.source_doc_id AS TEXT)),
                       COALESCE(SUM(t.taxable_amount * t.sign), 0),
                       COALESCE(SUM(t.tax_amount * t.sign), 0), COALESCE(SUM(t.base_tax_amount * t.sign), 0),
                       {refsExpr}
                FROM posted_tax t
                LEFT JOIN purchase_documents d ON d.doc_id = t.source_doc_id
                WHERE t.company_code=$company
                  AND t.tax_type='WITHHOLDING'
                  AND t.document_date >= {dateFrom}
                  AND t.document_date <= {dateTo}
                GROUP BY COALESCE(d.party_id, 0), COALESCE(d.party_name, ''),
                         t.tax_code, t.tax_rate, t.currency_code
                ORDER BY d.party_name, t.tax_code;
                """;
            Add(command, "$company", company);
            Add(command, "$fromDate", fromDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(command, "$toDate", toDate.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            var rows = new List<WithholdingRow>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var supplierId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                var taxCode = Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty;
                rows.Add(new WithholdingRow(
                    supplierId,
                    Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                    taxCode,
                    Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
                    $"WHT-{toDate:yyyyMM}-{supplierId.ToString(CultureInfo.InvariantCulture)}-{taxCode}",
                    Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture) ?? string.Empty));
            }
            return rows.AsReadOnly();
        }
    }

    /// <summary>
    /// The posted-lines basis shared by all three tax views: snapshots
    /// whose journal is posted (status 1, or 2 for a reversed original)
    /// for the same company and carries a line on the snapshot's tax
    /// account. The reversal journal of that entry contributes the
    /// snapshot with sign -1 under its own journal number. Journal
    /// numbers repeat per fiscal period, so the match also pins the
    /// entry date and the source document the journal was posted for.
    /// </summary>
    private static string PostedTaxCte() => """
        WITH posted_tax AS (
            SELECT t.*,
                   CASE WHEN j.reversal_of_entry_id IS NULL THEN 1 ELSE -1 END AS sign,
                   j.document_number AS posted_journal_no
            FROM tax_transactions t
            INNER JOIN journal_entries j ON j.status IN (1, 2)
            LEFT JOIN journal_entries o ON o.journal_entry_id = j.reversal_of_entry_id
            INNER JOIN companies co ON co.company_id = j.company_id AND co.company_code = t.company_code
            WHERE (j.document_number = t.journal_doc_no OR o.document_number = t.journal_doc_no)
              AND j.entry_date = t.document_date
              AND j.source_doc_type = t.source_doc_kind
              AND j.source_doc_id = CAST(t.source_doc_id AS TEXT)
              AND EXISTS (
                    SELECT 1
                    FROM journal_entry_lines l
                    INNER JOIN chart_of_accounts a
                      ON a.account_id = l.account_id AND a.company_id = j.company_id
                    WHERE l.journal_entry_id = j.journal_entry_id
                      AND a.account_code = t.tax_account_code
                  )
        )
        """;

    private static DateTime ReadDate(object value)
        => value switch
        {
            DateOnly date => date.ToDateTime(TimeOnly.MinValue),
            DateTime dateTime => dateTime,
            _ => Convert.ToDateTime(value, CultureInfo.InvariantCulture)
        };

    private static bool ToBoolean(object value)
        => value is bool flag
            ? flag
            : value is not null and not DBNull &&
              Convert.ToInt32(value, CultureInfo.InvariantCulture) == 1;

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
