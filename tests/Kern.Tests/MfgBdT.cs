using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// BUILD Manufacturing (migration 058) — pins, against real migrated
/// SQLite databases:
///   * BOM explosion over two levels is exact (quantities x scrap,
///     unit-converted to base), and a self-referencing BOM (direct or
///     transitive) is refused at save with MFG-1001;
///   * the staged workflow's money: partial issues move WIP exactly at
///     valuation-engine cost (Dr 1211 / Cr 1203), a partial finish
///     receives the finished good at the proportional pool value with
///     the by-product carved out at its cost share, and Close settles
///     the remaining WIP balance to the variance account (406);
///   * cancelling after a partial issue reverses stock and GL to zero;
///   * a completing finish prices the finished good at
///     (items + overhead - by-product share) / qty;
///   * an MRP-lite planning run nets demand against engine stock and
///     incoming purchase orders, and both conversions create real
///     documents (Draft production order / Draft purchase order).
/// Execution requires Windows (net8.0-windows testhost); the same
/// scenarios are verified headlessly by
/// ~/workspace/research/build-mfg/mfg_harness.py (see
/// docs/BUILD_MANUFACTURING.md).
/// </summary>
public class ManufacturingBuildTests
{
    private const string Actor = "mfg-test";
    private const string Company = "MFG1";

    // ------------------------------------------------------------------
    // (a) BOM explosion + cycle refusal
    // ------------------------------------------------------------------

    [Fact]
    public async Task Bom_Explosion_TwoLevels_ExactLeafRequirements_WithScrapAndUnitConversion()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "LEAF", "G", 1m, "KG", 1000m, avgCost: 0.01m);
        SeedItem(db, 2, "SUB", "PCS", 1m, null, 0m, avgCost: 99m); // card rate must NOT win over the rolled sub-BOM standard
        SeedItem(db, 3, "FIN", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100000m, avg: 0.01m);
        var boms = new BomRepository("SQLite", db.ConnectionString);

        var subBom = new Bom
        {
            ItemCode = "SUB", Version = 1, IsActive = true, IsDefault = true,
            OutputQty = 1m, OutputUnit = "PCS",
            Lines = new List<BomLine>
            {
                new() { ComponentCode = "LEAF", Qty = 0.5m, UnitCode = "KG", ScrapPct = 10m }
            }
        };
        await boms.SaveAsync(Company, subBom, Actor);
        // Snapshot: engine base rate 0.01/G x KG equivalent 1000 = 10/KG.
        // Rolled standard is scrap-inclusive (P1): 0.5 KG x 1.10 x 10.
        Assert.Equal(10m, subBom.Lines[0].StandardUnitCost);
        Assert.Equal(5.5m, subBom.StandardUnitCost);

        var finBom = new Bom
        {
            ItemCode = "FIN", Version = 1, IsActive = true, IsDefault = true,
            OutputQty = 2m, OutputUnit = "PCS",
            Lines = new List<BomLine>
            {
                new() { ComponentCode = "SUB", Qty = 3m, UnitCode = "PCS" },
                new() { ComponentCode = "LEAF", Qty = 1m, UnitCode = "KG" }
            }
        };
        await boms.SaveAsync(Company, finBom, Actor);
        // P1 rolled standard: SUB rolls from its own BOM (5.50, scrap
        // included), not its 99 card rate: (3 x 5.5 + 1 KG x 10) / 2.
        Assert.Equal(13.25m, finBom.StandardUnitCost);
        Assert.Equal(13.25m, Scalar(db, "SELECT standard_cost FROM items WHERE item_id = 3"));

        var explosion = await boms.ExplodeAsync(Company, finBom.Id, 4m);
        var leaf = Assert.Single(explosion.Requirements);
        Assert.Equal("LEAF", leaf.ItemCode);
        // Direct: 1 KG x (4/2) = 2 KG. Via SUB: 6 SUB x 0.5 KG x 1.1 = 3.3 KG.
        Assert.Equal(5.3m, leaf.Qty);
        Assert.Equal(5300m, leaf.BaseQty);
        Assert.Equal(10m, leaf.StandardUnitCost);
        Assert.Equal(53m, leaf.StandardAmount);
    }

    [Fact]
    public async Task Bom_Save_SelfOrTransitiveCycle_RefusedWithMfg1001()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "CYC-A", "PCS", 1m, null, 0m);
        SeedItem(db, 2, "CYC-B", "PCS", 1m, null, 0m);
        var boms = new BomRepository("SQLite", db.ConnectionString);

        var direct = new Bom
        {
            ItemCode = "CYC-A", Version = 1, IsActive = true, IsDefault = true,
            OutputQty = 1m, OutputUnit = "PCS",
            Lines = new List<BomLine> { new() { ComponentCode = "CYC-A", Qty = 1m, UnitCode = "PCS" } }
        };
        var error = await Assert.ThrowsAsync<AppError>(() => boms.SaveAsync(Company, direct, Actor));
        Assert.Equal(ErrorCodes.BomCycleDetected, error.Code);

        var aUsesB = new Bom
        {
            ItemCode = "CYC-A", Version = 1, IsActive = true, IsDefault = true,
            OutputQty = 1m, OutputUnit = "PCS",
            Lines = new List<BomLine> { new() { ComponentCode = "CYC-B", Qty = 1m, UnitCode = "PCS" } }
        };
        await boms.SaveAsync(Company, aUsesB, Actor);
        var bUsesA = new Bom
        {
            ItemCode = "CYC-B", Version = 1, IsActive = true, IsDefault = true,
            OutputQty = 1m, OutputUnit = "PCS",
            Lines = new List<BomLine> { new() { ComponentCode = "CYC-A", Qty = 1m, UnitCode = "PCS" } }
        };
        var transitive = await Assert.ThrowsAsync<AppError>(() => boms.SaveAsync(Company, bUsesA, Actor));
        Assert.Equal(ErrorCodes.BomCycleDetected, transitive.Code);
    }

    [Fact]
    public async Task ManufacturingSaveAndIssue_RespectFiscalPeriod()
    {
        using var db = await SeededAsync();
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);

        var outside = new MfgOrder
        {
            DocDate = new DateOnly(2025, 5, 1),
            ItemCode = "FG-1",
            Qty = 1m,
            UnitCode = "PCS",
            Lines = new List<MfgOrderLine>
            {
                new() { LineKind = MfgLineKinds.Raw, ItemCode = "RM-1", Qty = 1m, UnitCode = "KG" }
            }
        };
        var saveError = await Assert.ThrowsAsync<AppError>(() =>
            repo.SaveDraftAsync(Company, outside, Actor));
        Assert.Equal(ErrorCodes.PeriodClosedPosting, saveError.Code);

        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var order = await SaveStagedOrderAsync(repo, qty: 10m, rawQty: 20m,
            overhead: 0m, stdUnitCost: 0m, withByProduct: false);
        var rawLine = order.Lines.Single(line => line.LineKind == MfgLineKinds.Raw);
        await repo.ConfirmAsync(Company, order.Id, Actor);

        Exec(db, "UPDATE fiscal_periods SET status = 'CLOSED';");
        var issueError = await Assert.ThrowsAsync<AppError>(() =>
            repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 10m) }, Actor));
        Assert.Equal(ErrorCodes.PeriodClosedPosting, issueError.Code);
        Assert.Equal(100m, OnHand(db, 1));
        Assert.Equal(MfgOrderStatuses.Confirmed,
            (await repo.GetByDocNoAsync(Company, order.DocNo))!.Status);
    }

    // ------------------------------------------------------------------
    // (b) Staged workflow: WIP + variance exact
    // ------------------------------------------------------------------

    [Fact]
    public async Task StagedOrder_PartialIssues_PartialFinish_Close_VarianceAndWipExact()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedItem(db, 3, "BP-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);

        var order = await SaveStagedOrderAsync(repo, qty: 10m, rawQty: 20m, overhead: 10m, stdUnitCost: 4m, withByProduct: true);
        var rawLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.Raw);
        var bpLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.ByProduct);

        var confirmed = await repo.ConfirmAsync(Company, order.Id, Actor);
        Assert.Equal(MfgOrderStatuses.Confirmed, confirmed.Status);

        var issue1 = await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 10m) }, Actor);
        Assert.Equal(20m, issue1.Amount);            // 10 KG at engine cost 2 (line's entered 999 ignored)
        Assert.Equal(20m, issue1.WipBalance);
        Assert.Equal(90m, OnHand(db, 1));

        var issue2 = await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 10m) }, Actor);
        Assert.Equal(40m, issue2.WipBalance);
        Assert.Equal(80m, OnHand(db, 1));
        Assert.Equal(40m, GlNet(db, "MFG-ISSUE", order.Id, "1211"));   // Dr WIP
        Assert.Equal(-40m, GlNet(db, "MFG-ISSUE", order.Id, "1203"));  // Cr Inventory

        var finish = await repo.FinishAsync(Company, order.Id, 8m, new[] { new MfgReceiptLine(bpLine.Id, 2m) }, Actor);
        Assert.Equal(MfgOrderStatuses.InProcess, finish.Status);
        Assert.Equal(38.4m, finish.Amount);          // pool share for 8/10
        Assert.Equal(9.6m, finish.WipBalance);       // exact remainder
        Assert.Equal(8m, OnHand(db, 2));             // FG units
        Assert.Equal(33.6m, BalanceValue(db, 2));    // FG pool 38.4 less the by-product share below
        Assert.Equal(2m, OnHand(db, 3));             // by-product units
        Assert.Equal(4.8m, BalanceValue(db, 3));     // P1: all planned by-product received -> 10% of the whole 48 pool, credited once
        Assert.Equal(8m, GlNet(db, "MFG-OVHD", order.Id, "1211"));     // overhead absorbed pro-rata
        Assert.Equal(-8m, GlNet(db, "MFG-OVHD", order.Id, "409"));

        var close = await repo.CloseAsync(Company, order.Id, Actor);
        Assert.Equal(MfgOrderStatuses.Closed, close.Status);
        Assert.Equal(9.6m, close.Amount);            // variance = remaining WIP
        Assert.Equal(0m, close.WipBalance);
        Assert.Equal(9.6m, GlNet(db, "MFG-CLOSE", order.Id, "406"));   // Dr variance
        Assert.Equal(-9.6m, GlNet(db, "MFG-CLOSE", order.Id, "1211")); // Cr WIP

        var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
        Assert.NotNull(loaded);
        Assert.Equal(9.6m, loaded!.VarianceAmount);
        Assert.Equal(1.6m, loaded.StandardVariance); // 33.6 - 8 x 4.00
        Assert.Equal(0m, loaded.WipBalance);
    }


    [Fact]
    public async Task ProjectDimension_StagedOrder_LegsStamped_FinancialsTieToGl_UnknownRefused()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        Exec(db, $"""
            INSERT INTO projects (project_id, company_id, project_code, project_name, status, budget)
            VALUES ('{Guid.NewGuid():D}', '{Company}', 'PRJ-1', 'Project One', 'Active', 100);
            """);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);

        // Unknown project is refused at save with ACC-5038, nothing saved.
        var bad = await Assert.ThrowsAsync<AppError>(() =>
            SaveStagedOrderAsync(repo, qty: 10m, rawQty: 10m, overhead: 5m, stdUnitCost: 2.5m, withByProduct: false, projectCode: "NOPE"));
        Assert.Equal(ErrorCodes.ProjectUnknown, bad.Code);

        // Raw 10 KG @2 = 20 + overhead 5 => WIP 25, finish 10 @2.5 = 25, WIP zero.
        var order = await SaveStagedOrderAsync(repo, qty: 10m, rawQty: 10m, overhead: 5m, stdUnitCost: 2.5m, withByProduct: false, projectCode: "PRJ-1");
        Assert.Equal("PRJ-1", order.ProjectCode);
        var rawLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.Raw);
        await repo.ConfirmAsync(Company, order.Id, Actor);
        await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 10m) }, Actor);

        var projects = new ProjectRepository("SQLite", db.ConnectionString);
        var mid = await projects.GetFinancialsAsync(Company, "PRJ-1");
        Assert.Equal(20m, mid.WipBalance);       // issue leg stamped
        Assert.Equal(0m, mid.Cost);
        Assert.Equal(100m, mid.Budget);

        var finish = await repo.FinishAsync(Company, order.Id, 10m, Array.Empty<MfgReceiptLine>(), Actor);
        Assert.Equal(0m, finish.WipBalance);
        var close = await repo.CloseAsync(Company, order.Id, Actor);
        Assert.Equal(0m, close.Amount);          // WIP GL zero at close, no variance

        var fin = await projects.GetFinancialsAsync(Company, "PRJ-1");
        Assert.Equal(0m, fin.WipBalance);
        Assert.Equal(0m, fin.Revenue);
        Assert.Equal(0m, fin.Cost);
        Assert.Equal(0m, fin.Margin);
        // Every mfg GL leg carries the dimension; none is left unstamped.
        Assert.Equal(0m, Scalar(db, """
            SELECT COUNT(*) FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            WHERE e.source_doc_type LIKE 'MFG%' AND l.project_id IS NULL
            """));
        Assert.True(Scalar(db, "SELECT COUNT(*) FROM journal_entry_lines l JOIN projects p ON p.project_id = l.project_id WHERE p.project_code = 'PRJ-1'") >= 6);
    }

    [Fact]
    public async Task Bom_ActiveRecipeEdit_ForksNewVersion_MetadataDoesNot_ReferencedDeleteRefused()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "LEAF", "PCS", 1m, null, 0m, avgCost: 2m);
        SeedItem(db, 3, "FIN", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var boms = new BomRepository("SQLite", db.ConnectionString);
        var bom = new Bom
        {
            ItemCode = "FIN", Version = 1, IsActive = true, IsDefault = true,
            OutputQty = 1m, OutputUnit = "PCS",
            Lines = new List<BomLine> { new() { ComponentCode = "LEAF", Qty = 1m, UnitCode = "PCS" } }
        };
        await boms.SaveAsync(Company, bom, Actor);
        var originalId = bom.Id;

        // Recipe change on the active/default version forks v2; v1 is history.
        bom.Lines[0].Qty = 2m;
        await boms.SaveAsync(Company, bom, Actor);
        Assert.NotEqual(originalId, bom.Id);
        Assert.Equal(2, bom.Version);
        var all = await boms.GetAllAsync(Company, includeInactive: true);
        Assert.Equal(2, all.Count);
        Assert.Equal(1m, all.Single(b => b.Id == originalId).Lines[0].Qty);
        Assert.True(all.Single(b => b.Id == bom.Id).IsDefault);

        // Metadata-only edit stays on the same version.
        bom.Notes = "Reviewed";
        await boms.SaveAsync(Company, bom, Actor);
        Assert.Equal(2, bom.Version);
        Assert.Equal(2, (await boms.GetAllAsync(Company, includeInactive: true)).Count);

        // A version referenced by a manufacturing order cannot be deleted.
        var orders = new MfgOrderRepository("SQLite", db.ConnectionString);
        await orders.SaveDraftAsync(Company, new MfgOrder
        {
            DocDate = new DateOnly(2026, 3, 10), ItemCode = "FIN", ItemName = "Finished",
            Qty = 1m, UnitCode = "PCS", WarehouseCode = "1", BomId = originalId,
            Lines = new List<MfgOrderLine>
            {
                new() { LineKind = MfgLineKinds.Raw, ItemCode = "LEAF", ItemName = "Leaf", Qty = 1m, UnitCode = "PCS" }
            }
        }, Actor);
        var error = await Assert.ThrowsAsync<AppError>(() => boms.SoftDeleteAsync(Company, originalId, Actor));
        Assert.Equal(ErrorCodes.BomVersionInUse, error.Code);
    }

    [Fact]
    public async Task ByProduct_TokenReceiptsAcrossPartialFinishes_CreditShareOnceInTotal()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedItem(db, 3, "BP-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);
        var order = await SaveStagedOrderAsync(repo, qty: 10m, rawQty: 20m, overhead: 10m, stdUnitCost: 0m, withByProduct: true);
        var rawLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.Raw);
        var bpLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.ByProduct);
        await repo.ConfirmAsync(Company, order.Id, Actor);
        await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 20m) }, Actor);

        // Half the FG with only a token 0.1 of the planned 2 by-product:
        // credit is the receipt fraction of the share, not the full share.
        await repo.FinishAsync(Company, order.Id, 5m, new[] { new MfgReceiptLine(bpLine.Id, 0.1m) }, Actor);
        var afterFirst = BalanceValue(db, 3);
        Assert.True(afterFirst < 1m, $"token receipt credited {afterFirst}");

        // Completing finish with the remaining by-product tops up to
        // exactly 10% of the whole 50 pool (40 items + 10 overhead).
        await repo.FinishAsync(Company, order.Id, 5m, new[] { new MfgReceiptLine(bpLine.Id, 1.9m) }, Actor);
        Assert.Equal(5m, BalanceValue(db, 3));
        Assert.Equal(45m, BalanceValue(db, 2));
        var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
        Assert.Equal(5m, loaded!.Lines.Single(l => l.LineKind == MfgLineKinds.ByProduct).CreditedAmount);
    }

    // ------------------------------------------------------------------
    // (c) Cancel after partial issue reverses everything
    // ------------------------------------------------------------------

    [Fact]
    public async Task StagedOrder_CancelAfterPartialIssue_StockAndGlNetZero()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);

        var order = await SaveStagedOrderAsync(repo, qty: 5m, rawQty: 10m, overhead: 0m, stdUnitCost: 0m, withByProduct: false);
        var rawLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.Raw);
        await repo.ConfirmAsync(Company, order.Id, Actor);
        await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 4m) }, Actor);
        Assert.Equal(96m, OnHand(db, 1));

        await repo.CancelAsync(Company, order.Id, Actor);
        Assert.Equal(100m, OnHand(db, 1));
        Assert.Equal(0m, GlNet(db, "MFG-ISSUE", order.Id, "1211", includeReversed: true));
        Assert.Equal(0m, GlNet(db, "MFG-ISSUE", order.Id, "1203", includeReversed: true));

        var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
        Assert.Equal(MfgOrderStatuses.Cancelled, loaded!.Status);
        Assert.Equal(0m, loaded.WipBalance);
    }

    // ------------------------------------------------------------------
    // (d) By-product at cost share; FG unit cost formula
    // ------------------------------------------------------------------

    [Fact]
    public async Task StagedOrder_CompletingFinish_ByProductShare_FgUnitCostFormula()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedItem(db, 3, "BP-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);

        var order = await SaveStagedOrderAsync(repo, qty: 10m, rawQty: 20m, overhead: 10m, stdUnitCost: 0m, withByProduct: true);
        var rawLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.Raw);
        var bpLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.ByProduct);
        await repo.ConfirmAsync(Company, order.Id, Actor);
        await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 20m) }, Actor);

        var finish = await repo.FinishAsync(Company, order.Id, 10m, new[] { new MfgReceiptLine(bpLine.Id, 2m) }, Actor);
        Assert.Equal(MfgOrderStatuses.Completed, finish.Status);
        Assert.Equal(0m, finish.WipBalance);
        // (items 40 + overhead 10 - by-product share 5) / 10 = 4.5
        Assert.Equal(45m, BalanceValue(db, 2));
        Assert.Equal(5m, BalanceValue(db, 3));

        var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
        Assert.Equal(45m, loaded!.TotalCost);
        Assert.Equal(4.5m, loaded.UnitCost);
    }

    // ------------------------------------------------------------------
    // (d2) Stage 6 item return (de-issue)
    // ------------------------------------------------------------------

    [Fact]
    public async Task StagedOrder_ItemReturn_NetsWipStockAndGl_ExcessRefusedMfg1011()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);

        var order = await SaveStagedOrderAsync(repo, qty: 10m, rawQty: 20m, overhead: 10m, stdUnitCost: 0m, withByProduct: false);
        var rawLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.Raw);
        await repo.ConfirmAsync(Company, order.Id, Actor);
        await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 20m) }, Actor);
        Assert.Equal(80m, OnHand(db, 1));

        var excess = await Assert.ThrowsAsync<AppError>(() =>
            repo.ReturnAsync(Company, order.Id, new[] { new MfgReturnLine(rawLine.Id, 21m) }, Actor));
        Assert.Equal(ErrorCodes.MfgReturnExceedsIssued, excess.Code);

        // Split instructions for one line aggregate before the guard.
        var returned = await repo.ReturnAsync(Company, order.Id,
            new[] { new MfgReturnLine(rawLine.Id, 2m), new MfgReturnLine(rawLine.Id, 3m) }, Actor);
        Assert.Equal(10m, returned.Amount);          // 5 KG back at original rate 2
        Assert.Equal(30m, returned.WipBalance);      // 40 issued - 10 returned
        Assert.Equal(85m, OnHand(db, 1));
        Assert.Equal(10m, GlNet(db, "MFG-RETURN", order.Id, "1203"));   // Dr Inventory
        Assert.Equal(-10m, GlNet(db, "MFG-RETURN", order.Id, "1211"));  // Cr WIP

        var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
        Assert.Equal(15m, loaded!.Lines.Single().ConsumedQty);
        Assert.Equal(30m, loaded.AccumulatedCost);

        // Finish values FG at the net pool: 30 items + 10 overhead.
        var finish = await repo.FinishAsync(Company, order.Id, 10m, Array.Empty<MfgReceiptLine>(), Actor);
        Assert.Equal(40m, finish.Amount);
        Assert.Equal(0m, finish.WipBalance);
        Assert.Equal(40m, BalanceValue(db, 2));
    }

    // ------------------------------------------------------------------
    // (d3) Configurable scrap policy (migration 161): each company
    // chooses its own method; Absorb is the default.
    // ------------------------------------------------------------------

    [Theory]
    [InlineData("Absorb", 0, 50, 0)]
    [InlineData("Expense", 0, 40, 10)]
    [InlineData("AllowanceExpense", 10, 44.44, 5.56)]
    public async Task ScrapPolicy_ExpenseModes_SplitPoolAsChosen(
        string mode, decimal allowancePct, decimal expectedFg, decimal expectedExpense)
    {
        var (db, repo, order) = await ScrapScenarioAsync(mode, allowancePct);
        using (db)
        {
            var finish = await repo.FinishAsync(Company, order.Id, 8m, Array.Empty<MfgReceiptLine>(), Actor);
            Assert.Equal(MfgOrderStatuses.Completed, finish.Status);
            Assert.Equal(0m, finish.WipBalance);
            Assert.Equal(expectedFg, BalanceValue(db, 2));
            Assert.Equal(expectedExpense, GlNet(db, "MFG-FINISH", order.Id, "406"));
            Assert.Equal(8m, OnHand(db, 2));
        }
    }

    [Fact]
    public async Task ScrapPolicy_Warehouse_ReceiptsScrapAtValueIntoScrapWarehouse()
    {
        var (db, repo, order) = await ScrapScenarioAsync("Warehouse", 0m);
        using (db)
        {
            var finish = await repo.FinishAsync(Company, order.Id, 8m, Array.Empty<MfgReceiptLine>(), Actor);
            Assert.Equal(0m, finish.WipBalance);
            Assert.Equal(40m, BalanceValue(db, 2));       // good units only
            Assert.Equal(2m, Scalar(db,
                $"SELECT COALESCE(available_qty,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=2"));
            Assert.Equal(10m, Scalar(db,
                $"SELECT COALESCE(available_qty*average_cost,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=2"));
            Assert.Equal(10m, GlNet(db, "MFG-FINISH", order.Id, "1203")); // Dr scrap inventory
            Assert.Equal(2m, Scalar(db,
                $"SELECT COALESCE(scrap_accounted_qty,0) FROM mfg_orders WHERE id='{order.Id:D}'"));
        }
    }

    /// <summary>Planned 10, job-card scrap 2, pool 50 (items 40 +
    /// overhead 10); finish 8 good units under the given policy.</summary>
    private static async Task<(TestDb Db, MfgOrderRepository Repo, MfgOrder Order)> ScrapScenarioAsync(
        string mode, decimal allowancePct)
    {
        var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        Exec(db, "INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (2, 'MFG1', 2, 'Scrap', 'Scrap', 1, 0);");
        Exec(db, $"""
            INSERT INTO company_options (company_id, scrap_policy_mode, scrap_normal_allowance_pct, scrap_warehouse_code)
            VALUES ('{Company}', '{mode}', {Num(allowancePct)}, '2');
            """);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);
        var order = await SaveStagedOrderAsync(repo, qty: 10m, rawQty: 20m, overhead: 10m, stdUnitCost: 0m, withByProduct: false);
        var rawLine = order.Lines.Single(l => l.LineKind == MfgLineKinds.Raw);
        await repo.ConfirmAsync(Company, order.Id, Actor);
        await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 20m) }, Actor);
        var wcId = Guid.NewGuid();
        Exec(db, $"INSERT INTO mfg_work_centers (id, company_id, code, name) VALUES ('{wcId:D}', '{Company}', 'WC1', 'WC1');");
        Exec(db, $"""
            INSERT INTO mfg_job_cards (id, company_id, order_id, step_no, work_center_id, operation_name,
                planned_qty, completed_qty, scrap_qty, status)
            VALUES ('{Guid.NewGuid():D}', '{Company}', '{order.Id:D}', 1, '{wcId:D}', 'Op', 10, 8, 2, 'Completed');
            """);
        return (db, repo, order);
    }


    // ------------------------------------------------------------------
    // (d4) Audit fix: legacy one-step Post guard (MFG-1012) + staged
    // cancel reversing scrap receipts (stock + GL together).
    // ------------------------------------------------------------------

    [Fact]
    public async Task OneStepPost_OverheadNonRawOrService_RefusedMfg1012_NoMovements()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedItem(db, 3, "BP-1", "PCS", 1m, null, 0m);
        SeedItem(db, 4, "SVC-1", "PCS", 1m, null, 0m);
        Exec(db, "UPDATE items SET is_stocked = 0, is_service = 1 WHERE code = 'SVC-1';");
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);

        MfgOrder Draft(decimal overhead, string item, params MfgOrderLine[] lines) => new()
        {
            DocDate = new DateOnly(2026, 3, 10), ItemCode = item, Qty = 10m, UnitCode = "PCS",
            WarehouseCode = "1", OverheadAmount = overhead, Lines = lines.ToList()
        };
        MfgOrderLine Raw(string code = "RM-1") => new()
            { LineKind = MfgLineKinds.Raw, ItemCode = code, Qty = 20m, UnitCode = "KG", UnitCost = 2m };

        var variants = new[]
        {
            Draft(10m, "FG-1", Raw()),                                            // overhead
            Draft(0m, "FG-1", Raw(), new MfgOrderLine                             // by-product
                { LineKind = MfgLineKinds.ByProduct, ItemCode = "BP-1", Qty = 2m, UnitCode = "PCS", CostSharePct = 10m }),
            Draft(0m, "FG-1", Raw(), new MfgOrderLine                             // scrap line
                { LineKind = MfgLineKinds.Scrap, ItemCode = "BP-1", Qty = 1m, UnitCode = "PCS" }),
            Draft(0m, "FG-1", Raw(), new MfgOrderLine                             // cost line
                { LineKind = MfgLineKinds.Cost, ItemCode = "BP-1", Qty = 1m, UnitCode = "PCS", UnitCost = 5m }),
            Draft(0m, "FG-1", Raw(), Raw("SVC-1")),                               // service raw
            Draft(0m, "SVC-1", Raw()),                                            // service finished
        };
        foreach (var order in variants)
        {
            await repo.SaveDraftAsync(Company, order, Actor);
            var error = await Assert.ThrowsAsync<AppError>(() => repo.PostAsync(Company, order.Id, Actor));
            Assert.Equal(ErrorCodes.MfgOneStepPostNotAllowed, error.Code);
            var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
            Assert.Equal(MfgOrderStatuses.Draft, loaded!.Status);
        }
        // Nothing moved, nothing posted, for any variant.
        Assert.Equal(100m, OnHand(db, 1));
        Assert.Equal(0m, Scalar(db, "SELECT COUNT(*) FROM item_stock_movements WHERE movement_type LIKE 'MFG%'"));
        Assert.Equal(0m, Scalar(db, "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'MFG'"));
    }

    [Fact]
    public async Task OneStepPost_PureRaw_EnteredCostIgnored_StockTotalsAndGlAgree()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        Exec(db, "UPDATE items SET acc_inventory = '1203' WHERE code = 'RM-1';");
        Exec(db, "UPDATE items SET acc_inventory = '1212' WHERE code = 'FG-1';");
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);

        // Entered line cost 999 must not capitalize into FG stock.
        var order = await SaveStagedOrderAsync(repo, qty: 10m, rawQty: 20m, overhead: 0m, stdUnitCost: 0m, withByProduct: false);
        await repo.PostAsync(Company, order.Id, Actor);

        var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
        Assert.Equal(MfgOrderStatuses.Posted, loaded!.Status);
        Assert.Equal(40m, loaded.TotalCost);          // 20 KG at engine cost 2
        Assert.Equal(4m, loaded.UnitCost);
        Assert.Equal(40m, BalanceValue(db, 2));       // FG stock value
        Assert.Equal(40m, GlNet(db, "MFG", order.Id, "1212"));    // Dr FG
        Assert.Equal(-40m, GlNet(db, "MFG", order.Id, "1203"));   // Cr raw
    }

    [Fact]
    public async Task StagedCancel_ValuedScrap_ReversesScrapStockAndGl()
    {
        var (db, repo, order) = await ScrapScenarioAsync("Warehouse", 0m);
        using (db)
        {
            await repo.FinishAsync(Company, order.Id, 8m, Array.Empty<MfgReceiptLine>(), Actor);
            Assert.Equal(2m, Scalar(db,
                $"SELECT COALESCE(available_qty,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=2"));
            Assert.Equal(10m, Scalar(db,
                $"SELECT COALESCE(stock_value,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=2"));

            await repo.CancelAsync(Company, order.Id, Actor);

            // Scrap stock is gone at its exact receipt value...
            Assert.Equal(0m, Scalar(db,
                $"SELECT COALESCE(available_qty,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=2"));
            Assert.Equal(0m, Scalar(db,
                $"SELECT COALESCE(stock_value,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=2"));
            Assert.Equal(2m, Scalar(db,
                "SELECT COALESCE(SUM(qty_out),0) FROM item_stock_movements WHERE movement_type='MFG_SCRAP_REV'"));
            Assert.Equal(-10m, Scalar(db,
                "SELECT COALESCE(SUM(cost_amount),0) FROM item_stock_movements WHERE movement_type='MFG_SCRAP_REV'"));
            // ...finished goods are out, raw is back, and every staged
            // GL leg (issue / overhead / finish incl. scrap inventory)
            // nets to zero including its reversal.
            Assert.Equal(0m, OnHand(db, 2));
            Assert.Equal(100m, OnHand(db, 1));
            foreach (var (type, account) in new[]
                     { ("MFG-ISSUE", "1211"), ("MFG-ISSUE", "1203"), ("MFG-OVHD", "1211"),
                       ("MFG-OVHD", "409"), ("MFG-FINISH", "1211"), ("MFG-FINISH", "1203") })
                Assert.Equal(0m, GlNet(db, type, order.Id, account, includeReversed: true));
            var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
            Assert.Equal(MfgOrderStatuses.Cancelled, loaded!.Status);
            Assert.Equal(0m, loaded.WipBalance);
        }
    }

    [Fact]
    public async Task StagedCancel_ZeroValueScrapLineReceipt_Reversed()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "RM-1", "KG", 1m, null, 0m);
        SeedItem(db, 2, "FG-1", "PCS", 1m, null, 0m);
        SeedItem(db, 3, "SCR-1", "PCS", 1m, null, 0m);
        SeedBalance(db, itemId: 1, qty: 100m, avg: 2m);
        Exec(db, "INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (2, 'MFG1', 2, 'Scrap', 'Scrap', 1, 0);");
        var repo = new MfgOrderRepository("SQLite", db.ConnectionString);
        var order = new MfgOrder
        {
            DocDate = new DateOnly(2026, 3, 10), ItemCode = "FG-1", Qty = 10m, UnitCode = "PCS",
            WarehouseCode = "1", ScrapWarehouseCode = "2",
            Lines = new List<MfgOrderLine>
            {
                new() { LineKind = MfgLineKinds.Raw, ItemCode = "RM-1", Qty = 20m, UnitCode = "KG", UnitCost = 999m },
                new() { LineKind = MfgLineKinds.Scrap, ItemCode = "SCR-1", Qty = 3m, UnitCode = "PCS" }
            }
        };
        await repo.SaveDraftAsync(Company, order, Actor);
        var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
        var rawLine = loaded!.Lines.Single(l => l.LineKind == MfgLineKinds.Raw);
        var scrapLine = loaded.Lines.Single(l => l.LineKind == MfgLineKinds.Scrap);
        await repo.ConfirmAsync(Company, order.Id, Actor);
        await repo.IssueAsync(Company, order.Id, new[] { new MfgIssueLine(rawLine.Id, 20m) }, Actor);
        await repo.FinishAsync(Company, order.Id, 10m, new[] { new MfgReceiptLine(scrapLine.Id, 3m) }, Actor);
        Assert.Equal(3m, Scalar(db,
            $"SELECT COALESCE(available_qty,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=3"));

        await repo.CancelAsync(Company, order.Id, Actor);

        Assert.Equal(0m, Scalar(db,
            $"SELECT COALESCE(available_qty,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=3"));
        Assert.Equal(3m, Scalar(db,
            "SELECT COALESCE(SUM(qty_out),0) FROM item_stock_movements WHERE movement_type='MFG_SCRAP_REV' AND item_id=3"));
        Assert.Equal(0m, OnHand(db, 2));
        Assert.Equal(100m, OnHand(db, 1));
    }

    [Fact]
    public async Task StagedCancel_ScrapNoLongerOnHand_RefusedAndRollsBack()
    {
        var (db, repo, order) = await ScrapScenarioAsync("Warehouse", 0m);
        using (db)
        {
            await repo.FinishAsync(Company, order.Id, 8m, Array.Empty<MfgReceiptLine>(), Actor);
            // Sell / consume 1 of the 2 scrap units elsewhere.
            using (var connection = new SqliteConnection(db.ConnectionString))
            {
                connection.Open();
                using var transaction = connection.BeginTransaction();
                StockValuationEngine.Apply(connection, transaction, "SQLite",
                    new StockMovementRequest(Company, 2, 2, "2026-03-11", "MANUAL_ISSUE", "MAN-1",
                        QtyIn: 0m, QtyOut: 1m, Note: "Scrap sold", Actor: Actor));
                transaction.Commit();
            }

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => repo.CancelAsync(Company, order.Id, Actor));
            Assert.Contains("scrap", error.Message, StringComparison.OrdinalIgnoreCase);

            // Whole cancel rolled back: FG, scrap remainder and status stand.
            Assert.Equal(8m, OnHand(db, 2));
            Assert.Equal(1m, Scalar(db,
                $"SELECT COALESCE(available_qty,0) FROM item_stock_balances WHERE company_id='{Company}' AND warehouse_id=2 AND item_id=2"));
            Assert.Equal(80m, OnHand(db, 1));
            var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
            Assert.Equal(MfgOrderStatuses.Completed, loaded!.Status);
        }
    }

    // ------------------------------------------------------------------
    // (e) Planning: netting + conversions
    // ------------------------------------------------------------------

    [Fact]
    public async Task Planning_Run_NetsStockAndIncoming_ConversionsCreateRealDocuments()
    {
        using var db = await SeededAsync();
        SeedItem(db, 1, "LEAF", "G", 1m, "KG", 1000m, avgCost: 0.01m);
        SeedItem(db, 2, "FIN", "PCS", 1m, null, 0m);
        SeedItem(db, 3, "RP-1", "PCS", 1m, null, 0m, minQty: 100m, reorderQty: 250m);
        SeedBalance(db, itemId: 1, qty: 300m, avg: 0.01m);
        SeedBalance(db, itemId: 2, qty: 2m, avg: 12.5m);
        SeedBalance(db, itemId: 3, qty: 40m, avg: 1m);
        var boms = new BomRepository("SQLite", db.ConnectionString);
        await boms.SaveAsync(Company, new Bom
        {
            ItemCode = "FIN", Version = 1, IsActive = true, IsDefault = true,
            OutputQty = 1m, OutputUnit = "PCS",
            Lines = new List<BomLine> { new() { ComponentCode = "LEAF", Qty = 0.5m, UnitCode = "KG" } }
        }, Actor);
        SeedSalesOrder(db, "FIN", 5m, "PCS");
        SeedPurchaseOrder(db, "LEAF", 200m, "G");

        var planning = new PlanningRepository("SQLite", db.ConnectionString);
        var run = await planning.RunPlanningAsync(Company, Actor);

        var planned = Assert.Single(run.PlannedOrders);
        Assert.Equal("FIN", planned.ItemCode);
        Assert.Equal(3m, planned.Qty);                       // 5 demanded - 2 on hand
        var leafSuggestion = run.Suggestions.Single(s => s.ItemCode == "LEAF");
        Assert.Equal(1000m, leafSuggestion.Qty);             // 1500 required - 300 stock - 200 incoming
        var reorderSuggestion = run.Suggestions.Single(s => s.ItemCode == "RP-1");
        Assert.Equal(210m, reorderSuggestion.Qty);           // max(250, 100-40) demand - 40 on hand

        var feasibility = await planning.CheckFeasibilityAsync(Company, "FIN", 1m);
        Assert.True(feasibility.CanBuild);                   // 500 G needed, 300 + 200 available
        var infeasible = await planning.CheckFeasibilityAsync(Company, "FIN", 5m);
        Assert.False(infeasible.CanBuild);
        Assert.Equal(2000m, infeasible.Rows.Single(r => r.ItemCode == "LEAF").ShortageBaseQty);

        var orderId = await planning.ConvertPlannedOrderAsync(Company, planned.Id, Actor);
        var orders = new MfgOrderRepository("SQLite", db.ConnectionString);
        var converted = (await orders.GetAllAsync(Company)).Single(o => o.Id == orderId);
        Assert.Equal("FIN", converted.ItemCode);
        Assert.Equal(3m, converted.Qty);
        Assert.Equal(MfgOrderStatuses.Draft, converted.Status);
        Assert.Equal(planned.BomId, converted.BomId);
        Assert.Equal(1.5m, converted.Lines.Single(l => l.ItemCode == "LEAF").Qty);

        var (docId, docNo) = await planning.ConvertSuggestionAsync(Company, leafSuggestion.Id, Actor);
        Assert.True(docId > 0);
        Assert.False(string.IsNullOrWhiteSpace(docNo));
        Assert.Equal(1000m, PurchaseOrderLineQty(db, docId, "LEAF"));
    }

    [Fact]
    public async Task Planning_Reorder_UsesProjectedQty_SafetyMaxLot_AndSkipsService()
    {
        using var db = await SeededAsync();
        // A: min 100, safety 120 (effective level), max 200. Free stock
        // 50 - 20 reserved = 30; PO 100 with 40 received leaves 60
        // ordered. Projected 90 reaches the level; needed to max = 110.
        // Gross on-hand (50) or full-PO netting (100) would both give a
        // different, wrong suggestion.
        SeedItem(db, 1, "OPS-A", "PCS", 1m, null, 0m, minQty: 100m);
        Exec(db, "UPDATE items SET safety_stock = 120, max_qty = 200 WHERE item_id = 1;");
        SeedBalance(db, itemId: 1, qty: 50m, avg: 1m);
        Exec(db, $"UPDATE item_stock_balances SET reserved_qty = 20 WHERE company_id = '{Company}' AND item_id = 1;");
        Exec(db, $"""
            INSERT INTO purchase_documents (company_id, doc_kind, doc_no, doc_date, status)
            VALUES ('{db.CompanyId:D}', 'PO', 'PO-A', '2026-03-10', 'Posted');
            INSERT INTO purchase_document_lines (doc_id, line_no, item_id, item_code, description, unit, qty)
            VALUES ((SELECT doc_id FROM purchase_documents WHERE doc_no = 'PO-A'), 1, 1, 'OPS-A', 'OPS-A', 'PCS', 100);
            INSERT INTO purchase_documents (company_id, doc_kind, doc_no, doc_date, status)
            VALUES ('{db.CompanyId:D}', 'RCV', 'RCV-A', '2026-03-11', 'Posted');
            INSERT INTO purchase_document_lines (doc_id, line_no, item_id, item_code, description, unit, qty)
            VALUES ((SELECT doc_id FROM purchase_documents WHERE doc_no = 'RCV-A'), 1, 1, 'OPS-A', 'OPS-A', 'PCS', 40);
            INSERT INTO document_links (company_id, source_doc_kind, source_doc_id, target_doc_kind, target_doc_id)
            VALUES ('{db.CompanyId:D}', 'PO',
                    (SELECT doc_id FROM purchase_documents WHERE doc_no = 'PO-A'), 'RCV',
                    (SELECT doc_id FROM purchase_documents WHERE doc_no = 'RCV-A'));
            """);
        // B: service item with a minimum never enters reorder demand.
        SeedItem(db, 2, "OPS-SVC", "PCS", 1m, null, 0m, minQty: 100m);
        Exec(db, "UPDATE items SET is_service = 1, is_stocked = 0, item_type = 'Service' WHERE item_id = 2;");
        // C: planned production covers the level (5 free + 50 planned
        // against min 10), so no suggestion.
        SeedItem(db, 3, "OPS-C", "PCS", 1m, null, 0m, minQty: 10m);
        SeedBalance(db, itemId: 3, qty: 5m, avg: 1m);
        Exec(db, $"""
            INSERT INTO mfg_orders (id, company_id, doc_no, doc_date, item_code, qty, unit_code, status, produced_qty, is_deleted)
            VALUES ('{Guid.NewGuid():D}', '{Company}', 9001, '2026-03-10', 'OPS-C', 50, 'PCS', 'Confirmed', 0, 0);
            """);
        // D: lot size rounds the needed quantity up (shortfall 10 -> 25).
        SeedItem(db, 4, "OPS-D", "PCS", 1m, null, 0m, minQty: 100m);
        Exec(db, "UPDATE items SET lot_size = 25 WHERE item_id = 4;");
        SeedBalance(db, itemId: 4, qty: 90m, avg: 1m);

        var planning = new PlanningRepository("SQLite", db.ConnectionString);
        var run = await planning.RunPlanningAsync(Company, Actor);

        Assert.Equal(110m, run.Suggestions.Single(s => s.ItemCode == "OPS-A").Qty);
        Assert.DoesNotContain(run.Suggestions, s => s.ItemCode == "OPS-SVC");
        Assert.DoesNotContain(run.Suggestions, s => s.ItemCode == "OPS-C");
        Assert.Equal(25m, run.Suggestions.Single(s => s.ItemCode == "OPS-D").Qty);
    }

    // ------------------------------------------------------------------
    // Fixtures + helpers
    // ------------------------------------------------------------------

    private static async Task<MfgOrder> SaveStagedOrderAsync(
        MfgOrderRepository repo, decimal qty, decimal rawQty, decimal overhead, decimal stdUnitCost, bool withByProduct,
        string? projectCode = null)
    {
        var order = new MfgOrder
        {
            DocDate = new DateOnly(2026, 3, 10),
            ItemCode = "FG-1",
            ItemName = "Finished",
            Qty = qty,
            UnitCode = "PCS",
            WarehouseCode = "1",
            OverheadAmount = overhead,
            StandardUnitCost = stdUnitCost,
            ProjectCode = projectCode,
            Lines = new List<MfgOrderLine>
            {
                new() { LineKind = MfgLineKinds.Raw, ItemCode = "RM-1", ItemName = "Raw", Qty = rawQty, UnitCode = "KG", UnitCost = 999m, StandardUnitCost = 2m }
            }
        };
        if (withByProduct)
            order.Lines.Add(new MfgOrderLine
            {
                LineKind = MfgLineKinds.ByProduct, ItemCode = "BP-1", ItemName = "By-product",
                Qty = 2m, UnitCode = "PCS", CostSharePct = 10m
            });
        await repo.SaveDraftAsync(Company, order, Actor);
        var loaded = await repo.GetByDocNoAsync(Company, order.DocNo);
        Assert.NotNull(loaded);
        return loaded!;
    }

    private static void SeedItem(TestDb db, long id, string code, string unit1, decimal unit1Factor,
        string? unit2, decimal unit2Factor, decimal avgCost = 0m, decimal minQty = 0m, decimal reorderQty = 0m)
    {
        Exec(db, $"""
            INSERT INTO items (item_id, company_id, code, name, is_stocked, avg_cost, is_deleted,
                unit1, unit1_factor, unit2, unit2_factor, min_qty, reorder_qty)
            VALUES ({id}, '{Company}', '{code}', '{code}', 1, {Num(avgCost)}, 0,
                '{unit1}', {Num(unit1Factor)}, {(unit2 is null ? "NULL" : $"'{unit2}'")}, {Num(unit2Factor)}, {Num(minQty)}, {Num(reorderQty)});
            """);
    }

    private static void SeedBalance(TestDb db, long itemId, decimal qty, decimal avg)
    {
        // Opening stock goes through the REAL valuation engine (a receipt
        // movement at an exact total cost): on-hand in this codebase is
        // movement-derived, and the engine maintains balances + layers.
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var transaction = connection.BeginTransaction();
        StockValuationEngine.Apply(connection, transaction, "SQLite",
            new StockMovementRequest(Company, 1, itemId, "2026-01-01", "OPENING", $"OPEN-{itemId}",
                QtyIn: qty, QtyOut: 0m, ReceiptCostAmount: qty * avg, Note: "Test opening stock", Actor: Actor));
        transaction.Commit();
    }

    private static void SeedSalesOrder(TestDb db, string itemCode, decimal qty, string unit)
    {
        Exec(db, $"""
            INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, status, delivery_date)
            VALUES ('{db.CompanyId:D}', 'SO', 'SO-1', '2026-03-10', 'Posted', '2026-03-20');
            """);
        Exec(db, $"""
            INSERT INTO sales_document_lines (doc_id, line_no, item_code, description, unit, qty)
            VALUES ((SELECT doc_id FROM sales_documents WHERE doc_no = 'SO-1'), 1, '{itemCode}', '{itemCode}', '{unit}', {Num(qty)});
            """);
    }

    private static void SeedPurchaseOrder(TestDb db, string itemCode, decimal qty, string unit)
    {
        Exec(db, $"""
            INSERT INTO purchase_documents (company_id, doc_kind, doc_no, doc_date, status)
            VALUES ('{db.CompanyId:D}', 'PO', 'PO-1', '2026-03-10', 'Posted');
            """);
        Exec(db, $"""
            INSERT INTO purchase_document_lines (doc_id, line_no, item_code, description, unit, qty)
            VALUES ((SELECT doc_id FROM purchase_documents WHERE doc_no = 'PO-1'), 1, '{itemCode}', '{itemCode}', '{unit}', {Num(qty)});
            """);
    }

    private static decimal OnHand(TestDb db, long itemId)
        => Scalar(db, $"SELECT COALESCE(available_qty, 0) FROM item_stock_balances WHERE company_id = '{Company}' AND warehouse_id = 1 AND item_id = {itemId}");

    private static decimal BalanceValue(TestDb db, long itemId)
        => Scalar(db, $"SELECT COALESCE(available_qty * average_cost, 0) FROM item_stock_balances WHERE company_id = '{Company}' AND warehouse_id = 1 AND item_id = {itemId}");

    private static decimal PurchaseOrderLineQty(TestDb db, long docId, string itemCode)
        => Scalar(db, $"SELECT COALESCE(qty, 0) FROM purchase_document_lines WHERE doc_id = {docId} AND item_code = '{itemCode}'");

    /// <summary>Net (debit - credit) posted to one account by all journal
    /// entries of a staged source type for one order. With
    /// includeReversed, reversal entries (which carry the same source
    /// type via GlPosting's reverse path) are counted too, so a fully
    /// reversed flow nets to exactly zero.</summary>
    private static decimal GlNet(TestDb db, string sourceType, Guid orderId, string accountCode, bool includeReversed = false)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COALESCE(SUM(l.debit - l.credit), 0)
            FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.source_doc_type = $type AND e.source_doc_id LIKE $prefix
              AND a.account_code = $account AND ($all = 1 OR e.status = 1);
            """;
        cmd.Parameters.AddWithValue("$type", sourceType);
        cmd.Parameters.AddWithValue("$prefix", orderId.ToString("D") + "%");
        cmd.Parameters.AddWithValue("$account", accountCode);
        cmd.Parameters.AddWithValue("$all", includeReversed ? 1 : 0);
        return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static decimal Scalar(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static void Exec(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    private static string Num(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public required Guid CompanyId { get; init; }
        public string ConnectionString => $"Data Source={DbPath};";
        public void Dispose()
        {
            AppState.ClearCompany();
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "mfg-build-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "mfg.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";

        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        PointAppAt(dbPath);
        AppState.SetCompany(Company, "MFG Test Co", "MFG Test Co");

        var db = new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
        Exec(db, $"""
            INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en)
            VALUES ('{companyId:D}', '{Company}', 'MFG Test Co', 'MFG Test Co');
            """);
        Exec(db, """
            INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted)
            VALUES (1, 'MFG1', 1, 'Main', 'Main', 1, 0);
            """);

        var structure = new AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);
        if (DateTime.Today.Year != 2026)
            await structure.CreateFiscalYearAsync(companyId, DateTime.Today.Year, Actor);
        foreach (var (code, name) in new[]
        {
            ("1203", "Inventory"), ("1211", "Work in Progress"), ("1212", "Finished Goods"),
            ("401", "COGS"), ("406", "Inventory Variances and Adjustments"),
            ("409", "Applied Manufacturing Overhead")
        })
        {
            AccRepo.Save(null, new AccRepo.AccRec(
                string.Empty, code, null, name, name, "Postable", "Active", "Low", "Unspecified",
                false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
                renumberDescendants: false);
        }
        return db;
    }

    private static void PointAppAt(string sqlitePath)
    {
        var settings = AppCfgSvc.Current;
        settings.ConnectionStrings["Default"] = new ConnectionStringSettings
        {
            Provider = "SQLite",
            ConnectionString = sqlitePath
        };
        settings.Database ??= new DatabaseSettings();
        settings.Database.DefaultProvider = "SQLite";
    }
}
