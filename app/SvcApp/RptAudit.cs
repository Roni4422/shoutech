using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>One stored report-row audit mark: the source document
/// identity plus who marked it audited/reviewed and when (UTC).</summary>
public sealed record RowAuditMark(
    string Kind, long DocId, string DocNo,
    string? By, string? ByName, string AtUtc);

/// <summary>Source-document identity of one report row, as
/// resolved by <see cref="RptAudit.IdentityOf"/>. DocId is 0 and
/// DocNo empty when the row carries only the other half; journal
/// kinds (JV, VCH-RCV, VCH-PAY) always key on DocNo, the journal
/// document_number.</summary>
public readonly record struct RowAuditIdentity(
    string Kind, long DocId, string DocNo);

/// <summary>
/// Report row audit marks (migration 219, owner 2026-12-30): an
/// auditor marks a report row as reviewed; the mark is stored
/// against the SOURCE document identity (company + kind + doc
/// id/doc no) in report_row_audits, so the same source shows as
/// audited in every report. Editing the source document content
/// or any of its lines clears the mark automatically through
/// database triggers (AUTO_CLEAR in report_row_audit_events);
/// a payment touching only paid_amount keeps the mark.
///
/// Marking needs REPORTS.AUDIT.MARK; clearing needs the
/// sensitive REPORTS.AUDIT.CLEAR. Both write a mark/event row in
/// one transaction and a SecurityAuditLog entry after commit.
/// </summary>
public static class RptAudit
{
    private static readonly object Gate = new();

    /// <summary>Dictionary key for one identity, shared by
    /// <see cref="LoadMarks"/> results and report-row lookups.</summary>
    public static string Key(string kind, long docId, string? docNo) =>
        string.Concat(
            (kind ?? string.Empty).Trim().ToUpperInvariant(), "|",
            docId.ToString(CultureInfo.InvariantCulture), "|",
            (docNo ?? string.Empty).Trim());

    public static string Key(RowAuditIdentity identity) =>
        Key(identity.Kind, identity.DocId, identity.DocNo);

    public static string Key(RowAuditMark mark) =>
        Key(mark.Kind, mark.DocId, mark.DocNo);

    /// <summary>
    /// Resolves the source-document identity behind one report
    /// row, mirroring DocOpen.TryOpenRowAsync: explicit drill
    /// identity (_Doc*) wins over display columns, kinds are
    /// normalized with DocOpen's map, an RCV row carrying its
    /// journal number is the receipt voucher (VCH-RCV), and a
    /// journal number alone is a journal voucher (JV). Rows with
    /// no kind, or with neither doc id nor doc no (aggregates /
    /// totals), return null: they cannot be audited.
    /// </summary>
    public static RowAuditIdentity? IdentityOf(
        IReadOnlyDictionary<string, object?> row)
    {
        ArgumentNullException.ThrowIfNull(row);
        var docNo = Text(row, "_DocNo", "SourceDocNo", "DocNo",
            "DocumentNo", "VoucherNo", "JournalNo");
        var rawKind = Text(row, "_DocKind", "SourceKind",
            "DocKind", "DocumentKind", "Kind", "MoveTypeCode");
        var kind = NormalizeKind(rawKind);
        var docId = Number(row, "_DocId", "SourceDocId", "DocId", "DocumentId");
        var journalNo = Text(row, "_JournalNo", "JournalNo");
        // RCV is both a purchase-receipt document kind and the
        // receipt-voucher journal series; a ledger row carrying
        // its journal number is the voucher.
        if (string.Equals(rawKind?.Trim(), "RCV",
                StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(journalNo))
            kind = "VCH-RCV";
        if (kind is null)
        {
            // Unknown source family: the journal voucher itself is
            // the source operation the auditor reviewed.
            return string.IsNullOrWhiteSpace(journalNo)
                ? null
                : new RowAuditIdentity("JV", 0, journalNo.Trim());
        }
        if (kind is "JV" or "VCH-RCV" or "VCH-PAY")
        {
            // Journal marks key on document_number only (the
            // auto-clear triggers match it); a numeric doc id
            // means nothing for a journal entry.
            var number = !string.IsNullOrWhiteSpace(journalNo)
                ? journalNo.Trim()
                : docNo?.Trim();
            return string.IsNullOrWhiteSpace(number)
                ? null
                : new RowAuditIdentity(kind, 0, number);
        }
        if (docId <= 0 && string.IsNullOrWhiteSpace(docNo))
            return null;
        return new RowAuditIdentity(
            kind, docId, docNo?.Trim() ?? string.Empty);
    }

    /// <summary>Kind normalization copied from
    /// DocOpen.NormalizeKind (kept in step with it; DocOpen is a
    /// Views type and this service must not depend on it).</summary>
    public static string? NormalizeKind(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().ToUpperInvariant()
            .Replace("_", string.Empty).Replace("-", string.Empty)
            .Replace(" ", string.Empty);
        return value switch
        {
            "SAL" or "SALESINVOICE" or "SALE" => "SAL",
            "SRT" or "SALESRETURN" => "SRT",
            "POS" or "POSSALE" => "POS",
            "QUO" or "QUOTATION" or "SALESQUOTATION" => "QUO",
            "SO" or "SALESORDER" => "SO",
            "DLV" or "DELIVERYNOTE" => "DLV",
            "PUR" or "PURCHASEINVOICE" or "PURCHASE" => "PUR",
            "PRT" or "PURCHASERETURN" => "PRT",
            "PO" or "PURCHASEORDER" => "PO",
            "RCV" or "PURCHASERECEIPT" or "RECEIPT" => "RCV",
            "ENT" or "STOCKIN" or "ENTRY" => "ENT",
            "EXT" or "STOCKOUT" or "EXIT" => "EXT",
            "TRN" or "TRANSFER" or "TRANSFERIN" or "TRANSFEROUT"
                or "STOCKTRANSFER" => "TRN",
            "OPN" or "OPENINGSTOCK" or "OPENING" => "OPN",
            "CNT" or "COUNT" or "COUNTCLOSE" or "INVENTORYCOUNT"
                => "CNT",
            "JV" or "JOURNAL" or "JOURNALVOUCHER" => "JV",
            "VCHRCV" or "RECEIPTVOUCHER" => "VCH-RCV",
            "VCHPAY" or "PAYMENTVOUCHER" => "VCH-PAY",
            "CHQIN" or "CHEQUEIN" => "CHQ-IN",
            "CHQOUT" or "CHEQUEOUT" => "CHQ-OUT",
            // Journal source type for payment vouchers.
            "PAY" => "VCH-PAY",
            _ => null
        };
    }

    /// <summary>All audit marks of one company, keyed by
    /// <see cref="Key(string,long,string)"/>. Empty when no
    /// company database is configured; database errors throw.</summary>
    public static Dictionary<string, RowAuditMark> LoadMarks(
        string companyCode)
    {
        var marks = new Dictionary<string, RowAuditMark>(
            StringComparer.Ordinal);
        lock (Gate)
        {
            using var connection = OpenCompany();
            if (connection is null)
                return marks;
            var companyId = ResolveCompanyId(connection, null, companyCode);
            using var cmd = connection.CreateCommand();
            cmd.CommandText =
                "SELECT source_kind, source_doc_id, source_doc_no, " +
                "audited_by, audited_by_name, audited_utc " +
                "FROM report_row_audits WHERE company_id=@company";
            AddParam(cmd, "@company", companyId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var mark = new RowAuditMark(
                    Convert.ToString(reader.GetValue(0),
                        CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToInt64(reader.GetValue(1),
                        CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(2),
                        CultureInfo.InvariantCulture) ?? string.Empty,
                    reader.IsDBNull(3) ? null
                        : Convert.ToString(reader.GetValue(3),
                            CultureInfo.InvariantCulture),
                    reader.IsDBNull(4) ? null
                        : Convert.ToString(reader.GetValue(4),
                            CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(5),
                        CultureInfo.InvariantCulture) ?? string.Empty);
                marks[Key(mark)] = mark;
            }
            return marks;
        }
    }

    /// <summary>Marks the given source documents audited by the
    /// current user. Requires REPORTS.AUDIT.MARK. Returns the
    /// number of distinct identities marked.</summary>
    public static int Mark(
        string companyCode,
        IEnumerable<RowAuditIdentity> identities,
        string username,
        string? displayName) =>
        Apply(companyCode, identities, username, displayName, mark: true);

    /// <summary>Clears audit marks from the given source
    /// documents. Requires the sensitive REPORTS.AUDIT.CLEAR.
    /// Returns the number of marks actually removed.</summary>
    public static int Clear(
        string companyCode,
        IEnumerable<RowAuditIdentity> identities,
        string username,
        string? displayName) =>
        Apply(companyCode, identities, username, displayName, mark: false);

    private static int Apply(
        string companyCode,
        IEnumerable<RowAuditIdentity> identities,
        string username,
        string? displayName,
        bool mark)
    {
        ArgumentNullException.ThrowIfNull(identities);
        var permission = mark
            ? PermCat.Reporting.AuditMark
            : PermCat.Reporting.AuditClear;
        if (!AppHost.Permissions.Has(permission))
            throw new InvalidOperationException(
                $"Permission {permission} is required to " +
                (mark ? "mark report rows audited."
                      : "clear report row audit marks."));

        var distinct = new Dictionary<string, RowAuditIdentity>(
            StringComparer.Ordinal);
        foreach (var identity in identities)
        {
            var kind = (identity.Kind ?? string.Empty).Trim()
                .ToUpperInvariant();
            var docNo = (identity.DocNo ?? string.Empty).Trim();
            if (kind.Length == 0
                || (identity.DocId <= 0 && docNo.Length == 0))
                throw new ArgumentException(
                    "A report row audit identity needs a kind and a " +
                    "doc id or doc no.", nameof(identities));
            var normalized = new RowAuditIdentity(
                kind, identity.DocId, docNo);
            distinct[Key(normalized)] = normalized;
        }
        if (distinct.Count == 0)
            return 0;

        var actor = string.IsNullOrWhiteSpace(username)
            ? null : username.Trim();
        var actorName = string.IsNullOrWhiteSpace(displayName)
            ? null : displayName.Trim();
        var atUtc = AppClock.UtcNow.ToString(
            "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture);
        var affected = 0;
        lock (Gate)
        {
            using var connection = OpenCompany()
                ?? throw new InvalidOperationException(
                    "No company database is configured; report row " +
                    "audit marks cannot be saved.");
            using var tx = connection.BeginTransaction();
            var companyId = ResolveCompanyId(connection, tx, companyCode);
            foreach (var identity in distinct.Values)
            {
                if (mark)
                {
                    using var upsert = connection.CreateCommand();
                    upsert.Transaction = tx;
                    upsert.CommandText =
                        "INSERT INTO report_row_audits(company_id," +
                        "source_kind,source_doc_id,source_doc_no," +
                        "audited_by,audited_by_name,audited_utc) " +
                        "VALUES(@company,@kind,@docId,@docNo,@by,@byName,@at) " +
                        "ON CONFLICT(company_id,source_kind,source_doc_id," +
                        "source_doc_no) DO UPDATE SET " +
                        "audited_by=excluded.audited_by, " +
                        "audited_by_name=excluded.audited_by_name, " +
                        "audited_utc=excluded.audited_utc";
                    AddIdentityParams(upsert, companyId, identity);
                    AddParam(upsert, "@by", actor);
                    AddParam(upsert, "@byName", actorName);
                    AddParam(upsert, "@at", atUtc);
                    upsert.ExecuteNonQuery();
                    affected++;
                }
                else
                {
                    using var delete = connection.CreateCommand();
                    delete.Transaction = tx;
                    delete.CommandText =
                        "DELETE FROM report_row_audits " +
                        "WHERE company_id=@company AND source_kind=@kind " +
                        "AND source_doc_id=@docId AND source_doc_no=@docNo";
                    AddIdentityParams(delete, companyId, identity);
                    if (delete.ExecuteNonQuery() == 0)
                        continue; // no mark: no event, not counted
                    affected++;
                }
                using var evt = connection.CreateCommand();
                evt.Transaction = tx;
                evt.CommandText =
                    "INSERT INTO report_row_audit_events(company_id," +
                    "source_kind,source_doc_id,source_doc_no,action," +
                    "actor,actor_name,at_utc) " +
                    "VALUES(@company,@kind,@docId,@docNo,@action," +
                    "@by,@byName,@at)";
                AddIdentityParams(evt, companyId, identity);
                AddParam(evt, "@action", mark ? "MARK" : "CLEAR");
                AddParam(evt, "@by", actor);
                AddParam(evt, "@byName", actorName);
                AddParam(evt, "@at", atUtc);
                evt.ExecuteNonQuery();
            }
            tx.Commit();
        }

        SecurityAuditLog.Write(
            companyCode, null, actor ?? "(unknown)",
            mark ? SecurityAuditLog.ReportRowAuditMark
                 : SecurityAuditLog.ReportRowAuditClear,
            $"{(mark ? "Marked" : "Cleared")} {affected} report row " +
            $"audit mark(s): {Summarize(distinct.Values)}");
        return affected;
    }

    private static string Summarize(
        IEnumerable<RowAuditIdentity> identities)
    {
        var parts = new List<string>();
        var total = 0;
        foreach (var identity in identities)
        {
            total++;
            if (parts.Count < 20)
                parts.Add(identity.DocNo.Length > 0
                    ? $"{identity.Kind} {identity.DocNo}"
                    : $"{identity.Kind} #{identity.DocId}");
        }
        return string.Join(", ", parts)
            + (total > parts.Count ? $", +{total - parts.Count} more" : "");
    }

    private static DbConnection? OpenCompany()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            return null;
        var isPostgreSql = DatabaseRuntime.IsPostgreSql();
        DbConnection connection = isPostgreSql
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
            : new SqliteConnection(
                DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        // Migration 219 creates the tables (and the auto-clear
        // triggers); this guard only keeps a not-yet-migrated
        // company database working instead of losing marks.
        using var cmd = connection.CreateCommand();
        cmd.CommandText = isPostgreSql
            ? "CREATE TABLE IF NOT EXISTS report_row_audits (" +
              "company_id TEXT NOT NULL, source_kind TEXT NOT NULL, " +
              "source_doc_id BIGINT NOT NULL DEFAULT 0, " +
              "source_doc_no TEXT NOT NULL DEFAULT '', audited_by TEXT, " +
              "audited_by_name TEXT, audited_utc TEXT NOT NULL, " +
              "PRIMARY KEY (company_id, source_kind, source_doc_id, " +
              "source_doc_no)); " +
              "CREATE TABLE IF NOT EXISTS report_row_audit_events (" +
              "event_id BIGINT GENERATED BY DEFAULT AS IDENTITY " +
              "PRIMARY KEY, company_id TEXT NOT NULL, " +
              "source_kind TEXT NOT NULL, " +
              "source_doc_id BIGINT NOT NULL DEFAULT 0, " +
              "source_doc_no TEXT NOT NULL DEFAULT '', " +
              "action TEXT NOT NULL CHECK (action IN " +
              "('MARK','CLEAR','AUTO_CLEAR')), actor TEXT, " +
              "actor_name TEXT, at_utc TEXT NOT NULL)"
            : "CREATE TABLE IF NOT EXISTS report_row_audits (" +
              "company_id TEXT NOT NULL, source_kind TEXT NOT NULL, " +
              "source_doc_id INTEGER NOT NULL DEFAULT 0, " +
              "source_doc_no TEXT NOT NULL DEFAULT '', audited_by TEXT, " +
              "audited_by_name TEXT, audited_utc TEXT NOT NULL, " +
              "PRIMARY KEY (company_id, source_kind, source_doc_id, " +
              "source_doc_no)); " +
              "CREATE TABLE IF NOT EXISTS report_row_audit_events (" +
              "event_id INTEGER NOT NULL PRIMARY KEY AUTOINCREMENT, " +
              "company_id TEXT NOT NULL, source_kind TEXT NOT NULL, " +
              "source_doc_id INTEGER NOT NULL DEFAULT 0, " +
              "source_doc_no TEXT NOT NULL DEFAULT '', " +
              "action TEXT NOT NULL CHECK (action IN " +
              "('MARK','CLEAR','AUTO_CLEAR')), actor TEXT, " +
              "actor_name TEXT, at_utc TEXT NOT NULL)";
        cmd.ExecuteNonQuery();
        return connection;
    }

    /// <summary>Marks store the companies.company_id value (the
    /// same TEXT company identity sales_documents carries, GUID
    /// "D" form) so the auto-clear triggers match; the company
    /// code itself is the fallback when no companies row matches.</summary>
    private static string ResolveCompanyId(
        DbConnection connection, DbTransaction? tx, string companyCode)
    {
        var code = (companyCode ?? string.Empty).Trim();
        if (code.Length == 0)
            return code;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText =
            "SELECT company_id FROM companies WHERE company_code=@code";
        AddParam(cmd, "@code", code);
        var value = cmd.ExecuteScalar();
        var text = value is null or DBNull
            ? null
            : Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
        if (string.IsNullOrWhiteSpace(text))
            return code;
        return Guid.TryParse(text, out var guid)
            ? guid.ToString("D")
            : text;
    }

    private static void AddIdentityParams(
        DbCommand cmd, string companyId, RowAuditIdentity identity)
    {
        AddParam(cmd, "@company", companyId);
        AddParam(cmd, "@kind", identity.Kind);
        AddParam(cmd, "@docId", identity.DocId);
        AddParam(cmd, "@docNo", identity.DocNo);
    }

    private static void AddParam(DbCommand cmd, string name, object? value)
    {
        var parameter = cmd.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        cmd.Parameters.Add(parameter);
    }

    private static string? Text(
        IReadOnlyDictionary<string, object?> row, params string[] keys)
    {
        foreach (var key in keys)
            if (row.TryGetValue(key, out var value)
                && value is not null
                && !string.IsNullOrWhiteSpace(
                    Convert.ToString(value, CultureInfo.InvariantCulture)))
                return Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim();
        return null;
    }

    private static long Number(
        IReadOnlyDictionary<string, object?> row, params string[] keys)
    {
        foreach (var key in keys)
            if (row.TryGetValue(key, out var value) && value is not null
                && long.TryParse(
                    Convert.ToString(value, CultureInfo.InvariantCulture),
                    NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out var parsed) && parsed > 0)
                return parsed;
        return 0;
    }
}
