using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Infrastructure;

/// <summary>
/// Provider-neutral BOM master persistence + explosion (migration 058):
/// parameterized SQL only, company scoping on every statement,
/// single-transaction writes — the MfgOrderRepository conventions.
///
/// Explosion is multi-level and cycle-safe. A component that has an
/// active default BOM of its own is expanded recursively; the recursion
/// carries the chain of finished materials it is currently expanding,
/// and meeting one of them again is a cycle, refused with MFG-1001.
/// Quantities: each line contributes qty x (output factor) x
/// (1 + scrap%/100) in the line's own unit; the stock-facing BaseQty is
/// that quantity converted through UnitEquivalents (the ONE conversion
/// rule, Step 11). When a component is expanded, its requirement is
/// converted line-unit → base → the sub-BOM's output unit, so nested
/// batch sizes stay exact.
/// </summary>
public sealed class BomRepository : IBomRepository
{
    private readonly string _provider;
    private readonly string _connectionString;

    public BomRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    internal string Provider => _provider;
    internal string ConnectionString => _connectionString;

    private string NotDeleted => _provider == "PostgreSQL" ? "is_deleted = false" : "is_deleted = 0";
    private string BoolTrue => _provider == "PostgreSQL" ? "true" : "1";
    private string NowExpr => _provider == "PostgreSQL" ? "now()" : "datetime('now')";

    // ------------------------------------------------------------------
    // Queries
    // ------------------------------------------------------------------
    public async Task<IReadOnlyList<Bom>> GetAllAsync(string companyId, bool includeInactive = false, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var activeFilter = includeInactive ? string.Empty : $" AND is_active = {BoolTrue}";
        await using var command = CreateCommand(connection, null,
            $"SELECT id, material_code, material_name, version, is_active, is_default, output_qty, output_unit, notes FROM mfg_boms WHERE company_id = @company AND {NotDeleted}{activeFilter} ORDER BY material_code, version");
        Add(command, "@company", companyId.Trim());
        var result = new List<Bom>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                result.Add(ReadBom(reader));
        }
        foreach (var bom in result)
        {
            bom.Lines = await ReadLinesAsync(connection, bom.Id, cancellationToken).ConfigureAwait(false);
            bom.Operations = await ReadOperationsAsync(connection, bom.Id, cancellationToken).ConfigureAwait(false);
        }
        return result;
    }

    public async Task<Bom?> GetByIdAsync(string companyId, Guid bomId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await LoadBomAsync(connection, null, companyId, bomId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Bom?> GetDefaultForMaterialAsync(string companyId, string materialCode, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return await LoadDefaultBomAsync(connection, null, companyId, materialCode, cancellationToken).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------
    // Save / delete
    // ------------------------------------------------------------------
    public async Task SaveAsync(string companyId, Bom bom, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        ArgumentNullException.ThrowIfNull(bom);
        if (string.IsNullOrWhiteSpace(bom.MaterialCode))
            throw new InvalidOperationException("The BOM finished material code is required.");
        if (bom.OutputQty <= 0)
            throw new InvalidOperationException("The BOM output quantity must be greater than zero.");
        if (bom.Lines.Count == 0)
            throw new InvalidOperationException("A bill of materials requires at least one component line.");
        foreach (var line in bom.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.ComponentCode))
                throw new InvalidOperationException("Every BOM line requires a component code.");
            if (string.Equals(line.ComponentCode.Trim(), bom.MaterialCode.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new AppError(ErrorCodes.BomCycleDetected,
                    $"Bill of materials for '{bom.MaterialCode.Trim()}' references itself directly.", bom.MaterialCode.Trim());
            if (line.Qty <= 0)
                throw new InvalidOperationException($"Line quantity for '{line.ComponentCode}' must be greater than zero.");
            if (line.ScrapPct is < 0 or >= 100)
                throw new InvalidOperationException($"Scrap percentage for '{line.ComponentCode}' must be between 0 and 100.");
        }

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Every referenced material must exist in this company.
            _ = await ResolveMaterialIdAsync(connection, transaction, companyId, bom.MaterialCode, cancellationToken).ConfigureAwait(false);
            foreach (var line in bom.Lines)
                _ = await ResolveMaterialIdAsync(connection, transaction, companyId, line.ComponentCode, cancellationToken).ConfigureAwait(false);

            // Transitive cycle check against the CURRENT default-BOM
            // graph with this BOM applied: expanding the finished
            // material must never come back to it.
            await AssertNoCycleAsync(connection, transaction, companyId, bom, cancellationToken).ConfigureAwait(false);

            // Standard cost snapshot (P1 rolled): a component that is
            // itself manufactured carries its own BOM's ROLLED
            // standard (recursively, scrap-inclusive), not whatever
            // rate its stock happens to sit at; a purchased component
            // carries the valuation engine's current rate (balance
            // value / qty, else the card fallback chain).
            foreach (var line in bom.Lines)
                line.StandardUnitCost = await RolledLineRateAsync(
                    connection, transaction, companyId, line,
                    new HashSet<string>(StringComparer.OrdinalIgnoreCase) { bom.MaterialCode.Trim() },
                    cancellationToken).ConfigureAwait(false);

            if (bom.Id == Guid.Empty) bom.Id = Guid.NewGuid();
            var existingBom = await LoadBomAsync(connection, transaction, companyId, bom.Id, cancellationToken).ConfigureAwait(false);
            var exists = existingBom is not null;
            var forkedFromVersion = 0;
            if (existingBom is not null)
            {
                // P1: a BOM version is history once it is active,
                // default, or referenced by a manufacturing order.
                // Editing its recipe (material/output/lines/routing)
                // forks a NEW version row; the old version stays
                // exactly as the orders that used it saw it. Only an
                // unreferenced inactive draft may be edited in place,
                // and metadata-only changes (name/notes/active/
                // default) never fork. The version number itself is
                // never rewritten in place.
                var referenced = await ScalarExistsAsync(connection, transaction,
                    $"SELECT COUNT(*) FROM mfg_orders WHERE company_id = @company AND bom_id = @id AND {NotDeleted}",
                    ("@company", companyId.Trim()), ("@id", FormatGuid(bom.Id))).ConfigureAwait(false);
                if (BomContentChanged(existingBom, bom)
                    && (referenced || existingBom.IsActive || existingBom.IsDefault))
                {
                    forkedFromVersion = existingBom.Version;
                    bom.Id = Guid.NewGuid();
                    foreach (var line in bom.Lines) line.Id = Guid.NewGuid();
                    foreach (var operation in bom.Operations) operation.Id = Guid.NewGuid();
                    await using var maxVersion = CreateCommand(connection, transaction,
                        $"SELECT COALESCE(MAX(version), 0) + 1 FROM mfg_boms WHERE company_id = @company AND material_code = @material AND {NotDeleted}");
                    Add(maxVersion, "@company", companyId.Trim());
                    Add(maxVersion, "@material", bom.MaterialCode.Trim());
                    bom.Version = Convert.ToInt32(
                        await maxVersion.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                        CultureInfo.InvariantCulture);
                    exists = false;
                }
                else
                {
                    bom.Version = existingBom.Version;
                }
            }

            if (bom.IsDefault)
            {
                await using var clear = CreateCommand(connection, transaction,
                    $"UPDATE mfg_boms SET is_default = {(_provider == "PostgreSQL" ? "false" : "0")}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND material_code = @material AND id <> @id AND {NotDeleted}");
                Add(clear, "@user", userId);
                Add(clear, "@company", companyId.Trim());
                Add(clear, "@material", bom.MaterialCode.Trim());
                Add(clear, "@id", FormatGuid(bom.Id));
                await clear.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            if (!exists)
            {
                await using var insert = CreateCommand(connection, transaction,
                    "INSERT INTO mfg_boms (id, company_id, material_code, material_name, version, is_active, is_default, output_qty, output_unit, notes, created_by) VALUES (@id, @company, @material, @materialName, @version, @active, @isDefault, @outputQty, @outputUnit, @notes, @user)");
                BindBom(insert, companyId, bom, userId);
                await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await using var update = CreateCommand(connection, transaction,
                    $"UPDATE mfg_boms SET material_code = @material, material_name = @materialName, version = @version, is_active = @active, is_default = @isDefault, output_qty = @outputQty, output_unit = @outputUnit, notes = @notes, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
                BindBom(update, companyId, bom, userId);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Bill of materials could not be updated (missing or deleted).");
                await using var deleteLines = CreateCommand(connection, transaction,
                    "DELETE FROM mfg_bom_lines WHERE bom_id = @id");
                Add(deleteLines, "@id", FormatGuid(bom.Id));
                await deleteLines.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                await using var deleteOps = CreateCommand(connection, transaction,
                    "DELETE FROM mfg_bom_operations WHERE bom_id = @id");
                Add(deleteOps, "@id", FormatGuid(bom.Id));
                await deleteOps.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var lineNo = 0;
            foreach (var line in bom.Lines)
            {
                line.BomId = bom.Id;
                line.LineNo = ++lineNo;
                if (line.Id == Guid.Empty) line.Id = Guid.NewGuid();
                await using var insertLine = CreateCommand(connection, transaction,
                    "INSERT INTO mfg_bom_lines (id, bom_id, line_no, component_code, component_name, qty, unit_code, scrap_pct, warehouse_code, standard_unit_cost) VALUES (@id, @bom, @lineNo, @component, @componentName, @qty, @unit, @scrap, @warehouse, @std)");
                Add(insertLine, "@id", FormatGuid(line.Id));
                Add(insertLine, "@bom", FormatGuid(bom.Id));
                Add(insertLine, "@lineNo", line.LineNo);
                Add(insertLine, "@component", line.ComponentCode.Trim());
                Add(insertLine, "@componentName", (object?)NullIfBlank(line.ComponentName) ?? DBNull.Value);
                Add(insertLine, "@qty", line.Qty);
                Add(insertLine, "@unit", (object?)NullIfBlank(line.UnitCode) ?? DBNull.Value);
                Add(insertLine, "@scrap", line.ScrapPct);
                Add(insertLine, "@warehouse", (object?)NullIfBlank(line.WarehouseCode) ?? DBNull.Value);
                Add(insertLine, "@std", line.StandardUnitCost);
                await insertLine.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // Routing steps (migration 147): resolved by work-center
            // code; an unknown code is refused with MFG-1007 so a BOM
            // can never carry a routing that cannot execute.
            var stepNo = 0;
            foreach (var operation in bom.Operations.OrderBy(o => o.StepNo))
            {
                if (string.IsNullOrWhiteSpace(operation.OperationName))
                    throw new InvalidOperationException("Every BOM operation requires a name.");
                if (operation.SetupMinutes < 0 || operation.RunMinutesPerUnit < 0)
                    throw new InvalidOperationException($"Operation minutes for '{operation.OperationName.Trim()}' cannot be negative.");
                var workCenter = await ResolveWorkCenterAsync(connection, transaction, companyId, operation, cancellationToken).ConfigureAwait(false);
                operation.BomId = bom.Id;
                operation.StepNo = ++stepNo;
                operation.WorkCenterId = workCenter.Id;
                operation.WorkCenterCode = workCenter.Code;
                operation.WorkCenterName = workCenter.Name;
                operation.HourlyRate = workCenter.HourlyRate;
                if (operation.Id == Guid.Empty) operation.Id = Guid.NewGuid();
                await using var insertOp = CreateCommand(connection, transaction,
                    "INSERT INTO mfg_bom_operations (id, bom_id, step_no, work_center_id, operation_name, setup_minutes, run_minutes_per_unit, notes) VALUES (@id, @bom, @step, @wc, @name, @setup, @run, @notes)");
                Add(insertOp, "@id", FormatGuid(operation.Id));
                Add(insertOp, "@bom", FormatGuid(bom.Id));
                Add(insertOp, "@step", operation.StepNo);
                Add(insertOp, "@wc", FormatGuid(operation.WorkCenterId));
                Add(insertOp, "@name", operation.OperationName.Trim());
                Add(insertOp, "@setup", operation.SetupMinutes);
                Add(insertOp, "@run", operation.RunMinutesPerUnit);
                Add(insertOp, "@notes", (object?)NullIfBlank(operation.Notes) ?? DBNull.Value);
                await insertOp.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            // P1 standard-cost roll: the default active BOM's rolled
            // unit standard becomes the finished material's
            // standard_cost (per BASE unit), so standard-cost
            // valuation and variance reporting price from the recipe
            // instead of a stale card value nobody maintained.
            if (bom.IsDefault && bom.IsActive && bom.StandardUnitCost > 0m)
            {
                var finishedId = await ResolveMaterialIdAsync(connection, transaction, companyId, bom.MaterialCode, cancellationToken).ConfigureAwait(false);
                var outputEquivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, finishedId, bom.OutputUnit, cancellationToken).ConfigureAwait(false);
                var perBase = outputEquivalent > 0m
                    ? decimal.Round(bom.StandardUnitCost / outputEquivalent, 4, MidpointRounding.AwayFromZero)
                    : bom.StandardUnitCost;
                await using var roll = CreateCommand(connection, transaction,
                    $"UPDATE materials SET standard_cost = @cost WHERE company_id = @company AND material_id = @id AND {NotDeleted}");
                Add(roll, "@cost", perBase);
                Add(roll, "@company", companyId.Trim());
                Add(roll, "@id", finishedId);
                await roll.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            await AuditTx.WriteAsync(connection, transaction, _provider,
                companyId, userId, "BOM_SAVED",
                $"material={bom.MaterialCode.Trim()}; version={bom.Version}; forked_from={(forkedFromVersion > 0 ? forkedFromVersion.ToString(CultureInfo.InvariantCulture) : "-")}; default={bom.IsDefault}; active={bom.IsActive}; standard_unit_cost={bom.StandardUnitCost.ToString(CultureInfo.InvariantCulture)}",
                cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Recipe identity comparison for the version-fork rule:
    /// material, output quantity/unit, component lines and routing
    /// steps. Names, notes and active/default flags are metadata.</summary>
    private static bool BomContentChanged(Bom existing, Bom candidate)
    {
        if (!string.Equals(existing.MaterialCode.Trim(), candidate.MaterialCode.Trim(), StringComparison.OrdinalIgnoreCase)
            || existing.OutputQty != candidate.OutputQty
            || !string.Equals((existing.OutputUnit ?? string.Empty).Trim(), (candidate.OutputUnit ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
            || existing.Lines.Count != candidate.Lines.Count
            || existing.Operations.Count != candidate.Operations.Count)
            return true;
        var oldLines = existing.Lines.OrderBy(l => l.LineNo).ToList();
        for (var i = 0; i < oldLines.Count; i++)
        {
            var a = oldLines[i];
            var b = candidate.Lines[i];
            if (!string.Equals(a.ComponentCode.Trim(), b.ComponentCode.Trim(), StringComparison.OrdinalIgnoreCase)
                || a.Qty != b.Qty || a.ScrapPct != b.ScrapPct
                || !string.Equals((a.UnitCode ?? string.Empty).Trim(), (b.UnitCode ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)
                || !string.Equals((a.WarehouseCode ?? string.Empty).Trim(), (b.WarehouseCode ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        var oldOps = existing.Operations.OrderBy(o => o.StepNo).ToList();
        var newOps = candidate.Operations.OrderBy(o => o.StepNo).ToList();
        for (var i = 0; i < oldOps.Count; i++)
        {
            var a = oldOps[i];
            var b = newOps[i];
            if (!string.Equals(a.OperationName.Trim(), b.OperationName.Trim(), StringComparison.OrdinalIgnoreCase)
                || a.SetupMinutes != b.SetupMinutes
                || a.RunMinutesPerUnit != b.RunMinutesPerUnit
                || (b.WorkCenterId != Guid.Empty && a.WorkCenterId != b.WorkCenterId)
                || (b.WorkCenterId == Guid.Empty
                    && !string.Equals((a.WorkCenterCode ?? string.Empty).Trim(), (b.WorkCenterCode ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    /// <summary>P1 rolled standard rate per LINE unit for one BOM
    /// component: a manufactured component rolls its default BOM
    /// recursively (scrap-inclusive, plus routing cost); a purchased
    /// component uses the current valuation rate. Cycle-safe through
    /// the path set (the save-time cycle guard already refuses
    /// cycles; this is the belt to its braces).</summary>
    private async Task<decimal> RolledLineRateAsync(
        DbConnection connection, DbTransaction transaction, string companyId,
        BomLine line, HashSet<string> path, CancellationToken cancellationToken)
    {
        var materialId = await ResolveMaterialIdAsync(connection, transaction, companyId, line.ComponentCode, cancellationToken).ConfigureAwait(false);
        var equivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, materialId, line.UnitCode, cancellationToken).ConfigureAwait(false);
        var code = line.ComponentCode.Trim();
        if (!path.Contains(code))
        {
            var subBom = await LoadDefaultBomAsync(connection, transaction, companyId, code, cancellationToken).ConfigureAwait(false);
            if (subBom is not null && subBom.OutputQty > 0m)
            {
                path.Add(code);
                var batchCost = subBom.OperationBatchCost;
                foreach (var subLine in subBom.Lines)
                {
                    var subRate = await RolledLineRateAsync(connection, transaction, companyId, subLine, path, cancellationToken).ConfigureAwait(false);
                    batchCost += decimal.Round(subLine.Qty * (1m + subLine.ScrapPct / 100m) * subRate, 4, MidpointRounding.AwayFromZero);
                }
                path.Remove(code);
                var perOutputUnit = batchCost / subBom.OutputQty;
                var outputEquivalent = await UnitEquivalents.ResolveAsync(connection, transaction, companyId, materialId, subBom.OutputUnit, cancellationToken).ConfigureAwait(false);
                var perBase = outputEquivalent > 0m ? perOutputUnit / outputEquivalent : perOutputUnit;
                return decimal.Round(perBase * equivalent, 4, MidpointRounding.AwayFromZero);
            }
        }
        var baseRate = await CurrentBaseRateAsync(connection, transaction, companyId, materialId, cancellationToken).ConfigureAwait(false);
        return decimal.Round(baseRate * equivalent, 4, MidpointRounding.AwayFromZero);
    }

    public async Task SoftDeleteAsync(string companyId, Guid bomId, string userId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        // P1: a version referenced by manufacturing orders is
        // production history — deactivate it, never delete it.
        await using (var referenced = CreateCommand(connection, null,
            $"SELECT COUNT(*) FROM mfg_orders WHERE company_id = @company AND bom_id = @id AND {NotDeleted}"))
        {
            Add(referenced, "@company", companyId.Trim());
            Add(referenced, "@id", FormatGuid(bomId));
            if (Convert.ToInt64(await referenced.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) > 0)
                throw new AppError(ErrorCodes.BomVersionInUse,
                    $"Bill of materials '{bomId:D}' is referenced by manufacturing orders and cannot be deleted.",
                    bomId.ToString("D"));
        }
        await using var command = CreateCommand(connection, null,
            $"UPDATE mfg_boms SET is_deleted = {BoolTrue}, is_active = {(_provider == "PostgreSQL" ? "false" : "0")}, updated_by = @user, updated_at = {NowExpr} WHERE company_id = @company AND id = @id AND {NotDeleted}");
        Add(command, "@user", userId);
        Add(command, "@company", companyId.Trim());
        Add(command, "@id", FormatGuid(bomId));
        if (await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
            throw new InvalidOperationException("Bill of materials was not found for this company.");
    }

    // ------------------------------------------------------------------
    // Explosion
    // ------------------------------------------------------------------
    public async Task<BomExplosion> ExplodeAsync(string companyId, Guid bomId, decimal outputQty, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        if (outputQty <= 0) throw new ArgumentException("Output quantity must be greater than zero.", nameof(outputQty));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        var bom = await LoadBomAsync(connection, null, companyId, bomId, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.BomNotFoundOrInactive,
                $"Bill of materials '{bomId:D}' was not found for this company.", bomId.ToString("D"));
        if (!bom.IsActive)
            throw new AppError(ErrorCodes.BomNotFoundOrInactive,
                $"Bill of materials for '{bom.MaterialCode}' version {bom.Version} is not active.", bom.MaterialCode);
        var acc = new Dictionary<(string Code, string? Warehouse, decimal Std, string? Unit), (string? Name, decimal Qty, decimal BaseQty, int Level)>();
        var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { bom.MaterialCode.Trim() };
        await ExplodeIntoAsync(connection, companyId, bom, outputQty, level: 0, path, acc, cancellationToken).ConfigureAwait(false);
        var requirements = acc
            .Select(kv => new BomRequirement(kv.Key.Code, kv.Value.Name, decimal.Round(kv.Value.Qty, 4), kv.Key.Unit,
                decimal.Round(kv.Value.BaseQty, 4), kv.Key.Std, kv.Key.Warehouse, kv.Value.Level))
            .OrderBy(r => r.Level).ThenBy(r => r.MaterialCode, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new BomExplosion(bom.Id, bom.MaterialCode, bom.Version, outputQty, requirements);
    }

    public async Task<BomExplosion> ExplodeForMaterialAsync(string companyId, string materialCode, decimal outputQty, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        var bom = await GetDefaultForMaterialAsync(companyId, materialCode, cancellationToken).ConfigureAwait(false)
            ?? throw new AppError(ErrorCodes.BomNotFoundOrInactive,
                $"Material '{materialCode.Trim()}' has no active bill of materials.", materialCode.Trim());
        return await ExplodeAsync(companyId, bom.Id, outputQty, cancellationToken).ConfigureAwait(false);
    }

    private async Task ExplodeIntoAsync(
        DbConnection connection, string companyId, Bom bom, decimal outputQtyInBomUnit, int level,
        HashSet<string> path,
        Dictionary<(string Code, string? Warehouse, decimal Std, string? Unit), (string? Name, decimal Qty, decimal BaseQty, int Level)> acc,
        CancellationToken cancellationToken)
    {
        var factor = outputQtyInBomUnit / bom.OutputQty;
        foreach (var line in bom.Lines)
        {
            var requiredDisplay = line.Qty * factor * (1m + line.ScrapPct / 100m);
            var componentCode = line.ComponentCode.Trim();
            var subBom = await LoadDefaultBomAsync(connection, null, companyId, componentCode, cancellationToken).ConfigureAwait(false);
            if (subBom is not null)
            {
                if (path.Contains(componentCode))
                    throw new AppError(ErrorCodes.BomCycleDetected,
                        $"Bill of materials for '{bom.MaterialCode}' references '{componentCode}', which (transitively) produces a material already on the explosion path.",
                        bom.MaterialCode);
                var materialId = await ResolveMaterialIdAsync(connection, null, companyId, componentCode, cancellationToken).ConfigureAwait(false);
                var lineEquivalent = await UnitEquivalents.ResolveAsync(connection, null, companyId, materialId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                var baseQty = requiredDisplay * lineEquivalent;
                var outputEquivalent = await UnitEquivalents.ResolveAsync(connection, null, companyId, materialId, subBom.OutputUnit, cancellationToken).ConfigureAwait(false);
                var subOutputQty = outputEquivalent == 0m ? baseQty : baseQty / outputEquivalent;
                path.Add(componentCode);
                await ExplodeIntoAsync(connection, companyId, subBom, subOutputQty, level + 1, path, acc, cancellationToken).ConfigureAwait(false);
                path.Remove(componentCode);
            }
            else
            {
                var materialId = await ResolveMaterialIdAsync(connection, null, companyId, componentCode, cancellationToken).ConfigureAwait(false);
                var equivalent = await UnitEquivalents.ResolveAsync(connection, null, companyId, materialId, line.UnitCode, cancellationToken).ConfigureAwait(false);
                var baseQty = requiredDisplay * equivalent;
                var key = (componentCode, NullIfBlank(line.WarehouseCode), line.StandardUnitCost, NullIfBlank(line.UnitCode));
                if (acc.TryGetValue(key, out var existing))
                    acc[key] = (existing.Name, existing.Qty + requiredDisplay, existing.BaseQty + baseQty, Math.Min(existing.Level, level));
                else
                    acc[key] = (line.ComponentName, requiredDisplay, baseQty, level);
            }
        }
    }

    /// <summary>Save-time transitive cycle guard: with the candidate BOM
    /// applied as its material's default, expanding the material must
    /// never return to it. Uses the same default-BOM graph explosion
    /// walks; other materials' saved BOMs are read as-is.</summary>
    private async Task AssertNoCycleAsync(DbConnection connection, DbTransaction transaction, string companyId, Bom candidate, CancellationToken cancellationToken)
    {
        var target = candidate.MaterialCode.Trim();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var stack = new Stack<string>();
        foreach (var line in candidate.Lines) stack.Push(line.ComponentCode.Trim());
        while (stack.Count > 0)
        {
            var code = stack.Pop();
            if (string.Equals(code, target, StringComparison.OrdinalIgnoreCase))
                throw new AppError(ErrorCodes.BomCycleDetected,
                    $"Bill of materials for '{target}' references itself through '{code}'.", target);
            if (!visited.Add(code)) continue;
            var sub = await LoadDefaultBomAsync(connection, transaction, companyId, code, cancellationToken).ConfigureAwait(false);
            if (sub is null) continue;
            // If the sub-BOM IS the candidate being saved (same material
            // re-saved), its lines are the candidate's lines.
            var lines = sub.MaterialCode.Equals(target, StringComparison.OrdinalIgnoreCase) ? candidate.Lines : sub.Lines;
            foreach (var line in lines) stack.Push(line.ComponentCode.Trim());
        }
    }

    // ------------------------------------------------------------------
    // Pickers
    // ------------------------------------------------------------------
    public async Task<IReadOnlyList<MfgMaterialOption>> GetMaterialOptionsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT m.material_id, m.code, COALESCE(NULLIF(m.name, ''), m.code), m.unit1, m.avg_cost, m.standard_cost, m.last_purchase_cost FROM materials m WHERE m.company_id = @company AND m.{NotDeleted} ORDER BY m.code");
        Add(command, "@company", companyId.Trim());
        var result = new List<MfgMaterialOption>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var materialId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
            var avg = ReadDecimal(reader, 4);
            var std = ReadDecimal(reader, 5);
            var last = ReadDecimal(reader, 6);
            result.Add(new MfgMaterialOption(
                ReadString(reader, 1) ?? string.Empty, ReadString(reader, 2), ReadString(reader, 3),
                avg > 0 ? avg : std > 0 ? std : last, materialId));
        }
        return result;
    }

    public async Task<IReadOnlyList<MfgWarehouseOption>> GetWarehouseOptionsAsync(string companyId, CancellationToken cancellationToken = default)
    {
        RequireCompany(companyId);
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = CreateCommand(connection, null,
            $"SELECT warehouse_id, CAST(warehouse_code AS TEXT), COALESCE(NULLIF(warehouse_name_en, ''), warehouse_name_ar) FROM warehouses WHERE company_id = @company AND {NotDeleted} ORDER BY warehouse_id");
        Add(command, "@company", companyId.Trim());
        var result = new List<MfgWarehouseOption>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            result.Add(new MfgWarehouseOption(
                Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                ReadString(reader, 1) ?? string.Empty, ReadString(reader, 2)));
        return result;
    }

    // ------------------------------------------------------------------
    // Loading helpers
    // ------------------------------------------------------------------
    internal async Task<Bom?> LoadBomAsync(DbConnection connection, DbTransaction? transaction, string companyId, Guid bomId, CancellationToken cancellationToken)
    {
        Bom? bom = null;
        await using (var command = CreateCommand(connection, transaction,
            $"SELECT id, material_code, material_name, version, is_active, is_default, output_qty, output_unit, notes FROM mfg_boms WHERE company_id = @company AND id = @id AND {NotDeleted}"))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@id", FormatGuid(bomId));
            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                bom = ReadBom(reader);
        }
        if (bom is not null)
        {
            bom.Lines = await ReadLinesAsync(connection, bom.Id, cancellationToken, transaction).ConfigureAwait(false);
            bom.Operations = await ReadOperationsAsync(connection, bom.Id, cancellationToken, transaction).ConfigureAwait(false);
        }
        return bom;
    }

    internal async Task<Bom?> LoadDefaultBomAsync(DbConnection connection, DbTransaction? transaction, string companyId, string materialCode, CancellationToken cancellationToken)
    {
        Guid? id = null;
        await using (var command = CreateCommand(connection, transaction,
            $"SELECT id FROM mfg_boms WHERE company_id = @company AND material_code = @material AND is_active = {BoolTrue} AND {NotDeleted} ORDER BY is_default DESC, version DESC LIMIT 1"))
        {
            Add(command, "@company", companyId.Trim());
            Add(command, "@material", materialCode.Trim());
            var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (value is not null and not DBNull)
                id = ReadGuidValue(value);
        }
        return id is null ? null : await LoadBomAsync(connection, transaction, companyId, id.Value, cancellationToken).ConfigureAwait(false);
    }

    private async Task<List<BomLine>> ReadLinesAsync(DbConnection connection, Guid bomId, CancellationToken cancellationToken, DbTransaction? transaction = null)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT id, bom_id, line_no, component_code, component_name, qty, unit_code, scrap_pct, warehouse_code, standard_unit_cost FROM mfg_bom_lines WHERE bom_id = @bom ORDER BY line_no");
        Add(command, "@bom", FormatGuid(bomId));
        var result = new List<BomLine>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new BomLine
            {
                Id = ReadGuid(reader, 0),
                BomId = ReadGuid(reader, 1),
                LineNo = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
                ComponentCode = ReadString(reader, 3) ?? string.Empty,
                ComponentName = ReadString(reader, 4),
                Qty = ReadDecimal(reader, 5),
                UnitCode = ReadString(reader, 6),
                ScrapPct = ReadDecimal(reader, 7),
                WarehouseCode = ReadString(reader, 8),
                StandardUnitCost = ReadDecimal(reader, 9)
            });
        }
        return result;
    }

    /// <summary>The BOM's routing steps (migration 147) with the work
    /// center's code, name and current hourly rate joined in, so the
    /// planned standard cost prices from live rates.</summary>
    private async Task<List<BomOperation>> ReadOperationsAsync(DbConnection connection, Guid bomId, CancellationToken cancellationToken, DbTransaction? transaction = null)
    {
        await using var command = CreateCommand(connection, transaction,
            "SELECT o.id, o.bom_id, o.step_no, o.work_center_id, w.code, w.name, w.hourly_rate, o.operation_name, o.setup_minutes, o.run_minutes_per_unit, o.notes " +
            "FROM mfg_bom_operations o JOIN mfg_work_centers w ON w.id = o.work_center_id WHERE o.bom_id = @bom ORDER BY o.step_no");
        Add(command, "@bom", FormatGuid(bomId));
        var result = new List<BomOperation>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            result.Add(new BomOperation
            {
                Id = ReadGuid(reader, 0),
                BomId = ReadGuid(reader, 1),
                StepNo = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
                WorkCenterId = ReadGuid(reader, 3),
                WorkCenterCode = ReadString(reader, 4) ?? string.Empty,
                WorkCenterName = ReadString(reader, 5),
                HourlyRate = ReadDecimal(reader, 6),
                OperationName = ReadString(reader, 7) ?? string.Empty,
                SetupMinutes = ReadDecimal(reader, 8),
                RunMinutesPerUnit = ReadDecimal(reader, 9),
                Notes = ReadString(reader, 10)
            });
        }
        return result;
    }

    /// <summary>Resolves a routing step's work center by id when set,
    /// else by code; an unknown work center is refused with MFG-1007.</summary>
    private async Task<WorkCenter> ResolveWorkCenterAsync(DbConnection connection, DbTransaction transaction, string companyId, BomOperation operation, CancellationToken cancellationToken)
    {
        var byId = operation.WorkCenterId != Guid.Empty;
        await using var command = CreateCommand(connection, transaction,
            $"SELECT id, code, name, hourly_rate, notes FROM mfg_work_centers WHERE company_id = @company AND {(byId ? "id = @key" : "code = @key")} AND {NotDeleted}");
        Add(command, "@company", companyId.Trim());
        Add(command, "@key", byId ? FormatGuid(operation.WorkCenterId) : operation.WorkCenterCode.Trim());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var shown = byId ? operation.WorkCenterId.ToString("D") : operation.WorkCenterCode.Trim();
            throw new AppError(ErrorCodes.WorkCenterNotFound,
                $"Work center '{shown}' was not found for this company.", shown);
        }
        return new WorkCenter
        {
            Id = ReadGuid(reader, 0),
            Code = ReadString(reader, 1) ?? string.Empty,
            Name = ReadString(reader, 2) ?? string.Empty,
            HourlyRate = ReadDecimal(reader, 3),
            Notes = ReadString(reader, 4)
        };
    }

    /// <summary>The valuation engine's current rate per BASE unit for a
    /// material: total balance value / total qty across warehouses, else
    /// the card fallback chain (avg, last purchase, standard).</summary>
    internal async Task<decimal> CurrentBaseRateAsync(DbConnection connection, DbTransaction? transaction, string companyId, long materialId, CancellationToken cancellationToken)
    {
        await using var balances = CreateCommand(connection, transaction,
            $"SELECT COALESCE(SUM(available_qty), 0), COALESCE(SUM(stock_value), 0) FROM material_stock_balances WHERE company_id = @company AND material_id = @material AND {NotDeleted}");
        Add(balances, "@company", companyId.Trim());
        Add(balances, "@material", materialId);
        await using (var reader = await balances.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var qty = ReadDecimal(reader, 0);
                var value = ReadDecimal(reader, 1);
                if (qty > 0 && value > 0) return decimal.Round(value / qty, 4, MidpointRounding.AwayFromZero);
            }
        }
        await using var card = CreateCommand(connection, transaction,
            $"SELECT avg_cost, last_purchase_cost, standard_cost FROM materials WHERE company_id = @company AND material_id = @material AND {NotDeleted} LIMIT 1");
        Add(card, "@company", companyId.Trim());
        Add(card, "@material", materialId);
        await using var cardReader = await card.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (await cardReader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var avg = ReadDecimal(cardReader, 0);
            if (avg > 0) return avg;
            var last = ReadDecimal(cardReader, 1);
            if (last > 0) return last;
            return ReadDecimal(cardReader, 2);
        }
        return 0m;
    }

    internal async Task<long> ResolveMaterialIdAsync(DbConnection connection, DbTransaction? transaction, string companyId, string itemCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(itemCode))
            throw new InvalidOperationException("A material code is required.");
        await using var command = CreateCommand(connection, transaction,
            $"SELECT material_id FROM materials WHERE company_id = @company AND code = @code AND {NotDeleted} LIMIT 1");
        Add(command, "@company", companyId.Trim());
        Add(command, "@code", itemCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull)
            throw new InvalidOperationException($"Material '{itemCode.Trim()}' does not exist in the current company.");
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private async Task<bool> ScalarExistsAsync(DbConnection connection, DbTransaction transaction, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = CreateCommand(connection, transaction, sql);
        foreach (var (name, value) in parameters) Add(command, name, value);
        return Convert.ToInt64(await command.ExecuteScalarAsync().ConfigureAwait(false), CultureInfo.InvariantCulture) > 0;
    }

    private void BindBom(DbCommand command, string companyId, Bom bom, string userId)
    {
        Add(command, "@id", FormatGuid(bom.Id));
        Add(command, "@company", companyId.Trim());
        Add(command, "@material", bom.MaterialCode.Trim());
        Add(command, "@materialName", (object?)NullIfBlank(bom.MaterialName) ?? DBNull.Value);
        Add(command, "@version", bom.Version);
        Add(command, "@active", _provider == "PostgreSQL" ? (object)bom.IsActive : (bom.IsActive ? 1 : 0));
        Add(command, "@isDefault", _provider == "PostgreSQL" ? (object)bom.IsDefault : (bom.IsDefault ? 1 : 0));
        Add(command, "@outputQty", bom.OutputQty);
        Add(command, "@outputUnit", string.IsNullOrWhiteSpace(bom.OutputUnit) ? "PCS" : bom.OutputUnit.Trim());
        Add(command, "@notes", (object?)NullIfBlank(bom.Notes) ?? DBNull.Value);
        Add(command, "@user", userId);
    }

    private Bom ReadBom(DbDataReader reader) => new()
    {
        Id = ReadGuid(reader, 0),
        MaterialCode = ReadString(reader, 1) ?? string.Empty,
        MaterialName = ReadString(reader, 2),
        Version = Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
        IsActive = !reader.IsDBNull(4) && Convert.ToBoolean(reader.GetValue(4), CultureInfo.InvariantCulture),
        IsDefault = !reader.IsDBNull(5) && Convert.ToBoolean(reader.GetValue(5), CultureInfo.InvariantCulture),
        OutputQty = ReadDecimal(reader, 6),
        OutputUnit = ReadString(reader, 7) ?? "PCS",
        Notes = ReadString(reader, 8)
    };

    private static void RequireCompany(string companyId)
    {
        if (string.IsNullOrWhiteSpace(companyId))
            throw new ArgumentException("Company is required.", nameof(companyId));
    }

    private static string? NullIfBlank(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new NpgsqlConnection(_connectionString);

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        if (transaction != null) command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private object FormatGuid(Guid value) => _provider == "PostgreSQL" ? value : value.ToString("D");

    private static Guid ReadGuidValue(object value) => value switch
    {
        Guid g => g,
        string s when Guid.TryParse(s, out var parsed) => parsed,
        _ => Guid.Parse(Convert.ToString(value, CultureInfo.InvariantCulture)!)
    };

    private static Guid ReadGuid(DbDataReader reader, int ordinal) => ReadGuidValue(reader.GetValue(ordinal));

    private static string? ReadString(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? null : Convert.ToString(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static decimal ReadDecimal(DbDataReader reader, int ordinal)
        => reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal), CultureInfo.InvariantCulture);

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
}
