using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;

namespace ShouTech.Infrastructure;

/// <summary>
/// Unified document search behind DocSearchWin (search-coverage phase).
/// Extends the original commercial-document-only search (invoices,
/// returns, quotations, orders through OrderDocumentRepository.ListAsync)
/// to every document family the program stores:
///
///   commercial  SAL SRT POS QUO SO DLV (sales_documents) and
///               PUR PRT PO RCV ENT EXT TRN OPN CNT (purchase_documents)
///   journal     JV (manual journal vouchers, journal_entries)
///   vouchers    VCH-RCV receipt / VCH-PAY payment (journal_entries
///               whose JV/RCV/PAY source series is RCV/PAY)
///   cheques     CHQ-IN / CHQ-OUT (cheques)
///   attachments ATT-SAL / ATT-PUR (purchase_document_attachments
///               metadata: original name, media type, uploader; the
///               file bytes live outside the database, so no extracted
///               attachment text exists to search)
///
/// Guarantees:
///   * company-scoped: every source matches the company's Guid key or
///     its company-code key (the document tables carry both), never
///     another company's rows;
///   * permission-filtered BEFORE any row is read: the caller passes
///     the set of kind codes the signed-in user may view (computed
///     from the DOC matrix / generic family keys); a kind outside the
///     set is not queried at all, so counts and pages cannot leak it;
///   * capped and paged: at most <see cref="MaxLimit"/> rows per page
///     (default <see cref="DefaultLimit"/>), with HasMore so the UI
///     can say more exist instead of loading unbounded results;
///   * Arabic-tolerant partial matching consistent with the
///     contextual lookup search (LookupSearch.Normalize): diacritics
///     and tatweel ignored, alef/ya variants folded, case folded, and
///     Arabic-Indic digits folded to Western digits. Matching runs
///     in memory over header + line text (commercial line
///     description/material code, journal line note/account) because
///     SQL LIKE cannot fold Arabic variants; each source scan is
///     bounded by <see cref="ScanCapPerSource"/> newest rows and a
///     truncated scan is reported, never silent.
///
/// Parameterized SQL only; table/column names come from the fixed
/// catalog below, never from user input. SQLite + PostgreSQL.
/// </summary>
public sealed class DocSearchService
{
    public const int DefaultLimit = 200;
    public const int MaxLimit = 500;
    public const int ScanCapPerSource = 5000;

    /// <summary>One searchable document kind. DocPermissionKey is the
    /// DOC-matrix key when the kind has one (caller applies HasDoc
    /// semantics); otherwise the generic family key decides.</summary>
    public sealed record KindInfo(
        string Code, string? DocPermissionKey, string GenericPermissionKey, string LabelKey);

    public static class Kinds
    {
        public const string SalesInvoice = "SAL";
        public const string SalesReturn = "SRT";
        public const string PosSale = "POS";
        public const string SalesQuotation = "QUO";
        public const string SalesOrder = "SO";
        public const string DeliveryNote = "DLV";
        public const string PurchaseInvoice = "PUR";
        public const string PurchaseReturn = "PRT";
        public const string PurchaseOrder = "PO";
        public const string PurchaseReceipt = "RCV";
        public const string StockIn = "ENT";
        public const string StockOut = "EXT";
        public const string StockTransfer = "TRN";
        public const string OpeningStock = "OPN";
        public const string InventoryCount = "CNT";
        public const string Journal = "JV";
        public const string ReceiptVoucher = "VCH-RCV";
        public const string PaymentVoucher = "VCH-PAY";
        public const string ChequeIn = "CHQ-IN";
        public const string ChequeOut = "CHQ-OUT";
        public const string AttachmentSales = "ATT-SAL";
        public const string AttachmentPurchase = "ATT-PUR";
    }

    /// <summary>Every searchable kind with the permission that gates
    /// viewing it. Generic keys mirror the owning windows' checks
    /// (PosSalesWin DOC.POS.VIEW/POS.REPORTS.VIEW, CshWin
    /// VCH.VOUCHER.VIEW, ChqWin VCH.SECURITY.VIEW, attachment
    /// SALES.ATTACH.VIEW / PUR.ATTACH.VIEW).</summary>
    public static readonly IReadOnlyList<KindInfo> Catalog = new[]
    {
        new KindInfo(Kinds.SalesInvoice, "DOC.SAL.VIEW", "SALES.INVOICE.VIEW", "DocSearch.KindSalesInvoice"),
        new KindInfo(Kinds.SalesReturn, "DOC.SRT.VIEW", "SALES.RETURN.VIEW", "DocSearch.KindSalesReturn"),
        new KindInfo(Kinds.PosSale, "DOC.POS.VIEW", "POS.REPORTS.VIEW", "DocSearch.KindPosSale"),
        new KindInfo(Kinds.SalesQuotation, "DOC.QUO.VIEW", "SALES.QUOTATION.VIEW", "DocSearch.KindQuotation"),
        new KindInfo(Kinds.SalesOrder, "DOC.SO.VIEW", "SALES.ORDER.VIEW", "DocSearch.KindSalesOrder"),
        new KindInfo(Kinds.DeliveryNote, null, "DELIVERY.ORDER.VIEW", "DocSearch.KindDeliveryNote"),
        new KindInfo(Kinds.PurchaseInvoice, "DOC.PUR.VIEW", "PURCH.INVOICE.VIEW", "DocSearch.KindPurchaseInvoice"),
        new KindInfo(Kinds.PurchaseReturn, "DOC.PRT.VIEW", "PURCH.RETURN.VIEW", "DocSearch.KindPurchaseReturn"),
        new KindInfo(Kinds.PurchaseOrder, "DOC.PO.VIEW", "PURCH.ORDER.VIEW", "DocSearch.KindPurchaseOrder"),
        new KindInfo(Kinds.PurchaseReceipt, null, "PURCH.ORDER.VIEW", "DocSearch.KindPurchaseReceipt"),
        new KindInfo(Kinds.StockIn, "DOC.ENT.VIEW", "INV.STOCK.VIEW", "DocSearch.KindStockIn"),
        new KindInfo(Kinds.StockOut, "DOC.EXT.VIEW", "INV.STOCK.VIEW", "DocSearch.KindStockOut"),
        new KindInfo(Kinds.StockTransfer, "DOC.TRN.VIEW", "INV.STOCK.VIEW", "DocSearch.KindStockTransfer"),
        new KindInfo(Kinds.OpeningStock, "DOC.OPN.VIEW", "INV.STOCK.VIEW", "DocSearch.KindOpeningStock"),
        new KindInfo(Kinds.InventoryCount, "DOC.CNT.VIEW", "INV.STOCK.VIEW", "DocSearch.KindInventoryCount"),
        new KindInfo(Kinds.Journal, null, "ACC.JOURNAL.VIEW", "DocSearch.KindJournal"),
        new KindInfo(Kinds.ReceiptVoucher, null, "VCH.VOUCHER.VIEW", "DocSearch.KindReceiptVoucher"),
        new KindInfo(Kinds.PaymentVoucher, null, "VCH.VOUCHER.VIEW", "DocSearch.KindPaymentVoucher"),
        new KindInfo(Kinds.ChequeIn, null, "VCH.SECURITY.VIEW", "DocSearch.KindChequeIn"),
        new KindInfo(Kinds.ChequeOut, null, "VCH.SECURITY.VIEW", "DocSearch.KindChequeOut"),
        new KindInfo(Kinds.AttachmentSales, null, "SALES.ATTACH.VIEW", "DocSearch.KindAttachment"),
        new KindInfo(Kinds.AttachmentPurchase, null, "PUR.ATTACH.VIEW", "DocSearch.KindAttachment"),
    };

    private static readonly string[] SalesKinds =
        { Kinds.SalesInvoice, Kinds.SalesReturn, Kinds.PosSale, Kinds.SalesQuotation, Kinds.SalesOrder, Kinds.DeliveryNote };
    private static readonly string[] PurchaseKinds =
        { Kinds.PurchaseInvoice, Kinds.PurchaseReturn, Kinds.PurchaseOrder, Kinds.PurchaseReceipt,
          Kinds.StockIn, Kinds.StockOut, Kinds.StockTransfer, Kinds.OpeningStock, Kinds.InventoryCount };

    public sealed record Request(
        Guid CompanyId,
        IReadOnlySet<string> AllowedKinds,
        string? Query = null,
        string? Status = null,
        DateOnly? From = null,
        DateOnly? To = null,
        int Limit = DefaultLimit,
        int Offset = 0,
        // Ordinary-user scope for POS bills: when set (the caller is
        // not a POS manager, POS.INVOICE.CORRECT), POS rows are
        // limited to bills this user created; managers pass null
        // and search every bill. Other kinds are unaffected.
        string? PosOwnerScope = null);

    /// <summary>One result row. RefId is the stable identity (doc id,
    /// journal entry id, cheque id, attachment id); DocId is set for
    /// commercial documents and for an attachment's owner. OwnerKind /
    /// OwnerDocId / OwnerDocNo identify an attachment's document so
    /// Open can land on the owning window.</summary>
    public sealed record Row(
        string Kind, string RefId, long? DocId, string DocNo, DateOnly? Date,
        string Party, decimal Total, string Status, string Detail,
        string? OwnerKind = null, long? OwnerDocId = null, string? OwnerDocNo = null);

    /// <summary>A capped page. MatchedInScan counts matches found in
    /// the bounded scans; ScanTruncated warns that a source held more
    /// rows than the scan cap, so older matches may be missing and
    /// the user should narrow the filters.</summary>
    public sealed record Page(
        IReadOnlyList<Row> Rows, int Offset, int Limit,
        bool HasMore, bool ScanTruncated, int MatchedInScan);

    private readonly string _provider;
    private readonly string _connectionString;
    private bool Pg => _provider == "PostgreSQL";

    public DocSearchService(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = string.Equals(provider, "PostgreSQL", StringComparison.OrdinalIgnoreCase)
            ? "PostgreSQL" : "SQLite";
        _connectionString = connectionString;
    }

    public async Task<Page> SearchAsync(Request request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.CompanyId == Guid.Empty)
            throw new ArgumentException("Company is required.", nameof(request));
        var limit = Math.Clamp(request.Limit, 1, MaxLimit);
        var offset = Math.Max(0, request.Offset);
        var allowed = request.AllowedKinds ?? new HashSet<string>();
        var query = Normalize(request.Query);

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var companyCode = await ResolveCompanyCodeAsync(connection, request.CompanyId, cancellationToken)
            .ConfigureAwait(false);
        var keys = new[] { request.CompanyId.ToString("D"), companyCode }
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(k => k!)
            .ToArray();

        var rows = new List<Row>();
        var truncated = false;

        truncated |= await SearchCommercialAsync(connection, keys, allowed, SalesKinds,
            "sales_documents", "sales_document_lines", request, query, rows, cancellationToken)
            .ConfigureAwait(false);
        truncated |= await SearchCommercialAsync(connection, keys, allowed, PurchaseKinds,
            "purchase_documents", "purchase_document_lines", request, query, rows, cancellationToken)
            .ConfigureAwait(false);
        truncated |= await SearchJournalAsync(connection, keys, allowed, request, query, rows, cancellationToken)
            .ConfigureAwait(false);
        truncated |= await SearchChequesAsync(connection, keys, allowed, request, query, rows, cancellationToken)
            .ConfigureAwait(false);
        truncated |= await SearchAttachmentsAsync(connection, keys, allowed, request, query, rows, cancellationToken)
            .ConfigureAwait(false);

        var ordered = rows
            .OrderByDescending(r => r.Date ?? DateOnly.MinValue)
            .ThenBy(r => r.DocNo, StringComparer.OrdinalIgnoreCase)
            .ThenBy(r => r.Kind, StringComparer.Ordinal)
            .ToList();
        var page = ordered.Skip(offset).Take(limit).ToList();
        return new Page(page, offset, limit,
            HasMore: ordered.Count > offset + limit || truncated,
            ScanTruncated: truncated,
            MatchedInScan: ordered.Count);
    }

    // ------------------------------------------------------------ sources

    private async Task<bool> SearchCommercialAsync(
        DbConnection connection, string[] keys, IReadOnlySet<string> allowed, string[] familyKinds,
        string docs, string lines, Request request, string query, List<Row> rows,
        CancellationToken cancellationToken)
    {
        var kinds = familyKinds.Where(allowed.Contains).ToArray();
        if (kinds.Length == 0 || !await TableExistsAsync(connection, docs, cancellationToken).ConfigureAwait(false))
            return false;

        var candidates = new List<(Row Row, string Haystack)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                SELECT doc_id, doc_kind, doc_no, doc_date, party_code, party_name,
                       grand_total, status, notes, created_by
                FROM {docs}
                WHERE company_id IN ({Placeholders(keys.Length, "k")})
                  AND doc_kind IN ({Placeholders(kinds.Length, "kind")})
                  AND COALESCE(is_deleted, 0) = 0
                  AND (@status IS NULL OR status = @status)
                  AND (@from IS NULL OR doc_date >= @from)
                  AND (@to IS NULL OR doc_date <= @to)
                ORDER BY doc_date DESC, doc_id DESC
                LIMIT @scan
                """;
            BindKeys(command, keys);
            BindKinds(command, kinds);
            Add(command, "@status", (object?)NullIfBlank(request.Status) ?? DBNull.Value);
            Add(command, "@from", (object?)Iso(request.From) ?? DBNull.Value);
            Add(command, "@to", (object?)Iso(request.To) ?? DBNull.Value);
            Add(command, "@scan", ScanCapPerSource + 1);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var docId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                var partyCode = Text(reader, 4);
                var partyName = Text(reader, 5);
                var row = new Row(
                    Kind: reader.GetString(1),
                    RefId: docId.ToString(CultureInfo.InvariantCulture),
                    DocId: docId,
                    DocNo: WesternDigits(reader.GetString(2)),
                    Date: ParseDate(Text(reader, 3)),
                    Party: string.IsNullOrWhiteSpace(partyCode) ? partyName ?? "" : $"{partyCode} - {partyName}",
                    Total: Decimal(reader, 6),
                    Status: Text(reader, 7) ?? "",
                    Detail: Text(reader, 8) ?? "");
                if (row.Kind == Kinds.PosSale
                    && !string.IsNullOrWhiteSpace(request.PosOwnerScope)
                    && !string.Equals(Text(reader, 9), request.PosOwnerScope.Trim(),
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                candidates.Add((row, string.Join(" ", row.DocNo, row.Party, row.Detail)));
            }
        }

        var truncated = candidates.Count > ScanCapPerSource;
        if (truncated)
            candidates.RemoveRange(ScanCapPerSource, candidates.Count - ScanCapPerSource);

        if (query.Length > 0 && await TableExistsAsync(connection, lines, cancellationToken).ConfigureAwait(false))
        {
            // Line-level search: material code + description of every
            // candidate document, chunked under the SQLite parameter cap.
            var lineText = new Dictionary<long, StringBuilder>();
            var ids = candidates.Select(c => c.Row.DocId!.Value).ToArray();
            for (var start = 0; start < ids.Length; start += 400)
            {
                var chunk = ids.Skip(start).Take(400).ToArray();
                await using var command = connection.CreateCommand();
                command.CommandText = $"""
                    SELECT doc_id, material_code, description FROM {lines}
                    WHERE doc_id IN ({Placeholders(chunk.Length, "id")})
                    """;
                for (var i = 0; i < chunk.Length; i++)
                    Add(command, $"@id{i}", chunk[i]);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var docId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                    if (!lineText.TryGetValue(docId, out var sb))
                        lineText[docId] = sb = new StringBuilder();
                    sb.Append(' ').Append(Text(reader, 1)).Append(' ').Append(Text(reader, 2));
                }
            }
            for (var i = 0; i < candidates.Count; i++)
            {
                if (lineText.TryGetValue(candidates[i].Row.DocId!.Value, out var sb))
                    candidates[i] = (candidates[i].Row, candidates[i].Haystack + sb);
            }
        }

        AddMatches(candidates, query, rows);
        return truncated;
    }

    private async Task<bool> SearchJournalAsync(
        DbConnection connection, string[] keys, IReadOnlySet<string> allowed,
        Request request, string query, List<Row> rows, CancellationToken cancellationToken)
    {
        // Series JV = manual journal, RCV/PAY = receipt/payment cash
        // voucher. Posted entries carry the series in source_doc_type
        // with source_doc_no = JV-…/RCV-…/PAY-… and a central JRN
        // document_number; drafts carry the series number directly in
        // document_number. GL entries generated by other documents
        // (source_doc_type SAL/PUR/…) are excluded: those documents
        // appear under their own kind, never twice.
        var series = new List<(string Series, string Kind)>();
        if (allowed.Contains(Kinds.Journal)) series.Add(("JV", Kinds.Journal));
        if (allowed.Contains(Kinds.ReceiptVoucher)) series.Add(("RCV", Kinds.ReceiptVoucher));
        if (allowed.Contains(Kinds.PaymentVoucher)) series.Add(("PAY", Kinds.PaymentVoucher));
        if (series.Count == 0 || !await TableExistsAsync(connection, "journal_entries", cancellationToken).ConfigureAwait(false))
            return false;

        var hasDeleted = await ColumnExistsAsync(connection, "journal_entries", "is_deleted", cancellationToken).ConfigureAwait(false);
        var hasSource = await ColumnExistsAsync(connection, "journal_entries", "source_doc_type", cancellationToken).ConfigureAwait(false);
        var seriesExpr = hasSource
            ? "CASE WHEN source_doc_type IN ('JV','RCV','PAY') THEN source_doc_type " +
              "WHEN document_number LIKE 'JV-%' THEN 'JV' " +
              "WHEN document_number LIKE 'RCV-%' THEN 'RCV' " +
              "WHEN document_number LIKE 'PAY-%' THEN 'PAY' END"
            : "CASE WHEN document_number LIKE 'JV-%' THEN 'JV' " +
              "WHEN document_number LIKE 'RCV-%' THEN 'RCV' " +
              "WHEN document_number LIKE 'PAY-%' THEN 'PAY' END";
        var docNoExpr = hasSource ? "COALESCE(source_doc_no, document_number)" : "document_number";
        var deletedExpr = !hasDeleted ? "1 = 1"
            : Pg ? "COALESCE(is_deleted, false) = false" : "COALESCE(is_deleted, 0) = 0";
        var statusFilter = JournalStatusCode(request.Status);

        var candidates = new List<(Row Row, string Haystack)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                SELECT CAST(journal_entry_id AS TEXT), {seriesExpr}, {docNoExpr},
                       entry_date, description, status, reference_number,
                       (SELECT COALESCE(SUM(debit), 0) FROM journal_entry_lines
                         WHERE journal_entry_id = journal_entries.journal_entry_id)
                FROM journal_entries
                WHERE CAST(company_id AS TEXT) IN ({Placeholders(keys.Length, "k")})
                  AND {deletedExpr}
                  AND ({seriesExpr}) IN ({Placeholders(series.Count, "kind")})
                  AND (@status IS NULL OR status = @status)
                  AND (@from IS NULL OR entry_date >= @from)
                  AND (@to IS NULL OR entry_date <= @to)
                ORDER BY entry_date DESC, journal_entry_id DESC
                LIMIT @scan
                """;
            BindKeys(command, keys);
            for (var i = 0; i < series.Count; i++)
                Add(command, $"@kind{i}", series[i].Series);
            Add(command, "@status", (object?)statusFilter ?? DBNull.Value);
            Add(command, "@from", (object?)Iso(request.From) ?? DBNull.Value);
            Add(command, "@to", (object?)Iso(request.To) ?? DBNull.Value);
            Add(command, "@scan", ScanCapPerSource + 1);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var foundSeries = Text(reader, 1) ?? "";
                var kind = series.First(s => s.Series == foundSeries).Kind;
                var statusCode = Convert.ToInt32(reader.GetValue(5), CultureInfo.InvariantCulture);
                var row = new Row(
                    Kind: kind,
                    RefId: Text(reader, 0) ?? "",
                    DocId: null,
                    DocNo: WesternDigits(Text(reader, 2) ?? ""),
                    Date: ParseDate(Text(reader, 3)),
                    Party: "",
                    Total: Decimal(reader, 7),
                    Status: statusCode switch { 0 => "Draft", 1 => "Posted", 2 => "Reversed", _ => statusCode.ToString(CultureInfo.InvariantCulture) },
                    Detail: Text(reader, 4) ?? "");
                candidates.Add((row, string.Join(" ", row.DocNo, row.Detail, Text(reader, 6))));
            }
        }

        var truncated = candidates.Count > ScanCapPerSource;
        if (truncated)
            candidates.RemoveRange(ScanCapPerSource, candidates.Count - ScanCapPerSource);

        if (query.Length > 0 && candidates.Count > 0 &&
            await TableExistsAsync(connection, "journal_entry_lines", cancellationToken).ConfigureAwait(false))
        {
            var lineText = new Dictionary<string, StringBuilder>(StringComparer.OrdinalIgnoreCase);
            var ids = candidates.Select(c => c.Row.RefId).ToArray();
            for (var start = 0; start < ids.Length; start += 400)
            {
                var chunk = ids.Skip(start).Take(400).ToArray();
                await using var command = connection.CreateCommand();
                command.CommandText = $"""
                    SELECT CAST(journal_entry_id AS TEXT), account_id, note
                    FROM journal_entry_lines
                    WHERE CAST(journal_entry_id AS TEXT) IN ({Placeholders(chunk.Length, "id")})
                    """;
                for (var i = 0; i < chunk.Length; i++)
                    Add(command, $"@id{i}", chunk[i]);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = Text(reader, 0) ?? "";
                    if (!lineText.TryGetValue(id, out var sb))
                        lineText[id] = sb = new StringBuilder();
                    sb.Append(' ').Append(Text(reader, 1)).Append(' ').Append(Text(reader, 2));
                }
            }
            for (var i = 0; i < candidates.Count; i++)
            {
                if (lineText.TryGetValue(candidates[i].Row.RefId, out var sb))
                    candidates[i] = (candidates[i].Row, candidates[i].Haystack + sb);
            }
        }

        AddMatches(candidates, query, rows);
        return truncated;
    }

    private async Task<bool> SearchChequesAsync(
        DbConnection connection, string[] keys, IReadOnlySet<string> allowed,
        Request request, string query, List<Row> rows, CancellationToken cancellationToken)
    {
        var directions = new List<(string Direction, string Kind)>();
        if (allowed.Contains(Kinds.ChequeIn)) directions.Add(("IN", Kinds.ChequeIn));
        if (allowed.Contains(Kinds.ChequeOut)) directions.Add(("OUT", Kinds.ChequeOut));
        if (directions.Count == 0 || !await TableExistsAsync(connection, "cheques", cancellationToken).ConfigureAwait(false))
            return false;

        var hasBatch = await ColumnExistsAsync(connection, "cheques", "batch_doc_no", cancellationToken).ConfigureAwait(false);
        var batchExpr = hasBatch ? "batch_doc_no" : "NULL";
        var deletedExpr = Pg ? "COALESCE(is_deleted, false) = false" : "COALESCE(is_deleted, 0) = 0";

        var candidates = new List<(Row Row, string Haystack)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                SELECT CAST(id AS TEXT), direction, cheque_no, bank_name, drawer_name,
                       party_name, amount, issue_date, due_date, status, notes, {batchExpr}
                FROM cheques
                WHERE company_id IN ({Placeholders(keys.Length, "k")})
                  AND direction IN ({Placeholders(directions.Count, "kind")})
                  AND {deletedExpr}
                  AND (@status IS NULL OR status = @status)
                  AND (@from IS NULL OR COALESCE(issue_date, due_date) >= @from)
                  AND (@to IS NULL OR COALESCE(issue_date, due_date) <= @to)
                ORDER BY COALESCE(issue_date, due_date) DESC, cheque_no DESC
                LIMIT @scan
                """;
            BindKeys(command, keys);
            for (var i = 0; i < directions.Count; i++)
                Add(command, $"@kind{i}", directions[i].Direction);
            Add(command, "@status", (object?)NullIfBlank(request.Status) ?? DBNull.Value);
            Add(command, "@from", (object?)Iso(request.From) ?? DBNull.Value);
            Add(command, "@to", (object?)Iso(request.To) ?? DBNull.Value);
            Add(command, "@scan", ScanCapPerSource + 1);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var direction = Text(reader, 1) ?? "";
                var chequeNo = WesternDigits(Text(reader, 2) ?? "");
                var batchNo = WesternDigits(Text(reader, 11) ?? "");
                var row = new Row(
                    Kind: directions.First(d => d.Direction == direction).Kind,
                    RefId: Text(reader, 0) ?? "",
                    DocId: null,
                    DocNo: batchNo.Length > 0 ? batchNo : chequeNo,
                    Date: ParseDate(Text(reader, 7) ?? Text(reader, 8)),
                    Party: Text(reader, 5) ?? Text(reader, 4) ?? "",
                    Total: Decimal(reader, 6),
                    Status: Text(reader, 9) ?? "",
                    Detail: $"{chequeNo} · {Text(reader, 3)}");
                candidates.Add((row, string.Join(" ",
                    row.DocNo, chequeNo, Text(reader, 3), Text(reader, 4), row.Party, Text(reader, 10))));
            }
        }

        var truncated = candidates.Count > ScanCapPerSource;
        if (truncated)
            candidates.RemoveRange(ScanCapPerSource, candidates.Count - ScanCapPerSource);
        AddMatches(candidates, query, rows);
        return truncated;
    }

    private async Task<bool> SearchAttachmentsAsync(
        DbConnection connection, string[] keys, IReadOnlySet<string> allowed,
        Request request, string query, List<Row> rows, CancellationToken cancellationToken)
    {
        // Attachments have no document status: a status filter
        // excludes them rather than pretending they match it.
        if (!string.IsNullOrWhiteSpace(request.Status))
            return false;
        if (!await TableExistsAsync(connection, "purchase_document_attachments", cancellationToken).ConfigureAwait(false) ||
            !await ColumnExistsAsync(connection, "purchase_document_attachments", "owner_kind", cancellationToken).ConfigureAwait(false))
            return false;

        var truncated = false;
        truncated |= await SearchAttachmentFamilyAsync(connection, keys, allowed,
            Kinds.AttachmentSales, "SALDOC", "sales_documents", SalesKinds, request, query, rows, cancellationToken)
            .ConfigureAwait(false);
        truncated |= await SearchAttachmentFamilyAsync(connection, keys, allowed,
            Kinds.AttachmentPurchase, "PURDOC", "purchase_documents", PurchaseKinds, request, query, rows, cancellationToken)
            .ConfigureAwait(false);
        return truncated;
    }

    private async Task<bool> SearchAttachmentFamilyAsync(
        DbConnection connection, string[] keys, IReadOnlySet<string> allowed,
        string attachKind, string ownerKind, string docs, string[] familyKinds,
        Request request, string query, List<Row> rows, CancellationToken cancellationToken)
    {
        // No leak through attachments: the attachment permission AND
        // the owner document kind's permission must both be held —
        // the owner kind filter is part of the query, so an
        // attachment on a document the user cannot view never loads.
        var ownerKinds = familyKinds.Where(allowed.Contains).ToArray();
        if (!allowed.Contains(attachKind) || ownerKinds.Length == 0 ||
            !await TableExistsAsync(connection, docs, cancellationToken).ConfigureAwait(false))
            return false;

        var deletedExpr = Pg ? "COALESCE(a.is_deleted, false) = false" : "COALESCE(a.is_deleted, 0) = 0";
        var candidates = new List<(Row Row, string Haystack)>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = $"""
                SELECT CAST(a.attachment_id AS TEXT), a.original_name, a.media_type,
                       a.uploaded_by, CAST(a.uploaded_at AS TEXT),
                       d.doc_id, d.doc_kind, d.doc_no, d.party_name, d.grand_total, d.status
                FROM purchase_document_attachments a
                JOIN {docs} d ON d.doc_id = a.document_id
                WHERE CAST(a.company_id AS TEXT) IN ({Placeholders(keys.Length, "k")})
                  AND d.company_id IN ({Placeholders(keys.Length, "k")})
                  AND a.owner_kind = @ownerKind
                  AND d.doc_kind IN ({Placeholders(ownerKinds.Length, "kind")})
                  AND COALESCE(d.is_deleted, 0) = 0
                  AND {deletedExpr}
                  AND (@from IS NULL OR CAST(a.uploaded_at AS TEXT) >= @from)
                  AND (@to IS NULL OR CAST(a.uploaded_at AS TEXT) <= @to)
                ORDER BY a.uploaded_at DESC
                LIMIT @scan
                """;
            BindKeys(command, keys);
            Add(command, "@ownerKind", ownerKind);
            BindKinds(command, ownerKinds);
            Add(command, "@from", (object?)Iso(request.From) ?? DBNull.Value);
            Add(command, "@to", (object?)(request.To is { } to
                ? to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + "T23:59:59"
                : null) ?? DBNull.Value);
            Add(command, "@scan", ScanCapPerSource + 1);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var ownerDocId = Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture);
                var row = new Row(
                    Kind: attachKind,
                    RefId: Text(reader, 0) ?? "",
                    DocId: ownerDocId,
                    DocNo: WesternDigits(Text(reader, 7) ?? ""),
                    Date: ParseDate(Text(reader, 4)),
                    Party: Text(reader, 8) ?? "",
                    Total: Decimal(reader, 9),
                    Status: Text(reader, 10) ?? "",
                    Detail: Text(reader, 1) ?? "",
                    OwnerKind: Text(reader, 6),
                    OwnerDocId: ownerDocId,
                    OwnerDocNo: WesternDigits(Text(reader, 7) ?? ""));
                candidates.Add((row, string.Join(" ",
                    row.Detail, Text(reader, 2), Text(reader, 3), row.DocNo, row.Party)));
            }
        }

        var truncated = candidates.Count > ScanCapPerSource;
        if (truncated)
            candidates.RemoveRange(ScanCapPerSource, candidates.Count - ScanCapPerSource);
        AddMatches(candidates, query, rows);
        return truncated;
    }

    // ------------------------------------------------------------ matching

    /// <summary>Arabic-tolerant normalization, mirroring
    /// LookupSearch.Normalize (diacritics/tatweel dropped, alef and
    /// ya variants folded, case folded, whitespace collapsed) plus
    /// Arabic-Indic digits folded to Western digits, so a query typed
    /// with Arabic-Indic digits matches a document numbered with the
    /// same Western digits and vice versa.</summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        var source = value.Trim().Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(source.Length);
        var pendingSpace = false;
        foreach (var ch in source)
        {
            var unicodeClass = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (unicodeClass is UnicodeCategory.NonSpacingMark
                or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark
                || ch == '\u0640')
                continue;
            var normalized = ch switch
            {
                '\u0622' or '\u0623' or '\u0625' or '\u0671' => '\u0627',
                '\u0649' => '\u064A',
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                _ => char.ToLowerInvariant(ch)
            };
            if (char.IsWhiteSpace(normalized))
            {
                pendingSpace = result.Length > 0;
                continue;
            }
            if (pendingSpace)
            {
                result.Append(' ');
                pendingSpace = false;
            }
            result.Append(normalized);
        }
        return result.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Western digits only in displayed numbers
    /// (program-wide rule): Arabic-Indic digits become 1234567890.</summary>
    public static string WesternDigits(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        var result = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            result.Append(ch switch
            {
                >= '\u0660' and <= '\u0669' => (char)('0' + (ch - '\u0660')),
                >= '\u06F0' and <= '\u06F9' => (char)('0' + (ch - '\u06F0')),
                _ => ch
            });
        }
        return result.ToString();
    }

    private static void AddMatches(List<(Row Row, string Haystack)> candidates, string query, List<Row> rows)
    {
        if (query.Length == 0)
        {
            rows.AddRange(candidates.Select(c => c.Row));
            return;
        }
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var (row, haystack) in candidates)
        {
            var normalized = Normalize(haystack);
            if (tokens.All(t => normalized.Contains(t, StringComparison.Ordinal)))
                rows.Add(row);
        }
    }

    // ------------------------------------------------------------ helpers

    private DbConnection CreateConnection()
        => Pg ? new NpgsqlConnection(_connectionString) : new SqliteConnection(_connectionString);

    private async Task<string?> ResolveCompanyCodeAsync(
        DbConnection connection, Guid companyId, CancellationToken cancellationToken)
    {
        if (!await TableExistsAsync(connection, "companies", cancellationToken).ConfigureAwait(false))
            return null;
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT company_code FROM companies WHERE CAST(company_id AS TEXT) = @id";
        Add(command, "@id", companyId.ToString("D"));
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private async Task<bool> TableExistsAsync(DbConnection connection, string table, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = Pg
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_name = @name"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = @name";
        Add(command, "@name", table);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture) > 0;
    }

    private async Task<bool> ColumnExistsAsync(
        DbConnection connection, string table, string column, CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        if (Pg)
        {
            command.CommandText =
                "SELECT COUNT(*) FROM information_schema.columns WHERE table_name = @table AND column_name = @column";
            Add(command, "@table", table);
            Add(command, "@column", column);
        }
        else
        {
            // Table name is from the fixed catalog above, never input.
            command.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = @column";
            Add(command, "@column", column);
        }
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt64(value, CultureInfo.InvariantCulture) > 0;
    }

    private static int? JournalStatusCode(string? status) => NullIfBlank(status) switch
    {
        null => null,
        "Draft" => 0,
        "Posted" => 1,
        "Reversed" => 2,
        // A commercial/cheque status (Closed, Lost, Cleared…) can
        // never match a journal entry.
        _ => -1
    };

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Iso(DateOnly? date)
        => date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateOnly? ParseDate(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length < 10)
            return null;
        return DateOnly.TryParseExact(value[..10], "yyyy-MM-dd",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }

    private static string Placeholders(int count, string prefix)
        => string.Join(", ", Enumerable.Range(0, count).Select(i => $"@{prefix}{i}"));

    private static void BindKeys(DbCommand command, string[] keys)
    {
        for (var i = 0; i < keys.Length; i++)
            Add(command, $"@k{i}", keys[i]);
    }

    private static void BindKinds(DbCommand command, string[] kinds)
    {
        for (var i = 0; i < kinds.Length; i++)
            Add(command, $"@kind{i}", kinds[i]);
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string? Text(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal)
            ? null
            : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal Decimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal)
            ? 0m
            : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);
}
