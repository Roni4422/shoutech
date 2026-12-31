using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// BUILD POS (migration 066) — pins, against real migrated SQLite
/// databases:
///   * the pure tender math: a 60 cash / 40 card split settles a 100
///     bill with no change; cash tendered 70 applied 60 gives 10
///     change; a mismatch is POS-1004; on-account for a walk-in is
///     POS-1005; expected cash = opening + cash sales − cash refunds;
///   * the session gate: no open session refuses with POS-1001,
///     session-less without the bypass refuses with POS-1010, and a
///     posting naming a closed session refuses inside InvRepo.Post
///     leaving the document Draft;
///   * a split-tender sale posts GL Dr Cash 60 / Dr Bank 40 (never a
///     single-method leg), records both tenders in the posting
///     transaction, and links the document to its session;
///   * an on-account sale for a named customer settles exactly the
///     collected part through party_ledger (step 4 extended, not
///     forked): debit 100, settlement credit 70, balance 30; a walk-in
///     writes no party_ledger rows at all;
///   * a partial POS return of 1 of 2 restores stock by 1, mirrors
///     the settlement pro-rata, drops the original's paid_amount by
///     the refund, and a further return of 2 is POS-1006;
///   * a held bill persists and recalls with identical lines/totals,
///     and cannot be recalled twice (POS-1009);
///   * a terminal's configured cash account carries its cash
///     tenders, drawer movements and the shift-close PCL entry
///     (canonical Cash 131 is only the unconfigured fallback), and
///     reopening mirrors the exact accounts the close used;
///   * a POS sale earns sales commission inside its posting
///     transaction (net-of-tax base, document rep or the company's
///     default-rep setting) and a POS return claws it back;
///   * the Z close: expected = opening + net cash tenders exactly,
///     variance = counted − expected, and the close journals the
///     over/short (PCL: short Dr 518 / over Cr 306 against Cash, or
///     counted cash to the terminal closing account); reopening
///     reverses that journal and the session together, and the
///     generic journal reversal refuses PCL entries.
/// Execution requires Windows (net8.0-windows testhost); the
/// repository/service scenarios are verified headlessly by
/// ~/workspace/research/build-pos/pos_harness.py (see
/// docs/BUILD_POS.md).
/// </summary>
public class PosBuildTests
{
    private const string Actor = "pos-test";
    private const string CompanyCode = "POS1";
    private static readonly Func<InvDoc, IReadOnlyDictionary<int, LineBatchSerialCapture>?> NoCapture =
        _ => new Dictionary<int, LineBatchSerialCapture>();

    // ------------------------------------------------------------------
    // Pure tender math
    // ------------------------------------------------------------------

    [Fact]
    public void TenderMath_Split60Cash40Card_Settles100_NoChange()
    {
        var tenders = new List<PosTender>
        {
            new() { TenderType = PosTenderTypes.Cash, Amount = 60m, TenderedAmount = 60m },
            new() { TenderType = PosTenderTypes.Card, Amount = 40m }
        };
        Assert.Equal(0m, PosTenderMath.ValidateSaleTenders(100m, tenders, hasParty: false));
        Assert.Equal(100m, PosTenderMath.CollectedAmount(tenders));
        Assert.Equal(60m, PosTenderMath.CashApplied(tenders));
        Assert.Equal(40m, PosTenderMath.CardApplied(tenders));
    }

    [Fact]
    public void TenderMath_OverTenderedCash_ChangeIsExcessOnly()
    {
        var tenders = new List<PosTender>
        {
            new() { TenderType = PosTenderTypes.Cash, Amount = 60m, TenderedAmount = 70m },
            new() { TenderType = PosTenderTypes.Card, Amount = 40m }
        };
        Assert.Equal(10m, PosTenderMath.ValidateSaleTenders(100m, tenders, hasParty: false));
    }

    [Fact]
    public void TenderMath_Mismatch_ThrowsPos1004_AndWalkInOnAccount_ThrowsPos1005()
    {
        var short_ = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 90m, TenderedAmount = 90m } };
        var error = Assert.Throws<AppError>(() => PosTenderMath.ValidateSaleTenders(100m, short_, hasParty: false));
        Assert.Equal(ErrorCodes.PosTenderMismatch, error.Code);

        var onAccount = new List<PosTender> { new() { TenderType = PosTenderTypes.OnAccount, Amount = 100m } };
        var error2 = Assert.Throws<AppError>(() => PosTenderMath.ValidateSaleTenders(100m, onAccount, hasParty: false));
        Assert.Equal(ErrorCodes.PosTenderInvalid, error2.Code);
    }

    [Fact]
    public void TenderMath_ExpectedCash_AndProRata()
    {
        var tenders = new List<PosTender>
        {
            new() { TenderType = PosTenderTypes.Cash, Amount = 60m },
            new() { TenderType = PosTenderTypes.Card, Amount = 40m },
            new() { TenderType = PosTenderTypes.Cash, Amount = -20m, DocKind = "SRT" }
        };
        Assert.Equal(240m, PosTenderMath.ExpectedCash(200m, tenders));
        Assert.Equal(25m, PosTenderMath.ProRata(100m, 50m, 200m));
        Assert.Equal(0m, PosTenderMath.ProRata(100m, 50m, 0m));
    }

    [Fact]
    public void ReturnMath_ExceedingReturnable_ThrowsPos1006()
    {
        var original = new PosOriginalBill
        {
            DocId = 5, DocNo = "POS-2026-0001", GrandTotal = 100m, PaidAmount = 100m,
            Lines = { new PosReturnableLine(1, 42, "MAT-42", "Item", "pcs", 2m, 50m, 0m, 0m, 1, 1m) }
        };
        var error = Assert.Throws<AppError>(() =>
            PosTenderMath.ValidateReturnQuantities(original, new Dictionary<int, decimal> { [1] = 2m }));
        Assert.Equal(ErrorCodes.PosReturnExceedsSold, error.Code);
        PosTenderMath.ValidateReturnQuantities(original, new Dictionary<int, decimal> { [1] = 1m });
    }

    // ------------------------------------------------------------------
    // Repository / service integration
    // ------------------------------------------------------------------

    [Fact]
    public async Task SessionGate_NoSession_Pos1001_SessionlessWithoutBypass_Pos1010_WithBypass_Ok()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));

        var error = await Assert.ThrowsAsync<AppError>(() =>
            service.RequireSessionForSaleAsync(CompanyCode, "T1", callerMayBypassSession: true));
        Assert.Equal(ErrorCodes.PosNoOpenSession, error.Code);

        await service.SaveSettingsAsync(CompanyCode, new PosSettings { AllowSessionless = true, DefaultTerminalCode = "T1" }, Actor);
        var error2 = await Assert.ThrowsAsync<AppError>(() =>
            service.RequireSessionForSaleAsync(CompanyCode, "T1", callerMayBypassSession: false));
        Assert.Equal(ErrorCodes.PosSessionlessNotAllowed, error2.Code);
        Assert.Null(await service.RequireSessionForSaleAsync(CompanyCode, "T1", callerMayBypassSession: true));

        var missingWarehouse = await Assert.ThrowsAsync<AppError>(() =>
            service.OpenSessionAsync(CompanyCode, "T1", "Cashier", null, "SAR", 200m, Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, missingWarehouse.Code);

        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);
        var error3 = await Assert.ThrowsAsync<AppError>(() =>
            service.OpenSessionAsync(CompanyCode, "T1", "Other", 1, "SAR", 0m, Actor));
        Assert.Equal(ErrorCodes.PosSessionAlreadyOpen, error3.Code);
        Assert.Equal(session.Id, (await service.RequireSessionForSaleAsync(CompanyCode, "T1", callerMayBypassSession: false))!.Id);
    }

    [Fact]
    public async Task TerminalWarehouse_ResolvesCompanyScopedActiveTerminalDefinition()
    {
        using var db = await SeededAsync();
        await using (var connection = new SqliteConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            await using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO pos_terminals (id, company_id, code, name_en, warehouse_code, is_active, is_deleted) VALUES ('terminal-1', $company, 'T1', 'Main terminal', '1', 1, 0);";
            insert.Parameters.AddWithValue("$company", CompanyCode);
            Assert.Equal(1, await insert.ExecuteNonQueryAsync());
        }

        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        Assert.Equal(1, await service.GetTerminalWarehouseIdAsync(CompanyCode, "T1"));
        Assert.Null(await service.GetTerminalWarehouseIdAsync(CompanyCode, "T2"));
        Assert.Null(await service.GetTerminalWarehouseIdAsync("OTHER", "T1"));
    }

    [Fact]
    public async Task ProductSearch_ReturnsLiveStockForSelectedWarehouse_AndCompanyOnly()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        await using (var connection = new SqliteConnection(db.ConnectionString))
        {
            await connection.OpenAsync();
            await using var update = connection.CreateCommand();
            update.CommandText = "UPDATE item_stock_balances SET reserved_qty = 125 WHERE company_id = $company AND warehouse_id = 1 AND item_id = 42;";
            update.Parameters.AddWithValue("$company", CompanyCode);
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
        }

        var products = await repo.SearchProductsAsync(CompanyCode, "MAT-42", warehouseId: 1, limit: 10);
        var product = Assert.Single(products);
        Assert.Equal(1000m, product.OnHandQty);
        Assert.Equal(125m, product.ReservedQty);
        Assert.Equal(875m, product.SellableQty);

        var otherWarehouse = await repo.SearchProductsAsync(CompanyCode, "MAT-42", warehouseId: 2, limit: 10);
        Assert.Equal(0m, Assert.Single(otherWarehouse).SellableQty);

        var noWarehouse = await repo.SearchProductsAsync(CompanyCode, "MAT-42", warehouseId: null, limit: 10);
        Assert.Equal(875m, Assert.Single(noWarehouse).SellableQty);

        var otherCompany = await repo.SearchProductsAsync("OTHER", "MAT-42", warehouseId: 1, limit: 10);
        Assert.Empty(otherCompany);
    }

    [Fact]
    public async Task ProductSearch_MatchesAlternateIdentifiersAndArabicNormalizedNames()
    {
        using var db = await SeededAsync();
        await using (var connection = new SqliteConnection($"Data Source={db.DbPath};"))
        {
            await connection.OpenAsync();
            await using var update = connection.CreateCommand();
            update.CommandText = """
                UPDATE items
                SET alt_code = $alt,
                    manufacturer_code = $manufacturer,
                    unit4_barcode = $barcode,
                    name = $name
                WHERE company_id = $company AND item_id = 42;
                """;
            update.Parameters.AddWithValue("$alt", "ALT-42");
            update.Parameters.AddWithValue("$manufacturer", "MFG-42");
            update.Parameters.AddWithValue("$barcode", "UPC-42");
            update.Parameters.AddWithValue("$name", "\u0623\u062D\u0645\u062F");
            update.Parameters.AddWithValue("$company", CompanyCode);
            Assert.Equal(1, await update.ExecuteNonQueryAsync());
        }

        var repo = new PosRepository("SQLite", $"Data Source={db.DbPath};");
        Assert.Equal("MAT-42", Assert.Single(await repo.SearchProductsAsync(CompanyCode, "ALT-42")).Code);
        Assert.Equal("MAT-42", Assert.Single(await repo.SearchProductsAsync(CompanyCode, "MFG-42")).Code);
        Assert.Equal("MAT-42", Assert.Single(await repo.SearchProductsAsync(CompanyCode, "UPC-42")).Code);
        Assert.Equal("MAT-42", Assert.Single(await repo.SearchProductsAsync(
            CompanyCode, "\u0627\u062D\u0645\u062F")).Code);
    }

    [Fact]
    public async Task HeldBill_Persists_RecallsIdentically_ThenPos1009()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var bill = new PosHeldBill
        {
            Cashier = "Cashier", CurrencyCode = "SAR", BillDiscount = 5m,
            Lines =
            {
                new PosHeldLine { ItemId = 42, ItemCode = "MAT-42", Description = "Item", Unit = "pcs", Qty = 2m, UnitPrice = 50m, TaxRate = 0m },
                new PosHeldLine { ItemId = 43, ItemCode = "MAT-43", Description = "Other", Unit = "pcs", Qty = 1m, UnitPrice = 10m, DiscountPct = 10m, TaxRate = 0m }
            }
        };
        var held = await repo.HoldBillAsync(CompanyCode, bill, Actor);
        Assert.StartsWith("HLD-", held.HeldNo);
        Assert.Equal(104m, held.GrandTotal); // (100 + 9) - 5

        var recalled = await repo.RecallHeldBillAsync(CompanyCode, held.Id, Actor);
        Assert.Equal(held.GrandTotal, recalled.GrandTotal);
        Assert.Equal(2, recalled.Lines.Count);
        Assert.Equal(50m, recalled.Lines[0].UnitPrice);
        Assert.Equal(10m, recalled.Lines[1].DiscountPct);

        var error = await Assert.ThrowsAsync<AppError>(() => repo.RecallHeldBillAsync(CompanyCode, held.Id, Actor));
        Assert.Equal(ErrorCodes.PosHeldBillStateInvalid, error.Code);
        Assert.Empty(await repo.GetHeldBillsAsync(CompanyCode));
    }

    // ------------------------------------------------------------------
    // Posting integration (InvRepo + PosPosting)
    // ------------------------------------------------------------------

    [Fact]
    public async Task SplitSale_PostsSplitGl_TendersAndSessionLink_InsideOneTransaction()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);

        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        var tenders = new List<PosTender>
        {
            new() { TenderType = PosTenderTypes.Cash, Amount = 60m, TenderedAmount = 70m, ChangeAmount = 10m },
            new() { TenderType = PosTenderTypes.Card, Amount = 40m, CardRef = "AUTH-1" }
        };
        var posted = PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);
        Assert.Equal(InvDocStatus.Posted, posted.Status);
        Assert.Equal(100m, posted.PaidAmount);

        // GL: cash leg 60 to 131, card leg 40 to 132, revenue 100.
        var entry = SingleEntry(db, "POS", posted.DocId);
        AssertBalanced(entry);
        Assert.Equal(60m, Line(entry, "131").Debit);
        Assert.Equal(40m, Line(entry, "132").Debit);
        Assert.Equal(100m, Line(entry, "301").Credit);

        // Tenders recorded with the change on the cash row; session link set.
        var recorded = await new PosRepository("SQLite", db.ConnectionString)
            .GetTendersForDocAsync(CompanyCode, posted.DocId, "POS");
        Assert.Equal(2, recorded.Count);
        Assert.Equal(10m, recorded.Single(t => t.TenderType == PosTenderTypes.Cash).ChangeAmount);
        Assert.Equal(session.Id, recorded[0].SessionId);
        Assert.Equal(session.Id.ToString("D"), ScalarString(db,
            $"SELECT pos_session_id FROM sales_documents WHERE doc_id = {posted.DocId}"));
        // Walk-in: no party ledger rows at all.
        Assert.Equal(0m, ScalarDecimal(db, "SELECT COUNT(*) FROM party_ledger"));
    }

    [Fact]
    public async Task OnAccountSale_NamedCustomer_LedgerSettlesCollectedOnly()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);

        var doc = BuildSale(qty: 1m, price: 100m, partyId: 7);
        var tenders = new List<PosTender>
        {
            new() { TenderType = PosTenderTypes.Cash, Amount = 70m, TenderedAmount = 70m },
            new() { TenderType = PosTenderTypes.OnAccount, Amount = 30m }
        };
        var posted = PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);
        Assert.Equal(70m, posted.PaidAmount);
        // Debit 100 (the sale), settlement credit 70 (collected) -> balance 30 owed.
        Assert.Equal(100m, ScalarDecimal(db, "SELECT COALESCE(SUM(debit),0) FROM party_ledger WHERE party_id = 7"));
        Assert.Equal(70m, ScalarDecimal(db, "SELECT COALESCE(SUM(credit),0) FROM party_ledger WHERE party_id = 7"));
        var entry = SingleEntry(db, "POS", posted.DocId);
        Assert.Equal(70m, Line(entry, "131").Debit);
        Assert.Equal(30m, Line(entry, "1201").Debit);
    }

    [Fact]
    public async Task SaleNamingClosedSession_RefusedPos1001_DocStaysDraft()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);
        await service.CloseSessionAsync(CompanyCode, session.Id, 0m, Actor);

        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        InvRepo.SaveDraft(doc);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        var error = Assert.Throws<AppError>(() =>
            InvRepo.Post(doc.DocId, InvDocKind.PosSale, Actor, null, new PosPostingContext(session.Id, tenders)));
        Assert.Equal(ErrorCodes.PosNoOpenSession, error.Code);
        Assert.Equal("Draft", ScalarString(db, $"SELECT status FROM sales_documents WHERE doc_id = {doc.DocId}"));
    }

    [Fact]
    public async Task PartialReturn_RestoresStock_MirrorsSettlement_ThenExcessRefused()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);

        var doc = BuildSale(qty: 2m, price: 50m, partyId: 7);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        var posted = PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);
        Assert.Equal(998m, StockQty(db));

        var original = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        Assert.NotNull(original);

        // A later receipt voucher may also be allocated to this invoice.
        // A POS refund must reduce only the original at-posting allocation,
        // never consume or delete this external receipt allocation.
        long externalPaymentLedgerId;
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var tx = connection.BeginTransaction();
            externalPaymentLedgerId = PartyLedger.WriteEntry(
                connection, tx, "SQLite", CompanyCode, "C", 7,
                "RCV", null, "RCV-EXT-1", "2026-03-10",
                0m, 25m, "SAR", "External receipt allocated after sale",
                exchangeRate: 1m);
            using var allocation = connection.CreateCommand();
            allocation.Transaction = tx;
            allocation.CommandText = """
                INSERT INTO payment_allocations
                    (allocation_id, company_id, party_kind, party_id, payment_ledger_id,
                     doc_table, doc_id, doc_no, amount, allocated_by, note)
                VALUES ($id, $company, 'C', 7, $payment,
                        'SALES', $doc, $docNo, 25, $actor, 'External receipt allocation');
                """;
            allocation.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            allocation.Parameters.AddWithValue("$company", CompanyCode);
            allocation.Parameters.AddWithValue("$payment", externalPaymentLedgerId);
            allocation.Parameters.AddWithValue("$doc", posted.DocId);
            allocation.Parameters.AddWithValue("$docNo", posted.DocNo);
            allocation.Parameters.AddWithValue("$actor", Actor);
            allocation.ExecuteNonQuery();
            tx.Commit();
        }

        // Simulate a foreign-currency settlement: 100 collected with
        // a stored base credit of 375 (rate 3.75). A half refund must
        // mirror only half the base (187.5), not the full 375.
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                UPDATE party_ledger
                SET base_credit = 375, exchange_rate = 3.75
                WHERE company_id = '{CompanyCode}' AND party_id = 7
                  AND doc_id = {posted.DocId} AND doc_kind = 'RCV';
                """;
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }

        var returnKey = PosPosting.NewIdempotencyKey();
        var returned = PosPosting.CreatePosReturn(original!, new Dictionary<int, decimal> { [1] = 1m },
            cashRefund: 50m, cardRefund: 0m, session.Id, "customer changed mind", Actor, NoCapture,
            idempotencyKey: returnKey);
        Assert.Equal(InvDocStatus.Posted, returned.Status);
        Assert.Equal(999m, StockQty(db)); // one unit back in stock
        // Retry with the same attempt key returns the same return:
        // no second SRT, no second refund, stock unchanged.
        var retried = PosPosting.CreatePosReturn(original!, new Dictionary<int, decimal> { [1] = 1m },
            cashRefund: 50m, cardRefund: 0m, session.Id, "customer changed mind", Actor, NoCapture,
            idempotencyKey: returnKey);
        Assert.Equal(returned.DocId, retried.DocId);
        Assert.Equal(999m, StockQty(db));
        Assert.Equal(1m, ScalarDecimal(db,
            $"SELECT COUNT(*) FROM sales_documents WHERE doc_kind = 'SRT' AND status = 'Posted' AND original_doc_id = {posted.DocId}"));

        // The sale/return pair nets to zero for the refunded amount.
        // The separate 25 receipt credit and its allocation remain intact.
        Assert.Equal(150m, ScalarDecimal(db, "SELECT COALESCE(SUM(debit),0) FROM party_ledger WHERE party_id = 7"));
        Assert.Equal(175m, ScalarDecimal(db, "SELECT COALESCE(SUM(credit),0) FROM party_ledger WHERE party_id = 7"));
        Assert.Equal(50m, ScalarDecimal(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {posted.DocId}"));
        Assert.Equal(50m, ScalarDecimal(db, $"""
            SELECT COALESCE(SUM(pa.amount), 0)
            FROM payment_allocations pa
            JOIN party_ledger pl ON pl.ledger_id = pa.payment_ledger_id
            WHERE pa.company_id = '{CompanyCode}' AND pa.doc_id = {posted.DocId}
              AND pl.doc_id = {posted.DocId} AND pl.doc_kind = 'RCV';
            """));
        Assert.Equal(25m, ScalarDecimal(db,
            $"SELECT amount FROM payment_allocations WHERE payment_ledger_id = {externalPaymentLedgerId}"));
        Assert.Equal(187.5m, ScalarDecimal(db, $"""
            SELECT COALESCE(SUM(base_debit), 0) FROM party_ledger
            WHERE party_id = 7 AND doc_id = {returned.DocId}
              AND note LIKE 'POS return refund%';
            """));
        Assert.Equal(0m, ScalarDecimal(db, $"""
            SELECT COALESCE(SUM(base_credit), 0) FROM party_ledger
            WHERE party_id = 7 AND doc_id = {returned.DocId}
              AND note LIKE 'POS return refund%';
            """));

        // Refund tender recorded negative on the return, in the session.
        var refundTenders = await repo.GetTendersForDocAsync(CompanyCode, returned.DocId, "SRT");
        Assert.Equal(-50m, refundTenders.Single().Amount);

        // Only 1 of 2 remains returnable: returning 2 more is POS-1006.
        var original2 = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        Assert.Equal(1m, original2!.Lines[0].QtyAlreadyReturned);
        var error = Assert.Throws<AppError>(() => PosPosting.CreatePosReturn(original2,
            new Dictionary<int, decimal> { [1] = 2m }, 100m, 0m, session.Id, "too many", Actor, NoCapture));
        Assert.Equal(ErrorCodes.PosReturnExceedsSold, error.Code);

        // Z close: expected = 200 opening + 100 cash sale - 50 cash refund = 250.
        var z = await service.CloseSessionAsync(CompanyCode, session.Id, countedCash: 240m, Actor);
        Assert.Equal(250m, z.ExpectedCash);
        Assert.Equal(-10m, z.Variance);
        Assert.Equal(1, z.SalesCount);
        Assert.Equal(1, z.ReturnsCount);
        Assert.Equal(50m, z.CashRefunded);
    }

    [Fact]
    public async Task PartialReturn_MissingOriginalSettlementAllocation_RollsBackEntirePosting()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);

        var sale = BuildSale(qty: 2m, price: 50m, partyId: 7);
        var tenders = new List<PosTender>
        {
            new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m }
        };
        var posted = PosPosting.CompleteSale(sale, session.Id, tenders, Actor, NoCapture);
        Assert.Equal(998m, StockQty(db));

        // Simulate inconsistent legacy data: the at-posting party-ledger
        // settlement exists, but its allocation was removed. The return
        // must fail closed and roll back stock, GL, party ledger and tenders.
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var delete = connection.CreateCommand();
            delete.CommandText = """
                DELETE FROM payment_allocations
                WHERE company_id=$company AND doc_table='SALES' AND doc_id=$doc
                  AND payment_ledger_id IN (
                      SELECT ledger_id FROM party_ledger
                      WHERE company_id=$company AND doc_id=$doc AND doc_kind='RCV');
                """;
            delete.Parameters.AddWithValue("$company", CompanyCode);
            delete.Parameters.AddWithValue("$doc", posted.DocId);
            Assert.Equal(1, delete.ExecuteNonQuery());
        }

        var original = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        Assert.NotNull(original);
        var error = Assert.Throws<InvalidOperationException>(() =>
            PosPosting.CreatePosReturn(original!, new Dictionary<int, decimal> { [1] = 1m },
                cashRefund: 50m, cardRefund: 0m, session.Id, "missing allocation", Actor, NoCapture));
        Assert.Contains("allocation", error.Message.ToLowerInvariant());

        Assert.Equal(998m, StockQty(db));
        Assert.Equal(100m, ScalarDecimal(db,
            $"SELECT paid_amount FROM sales_documents WHERE doc_id = {posted.DocId}"));
        Assert.Equal(0m, ScalarDecimal(db, """
            SELECT COUNT(*) FROM journal_entries
            WHERE source_doc_type='SRT' AND status=1;
            """));
        Assert.Equal(0m, ScalarDecimal(db, """
            SELECT COUNT(*) FROM pos_sale_tenders WHERE doc_kind='SRT';
            """));
        Assert.Equal(1m, ScalarDecimal(db, """
            SELECT COUNT(*) FROM sales_documents
            WHERE doc_kind='SRT' AND status='Draft';
            """));
    }

    // ------------------------------------------------------------------
    // W9: paid-outs, exchanges, discount limits, performance
    // ------------------------------------------------------------------

    [Fact]
    public async Task PaidOut_ReducesExpectedCash_AndCloseVariance_ClosedSessionRefused()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);

        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);

        var expense = await service.RecordSessionExpenseAsync(CompanyCode, session.Id, 30m, "Cleaning supplies", "RCPT-9", Actor);
        Assert.StartsWith("EXP-", expense.ExpenseNo);
        // Drawer GL (migration 180): Dr 518 / Cr 131, journal stamped.
        Assert.False(string.IsNullOrWhiteSpace(expense.JournalRef));
        var drawerEntry = SingleEntry(db, "PDR", expense.Id);
        AssertBalanced(drawerEntry);
        Assert.Equal(30m, Line(drawerEntry, "518").Debit);
        Assert.Equal(30m, Line(drawerEntry, "131").Credit);
        Assert.Equal(expense.JournalRef, ScalarString(db,
            $"SELECT journal_ref FROM pos_session_expenses WHERE expense_no = '{expense.ExpenseNo}'"));
        Assert.Equal(30m, Assert.Single(await repo.GetSessionExpensesAsync(CompanyCode, session.Id)).Amount);

        // Expected cash: 200 opening + 100 cash sale - 30 paid-out = 270.
        var z = await service.GetZReportAsync(CompanyCode, session.Id);
        Assert.Equal(1, z.PaidOutsCount);
        Assert.Equal(30m, z.PaidOutsTotal);
        Assert.Equal(270m, z.ExpectedCash);

        var zero = await Assert.ThrowsAsync<AppError>(() =>
            service.RecordSessionExpenseAsync(CompanyCode, session.Id, 0m, "Free", null, Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, zero.Code);
        var noReason = await Assert.ThrowsAsync<AppError>(() =>
            service.RecordSessionExpenseAsync(CompanyCode, session.Id, 5m, " ", null, Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, noReason.Code);

        var closed = await service.CloseSessionAsync(CompanyCode, session.Id, countedCash: 270m, Actor);
        Assert.Equal(270m, closed.ExpectedCash);
        Assert.Equal(0m, closed.Variance);

        var afterClose = await Assert.ThrowsAsync<AppError>(() =>
            service.RecordSessionExpenseAsync(CompanyCode, session.Id, 5m, "Late", null, Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, afterClose.Code);
    }

    [Fact]
    public async Task PaidIn_AddsToExpectedCash_ZSplitsMovements_InvalidKindRefused()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);

        var paidIn = await service.RecordSessionDrawerMovementAsync(CompanyCode, session.Id,
            PosDrawerMovementKinds.In, 50m, "Float top-up", "TOP-1", Actor);
        Assert.StartsWith("PIN-", paidIn.ExpenseNo);
        Assert.Equal(PosDrawerMovementKinds.In, paidIn.MovementKind);
        // Paid-in GL: Dr 131 / Cr 1217 drawer clearing.
        var paidInEntry = SingleEntry(db, "PDR", paidIn.Id);
        AssertBalanced(paidInEntry);
        Assert.Equal(50m, Line(paidInEntry, "131").Debit);
        Assert.Equal(50m, Line(paidInEntry, "1217").Credit);
        await service.RecordSessionExpenseAsync(CompanyCode, session.Id, 30m, "Cleaning supplies", null, Actor);

        // Expected cash: 200 opening + 50 paid-in - 30 paid-out = 220.
        var z = await service.GetZReportAsync(CompanyCode, session.Id);
        Assert.Equal(1, z.PaidInsCount);
        Assert.Equal(50m, z.PaidInsTotal);
        Assert.Equal(1, z.PaidOutsCount);
        Assert.Equal(30m, z.PaidOutsTotal);
        Assert.Equal(220m, z.ExpectedCash);

        var movements = await repo.GetSessionExpensesAsync(CompanyCode, session.Id);
        Assert.Equal(2, movements.Count);
        Assert.Contains(movements, m => m.MovementKind == PosDrawerMovementKinds.In && m.Amount == 50m);
        Assert.Contains(movements, m => m.MovementKind == PosDrawerMovementKinds.Out && m.Amount == 30m);

        var badKind = await Assert.ThrowsAsync<AppError>(() =>
            service.RecordSessionDrawerMovementAsync(CompanyCode, session.Id, "SIDE", 5m, "x", null, Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, badKind.Code);

        var closed = await service.CloseSessionAsync(CompanyCode, session.Id, countedCash: 220m, Actor);
        Assert.Equal(0m, closed.Variance);
        var afterClose = await Assert.ThrowsAsync<AppError>(() =>
            service.RecordSessionDrawerMovementAsync(CompanyCode, session.Id, PosDrawerMovementKinds.In, 5m, "Late", null, Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, afterClose.Code);
    }

    [Fact]
    public async Task ShiftClose_ShortJournalsOverShort_ReopenReverses_ReclosePostsFresh()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);
        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);

        // Expected 300, counted 270: shortage Dr 518 / Cr 131 (PCL),
        // stamped on the session and the closings register.
        var z = await service.CloseSessionWithDenominationsAsync(CompanyCode, session.Id,
            new List<PosCashDenomination>
            {
                new() { DenominationValue = 100m, Quantity = 2 },
                new() { DenominationValue = 50m, Quantity = 1 },
                new() { DenominationValue = 20m, Quantity = 1 }
            }, Actor);
        Assert.Equal(-30m, z.Variance);
        Assert.False(string.IsNullOrWhiteSpace(z.JournalRef));
        var closeEntry = SingleEntry(db, "PCL", session.Id);
        AssertBalanced(closeEntry);
        Assert.Equal(30m, Line(closeEntry, "518").Debit);
        Assert.Equal(30m, Line(closeEntry, "131").Credit);
        Assert.Equal(z.JournalRef, (await service.GetSessionAsync(CompanyCode, session.Id))!.JournalRef);
        Assert.Equal(z.JournalRef, ScalarString(db,
            $"SELECT journal_ref FROM pos_cash_closings WHERE session_id = '{session.Id:D}' AND status = 'Closed'"));
        Assert.Equal(4m, ScalarDecimal(db,
            $"SELECT COALESCE(SUM(quantity),0) FROM pos_session_denominations WHERE session_id = '{session.Id:D}'"));

        // Double close refused; no second register row or journal.
        var doubleClose = await Assert.ThrowsAsync<AppError>(() =>
            service.CloseSessionAsync(CompanyCode, session.Id, 270m, Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, doubleClose.Code);
        Assert.Equal(1m, ScalarDecimal(db, "SELECT COUNT(*) FROM pos_cash_closings"));
        Assert.Equal(1m, ScalarDecimal(db,
            "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'PCL' AND reversal_of_entry_id IS NULL"));

        // The generic journal reversal cannot desync session and GL.
        var entryId = Guid.Parse(ScalarString(db,
            "SELECT journal_entry_id FROM journal_entries WHERE source_doc_type = 'PCL' AND status = 1")!);
        var journal = new JournalRepository("SQLite", db.ConnectionString);
        var generic = await Assert.ThrowsAsync<AppError>(() =>
            journal.ReverseAsync(entryId, Actor, "manual reversal attempt"));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, generic.Code);
        Assert.Equal(PosSessionStatuses.Closed, (await service.GetSessionAsync(CompanyCode, session.Id))!.Status);

        // Reopen gates: permission, then mandatory reason.
        var gated = new PosService(repo, _ => false);
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            gated.ReopenSessionAsync(CompanyCode, session.Id, "recount", Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        var noReason = await Assert.ThrowsAsync<AppError>(() =>
            service.ReopenSessionAsync(CompanyCode, session.Id, " ", Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, noReason.Code);

        // Reopen reverses the PCL journal and restores the session.
        var reopened = await service.ReopenSessionAsync(CompanyCode, session.Id, "Drawer recount found the missing notes", Actor);
        Assert.Equal(PosSessionStatuses.Open, reopened.Status);
        Assert.Null(reopened.CountedCash);
        Assert.Null(reopened.Variance);
        Assert.Null(reopened.JournalRef);
        Assert.Equal(2m, ScalarDecimal(db,
            $"SELECT status FROM journal_entries WHERE journal_entry_id = '{entryId:D}'"));
        Assert.Equal(1m, ScalarDecimal(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE reversal_of_entry_id = '{entryId:D}' AND status = 1"));
        Assert.Equal("Reversed", ScalarString(db,
            $"SELECT status FROM pos_cash_closings WHERE session_id = '{session.Id:D}'"));
        Assert.Equal(0m, ScalarDecimal(db,
            $"SELECT COUNT(*) FROM pos_session_denominations WHERE session_id = '{session.Id:D}'"));

        // Double reopen refused (session already open).
        var doubleReopen = await Assert.ThrowsAsync<AppError>(() =>
            service.ReopenSessionAsync(CompanyCode, session.Id, "again", Actor));
        Assert.Equal(ErrorCodes.PosSessionStateInvalid, doubleReopen.Code);

        // Reclose over: expected 300, counted 310 -> Dr 131 / Cr 306,
        // a fresh PCL entry (the reversed original does not block it).
        var over = await service.CloseSessionAsync(CompanyCode, session.Id, countedCash: 310m, Actor);
        Assert.Equal(10m, over.Variance);
        var overEntry = SingleEntry(db, "PCL", session.Id);
        AssertBalanced(overEntry);
        Assert.Equal(10m, Line(overEntry, "131").Debit);
        Assert.Equal(10m, Line(overEntry, "306").Credit);
        Assert.NotEqual(z.JournalRef, over.JournalRef);
    }

    [Fact]
    public async Task ShiftClose_ClosingAccountTransfersCounted_ReopenBlockedByNewSession()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO pos_terminals (id, company_id, code, name_en, warehouse_code, cash_account_code, closing_account_code, is_active, is_deleted) VALUES ('terminal-close', $company, 'T1', 'Main terminal', '1', '131', '132', 1, 0);";
            insert.Parameters.AddWithValue("$company", CompanyCode);
            Assert.Equal(1, insert.ExecuteNonQuery());
        }
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);
        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);

        // Expected 300, counted 280: Dr closing (132) 280 + Dr 518 20
        // = Cr Cash 300 (the expectation leaves Cash exactly).
        var z = await service.CloseSessionAsync(CompanyCode, session.Id, countedCash: 280m, Actor);
        Assert.Equal("132", z.ClosingAccountCode);
        var entry = SingleEntry(db, "PCL", session.Id);
        AssertBalanced(entry);
        Assert.Equal(280m, Line(entry, "132").Debit);
        Assert.Equal(20m, Line(entry, "518").Debit);
        Assert.Equal(300m, Line(entry, "131").Credit);

        // A new open session on the terminal blocks reopening the old.
        var next = await service.OpenSessionAsync(CompanyCode, "T1", "NextCashier", 1, "SAR", 0m, Actor);
        var blocked = await Assert.ThrowsAsync<AppError>(() =>
            service.ReopenSessionAsync(CompanyCode, session.Id, "recount", Actor));
        Assert.Equal(ErrorCodes.PosSessionAlreadyOpen, blocked.Code);
        var nextClose = await service.CloseSessionAsync(CompanyCode, next.Id, countedCash: 0m, Actor);
        Assert.Null(nextClose.JournalRef); // zero counted/expected: no entry

        var reopened = await service.ReopenSessionAsync(CompanyCode, session.Id, "recount", Actor);
        Assert.Equal(PosSessionStatuses.Open, reopened.Status);
        // PCL lines (original Reversed + compensating reversal) net
        // to zero on the closing account.
        Assert.Equal(0m, ScalarDecimal(db, """
            SELECT COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0)
            FROM journal_entry_lines l
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            WHERE a.account_code = '132' AND e.source_doc_type = 'PCL' AND e.status IN (1, 2);
            """));
    }

    [Fact]
    public async Task TerminalCashAccount_SaleDrawerAndShiftClose_AllUseConfiguredAccount_ReopenMirrors()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        // A distinct drawer cash account (133), closing to Bank (132):
        // nothing in this session may touch canonical Cash 131.
        AccRepo.Save(null, new AccRepo.AccRec(
            string.Empty, "133", null, "Till Cash", "Till Cash", "Postable", "Active", "Low", "Unspecified",
            false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
            renumberDescendants: false);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = "INSERT INTO pos_terminals (id, company_id, code, name_en, warehouse_code, cash_account_code, bank_account_code, closing_account_code, is_active, is_deleted) VALUES ('terminal-cash', $company, 'T1', 'Main terminal', '1', '133', '132', '132', 1, 0);";
            insert.Parameters.AddWithValue("$company", CompanyCode);
            Assert.Equal(1, insert.ExecuteNonQuery());
        }
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);

        // Cash tender (no payment method named): settles through the
        // terminal cash account, stamped on the tender row and the GL.
        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        var posted = PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);
        Assert.Equal("133", ScalarString(db,
            $"SELECT gl_account_code FROM pos_sale_tenders WHERE doc_id = {posted.DocId}"));
        var saleEntry = SingleEntry(db, "POS", posted.DocId);
        Assert.Equal(100m, Line(saleEntry, "133").Debit);
        Assert.DoesNotContain(saleEntry.Lines, l => l.Code == "131");

        // Drawer paid-out credits the same configured account.
        await service.RecordSessionExpenseAsync(CompanyCode, session.Id, 20m, "Till supplies", null, Actor);
        Assert.Equal(20m, ScalarDecimal(db, """
            SELECT COALESCE(SUM(l.credit),0) FROM journal_entry_lines l
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            WHERE a.account_code = '133' AND e.source_doc_type = 'PDR' AND e.status = 1;
            """));

        // Expected 280 (200 + 100 - 20), counted 260: Dr closing 132
        // 260 + Dr 518 20 = Cr terminal cash 133 280; 131 untouched.
        var z = await service.CloseSessionAsync(CompanyCode, session.Id, countedCash: 260m, Actor);
        Assert.Equal(280m, z.ExpectedCash);
        var entry = SingleEntry(db, "PCL", session.Id);
        AssertBalanced(entry);
        Assert.Equal(260m, Line(entry, "132").Debit);
        Assert.Equal(20m, Line(entry, "518").Debit);
        Assert.Equal(280m, Line(entry, "133").Credit);
        Assert.DoesNotContain(entry.Lines, l => l.Code == "131");

        // Reopen reverses that exact entry: PCL nets to zero on both
        // configured accounts, even after the terminal is
        // reconfigured to canonical Cash in between.
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var update = connection.CreateCommand();
            update.CommandText = "UPDATE pos_terminals SET cash_account_code = '131', closing_account_code = NULL WHERE company_id = $company AND code = 'T1';";
            update.Parameters.AddWithValue("$company", CompanyCode);
            Assert.Equal(1, update.ExecuteNonQuery());
        }
        var reopened = await service.ReopenSessionAsync(CompanyCode, session.Id, "recount", Actor);
        Assert.Equal(PosSessionStatuses.Open, reopened.Status);
        foreach (var code in new[] { "132", "133" })
            Assert.Equal(0m, ScalarDecimal(db, $"""
                SELECT COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0)
                FROM journal_entry_lines l
                JOIN chart_of_accounts a ON a.account_id = l.account_id
                JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
                WHERE a.account_code = '{code}' AND e.source_doc_type = 'PCL' AND e.status IN (1, 2);
                """));
    }

    [Fact]
    public async Task PosSale_CommissionEarnedNetOfTaxViaDefaultRep_ReturnClawsBack()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            void Exec(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            Exec($"INSERT INTO sales_reps (id, company_id, code, name_en) VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'REP-1', 'Rania');");
            // Taxed sale: enable the company tax system with its
            // rule, as every other taxed fixture does.
            Exec($"""
                INSERT INTO company_tax_settings(company_code, country_code, tax_enabled, tax_scheme)
                VALUES ('{CompanyCode}', 'SA', 1, 'VAT');
                INSERT INTO company_tax_rules
                    (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                     rate, calculation_mode, is_recoverable, output_account_code, input_account_code,
                     effective_from, is_default, is_active)
                VALUES ('{CompanyCode}', 'SA', 'VAT15', 'Standard VAT', 'VAT', 'Standard',
                        15, 'Exclusive', 1, '2205', '1205', '2026-01-01', 1, 1);
                """);
            Exec($"""
                INSERT INTO sco_commission_policies
                    (policy_id, company_id, policy_name, basis, rate_pct, rep_scope, rep_code, created_by)
                VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'Rep 10%', 'Sales', 10, 'SpecificRep', 'REP-1', '{Actor}');
                """);
        }
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);

        // No rep on the document and no default rep configured: a POS
        // sale earns nothing, exactly like an invoice.
        var noRep = BuildSale(qty: 1m, price: 50m, partyId: null);
        PosPosting.CompleteSale(noRep, session.Id,
            new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 50m, TenderedAmount = 50m } },
            Actor, NoCapture);
        Assert.Equal(0m, ScalarDecimal(db, "SELECT COUNT(*) FROM sco_commission_entries"));

        // The company's default sales rep setting applies at the till.
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var insert = connection.CreateCommand();
            insert.CommandText = $"INSERT INTO company_options (company_id, default_sales_rep_name) VALUES ('{CompanyCode}', 'REP-1');";
            Assert.Equal(1, insert.ExecuteNonQuery());
        }

        // 2 x 50 + 15% tax = 115 collected; commission is 10% of the
        // net-of-tax 100, generated inside the posting transaction.
        var doc = BuildSale(qty: 2m, price: 50m, partyId: null);
        doc.Lines[0].TaxRate = 15m;
        var posted = PosPosting.CompleteSale(doc, session.Id,
            new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 115m, TenderedAmount = 115m } },
            Actor, NoCapture);
        Assert.Equal("POS", ScalarString(db,
            $"SELECT source_doc_kind FROM sco_commission_entries WHERE source_doc_id = {posted.DocId}"));
        Assert.Equal(100m, ScalarDecimal(db,
            $"SELECT basis_amount FROM sco_commission_entries WHERE source_doc_id = {posted.DocId}"));
        Assert.Equal(10m, ScalarDecimal(db,
            $"SELECT commission_amount FROM sco_commission_entries WHERE source_doc_id = {posted.DocId}"));

        // Returning one of two claws back half, in the return's own
        // posting transaction; regeneration afterwards is a no-op.
        var original = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        var returned = PosPosting.CreatePosReturn(original!, new Dictionary<int, decimal> { [1] = 1m },
            cashRefund: 57.50m, cardRefund: 0m, session.Id, "customer changed mind", Actor, NoCapture);
        Assert.Equal(InvDocStatus.Posted, returned.Status);
        Assert.Equal(-5m, ScalarDecimal(db,
            $"SELECT commission_amount FROM sco_commission_entries WHERE source_doc_kind = 'SRT' AND source_doc_id = {returned.DocId}"));
        Assert.Equal(5m, ScalarDecimal(db,
            "SELECT COALESCE(SUM(commission_amount),0) FROM sco_commission_entries WHERE rep_code = 'REP-1'"));
        var commissions = new CommService(new CommRepository("SQLite", db.ConnectionString),
            new JournalRepository("SQLite", db.ConnectionString));
        Assert.Equal(0, await commissions.GenerateForInvoiceAsync(CompanyCode, posted.DocId, Actor));
        Assert.Equal(0, await commissions.GenerateForReturnAsync(CompanyCode, returned.DocId, Actor));
    }

    [Fact]
    public async Task ShiftClose_MissingOverAccount_RefusesWholeClose()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 100m, Actor);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var delete = connection.CreateCommand();
            delete.CommandText = "DELETE FROM chart_of_accounts WHERE account_code = '306';";
            Assert.Equal(1, delete.ExecuteNonQuery());
        }
        var error = await Assert.ThrowsAsync<AppError>(() =>
            service.CloseSessionAsync(CompanyCode, session.Id, countedCash: 130m, Actor));
        Assert.Equal(ErrorCodes.DocumentPostingAccountMissing, error.Code);
        // Nothing half-closed: session still open, no register row.
        Assert.Equal(PosSessionStatuses.Open, (await service.GetSessionAsync(CompanyCode, session.Id))!.Status);
        Assert.Equal(0m, ScalarDecimal(db, "SELECT COUNT(*) FROM pos_cash_closings"));
    }

    [Fact]
    public async Task Exchange_PositiveNet_ReturnCreditCoversPart_CashSettlesDifference()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);

        var doc = BuildSale(qty: 2m, price: 50m, partyId: null);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        var posted = PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);
        Assert.Equal(998m, StockQty(db));

        var original = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        Assert.NotNull(original);
        var newSale = BuildSale(qty: 1m, price: 80m, partyId: null);
        var netTenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 30m, TenderedAmount = 30m } };
        var exchangeKey = PosPosting.NewIdempotencyKey();
        var result = PosPosting.CompleteExchange(original!, new Dictionary<int, decimal> { [1] = 1m },
            newSale, netTenders, cashRefund: 0m, cardRefund: 0m, session.Id, "wrong size", Actor, NoCapture,
            idempotencyKey: exchangeKey);

        Assert.Equal(InvDocStatus.Posted, result.ReturnDoc.Status);
        Assert.Equal(InvDocStatus.Posted, result.SaleDoc.Status);
        Assert.Equal(50m, result.ReturnDoc.GrandTotal);
        Assert.Equal(80m, result.SaleDoc.GrandTotal);
        Assert.Equal(30m, result.Net);
        Assert.False(string.IsNullOrWhiteSpace(result.ExchangeRef));
        // Both documents carry the same exchange link.
        Assert.Equal(result.ExchangeRef, ScalarString(db, $"SELECT exchange_ref FROM sales_documents WHERE doc_id = {result.ReturnDoc.DocId}"));
        Assert.Equal(result.ExchangeRef, ScalarString(db, $"SELECT exchange_ref FROM sales_documents WHERE doc_id = {result.SaleDoc.DocId}"));
        // Stock: -2 sold +1 returned -1 exchanged-in = 998.
        Assert.Equal(998m, StockQty(db));
        // The return's credit leg and the sale's receivable leg cancel:
        // account 1201 nets to zero across every posted entry.
        Assert.Equal(0m, ScalarDecimal(db, """
            SELECT COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0)
            FROM journal_entry_lines l
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            WHERE a.account_code = '1201' AND e.status = 1;
            """));
        // The sale was tendered: exchange credit 50 on-account + 30 cash.
        var saleTenders = await repo.GetTendersForDocAsync(CompanyCode, result.SaleDoc.DocId, "POS");
        Assert.Equal(50m, saleTenders.Single(t => t.TenderType == PosTenderTypes.OnAccount).Amount);
        Assert.Equal(30m, saleTenders.Single(t => t.TenderType == PosTenderTypes.Cash).Amount);
        // Drawer: 200 opening + 100 original cash + 30 net cash = 330.
        var z = await service.GetZReportAsync(CompanyCode, session.Id);
        Assert.Equal(330m, z.ExpectedCash);
        // Retry of the same exchange attempt returns the same pair:
        // no twin return/sale, same exchange reference, stock same.
        var retrySale = BuildSale(qty: 1m, price: 80m, partyId: null);
        var retried = PosPosting.CompleteExchange(original!, new Dictionary<int, decimal> { [1] = 1m },
            retrySale, netTenders, cashRefund: 0m, cardRefund: 0m, session.Id, "wrong size", Actor, NoCapture,
            idempotencyKey: exchangeKey);
        Assert.Equal(result.ReturnDoc.DocId, retried.ReturnDoc.DocId);
        Assert.Equal(result.SaleDoc.DocId, retried.SaleDoc.DocId);
        Assert.Equal(result.ExchangeRef, retried.ExchangeRef);
        Assert.Equal(998m, StockQty(db));
        Assert.Equal(1m, ScalarDecimal(db,
            $"SELECT COUNT(*) FROM sales_documents WHERE doc_kind = 'SRT' AND status = 'Posted' AND original_doc_id = {posted.DocId}"));
    }

    [Fact]
    public async Task Exchange_NegativeNet_RefundsOnlyTheExcess()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);

        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        var posted = PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);

        var original = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        Assert.NotNull(original);
        var newSale = BuildSale(qty: 1m, price: 60m, partyId: null);
        var result = PosPosting.CompleteExchange(original!, new Dictionary<int, decimal> { [1] = 1m },
            newSale, new List<PosTender>(), cashRefund: 40m, cardRefund: 0m, session.Id, "downgrade", Actor, NoCapture);

        Assert.Equal(-40m, result.Net);
        Assert.Equal(InvDocStatus.Posted, result.SaleDoc.Status);
        // Return tenders: 40 cash back out, 60 consumed as exchange credit.
        var returnTenders = await repo.GetTendersForDocAsync(CompanyCode, result.ReturnDoc.DocId, "SRT");
        Assert.Equal(-40m, returnTenders.Single(t => t.TenderType == PosTenderTypes.Cash).Amount);
        Assert.Equal(-60m, returnTenders.Single(t => t.TenderType == PosTenderTypes.OnAccount).Amount);
        // Drawer: 0 opening + 100 in - 40 refunded = 60.
        var z = await service.GetZReportAsync(CompanyCode, session.Id);
        Assert.Equal(60m, z.ExpectedCash);
        Assert.Equal(999m, StockQty(db));
    }

    [Fact]
    public void DiscountMath_Measure_Ceiling_AndOverrideGate()
    {
        var measurement = PosDiscountMath.Measure(
            new[] { (2m, 100m, 10m), (1m, 50m, 0m) }, billDiscountAmount: 10m);
        Assert.Equal(250m, measurement.GrossSubtotal);
        Assert.Equal(30m, measurement.DiscountAmount); // 20 line + 10 bill
        Assert.Equal(12m, measurement.EffectivePct);
        Assert.Equal(10m, measurement.MaxLinePct);
        Assert.Equal(12m, measurement.BindingPct);

        Assert.Equal(0m, PosDiscountMath.Ceiling(hasOverridePermission: false, numericLimitPct: 50m));
        Assert.Equal(100m, PosDiscountMath.Ceiling(hasOverridePermission: true, numericLimitPct: null));
        Assert.Equal(10m, PosDiscountMath.Ceiling(hasOverridePermission: true, numericLimitPct: 10m));
        Assert.True(PosDiscountMath.RequiresOverride(measurement, 10m));
        Assert.False(PosDiscountMath.RequiresOverride(measurement, 12m));
        Assert.False(PosDiscountMath.RequiresOverride(
            PosDiscountMath.Measure(new[] { (1m, 100m, 0m) }, 0m), 0m));

        Assert.Equal(30m, PosTenderMath.ExchangeNet(80m, 50m));
        Assert.Equal(-40m, PosTenderMath.ExchangeNet(60m, 100m));
        Assert.Equal(270m, PosTenderMath.ExpectedCash(200m,
            new[] { new PosTender { TenderType = PosTenderTypes.Cash, Amount = 100m } }, paidOutsTotal: 30m));
    }

    [Fact]
    public async Task DiscountLimit_UserRowBeatsRoleRow_UnknownUserUncapped()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO users (user_id, company_id, username, password_hash, password_salt, full_name, full_name_ar, full_name_en)
                VALUES ('u-cashier', $guid, 'cashier1', 'x', 'y', 'Cashier One', 'Cashier One', 'Cashier One');
                INSERT INTO roles (role_id, company_id, role_code, role_name) VALUES (777, $guid, 'ROLE_CASHIER', 'Cashier');
                INSERT INTO user_roles (user_id, role_id) VALUES ('u-cashier', 777);
                """;
            cmd.Parameters.AddWithValue("$guid", db.CompanyId.ToString("D"));
            cmd.ExecuteNonQuery();
        }

        await repo.SaveDiscountLimitAsync(CompanyCode, PosDiscountLimitSubjects.Role, "ROLE_CASHIER", 10m, Actor);
        Assert.Equal(10m, await repo.GetDiscountLimitPctAsync(CompanyCode, "cashier1"));
        await repo.SaveDiscountLimitAsync(CompanyCode, PosDiscountLimitSubjects.User, "cashier1", 25m, Actor);
        Assert.Equal(25m, await repo.GetDiscountLimitPctAsync(CompanyCode, "cashier1"));
        Assert.Null(await repo.GetDiscountLimitPctAsync(CompanyCode, "ghost"));
        Assert.Null(await repo.GetDiscountLimitPctAsync("OTHER", "cashier1"));
    }

    [Fact]
    public async Task SupervisorGuard_VerifiesPasswordAndOverrideRight_ThenAudits()
    {
        using var db = await SeededAsync();
        var hash = PwdHash.Create("boss-pass");
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO users (user_id, company_id, username, password_hash, password_salt, full_name, full_name_ar, full_name_en)
                VALUES ('u-boss', $guid, 'boss', $hash, $salt, 'Boss', 'Boss', 'Boss');
                INSERT INTO users (user_id, company_id, username, password_hash, password_salt, full_name, full_name_ar, full_name_en)
                VALUES ('u-clerk', $guid, 'clerk', $hash, $salt, 'Clerk', 'Clerk', 'Clerk');
                INSERT INTO user_permissions (user_id, permission_id, effect)
                SELECT 'u-boss', permission_id, 1 FROM permissions WHERE permission_code = 'POS.DISCOUNT.OVERRIDE';
                """;
            cmd.Parameters.AddWithValue("$guid", db.CompanyId.ToString("D"));
            cmd.Parameters.AddWithValue("$hash", hash.Hash);
            cmd.Parameters.AddWithValue("$salt", hash.Salt);
            cmd.ExecuteNonQuery();
        }

        Assert.True(PosDiscountGuard.VerifySupervisor("boss", "boss-pass"));
        Assert.False(PosDiscountGuard.VerifySupervisor("boss", "wrong-pass"));
        Assert.False(PosDiscountGuard.VerifySupervisor("clerk", "boss-pass")); // right password, no override right
        Assert.False(PosDiscountGuard.VerifySupervisor("ghost", "boss-pass"));

        var measurement = PosDiscountMath.Measure(new[] { (1m, 200m, 20m) }, 0m);
        PosDiscountGuard.RecordOverride("POS", "POS-TEST-1", 42,
            new PosDiscountApproval("cashier1", "boss", 10m, measurement));
        Assert.Equal(1m, ScalarDecimal(db, "SELECT COUNT(*) FROM pos_discount_overrides WHERE approved_by = 'boss' AND doc_no = 'POS-TEST-1'"));
        Assert.Equal(40m, ScalarDecimal(db, "SELECT discount_amount FROM pos_discount_overrides WHERE doc_no = 'POS-TEST-1'"));
    }

    [Fact]
    public async Task Performance_GroupsSessionsByTerminalAndCashier()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 200m, Actor);
        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);
        await service.RecordSessionExpenseAsync(CompanyCode, session.Id, 10m, "Till supplies", null, Actor);

        var rows = await repo.GetPerformanceAsync(CompanyCode, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), null, null);
        var row = Assert.Single(rows);
        Assert.Equal("T1", row.TerminalCode);
        Assert.Equal("Cashier", row.Cashier);
        Assert.Equal(1, row.SalesCount);
        Assert.Equal(100m, row.GrossSales);
        Assert.Equal(0m, row.ReturnsTotal);
        Assert.Equal(10m, row.PaidOuts);
        Assert.Equal(100m, row.AverageBasket);

        Assert.Empty(await repo.GetPerformanceAsync(CompanyCode, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), "T2", null));
        Assert.Single(await repo.GetPerformanceAsync(CompanyCode, new DateTime(2026, 1, 1), new DateTime(2027, 1, 1), null, "Cashier"));
    }


    // ------------------------------------------------------------------
    // Migration 159: sale idempotency + cart draft recovery
    // ------------------------------------------------------------------

    [Fact]
    public async Task IdempotentRetry_ReturnsExistingSale_NoSecondPosting()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);
        var key = PosPosting.NewIdempotencyKey();
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };

        var posted = PosPosting.CompleteSale(BuildSale(1m, 100m, null, key), session.Id, tenders, Actor, NoCapture);
        Assert.Equal(InvDocStatus.Posted, posted.Status);
        Assert.Equal(key, posted.PosIdempotencyKey);
        Assert.Equal(999m, StockQty(db));

        // Retry of the same checkout attempt (double submit / crash
        // after posting / restored cart): a brand-new document object
        // carrying the same key returns the ORIGINAL sale.
        var retry = PosPosting.CompleteSale(BuildSale(1m, 100m, null, key), session.Id, tenders, Actor, NoCapture);
        Assert.Equal(posted.DocId, retry.DocId);
        Assert.Equal(posted.DocNo, retry.DocNo);
        Assert.Equal(InvDocStatus.Posted, retry.Status);
        Assert.Equal(999m, StockQty(db)); // stock moved exactly once
        Assert.Equal(1m, ScalarDecimal(db,
            "SELECT COUNT(*) FROM sales_documents WHERE doc_kind='POS' AND status='Posted' AND is_deleted=0"));
        Assert.Equal(1m, ScalarDecimal(db,
            "SELECT COUNT(*) FROM pos_sale_tenders WHERE doc_kind='POS'"));
        Assert.Equal(1m, ScalarDecimal(db,
            "SELECT COUNT(*) FROM journal_entries WHERE source_doc_type='POS' AND status=1 AND reversal_of_entry_id IS NULL"));
    }

    [Fact]
    public async Task IdempotentRetryAfterCaptureCancel_AdoptsSameDraftDocument()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);
        var key = PosPosting.NewIdempotencyKey();
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };

        // First attempt stops at batch/serial capture: the draft and
        // its key stand.
        var draft = PosPosting.CompleteSale(BuildSale(1m, 100m, null, key), session.Id, tenders, Actor,
            _ => null);
        Assert.Equal(InvDocStatus.Draft, draft.Status);
        Assert.True(draft.DocId > 0);

        // The retry (fresh document object, same key) posts THAT
        // draft — same id and number, no twin document.
        var posted = PosPosting.CompleteSale(BuildSale(1m, 100m, null, key), session.Id, tenders, Actor, NoCapture);
        Assert.Equal(draft.DocId, posted.DocId);
        Assert.Equal(draft.DocNo, posted.DocNo);
        Assert.Equal(InvDocStatus.Posted, posted.Status);
        Assert.Equal(1m, ScalarDecimal(db,
            "SELECT COUNT(*) FROM sales_documents WHERE doc_kind='POS' AND is_deleted=0"));
    }

    [Fact]
    public async Task IdempotencyKey_UniqueIndexRefusesSecondDocument_AndCancelledKeyIsPos1020()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "SAR", 0m, Actor);
        var key = PosPosting.NewIdempotencyKey();
        var tenders = new List<PosTender> { new() { TenderType = PosTenderTypes.Cash, Amount = 100m, TenderedAmount = 100m } };
        var posted = PosPosting.CompleteSale(BuildSale(1m, 100m, null, key), session.Id, tenders, Actor, NoCapture);

        // The partial unique index itself refuses a second live
        // document carrying the same key, whoever writes it.
        var other = BuildSale(1m, 100m, null);
        InvRepo.SaveDraft(other);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE sales_documents SET pos_idempotency_key=$key WHERE doc_id=$id;";
            cmd.Parameters.AddWithValue("$key", key);
            cmd.Parameters.AddWithValue("$id", other.DocId);
            Assert.Throws<SqliteException>(() => cmd.ExecuteNonQuery());

            // A key naming a cancelled document is refused POS-1020,
            // never silently reposted.
            using var cancel = connection.CreateCommand();
            cancel.CommandText = $"UPDATE sales_documents SET status='Cancelled' WHERE doc_id={posted.DocId};";
            cancel.ExecuteNonQuery();
        }
        var error = Assert.Throws<AppError>(() =>
            PosPosting.CompleteSale(BuildSale(1m, 100m, null, key), session.Id, tenders, Actor, NoCapture));
        Assert.Equal(ErrorCodes.PosIdempotencyConflict, error.Code);
    }

    [Fact]
    public async Task CartDraft_SaveLoadOverwriteClear_RoundTripsPerTillAndCashier()
    {
        using var db = await SeededAsync();
        var key = PosPosting.NewIdempotencyKey();
        var draft = new PosCartDraft(key, 7, "CUST-1", "Customer One", "SAR", 5m, "VISA",
            new List<PosCartDraftLine>
            {
                new(42, "MAT-42", "Item", "pcs", 2m, 50m, 10m, 15m, "VAT15", "Exclusive"),
                new(null, "SVC", "Service", "hr", 1m, 20m, 0m, 0m, "", "Inclusive")
            });
        PosCartDraftStore.Save("T1", Actor, draft);

        var loaded = PosCartDraftStore.Load("T1", Actor);
        Assert.NotNull(loaded);
        Assert.Equal(key, loaded!.IdempotencyKey);
        Assert.Equal(7, loaded.PartyId);
        Assert.Equal("CUST-1", loaded.PartyCode);
        Assert.Equal(5m, loaded.BillDiscount);
        Assert.Equal("VISA", loaded.PaymentMethodCode);
        Assert.Equal(2, loaded.Lines.Count);
        Assert.Equal(42, loaded.Lines[0].ItemId);
        Assert.Equal(2m, loaded.Lines[0].Qty);
        Assert.Equal(10m, loaded.Lines[0].DiscountPct);
        Assert.Equal("VAT15", loaded.Lines[0].TaxCode);
        Assert.Equal("Inclusive", loaded.Lines[1].TaxCalculationMode);

        // Another cashier on the same till has no draft; overwriting
        // this cashier's draft replaces it (one live draft per till).
        Assert.Null(PosCartDraftStore.Load("T1", "someone-else"));
        var key2 = PosPosting.NewIdempotencyKey();
        PosCartDraftStore.Save("T1", Actor, draft with
        {
            IdempotencyKey = key2,
            Lines = new List<PosCartDraftLine> { draft.Lines[0] with { Qty = 3m } }
        });
        var overwritten = PosCartDraftStore.Load("T1", Actor);
        Assert.Equal(key2, overwritten!.IdempotencyKey);
        Assert.Single(overwritten.Lines);
        Assert.Equal(3m, overwritten.Lines[0].Qty);
        Assert.Equal(1m, ScalarDecimal(db, "SELECT COUNT(*) FROM pos_cart_drafts WHERE is_deleted=0"));

        PosCartDraftStore.Clear("T1", Actor);
        Assert.Null(PosCartDraftStore.Load("T1", Actor));
        Assert.Equal(0m, ScalarDecimal(db, "SELECT COUNT(*) FROM pos_cart_draft_lines"));
    }

    // ------------------------------------------------------------------
    // Helpers (GlPostingTests shape)
    // ------------------------------------------------------------------

    private static InvDoc BuildSale(decimal qty, decimal price, long? partyId, string? idempotencyKey = null) => new()
    {
        Kind = InvDocKind.PosSale,
        PosIdempotencyKey = idempotencyKey,
        DocNo = InvRepo.NextDocNo(InvDocKind.PosSale),
        DocDate = new DateTime(2026, 3, 10),
        PartyId = partyId,
        PartyCode = partyId is null ? string.Empty : "CUST-1",
        PartyName = partyId is null ? string.Empty : "Customer One",
        WarehouseId = 1,
        CurrencyCode = "SAR",
        Lines = { new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Description = "Item", Unit = "pcs", Qty = qty, UnitPrice = price, TaxRate = 0m, WarehouseId = 1 } }
    };

    private static decimal StockQty(TestDb db) => ScalarDecimal(db,
        "SELECT available_qty FROM item_stock_balances WHERE company_id = 'POS1' AND item_id = 42 AND warehouse_id = 1");

    private sealed record EntryRow(List<(string Code, decimal Debit, decimal Credit)> Lines);

    private static EntryRow SingleEntry(TestDb db, string sourceType, object sourceId)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT e.journal_entry_id FROM journal_entries e
            WHERE e.source_doc_type = $type AND e.source_doc_id = $source AND e.status = 1 AND e.reversal_of_entry_id IS NULL;
            """;
        cmd.Parameters.AddWithValue("$type", sourceType);
        cmd.Parameters.AddWithValue("$source", Convert.ToString(sourceId, CultureInfo.InvariantCulture));
        string id;
        using (var reader = cmd.ExecuteReader())
        {
            Assert.True(reader.Read(), $"No posted GL entry for {sourceType}/{sourceId}");
            id = reader.GetString(0);
        }
        var lines = new List<(string, decimal, decimal)>();
        using var linesCmd = connection.CreateCommand();
        linesCmd.CommandText = """
            SELECT a.account_code, l.debit, l.credit FROM journal_entry_lines l
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE l.journal_entry_id = $id ORDER BY l.line_number;
            """;
        linesCmd.Parameters.AddWithValue("$id", id);
        using var lr = linesCmd.ExecuteReader();
        while (lr.Read()) lines.Add((lr.GetString(0), lr.GetDecimal(1), lr.GetDecimal(2)));
        return new EntryRow(lines);
    }

    private static (string Code, decimal Debit, decimal Credit) Line(EntryRow entry, string code)
        => entry.Lines.Single(l => l.Code == code);

    private static void AssertBalanced(EntryRow entry)
        => Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));

    private static decimal ScalarDecimal(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);
    }

    private static string? ScalarString(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        var value = cmd.ExecuteScalar();
        return value is null or DBNull ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
    }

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
        var root = Path.Combine(Path.GetTempPath(), "pos-build-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "pos.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";

        var migration = await TstMig.ApplyAllAsync("SQLite", dbPath);
        Assert.True(migration.Success, migration.Message);
        using (var schemaProbe = new SqliteConnection(connectionString))
        {
            schemaProbe.Open();
            using var columnsCommand = schemaProbe.CreateCommand();
            columnsCommand.CommandText = "PRAGMA table_info('party_ledger');";
            using var columnsReader = columnsCommand.ExecuteReader();
            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (columnsReader.Read())
                columns.Add(columnsReader.GetString(1));
            Assert.Contains("debit", columns);
            Assert.Contains("credit", columns);
        }
        PointAppAt(dbPath);
        AppState.SetCompany(CompanyCode, "POS Test Co", "POS Test Co");

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ($id, $code, 'POS Test Co', 'POS Test Co', 'SAR');";
            cmd.Parameters.AddWithValue("$id", companyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", CompanyCode);
            cmd.ExecuteNonQuery();
        }

        var structure = new AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);
        // Drawer movements journal at today's date (migration 180).
        if (DateTime.Today.Year != 2026)
            await structure.CreateFiscalYearAsync(companyId, DateTime.Today.Year, Actor);

        foreach (var (code, name) in new[]
        {
            ("131", "Cash"), ("132", "Bank"), ("1201", "Receivable"), ("1203", "Inventory"),
            ("1205", "Input VAT"), ("2201", "Payable"), ("2205", "Output VAT"), ("301", "Sales"), ("302", "Sales Returns"), ("401", "COGS"),
            ("402", "Purchases"), ("403", "Purchase Returns"),
            ("306", "Other Income"), ("518", "Miscellaneous Expenses"), ("1217", "POS Drawer Clearing"),
            ("508", "Bank Charges"), ("305", "Sales Discounts")
        })
        {
            AccRepo.Save(null, new AccRepo.AccRec(
                string.Empty, code, null, name, name, "Postable", "Active", "Low", "Unspecified",
                false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
                renumberDescendants: false);
        }

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            void Exec(string sql)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                cmd.ExecuteNonQuery();
            }
            Exec($"INSERT INTO items (item_id, company_id, code, name, is_stocked, avg_cost, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item', 1, 40, 0);");
            Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_deleted) VALUES (1, '{CompanyCode}', 1, 'Main', 'Main', 0);");
            Exec($"INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, average_cost, last_cost) VALUES ('{CompanyCode}', 1, 42, 1000, 40, 40);");
        }

        return new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
    }

    // ------------------------------------------------------------------
    // OptWin L4-L7 + X/Z + standalone (migrations 136-138), pure math
    // and route decision. The database scenarios are proven headlessly
    // by tools/PosHarness.
    // ------------------------------------------------------------------

    [Fact]
    public void PointsTenderSettlesLikeCollectedMoney()
    {
        var tenders = new List<PosTender>
        {
            new() { TenderType = PosTenderTypes.Points, Amount = 10m, PointsAmount = 10m },
            new() { TenderType = PosTenderTypes.Cash, Amount = 90m, TenderedAmount = 90m }
        };
        PosTenderMath.ValidateSaleTenders(100m, tenders, hasParty: true);
        Assert.Equal(100m, PosTenderMath.CollectedAmount(tenders));
        // Points are collected money: a walk-in cannot redeem.
        var walkIn = Assert.Throws<AppError>(() =>
            PosTenderMath.ValidateSaleTenders(100m, tenders, hasParty: false));
        Assert.Equal(ErrorCodes.PosTenderInvalid, walkIn.Code);
    }

    [Fact]
    public void LoyaltyMathEarnsAndCapsRedemption()
    {
        var settings = new PosSettings
        {
            LoyaltyEnabled = true, LoyaltyEarnPct = 10m, LoyaltyRedeemPct = 50m, LoyaltyMinPoints = 5m
        };
        Assert.Equal(20m, PosLoyaltyMath.EarnFor(200m, settings));
        Assert.Equal(20m, PosLoyaltyMath.MaxRedeemable(100m, 20m, settings));
        Assert.Equal(50m, PosLoyaltyMath.MaxRedeemable(100m, 500m, settings));
        Assert.Equal(0m, PosLoyaltyMath.MaxRedeemable(100m, 4m, settings));
        var over = Assert.Throws<AppError>(() => PosLoyaltyMath.ValidateRedeem(30m, 100m, 20m, settings));
        Assert.Equal(ErrorCodes.PosLoyaltyInvalid, over.Code);
    }

    [Fact]
    public void DenominationMathTotalsAndRejectsDuplicates()
    {
        var rows = new List<PosCashDenomination>
        {
            new() { DenominationValue = 100m, Quantity = 1 },
            new() { DenominationValue = 50m, Quantity = 2 },
            new() { DenominationValue = 10m, Quantity = 3 }
        };
        PosCashCountMath.Validate(rows);
        Assert.Equal(230m, PosCashCountMath.Total(rows));
        var duplicate = Assert.Throws<AppError>(() => PosCashCountMath.Validate(new List<PosCashDenomination>
        {
            new() { DenominationValue = 50m, Quantity = 1 },
            new() { DenominationValue = 50m, Quantity = 2 }
        }));
        Assert.Equal(ErrorCodes.PosDenominationInvalid, duplicate.Code);
    }

    [Fact]
    public void PaymentMethodMappingAndCommissionCap()
    {
        var visa = new PosPaymentMethod { Code = "VISA", Kind = "Card", CommissionPct = 2m, CommissionCap = 3m };
        Assert.Equal(PosTenderTypes.Card, PosPaymentMethodMath.TenderTypeFor(visa));
        Assert.Equal(2m, PosPaymentMethodMath.CommissionFor(visa, 100m));
        Assert.Equal(3m, PosPaymentMethodMath.CommissionFor(visa, 1000m));
        Assert.Equal(PosTenderTypes.OnAccount,
            PosPaymentMethodMath.TenderTypeFor(new PosPaymentMethod { Code = "CREDIT", Kind = "Other" }));
        Assert.Equal(PosTenderTypes.Cash,
            PosPaymentMethodMath.TenderTypeFor(new PosPaymentMethod { Code = "CASH", Kind = "Cash" }));

        // Fixed amount plus percent (owner 2026-12-17): 0.25 + 2.5% of
        // 100 = 2.75; the cap still bounds the total; a return tender
        // reverses the same total; a zero tender charges nothing.
        var knet = new PosPaymentMethod
        {
            Code = "KNET", Kind = "Card", CommissionFixed = 0.25m, CommissionPct = 2.5m
        };
        Assert.Equal(2.75m, PosPaymentMethodMath.CommissionFor(knet, 100m));
        Assert.Equal(-2.75m, PosPaymentMethodMath.CommissionFor(knet, -100m));
        Assert.Equal(0m, PosPaymentMethodMath.CommissionFor(knet, 0m));
        knet.CommissionCap = 2m;
        Assert.Equal(2m, PosPaymentMethodMath.CommissionFor(knet, 100m));
        var fixedOnly = new PosPaymentMethod { Code = "FIX", Kind = "Card", CommissionFixed = 0.5m };
        Assert.Equal(0.5m, PosPaymentMethodMath.CommissionFor(fixedOnly, 10m));
    }


    // ------------------------------------------------------------------
    // Split payment window (migration 189): type amount, press method.
    // Man's example: total 100 KWD = 50 cash + 50 Visa at 2.5%
    // commission -> Dr Cashbox 50, Dr Bank 48.750, Dr Bank Charges
    // 1.250, Cr Sales 100. KWD rounds at 3 decimals (fils) exactly.
    // ------------------------------------------------------------------

    private static PosPaymentMethod Method(string code, string kind, decimal commissionPct = 0m)
        => new() { Code = code, NameEn = code, Kind = kind, CommissionPct = commissionPct };

    [Fact]
    public void SplitAllocator_ManExample_50Cash50Visa_Balances100Kwd()
    {
        var cash = Method("CASH", "Cash");
        var visa = Method("VISA", "Card", 2.5m);
        var allocator = new PosSplitAllocator(100m, PosTenderMath.DecimalsForCurrency("KWD"), hasParty: false);
        Assert.Equal(3, allocator.Decimals);
        Assert.Equal(50m, allocator.Allocate(cash, 50m));
        Assert.Equal(50m, allocator.Allocated);
        Assert.Equal(50m, allocator.Remaining);
        Assert.False(allocator.IsBalanced);
        // Pressing Visa with no typed amount allocates the rest.
        Assert.Equal(50m, allocator.Allocate(visa, 0m));
        Assert.True(allocator.IsBalanced);
        Assert.Equal(1.250m, allocator.CommissionFor(visa));
        // Fixed per-payment commission adds to the percentage part.
        var knet = Method("KNET", "Card", 1m);
        knet.CommissionFixed = 0.100m;
        Assert.Equal(0.600m, PosPaymentMethodMath.CommissionFor(knet, 50m, 3));
        var tenders = allocator.BuildTenders(cashTendered: 50m);
        Assert.Equal(50m, PosTenderMath.CashApplied(tenders));
        Assert.Equal(50m, PosTenderMath.CardApplied(tenders));
        // Drawer expectation counts only the cash portion.
        Assert.Equal(50m, PosTenderMath.ExpectedCash(0m, tenders));
    }

    [Fact]
    public void SplitAllocator_OverAndUnderAllocation_Refused()
    {
        var cash = Method("CASH", "Cash");
        var knet = Method("KNET", "Card");
        var allocator = new PosSplitAllocator(100.125m, 3, hasParty: false);
        allocator.Allocate(cash, 60.125m);
        var over = Assert.Throws<AppError>(() => allocator.Allocate(knet, 40.001m));
        Assert.Equal(ErrorCodes.PosTenderMismatch, over.Code);
        Assert.Equal(40.000m, allocator.Remaining);
        // Under-allocated cannot build tenders (OK stays disabled).
        var under = Assert.Throws<AppError>(() => allocator.BuildTenders());
        Assert.Equal(ErrorCodes.PosTenderMismatch, under.Code);
        allocator.Allocate(knet, 40m);
        Assert.True(allocator.IsBalanced);
        // Fully allocated: any further press is refused.
        Assert.Throws<AppError>(() => allocator.Allocate(cash, 0m));
        // Fils-exact validation: 60.125 + 40.000 settles 100.125 KWD.
        PosTenderMath.ValidateSaleTenders(100.125m, allocator.BuildTenders(60.125m),
            hasParty: false, decimals: 3);
    }

    [Fact]
    public void SplitAllocator_CreditRequiresCustomer()
    {
        var credit = Method(PosPaymentMethodMath.CreditCode, "Other");
        var walkIn = new PosSplitAllocator(100m, 3, hasParty: false);
        var error = Assert.Throws<AppError>(() => walkIn.Allocate(credit, 30m));
        Assert.Equal(ErrorCodes.PosTenderInvalid, error.Code);
        var named = new PosSplitAllocator(100m, 3, hasParty: true);
        named.Allocate(Method("CASH", "Cash"), 70m);
        named.Allocate(credit, 0m);
        Assert.Equal(30m, PosTenderMath.OnAccountAmount(named.BuildTenders(70m)));
    }

    [Fact]
    public void KeypadAndDiscountPercent_KwdExact()
    {
        // Keypad: leading zero replaced, one point, fils stop at 3.
        var text = "";
        foreach (var key in new[] { "0", "5", "0", ".", "1", "2", "5", "9" })
            text = PosKeypadMath.Press(text, key, 3);
        Assert.Equal("50.125", text);
        Assert.Equal("50.12", PosKeypadMath.Press(text, "⌫", 3));
        Assert.Equal("", PosKeypadMath.Press(text, "C", 3));
        Assert.Equal("0.", PosKeypadMath.Press("", ".", 3));
        // Discount / allocate percent of the invoice value.
        Assert.Equal(10.013m, PosDiscountMath.AmountFromPercent(100.125m, 10m, 3));
        Assert.Equal(50.063m, PosDiscountMath.AmountFromPercent(100.125m, 50m, 3));
        Assert.Equal(100.125m, PosDiscountMath.AmountFromPercent(100.125m, 150m, 3));
        Assert.Equal(0m, PosDiscountMath.AmountFromPercent(100.125m, 0m, 3));
        // Loyalty earn/redeem caps round at fils, not cents.
        var settings = new PosSettings
        {
            LoyaltyEnabled = true, LoyaltyEarnPct = 10m, LoyaltyRedeemPct = 50m, LoyaltyMinPoints = 0m
        };
        Assert.Equal(10.013m, PosLoyaltyMath.EarnFor(100.125m, settings, 3));
        Assert.Equal(20m, PosLoyaltyMath.MaxRedeemable(100.125m, 20m, settings, 3));
    }

    [Fact]
    public async Task SplitSale_PointsRedeemAndEarn_InsideSplit()
    {
        using var db = await SeededAsync();
        var service = new PosService(new PosRepository("SQLite", db.ConnectionString));
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "KWD", 0m, Actor);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO pos_settings (company_id, loyalty_enabled, loyalty_earn_pct, loyalty_redeem_pct, loyalty_min_points)
                VALUES ('{CompanyCode}', 1, 10, 50, 0);
                INSERT INTO loyalty_accounts (id, company_id, party_code, points_balance, created_by)
                VALUES ('loy-1', '{CompanyCode}', 'CUST-1', 20, 'seed');
                """;
            cmd.ExecuteNonQuery();
        }
        // 100 KWD: 20 points + 30 cash + 50 credit (named customer).
        var doc = BuildSale(qty: 1m, price: 100m, partyId: 7);
        doc.CurrencyCode = "KWD";
        var allocator = new PosSplitAllocator(80m, 3, hasParty: true);
        allocator.Allocate(Method("CASH", "Cash"), 30m);
        allocator.Allocate(Method(PosPaymentMethodMath.CreditCode, "Other"), 50m);
        var tenders = allocator.BuildTenders(30m);
        tenders.Add(new PosTender
        {
            TenderType = PosTenderTypes.Points, Amount = 20m,
            PaymentMethodCode = "POINTS", PointsAmount = 20m
        });
        var posted = PosPosting.CompleteSale(doc, session.Id, tenders, Actor, NoCapture);
        Assert.Equal(InvDocStatus.Posted, posted.Status);
        // Redeem 20, earn 10% of 100 = 10 -> balance 20 - 20 + 10.
        Assert.Equal(10m, ScalarDecimal(db,
            $"SELECT points_balance FROM loyalty_accounts WHERE company_id = '{CompanyCode}' AND party_code = 'CUST-1'"));
        Assert.Equal(-20m, ScalarDecimal(db,
            "SELECT COALESCE(SUM(points),0) FROM loyalty_entries WHERE entry_kind = 'PosRedeem'"));
        Assert.Equal(10m, ScalarDecimal(db,
            "SELECT COALESCE(SUM(points),0) FROM loyalty_entries WHERE entry_kind = 'PosEarn'"));
        var entry = SingleEntry(db, "POS", posted.DocId);
        AssertBalanced(entry);
        Assert.Equal(30m, Line(entry, "131").Debit);
        Assert.Equal(50m, Line(entry, "1201").Debit);
    }

    [Fact]
    public async Task SplitSaleKwd_PostsCashBankNetAndCommission_RefundReversesAll()
    {
        using var db = await SeededAsync();
        var repo = new PosRepository("SQLite", db.ConnectionString);
        var service = new PosService(repo);
        var session = await service.OpenSessionAsync(CompanyCode, "T1", "Cashier", 1, "KWD", 0m, Actor);
        // Company sets its Visa acquirer rate (Options / payment
        // methods); no commission account configured, so the
        // BANK_CHARGES role / Bank Charges 508 carries it.
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE payment_methods SET commission_pct = 2.5 WHERE company_id = '' AND code = 'VISA';";
            Assert.Equal(1, cmd.ExecuteNonQuery());
            // K-Net is seeded POS-enabled by migration 189.
            cmd.CommandText = "SELECT COUNT(*) FROM payment_methods WHERE code = 'KNET' AND is_pos_enabled = 1;";
            Assert.Equal(1m, Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture));
            cmd.CommandText = "UPDATE payment_methods SET commission_fixed = 0.100 WHERE company_id = '' AND code = 'KNET';";
            Assert.Equal(1, cmd.ExecuteNonQuery());
        }
        // The window's method buttons read back in till order with
        // shortcut + fixed commission intact (column-order guard).
        var methods = await service.GetPosPaymentMethodsAsync(CompanyCode);
        Assert.Equal(new[] { "CASH", "KNET", "VISA" }, methods.Take(3).Select(m => m.Code).ToArray());
        var knet = methods.Single(m => m.Code == "KNET");
        Assert.Equal("Ctrl+6", knet.Shortcut);
        // F6 is Total: seeded Cash/Visa shortcuts moved off F6/F7.
        Assert.Equal("Ctrl+5", methods.Single(m => m.Code == "CASH").Shortcut);
        Assert.Equal("Ctrl+7", methods.Single(m => m.Code == "VISA").Shortcut);
        Assert.Equal(0.100m, knet.CommissionFixed);
        Assert.Contains(methods, m => m.Code == PosPaymentMethodMath.CreditCode);

        var doc = BuildSale(qty: 1m, price: 100m, partyId: null);
        doc.CurrencyCode = "KWD";
        var allocator = new PosSplitAllocator(100m, 3, hasParty: false);
        allocator.Allocate(Method("CASH", "Cash"), 50m);
        allocator.Allocate(Method("VISA", "Card", 2.5m), 50m);
        var posted = PosPosting.CompleteSale(doc, session.Id, allocator.BuildTenders(50m), Actor, NoCapture);
        Assert.Equal(InvDocStatus.Posted, posted.Status);

        var entry = SingleEntry(db, "POS", posted.DocId);
        AssertBalanced(entry);
        Assert.Equal(50m, Line(entry, "131").Debit);       // cashbox
        Assert.Equal(48.750m, Line(entry, "132").Debit);   // bank net of commission
        Assert.Equal(1.250m, Line(entry, "508").Debit);    // Visa commission expense
        Assert.Equal(100m, Line(entry, "301").Credit);     // sales gross

        var recorded = await repo.GetTendersForDocAsync(CompanyCode, posted.DocId, "POS");
        Assert.Equal(1.250m, recorded.Single(t => t.PaymentMethodCode == "VISA").CommissionAmount);
        var z = await service.GetZReportAsync(CompanyCode, session.Id);
        Assert.Equal(50m, z.ExpectedCash); // only the cash portion is in the drawer

        // Full refund reverses the split and the commission exactly.
        var original = await repo.GetOriginalBillAsync(CompanyCode, posted.DocNo);
        var returned = PosPosting.CreatePosReturn(original!, new Dictionary<int, decimal> { [1] = 1m },
            cashRefund: 50m, cardRefund: 50m, session.Id, "customer returned", Actor, NoCapture);
        Assert.Equal(InvDocStatus.Posted, returned.Status);
        var refundEntry = SingleEntry(db, "SRT", returned.DocId);
        AssertBalanced(refundEntry);
        Assert.Equal(50m, Line(refundEntry, "131").Credit);
        Assert.Equal(48.750m, Line(refundEntry, "132").Credit);
        Assert.Equal(1.250m, Line(refundEntry, "508").Credit);
        var refundTenders = await repo.GetTendersForDocAsync(CompanyCode, returned.DocId, "SRT");
        Assert.Equal(-1.250m, refundTenders.Single(t => t.PaymentMethodCode == "VISA").CommissionAmount);
        var zAfter = await service.GetZReportAsync(CompanyCode, session.Id);
        Assert.Equal(0m, zAfter.ExpectedCash);
    }

    [Fact]
    public void StandaloneRouteFollowsTheCashierPermissionSet()
    {
        Assert.True(PosStandaloneRoute.IsPosOnly(false,
            new[] { "POS.INVOICE.CREATE", "DOC.POS.POST", "POS.SESSION.OPEN", "SALES.CASH.CREATE" }));
        Assert.False(PosStandaloneRoute.IsPosOnly(true,
            new[] { "POS.INVOICE.CREATE", "DOC.POS.POST" }));
        Assert.False(PosStandaloneRoute.IsPosOnly(false,
            new[] { "POS.INVOICE.CREATE", "SYS.SETTINGS.UPDATE" }));
        Assert.False(PosStandaloneRoute.IsPosOnly(false, new[] { "POS.REPORTS.VIEW" }));
        Assert.False(PosStandaloneRoute.IsPosOnly(false, null));
    }

    [Fact]
    public void TaxBreakdown_GroupsByNamedTaxAndSumsToCartTax()
    {
        // Two VAT lines (100 + 50 base at 5% exclusive = 7.50)
        // and one excise line (200 base at 10% inclusive = 20),
        // plus an untaxed line that must not invent a tax row.
        var grouped = PosTaxBreakdown.Group(new[]
        {
            ("VAT", 5m, "Exclusive", 100m, 5m),
            ("VAT", 5m, "Exclusive", 50m, 2.50m),
            ("EXC", 10m, "Inclusive", 200m, 20m),
            ("", 0m, "Exclusive", 80m, 0m)
        });
        Assert.Equal(2, grouped.Count);
        var vat = grouped.Single(t => t.Code == "VAT");
        Assert.Equal(150m, vat.Base);
        Assert.Equal(7.50m, vat.Amount);
        Assert.Equal(27.50m, grouped.Sum(t => t.Amount));
        Assert.Contains(PosActivityTypes.DrawerOpened,
            PosActivityTypes.All);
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
