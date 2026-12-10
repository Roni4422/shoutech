using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Infrastructure;

namespace ShouTech.App.Services;

/// <summary>One line of a persisted POS cart draft (migration 159):
/// exactly the fields the till cart carries, so a restored cart is
/// the same sale the cashier left, not a repriced approximation.</summary>
public sealed record PosCartDraftLine(
    long? MaterialId, string MaterialCode, string Description, string Unit,
    decimal Qty, decimal UnitPrice, decimal DiscountPct,
    decimal TaxRate, string TaxCode, string TaxCalculationMode);

/// <summary>The till's unfinished sale (migration 159): customer,
/// bill discount, selected payment method, lines, and the checkout
/// attempt's idempotency key — the key is what makes completing a
/// restored cart after a crash resolve to the original document
/// instead of a second sale.</summary>
public sealed record PosCartDraft(
    string IdempotencyKey, long? PartyId, string PartyCode, string PartyName,
    string CurrencyCode, decimal BillDiscount, string? PaymentMethodCode,
    IReadOnlyList<PosCartDraftLine> Lines);

/// <summary>
/// Persistence for the live POS cart (migration 159,
/// pos_cart_drafts + pos_cart_draft_lines). One draft per
/// company/terminal/cashier, overwritten in one transaction as the
/// cart changes and deleted when the sale posts, is held, or is
/// cleared — so reopening the till (after a crash, power cut, or
/// plain close) restores the sale in progress. Distinct from held
/// bills (pos_held_bills): a hold is a deliberate park the cashier
/// recalls by number; the cart draft is crash recovery and is never
/// listed. On a pre-159 database the store is a no-op (Load returns
/// null): the shipped migration is what turns recovery on.
/// </summary>
public static class PosCartDraftStore
{
    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;
    private static bool Pg => DatabaseRuntime.IsPostgreSql();
    private static string NotDeleted => Pg ? "is_deleted = FALSE" : "is_deleted = 0";
    private static string Now => Pg ? "now()" : "datetime('now')";

    /// <summary>Persists the cart as this till+cashier's one draft,
    /// replacing any previous draft atomically. An empty cart is a
    /// clear, not a draft.</summary>
    public static void Save(string terminalCode, string cashier, PosCartDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (string.IsNullOrWhiteSpace(draft.IdempotencyKey))
            throw new ArgumentException("A cart draft needs its checkout idempotency key.", nameof(draft));
        if (draft.Lines.Count == 0)
        {
            Clear(terminalCode, cashier);
            return;
        }
        using var connection = Open();
        if (!TableReady(connection)) return;
        using var tx = connection.BeginTransaction();
        var draftId = FindDraftId(connection, tx, terminalCode, cashier);
        if (draftId is null)
        {
            draftId = Guid.NewGuid().ToString("D");
            using var insert = Cmd(connection, tx, $"""
                INSERT INTO pos_cart_drafts
                    (id, company_id, terminal_code, cashier, idempotency_key,
                     party_id, party_code, party_name, currency_code,
                     bill_discount, payment_method_code, created_by, updated_by, updated_at)
                VALUES ($id, $company, $terminal, $cashier, $key,
                        $party, $pcode, $pname, $currency,
                        $discount, $method, $cashier, $cashier, {Now});
                """);
            BindHeader(insert, draftId, terminalCode, cashier, draft);
            insert.ExecuteNonQuery();
        }
        else
        {
            using var update = Cmd(connection, tx, $"""
                UPDATE pos_cart_drafts SET
                    idempotency_key=$key, party_id=$party, party_code=$pcode,
                    party_name=$pname, currency_code=$currency,
                    bill_discount=$discount, payment_method_code=$method,
                    updated_by=$cashier, updated_at={Now}
                WHERE id=$id;
                """);
            BindHeader(update, draftId, terminalCode, cashier, draft);
            update.ExecuteNonQuery();
            using var deleteLines = Cmd(connection, tx,
                "DELETE FROM pos_cart_draft_lines WHERE draft_id=$id;");
            Add(deleteLines, "$id", draftId);
            deleteLines.ExecuteNonQuery();
        }
        for (var i = 0; i < draft.Lines.Count; i++)
        {
            var line = draft.Lines[i];
            using var insertLine = Cmd(connection, tx, """
                INSERT INTO pos_cart_draft_lines
                    (id, draft_id, line_no, material_id, material_code, description,
                     unit, qty, unit_price, discount_pct, tax_rate, tax_code,
                     tax_calculation_mode)
                VALUES ($id, $draft, $no, $material, $code, $description,
                        $unit, $qty, $price, $discount, $taxrate, $taxcode, $taxmode);
                """);
            Add(insertLine, "$id", Guid.NewGuid().ToString("D"));
            Add(insertLine, "$draft", draftId);
            Add(insertLine, "$no", i + 1);
            Add(insertLine, "$material", line.MaterialId);
            Add(insertLine, "$code", line.MaterialCode);
            Add(insertLine, "$description", line.Description);
            Add(insertLine, "$unit", line.Unit);
            Add(insertLine, "$qty", line.Qty);
            Add(insertLine, "$price", line.UnitPrice);
            Add(insertLine, "$discount", line.DiscountPct);
            Add(insertLine, "$taxrate", line.TaxRate);
            Add(insertLine, "$taxcode", line.TaxCode);
            Add(insertLine, "$taxmode", line.TaxCalculationMode);
            insertLine.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>The saved cart for this till+cashier, or null when
    /// there is none (or the database predates migration 159).</summary>
    public static PosCartDraft? Load(string terminalCode, string cashier)
    {
        using var connection = Open();
        if (!TableReady(connection)) return null;
        string id, key, partyCode, partyName, currency;
        long? partyId;
        decimal billDiscount;
        string? method;
        using (var cmd = Cmd(connection, null, $"""
            SELECT id, idempotency_key, party_id, party_code, party_name,
                   currency_code, bill_discount, payment_method_code
            FROM pos_cart_drafts
            WHERE company_id=$company AND terminal_code=$terminal
              AND cashier=$cashier AND {NotDeleted};
            """))
        {
            Add(cmd, "$company", Company);
            Add(cmd, "$terminal", terminalCode ?? string.Empty);
            Add(cmd, "$cashier", cashier ?? string.Empty);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            id = Text(reader, 0);
            key = Text(reader, 1);
            partyId = reader.IsDBNull(2) ? null : Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture);
            partyCode = Text(reader, 3);
            partyName = Text(reader, 4);
            currency = Text(reader, 5);
            billDiscount = Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture);
            method = reader.IsDBNull(7) ? null : Text(reader, 7);
        }
        var lines = new List<PosCartDraftLine>();
        using (var cmd = Cmd(connection, null, """
            SELECT material_id, material_code, description, unit, qty,
                   unit_price, discount_pct, tax_rate, tax_code, tax_calculation_mode
            FROM pos_cart_draft_lines WHERE draft_id=$id ORDER BY line_no;
            """))
        {
            Add(cmd, "$id", id);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                lines.Add(new PosCartDraftLine(
                    reader.IsDBNull(0) ? null : Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Text(reader, 1), Text(reader, 2), Text(reader, 3),
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                    Text(reader, 8),
                    Text(reader, 9) is { Length: > 0 } mode ? mode : "Exclusive"));
        }
        return lines.Count == 0
            ? null
            : new PosCartDraft(key, partyId, partyCode, partyName, currency, billDiscount, method, lines);
    }

    /// <summary>Deletes this till+cashier's draft (sale posted, held,
    /// or cleared). Hard delete: a recovery draft has no audit life
    /// of its own — the posted/held document is the record.</summary>
    public static void Clear(string terminalCode, string cashier)
    {
        using var connection = Open();
        if (!TableReady(connection)) return;
        using var tx = connection.BeginTransaction();
        var draftId = FindDraftId(connection, tx, terminalCode, cashier);
        if (draftId is not null)
        {
            using var deleteLines = Cmd(connection, tx,
                "DELETE FROM pos_cart_draft_lines WHERE draft_id=$id;");
            Add(deleteLines, "$id", draftId);
            deleteLines.ExecuteNonQuery();
            using var delete = Cmd(connection, tx,
                "DELETE FROM pos_cart_drafts WHERE id=$id;");
            Add(delete, "$id", draftId);
            delete.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static string? FindDraftId(DbConnection connection, DbTransaction tx, string terminalCode, string cashier)
    {
        using var cmd = Cmd(connection, tx, $"""
            SELECT id FROM pos_cart_drafts
            WHERE company_id=$company AND terminal_code=$terminal
              AND cashier=$cashier AND {NotDeleted};
            """);
        Add(cmd, "$company", Company);
        Add(cmd, "$terminal", terminalCode ?? string.Empty);
        Add(cmd, "$cashier", cashier ?? string.Empty);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static void BindHeader(DbCommand cmd, string draftId, string terminalCode, string cashier, PosCartDraft draft)
    {
        Add(cmd, "$id", draftId);
        Add(cmd, "$company", Company);
        Add(cmd, "$terminal", terminalCode ?? string.Empty);
        Add(cmd, "$cashier", cashier ?? string.Empty);
        Add(cmd, "$key", draft.IdempotencyKey.Trim());
        Add(cmd, "$party", draft.PartyId);
        Add(cmd, "$pcode", draft.PartyCode);
        Add(cmd, "$pname", draft.PartyName);
        Add(cmd, "$currency", string.IsNullOrWhiteSpace(draft.CurrencyCode) ? "SAR" : draft.CurrencyCode);
        Add(cmd, "$discount", draft.BillDiscount);
        Add(cmd, "$method", draft.PaymentMethodCode);
    }

    private static bool TableReady(DbConnection connection)
        => PartyLedger.ColumnExists(connection, null, Pg ? "PostgreSQL" : "SQLite",
            "pos_cart_drafts", "idempotency_key");

    private static DbConnection Open()
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        DbConnection connection = Pg
            ? new NpgsqlConnection(cs)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(cs));
        connection.Open();
        return connection;
    }

    private static DbCommand Cmd(DbConnection connection, DbTransaction? tx, string sql)
    {
        var cmd = connection.CreateCommand();
        if (tx is not null) cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }

    private static string Text(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal)
            ? string.Empty
            : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture) ?? string.Empty;
}
