#nullable enable

using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using Microsoft.Data.Sqlite;
using Npgsql;

using ShouTech.Domain;
namespace ShouTech.App.Services;

/// <summary>
/// POS terminal definitions (pos_terminals, migrations 036 + 119)
/// — the data layer of the dedicated terminal definition window
/// (PosTermWin). A terminal binds a warehouse, the cash and
/// card/bank GL accounts, the drawer and receipt printer, the
/// walk-in default customer, the price level the till sells
/// from, and the users permitted to open sessions on it.
/// Company scoping follows the POS tables' convention: the
/// company CODE (as PosRepository reads them).
/// </summary>
public static class PosTermRepo
{
    public sealed record PosTermRec(
        string Id,
        string Code,
        string NameEn,
        string NameAr,
        string? WarehouseCode,
        string? CashAccountCode,
        string? BankAccountCode,
        string? DrawerName,
        string? PrinterName,
        string? DefaultCustomerCode,
        string? PriceLevel,
        string? PermittedUsers,
        bool IsActive,
        string? SalesDocKind = null,
        string? ClosingAccountCode = null,
        string? CurrencyCode = null,
        string? CustomerGroupCode = null,
        string? SaleDesignName = null,
        string? ReturnDesignName = null,
        string? GiftDesignName = null,
        bool HasEntryPassword = false,
        string? ReturnDocKind = null,
        string? ExchangeDocKind = null,
        bool ProtectionEnabled = true,
        int ProtectionAutoLockMinutes = 0,
        int ReceiptWidthMm = 80,
        bool AutoPrintReceipt = true,
        bool DirectPrint = true,
        bool OpenDrawerOnCash = true,
        string? BarcodePrinterName = null,
        bool CustomerDisplayEnabled = false,
        string? CustomerDisplayText = null);

    public static List<PosTermRec> LoadAll()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, code, name_en, COALESCE(name_ar, ''), warehouse_code,
                   cash_account_code, bank_account_code, drawer_name, printer_name,
                   default_customer_code, price_level, permitted_users,
                   COALESCE(is_active, TRUE),
                   sales_doc_kind, closing_account_code, currency_code,
                   customer_group_code, sale_design_name, return_design_name, gift_design_name,
                   CASE WHEN entry_password_hash IS NOT NULL AND entry_password_hash <> '' THEN 1 ELSE 0 END,
                   return_doc_kind, exchange_doc_kind,
                   protection_enabled, protection_auto_lock_minutes,
                   receipt_width_mm, auto_print_receipt, direct_print,
                   open_drawer_on_cash, barcode_printer_name,
                   customer_display_enabled, customer_display_text
            FROM pos_terminals
            WHERE company_id = @company
              AND COALESCE(is_deleted, FALSE) = FALSE
            ORDER BY code;
            """;
        Add(command, "@company", company);

        var result = new List<PosTermRec>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(Read(reader));
        return result;
    }

    public static PosTermRec? FindByCode(string code)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT id, code, name_en, COALESCE(name_ar, ''), warehouse_code,
                   cash_account_code, bank_account_code, drawer_name, printer_name,
                   default_customer_code, price_level, permitted_users,
                   COALESCE(is_active, TRUE),
                   sales_doc_kind, closing_account_code, currency_code,
                   customer_group_code, sale_design_name, return_design_name, gift_design_name,
                   CASE WHEN entry_password_hash IS NOT NULL AND entry_password_hash <> '' THEN 1 ELSE 0 END,
                   return_doc_kind, exchange_doc_kind,
                   protection_enabled, protection_auto_lock_minutes,
                   receipt_width_mm, auto_print_receipt, direct_print,
                   open_drawer_on_cash, barcode_printer_name,
                   customer_display_enabled, customer_display_text
            FROM pos_terminals
            WHERE company_id = @company
              AND code = @code
              AND COALESCE(is_deleted, FALSE) = FALSE
            LIMIT 1;
            """;
        Add(command, "@company", company);
        Add(command, "@code", code.Trim());
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    /// <summary>Insert (Id empty) or update a terminal definition.
    /// Returns the row id. Codes are unique per company among
    /// non-deleted rows (ux_pos_terminals_company_code).</summary>
    public static string Save(PosTermRec value, string user)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        if (string.IsNullOrWhiteSpace(value.Id))
        {
            var id = Guid.NewGuid().ToString("D");
            command.CommandText = """
                INSERT INTO pos_terminals
                    (id, company_id, code, name_en, name_ar, warehouse_code,
                     cash_account_code, bank_account_code, drawer_name, printer_name,
                     default_customer_code, price_level, permitted_users,
                     sales_doc_kind, closing_account_code, currency_code,
                     customer_group_code, sale_design_name, return_design_name, gift_design_name,
                     return_doc_kind, exchange_doc_kind, protection_enabled, protection_auto_lock_minutes,
                     receipt_width_mm, auto_print_receipt, direct_print, open_drawer_on_cash,
                     barcode_printer_name, customer_display_enabled, customer_display_text,
                     is_active, is_deleted, created_by, created_at, updated_by, updated_at)
                VALUES
                    (@id, @company, @code, @nameEn, @nameAr, @warehouse,
                     @cashAccount, @bankAccount, @drawer, @printer,
                     @customer, @priceLevel, @users,
                     @salesKind, @closingAccount, @currency,
                     @custGroup, @saleDesign, @returnDesign, @giftDesign,
                     @returnKind, @exchangeKind, @protection, @autoLock,
                     @receiptWidth, @autoPrint, @directPrint, @drawerOnCash,
                     @barcodePrinter, @custDisplay, @custDisplayText,
                     @active, FALSE, @user, CURRENT_TIMESTAMP, @user, CURRENT_TIMESTAMP);
                """;
            Add(command, "@id", id);
            Bind(command, value, company, user);
            command.ExecuteNonQuery();
            return id;
        }

        command.CommandText = """
            UPDATE pos_terminals SET
                code = @code, name_en = @nameEn, name_ar = @nameAr, warehouse_code = @warehouse,
                cash_account_code = @cashAccount, bank_account_code = @bankAccount,
                drawer_name = @drawer, printer_name = @printer,
                default_customer_code = @customer, price_level = @priceLevel,
                permitted_users = @users, is_active = @active,
                sales_doc_kind = @salesKind,
                closing_account_code = @closingAccount, currency_code = @currency,
                customer_group_code = @custGroup, sale_design_name = @saleDesign,
                return_design_name = @returnDesign, gift_design_name = @giftDesign,
                return_doc_kind = @returnKind, exchange_doc_kind = @exchangeKind,
                protection_enabled = @protection,
                protection_auto_lock_minutes = @autoLock,
                receipt_width_mm = @receiptWidth, auto_print_receipt = @autoPrint,
                direct_print = @directPrint, open_drawer_on_cash = @drawerOnCash,
                barcode_printer_name = @barcodePrinter,
                customer_display_enabled = @custDisplay,
                customer_display_text = @custDisplayText,
                updated_by = @user, updated_at = CURRENT_TIMESTAMP
            WHERE company_id = @company AND id = @id AND COALESCE(is_deleted, FALSE) = FALSE;
            """;
        Add(command, "@id", value.Id);
        Bind(command, value, company, user);
        command.ExecuteNonQuery();
        return value.Id;
    }

    /// <summary>Sets the terminal's direct-entry password (Man,
    /// 2026-12-09). The password is defined here, in Tools/POS
    /// Options terminal definition, and must differ from every
    /// user's application password (every active user, not only
    /// the permitted ones — password-only login must never be
    /// ambiguous between a till and a person) and from every other
    /// terminal's entry password, so login can identify exactly one
    /// defined POS. Only the PBKDF2 hash/salt persist.</summary>
    public static void ValidateEntryPassword(string id, string password, string? permittedUsers)
    {
        var policyErrors = PwdPolicy.ValidateConfigured(password);
        if (policyErrors.Count > 0)
            throw new AppError(ErrorCodes.PosEntryPasswordInvalid, string.Join(" ", policyErrors));
        var company = RequireCompany();
        using var connection = OpenConnection();

        using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT code, entry_password_hash, entry_password_salt
                FROM pos_terminals
                WHERE company_id = @company AND id <> @id
                  AND COALESCE(is_deleted, FALSE) = FALSE
                  AND entry_password_hash IS NOT NULL AND entry_password_hash <> '';
                """;
            Add(command, "@company", company);
            Add(command, "@id", id);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (PwdHash.Verify(password, reader.GetString(1), reader.IsDBNull(2) ? string.Empty : reader.GetString(2)))
                    throw new AppError(ErrorCodes.PosEntryPasswordInvalid,
                        "This entry password is already used by another POS terminal.", reader.GetString(0));
            }
        }

        _ = permittedUsers; // kept for call-site compatibility; see summary
        using (var command = connection.CreateCommand())
        {
            command.CommandText = DatabaseRuntime.IsPostgreSql()
                ? """
                  SELECT u.username, u.password_hash, u.password_salt
                  FROM public.users u
                  INNER JOIN public.companies c ON c.company_id = u.company_id
                  WHERE c.company_code = @company
                    AND u.is_active = TRUE AND u.is_deleted = FALSE;
                  """
                : """
                  SELECT u.username, u.password_hash, u.password_salt
                  FROM users u
                  INNER JOIN companies c ON c.company_id = u.company_id
                  WHERE c.company_code = @company
                    AND u.is_active = 1 AND u.is_deleted = 0;
                  """;
            Add(command, "@company", company);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var username = reader.GetString(0);
                if (PwdHash.Verify(password,
                        reader.IsDBNull(1) ? string.Empty : reader.GetString(1),
                        reader.IsDBNull(2) ? string.Empty : reader.GetString(2)))
                    throw new AppError(ErrorCodes.PosEntryPasswordInvalid,
                        "The POS entry password must be different from the application password.", username);
            }
        }

    }

    public static void SetEntryPassword(string id, string password, string? permittedUsers, string user)
    {
        ValidateEntryPassword(id, password, permittedUsers);
        var company = RequireCompany();
        using var connection = OpenConnection();
        var created = PwdHash.Create(password);
        using var update = connection.CreateCommand();
        update.CommandText = """
            UPDATE pos_terminals
            SET entry_password_hash = @hash, entry_password_salt = @salt,
                updated_by = @user, updated_at = CURRENT_TIMESTAMP
            WHERE company_id = @company AND id = @id AND COALESCE(is_deleted, FALSE) = FALSE;
            """;
        Add(update, "@hash", created.Hash);
        Add(update, "@salt", created.Salt);
        Add(update, "@user", user);
        Add(update, "@company", company);
        Add(update, "@id", id);
        if (update.ExecuteNonQuery() != 1)
            throw new AppError(ErrorCodes.PosEntryPasswordInvalid, "The POS terminal was not found.");
        SecurityAuditLog.Write(company, null, user, SecurityAuditLog.PosEntryPasswordSet,
            "POS direct-entry password set for a defined terminal.");
    }

    public static void ClearEntryPassword(string id, string user)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE pos_terminals
            SET entry_password_hash = NULL, entry_password_salt = NULL,
                updated_by = @user, updated_at = CURRENT_TIMESTAMP
            WHERE company_id = @company AND id = @id AND COALESCE(is_deleted, FALSE) = FALSE;
            """;
        Add(command, "@user", user);
        Add(command, "@company", company);
        Add(command, "@id", id);
        command.ExecuteNonQuery();
        SecurityAuditLog.Write(company, null, user, SecurityAuditLog.PosEntryPasswordCleared,
            "POS direct-entry password cleared for a defined terminal.");
    }

    /// <summary>Returns the one active defined terminal whose entry
    /// password matches and whose permitted-users list admits the
    /// named user; null otherwise (including ambiguous legacy data).</summary>
    public static string? FindEntryTerminalCode(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)) return null;
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT code, permitted_users, entry_password_hash, entry_password_salt
            FROM pos_terminals
            WHERE company_id = @company
              AND COALESCE(is_deleted, FALSE) = FALSE
              AND COALESCE(is_active, TRUE) = TRUE
              AND entry_password_hash IS NOT NULL AND entry_password_hash <> ''
            ORDER BY code;
            """;
        Add(command, "@company", company);
        string? match = null;
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var permitted = ParseUsers(reader.IsDBNull(1) ? null : reader.GetString(1));
            if (permitted.Count > 0 && !permitted.Contains(username.Trim())) continue;
            if (!PwdHash.Verify(password, reader.GetString(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3))) continue;
            if (match is not null) return null;
            match = reader.GetString(0);
        }
        return match;
    }

    /// <summary>Password-only direct entry (hide-username login):
    /// the entry password alone identifies the till, and the
    /// cashier is the terminal's ONE permitted user. Zero or
    /// several permitted users, or several matching terminals
    /// (legacy data), refuse — the cashier then signs in with a
    /// username. Pure decision core: ResolveUniqueEntry.</summary>
    public static (string TerminalCode, string Username)? FindEntryByPasswordOnly(string password)
    {
        if (string.IsNullOrEmpty(password)) return null;
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT code, permitted_users, entry_password_hash, entry_password_salt
            FROM pos_terminals
            WHERE company_id = @company
              AND COALESCE(is_deleted, FALSE) = FALSE
              AND COALESCE(is_active, TRUE) = TRUE
              AND entry_password_hash IS NOT NULL AND entry_password_hash <> ''
            ORDER BY code;
            """;
        Add(command, "@company", company);
        var matches = new List<(string Code, string? PermittedUsers)>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (!PwdHash.Verify(password, reader.GetString(2),
                    reader.IsDBNull(3) ? string.Empty : reader.GetString(3))) continue;
            matches.Add((reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1)));
        }
        return ResolveUniqueEntry(matches);
    }

    public static (string TerminalCode, string Username)? ResolveUniqueEntry(
        IReadOnlyList<(string Code, string? PermittedUsers)> matches)
    {
        if (matches.Count != 1) return null;
        var permitted = ParseUsers(matches[0].PermittedUsers);
        return permitted.Count == 1
            ? (matches[0].Code, permitted.Single())
            : null;
    }

    /// <summary>True when the candidate application password equals
    /// some active terminal's entry password. Changing a user
    /// password onto a till password would silently turn that
    /// user's sign-in into POS-only entry, so the change-password
    /// path refuses it (the mirror of ValidateEntryPassword).</summary>
    public static bool EntryPasswordMatchesAnyTerminal(string password)
    {
        if (string.IsNullOrEmpty(password)) return false;
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT entry_password_hash, entry_password_salt
            FROM pos_terminals
            WHERE company_id = @company
              AND COALESCE(is_deleted, FALSE) = FALSE
              AND COALESCE(is_active, TRUE) = TRUE
              AND entry_password_hash IS NOT NULL AND entry_password_hash <> '';
            """;
        Add(command, "@company", company);
        using var reader = command.ExecuteReader();
        while (reader.Read())
            if (PwdHash.Verify(password, reader.GetString(0),
                    reader.IsDBNull(1) ? string.Empty : reader.GetString(1)))
                return true;
        return false;
    }

    private static HashSet<string> ParseUsers(string? users)
        => new((users ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);

    public static void SoftDelete(string id, string user)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE pos_terminals SET is_deleted = TRUE, updated_by = @user, updated_at = CURRENT_TIMESTAMP
            WHERE company_id = @company AND id = @id AND COALESCE(is_deleted, FALSE) = FALSE;
            """;
        Add(command, "@company", company);
        Add(command, "@id", id);
        Add(command, "@user", user);
        command.ExecuteNonQuery();
    }

    /// <summary>Distinct price levels defined on items — the
    /// terminal's price-level choices.</summary>
    public static List<string> LoadPriceLevels()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT price_level
            FROM item_price_list
            WHERE company_id = @company
              AND price_level IS NOT NULL AND price_level <> ''
            ORDER BY price_level;
            """;
        Add(command, "@company", company);
        // Nine price types only (Man 2026-12-24): legacy
        // price-list levels outside them are never offered again.
        var essential = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "Sale", "HalfWholesale", "Wholesale", "Special", "Distributor", "Purchase" };
        var result = new List<string> { "Sale", "HalfWholesale", "Wholesale", "Special", "Distributor" };
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var level = reader.GetString(0);
            if (essential.Contains(level)
                && !result.Contains(level, StringComparer.OrdinalIgnoreCase))
                result.Add(level);
        }
        return result;
    }

    /// <summary>Names of the saved invoice designs (doc_designs,
    /// migration 116) — the per-point print-design choices. The POS
    /// thermal receipt is a fixed layout today; the sale/return/gift bindings
    /// drive InvPrn receipt printing for this terminal.</summary>
    public static List<string> LoadDesignNames()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT DISTINCT d.DesignName
            FROM doc_designs d
            JOIN companies c ON c.company_id = d.CompanyID
            WHERE c.company_code = @company
              AND COALESCE(d.IsDeleted, 0) = 0
            ORDER BY d.DesignName;
            """;
        Add(command, "@company", company);
        var result = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(reader.GetString(0));
        return result;
    }

    /// <summary>Customer group codes (party_groups, kind 'C') — the
    /// terminal's customer-group scoping choices.</summary>
    public static List<string> LoadCustomerGroups()
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT code
            FROM party_groups
            WHERE company_id = @company
              AND kind = 'C'
              AND COALESCE(is_deleted, FALSE) = FALSE
            ORDER BY code;
            """;
        Add(command, "@company", company);
        var result = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(reader.GetString(0));
        return result;
    }

    /// <summary>The code of the party group a customer belongs to
    /// (parties.party_group_id → party_groups.code), or null when the
    /// customer has no group. Used by PosWin's terminal group scope.</summary>
    public static string? PartyGroupCodeOf(string partyCode)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT pg.code
            FROM parties p
            LEFT JOIN party_groups pg ON pg.id = p.party_group_id
            WHERE p.company_id = @company
              AND p.code = @code
              AND p.kind = 'C'
              AND COALESCE(p.is_deleted, FALSE) = FALSE
            LIMIT 1;
            """;
        Add(command, "@company", company);
        Add(command, "@code", partyCode.Trim());
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>True when the terminal restricts session opening
    /// to a permitted-users list and the given user is not on it.
    /// An empty list means every user may open (permission
    /// POS.SESSION.OPEN still applies at the window).</summary>
    public static bool IsUserPermitted(PosTermRec terminal, string username)
    {
        if (string.IsNullOrWhiteSpace(terminal.PermittedUsers))
            return true;
        foreach (var entry in terminal.PermittedUsers.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (string.Equals(entry, username, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary>Customized item assortment for a point
    /// (migration 191), in defined order; empty = whole catalog
    /// on the touch strip.</summary>
    public static List<string> LoadTerminalItems(string terminalCode)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT item_code FROM pos_terminal_items
            WHERE company_id = @company AND terminal_code = @terminal
              AND COALESCE(is_deleted, FALSE) = FALSE
            ORDER BY sort_order, item_code;
            """;
        Add(command, "@company", company);
        Add(command, "@terminal", terminalCode.Trim());
        var result = new List<string>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result.Add(reader.GetString(0));
        return result;
    }

    /// <summary>Replaces the point's customized assortment
    /// (soft-delete + insert, one transaction).</summary>
    public static void SaveTerminalItems(string terminalCode, IReadOnlyList<string> itemCodes, string user)
    {
        var company = RequireCompany();
        using var connection = OpenConnection();
        using var tx = connection.BeginTransaction();
        using (var clear = connection.CreateCommand())
        {
            clear.Transaction = tx;
            clear.CommandText = """
                UPDATE pos_terminal_items
                SET is_deleted = TRUE, updated_by = @user, updated_at = CURRENT_TIMESTAMP
                WHERE company_id = @company AND terminal_code = @terminal
                  AND COALESCE(is_deleted, FALSE) = FALSE;
                """;
            Add(clear, "@company", company);
            Add(clear, "@terminal", terminalCode.Trim());
            Add(clear, "@user", user);
            clear.ExecuteNonQuery();
        }
        var order = 0;
        foreach (var code in itemCodes
                     .Select(c => c.Trim())
                     .Where(c => c.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO pos_terminal_items
                    (id, company_id, terminal_code, item_code, sort_order,
                     is_deleted, created_by, updated_by, updated_at)
                VALUES (@id, @company, @terminal, @item, @order, FALSE, @user, @user, CURRENT_TIMESTAMP);
                """;
            Add(insert, "@id", Guid.NewGuid().ToString("D"));
            Add(insert, "@company", company);
            Add(insert, "@terminal", terminalCode.Trim());
            Add(insert, "@item", code);
            Add(insert, "@order", ++order * 10);
            Add(insert, "@user", user);
            insert.ExecuteNonQuery();
        }
        tx.Commit();
    }

    private static PosTermRec Read(DbDataReader reader)
        => new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            Convert.ToBoolean(reader.GetValue(12), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            reader.IsDBNull(19) ? null : reader.GetString(19),
            Convert.ToBoolean(reader.GetValue(20), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.IsDBNull(22) ? null : reader.GetString(22),
            Convert.ToBoolean(reader.GetValue(23), System.Globalization.CultureInfo.InvariantCulture),
            Convert.ToInt32(reader.GetValue(24), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(25) ? 80 : Convert.ToInt32(reader.GetValue(25), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(26) || Convert.ToBoolean(reader.GetValue(26), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(27) || Convert.ToBoolean(reader.GetValue(27), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(28) || Convert.ToBoolean(reader.GetValue(28), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(29) ? null : reader.GetString(29),
            !reader.IsDBNull(30) && Convert.ToBoolean(reader.GetValue(30), System.Globalization.CultureInfo.InvariantCulture),
            reader.IsDBNull(31) ? null : reader.GetString(31));

    private static void Bind(DbCommand command, PosTermRec value, string company, string user)
    {
        Add(command, "@company", company);
        Add(command, "@code", value.Code.Trim());
        Add(command, "@nameEn", value.NameEn.Trim());
        Add(command, "@nameAr", string.IsNullOrWhiteSpace(value.NameAr) ? null : value.NameAr.Trim());
        Add(command, "@warehouse", NullIfBlank(value.WarehouseCode));
        Add(command, "@cashAccount", NullIfBlank(value.CashAccountCode));
        Add(command, "@bankAccount", NullIfBlank(value.BankAccountCode));
        Add(command, "@drawer", NullIfBlank(value.DrawerName));
        Add(command, "@printer", NullIfBlank(value.PrinterName));
        Add(command, "@customer", NullIfBlank(value.DefaultCustomerCode));
        Add(command, "@priceLevel", NullIfBlank(value.PriceLevel));
        Add(command, "@users", NullIfBlank(value.PermittedUsers));
        Add(command, "@salesKind", NullIfBlank(value.SalesDocKind));
        Add(command, "@closingAccount", NullIfBlank(value.ClosingAccountCode));
        Add(command, "@currency", NullIfBlank(value.CurrencyCode));
        Add(command, "@custGroup", NullIfBlank(value.CustomerGroupCode));
        Add(command, "@saleDesign", NullIfBlank(value.SaleDesignName));
        Add(command, "@returnDesign", NullIfBlank(value.ReturnDesignName));
        Add(command, "@giftDesign", NullIfBlank(value.GiftDesignName));
        Add(command, "@returnKind", NullIfBlank(value.ReturnDocKind));
        Add(command, "@exchangeKind", NullIfBlank(value.ExchangeDocKind));
        Add(command, "@protection", value.ProtectionEnabled);
        Add(command, "@autoLock", Math.Clamp(value.ProtectionAutoLockMinutes, 0, 480));
        Add(command, "@receiptWidth", Math.Clamp(value.ReceiptWidthMm, 40, 120));
        Add(command, "@autoPrint", BoolValue(value.AutoPrintReceipt));
        Add(command, "@directPrint", BoolValue(value.DirectPrint));
        Add(command, "@drawerOnCash", BoolValue(value.OpenDrawerOnCash));
        Add(command, "@barcodePrinter", NullIfBlank(value.BarcodePrinterName));
        Add(command, "@custDisplay", BoolValue(value.CustomerDisplayEnabled));
        Add(command, "@custDisplayText", NullIfBlank(value.CustomerDisplayText));
        Add(command, "@active", BoolValue(value.IsActive));
        Add(command, "@user", user);
    }

    private static object BoolValue(bool value)
        => DatabaseRuntime.IsPostgreSql() ? value : value ? 1 : 0;

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string RequireCompany()
    {
        var company = AppState.CurrentCompanyCode?.Trim();
        if (string.IsNullOrWhiteSpace(company))
            throw new InvalidOperationException("Select a company before managing POS terminals.");
        return company;
    }

    private static DbConnection OpenConnection()
    {
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("The active company database connection is not configured.");

        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value ?? DBNull.Value;
        command.Parameters.Add(parameter);
    }
}
