using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.Infrastructure;

/// <summary>Warranty lifecycle (migration 105). Expired is DERIVED from
/// the stored expiry date on read (and stamped onto the row when a
/// claim attempt proves it), so a warranty can never show Active past
/// its expiry; Void is the only manual terminal state.</summary>
public static class WarrantyStatuses
{
    public const string Active = "Active";
    public const string Expired = "Expired";
    public const string Void = "Void";

    public static readonly IReadOnlyList<string> All = new[] { Active, Expired, Void };
}

/// <summary>Warranty claim decisions (migration 105).</summary>
public static class WarrantyClaimDecisions
{
    public const string Pending = "Pending";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";

    public static readonly IReadOnlyList<string> All = new[] { Pending, Approved, Rejected };
}

/// <summary>What an approved warranty claim does with the unit.</summary>
public static class WarrantyClaimActions
{
    public const string Repair = "Repair";
    public const string Replace = "Replace";
    public const string Return = "Return";

    public static readonly IReadOnlyList<string> All = new[] { Repair, Replace, Return };
}

/// <summary>One registered warranty (swa_warranties): one row per sold
/// serial, expiry computed at registration from the sale date plus the
/// term in months and stored — never recomputed later.</summary>
public sealed record WarrantyRecord(
    long Id, long SerialId, string SerialNo, long MaterialId, string MaterialCode,
    long? PartyId, string PartyName, string SourceDocKind, long? SourceDocId, string SourceDocNo,
    string SaleDate, int WarrantyMonths, string ExpiryDate, string StoredStatus, string? Terms)
{
    /// <summary>The status as of a date: Void is terminal; otherwise the
    /// stored expiry decides between Active and Expired.</summary>
    public string EffectiveStatus(DateOnly asOf)
        => StoredStatus == WarrantyStatuses.Void
            ? WarrantyStatuses.Void
            : DateOnly.TryParseExact(ExpiryDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var expiry) && expiry < asOf
                ? WarrantyStatuses.Expired
                : WarrantyStatuses.Active;
}

/// <summary>One warranty claim (swa_warranty_claims). An Approved claim
/// with Action = Return carries the RMA it created in RmaId. Migration
/// 182 execution facts: a Replace approval records the replacement
/// serial / warehouse and the GL journal that expensed it; a Repair
/// approval with a cost records that cost and its journal.</summary>
public sealed record WarrantyClaimRecord(
    long Id, long WarrantyId, string ClaimDate, string Issue, string Decision,
    string? Action, string? ResolutionNote, string? DecidedBy, string? DecidedAt, long? RmaId,
    string? ReplacementSerialNo = null, long? ReplacementWarehouseId = null,
    string? JournalEntryId = null, decimal RepairCost = 0m);

/// <summary>One spare part consumed by an approved Repair claim:
/// issued from stock at valuation cost and expensed with the claim
/// (Dynamics 365 / ERPNext service-order parts pattern). Qty is in
/// the material's base unit, like every stock movement here.</summary>
public sealed record WarrantyRepairPart(long MaterialId, long WarehouseId, decimal Qty, string? SerialNo = null);

/// <summary>One persisted repair part (swa_warranty_claim_parts,
/// migration 186): the snapshot of what actually left stock for an
/// approved Repair claim, at its valuation cost.</summary>
public sealed record WarrantyClaimPartRecord(
    long PartId, long ClaimId, long MaterialId, string MaterialCode, string MaterialName,
    long WarehouseId, decimal Qty, string? SerialNo, decimal UnitCost, decimal TotalCost);

/// <summary>A stock material the warranty window may pick as a repair
/// part (service / non-stock materials are excluded by the query).</summary>
public sealed record WarrantyPartMaterial(long MaterialId, string Code, string Name, bool HasSerial)
{
    public override string ToString() => string.IsNullOrWhiteSpace(Name) ? Code : $"{Code} — {Name}";
}

/// <summary>An active warehouse the warranty window may issue a
/// replacement or repair part from.</summary>
public sealed record WarrantyWarehouse(long WarehouseId, string Code, string Name)
{
    public override string ToString()
        => string.IsNullOrWhiteSpace(Name) ? Code : $"{Code} — {Name}";
}

/// <summary>The outcome of a document registration scan: how many
/// warranties were newly registered and how many sold serials were
/// skipped (already registered, or no warranty term known).</summary>
public sealed record WarrantyRegistrationResult(int Registered, int Skipped);

/// <summary>
/// Warranty registration + claims (sales Level 3, migration 105), in
/// the BatchSerialService shape (provider + connection string, sync,
/// parameterized, transactional). Registration DERIVES from the sold
/// serial records of migration 054: a posted SAL / POS document's
/// outbound serial allocations (stock_movement_allocations with
/// qty &lt; 0 on the document's movements) are the serials the customer
/// holds. Registration is idempotent — the (company, serial) unique
/// key plus an existence probe mean a re-scan registers nothing twice.
/// Posting itself is deliberately NOT hooked: registration runs from
/// the warranty window's explicit action, so the posting path stays
/// untouched. Claim state errors are the cataloged SAL-7026.
/// </summary>
public sealed class WarrantyService
{
    private readonly string _provider;
    private readonly string _connectionString;

    public WarrantyService(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    private bool IsPg => _provider == "PostgreSQL";
    private string NotDeleted => IsPg ? "is_deleted = FALSE" : "is_deleted = 0";
    private string NowExpr => IsPg ? "now()" : "datetime('now')";

    private DbConnection OpenConnection()
    {
        DbConnection connection = IsPg
            ? new NpgsqlConnection(_connectionString)
            : new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    // ------------------------------------------------------------------
    // Reads
    // ------------------------------------------------------------------
    public IReadOnlyList<WarrantyRecord> ListWarranties(string companyId, string? status = null)
    {
        RequireCompany(companyId);
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        var sql = $"""
            SELECT warranty_id, serial_id, serial_no, material_id, material_code, party_id, party_name,
                   source_doc_kind, source_doc_id, source_doc_no, sale_date, warranty_months, expiry_date, status, terms
            FROM swa_warranties
            WHERE company_id = @c AND {NotDeleted}
            """;
        if (!string.IsNullOrWhiteSpace(status)) sql += " AND status = @status";
        sql += " ORDER BY expiry_date, serial_no";
        cmd.CommandText = sql;
        Add(cmd, "@c", companyId.Trim());
        if (!string.IsNullOrWhiteSpace(status)) Add(cmd, "@status", status.Trim());
        var result = new List<WarrantyRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) result.Add(ReadWarranty(reader));
        return result;
    }

    public WarrantyRecord? GetWarranty(string companyId, long warrantyId)
    {
        RequireCompany(companyId);
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT warranty_id, serial_id, serial_no, material_id, material_code, party_id, party_name,
                   source_doc_kind, source_doc_id, source_doc_no, sale_date, warranty_months, expiry_date, status, terms
            FROM swa_warranties
            WHERE company_id = @c AND warranty_id = @id AND {NotDeleted}
            """;
        Add(cmd, "@c", companyId.Trim());
        Add(cmd, "@id", warrantyId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadWarranty(reader) : null;
    }

    public IReadOnlyList<WarrantyClaimRecord> ListClaims(string companyId, long? warrantyId = null)
    {
        RequireCompany(companyId);
        using var connection = OpenConnection();
        var hasExecution = PartyLedger.ColumnExists(connection, null, _provider,
            "swa_warranty_claims", "replacement_serial_no");
        using var cmd = connection.CreateCommand();
        var sql = $"""
            SELECT claim_id, warranty_id, claim_date, issue, decision, action, resolution_note, decided_by, decided_at, rma_id
                   {(hasExecution ? ", replacement_serial_no, replacement_warehouse_id, journal_entry_id, repair_cost" : ", NULL, NULL, NULL, 0")}
            FROM swa_warranty_claims
            WHERE company_id = @c AND {NotDeleted}
            """;
        if (warrantyId is not null) sql += " AND warranty_id = @w";
        sql += " ORDER BY claim_date DESC, claim_id DESC";
        cmd.CommandText = sql;
        Add(cmd, "@c", companyId.Trim());
        if (warrantyId is not null) Add(cmd, "@w", warrantyId.Value);
        var result = new List<WarrantyClaimRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read()) result.Add(ReadClaim(reader));
        return result;
    }

    /// <summary>Persisted parts of one claim (migration 186); empty
    /// on a pre-186 database or a claim decided without parts.</summary>
    public IReadOnlyList<WarrantyClaimPartRecord> ListClaimParts(string companyId, long claimId)
    {
        RequireCompany(companyId);
        using var connection = OpenConnection();
        if (!PartyLedger.TableExists(connection, null, _provider, "swa_warranty_claim_parts"))
            return Array.Empty<WarrantyClaimPartRecord>();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT part_id, claim_id, material_id, material_code, material_name,
                   warehouse_id, qty, serial_no, unit_cost, total_cost
            FROM swa_warranty_claim_parts
            WHERE company_id = @c AND claim_id = @claim AND {NotDeleted}
            ORDER BY part_id
            """;
        Add(cmd, "@c", companyId.Trim());
        Add(cmd, "@claim", claimId);
        var result = new List<WarrantyClaimPartRecord>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new WarrantyClaimPartRecord(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                Text(reader, 3) ?? string.Empty,
                Text(reader, 4) ?? string.Empty,
                Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture),
                Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                Text(reader, 7),
                Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
                Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture)));
        return result;
    }

    /// <summary>Stock materials eligible as repair parts: stocked,
    /// not service (the SERVICE MATERIAL RULE), company-scoped.</summary>
    public IReadOnlyList<WarrantyPartMaterial> ListPartMaterials(string companyId)
    {
        RequireCompany(companyId);
        using var connection = OpenConnection();
        var hasSerial = PartyLedger.ColumnExists(connection, null, _provider, "materials", "has_serial");
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT material_id, COALESCE(code, ''), COALESCE(name, '')
                   {(hasSerial ? ", has_serial" : ", 0")}
            FROM materials
            WHERE company_id = @c AND {NotDeleted}
              AND is_stocked = {(IsPg ? "TRUE" : "1")}
              AND is_service = {(IsPg ? "FALSE" : "0")}
              AND COALESCE(item_type, '') <> 'Service'
            ORDER BY code
            """;
        Add(cmd, "@c", companyId.Trim());
        var result = new List<WarrantyPartMaterial>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new WarrantyPartMaterial(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Text(reader, 1) ?? string.Empty,
                Text(reader, 2) ?? string.Empty,
                !reader.IsDBNull(3) && Convert.ToBoolean(reader.GetValue(3), CultureInfo.InvariantCulture)));
        return result;
    }

    /// <summary>Active warehouses of the company, for the replacement
    /// and repair-part pickers (no raw warehouse ids in the window).</summary>
    public IReadOnlyList<WarrantyWarehouse> ListWarehouses(string companyId)
    {
        RequireCompany(companyId);
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            SELECT warehouse_id, CAST(warehouse_code AS TEXT),
                   COALESCE(NULLIF(warehouse_name_en, ''), warehouse_name_ar, '')
            FROM warehouses
            WHERE company_id = @c AND is_active = {(IsPg ? "TRUE" : "1")} AND {NotDeleted}
            ORDER BY warehouse_id
            """;
        Add(cmd, "@c", companyId.Trim());
        var result = new List<WarrantyWarehouse>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            result.Add(new WarrantyWarehouse(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                Text(reader, 1) ?? string.Empty,
                Text(reader, 2) ?? string.Empty));
        return result;
    }

    // ------------------------------------------------------------------
    // Registration
    // ------------------------------------------------------------------
    /// <summary>Scans one POSTED sales invoice / POS sale (by document
    /// number) for sold serials and registers a warranty for each one
    /// that lacks one. The term is the material card's warranty_months
    /// (migration 013) when set, else <paramref name="defaultMonths"/>;
    /// a serial with no term from either source is skipped, never
    /// registered with a fabricated term. Idempotent by construction.</summary>
    public WarrantyRegistrationResult RegisterFromDocument(
        string companyId, string? companyGuidKey, string sourceDocNo,
        int defaultMonths, string? terms, string userId)
    {
        RequireCompany(companyId);
        RequireUser(userId);
        if (string.IsNullOrWhiteSpace(sourceDocNo))
            throw new ArgumentException("A source document number is required.", nameof(sourceDocNo));
        if (defaultMonths < 0)
            throw new ArgumentOutOfRangeException(nameof(defaultMonths), "The default warranty term cannot be negative.");

        using var connection = OpenConnection();
        using var tx = connection.BeginTransaction();
        try
        {
            // The Guid company key chain documents carry, resolved from
            // the companies registry when the caller did not supply it.
            var guidKey = string.IsNullOrWhiteSpace(companyGuidKey)
                ? ResolveGuidKey(connection, tx, companyId.Trim())
                : companyGuidKey.Trim();

            // 1) The posted source document (either company key: chain
            // documents may carry the Guid, native ones the code).
            long docId;
            string docKind, docDate, partyName;
            long? partyId;
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    SELECT doc_id, doc_kind, doc_date, party_id, COALESCE(party_name, '')
                    FROM sales_documents
                    WHERE doc_no = @no AND doc_kind IN ('SAL', 'POS') AND status = 'Posted'
                      AND (company_id = @c OR company_id = @guid) AND {NotDeleted}
                    ORDER BY doc_id LIMIT 1
                    """;
                Add(cmd, "@no", sourceDocNo.Trim());
                Add(cmd, "@c", companyId.Trim());
                Add(cmd, "@guid", guidKey);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException(
                        $"Posted sales document '{sourceDocNo.Trim()}' was not found for this company.");
                docId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                docKind = Text(reader, 1) ?? string.Empty;
                docDate = DatePart(Text(reader, 2))
                    ?? DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                partyId = reader.IsDBNull(3) ? null : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture);
                partyName = Text(reader, 4) ?? string.Empty;
            }

            // 2) The serials that left on this document: outbound
            // allocations (qty < 0) on the document's stock movements.
            var sold = new List<(long SerialId, string SerialNo, long MaterialId, string MaterialCode, int CardMonths)>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    SELECT DISTINCT s.serial_id, s.serial_no, s.material_id,
                           COALESCE(m.code, ''), COALESCE(m.warranty_months, 0)
                    FROM material_stock_movements mv
                    INNER JOIN stock_movement_allocations a ON a.stock_movement_id = mv.stock_movement_id
                    INNER JOIN stock_serials s ON s.serial_id = a.serial_id
                    LEFT JOIN materials m ON m.company_id = s.company_id AND m.material_id = s.material_id
                    WHERE mv.document_no = @no AND a.serial_id IS NOT NULL AND a.qty < 0
                      AND (mv.company_id = @c OR mv.company_id = @guid)
                      AND (s.company_id = @c OR s.company_id = @guid)
                    ORDER BY s.serial_no
                    """;
                Add(cmd, "@no", sourceDocNo.Trim());
                Add(cmd, "@c", companyId.Trim());
                Add(cmd, "@guid", guidKey);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    sold.Add((
                        Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                        Text(reader, 1) ?? string.Empty,
                        Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                        Text(reader, 3) ?? string.Empty,
                        Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture)));
                }
            }

            // 3) Register the missing ones.
            var registered = 0;
            var skipped = 0;
            foreach (var serial in sold)
            {
                var months = serial.CardMonths > 0 ? serial.CardMonths : defaultMonths;
                if (months <= 0) { skipped++; continue; }
                using var insert = connection.CreateCommand();
                insert.Transaction = tx;
                insert.CommandText = $"""
                    INSERT INTO swa_warranties (company_id, serial_id, serial_no, material_id, material_code,
                        party_id, party_name, source_doc_kind, source_doc_id, source_doc_no,
                        sale_date, warranty_months, expiry_date, status, terms, created_by)
                    VALUES (@c, @serial, @serialNo, @material, @code, @party, @partyName,
                        @kind, @docId, @docNo, @sale, @months, @expiry, 'Active', @terms, @user)
                    ON CONFLICT (company_id, serial_id) DO NOTHING
                    """;
                Add(insert, "@c", companyId.Trim());
                Add(insert, "@serial", serial.SerialId);
                Add(insert, "@serialNo", serial.SerialNo);
                Add(insert, "@material", serial.MaterialId);
                Add(insert, "@code", serial.MaterialCode);
                Add(insert, "@party", (object?)partyId ?? DBNull.Value);
                Add(insert, "@partyName", partyName);
                Add(insert, "@kind", docKind);
                Add(insert, "@docId", docId);
                Add(insert, "@docNo", sourceDocNo.Trim());
                Add(insert, "@sale", docDate);
                Add(insert, "@months", months);
                Add(insert, "@expiry", Expiry(docDate, months));
                Add(insert, "@terms", (object?)NullIfBlank(terms) ?? DBNull.Value);
                Add(insert, "@user", userId.Trim());
                if (insert.ExecuteNonQuery() == 1) registered++; else skipped++;
            }
            tx.Commit();
            return new WarrantyRegistrationResult(registered, skipped);
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    /// <summary>Manual registration by serial lookup: the serial must
    /// exist for the company; its last outbound movement supplies the
    /// source document and sale date (falling back to the serial's
    /// current holder and today when it never moved out). Registering
    /// a serial that already has a live warranty returns that warranty
    /// unchanged — manual registration is idempotent too.</summary>
    public WarrantyRecord RegisterManual(
        string companyId, string serialNo, int months, string? terms, string userId)
    {
        RequireCompany(companyId);
        RequireUser(userId);
        if (string.IsNullOrWhiteSpace(serialNo))
            throw new ArgumentException("A serial number is required.", nameof(serialNo));
        if (months < 0)
            throw new ArgumentOutOfRangeException(nameof(months), "The warranty term cannot be negative.");

        using var connection = OpenConnection();
        using var tx = connection.BeginTransaction();
        try
        {
            long serialId, materialId;
            string materialCode, partyName = string.Empty;
            long? partyId;
            int cardMonths;
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    SELECT s.serial_id, s.material_id, COALESCE(m.code, ''), s.party_id, COALESCE(m.warranty_months, 0)
                    FROM stock_serials s
                    LEFT JOIN materials m ON m.company_id = s.company_id AND m.material_id = s.material_id
                    WHERE s.company_id = @c AND s.serial_no = @serial AND {NotDeleted.Replace("is_deleted", "s.is_deleted")}
                    ORDER BY s.serial_id LIMIT 1
                    """;
                Add(cmd, "@c", companyId.Trim());
                Add(cmd, "@serial", serialNo.Trim());
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException($"Serial '{serialNo.Trim()}' was not found for this company.");
                serialId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                materialId = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
                materialCode = Text(reader, 2) ?? string.Empty;
                partyId = reader.IsDBNull(3) ? null : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture);
                cardMonths = Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture);
            }

            var existing = FindBySerial(connection, tx, companyId, serialId);
            if (existing is not null)
            {
                tx.Commit();
                return existing;
            }

            var term = months > 0 ? months : cardMonths;
            if (term <= 0)
                throw new InvalidOperationException(
                    "No warranty term: pass the term in months or set warranty months on the material card.");

            // Sale facts from the serial's last outbound movement.
            var sourceDocNo = string.Empty;
            var saleDate = DateOnly.FromDateTime(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    SELECT mv.document_no, mv.movement_date
                    FROM stock_movement_allocations a
                    INNER JOIN material_stock_movements mv ON mv.stock_movement_id = a.stock_movement_id
                    WHERE a.serial_id = @serial AND a.qty < 0
                    ORDER BY mv.stock_movement_id DESC LIMIT 1
                    """;
                Add(cmd, "@serial", serialId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    sourceDocNo = Text(reader, 0) ?? string.Empty;
                    saleDate = DatePart(Text(reader, 1)) ?? saleDate;
                }
            }
            if (partyId is not null)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    SELECT COALESCE(NULLIF(name_en, ''), name_ar, '') FROM parties
                    WHERE company_id = @c AND ledger_id = @party AND {NotDeleted} LIMIT 1
                    """;
                Add(cmd, "@c", companyId.Trim());
                Add(cmd, "@party", partyId.Value);
                partyName = Text(cmd.ExecuteScalar()) ?? string.Empty;
            }

            long warrantyId;
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = tx;
                insert.CommandText = IsPg
                    ? """
                      INSERT INTO swa_warranties (company_id, serial_id, serial_no, material_id, material_code,
                          party_id, party_name, source_doc_kind, source_doc_id, source_doc_no,
                          sale_date, warranty_months, expiry_date, status, terms, created_by)
                      VALUES (@c, @serial, @serialNo, @material, @code, @party, @partyName,
                          '', NULL, @docNo, @sale, @months, @expiry, 'Active', @terms, @user)
                      RETURNING warranty_id
                      """
                    : """
                      INSERT INTO swa_warranties (company_id, serial_id, serial_no, material_id, material_code,
                          party_id, party_name, source_doc_kind, source_doc_id, source_doc_no,
                          sale_date, warranty_months, expiry_date, status, terms, created_by)
                      VALUES (@c, @serial, @serialNo, @material, @code, @party, @partyName,
                          '', NULL, @docNo, @sale, @months, @expiry, 'Active', @terms, @user);
                      SELECT last_insert_rowid();
                      """;
                Add(insert, "@c", companyId.Trim());
                Add(insert, "@serial", serialId);
                Add(insert, "@serialNo", serialNo.Trim());
                Add(insert, "@material", materialId);
                Add(insert, "@code", materialCode);
                Add(insert, "@party", (object?)partyId ?? DBNull.Value);
                Add(insert, "@partyName", partyName);
                Add(insert, "@docNo", sourceDocNo);
                Add(insert, "@sale", saleDate);
                Add(insert, "@months", term);
                Add(insert, "@expiry", Expiry(saleDate, term));
                Add(insert, "@terms", (object?)NullIfBlank(terms) ?? DBNull.Value);
                Add(insert, "@user", userId.Trim());
                warrantyId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            tx.Commit();
            return GetWarranty(companyId, warrantyId)
                ?? throw new InvalidOperationException("The warranty was registered but could not be re-read.");
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    /// <summary>Voids a warranty (e.g. the unit was refunded outside a
    /// claim). Only a live warranty can be voided.</summary>
    public void VoidWarranty(string companyId, long warrantyId, string userId)
    {
        RequireCompany(companyId);
        RequireUser(userId);
        using var connection = OpenConnection();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"""
            UPDATE swa_warranties SET status = 'Void', updated_by = @user, updated_at = {NowExpr}
            WHERE company_id = @c AND warranty_id = @id AND status = 'Active' AND {NotDeleted}
            """;
        Add(cmd, "@user", userId.Trim());
        Add(cmd, "@c", companyId.Trim());
        Add(cmd, "@id", warrantyId);
        if (cmd.ExecuteNonQuery() == 0)
            throw new InvalidOperationException("Only an active warranty can be voided (it may already be void or expired).");
    }

    // ------------------------------------------------------------------
    // Claims
    // ------------------------------------------------------------------
    /// <summary>Files a claim against a warranty. The warranty must be
    /// in force ON the claim date: a Void warranty, or one whose expiry
    /// precedes the claim date, is SAL-7026 (the attempt also stamps a
    /// stored-Active row Expired so the register stays honest).</summary>
    public long FileClaim(string companyId, long warrantyId, string issue, string claimDate, string userId)
    {
        RequireCompany(companyId);
        RequireUser(userId);
        if (string.IsNullOrWhiteSpace(issue))
            throw new ArgumentException("The claim issue is required.", nameof(issue));
        var claimDay = ParseDay(claimDate, nameof(claimDate));

        using var connection = OpenConnection();
        using var tx = connection.BeginTransaction();
        try
        {
            var warranty = LoadWarranty(connection, tx, companyId, warrantyId)
                ?? throw new AppError(ErrorCodes.WarrantyClaimInvalid,
                    "The warranty does not exist for this company.", warrantyId.ToString(CultureInfo.InvariantCulture));
            if (warranty.StoredStatus == WarrantyStatuses.Void)
                throw new AppError(ErrorCodes.WarrantyClaimInvalid,
                    $"Warranty for serial '{warranty.SerialNo}' is void; no claim can be filed against it.", warranty.SerialNo);
            if (warranty.EffectiveStatus(claimDay) == WarrantyStatuses.Expired)
            {
                StampExpired(connection, tx, companyId, warrantyId);
                throw new AppError(ErrorCodes.WarrantyClaimInvalid,
                    $"Warranty for serial '{warranty.SerialNo}' expired on {warranty.ExpiryDate}; the claim date {claimDate} is outside cover.", warranty.SerialNo);
            }

            long claimId;
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = tx;
                insert.CommandText = IsPg
                    ? """
                      INSERT INTO swa_warranty_claims (company_id, warranty_id, claim_date, issue, decision, created_by)
                      VALUES (@c, @w, @date, @issue, 'Pending', @user) RETURNING claim_id
                      """
                    : """
                      INSERT INTO swa_warranty_claims (company_id, warranty_id, claim_date, issue, decision, created_by)
                      VALUES (@c, @w, @date, @issue, 'Pending', @user); SELECT last_insert_rowid();
                      """;
                Add(insert, "@c", companyId.Trim());
                Add(insert, "@w", warrantyId);
                Add(insert, "@date", claimDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                Add(insert, "@issue", issue.Trim());
                Add(insert, "@user", userId.Trim());
                claimId = Convert.ToInt64(insert.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            tx.Commit();
            return claimId;
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    /// <summary>Decides a Pending claim and EXECUTES an approval in
    /// the same transaction (P1, migration 182):
    /// - Replace requires the replacement serial and its warehouse;
    ///   the serial must be the claimed material, in stock at that
    ///   warehouse, and not the claimed unit. It leaves stock through
    ///   StockValuationEngine and its cost is expensed Dr material
    ///   acc_cogs (fallback COGS 401 — no dedicated warranty-expense
    ///   account exists in the seeded charts) / Cr material
    ///   acc_inventory (fallback Inventory 1203). Cover transfers to
    ///   the replacement for the ORIGINAL remaining term (same expiry).
    /// - Repair with a positive external cost posts Dr acc_cogs/401 /
    ///   Cr the caller-chosen credit account (payable/cash/bank the
    ///   window shows explicitly); spare parts are issued from stock
    ///   through StockValuationEngine (bins included) and expensed
    ///   Dr acc_cogs/401 / Cr each part's inventory account in the
    ///   SAME journal. A zero-cost, part-less repair stays note-only.
    ///   The stored repair_cost is the TOTAL (parts + external).
    /// - Return must carry the RMA created by the caller through the
    ///   returns machinery, which owns its stock/GL.
    /// Deciding a claim that is not Pending is SAL-7026. Any execution
    /// failure rolls the decision back with it.</summary>
    public void DecideClaim(string companyId, long claimId, bool approve, string? action,
        string? resolutionNote, string decidedBy, long? rmaId = null,
        string? replacementSerialNo = null, long? replacementWarehouseId = null,
        decimal repairCost = 0m, string? repairCreditAccountCode = null,
        DateOnly? decisionDate = null,
        IReadOnlyList<WarrantyRepairPart>? repairParts = null)
    {
        RequireCompany(companyId);
        RequireUser(decidedBy);
        if (claimId <= 0)
            throw new ArgumentOutOfRangeException(nameof(claimId));
        if (repairCost < 0m)
            throw new ArgumentOutOfRangeException(nameof(repairCost), "Repair cost cannot be negative.");
        repairCost = decimal.Round(repairCost, 2, MidpointRounding.AwayFromZero);
        var replacementSerial = NullIfBlank(replacementSerialNo);
        var creditAccount = NullIfBlank(repairCreditAccountCode);
        var parts = repairParts ?? Array.Empty<WarrantyRepairPart>();
        foreach (var part in parts)
            if (part.MaterialId <= 0 || part.WarehouseId <= 0 || part.Qty <= 0m)
                throw InvalidClaim(claimId, "Every repair part requires a material, a warehouse and a positive quantity.");
        if (approve)
        {
            if (action is not (WarrantyClaimActions.Repair or WarrantyClaimActions.Replace or WarrantyClaimActions.Return))
                throw InvalidClaim(claimId, "An approved claim requires an action: Repair, Replace or Return.");
            if (action == WarrantyClaimActions.Return && rmaId is not > 0)
                throw InvalidClaim(claimId, "A Return claim must link the RMA created for it before it can be approved.");
            if (action == WarrantyClaimActions.Replace)
            {
                if (replacementSerial is null || replacementWarehouseId is not > 0)
                    throw InvalidClaim(claimId, "A Replace approval requires the replacement serial number and its warehouse.");
                if (repairCost > 0m || creditAccount is not null || parts.Count > 0)
                    throw InvalidClaim(claimId, "Repair cost fields apply only to a Repair approval.");
            }
            else if (replacementSerial is not null || replacementWarehouseId is not null)
                throw InvalidClaim(claimId, "Replacement serial/warehouse apply only to a Replace approval.");
            if (action == WarrantyClaimActions.Repair)
            {
                if (repairCost > 0m && creditAccount is null)
                    throw InvalidClaim(claimId, "A repair cost requires the credit account (payable, cash or bank) it is booked against.");
                if (repairCost == 0m && creditAccount is not null)
                    throw InvalidClaim(claimId, "A repair credit account requires a positive repair cost.");
            }
            else if (repairCost > 0m || creditAccount is not null || parts.Count > 0)
                throw InvalidClaim(claimId, "Repair cost fields apply only to a Repair approval.");
        }
        else
        {
            if (string.IsNullOrWhiteSpace(resolutionNote))
                throw new ArgumentException("A rejection requires a resolution note stating why.", nameof(resolutionNote));
            if (replacementSerial is not null || replacementWarehouseId is not null
                || repairCost > 0m || creditAccount is not null || parts.Count > 0)
                throw InvalidClaim(claimId, "Execution fields apply only to an approved claim.");
        }
        var effectiveDate = decisionDate ?? DateOnly.FromDateTime(DateTime.Today);

        using var connection = OpenConnection();
        using var tx = connection.BeginTransaction();
        try
        {
            var company = companyId.Trim();
            // Load + lock the claim and its warranty inside the decision
            // transaction; every execution fact comes from these rows,
            // never from caller-supplied material/party data.
            long warrantyId;
            string claimDateText, decision;
            using (var cmd = Command(connection, tx, $"""
                SELECT warranty_id, claim_date, decision FROM swa_warranty_claims
                WHERE company_id = @c AND claim_id = @id AND {NotDeleted}
                {(IsPg ? "FOR UPDATE" : string.Empty)}
                """))
            {
                Add(cmd, "@c", company);
                Add(cmd, "@id", claimId);
                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    throw InvalidClaim(claimId, "The claim does not exist for this company.");
                warrantyId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                claimDateText = DatePart(Text(reader, 1)) ?? string.Empty;
                decision = Text(reader, 2) ?? WarrantyClaimDecisions.Pending;
            }
            if (decision != WarrantyClaimDecisions.Pending)
                throw InvalidClaim(claimId, "The claim is not pending (it was already decided).");
            var claimDay = ParseDay(claimDateText, nameof(claimId));
            if (effectiveDate < claimDay)
                throw InvalidClaim(claimId, "The decision date cannot precede the claim date.");
            var warranty = LoadWarranty(connection, tx, company, warrantyId)
                ?? throw InvalidClaim(claimId, "The claim's warranty does not exist for this company.");
            if (warranty.StoredStatus == WarrantyStatuses.Void
                || warranty.EffectiveStatus(claimDay) == WarrantyStatuses.Expired)
                throw InvalidClaim(claimId,
                    $"Warranty for serial '{warranty.SerialNo}' was not in force on the claim date.");

            var executes = approve && (action == WarrantyClaimActions.Replace
                || (action == WarrantyClaimActions.Repair && (repairCost > 0m || parts.Count > 0)));
            var hasExecution = PartyLedger.ColumnExists(connection, tx, _provider,
                "swa_warranty_claims", "replacement_serial_no")
                && PartyLedger.ColumnExists(connection, tx, _provider,
                    "swa_warranty_claims", "journal_entry_id");
            if (executes && !hasExecution)
                throw InvalidClaim(claimId,
                    "Warranty execution requires migration 182; the claim was not decided.");

            string? journalEntryId = null;
            var totalRepairCost = repairCost;
            if (approve && action == WarrantyClaimActions.Replace)
                journalEntryId = ExecuteReplacement(connection, tx, company, claimId,
                    warranty, replacementSerial!, replacementWarehouseId!.Value,
                    effectiveDate, decidedBy.Trim());
            else if (approve && action == WarrantyClaimActions.Repair && (repairCost > 0m || parts.Count > 0))
                (journalEntryId, totalRepairCost) = ExecuteRepair(connection, tx, company, claimId,
                    warranty, repairCost, creditAccount, parts, effectiveDate, decidedBy.Trim());

            using (var cmd = Command(connection, tx, $"""
                UPDATE swa_warranty_claims
                SET decision = @decision, action = @action, resolution_note = @note,
                    decided_by = @by, decided_at = @at, rma_id = @rma
                    {(hasExecution ? ", replacement_serial_no = @replSerial, replacement_warehouse_id = @replWh, journal_entry_id = @journal, repair_cost = @repairCost" : string.Empty)},
                    updated_by = @by, updated_at = {NowExpr}
                WHERE company_id = @c AND claim_id = @id AND decision = 'Pending' AND {NotDeleted}
                """))
            {
                Add(cmd, "@decision", approve ? WarrantyClaimDecisions.Approved : WarrantyClaimDecisions.Rejected);
                Add(cmd, "@action", approve ? (object)action! : DBNull.Value);
                Add(cmd, "@note", (object?)NullIfBlank(resolutionNote) ?? DBNull.Value);
                Add(cmd, "@by", decidedBy.Trim());
                Add(cmd, "@at", effectiveDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    + " " + DateTime.Now.ToString("HH:mm:ss", CultureInfo.InvariantCulture));
                Add(cmd, "@rma", approve && action == WarrantyClaimActions.Return ? (object)rmaId!.Value : DBNull.Value);
                if (hasExecution)
                {
                    Add(cmd, "@replSerial", approve && action == WarrantyClaimActions.Replace
                        ? (object)replacementSerial! : DBNull.Value);
                    Add(cmd, "@replWh", approve && action == WarrantyClaimActions.Replace
                        ? (object)replacementWarehouseId!.Value : DBNull.Value);
                    Add(cmd, "@journal", (object?)journalEntryId ?? DBNull.Value);
                    Add(cmd, "@repairCost", approve && action == WarrantyClaimActions.Repair ? totalRepairCost : 0m);
                }
                Add(cmd, "@c", company);
                Add(cmd, "@id", claimId);
                if (cmd.ExecuteNonQuery() != 1)
                    throw InvalidClaim(claimId, "The claim changed while it was being decided.");
            }

            AuditTx.Write(connection, tx, _provider, company, decidedBy.Trim(),
                approve ? "WARRANTY_CLAIM_APPROVED" : "WARRANTY_CLAIM_REJECTED",
                $"claim={claimId}; warranty={warrantyId}; serial={warranty.SerialNo}; "
                + $"action={(approve ? action : "-")}; replacement={replacementSerial ?? "-"}; "
                + $"warehouse={(replacementWarehouseId?.ToString(CultureInfo.InvariantCulture) ?? "-")}; "
                + $"repairCost={totalRepairCost.ToString("0.00", CultureInfo.InvariantCulture)}; "
                + $"parts={parts.Count}; "
                + $"journal={journalEntryId ?? "-"}; rma={(rmaId?.ToString(CultureInfo.InvariantCulture) ?? "-")}");
            tx.Commit();
        }
        catch
        {
            tx.Rollback();
            throw;
        }
    }

    private string ExecuteReplacement(
        DbConnection connection, DbTransaction tx, string company, long claimId,
        WarrantyRecord warranty, string replacementSerialNo, long warehouseId,
        DateOnly decisionDate, string actor)
    {
        if (string.Equals(replacementSerialNo, warranty.SerialNo, StringComparison.OrdinalIgnoreCase))
            throw InvalidClaim(claimId, "The replacement cannot be the claimed serial itself.");

        // Warehouse must be a live warehouse of THIS company.
        using (var cmd = Command(connection, tx, $"""
            SELECT COUNT(*) FROM warehouses
            WHERE company_id = @c AND warehouse_id = @w
              AND is_active = {(IsPg ? "TRUE" : "1")} AND {NotDeleted}
            """))
        {
            Add(cmd, "@c", company);
            Add(cmd, "@w", warehouseId);
            if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                throw InvalidClaim(claimId, $"Warehouse {warehouseId} is not an active warehouse of this company.");
        }

        // Replacement identity: same company + material, in stock at
        // the chosen warehouse. The stock engine re-checks status and
        // warehouse when it issues, inside this same transaction.
        long replacementSerialId;
        using (var cmd = Command(connection, tx, $"""
            SELECT serial_id, status, current_warehouse_id FROM stock_serials
            WHERE company_id = @c AND material_id = @m AND serial_no = @serial AND {NotDeleted}
            {(IsPg ? "FOR UPDATE" : string.Empty)}
            """))
        {
            Add(cmd, "@c", company);
            Add(cmd, "@m", warranty.MaterialId);
            Add(cmd, "@serial", replacementSerialNo);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                throw InvalidClaim(claimId,
                    $"Replacement serial '{replacementSerialNo}' was not found for material '{warranty.MaterialCode}' in this company.");
            replacementSerialId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            var status = Text(reader, 1) ?? string.Empty;
            var currentWarehouse = reader.IsDBNull(2) ? (long?)null
                : Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture);
            if (!string.Equals(status, "InStock", StringComparison.OrdinalIgnoreCase)
                || currentWarehouse != warehouseId)
                throw InvalidClaim(claimId,
                    $"Replacement serial '{replacementSerialNo}' is {status} and is not in stock at warehouse {warehouseId}.");
        }
        if (replacementSerialId == warranty.SerialId)
            throw InvalidClaim(claimId, "The replacement cannot be the claimed serial itself.");

        var (companyGuid, currency) = ResolveCompanyForGl(connection, tx, company, claimId);
        var (inventoryAccount, expenseAccount) = MaterialAccounts(
            connection, tx, company, companyGuid, warranty.MaterialId);

        var docNo = $"WARR-{claimId}";
        var movement = StockValuationEngine.Apply(connection, tx, _provider,
            new StockMovementRequest(
                company, warehouseId, warranty.MaterialId,
                decisionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                "WARR", docNo, QtyIn: 0m, QtyOut: 1m,
                Note: $"Warranty claim {claimId} replacement for serial {warranty.SerialNo}",
                Serials: new[] { new SerialSelection(replacementSerialNo) },
                PartyId: warranty.PartyId, Actor: actor));
        var cost = decimal.Round(Math.Abs(movement.CostAmount), 2, MidpointRounding.AwayFromZero);
        if (cost <= 0m)
            throw InvalidClaim(claimId,
                "The replacement unit carries no stock cost; value the material before approving a replacement.");
        // Bins move with stock on every other issue path; the
        // replacement is no exception (same transaction).
        WarehouseBins.ApplyPostingLineAsync(connection, tx, _provider,
            company, warehouseId, warranty.MaterialId, 1m, inbound: false,
            docNo, actor).GetAwaiter().GetResult();

        var journal = GlPosting.PostInTransaction(connection, tx, _provider,
            new GlDocumentRequest(companyGuid, decisionDate,
                $"Warranty replacement claim {claimId}: serial {warranty.SerialNo} replaced by {replacementSerialNo}",
                "WARR", claimId.ToString(CultureInfo.InvariantCulture), docNo,
                currency, 1m,
                new[]
                {
                    new GlLineRequest(expenseAccount, cost, 0m, null,
                        $"Warranty claim {claimId} replacement cost"),
                    new GlLineRequest(inventoryAccount, 0m, cost, null,
                        $"Warranty claim {claimId} replacement stock")
                }),
            actor);

        // Remaining cover transfers to the replacement: same expiry as
        // the claimed unit, never a fresh full term. An existing live
        // warranty row for that serial is left untouched (unique key).
        using (var cmd = Command(connection, tx, """
            INSERT INTO swa_warranties (company_id, serial_id, serial_no, material_id, material_code,
                party_id, party_name, source_doc_kind, source_doc_id, source_doc_no,
                sale_date, warranty_months, expiry_date, status, terms, created_by)
            VALUES (@c, @serial, @serialNo, @material, @code, @party, @partyName,
                'WARR', @claim, @docNo, @sale, @months, @expiry, 'Active', @terms, @user)
            ON CONFLICT (company_id, serial_id) DO NOTHING
            """))
        {
            Add(cmd, "@c", company);
            Add(cmd, "@serial", replacementSerialId);
            Add(cmd, "@serialNo", replacementSerialNo);
            Add(cmd, "@material", warranty.MaterialId);
            Add(cmd, "@code", warranty.MaterialCode);
            Add(cmd, "@party", (object?)warranty.PartyId ?? DBNull.Value);
            Add(cmd, "@partyName", warranty.PartyName);
            Add(cmd, "@claim", claimId);
            Add(cmd, "@docNo", docNo);
            Add(cmd, "@sale", decisionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(cmd, "@months", warranty.WarrantyMonths);
            Add(cmd, "@expiry", warranty.ExpiryDate);
            Add(cmd, "@terms", (object?)warranty.Terms ?? DBNull.Value);
            Add(cmd, "@user", actor);
            cmd.ExecuteNonQuery();
        }
        return journal.JournalEntryId.ToString("D");
    }

    private (string JournalEntryId, decimal TotalCost) ExecuteRepair(
        DbConnection connection, DbTransaction tx, string company, long claimId,
        WarrantyRecord warranty, decimal externalCost, string? creditAccount,
        IReadOnlyList<WarrantyRepairPart> parts, DateOnly decisionDate, string actor)
    {
        var (companyGuid, currency) = ResolveCompanyForGl(connection, tx, company, claimId);
        var (_, expenseAccount) = MaterialAccounts(
            connection, tx, company, companyGuid, warranty.MaterialId);
        if (externalCost > 0m)
        {
            if (GlPosting.TryResolveAccount(connection, tx, _provider, companyGuid, creditAccount!) is null)
                throw InvalidClaim(claimId,
                    $"Repair credit account '{creditAccount}' is missing, inactive, deleted, or not postable for this company.");
            if (string.Equals(creditAccount, expenseAccount, StringComparison.OrdinalIgnoreCase))
                throw InvalidClaim(claimId, "The repair credit account cannot be the warranty expense account itself.");
        }

        // Parts leave stock first (valuation + bins, this transaction);
        // a service / non-stock "part" is refused — it has no stock to
        // issue and belongs in the external repair cost instead.
        var docNo = $"WARR-{claimId}";
        var inventoryCredits = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        decimal partsCost = 0m;
        foreach (var part in parts)
        {
            string? itemType = null, materialCode = null, materialName = null;
            bool isStocked = false, isService = false, found = false;
            using (var cmd = Command(connection, tx, $"""
                SELECT is_stocked, is_service, item_type, COALESCE(code, ''), COALESCE(name, '') FROM materials
                WHERE company_id = @c AND material_id = @m AND {NotDeleted}
                """))
            {
                Add(cmd, "@c", company);
                Add(cmd, "@m", part.MaterialId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    found = true;
                    isStocked = !reader.IsDBNull(0) && Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture);
                    isService = !reader.IsDBNull(1) && Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
                    itemType = reader.IsDBNull(2) ? null : reader.GetValue(2)?.ToString();
                    materialCode = Text(reader, 3);
                    materialName = Text(reader, 4);
                }
            }
            if (!found)
                throw InvalidClaim(claimId, $"Repair part material {part.MaterialId} does not exist for this company.");
            if (!isStocked || isService
                || string.Equals(itemType, "Service", StringComparison.OrdinalIgnoreCase))
                throw InvalidClaim(claimId,
                    $"Repair part material {part.MaterialId} is a service / non-stock material and cannot be issued from stock; book it as external repair cost.");
            using (var cmd = Command(connection, tx, $"""
                SELECT COUNT(*) FROM warehouses
                WHERE company_id = @c AND warehouse_id = @w
                  AND is_active = {(IsPg ? "TRUE" : "1")} AND {NotDeleted}
                """))
            {
                Add(cmd, "@c", company);
                Add(cmd, "@w", part.WarehouseId);
                if (Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                    throw InvalidClaim(claimId, $"Warehouse {part.WarehouseId} is not an active warehouse of this company.");
            }
            var movement = StockValuationEngine.Apply(connection, tx, _provider,
                new StockMovementRequest(
                    company, part.WarehouseId, part.MaterialId,
                    decisionDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    "WARR", docNo, QtyIn: 0m, QtyOut: part.Qty,
                    Note: $"Warranty claim {claimId} repair part for serial {warranty.SerialNo}",
                    Serials: string.IsNullOrWhiteSpace(part.SerialNo)
                        ? null : new[] { new SerialSelection(part.SerialNo.Trim()) },
                    PartyId: warranty.PartyId, Actor: actor));
            var partCost = decimal.Round(Math.Abs(movement.CostAmount), 2, MidpointRounding.AwayFromZero);
            if (partCost <= 0m)
                throw InvalidClaim(claimId,
                    $"Repair part material {part.MaterialId} carries no stock cost; value the material before approving the repair.");
            WarehouseBins.ApplyPostingLineAsync(connection, tx, _provider,
                company, part.WarehouseId, part.MaterialId, part.Qty, inbound: false,
                docNo, actor).GetAwaiter().GetResult();
            var (partInventory, _) = MaterialAccounts(connection, tx, company, companyGuid, part.MaterialId);
            inventoryCredits[partInventory] = inventoryCredits.GetValueOrDefault(partInventory) + partCost;
            partsCost += partCost;
            // Persist the issued part line (migration 186) in the same
            // transaction as the stock issue and the journal, so the
            // claim register proves exactly what left stock.
            if (!PartyLedger.TableExists(connection, tx, _provider, "swa_warranty_claim_parts"))
                throw InvalidClaim(claimId,
                    "Warranty repair parts require migration 186; the claim was not decided.");
            using (var cmd = Command(connection, tx, """
                INSERT INTO swa_warranty_claim_parts
                    (company_id, claim_id, material_id, material_code, material_name,
                     warehouse_id, qty, serial_no, unit_cost, total_cost, created_by)
                VALUES (@c, @claim, @material, @code, @name, @warehouse, @qty,
                        @serial, @unitCost, @totalCost, @actor)
                """))
            {
                Add(cmd, "@c", company);
                Add(cmd, "@claim", claimId);
                Add(cmd, "@material", part.MaterialId);
                Add(cmd, "@code", materialCode ?? string.Empty);
                Add(cmd, "@name", materialName ?? string.Empty);
                Add(cmd, "@warehouse", part.WarehouseId);
                Add(cmd, "@qty", part.Qty);
                Add(cmd, "@serial", (object?)NullIfBlank(part.SerialNo) ?? DBNull.Value);
                Add(cmd, "@unitCost", part.Qty == 0m ? 0m
                    : decimal.Round(partCost / part.Qty, 4, MidpointRounding.AwayFromZero));
                Add(cmd, "@totalCost", partCost);
                Add(cmd, "@actor", actor);
                cmd.ExecuteNonQuery();
            }
        }

        var total = externalCost + partsCost;
        var lines = new List<GlLineRequest>
        {
            new(expenseAccount, total, 0m, null, $"Warranty claim {claimId} repair cost")
        };
        foreach (var (account, amount) in inventoryCredits)
            lines.Add(new GlLineRequest(account, 0m, amount, null,
                $"Warranty claim {claimId} repair parts stock"));
        if (externalCost > 0m)
            lines.Add(new GlLineRequest(creditAccount!, 0m, externalCost, null,
                $"Warranty claim {claimId} repair payable"));
        var journal = GlPosting.PostInTransaction(connection, tx, _provider,
            new GlDocumentRequest(companyGuid, decisionDate,
                $"Warranty repair claim {claimId}: serial {warranty.SerialNo}",
                "WARR", claimId.ToString(CultureInfo.InvariantCulture), docNo,
                currency, 1m, lines),
            actor);
        return (journal.JournalEntryId.ToString("D"), total);
    }

    /// <summary>Company Guid + base currency for GL posting, resolved
    /// from the companies registry by code or Guid text. Execution
    /// refuses to guess either value.</summary>
    private (Guid CompanyGuid, string Currency) ResolveCompanyForGl(
        DbConnection connection, DbTransaction tx, string company, long claimId)
    {
        using var cmd = Command(connection, tx, """
            SELECT company_id, currency_code FROM companies
            WHERE company_code = @c OR CAST(company_id AS TEXT) = @c
            LIMIT 1
            """);
        Add(cmd, "@c", company);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()
            || !Guid.TryParse(Text(reader, 0), out var guid) || guid == Guid.Empty)
            throw InvalidClaim(claimId, "The company could not be resolved for warranty GL posting.");
        var currency = Text(reader, 1)?.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(currency) || currency.Length != 3)
            throw InvalidClaim(claimId, "The company base currency is not configured for warranty GL posting.");
        return (guid, currency);
    }

    /// <summary>The material's inventory / COGS accounts (acc_inventory
    /// / acc_cogs) when they resolve to postable chart accounts, else
    /// the canonical Inventory 1203 / COGS 401 fallbacks every stock
    /// posting uses. A configured-but-unpostable code falls back rather
    /// than stranding the claim, matching the manufacturing pattern.</summary>
    private (string Inventory, string Expense) MaterialAccounts(
        DbConnection connection, DbTransaction tx, string company, Guid companyGuid, long materialId)
    {
        string? accInventory = null, accCogs = null;
        using (var cmd = Command(connection, tx, $"""
            SELECT acc_inventory, acc_cogs FROM materials
            WHERE company_id = @c AND material_id = @m AND {NotDeleted}
            LIMIT 1
            """))
        {
            Add(cmd, "@c", company);
            Add(cmd, "@m", materialId);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                accInventory = NullIfBlank(Text(reader, 0));
                accCogs = NullIfBlank(Text(reader, 1));
            }
        }
        string Pick(string? configured, string fallback)
            => configured is not null
               && GlPosting.TryResolveAccount(connection, tx, _provider, companyGuid, configured) is not null
                ? configured
                : fallback;
        return (Pick(accInventory, GlAccounts.Inventory), Pick(accCogs, GlAccounts.Cogs));
    }

    private static AppError InvalidClaim(long claimId, string message)
        => new(ErrorCodes.WarrantyClaimInvalid, message,
            claimId.ToString(CultureInfo.InvariantCulture));

    private static DbCommand Command(DbConnection connection, DbTransaction tx, string sql)
    {
        var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        return cmd;
    }

    // ------------------------------------------------------------------
    // Helpers
    // ------------------------------------------------------------------
    private WarrantyRecord? FindBySerial(DbConnection connection, DbTransaction tx, string companyId, long serialId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT warranty_id, serial_id, serial_no, material_id, material_code, party_id, party_name,
                   source_doc_kind, source_doc_id, source_doc_no, sale_date, warranty_months, expiry_date, status, terms
            FROM swa_warranties WHERE company_id = @c AND serial_id = @serial AND {NotDeleted}
            """;
        Add(cmd, "@c", companyId.Trim());
        Add(cmd, "@serial", serialId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadWarranty(reader) : null;
    }

    private WarrantyRecord? LoadWarranty(DbConnection connection, DbTransaction tx, string companyId, long warrantyId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT warranty_id, serial_id, serial_no, material_id, material_code, party_id, party_name,
                   source_doc_kind, source_doc_id, source_doc_no, sale_date, warranty_months, expiry_date, status, terms
            FROM swa_warranties WHERE company_id = @c AND warranty_id = @id AND {NotDeleted}
            {(IsPg ? "FOR UPDATE" : string.Empty)}
            """;
        Add(cmd, "@c", companyId.Trim());
        Add(cmd, "@id", warrantyId);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadWarranty(reader) : null;
    }

    private void StampExpired(DbConnection connection, DbTransaction tx, string companyId, long warrantyId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            UPDATE swa_warranties SET status = 'Expired', updated_at = {NowExpr}
            WHERE company_id = @c AND warranty_id = @id AND status = 'Active' AND {NotDeleted}
            """;
        Add(cmd, "@c", companyId.Trim());
        Add(cmd, "@id", warrantyId);
        cmd.ExecuteNonQuery();
    }

    private static WarrantyRecord ReadWarranty(DbDataReader reader) => new(
        Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
        Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
        Text(reader, 2) ?? string.Empty,
        Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
        Text(reader, 4) ?? string.Empty,
        reader.IsDBNull(5) ? null : Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture),
        Text(reader, 6) ?? string.Empty,
        Text(reader, 7) ?? string.Empty,
        reader.IsDBNull(8) ? null : Convert.ToInt64(reader.GetValue(8), CultureInfo.InvariantCulture),
        Text(reader, 9) ?? string.Empty,
        DatePart(Text(reader, 10)) ?? string.Empty,
        Convert.ToInt32(reader.GetValue(11), CultureInfo.InvariantCulture),
        DatePart(Text(reader, 12)) ?? string.Empty,
        Text(reader, 13) ?? WarrantyStatuses.Active,
        Text(reader, 14));

    private static WarrantyClaimRecord ReadClaim(DbDataReader reader) => new(
        Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
        Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
        DatePart(Text(reader, 2)) ?? string.Empty,
        Text(reader, 3) ?? string.Empty,
        Text(reader, 4) ?? WarrantyClaimDecisions.Pending,
        Text(reader, 5),
        Text(reader, 6),
        Text(reader, 7),
        Text(reader, 8),
        reader.IsDBNull(9) ? null : Convert.ToInt64(reader.GetValue(9), CultureInfo.InvariantCulture),
        Text(reader, 10),
        reader.IsDBNull(11) ? null : Convert.ToInt64(reader.GetValue(11), CultureInfo.InvariantCulture),
        Text(reader, 12),
        reader.IsDBNull(13) ? 0m : Convert.ToDecimal(reader.GetValue(13), CultureInfo.InvariantCulture));

    /// <summary>The company's Guid key from the companies registry
    /// (the SrtRepo.ResolveGuidKey pattern); falls back to the code
    /// itself when the registry has no row.</summary>
    private string ResolveGuidKey(DbConnection connection, DbTransaction tx, string companyCode)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT company_id FROM companies WHERE company_code = @code LIMIT 1";
        Add(cmd, "@code", companyCode);
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? companyCode : Convert.ToString(value, CultureInfo.InvariantCulture) ?? companyCode;
    }

    private static string Expiry(string saleDate, int months)
    {
        var sale = ParseDay(saleDate, nameof(saleDate));
        return sale.AddMonths(months).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    private static DateOnly ParseDay(string? value, string paramName)
    {
        var part = DatePart(value);
        if (part is null || !DateOnly.TryParseExact(part, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
            throw new ArgumentException($"A valid date (yyyy-MM-dd) is required; got '{value}'.", paramName);
        return day;
    }

    /// <summary>The date part of a stored timestamp ('yyyy-MM-dd' or
    /// 'yyyy-MM-dd HH:mm:ss' / ISO), or null when blank.</summary>
    private static string? DatePart(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var trimmed = value.Trim();
        return trimmed.Length >= 10 ? trimmed[..10] : trimmed;
    }

    private static string? Text(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static string? Text(object? value)
        => value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static void RequireUser(string userId)
    {
        if (string.IsNullOrWhiteSpace(userId))
            throw new ArgumentException("User is required.", nameof(userId));
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgresql" or "postgres" or "npgsql" => "PostgreSQL",
        _ => provider.Trim()
    };
}
