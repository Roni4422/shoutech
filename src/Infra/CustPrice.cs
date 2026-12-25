using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using ShouTech.Domain;

namespace ShouTech.Infrastructure;

/// <summary>
/// Customer price (Man 2026-12-24): NOT a manually entered unit
/// column and NOT a manually maintained master. When a customer
/// buys an item on a posted sales invoice / POS sale at an
/// effective unit price different from the item/unit sale price,
/// that price is recorded here (cust_price_hist, migration 200)
/// inside the posting transaction, and the latest such price is
/// mirrored into customer_prices so the existing price resolver
/// (level b) and the invoice "Customer price" option offer it on
/// the next sale to the same customer. Sales returns write a
/// compensating 'Return' entry and chain reversals a 'Reversal'
/// entry — history rows are never edited or deleted silently.
/// A line sold exactly at the sale price records nothing: the
/// sale price itself is the customer price then.
/// </summary>
public static class CustPriceHist
{
    public const string Table = "cust_price_hist";

    /// <summary>Records customer prices for a just-posted sales
    /// document (SAL / POS = sale, SRT = return). Reads the header
    /// and lines from the document tables inside the caller's
    /// transaction, so every posting path (native InvRepo, POS via
    /// InvRepo, commercial chain) records identically. No-op when
    /// the table is absent (pre-200 database) or the document has
    /// no customer.</summary>
    public static int RecordPostedSalesDoc(
        DbConnection connection, DbTransaction transaction, string provider,
        long docId, string actor)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, Table))
            return 0;

        string company, docKind, docNo, docDate;
        long? partyId;
        string? partyCode;
        using (var header = Cmd(connection, transaction, """
            SELECT company_id, doc_kind, doc_no, doc_date, party_id, party_code
            FROM sales_documents WHERE doc_id = @doc
            """))
        {
            Add(header, "@doc", docId);
            using var reader = header.ExecuteReader();
            if (!reader.Read())
                return 0;
            company = Text(reader, 0);
            docKind = Text(reader, 1).Trim().ToUpperInvariant();
            docNo = Text(reader, 2);
            docDate = Text(reader, 3);
            partyId = reader.IsDBNull(4) ? null : Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture);
            partyCode = reader.IsDBNull(5) ? null : Text(reader, 5);
        }
        if (docKind is not ("SAL" or "POS" or "SRT"))
            return 0;
        if (partyId is null && string.IsNullOrWhiteSpace(partyCode))
            return 0;
        var entryKind = docKind == "SRT" ? "Return" : "Sale";

        var lines = new List<(int LineNo, long ItemId, string ItemCode, string Unit,
            decimal Qty, decimal UnitPrice, decimal DiscountPct)>();
        using (var lineCmd = Cmd(connection, transaction, """
            SELECT line_no, item_id, item_code, unit, qty, unit_price, discount_pct
            FROM sales_document_lines WHERE doc_id = @doc ORDER BY line_no
            """))
        {
            Add(lineCmd, "@doc", docId);
            using var reader = lineCmd.ExecuteReader();
            while (reader.Read())
            {
                if (reader.IsDBNull(1))
                    continue;
                lines.Add((
                    Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    reader.IsDBNull(2) ? string.Empty : Text(reader, 2),
                    reader.IsDBNull(3) ? string.Empty : Text(reader, 3),
                    Dec(reader, 4), Dec(reader, 5), Dec(reader, 6)));
            }
        }

        var recorded = 0;
        var affected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in lines)
        {
            // Bonus/free lines and empty lines never set a price.
            if (line.Qty <= 0m || line.UnitPrice <= 0m)
                continue;
            var effective = Math.Round(
                line.UnitPrice * (1m - line.DiscountPct / 100m), 4,
                MidpointRounding.AwayFromZero);
            if (effective <= 0m)
                continue;
            var (itemCode, salePrice) = SalePriceOf(
                connection, transaction, provider, line.ItemId, line.Unit);
            if (string.IsNullOrWhiteSpace(itemCode))
                itemCode = line.ItemCode;
            // The model: record only a price DIFFERENT from the
            // item/unit sale price.
            if (salePrice > 0m && effective == salePrice)
                continue;
            if (Insert(connection, transaction, provider, company, partyId, partyCode,
                    line.ItemId, itemCode, line.Unit, effective, salePrice, line.Qty,
                    docKind, docId, docNo, docDate, line.LineNo, entryKind, actor))
            {
                recorded++;
                affected.Add(itemCode);
            }
        }
        foreach (var itemCode in affected)
            RefreshCustomerPrice(connection, transaction, provider, company, partyCode, itemCode, actor);
        return recorded;
    }

    /// <summary>Compensating entries for a chain reversal that
    /// cancels the original invoice without a return document:
    /// every 'Sale' entry of the original gains a mirrored
    /// 'Reversal' entry (same price/qty), then the mirrored
    /// customer price is refreshed from the remaining posted
    /// sales. Call AFTER the document status flip in the same
    /// transaction so the refresh no longer sees the original.</summary>
    public static int RecordReversal(
        DbConnection connection, DbTransaction transaction, string provider,
        long originalDocId, string actor)
    {
        if (!PartyLedger.TableExists(connection, transaction, provider, Table))
            return 0;
        var originals = new List<(string Company, long? PartyId, string? PartyCode,
            long ItemId, string ItemCode, string Unit, decimal Price, decimal SalePrice,
            decimal Qty, string DocKind, string DocNo, int LineNo)>();
        using (var cmd = Cmd(connection, transaction, $"""
            SELECT company_id, party_id, party_code, item_id, item_code, unit,
                   price, sale_price, qty, doc_kind, doc_no, line_no
            FROM {Table}
            WHERE doc_id = @doc AND entry_kind = 'Sale' AND {NotDeleted(provider)}
            ORDER BY line_no
            """))
        {
            Add(cmd, "@doc", originalDocId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                originals.Add((
                    Text(reader, 0),
                    reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    reader.IsDBNull(2) ? null : Text(reader, 2),
                    Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Text(reader, 4), Text(reader, 5), Dec(reader, 6), Dec(reader, 7),
                    Dec(reader, 8), Text(reader, 9), Text(reader, 10),
                    Convert.ToInt32(reader.GetValue(11), CultureInfo.InvariantCulture)));
        }
        var today = AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var recorded = 0;
        foreach (var o in originals)
        {
            if (Insert(connection, transaction, provider, o.Company, o.PartyId, o.PartyCode,
                    o.ItemId, o.ItemCode, o.Unit, o.Price, o.SalePrice, o.Qty,
                    o.DocKind, originalDocId, o.DocNo + "-REV", today, o.LineNo,
                    "Reversal", actor))
                recorded++;
            RefreshCustomerPrice(connection, transaction, provider,
                o.Company, o.PartyCode, o.ItemCode, actor);
        }
        return recorded;
    }

    /// <summary>The item/unit sale price a line is compared with:
    /// the selected unit's PriceSale in units_json, else the first
    /// unit's, else the card sale column (price_list).</summary>
    private static (string ItemCode, decimal SalePrice) SalePriceOf(
        DbConnection connection, DbTransaction transaction, string provider,
        long itemId, string unit)
    {
        using var cmd = Cmd(connection, transaction, $"""
            SELECT code, price_list, units_json
            FROM items WHERE item_id = @item AND {NotDeleted(provider)} LIMIT 1
            """);
        Add(cmd, "@item", itemId);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            return (string.Empty, 0m);
        var code = Text(reader, 0);
        var card = Dec(reader, 1);
        var unitsJson = reader.IsDBNull(2) ? null : Text(reader, 2);
        reader.Close();
        if (!string.IsNullOrWhiteSpace(unitsJson))
        {
            try
            {
                using var doc = JsonDocument.Parse(unitsJson);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    decimal? first = null;
                    foreach (var row in doc.RootElement.EnumerateArray())
                    {
                        if (row.ValueKind != JsonValueKind.Object)
                            continue;
                        var name = row.TryGetProperty("UnitName", out var n)
                            && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
                        decimal? price = null;
                        if (row.TryGetProperty("PriceSale", out var p))
                        {
                            if (p.ValueKind == JsonValueKind.Number && p.TryGetDecimal(out var v))
                                price = v;
                            else if (p.ValueKind == JsonValueKind.String
                                && decimal.TryParse(p.GetString(), NumberStyles.Any,
                                    CultureInfo.InvariantCulture, out var sv))
                                price = sv;
                        }
                        if (price is > 0m)
                        {
                            first ??= price;
                            if (!string.IsNullOrWhiteSpace(unit)
                                && string.Equals(name.Trim(), unit.Trim(),
                                    StringComparison.OrdinalIgnoreCase))
                                return (code, price.Value);
                        }
                    }
                    if (string.IsNullOrWhiteSpace(unit) && first is > 0m)
                        return (code, first.Value);
                }
            }
            catch (JsonException)
            {
                // A malformed units payload must not block posting;
                // the card sale price below still applies.
            }
        }
        return (code, card);
    }

    private static bool Insert(
        DbConnection connection, DbTransaction transaction, string provider,
        string company, long? partyId, string? partyCode, long itemId, string itemCode,
        string unit, decimal price, decimal salePrice, decimal qty, string docKind,
        long docId, string docNo, string docDate, int lineNo, string entryKind, string actor)
    {
        // Idempotent per document line + entry kind (re-post guards
        // already refuse a second post; this keeps a retry safe).
        using (var exists = Cmd(connection, transaction, $"""
            SELECT COUNT(*) FROM {Table}
            WHERE doc_id = @doc AND line_no = @line AND entry_kind = @kind
            """))
        {
            Add(exists, "@doc", docId);
            Add(exists, "@line", lineNo);
            Add(exists, "@kind", entryKind);
            if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                return false;
        }
        using var cmd = Cmd(connection, transaction, $"""
            INSERT INTO {Table}
                (id, company_id, party_id, party_code, item_id, item_code, unit,
                 price, sale_price, qty, doc_kind, doc_id, doc_no, doc_date,
                 line_no, entry_kind, created_by, is_deleted)
            VALUES (@id, @co, @party, @pcode, @item, @icode, @unit,
                 @price, @sale, @qty, @dkind, @doc, @dno, @ddate,
                 @line, @kind, @actor, {BoolFalse(provider)})
            """);
        Add(cmd, "@id", Guid.NewGuid().ToString("D"));
        Add(cmd, "@co", company);
        Add(cmd, "@party", (object?)partyId ?? DBNull.Value);
        Add(cmd, "@pcode", (object?)NullIfBlank(partyCode) ?? DBNull.Value);
        Add(cmd, "@item", itemId);
        Add(cmd, "@icode", itemCode);
        Add(cmd, "@unit", unit ?? string.Empty);
        Add(cmd, "@price", price);
        Add(cmd, "@sale", salePrice);
        Add(cmd, "@qty", qty);
        Add(cmd, "@dkind", docKind);
        Add(cmd, "@doc", docId);
        Add(cmd, "@dno", docNo);
        Add(cmd, "@ddate", docDate);
        Add(cmd, "@line", lineNo);
        Add(cmd, "@kind", entryKind);
        Add(cmd, "@actor", actor ?? string.Empty);
        cmd.ExecuteNonQuery();
        return true;
    }

    /// <summary>Mirrors the latest recorded customer price into
    /// customer_prices (the resolver's level b). When no posted
    /// sale entry remains (e.g. the only sale was reversed), the
    /// mirror is deactivated instead of silently keeping a price
    /// nobody paid any more. History rows themselves stay.</summary>
    private static void RefreshCustomerPrice(
        DbConnection connection, DbTransaction transaction, string provider,
        string company, string? partyCode, string itemCode, string actor)
    {
        if (string.IsNullOrWhiteSpace(partyCode) || string.IsNullOrWhiteSpace(itemCode)
            || !PartyLedger.TableExists(connection, transaction, provider, "customer_prices"))
            return;
        var keys = SalesPriceResolver.CompanyKeys(connection, transaction, provider, company);
        if (keys.Count == 0)
            keys.Add(company);
        var inList = string.Join(", ", keys.Select((_, i) => $"@co{i}"));

        decimal? latest = null;
        using (var cmd = Cmd(connection, transaction, $"""
            SELECT h.price FROM {Table} h
            JOIN sales_documents d ON d.doc_id = h.doc_id
            WHERE h.company_id IN ({inList}) AND h.party_code = @party
              AND h.item_code = @item AND h.entry_kind = 'Sale'
              AND {NotDeleted(provider, "h.")} AND d.status = 'Posted'
            ORDER BY h.doc_date DESC, h.created_at DESC LIMIT 1
            """))
        {
            for (var i = 0; i < keys.Count; i++) Add(cmd, $"@co{i}", keys[i]);
            Add(cmd, "@party", partyCode.Trim());
            Add(cmd, "@item", itemCode.Trim());
            var value = cmd.ExecuteScalar();
            if (value is not null and not DBNull)
                latest = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }

        string? existingId = null;
        using (var cmd = Cmd(connection, transaction, $"""
            SELECT id FROM customer_prices
            WHERE company_id IN ({inList}) AND party_code = @party
              AND item_code = @item AND {NotDeleted(provider)} LIMIT 1
            """))
        {
            for (var i = 0; i < keys.Count; i++) Add(cmd, $"@co{i}", keys[i]);
            Add(cmd, "@party", partyCode.Trim());
            Add(cmd, "@item", itemCode.Trim());
            var value = cmd.ExecuteScalar();
            if (value is not null and not DBNull)
                existingId = Convert.ToString(value, CultureInfo.InvariantCulture);
        }

        if (latest is > 0m)
        {
            if (existingId is not null)
            {
                using var cmd = Cmd(connection, transaction, $"""
                    UPDATE customer_prices
                    SET price = @price, is_active = {BoolTrue(provider)},
                        updated_by = @actor, updated_at = {Now(provider)}
                    WHERE id = @id
                    """);
                Add(cmd, "@price", latest.Value);
                Add(cmd, "@actor", actor ?? string.Empty);
                Add(cmd, "@id", existingId);
                cmd.ExecuteNonQuery();
            }
            else
            {
                using var cmd = Cmd(connection, transaction, $"""
                    INSERT INTO customer_prices
                        (id, company_id, party_code, item_code, price,
                         is_active, is_deleted, created_by, updated_by, updated_at)
                    VALUES (@id, @co, @party, @item, @price,
                         {BoolTrue(provider)}, {BoolFalse(provider)}, @actor, @actor, {Now(provider)})
                    """);
                Add(cmd, "@id", Guid.NewGuid().ToString("D"));
                Add(cmd, "@co", keys[0]);
                Add(cmd, "@party", partyCode.Trim());
                Add(cmd, "@item", itemCode.Trim());
                Add(cmd, "@price", latest.Value);
                Add(cmd, "@actor", actor ?? string.Empty);
                cmd.ExecuteNonQuery();
            }
        }
        else if (existingId is not null)
        {
            using var cmd = Cmd(connection, transaction, $"""
                UPDATE customer_prices
                SET is_active = {BoolFalse(provider)},
                    updated_by = @actor, updated_at = {Now(provider)}
                WHERE id = @id
                """);
            Add(cmd, "@actor", actor ?? string.Empty);
            Add(cmd, "@id", existingId);
            cmd.ExecuteNonQuery();
        }
    }

    private static DbCommand Cmd(DbConnection connection, DbTransaction transaction, string sql)
    {
        var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = sql;
        return cmd;
    }

    private static void Add(DbCommand cmd, string name, object value)
    {
        var parameter = cmd.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        cmd.Parameters.Add(parameter);
    }

    private static string Text(DbDataReader reader, int i)
        => reader.IsDBNull(i) ? string.Empty
            : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture) ?? string.Empty;

    private static decimal Dec(DbDataReader reader, int i)
        => reader.IsDBNull(i) ? 0m
            : Convert.ToDecimal(reader.GetValue(i), CultureInfo.InvariantCulture);

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static bool IsPg(string provider) => PartyLedger.IsPostgres(provider);
    private static string NotDeleted(string provider, string prefix = "")
        => IsPg(provider) ? $"{prefix}is_deleted = FALSE" : $"{prefix}is_deleted = 0";
    private static string BoolTrue(string provider) => IsPg(provider) ? "TRUE" : "1";
    private static string BoolFalse(string provider) => IsPg(provider) ? "FALSE" : "0";
    private static string Now(string provider) => IsPg(provider) ? "NOW()" : "datetime('now')";
}
