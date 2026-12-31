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
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Phase B 054 — batch/serial tracking (migration 054). Pins, against
/// real migrated SQLite databases, the engine's allocation contract:
///   * FEFO issue allocation (earliest expiry first, receipt order as
///     tie-break) with allocations recorded and per-batch balances exact;
///   * serial lifecycle: receipt of named serials, issue of one named
///     serial, double-issue refused with INV-6007, duplicate receipt
///     refused with INV-6008;
///   * a linked return re-enters the ORIGINAL batch;
///   * an untracked item posts exactly as the pre-054 baseline
///     (no allocation rows at all);
///   * a tracked receipt without batch data fails with INV-6005 and
///     writes nothing;
///   * an expired batch cannot be issued (INV-6010) unless the
///     recorded override is asserted;
///   * BatchSerialService.GetExpiredBatches (the ExpiredWin data rule)
///     returns exactly the expired + near-expiry batches with stock;
///   * manual serial lifecycle (Reserved/Quarantine/Scrapped): held
///     serials cannot issue, Delivered/Consumed are movement-only,
///     Scrapped is terminal and cannot be resurrected.
/// Execution requires Windows (net8.0-windows testhost); the same
/// scenarios are verified headlessly on Linux by the 054 harness
/// (see docs/BUILD_PHASEB_054.md).
/// </summary>
public class BatchSerialEngineTests
{
    private const string CompanyCode = "B54";

    [Fact]
    public async Task BatchIssue_AllocatesFefo_AllocationsAndBatchBalancesExact()
    {
        using var db = await SeededAsync();
        SeedItem(db, 61, hasBatch: true, hasExpiry: true, shelfLifeDays: 365, alertDays: 30);

        // Receipt order is LATE-expiry first: FIFO would take LATE,
        // FEFO must take EARLY first.
        Apply(db, Req(61, "2026-01-01", "PUR", "P-1", qtyIn: 10m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-LATE", 10m, "2027-06-01") }));
        Apply(db, Req(61, "2026-01-02", "PUR", "P-2", qtyIn: 10m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-EARLY", 10m, "2026-06-01") }));

        var issue = Apply(db, Req(61, "2026-01-03", "SAL", "S-1", qtyOut: 12m));
        var allocs = issue.AllocationRecords;
        Assert.Equal(2, allocs.Count);
        Assert.Equal("B-EARLY", allocs[0].BatchNo);
        Assert.Equal(-10m, allocs[0].Qty);
        Assert.Equal("B-LATE", allocs[1].BatchNo);
        Assert.Equal(-2m, allocs[1].Qty);

        Assert.Equal(0m, BatchBalance(db, "B-EARLY"));
        Assert.Equal(8m, BatchBalance(db, "B-LATE"));
        var (qty, _) = Balance(db, 61);
        Assert.Equal(8m, qty);
    }

    [Fact]
    public async Task SerialIssue_NamedSerialOut_OthersRemain_DoubleIssueRefused()
    {
        using var db = await SeededAsync();
        SeedItem(db, 62, hasSerial: true);
        Apply(db, Req(62, "2026-01-01", "PUR", "P-1", qtyIn: 3m, receiptCost: 50m,
            serials: new[] { new SerialSelection("SN-1"), new SerialSelection("SN-2"), new SerialSelection("SN-3") }));

        var issue = Apply(db, Req(62, "2026-01-02", "SAL", "S-1", qtyOut: 1m,
            serials: new[] { new SerialSelection("SN-2") }));
        Assert.Equal("SN-2", issue.AllocationRecords.Single().SerialNo);
        Assert.Equal(-1m, issue.AllocationRecords.Single().Qty);

        // BatchSerialService reads committed data only, so statuses
        // are asserted through the test transaction here; the service
        // direction is covered by the trace/expiry facts below.
        Assert.Equal("Delivered", SerialStatus(db, "SN-2"));
        Assert.Equal("InStock", SerialStatus(db, "SN-1"));
        Assert.Equal("InStock", SerialStatus(db, "SN-3"));

        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(62, "2026-01-03", "SAL", "S-2", qtyOut: 1m,
                serials: new[] { new SerialSelection("SN-2") })));
        Assert.Equal(ErrorCodes.SerialUnavailable, ex.Code);
    }

    [Fact]
    public async Task PurchaseReturn_UsesSelectedBatchAndSerialFromExactReceiptLine()
    {
        using var db = await SeededAsync();
        SeedItem(db, 64, hasBatch: true, hasSerial: true);

        Apply(db, Req(64, "2026-01-01", "RCV", "RCV-TRACK-01", qtyIn: 1m, receiptCost: 50m,
            batches: new[] { new BatchAllocationRequest("B-LINE-1", 1m) },
            serials: new[] { new SerialSelection("SN-LINE-1", "B-LINE-1") },
            sourceLineId: 101));
        Apply(db, Req(64, "2026-01-01", "RCV", "RCV-TRACK-01", qtyIn: 1m, receiptCost: 50m,
            batches: new[] { new BatchAllocationRequest("B-LINE-2", 1m) },
            serials: new[] { new SerialSelection("SN-LINE-2", "B-LINE-2") },
            sourceLineId: 102));

        var returned = Apply(db, Req(64, "2026-01-02", "RCR", "RCR-TRACK-01", qtyOut: 1m,
            batches: new[] { new BatchAllocationRequest("B-LINE-1", 1m) },
            serials: new[] { new SerialSelection("SN-LINE-1", "B-LINE-1") },
            originalDocNo: "RCV-TRACK-01",
            sourceLineId: 201, originalSourceLineId: 101));

        Assert.Contains(returned.AllocationRecords, x => x.BatchNo == "B-LINE-1" && x.Qty == -1m);
        Assert.Contains(returned.AllocationRecords, x => x.SerialNo == "SN-LINE-1" && x.Qty == -1m);
        Assert.Equal(0m, BatchBalance(db, "B-LINE-1"));
        Assert.Equal(1m, BatchBalance(db, "B-LINE-2"));
        Assert.Equal("Delivered", SerialStatus(db, "SN-LINE-1"));
        Assert.Equal("InStock", SerialStatus(db, "SN-LINE-2"));
        Assert.Equal(101m, Scalar(db,
            "SELECT original_source_document_line_id FROM item_stock_movements WHERE document_no = 'RCR-TRACK-01';"));
    }

    [Fact]
    public async Task SerialReceipt_DuplicateSerial_RefusedWith6008()
    {
        using var db = await SeededAsync();
        SeedItem(db, 63, hasSerial: true);
        Apply(db, Req(63, "2026-01-01", "PUR", "P-1", qtyIn: 1m, receiptCost: 50m,
            serials: new[] { new SerialSelection("SN-X") }));
        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(63, "2026-01-02", "PUR", "P-2", qtyIn: 1m, receiptCost: 50m,
                serials: new[] { new SerialSelection("SN-X") })));
        Assert.Equal(ErrorCodes.SerialDuplicate, ex.Code);
    }

    [Fact]
    public async Task SerialNormalizedDuplicate_DatabaseRefusesCaseVariant()
    {
        // Migration 223: lookup identity is trim+upper, so the database
        // unique index must refuse 'sn-x' beside live 'SN-X' even when
        // the insert bypasses the service lookup (concurrent receipt).
        using var db = await SeededAsync();
        SeedItem(db, 63, hasSerial: true);
        Apply(db, Req(63, "2026-01-01", "PUR", "P-1", qtyIn: 1m, receiptCost: 50m,
            serials: new[] { new SerialSelection("SN-X") }));
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = db.Tx;
        cmd.CommandText = """
            INSERT INTO stock_serials (company_id, item_id, serial_no, status)
            VALUES (@c, 63, ' sn-x ', 'InStock')
            """;
        cmd.Parameters.AddWithValue("@c", CompanyCode);
        Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());
    }

    [Fact]
    public async Task SalesReturn_ReEntersOriginalBatch()
    {
        using var db = await SeededAsync();
        SeedItem(db, 64, hasBatch: true, hasExpiry: true, shelfLifeDays: 365, alertDays: 30);
        Apply(db, Req(64, "2026-01-01", "PUR", "P-1", qtyIn: 10m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-1", 10m, "2027-01-01") }));
        Apply(db, Req(64, "2026-01-02", "SAL", "S-1", qtyOut: 4m));
        Assert.Equal(6m, BatchBalance(db, "B-1"));

        var ret = Apply(db, Req(64, "2026-01-03", "SRT", "SRT-1", qtyIn: 2m,
            originalDocNo: "S-1"));
        Assert.Equal("B-1", ret.AllocationRecords.Single().BatchNo);
        Assert.Equal(2m, ret.AllocationRecords.Single().Qty);
        Assert.Equal(8m, BatchBalance(db, "B-1"));
    }

    /// <summary>Shared-critical C3 regression: sell A5+B5 with
    /// serials 1-10, then two partial returns of 5. The second
    /// return must take batch B and serials 6-10 (the slices the
    /// first return did not take) — before the fix it re-took A
    /// and serials 1-5, inflating A and stranding 6-10 Delivered.</summary>
    [Fact]
    public async Task PartialSalesReturns_NetPriorSlices_BatchesAndSerialsExact()
    {
        using var db = await SeededAsync();
        SeedItem(db, 74, hasBatch: true, hasSerial: true);
        var serialsA = Enumerable.Range(1, 5)
            .Select(i => new SerialSelection($"SN-{i}", "B-A")).ToArray();
        var serialsB = Enumerable.Range(6, 5)
            .Select(i => new SerialSelection($"SN-{i}", "B-B")).ToArray();
        Apply(db, Req(74, "2026-01-01", "PUR", "P-74", qtyIn: 10m, receiptCost: 10m,
            batches: new[]
            {
                new BatchAllocationRequest("B-A", 5m),
                new BatchAllocationRequest("B-B", 5m)
            },
            serials: serialsA.Concat(serialsB).ToArray()));
        Apply(db, Req(74, "2026-01-02", "SAL", "S-74", qtyOut: 10m,
            batches: new[]
            {
                new BatchAllocationRequest("B-A", 5m),
                new BatchAllocationRequest("B-B", 5m)
            },
            serials: serialsA.Concat(serialsB).ToArray()));
        Assert.Equal(0m, BatchBalance(db, "B-A"));
        Assert.Equal(0m, BatchBalance(db, "B-B"));

        var first = Apply(db, Req(74, "2026-01-03", "SRT", "SRT-74-1", qtyIn: 5m,
            originalDocNo: "S-74"));
        Assert.Contains(first.AllocationRecords, x => x.BatchNo == "B-A" && x.Qty == 5m);
        Assert.Equal(5m, BatchBalance(db, "B-A"));
        Assert.Equal(0m, BatchBalance(db, "B-B"));
        for (var i = 1; i <= 5; i++) Assert.Equal("InStock", SerialStatus(db, $"SN-{i}"));
        for (var i = 6; i <= 10; i++) Assert.Equal("Delivered", SerialStatus(db, $"SN-{i}"));

        var second = Apply(db, Req(74, "2026-01-04", "SRT", "SRT-74-2", qtyIn: 5m,
            originalDocNo: "S-74"));
        Assert.Contains(second.AllocationRecords, x => x.BatchNo == "B-B" && x.Qty == 5m);
        Assert.DoesNotContain(second.AllocationRecords, x => x.BatchNo == "B-A");
        Assert.Equal(5m, BatchBalance(db, "B-A"));
        Assert.Equal(5m, BatchBalance(db, "B-B"));
        for (var i = 1; i <= 10; i++) Assert.Equal("InStock", SerialStatus(db, $"SN-{i}"));
        var (qty, _) = Balance(db, 74);
        Assert.Equal(10m, qty);

        // A third return has nothing left to take: refused loudly,
        // never re-restoring an already-returned slice.
        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(74, "2026-01-05", "SRT", "SRT-74-3", qtyIn: 1m,
                originalDocNo: "S-74")));
        Assert.Equal(ErrorCodes.BatchAllocationMismatch, ex.Code);
    }

    /// <summary>C3, purchase side: receive A5+B5 serials 1-10,
    /// return 5 twice — the second return consumes B / 6-10.</summary>
    [Fact]
    public async Task PartialPurchaseReturns_NetPriorSlices_BatchesAndSerialsExact()
    {
        using var db = await SeededAsync();
        SeedItem(db, 75, hasBatch: true, hasSerial: true);
        var serialsA = Enumerable.Range(1, 5)
            .Select(i => new SerialSelection($"PN-{i}", "B-PA")).ToArray();
        var serialsB = Enumerable.Range(6, 5)
            .Select(i => new SerialSelection($"PN-{i}", "B-PB")).ToArray();
        Apply(db, Req(75, "2026-01-01", "PUR", "P-75", qtyIn: 10m, receiptCost: 10m,
            batches: new[]
            {
                new BatchAllocationRequest("B-PA", 5m),
                new BatchAllocationRequest("B-PB", 5m)
            },
            serials: serialsA.Concat(serialsB).ToArray()));

        var first = Apply(db, Req(75, "2026-01-02", "PRT", "PRT-75-1", qtyOut: 5m,
            originalDocNo: "P-75"));
        Assert.Contains(first.AllocationRecords, x => x.BatchNo == "B-PA" && x.Qty == -5m);
        Assert.Equal(0m, BatchBalance(db, "B-PA"));
        Assert.Equal(5m, BatchBalance(db, "B-PB"));
        for (var i = 1; i <= 5; i++) Assert.Equal("Delivered", SerialStatus(db, $"PN-{i}"));
        for (var i = 6; i <= 10; i++) Assert.Equal("InStock", SerialStatus(db, $"PN-{i}"));

        var second = Apply(db, Req(75, "2026-01-03", "PRT", "PRT-75-2", qtyOut: 5m,
            originalDocNo: "P-75"));
        Assert.Contains(second.AllocationRecords, x => x.BatchNo == "B-PB" && x.Qty == -5m);
        Assert.DoesNotContain(second.AllocationRecords, x => x.BatchNo == "B-PA");
        Assert.Equal(0m, BatchBalance(db, "B-PA"));
        Assert.Equal(0m, BatchBalance(db, "B-PB"));
        for (var i = 1; i <= 10; i++) Assert.Equal("Delivered", SerialStatus(db, $"PN-{i}"));
        var (qty, _) = Balance(db, 75);
        Assert.Equal(0m, qty);
    }

    /// <summary>C3 explicit capture: naming an already-returned
    /// serial on the next partial return is refused, not restored
    /// a second time.</summary>
    [Fact]
    public async Task PartialSalesReturn_ExplicitAlreadyReturnedSerial_Refused()
    {
        using var db = await SeededAsync();
        SeedItem(db, 76, hasBatch: true, hasSerial: true);
        var serials = Enumerable.Range(1, 4)
            .Select(i => new SerialSelection($"EN-{i}", "B-E")).ToArray();
        Apply(db, Req(76, "2026-01-01", "PUR", "P-76", qtyIn: 4m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-E", 4m) },
            serials: serials));
        Apply(db, Req(76, "2026-01-02", "SAL", "S-76", qtyOut: 4m,
            batches: new[] { new BatchAllocationRequest("B-E", 4m) },
            serials: serials));
        Apply(db, Req(76, "2026-01-03", "SRT", "SRT-76-1", qtyIn: 2m,
            originalDocNo: "S-76"));
        Assert.Equal("InStock", SerialStatus(db, "EN-1"));

        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(76, "2026-01-04", "SRT", "SRT-76-2", qtyIn: 1m,
                batches: new[] { new BatchAllocationRequest("B-E", 1m) },
                serials: new[] { new SerialSelection("EN-1", "B-E") },
                originalDocNo: "S-76")));
        Assert.Equal(ErrorCodes.SerialUnavailable, ex.Code);
    }

    /// <summary>Shared-critical C4: a NonStock item (sellable /
    /// purchasable, never stock) is refused by the stock engine
    /// even when a legacy row carries is_stocked inconsistently,
    /// and migration 197's guard refuses persisting that triple.</summary>
    [Fact]
    public async Task NonStockItem_NeverMovesStock_AndGuardRefusesStockedTriple()
    {
        using var db = await SeededAsync();
        ExecSql(db, """
            INSERT INTO items (item_id, company_id, code, name, item_type,
                is_stocked, is_service, is_sold, is_purchased,
                cost_method, allow_negative, is_deleted)
            VALUES (77, 'B54', 'NST-77', 'Non-stock item', 'NonStock',
                0, 0, 1, 1, 'WeightedAvg', 1, 0);
            """);
        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(77, "2026-01-01", "PUR", "P-77", qtyIn: 1m, receiptCost: 10m)));
        Assert.Equal(ErrorCodes.ServiceItemNotStockable, ex.Code);

        // The database guard (migration 197) normalizes the
        // inconsistent triple itself, whoever writes it: a
        // NonStock row can never persist as stocked.
        ExecSql(db, """
            INSERT INTO items (item_id, company_id, code, name, item_type,
                is_stocked, is_service, cost_method, allow_negative, is_deleted)
            VALUES (78, 'B54', 'NST-78', 'Bad triple', 'NonStock',
                1, 0, 'WeightedAvg', 1, 0);
            """);
        using (var check = new SqliteConnection(db.ConnectionString))
        {
            check.Open();
            using var cmd = check.CreateCommand();
            cmd.CommandText = "SELECT is_stocked FROM items WHERE item_id = 78";
            Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
        }
    }

    [Fact]
    public async Task UntrackedItem_PostsExactlyAsBaseline_NoAllocations()
    {
        using var db = await SeededAsync();
        SeedItem(db, 65);
        Apply(db, Req(65, "2026-01-01", "PUR", "P-1", qtyIn: 10m, receiptCost: 10m));
        var issue = Apply(db, Req(65, "2026-01-02", "SAL", "S-1", qtyOut: 4m));
        Assert.Empty(issue.AllocationRecords);
        Assert.Equal(0m, Scalar(db, "SELECT COUNT(*) FROM stock_movement_allocations"));
        var (qty, value) = Balance(db, 65);
        Assert.Equal(6m, qty);
        Assert.Equal(60m, value);
    }

    [Fact]
    public async Task TrackedReceipt_WithoutBatchData_Fails6005_AndWritesNothing()
    {
        using var db = await SeededAsync();
        SeedItem(db, 66, hasBatch: true, hasExpiry: true, shelfLifeDays: 365, alertDays: 30);
        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(66, "2026-01-01", "PUR", "P-1", qtyIn: 5m, receiptCost: 10m)));
        Assert.Equal(ErrorCodes.BatchSerialRequired, ex.Code);
        db.Tx.Rollback();

        // After the posting transaction rolled back, nothing persisted:
        // no movement, no balance, no batch, no allocation.
        using var connection = new SqliteConnection($"Data Source={db.DbPath};");
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT (SELECT COUNT(*) FROM item_stock_movements),"
            + " (SELECT COUNT(*) FROM item_stock_balances),"
            + " (SELECT COUNT(*) FROM stock_batches),"
            + " (SELECT COUNT(*) FROM stock_movement_allocations);";
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        Assert.Equal(0, reader.GetInt32(0));
        Assert.Equal(0, reader.GetInt32(1));
        Assert.Equal(0, reader.GetInt32(2));
        Assert.Equal(0, reader.GetInt32(3));
        // TestDb.Dispose already removed the temp root.
    }

    [Fact]
    public async Task ExpiredBatch_IssueBlocked6010_OverrideAllows()
    {
        using var db = await SeededAsync();
        SeedItem(db, 67, hasBatch: true, hasExpiry: true, shelfLifeDays: 365, alertDays: 30);
        Apply(db, Req(67, "2026-01-01", "PUR", "P-1", qtyIn: 5m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-EXP", 5m, "2026-01-10") }));

        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(67, "2026-02-01", "SAL", "S-1", qtyOut: 2m)));
        Assert.Equal(ErrorCodes.BatchExpired, ex.Code);

        var ok = Apply(db, Req(67, "2026-02-01", "SAL", "S-2", qtyOut: 2m, allowExpired: true));
        Assert.Equal(-2m, ok.AllocationRecords.Single().Qty);
        Assert.Equal(3m, BatchBalance(db, "B-EXP"));
    }

    [Fact]
    public async Task BatchReceipt_ExpiryDefaultsToReceiptPlusShelfLife()
    {
        using var db = await SeededAsync();
        SeedItem(db, 68, hasBatch: true, hasExpiry: true, shelfLifeDays: 90, alertDays: 10);
        Apply(db, Req(68, "2026-01-01", "PUR", "P-1", qtyIn: 5m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-D", 5m) }));
        Assert.Equal("2026-04-01", Text(db,
            "SELECT expiry_date FROM stock_batches WHERE batch_no = 'B-D'"));
    }

    [Fact]
    public async Task ExpiredBatches_ServiceReturnsExactlyExpiredAndNearExpiry()
    {
        var db = await SeededAsync();
        SeedItem(db, 69, hasBatch: true, hasExpiry: true, shelfLifeDays: 365, alertDays: 30);
        Apply(db, Req(69, "2025-12-01", "PUR", "P-1", qtyIn: 5m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-EXP", 5m, "2026-01-15") }));
        Apply(db, Req(69, "2025-12-01", "PUR", "P-2", qtyIn: 3m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-NEAR", 3m, "2026-02-10") }));
        Apply(db, Req(69, "2025-12-01", "PUR", "P-3", qtyIn: 7m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-FAR", 7m, "2027-01-01") }));
        db.Commit();

        var service = new BatchSerialService("SQLite", db.ConnectionString);
        var rows = service.GetExpiredBatches(CompanyCode, new DateOnly(2026, 2, 1));
        Assert.Equal(2, rows.Count);
        var expired = Assert.Single(rows, r => r.BatchNo == "B-EXP");
        Assert.True(expired.IsExpired);
        Assert.Equal(5m, expired.QtyOnHand);
        Assert.Equal(-17, expired.DaysRemaining);
        var near = Assert.Single(rows, r => r.BatchNo == "B-NEAR");
        Assert.False(near.IsExpired);
        Assert.Equal(3m, near.QtyOnHand);
        Assert.Equal(9, near.DaysRemaining);
        db.Dispose();
    }

    [Fact]
    public async Task Trace_BothDirections_AndRecallList()
    {
        var db = await SeededAsync();
        SeedItem(db, 70, hasBatch: true, hasExpiry: true, shelfLifeDays: 365, alertDays: 30);
        var receipt = Apply(db, Req(70, "2026-01-01", "PUR", "P-1", qtyIn: 10m, receiptCost: 10m,
            batches: new[] { new BatchAllocationRequest("B-T", 10m, "2027-01-01") }));
        var issue = Apply(db, Req(70, "2026-01-02", "SAL", "S-1", qtyOut: 3m));
        db.Commit();

        var service = new BatchSerialService("SQLite", db.ConnectionString);
        var batchId = receipt.AllocationRecords.Single().BatchId!.Value;
        var timeline = service.TraceBatch(CompanyCode, batchId);
        Assert.Equal(2, timeline.Count);
        Assert.Equal("P-1", timeline[0].DocumentNo);
        Assert.Equal("S-1", timeline[1].DocumentNo);
        var movementAllocs = service.GetMovementAllocations(issue.MovementId);
        Assert.Equal(batchId, movementAllocs.Single().BatchId);
        Assert.Equal(-3m, movementAllocs.Single().Qty);
        Assert.Single(service.GetBatchRecallList(CompanyCode, batchId));
        db.Dispose();
    }

    // ------------------------------------------------------------------
    // W10 (migration 105): warranty registration derives from the sold
    // serial records above; claims enforce SAL-7026.
    // ------------------------------------------------------------------
    [Fact]
    public async Task Warranty_RegisterFromDocument_UsesCardTerm_IsIdempotent_AndClaimsGateOnExpiry()
    {
        var db = await SeededAsync();
        SeedItem(db, 71, hasSerial: true);
        ExecSql(db, "UPDATE items SET warranty_months = 24 WHERE item_id = 71;");
        Apply(db, Req(71, "2026-01-10", "PUR", "P-W1", qtyIn: 2m, receiptCost: 50m,
            serials: new[] { new SerialSelection("SN-W1"), new SerialSelection("SN-W2") }));
        // The posted invoice the serials leave on (header row only —
        // the scan keys on the document number + its serial movements).
        ExecSql(db, """
            INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, status, party_id, party_name)
            VALUES ('B54', 'SAL', 'S-W1', '2026-01-15', 'Posted', 7, 'Customer One');
            """);
        Apply(db, Req(71, "2026-01-15", "SAL", "S-W1", qtyOut: 2m,
            serials: new[] { new SerialSelection("SN-W1"), new SerialSelection("SN-W2") }));
        db.Commit();

        var service = new WarrantyService("SQLite", db.ConnectionString);
        var first = service.RegisterFromDocument(CompanyCode, null, "S-W1", 12, null, "w10-test");
        Assert.Equal(2, first.Registered);
        Assert.Equal(0, first.Skipped);

        var warranties = service.ListWarranties(CompanyCode);
        Assert.Equal(2, warranties.Count);
        var w1 = Assert.Single(warranties, w => w.SerialNo == "SN-W1");
        Assert.Equal(24, w1.WarrantyMonths);            // card term wins over the 12-month default
        Assert.Equal("2026-01-15", w1.SaleDate);
        Assert.Equal("2028-01-15", w1.ExpiryDate);      // sale date + 24 months, computed once
        Assert.Equal(7, w1.PartyId);
        Assert.Equal("S-W1", w1.SourceDocNo);
        Assert.Equal(WarrantyStatuses.Active, w1.EffectiveStatus(new DateOnly(2027, 1, 1)));
        Assert.Equal(WarrantyStatuses.Expired, w1.EffectiveStatus(new DateOnly(2028, 2, 1)));

        // Idempotent: a re-scan registers nothing twice.
        var second = service.RegisterFromDocument(CompanyCode, null, "S-W1", 12, null, "w10-test");
        Assert.Equal(0, second.Registered);
        Assert.Equal(2, second.Skipped);
        Assert.Equal(2, service.ListWarranties(CompanyCode).Count);

        // A claim inside cover files and decides; deciding twice is SAL-7026.
        var claimId = service.FileClaim(CompanyCode, w1.Id, "Fan stopped", "2026-06-01", "w10-test");
        service.DecideClaim(CompanyCode, claimId, true, WarrantyClaimActions.Repair, "Fan replaced", "w10-test");
        var claim = Assert.Single(service.ListClaims(CompanyCode, w1.Id));
        Assert.Equal(WarrantyClaimDecisions.Approved, claim.Decision);
        Assert.Equal(WarrantyClaimActions.Repair, claim.Action);
        var redecide = Assert.Throws<AppError>(() =>
            service.DecideClaim(CompanyCode, claimId, true, WarrantyClaimActions.Repair, "again", "w10-test"));
        Assert.Equal(ErrorCodes.WarrantyClaimInvalid, redecide.Code);

        // A claim dated after expiry is SAL-7026.
        var expired = Assert.Throws<AppError>(() =>
            service.FileClaim(CompanyCode, w1.Id, "Too late", "2028-02-01", "w10-test"));
        Assert.Equal(ErrorCodes.WarrantyClaimInvalid, expired.Code);
        db.Dispose();
    }

    [Fact]
    public async Task Warranty_ManualRegistration_Void_AndReturnClaimLink()
    {
        var db = await SeededAsync();
        SeedItem(db, 72, hasSerial: true);
        Apply(db, Req(72, "2026-02-01", "PUR", "P-W2", qtyIn: 1m, receiptCost: 80m,
            serials: new[] { new SerialSelection("SN-W3") }));
        Apply(db, Req(72, "2026-02-03", "SAL", "S-W2", qtyOut: 1m,
            serials: new[] { new SerialSelection("SN-W3") }));
        db.Commit();

        var service = new WarrantyService("SQLite", db.ConnectionString);
        var manual = service.RegisterManual(CompanyCode, "SN-W3", 6, null, "w10-test");
        Assert.Equal("S-W2", manual.SourceDocNo);       // from the serial's last outbound movement
        Assert.Equal("2026-02-03", manual.SaleDate);
        Assert.Equal("2026-08-03", manual.ExpiryDate);
        // Idempotent: the same serial returns the same warranty.
        Assert.Equal(manual.Id, service.RegisterManual(CompanyCode, "SN-W3", 6, null, "w10-test").Id);
        Assert.Throws<InvalidOperationException>(() =>
            service.RegisterManual(CompanyCode, "SN-UNKNOWN", 6, null, "w10-test"));

        // A Return approval needs the RMA link (SAL-7026 without it).
        var claimId = service.FileClaim(CompanyCode, manual.Id, "Dead on arrival", "2026-02-10", "w10-test");
        var noRma = Assert.Throws<AppError>(() =>
            service.DecideClaim(CompanyCode, claimId, true, WarrantyClaimActions.Return, "Send it back", "w10-test"));
        Assert.Equal(ErrorCodes.WarrantyClaimInvalid, noRma.Code);
        service.DecideClaim(CompanyCode, claimId, true, WarrantyClaimActions.Return, "Send it back", "w10-test", rmaId: 42);
        Assert.Equal(42, Assert.Single(service.ListClaims(CompanyCode, manual.Id)).RmaId);

        // Void is terminal: no further claims (SAL-7026).
        service.VoidWarranty(CompanyCode, manual.Id, "w10-test");
        var voided = Assert.Throws<AppError>(() =>
            service.FileClaim(CompanyCode, manual.Id, "Another", "2026-02-11", "w10-test"));
        Assert.Equal(ErrorCodes.WarrantyClaimInvalid, voided.Code);
        db.Dispose();
    }

    [Fact]
    public async Task Warranty_Replace_IssuesSerialStockAndGl_TransfersCover_RepairCostPostsGl()
    {
        var db = await SeededAsync();
        SeedItem(db, 73, hasSerial: true);
        ExecSql(db, "UPDATE items SET warranty_months = 12 WHERE item_id = 73;");
        // Fiscal year + GL accounts the execution journals post against.
        ExecSql(db, $"""
            INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed)
            VALUES ('{db.CompanyId:D}', 2026, '', '2026-01-01', '2026-12-31', 1, 0);
            """);
        var yearId = (long)Scalar(db, "SELECT fiscal_year_id FROM fiscal_years WHERE fiscal_year = 2026");
        for (var m = 1; m <= 12; m++)
            ExecSql(db, $"""
                INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status)
                VALUES ('{Guid.NewGuid():D}', '{db.CompanyId:D}', {yearId}, {m}, '2026-{m:D2}', '2026-{m:D2}-01', '{new DateTime(2026, m, 1).AddMonths(1).AddDays(-1):yyyy-MM-dd}', 'OPEN');
                """);
        foreach (var (code, name, type) in new[]
        {
            ("1203", "Inventory", "ASSET"), ("401", "COGS", "EXPENSE"), ("2201", "Payable", "LIABILITY")
        })
            ExecSql(db, $"""
                INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted)
                VALUES ('{Guid.NewGuid():D}', '{db.CompanyId:D}', '{code}', '{name}', '{type}', 1, 1, 0);
                """);
        Apply(db, Req(73, "2026-01-10", "PUR", "P-W3", qtyIn: 3m, receiptCost: 50m,
            serials: new[] { new SerialSelection("SN-C1"), new SerialSelection("SN-R1"), new SerialSelection("SN-S1") }));
        ExecSql(db, """
            INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, status, party_id, party_name)
            VALUES ('B54', 'SAL', 'S-W3', '2026-01-15', 'Posted', 7, 'Customer One');
            """);
        Apply(db, Req(73, "2026-01-15", "SAL", "S-W3", qtyOut: 1m,
            serials: new[] { new SerialSelection("SN-C1") }));
        db.Commit();

        var service = new WarrantyService("SQLite", db.ConnectionString);
        service.RegisterFromDocument(CompanyCode, null, "S-W3", 12, null, "w10-test");
        var warranty = Assert.Single(service.ListWarranties(CompanyCode));
        var claimId = service.FileClaim(CompanyCode, warranty.Id, "Dead", "2026-06-01", "w10-test");

        // The claimed serial itself can never be the replacement; the
        // claim stays Pending and nothing moves.
        Assert.Throws<AppError>(() => service.DecideClaim(CompanyCode, claimId, true,
            WarrantyClaimActions.Replace, "Swap", "w10-test",
            replacementSerialNo: "SN-C1", replacementWarehouseId: 1,
            decisionDate: new DateOnly(2026, 6, 2)));
        Assert.Equal(WarrantyClaimDecisions.Pending,
            Assert.Single(service.ListClaims(CompanyCode, warranty.Id)).Decision);

        service.DecideClaim(CompanyCode, claimId, true,
            WarrantyClaimActions.Replace, "Swap", "w10-test",
            replacementSerialNo: "SN-R1", replacementWarehouseId: 1,
            decisionDate: new DateOnly(2026, 6, 2));
        var claim = Assert.Single(service.ListClaims(CompanyCode, warranty.Id));
        Assert.Equal("SN-R1", claim.ReplacementSerialNo);
        Assert.Equal(1, claim.ReplacementWarehouseId);
        Assert.False(string.IsNullOrWhiteSpace(claim.JournalEntryId));

        using (var check = new SqliteConnection(db.ConnectionString))
        {
            check.Open();
            decimal Q(string sql)
            {
                using var cmd = check.CreateCommand();
                cmd.CommandText = sql;
                return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            // Stock: 3 in - 1 sold - 1 replacement = 1 left (SN-S1).
            Assert.Equal(1m, Q("SELECT available_qty FROM item_stock_balances WHERE item_id = 73 AND warehouse_id = 1"));
            Assert.Equal(1m, Q("SELECT COUNT(*) FROM stock_serials WHERE serial_no = 'SN-R1' AND status = 'Delivered'"));
            // GL: Dr expense 50 / Cr inventory 50 on the WARR journal.
            Assert.Equal(50m, Q("SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE e.source_doc_type = 'WARR' AND a.account_code = '401'"));
            Assert.Equal(-50m, Q("SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE e.source_doc_type = 'WARR' AND a.account_code = '1203'"));
        }
        // Remaining cover transferred to the replacement, same expiry.
        var cover = service.ListWarranties(CompanyCode);
        Assert.Equal(2, cover.Count);
        Assert.Equal(warranty.ExpiryDate,
            cover.Single(w => w.SerialNo == "SN-R1").ExpiryDate);

        // A positive-cost repair posts Dr expense / Cr payable.
        var repairClaimId = service.FileClaim(CompanyCode, warranty.Id, "Fan noisy", "2026-06-10", "w10-test");
        service.DecideClaim(CompanyCode, repairClaimId, true,
            WarrantyClaimActions.Repair, "Fan replaced", "w10-test",
            repairCost: 25m, repairCreditAccountCode: "2201",
            decisionDate: new DateOnly(2026, 6, 11));
        var repair = service.ListClaims(CompanyCode, warranty.Id).Single(c => c.Id == repairClaimId);
        Assert.Equal(25m, repair.RepairCost);
        Assert.False(string.IsNullOrWhiteSpace(repair.JournalEntryId));

        // Repair PARTS leave stock and expense in the same journal:
        // the remaining unit (SN-S1, cost 50) as a part plus 10
        // external cost = 60 total, stock empty, Dr 401 60 /
        // Cr 1203 50 / Cr 2201 10 on the claim journal.
        var partsClaimId = service.FileClaim(CompanyCode, warranty.Id, "Board dead", "2026-06-15", "w10-test");
        service.DecideClaim(CompanyCode, partsClaimId, true,
            WarrantyClaimActions.Repair, "Board swapped", "w10-test",
            repairCost: 10m, repairCreditAccountCode: "2201",
            decisionDate: new DateOnly(2026, 6, 16),
            repairParts: new[] { new WarrantyRepairPart(73, 1, 1m, "SN-S1") });
        var partsClaim = service.ListClaims(CompanyCode, warranty.Id).Single(c => c.Id == partsClaimId);
        Assert.Equal(60m, partsClaim.RepairCost);
        // Migration 186: the issued part line is persisted with its
        // item snapshot, warehouse, serial and valuation cost.
        var persistedPart = Assert.Single(service.ListClaimParts(CompanyCode, partsClaimId));
        Assert.Equal(73, persistedPart.ItemId);
        Assert.Equal(1, persistedPart.WarehouseId);
        Assert.Equal(1m, persistedPart.Qty);
        Assert.Equal("SN-S1", persistedPart.SerialNo);
        Assert.Equal(50m, persistedPart.TotalCost);
        Assert.Equal(50m, persistedPart.UnitCost);
        Assert.Contains(service.ListPartItems(CompanyCode), m => m.ItemId == 73);
        Assert.Contains(service.ListWarehouses(CompanyCode), w => w.WarehouseId == 1);
        using (var check = new SqliteConnection(db.ConnectionString))
        {
            check.Open();
            decimal Q(string sql)
            {
                using var cmd = check.CreateCommand();
                cmd.CommandText = sql;
                return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            Assert.Equal(0m, Q("SELECT available_qty FROM item_stock_balances WHERE item_id = 73 AND warehouse_id = 1"));
            Assert.Equal(60m, Q($"SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE e.source_doc_type = 'WARR' AND e.source_doc_id = '{partsClaimId}' AND a.account_code = '401'"));
            Assert.Equal(-50m, Q($"SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE e.source_doc_type = 'WARR' AND e.source_doc_id = '{partsClaimId}' AND a.account_code = '1203'"));
            Assert.Equal(-10m, Q($"SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE e.source_doc_type = 'WARR' AND e.source_doc_id = '{partsClaimId}' AND a.account_code = '2201'"));
        }
        db.Dispose();
    }


    [Fact]
    public void SerialRange_Expand_PreservesPaddingPrefixAndStep()
    {
        var range = SerialRange.Expand("LT-0001", 1452);
        Assert.Equal(1452, range.Count);
        Assert.Equal("LT-0001", range[0]);
        Assert.Equal("LT-1452", range[^1]);
        Assert.Equal(new[] { "A98", "A100", "A102" }, SerialRange.Expand("A98", 3, step: 2));
        Assert.Equal(new[] { "ONLY" }, SerialRange.Expand("ONLY", 1));
        Assert.Throws<ArgumentException>(() => SerialRange.Expand("ONLY", 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => SerialRange.Expand("LT-1", 0));
    }

    [Fact]
    public void SerialRange_ParseList_PasteSeparatorsAndDuplicates()
    {
        var (serials, duplicates) = SerialRange.ParseList(
            "SN-1\nSN-2, sn-1; SN-3\tSN-4\r\n");
        Assert.Equal(new[] { "SN-1", "SN-2", "SN-3", "SN-4" }, serials);
        Assert.Equal(new[] { "sn-1" }, duplicates);
    }

    [Fact]
    public async Task SerialIdentity_CaseInsensitive_DuplicateRefused_IssueByOtherCase()
    {
        using var db = await SeededAsync();
        SeedItem(db, 65, hasSerial: true);
        Apply(db, Req(65, "2026-01-01", "PUR", "P-65", qtyIn: 1m, receiptCost: 10m,
            serials: new[] { new SerialSelection("AbC-9") }));
        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(65, "2026-01-02", "PUR", "P-66", qtyIn: 1m, receiptCost: 10m,
                serials: new[] { new SerialSelection("aBc-9") })));
        Assert.Equal(ErrorCodes.SerialDuplicate, ex.Code);
        Apply(db, Req(65, "2026-01-03", "SAL", "S-65", qtyOut: 1m,
            serials: new[] { new SerialSelection("ABC-9") }));
        Assert.Equal("Delivered", SerialStatus(db, "AbC-9"));
    }

    [Fact]
    public async Task TransferCopy_MovesSerialToTarget_DoubleCopyRefused()
    {
        using var db = await SeededAsync();
        SeedItem(db, 66, hasSerial: true);
        ExecSql(db, $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_en, is_deleted) VALUES (2, '{CompanyCode}', 2, 'Branch', 0);");
        Apply(db, Req(66, "2026-01-01", "PUR", "P-67", qtyIn: 2m, receiptCost: 10m,
            serials: new[] { new SerialSelection("TR-1"), new SerialSelection("TR-2") }));
        var outbound = Apply(db, Req(66, "2026-01-02", "TRANSFER_OUT", "TRF-1", qtyOut: 1m,
            serials: new[] { new SerialSelection("TR-1") }));
        Apply(db, Req(66, "2026-01-02", "TRANSFER_IN", "TRF-1", qtyIn: 1m,
            warehouseId: 2, sourceMovementId: outbound.MovementId));
        Assert.Equal("InStock", SerialStatus(db, "TR-1"));
        Assert.Equal(2m, Scalar(db,
            "SELECT current_warehouse_id FROM stock_serials WHERE serial_no = 'TR-1';"));
        // Applying the same source copy again must refuse, not
        // teleport the serial back / duplicate its identity.
        var ex = Assert.Throws<AppError>(() =>
            Apply(db, Req(66, "2026-01-03", "TRANSFER_IN", "TRF-1B", qtyIn: 1m,
                warehouseId: 1, sourceMovementId: outbound.MovementId)));
        Assert.Equal(ErrorCodes.SerialUnavailable, ex.Code);
    }


    [Fact]
    public async Task SerialLifecycle_ReservedQuarantineScrapped_CannotIssueOrResurrect()
    {
        var db = await SeededAsync();
        SeedItem(db, 67, hasSerial: true);
        Apply(db, Req(67, "2026-01-01", "PUR", "P-70", qtyIn: 3m, receiptCost: 10m,
            serials: new[]
            {
                new SerialSelection("LC-1"), new SerialSelection("LC-2"),
                new SerialSelection("LC-3")
            }));
        var ids = new Dictionary<string, long>();
        foreach (var no in new[] { "LC-1", "LC-2", "LC-3" })
            ids[no] = (long)Scalar(db,
                $"SELECT serial_id FROM stock_serials WHERE serial_no = '{no}';");
        db.Commit();

        var service = new BatchSerialService("SQLite", db.ConnectionString);
        string StatusOf(string no)
        {
            using var c = new SqliteConnection(db.ConnectionString);
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT status FROM stock_serials WHERE serial_no = '{no}';";
            return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)!;
        }
        void ApplyCommitted(StockMovementRequest request)
        {
            using var c = new SqliteConnection(db.ConnectionString);
            c.Open();
            using var tx = c.BeginTransaction();
            try
            {
                StockValuationEngine.Apply(c, tx, "SQLite", request);
                tx.Commit();
            }
            catch { tx.Rollback(); throw; }
        }

        // Reserve: a reserved serial cannot be issued.
        Assert.Equal("Reserved",
            service.TransitionSerial(CompanyCode, ids["LC-1"], "Reserved", "serial-test"));
        var reservedIssue = Assert.Throws<AppError>(() =>
            ApplyCommitted(Req(67, "2026-01-02", "SAL", "S-70", qtyOut: 1m,
                serials: new[] { new SerialSelection("LC-1") })));
        Assert.Equal(ErrorCodes.SerialUnavailable, reservedIssue.Code);
        Assert.Equal("Reserved", StatusOf("LC-1"));

        // Release back to stock, then the same issue succeeds exactly.
        Assert.Equal("InStock",
            service.TransitionSerial(CompanyCode, ids["LC-1"], "InStock", "serial-test"));
        ApplyCommitted(Req(67, "2026-01-03", "SAL", "S-71", qtyOut: 1m,
            serials: new[] { new SerialSelection("LC-1") }));
        Assert.Equal("Delivered", StatusOf("LC-1"));

        // Delivered is movement-only: no manual transition out of it,
        // and no manual transition into it.
        Assert.Equal(ErrorCodes.SerialUnavailable, Assert.Throws<AppError>(() =>
            service.TransitionSerial(CompanyCode, ids["LC-1"], "InStock", "serial-test")).Code);
        Assert.Equal(ErrorCodes.SerialUnavailable, Assert.Throws<AppError>(() =>
            service.TransitionSerial(CompanyCode, ids["LC-2"], "Delivered", "serial-test")).Code);

        // Quarantine -> Scrapped is terminal: cannot issue, cannot
        // return-receive back to life, cannot transition anywhere.
        Assert.Equal("Quarantine",
            service.TransitionSerial(CompanyCode, ids["LC-2"], "Quarantine", "serial-test"));
        Assert.Equal("Scrapped",
            service.TransitionSerial(CompanyCode, ids["LC-2"], "Scrapped", "serial-test"));
        Assert.Equal(ErrorCodes.SerialUnavailable, Assert.Throws<AppError>(() =>
            ApplyCommitted(Req(67, "2026-01-04", "SAL", "S-72", qtyOut: 1m,
                serials: new[] { new SerialSelection("LC-2") }))).Code);
        Assert.Equal(ErrorCodes.SerialUnavailable, Assert.Throws<AppError>(() =>
            service.TransitionSerial(CompanyCode, ids["LC-2"], "InStock", "serial-test")).Code);
        Assert.Equal("Scrapped", StatusOf("LC-2"));

        // Unknown lifecycle status is refused, never written.
        Assert.Equal(ErrorCodes.SerialUnavailable, Assert.Throws<AppError>(() =>
            service.TransitionSerial(CompanyCode, ids["LC-3"], "Flying", "serial-test")).Code);
        Assert.Equal("InStock", StatusOf("LC-3"));
        db.Dispose();
    }

    private static void ExecSql(TestDb db, string sql)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = db.Tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // ---------------- Helpers ----------------

    private static StockMovementRequest Req(
        long itemId, string date, string type, string docNo,
        decimal qtyIn = 0m, decimal qtyOut = 0m,
        decimal? receiptCost = null,
        IReadOnlyList<BatchAllocationRequest>? batches = null,
        IReadOnlyList<SerialSelection>? serials = null,
        string? originalDocNo = null, bool allowExpired = false,
        long? sourceLineId = null, long? originalSourceLineId = null,
        long warehouseId = 1, long? sourceMovementId = null)
        => new(CompanyCode, warehouseId, itemId, date, type, docNo,
               qtyIn, qtyOut, ReceiptUnitCost: receiptCost,
               BatchAllocations: batches, Serials: serials,
               OriginalDocumentNo: originalDocNo, AllowExpiredBatchIssue: allowExpired,
               SourceDocumentLineId: sourceLineId,
               OriginalSourceDocumentLineId: originalSourceLineId,
               SourceMovementId: sourceMovementId);

    private static StockMovementResult Apply(TestDb db, StockMovementRequest request)
        => StockValuationEngine.Apply(db.Connection, db.Tx, "SQLite", request);

    private static void SeedItem(TestDb db, long id,
        bool hasBatch = false, bool hasSerial = false, bool hasExpiry = false,
        int shelfLifeDays = 0, int alertDays = 0)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = db.Tx;
        cmd.CommandText = $"""
            INSERT INTO items (item_id, company_id, code, name,
                is_stocked, is_service, cost_method, allow_negative, is_deleted,
                has_batch, has_serial, has_expiry, shelf_life_days, alert_before_expiry_days,
                removal_strategy)
            VALUES ({id}, '{CompanyCode}', 'MAT-{id}', 'Item',
                1, 0, 'WeightedAvg', 1, 0,
                {(hasBatch ? 1 : 0)}, {(hasSerial ? 1 : 0)}, {(hasExpiry ? 1 : 0)},
                {shelfLifeDays}, {alertDays}, 'FIFO');
            """;
        cmd.ExecuteNonQuery();
    }

    private static (decimal Qty, decimal Value) Balance(TestDb db, long itemId)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = db.Tx;
        cmd.CommandText = $"SELECT available_qty, stock_value FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = 1 AND item_id = {itemId};";
        using var reader = cmd.ExecuteReader();
        Assert.True(reader.Read());
        return (reader.GetDecimal(0), reader.GetDecimal(1));
    }

    private static decimal BatchBalance(TestDb db, string batchNo)
        => Scalar(db, $"""
            SELECT COALESCE(bb.qty_on_hand, 0) FROM stock_batch_balances bb
            JOIN stock_batches b ON b.batch_id = bb.batch_id
            WHERE b.batch_no = '{batchNo}' AND bb.warehouse_id = 1;
            """);

    private static string SerialStatus(TestDb db, string serialNo)
        => Text(db, $"SELECT status FROM stock_serials WHERE serial_no = '{serialNo}'")!;

    private static decimal Scalar(TestDb db, string sql)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = db.Tx;
        cmd.CommandText = sql;
        return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static string? Text(TestDb db, string sql)
    {
        using var cmd = db.Connection.CreateCommand();
        cmd.Transaction = db.Tx;
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "batch54-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "batch54.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";

        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        // 054 storage exists on the migrated schema.
        using (var probe = new SqliteConnection(connectionString))
        {
            probe.Open();
            using var cmd = probe.CreateCommand();
            cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name IN ('stock_batches','stock_batch_balances','stock_serials','stock_movement_allocations');";
            Assert.Equal(4, Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture));
        }

        PointAppAt(dbPath);
        AppState.SetCompany(CompanyCode, "Batch54 Test Co", "Batch54 Test Co");

        using (var seed = new SqliteConnection(connectionString))
        {
            seed.Open();
            using var cmd = seed.CreateCommand();
            cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ($id, $code, 'Batch54 Test Co', 'Batch54 Test Co');";
            cmd.Parameters.AddWithValue("$id", companyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", CompanyCode);
            cmd.ExecuteNonQuery();
            using var wh = seed.CreateCommand();
            wh.CommandText = $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_en, is_deleted) VALUES (1, '{CompanyCode}', 1, 'Main', 0);";
            wh.ExecuteNonQuery();
        }

        var connection = new SqliteConnection(connectionString);
        connection.Open();
        var tx = connection.BeginTransaction();
        return new TestDb
        {
            Root = root, DbPath = dbPath, CompanyId = companyId,
            Connection = connection, Tx = tx
        };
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

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string DbPath { get; init; }
        public required Guid CompanyId { get; init; }
        public required SqliteConnection Connection { get; init; }
        public required SqliteTransaction Tx { get; init; }
        public string ConnectionString => $"Data Source={DbPath};";
        private bool _committed;
        private bool _disposed;

        public void Commit()
        {
            if (_committed) return;
            Tx.Commit();
            _committed = true;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (!_committed)
            {
                try { Tx.Rollback(); } catch { /* already completed */ }
            }
            Tx.Dispose();
            Connection.Dispose();
            AppState.ClearCompany();
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Root))
                Directory.Delete(Root, recursive: true);
        }
    }
}
