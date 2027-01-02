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
using ShouTech.Domain.Interfaces;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Fix Phase Step 5 — InvRepo.Post correctness (sweep I-1 / I-2 and the
/// §2 reversal defects, plus Step 4 owner flag 3):
///   * (a) the sweep's exact case — lines 1,000 + tax 150 − header
///     discount 100 stores 1,050 and posts EXACTLY 1,050 to the GL and
///     to party_ledger (the old code debited 1,150);
///   * (b) extra charges are honored the same way;
///   * (c) a Quotation posts with NO receivable, NO party_ledger row,
///     NO GL entry and NO stock movement;
///   * (d) a paid invoice reversed through ReversePostedInvoice nets
///     the GL to zero on every account, restores the party balance,
///     deletes its allocations, mirrors its at-posting settlement and
///     returns the original's paid_amount to 0;
///   * (e) the credit guard evaluates the STORED total (a 1,050 doc
///     passes a 1,100 limit that the old 1,150 figure would have hit);
///   * stock kinds carry no party ledger; StockTransfer /
///     InventoryCount were blocked in this path with ACC-5014 in
///     Step 5 — Step 9 rewired them to their dedicated engines
///     (PostTransfer / PostCount), proven by the last two facts here
///     and in OrderChainStep9Tests.
/// Execution requires Windows (net8.0-windows testhost); the same
/// scenarios are verified headlessly by
/// ~/workspace/research/fix-step5/invpost_harness.py
/// (see docs/FIX_PHASE_STEP1.md).
/// </summary>
public sealed class InvPostCorrectnessTests
{
    private const string Actor = "invpost-test";
    private const string CompanyCode = "IP5";

    [Fact]
    public async Task DocSchema_ValidatesEachCompanyDatabaseIndependently()
    {
        using var validDb = await SeededAsync();
        DocSchema.Ensure();

        var root = Path.Combine(Path.GetTempPath(), "doc-schema-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var incompletePath = Path.Combine(root, "incomplete.db");
        try
        {
            using (var connection = new SqliteConnection($"Data Source={incompletePath};"))
                connection.Open();

            PointAppAt(incompletePath);
            var error = Assert.Throws<InvalidOperationException>(() => DocSchema.Ensure());
            Assert.Contains("schema is incomplete", error.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            PointAppAt(validDb.DbPath);
            SqliteConnection.ClearAllPools();
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task CreditSalesInvoice_RequiresResolvedCustomerBeforeSaving()
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(InvDocKind.SalesInvoice, null, string.Empty,
            qty: 1m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        doc.PartyId = null;
        doc.PartyCode = string.Empty;
        doc.PartyName = string.Empty;

        var error = Assert.Throws<InvalidOperationException>(() => InvRepo.SaveDraft(doc));
        Assert.Contains("customer", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, doc.DocId);
    }

    [Fact]
    public void InvoiceTotalGuard_AppliesOnlyToFinancialInvoices()
    {
        foreach (var kind in new[] { "SAL", "PUR", "POS" })
        {
            Assert.True(InvoiceTotalGuard.RequiresPositiveTotal(kind));
            var error = Assert.Throws<AppError>(() =>
                InvoiceTotalGuard.RequirePositiveTotal(kind, 0m, "INV-1"));
            Assert.Equal(ErrorCodes.InvoiceTotalNotPositive, error.Code);
            InvoiceTotalGuard.RequirePositiveTotal(kind, 0.01m, "INV-1");
        }

        foreach (var kind in new[] { "ENT", "EXT", "TRN", "OPN", "CNT", "QUO", "SO", "DLV", "RCV", "SRT", "PRT" })
        {
            Assert.False(InvoiceTotalGuard.RequiresPositiveTotal(kind));
            InvoiceTotalGuard.RequirePositiveTotal(kind, 0m, "DOC-1");
        }
    }

    [Theory]
    [InlineData(InvDocKind.SalesInvoice, InvPaymentMethod.Cash, 0, 0)]
    [InlineData(InvDocKind.SalesInvoice, InvPaymentMethod.Credit, 10, 20)]
    [InlineData(InvDocKind.PurchaseInvoice, InvPaymentMethod.Checks, 0, 0)]
    [InlineData(InvDocKind.PurchaseInvoice, InvPaymentMethod.Card, 10, 20)]
    public async Task FinancialInvoice_ZeroOrNegativeTotal_IsRejectedBeforeSaving(
        InvDocKind kind, InvPaymentMethod method, decimal price, decimal discount)
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(
            db, kind == InvDocKind.SalesInvoice ? "C" : "S",
            $"TOTAL-GUARD-{kind}-{method}", 100000m);
        var doc = BuildDoc(kind, party.LedgerId, party.Code,
            qty: 1m, price: price, taxRate: 0m, discount: discount,
            extra: 0m, paid: 0m, method: method);

        var error = Assert.Throws<AppError>(() => InvRepo.SaveDraft(doc));

        Assert.Equal(ErrorCodes.InvoiceTotalNotPositive, error.Code);
        Assert.Equal(0, doc.DocId);
    }

    [Fact]
    public async Task FinancialInvoice_PositiveCashTotal_SavesAndPosts()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "TOTAL-GUARD-POSITIVE", 100000m);
        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 1m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m,
            paid: 10m, method: InvPaymentMethod.Cash);
        doc.PartyAccountName = "131 - Cash";

        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, doc.Kind)!.Status);
    }

    [Fact]
    public async Task FinancialInvoice_LegacyZeroTotalDraft_IsRejectedBeforePosting()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "TOTAL-GUARD-LEGACY", 100000m);
        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 1m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m,
            paid: 0m, method: InvPaymentMethod.Credit);
        InvRepo.SaveDraft(doc);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"UPDATE sales_documents SET grand_total = 0 WHERE doc_id = {doc.DocId};";
            cmd.ExecuteNonQuery();
        }

        var error = Assert.Throws<AppError>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));

        Assert.Equal(ErrorCodes.InvoiceTotalNotPositive, error.Code);
        Assert.Equal(InvDocStatus.Draft, InvRepo.Load(doc.DocId, doc.Kind)!.Status);
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id = '{doc.DocId}';"));
    }

    [Theory]
    [InlineData(InvDocKind.StockIn, 1005)]
    [InlineData(InvDocKind.StockOut, 995)]
    public async Task StockEntryExit_ZeroTotal_IsExemptAndPostsWithoutJournal(
        InvDocKind kind, decimal expectedStock)
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(kind, null, string.Empty,
            qty: 5m, price: 0m, taxRate: 0m, discount: 0m, extra: 0m,
            paid: 0m, method: InvPaymentMethod.Cash);

        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(expectedStock, StockQty(db));
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, kind)!.Status);
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id = '{doc.DocId}';"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
    }

    [Fact]
    public async Task OpeningStock_IsSingleCompanyDocumentAndPostsStockWithoutJournal()
    {
        using var db = await SeededAsync();

        InvDoc BuildOpening()
        {
            var doc = BuildDoc(InvDocKind.OpeningStock, null, string.Empty,
                qty: 5m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m,
                paid: 0m, method: InvPaymentMethod.Cash);
            doc.PartyId = null;
            doc.PartyCode = string.Empty;
            doc.PartyName = string.Empty;
            doc.PartyAccountName = string.Empty;
            doc.GoodsAccountName = string.Empty;
            return doc;
        }

        var first = BuildOpening();
        InvRepo.SaveDraft(first);

        var duplicate = BuildOpening();
        var duplicateError = Assert.Throws<InvalidOperationException>(
            () => InvRepo.SaveDraft(duplicate));
        Assert.Contains("already been entered", duplicateError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, duplicate.DocId);

        InvRepo.Post(first.DocId, InvDocKind.OpeningStock, Actor);

        var posted = InvRepo.Load(first.DocId, InvDocKind.OpeningStock)!;
        Assert.Equal(InvDocStatus.Posted, posted.Status);
        Assert.Equal(string.Empty, posted.GoodsAccountName);
        Assert.Equal(string.Empty, posted.JournalDocNo);
        Assert.Equal(1005m, StockQty(db));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'OPN' AND source_doc_id = '{first.DocId}';"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {first.DocId};"));
    }

    [Fact]
    public async Task SalesInvoice_FormattedCashAccountResolvesToChartCodeDuringPosting()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-CASH-ACCOUNT", 100000m);
        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 40m,
            method: InvPaymentMethod.Cash);
        doc.PartyAccountName = "131 - Cash";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var cashLine = SingleEntry(db, "SAL", doc.DocId).Lines.Single(x => x.Code == "131");
        Assert.Equal(40m, cashLine.Debit);
    }

    [Fact]
    public async Task SalesInvoice_WithPaidCashAndNoChartAccount_IsRejectedAtPosting()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-NO-CASH-ACCOUNT", 100000m);
        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 40m,
            method: InvPaymentMethod.Cash);
        doc.PartyAccountName = string.Empty;
        InvRepo.SaveDraft(doc);

        var error = Assert.Throws<InvalidOperationException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));
        Assert.Contains("cash or bank account", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SalesInvoice_WithPaidChequeAndNoBankAccount_IsRejectedAtPosting()
    {
        using var db = await SeededAsync();
        AccRepo.Delete(AccRepo.LoadAll().Single(account => account.Code == "132"));
        var party = await SavePartyAsync(db, "C", "CUST-NO-BANK-ACCOUNT", 100000m);
        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 40m,
            method: InvPaymentMethod.Checks);
        doc.PartyAccountName = string.Empty;
        InvRepo.SaveDraft(doc);

        var error = Assert.Throws<InvalidOperationException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));
        Assert.Contains("cash or bank account", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SalesInvoice_FormattedBankAccountResolvesToChartCodeDuringPosting()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-BANK-ACCOUNT", 100000m);
        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 40m,
            method: InvPaymentMethod.Bank);
        doc.PartyAccountName = "132 - Banks";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var loaded = InvRepo.Load(doc.DocId, doc.Kind)!;
        Assert.Equal(InvPaymentMethod.Bank, loaded.PaymentMethod);
        var bankLine = SingleEntry(db, "SAL", doc.DocId).Lines.Single(x => x.Code == "132");
        Assert.Equal(40m, bankLine.Debit);
    }

    [Fact]
    public async Task CreditSalesInvoice_PartyNameIsNotResolvedAsSettlementAccount()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-CREDIT-PARTY-NAME", 100000m);
        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m,
            method: InvPaymentMethod.Credit);
        doc.PartyAccountName = party.NameEn;
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var entry = SingleEntry(db, "SAL", doc.DocId);
        Assert.Contains(entry.Lines, line => line.Code == "1201" && line.Debit == 100m);
        Assert.DoesNotContain(entry.Lines, line => line.Code == "131" && line.Debit > 0m);
    }

    [Fact]
    public async Task SupplierInvoice_ExternalReferenceIsUniquePerCompanyAndSupplier()
    {
        using var db = await SeededAsync();
        var supplier = await SavePartyAsync(db, "S", "SUP-EXT-REF-1", 100000m);
        var otherSupplier = await SavePartyAsync(db, "S", "SUP-EXT-REF-2", 100000m);

        var first = BuildDoc(InvDocKind.PurchaseInvoice, supplier.LedgerId, supplier.Code,
            qty: 1m, price: 25m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        first.Reference = "SUP-INV-2026-001";
        InvRepo.SaveDraft(first);

        var duplicate = BuildDoc(InvDocKind.PurchaseInvoice, supplier.LedgerId, supplier.Code,
            qty: 2m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        duplicate.Reference = " sup-inv-2026-001 ";
        // B1/I1: the duplicate now surfaces as the catalogued PUR-1011
        // error (same code as the order-chain path).
        var error = Assert.Throws<AppError>(() => InvRepo.SaveDraft(duplicate));
        Assert.Equal("PUR-1011", error.Code);

        var sameReferenceForAnotherSupplier = BuildDoc(
            InvDocKind.PurchaseInvoice, otherSupplier.LedgerId, otherSupplier.Code,
            qty: 1m, price: 25m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        sameReferenceForAnotherSupplier.Reference = "SUP-INV-2026-001";
        InvRepo.SaveDraft(sameReferenceForAnotherSupplier);

        var edited = InvRepo.Load(first.DocId, InvDocKind.PurchaseInvoice);
        Assert.NotNull(edited);
        edited!.Reference = "  SUP-INV-2026-001  ";
        InvRepo.SaveDraft(edited);
        Assert.Equal("  SUP-INV-2026-001  ", InvRepo.Load(first.DocId, InvDocKind.PurchaseInvoice)!.Reference);
    }

    [Fact]
    public async Task SalesReturn_PostingRejectsCumulativeQuantityAboveOriginalInvoice()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-RETURN", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        Assert.Equal(995m, StockQty(db));
        Assert.Equal(original.DocId, InvRepo.LoadByNumber(original.DocNo, InvDocKind.SalesInvoice)!.DocId);

        InvDoc BuildReturn(decimal quantity) => new()
        {
            Kind = InvDocKind.SalesReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
            DocDate = new DateTime(2026, 11, 12),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            WarehouseId = 1,
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            PaymentMethod = InvPaymentMethod.Credit,
            OriginalDocId = original.DocId,
            OriginalDocKind = InvDocKind.SalesInvoice,
            OriginalDocNo = original.DocNo,
            Notes = "Customer return",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1,
                    ItemId = original.Lines[0].ItemId,
                    ItemCode = original.Lines[0].ItemCode,
                    Description = original.Lines[0].Description,
                    Unit = original.Lines[0].Unit,
                    Qty = quantity,
                    UnitPrice = original.Lines[0].UnitPrice,
                    DiscountPct = original.Lines[0].DiscountPct,
                    TaxCode = original.Lines[0].TaxCode,
                    TaxRate = original.Lines[0].TaxRate,
                    TaxCalculationMode = original.Lines[0].TaxCalculationMode,
                    WarehouseId = original.Lines[0].WarehouseId
                }
            }
        };

        var firstReturn = BuildReturn(3m);
        InvRepo.SaveDraft(firstReturn);
        InvRepo.Post(firstReturn.DocId, InvDocKind.SalesReturn, Actor);
        Assert.Equal(998m, StockQty(db));
        Assert.Equal(3m, InvRepo.GetAlreadyReturnedQuantities(
            original.DocId, InvDocKind.SalesInvoice)[1]);

        var secondReturn = BuildReturn(3m);
        InvRepo.SaveDraft(secondReturn);
        // W6 (item 7): the cumulative cap raises the cataloged
        // SAL-7021 (ReturnQuantityExceeded), not a plain message.
        var error = Assert.Throws<AppError>(
            () => InvRepo.Post(secondReturn.DocId, InvDocKind.SalesReturn, Actor));
        Assert.Equal(ErrorCodes.ReturnQuantityExceeded, error.Code);
        Assert.Contains("exceeds the remaining returnable quantity", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(998m, StockQty(db));
        Assert.Equal(1m, Scalar(db,
            "SELECT COUNT(*) FROM sales_documents WHERE doc_kind = 'SRT' AND status = 'Posted' AND original_doc_id = " + original.DocId.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task CreditInvoiceAndReturn_CustomCustomerAccount_UseCustomNotControl()
    {
        using var db = await SeededAsync();
        // Stage 2: the customer's configured settlement account
        // (parties.gl_account_code) carries the invoice debit and the
        // return credit; the 1201 control account stays untouched.
        AccRepo.Save(null, new AccRepo.AccRec(
            string.Empty, "1209", null, "Customer Settlement", "Customer Settlement",
            "Postable", "Active", "Low", "Unspecified",
            false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
            renumberDescendants: false);
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        var party = new Party
        {
            Kind = "C", Code = "CUST-ST2-ACC", NameEn = "Posting Party",
            CreditLimit = 100000m, GlAccountCode = "1209"
        };
        await repo.SavePartyAsync(CompanyCode, party, Actor);
        Assert.True(party.LedgerId > 0);

        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        var invoiceEntry = SingleEntry(db, "SAL", original.DocId);
        Assert.Contains(invoiceEntry.Lines, line => line.Code == "1209" && line.Debit == 150m);
        Assert.DoesNotContain(invoiceEntry.Lines, line => line.Code == "1201");

        var salesReturn = new InvDoc
        {
            Kind = InvDocKind.SalesReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
            DocDate = new DateTime(2026, 11, 12),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            WarehouseId = 1,
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            PaymentMethod = InvPaymentMethod.Credit,
            OriginalDocId = original.DocId,
            OriginalDocKind = InvDocKind.SalesInvoice,
            OriginalDocNo = original.DocNo,
            Notes = "Customer return",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1,
                    ItemId = original.Lines[0].ItemId,
                    ItemCode = original.Lines[0].ItemCode,
                    Description = original.Lines[0].Description,
                    Unit = original.Lines[0].Unit,
                    Qty = 2m,
                    UnitPrice = original.Lines[0].UnitPrice,
                    WarehouseId = original.Lines[0].WarehouseId
                }
            }
        };
        InvRepo.SaveDraft(salesReturn);
        InvRepo.Post(salesReturn.DocId, InvDocKind.SalesReturn, Actor);
        var returnEntry = SingleEntry(db, "SRT", salesReturn.DocId);
        Assert.Contains(returnEntry.Lines, line => line.Code == "1209" && line.Credit == 60m);
        Assert.DoesNotContain(returnEntry.Lines, line => line.Code == "1201");
    }

    // ------------------------------------------------------------------
    // W10 (migration 105): RMA requests ride the W6 return machinery —
    // approval reuses SALES.RETURN.APPROVE, conversion creates a DRAFT
    // return through the same paths SalesReturnWin uses, and state
    // violations are the cataloged SAL-7025.
    // ------------------------------------------------------------------
    [Fact]
    public async Task Rma_InvoiceSource_ApproveConvert_CreatesLinkedDraftReturn_SecondConvertIsSal7025()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-RMA", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);

        var rmaId = SrtRepo.CreateRma(
            party.LedgerId, party.NameEn, "INV", original.DocId, original.DocNo,
            "DEFECTIVE", "Two units failed in the first week",
            new[] { new SrtRepo.RmaLine(1, original.Lines[0].ItemId, original.Lines[0].ItemCode,
                original.Lines[0].Description, original.Lines[0].Unit, 2m, original.Lines[0].UnitPrice) },
            Actor);
        var requested = SrtRepo.GetRma(rmaId);
        Assert.NotNull(requested);
        Assert.Equal(SrtRepo.RmaStatuses.Requested, requested!.Status);
        Assert.Equal($"RMA-{rmaId}", requested.RmaNo);
        Assert.Single(requested.Lines);

        // Converting before approval is SAL-7025.
        var early = Assert.Throws<AppError>(() => SrtRepo.ConvertRma(rmaId, Actor, _ => true));
        Assert.Equal(ErrorCodes.RmaStateInvalid, early.Code);

        SrtRepo.DecideRma(rmaId, approve: true, Actor, null, _ => true);
        var returnDocId = SrtRepo.ConvertRma(rmaId, Actor, _ => true);

        // The conversion produced a DRAFT return against the invoice,
        // pre-filled from the RMA through the InvRepo draft path.
        var draft = InvRepo.Load(returnDocId, InvDocKind.SalesReturn);
        Assert.NotNull(draft);
        Assert.Equal(InvDocStatus.Draft, draft!.Status);
        Assert.Equal(original.DocId, draft.OriginalDocId);
        Assert.Equal("DEFECTIVE", draft.ReturnReasonCode);
        Assert.Equal("INV", draft.ReturnSourceKind);
        var line = Assert.Single(draft.Lines);
        Assert.Equal(1, line.LineNo);
        Assert.Equal(2m, line.Qty);
        Assert.Equal(original.Lines[0].ItemId, line.ItemId);
        Assert.Equal("Quarantine", line.ReturnCondition); // DEFECTIVE routes to Quarantine (W6)

        var converted = SrtRepo.GetRma(rmaId);
        Assert.Equal(SrtRepo.RmaStatuses.Converted, converted!.Status);
        Assert.Equal(returnDocId, converted.LinkedReturnDocId);

        // Converting twice and deciding a converted RMA are SAL-7025.
        var twice = Assert.Throws<AppError>(() => SrtRepo.ConvertRma(rmaId, Actor, _ => true));
        Assert.Equal(ErrorCodes.RmaStateInvalid, twice.Code);
        var decide = Assert.Throws<AppError>(() => SrtRepo.DecideRma(rmaId, true, Actor, null, _ => true));
        Assert.Equal(ErrorCodes.RmaStateInvalid, decide.Code);

        // Without the approve permission the workflow refuses outright.
        Assert.Throws<UnauthorizedAccessException>(() => SrtRepo.DecideRma(rmaId, true, Actor, null, _ => false));
    }

    [Fact]
    public async Task Rma_NoSource_ApproveConvert_CreatesNoInvoiceDraftReturn()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-RMA-NONE", 100000m);
        var rmaId = SrtRepo.CreateRma(
            party.LedgerId, party.NameEn, "NONE", null, string.Empty,
            "WRONGITEM", null,
            new[] { new SrtRepo.RmaLine(0, 42, "MAT-42", "Item", string.Empty, 1m, 30m) },
            Actor);
        SrtRepo.DecideRma(rmaId, approve: true, Actor, null, _ => true);
        var returnDocId = SrtRepo.ConvertRma(rmaId, Actor, _ => true);

        var draft = InvRepo.Load(returnDocId, InvDocKind.SalesReturn);
        Assert.NotNull(draft);
        Assert.Equal(InvDocStatus.Draft, draft!.Status);
        Assert.True(draft.NoInvoice);
        Assert.Equal("NONE", draft.ReturnSourceKind);
        Assert.Equal(party.LedgerId, draft.PartyId);
        Assert.Equal(returnDocId, SrtRepo.GetRma(rmaId)!.LinkedReturnDocId);
    }

    private static InvDoc BuildW6Return(InvDoc original, decimal quantity, string condition, string reasonCode)
        => new()
        {
            Kind = InvDocKind.SalesReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
            DocDate = new DateTime(2026, 11, 12),
            PartyId = original.PartyId,
            PartyCode = original.PartyCode,
            PartyName = original.PartyName,
            WarehouseId = 1,
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            PaymentMethod = InvPaymentMethod.Credit,
            OriginalDocId = original.DocId,
            OriginalDocKind = InvDocKind.SalesInvoice,
            OriginalDocNo = original.DocNo,
            ReturnReasonCode = reasonCode,
            ReturnSourceKind = "INV",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1,
                    ItemId = original.Lines[0].ItemId,
                    ItemCode = original.Lines[0].ItemCode,
                    Description = original.Lines[0].Description,
                    Unit = original.Lines[0].Unit,
                    Qty = quantity,
                    UnitPrice = original.Lines[0].UnitPrice,
                    DiscountPct = original.Lines[0].DiscountPct,
                    TaxCode = original.Lines[0].TaxCode,
                    TaxRate = original.Lines[0].TaxRate,
                    TaxCalculationMode = original.Lines[0].TaxCalculationMode,
                    WarehouseId = original.Lines[0].WarehouseId,
                    ReturnCondition = condition
                }
            }
        };

    [Fact]
    public async Task SalesReturn_DamagedLine_RequiresInspectionAndPostsNoStockOrCogsReversal()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-DAMAGED", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        Assert.Equal(995m, StockQty(db));

        var damaged = BuildW6Return(original, 2m, "Damaged", "DAMAGEDTRANSIT");
        InvRepo.SaveDraft(damaged);
        InvRepo.RestoreSalesReturnLineNumbers(damaged.DocId, new[] { 1 });

        // A Damaged line makes the return inspection-gated (SAL-7022).
        var gate = Assert.Throws<AppError>(
            () => InvRepo.Post(damaged.DocId, InvDocKind.SalesReturn, Actor));
        Assert.Equal(ErrorCodes.ReturnInspectionRequired, gate.Code);
        Assert.Equal(995m, StockQty(db));

        SrtRepo.RecordInspection(damaged.DocId, new Dictionary<int, string> { [1] = "Damaged" }, Actor);
        InvRepo.Post(damaged.DocId, InvDocKind.SalesReturn, Actor);

        // Damaged goods never re-enter stock, and the cost side posts
        // NOTHING: no Dr Inventory, no Cr COGS — the original COGS
        // stands as the write-off loss (migration 100 treatment).
        Assert.Equal(995m, StockQty(db));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{damaged.DocNo}';"));
        var gl = SingleEntry(db, "SRT", damaged.DocId).Lines;
        Assert.Equal(60m, gl.Single(l => l.Code == "302").Debit);
        Assert.Equal(60m, gl.Single(l => l.Code == "1201").Credit);
        Assert.DoesNotContain(gl, l => l.Code is "1203" or "401");
        Assert.Equal(60m, LedgerSum(db, party.LedgerId, "SRT", debit: false));
    }

    [Fact]
    public async Task SalesReturn_QuarantineLine_LandsInQuarantineWarehouseAtOriginalCost()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-QUAR", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        Assert.Equal(995m, StockQty(db));

        var quarantine = BuildW6Return(original, 2m, "Quarantine", "DEFECTIVE");
        InvRepo.SaveDraft(quarantine);
        InvRepo.RestoreSalesReturnLineNumbers(quarantine.DocId, new[] { 1 });
        SrtRepo.RecordInspection(quarantine.DocId, new Dictionary<int, string> { [1] = "Quarantine" }, Actor);
        InvRepo.Post(quarantine.DocId, InvDocKind.SalesReturn, Actor);

        // Available stock is unchanged; the goods sit in quarantine.
        Assert.Equal(995m, StockQty(db));
        var quarantineQty = Scalar(db, $"""
            SELECT COALESCE(b.available_qty, 0) FROM warehouses w
            LEFT JOIN item_stock_balances b
              ON b.warehouse_id = w.warehouse_id AND b.company_id = '{CompanyCode}' AND b.item_id = 42
            WHERE w.company_id = '{CompanyCode}' AND w.is_quarantine = 1;
            """);
        Assert.Equal(2m, quarantineQty);
        // The GL still reverses COGS into Inventory at original cost
        // (2 x 40): inventory GL follows the valuation wherever the
        // stock physically sits.
        var gl = SingleEntry(db, "SRT", quarantine.DocId).Lines;
        Assert.Equal(80m, gl.Single(l => l.Code == "1203").Debit);
        Assert.Equal(80m, gl.Single(l => l.Code == "401").Credit);
    }

    [Fact]
    public async Task SalesReturn_ApprovalFlagOn_BlocksPostingUntilApproved()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-APPR", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);

        SrtRepo.SaveSettings(new SrtRepo.SrtSettings(ApprovalRequired: true, InspectionAmountThreshold: null), Actor);
        var gated = BuildW6Return(original, 2m, "Good", "OTHER");
        InvRepo.SaveDraft(gated);
        InvRepo.RestoreSalesReturnLineNumbers(gated.DocId, new[] { 1 });
        Assert.Equal("PendingApproval", InvRepo.Load(gated.DocId, InvDocKind.SalesReturn)!.ApprovalStatus);

        var blocked = Assert.Throws<InvalidOperationException>(
            () => InvRepo.Post(gated.DocId, InvDocKind.SalesReturn, Actor));
        Assert.Contains("must be approved", blocked.Message, StringComparison.OrdinalIgnoreCase);

        // Approval itself is permission-gated (SALES.RETURN.APPROVE).
        Assert.Throws<UnauthorizedAccessException>(() => SrtRepo.Approve(gated.DocId, Actor, _ => false));
        // Rejection requires a reason.
        Assert.Throws<ArgumentException>(() => SrtRepo.Reject(gated.DocId, Actor, " ", _ => true));

        // Separation of duties: the creator cannot approve own return.
        using (var c = new SqliteConnection($"Data Source={db.DbPath};"))
        {
            c.Open();
            using var u = c.CreateCommand();
            u.CommandText = "UPDATE sales_documents SET created_by = $a WHERE doc_id = $id";
            u.Parameters.AddWithValue("$a", Actor);
            u.Parameters.AddWithValue("$id", gated.DocId);
            u.ExecuteNonQuery();
        }
        Assert.Throws<ShouTech.Domain.AppError>(() => SrtRepo.Approve(gated.DocId, Actor, _ => true));
        SrtRepo.Approve(gated.DocId, "approver-2", _ => true);
        InvRepo.Post(gated.DocId, InvDocKind.SalesReturn, Actor);
        Assert.Equal(997m, StockQty(db));
    }

    [Fact]
    public async Task NoInvoiceReturn_PostsPartyCreditAndStockAtCurrentCost()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-WALKIN", 100000m);

        var walkIn = new InvDoc
        {
            Kind = InvDocKind.SalesReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
            DocDate = new DateTime(2026, 11, 12),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            CurrencyCode = "SAR",
            ExchangeRate = 1m,
            PaymentMethod = InvPaymentMethod.Credit,
            ReturnReasonCode = "OTHER",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Description = "Item",
                    Qty = 3m, UnitPrice = 50m, ReturnCondition = "Good"
                }
            }
        };

        // Only a SALES.RETURN.APPROVE holder may create one.
        Assert.Throws<UnauthorizedAccessException>(() => SrtRepo.CreateNoInvoiceReturn(walkIn, _ => false));
        var docId = SrtRepo.CreateNoInvoiceReturn(walkIn, _ => true);
        var stored = InvRepo.Load(docId, InvDocKind.SalesReturn)!;
        Assert.True(stored.NoInvoice);
        Assert.Equal("NONE", stored.ReturnSourceKind);

        InvRepo.Post(docId, InvDocKind.SalesReturn, Actor);

        // Stock re-enters at the CURRENT valuation cost (avg 40 — no
        // original cost exists); the party is credited the full face
        // value through the party ledger only.
        Assert.Equal(1003m, StockQty(db));
        Assert.Equal(150m, LedgerSum(db, party.LedgerId, "SRT", debit: false));
        var gl = SingleEntry(db, "SRT", docId).Lines;
        Assert.Equal(150m, gl.Single(l => l.Code == "302").Debit);
        Assert.Equal(150m, gl.Single(l => l.Code == "1201").Credit);
        Assert.Equal(120m, gl.Single(l => l.Code == "1203").Debit);
        Assert.Equal(120m, gl.Single(l => l.Code == "401").Credit);
    }

    [Fact]
    public async Task DeliveryReturn_RelievesDeliveredNotBilledAndCapsCumulativeQuantity()
    {
        using var db = await SeededAsync();
        AccRepo.Save(null, new AccRepo.AccRec(
            string.Empty, "1215", null, "Stock Delivered Not Billed", "Stock Delivered Not Billed",
            "Postable", "Active", "Low", "Unspecified",
            false, false, false, false, false, false, 0m, string.Empty, 0m, 0m, 0m),
            renumberDescendants: false);
        var party = await SavePartyAsync(db, "C", "CUST-DLVRET", 100000m);
        var orderRepository = new OrderDocumentRepository("SQLite", db.ConnectionString);
        var chainRepository = new CommercialDocumentRepository("SQLite", db.ConnectionString);
        var service = new OrderService(orderRepository, chainRepository);

        var orderId = await service.CreateOrderAsync(
            new CommercialDocumentDraft(
                db.CompanyId, CommercialDocKinds.SalesOrder, "SO-DLVRET",
                new DateOnly(2026, 11, 10), party.LedgerId, party.NameEn, 1, "SAR", 1m, null,
                new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 25m, 0m, 0m, 1) },
                party.Code, new DateOnly(2026, 11, 30), null),
            Actor);
        await service.PostOrderAsync(CommercialDocSide.Sales, orderId, Actor);
        var (deliveryId, deliveryNo) = await service.CreateSalesDeliveryAsync(
            orderId, new DateOnly(2026, 11, 11), Actor, _ => true, new Dictionary<int, decimal> { [1] = 3m }, 1);
        await service.PostSalesDeliveryAsync(deliveryId, Actor, _ => true);
        Assert.Equal(997m, StockQty(db));

        InvDoc BuildDeliveryReturn(decimal qty) => new()
        {
            Kind = InvDocKind.SalesReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
            DocDate = new DateTime(2026, 11, 12),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            WarehouseId = 1,
            CurrencyCode = "SAR",
            ExchangeRate = 1m,
            PaymentMethod = InvPaymentMethod.Credit,
            OriginalDocId = deliveryId,
            OriginalDocNo = deliveryNo,
            ReturnReasonCode = "WRONGITEM",
            ReturnSourceKind = "DLV",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Description = "Item 42",
                    Unit = "PCS", Qty = qty, UnitPrice = 25m, WarehouseId = 1, ReturnCondition = "Good"
                }
            }
        };

        var first = BuildDeliveryReturn(1m);
        SrtRepo.SaveDeliveryReturn(first);
        InvRepo.Post(first.DocId, InvDocKind.SalesReturn, Actor);

        // Goods back in stock at the original delivery cost (40); the
        // ONLY GL is Dr Inventory / Cr 1215 — no revenue, no tax, no
        // receivable, and no party-ledger row (nothing was billed).
        Assert.Equal(998m, StockQty(db));
        var gl = SingleEntry(db, "SRT", first.DocId).Lines;
        Assert.Equal(40m, gl.Single(l => l.Code == "1203").Debit);
        Assert.Equal(40m, gl.Single(l => l.Code == "1215").Credit);
        Assert.DoesNotContain(gl, l => l.Code is "1201" or "301" or "302" or "401");
        Assert.Equal(0m, LedgerSum(db, party.LedgerId, "SRT", debit: false));
        Assert.Equal(1m, SrtRepo.GetAlreadyReturnedForDelivery(deliveryId)[1]);

        // Cumulative cap across delivery returns: 1 already returned,
        // 3 delivered — returning 3 more exceeds the remaining 2.
        var excessive = BuildDeliveryReturn(3m);
        SrtRepo.SaveDeliveryReturn(excessive);
        var error = Assert.Throws<AppError>(
            () => InvRepo.Post(excessive.DocId, InvDocKind.SalesReturn, Actor));
        Assert.Equal(ErrorCodes.ReturnQuantityExceeded, error.Code);
        Assert.Equal(998m, StockQty(db));
    }

    [Fact]
    public async Task ReturnReasons_SeededWithDefaultConditionsAndSettingsDefaultOff()
    {
        using var db = await SeededAsync();
        var reasons = SrtRepo.ListReasons();
        Assert.Contains(reasons, r => r.Code == "DEFECTIVE" && r.DefaultCondition == "Quarantine");
        Assert.Contains(reasons, r => r.Code == "DAMAGEDTRANSIT" && r.DefaultCondition == "Damaged");
        Assert.Contains(reasons, r => r.Code == "WRONGITEM" && r.DefaultCondition == "Good");
        Assert.Contains(reasons, r => r.Code == "CHANGEDMIND" && r.DefaultCondition == "Good");
        Assert.Contains(reasons, r => r.Code == "EXPIRED" && r.DefaultCondition == "Quarantine");
        Assert.Contains(reasons, r => r.Code == "OTHER" && r.DefaultCondition == "Good");
        var settings = SrtRepo.GetSettings();
        Assert.False(settings.ApprovalRequired);
        Assert.Null(settings.InspectionAmountThreshold);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task PurchaseReturn_PostingRejectsCumulativeQuantityAboveOriginalSupplierInvoice()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "S", "SUP-RETURN", 100000m);
        var original = BuildDoc(InvDocKind.PurchaseInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        var stockAfterReceipt = StockQty(db);
        Assert.Equal(original.DocId, InvRepo.LoadByNumber(original.DocNo, InvDocKind.PurchaseInvoice)!.DocId);

        InvDoc BuildReturn(decimal quantity) => new()
        {
            Kind = InvDocKind.PurchaseReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.PurchaseReturn),
            DocDate = new DateTime(2026, 11, 12),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            WarehouseId = 1,
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            PaymentMethod = InvPaymentMethod.Credit,
            OriginalDocId = original.DocId,
            OriginalDocKind = InvDocKind.PurchaseInvoice,
            OriginalDocNo = original.DocNo,
            Notes = "Supplier return",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1,
                    ItemId = original.Lines[0].ItemId,
                    ItemCode = original.Lines[0].ItemCode,
                    Description = original.Lines[0].Description,
                    Unit = original.Lines[0].Unit,
                    Qty = quantity,
                    UnitPrice = original.Lines[0].UnitPrice,
                    DiscountPct = original.Lines[0].DiscountPct,
                    TaxCode = original.Lines[0].TaxCode,
                    TaxRate = original.Lines[0].TaxRate,
                    TaxCalculationMode = original.Lines[0].TaxCalculationMode,
                    WarehouseId = original.Lines[0].WarehouseId
                }
            }
        };

        var firstReturn = BuildReturn(3m);
        InvRepo.SaveDraft(firstReturn);
        InvRepo.RestoreReturnLineNumbers(firstReturn.DocId, InvDocKind.PurchaseReturn, new[] { 1 });
        InvRepo.Post(firstReturn.DocId, InvDocKind.PurchaseReturn, Actor);
        Assert.Equal(stockAfterReceipt - 3m, StockQty(db));
        Assert.Equal(3m, InvRepo.GetAlreadyReturnedPurchaseQuantities(original.DocId)[1]);
        Assert.Equal(1m, Scalar(db,
            "SELECT COUNT(*) FROM purchase_return_line_allocations WHERE original_doc_id = " + original.DocId.ToString(CultureInfo.InvariantCulture)));

        var secondReturn = BuildReturn(3m);
        InvRepo.SaveDraft(secondReturn);
        InvRepo.RestoreReturnLineNumbers(secondReturn.DocId, InvDocKind.PurchaseReturn, new[] { 1 });
        var error = Assert.Throws<InvalidOperationException>(
            () => InvRepo.Post(secondReturn.DocId, InvDocKind.PurchaseReturn, Actor));
        Assert.Contains("exceeds the remaining returnable quantity", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(stockAfterReceipt - 3m, StockQty(db));
        Assert.Equal(1m, Scalar(db,
            "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind = 'PRT' AND status = 'Posted' AND original_doc_id = " + original.DocId.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task ConcurrentPurchaseReturns_CannotConsumeTheSameRemainingInvoiceQuantity()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "S", "SUP-RETURN-RACE", 100000m);
        var original = BuildDoc(InvDocKind.PurchaseInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);

        InvDoc BuildReturn() => new()
        {
            Kind = InvDocKind.PurchaseReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.PurchaseReturn),
            DocDate = new DateTime(2026, 11, 12),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            WarehouseId = 1,
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            PaymentMethod = InvPaymentMethod.Credit,
            OriginalDocId = original.DocId,
            OriginalDocKind = InvDocKind.PurchaseInvoice,
            OriginalDocNo = original.DocNo,
            Lines =
            {
                new InvLine
                {
                    LineNo = 1,
                    ItemId = original.Lines[0].ItemId,
                    ItemCode = original.Lines[0].ItemCode,
                    Description = original.Lines[0].Description,
                    Unit = original.Lines[0].Unit,
                    Qty = 3m,
                    UnitPrice = original.Lines[0].UnitPrice,
                    DiscountPct = original.Lines[0].DiscountPct,
                    TaxCode = original.Lines[0].TaxCode,
                    TaxRate = original.Lines[0].TaxRate,
                    TaxCalculationMode = original.Lines[0].TaxCalculationMode,
                    WarehouseId = original.Lines[0].WarehouseId
                }
            }
        };

        var first = BuildReturn();
        InvRepo.SaveDraft(first);
        var second = BuildReturn();
        InvRepo.SaveDraft(second);
        InvRepo.RestoreReturnLineNumbers(first.DocId, InvDocKind.PurchaseReturn, new[] { 1 });
        InvRepo.RestoreReturnLineNumbers(second.DocId, InvDocKind.PurchaseReturn, new[] { 1 });

        static bool TryPost(long id)
        {
            try
            {
                InvRepo.Post(id, InvDocKind.PurchaseReturn, Actor);
                return true;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
            {
                return false;
            }
        }

        var results = await Task.WhenAll(
            Task.Run(() => TryPost(first.DocId)),
            Task.Run(() => TryPost(second.DocId)));

        Assert.Single(results, posted => posted);
        Assert.Equal(3m, InvRepo.GetAlreadyReturnedPurchaseQuantities(original.DocId)[1]);
        Assert.Equal(1m, Scalar(db,
            "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind = 'PRT' AND status = 'Posted' AND original_doc_id = " + original.DocId.ToString(CultureInfo.InvariantCulture)));
    }

    [Fact]
    public async Task DeliveryLinkedInvoice_PostsThroughChainWithoutSecondStockIssue()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-DLV", 100000m);
        var orderRepository = new OrderDocumentRepository("SQLite", db.ConnectionString);
        var chainRepository = new CommercialDocumentRepository("SQLite", db.ConnectionString);
        var service = new OrderService(orderRepository, chainRepository);

        var orderId = await service.CreateOrderAsync(
            new CommercialDocumentDraft(
                db.CompanyId,
                CommercialDocKinds.SalesOrder,
                "SO-INV-DLV",
                new DateOnly(2026, 11, 10),
                party.LedgerId,
                party.NameEn,
                1,
                "SAR",
                1m,
                null,
                new[]
                {
                    new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 25m, 0m, 0m, 1)
                },
                party.Code,
                new DateOnly(2026, 11, 30),
                null),
            Actor);
        await service.PostOrderAsync(CommercialDocSide.Sales, orderId, Actor);

        var (deliveryId, deliveryNo) = await service.CreateSalesDeliveryAsync(
            orderId, new DateOnly(2026, 11, 11), Actor, _ => true,
            new Dictionary<int, decimal> { [1] = 2m }, 1);
        await service.PostSalesDeliveryAsync(deliveryId, Actor, _ => true);
        var stockAfterDelivery = StockQty(db);
        Assert.Equal(998m, stockAfterDelivery);

        var (invoiceId, invoiceNo) = await service.CreateSalesInvoiceFromDeliveryAsync(
            deliveryId, new DateOnly(2026, 11, 12), Actor, _ => true);
        // Exercise the same repository entry point used by InvoiceWin.
        InvRepo.Post(invoiceId, InvDocKind.SalesInvoice, Actor);

        Assert.Equal(998m, StockQty(db));
        Assert.Equal(-80m, Scalar(db,
            $"SELECT COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{deliveryNo}' AND item_id = 42;"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{invoiceNo}' AND item_id = 42;"));

        var gl = SingleEntry(db, "SAL", invoiceId).Lines.ToDictionary(
            line => line.Code, line => (line.Debit, line.Credit), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(50m, gl["1201"].Debit);
        Assert.Equal(50m, gl["301"].Credit);
        Assert.Equal(80m, gl["401"].Debit);
        Assert.Equal(80m, gl["1203"].Credit);
    }

    [Fact]
    public async Task LoadAndPost_RejectMismatchedStoredDocumentKind()
    {
        using var db = await SeededAsync();
        var beforeStock = StockQty(db);
        var doc = BuildDoc(InvDocKind.SalesInvoice, null, string.Empty,
            qty: 2m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m,
            method: InvPaymentMethod.Cash);
        InvRepo.SaveDraft(doc);

        Assert.Throws<InvalidOperationException>(
            () => InvRepo.Load(doc.DocId, InvDocKind.SalesReturn));
        Assert.Throws<InvalidOperationException>(
            () => InvRepo.Post(doc.DocId, InvDocKind.SalesReturn, Actor));

        var original = InvRepo.Load(doc.DocId, InvDocKind.SalesInvoice);
        Assert.NotNull(original);
        Assert.Equal(InvDocStatus.Draft, original!.Status);
        Assert.Equal(beforeStock, StockQty(db));
        Assert.Equal(0m, Scalar(db, "SELECT COUNT(*) FROM journal_entries;"));
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
    }

    [Fact]
    public async Task Load_RestoresLineWarehouseNameFromItsStoredColumn()
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(InvDocKind.SalesInvoice, null, string.Empty,
            qty: 1m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m,
            method: InvPaymentMethod.Cash);
        doc.Lines[0].WarehouseName = "Line Warehouse";
        InvRepo.SaveDraft(doc);

        var loaded = InvRepo.Load(doc.DocId, InvDocKind.SalesInvoice);

        Assert.NotNull(loaded);
        Assert.Equal("Line Warehouse", loaded!.Lines.Single().WarehouseName);
    }

    [Fact]
    public async Task NextDocNo_UsesHighestExistingSequenceInsteadOfRowCount()
    {
        using var db = await SeededAsync();
        var year = DateTime.Today.Year.ToString(CultureInfo.InvariantCulture);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO sales_documents
                    (company_id, doc_kind, doc_no, doc_date, status, is_deleted)
                VALUES
                    ($company, 'SAL', $number, $date, 'Draft', 0);
                """;
            command.Parameters.AddWithValue("$company", CompanyCode);
            command.Parameters.AddWithValue("$number", $"SAL-{year}-0007");
            command.Parameters.AddWithValue("$date", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            command.ExecuteNonQuery();
        }

        Assert.Equal("SAL-8", InvRepo.NextDocNo(InvDocKind.SalesInvoice));
    }

    [Fact]
    public async Task NextDocNo_AllocatesUniqueNumbersForConcurrentCallers()
    {
        using var db = await SeededAsync();
        const int callers = 12;

        var allocated = await Task.WhenAll(
            Enumerable.Range(0, callers)
                .Select(_ => Task.Run(() => InvRepo.NextDocNo(InvDocKind.SalesInvoice))));

        var expected = Enumerable.Range(1, callers)
            .Select(value => $"SAL-{value}")
            .ToArray();

        Assert.Equal(callers, allocated.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(expected, allocated.OrderBy(value => long.Parse(value.AsSpan(4), CultureInfo.InvariantCulture)).ToArray());
    }

    [Fact]
    public async Task SaveDraft_AllocatesMissingNumberWithinItsDatabaseTransaction()
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(InvDocKind.SalesInvoice, null, string.Empty,
            qty: 1m, price: 25m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m,
            method: InvPaymentMethod.Cash);
        doc.DocNo = string.Empty;

        InvRepo.SaveDraft(doc);

        Assert.Equal("SAL-2", doc.DocNo);
        Assert.True(doc.DocId > 0);
    }

    // ------------------------------------------------------------ (a)

    [Fact]
    public async Task HeaderDiscount_Stored1050_Posts1050_ToGlAndPartyLedger()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-1", creditLimit: 0m);

        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, "CUST-1",
            qty: 10m, price: 100m, taxRate: 15m, discount: 100m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        Assert.Equal(1050m, StoredGrand(db, "sales_documents", doc.DocId));

        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(1050m, LedgerSum(db, party.LedgerId, "SAL", debit: true));
        Assert.Equal(0m, LedgerSum(db, party.LedgerId, "SAL", debit: false));
        var entry = SingleEntry(db, "SAL", doc.DocId);
        Assert.Equal(1050m, entry.Lines.Where(l => l.Code == "1201").Sum(l => l.Debit));
        Assert.Equal(900m, entry.Lines.Where(l => l.Code == "301").Sum(l => l.Credit));
        Assert.Equal(150m, entry.Lines.Where(l => l.Code == "2205").Sum(l => l.Credit));
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
    }

    [Fact]
    public async Task PostedInvoice_RejectsRetryWithoutDuplicatingAnyPostingEffects()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-RETRY", creditLimit: 0m);
        var stockBefore = StockQty(db);
        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, "CUST-RETRY",
            qty: 2m, price: 25m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);

        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var postedStock = StockQty(db);
        var journalCount = Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'SAL' AND source_doc_id = '{doc.DocId}';");
        var ledgerCount = Scalar(db,
            $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};");
        var movementCount = Scalar(db,
            $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{doc.DocNo}';");

        Assert.Throws<InvalidOperationException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));

        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, doc.Kind)!.Status);
        Assert.Equal(postedStock, StockQty(db));
        Assert.Equal(stockBefore - 2m, postedStock);
        Assert.Equal(journalCount, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'SAL' AND source_doc_id = '{doc.DocId}';"));
        Assert.Equal(ledgerCount, Scalar(db,
            $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
        Assert.Equal(movementCount, Scalar(db,
            $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{doc.DocNo}';"));
    }

    [Fact]
    public async Task PurchaseInvoice_UsesSupplierSpecificPayableAccount()
    {
        using var db = await SeededAsync();
        var supplier = await SavePartyAsync(db, "S", "SUP-CUSTOM-AP", 100000m, "2203");
        var doc = BuildDoc(InvDocKind.PurchaseInvoice, supplier.LedgerId, supplier.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m,
            method: InvPaymentMethod.Credit);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var lines = SingleEntry(db, "PUR", doc.DocId).Lines;
        Assert.Equal(100m, lines.Where(line => line.Code == "2203").Sum(line => line.Credit));
        Assert.DoesNotContain(lines, line => line.Code == "2201");
    }

    [Fact]
    public async Task PurchaseDiscount_Stored1050_Posts1050_ToPayableAndGl()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "S", "SUP-1", creditLimit: 0m);

        var doc = BuildDoc(InvDocKind.PurchaseInvoice, party.LedgerId, "SUP-1",
            qty: 10m, price: 100m, taxRate: 15m, discount: 100m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        Assert.Equal(1050m, StoredGrand(db, "purchase_documents", doc.DocId));

        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(1050m, LedgerSum(db, party.LedgerId, "PUR", debit: false));
        var entry = SingleEntry(db, "PUR", doc.DocId);
        Assert.Equal(900m, entry.Lines.Where(l => l.Code == "1203").Sum(l => l.Debit));
        Assert.DoesNotContain(entry.Lines, l => l.Code == "402");
        Assert.Equal(150m, entry.Lines.Where(l => l.Code == "1205").Sum(l => l.Debit));
        Assert.Equal(1050m, entry.Lines.Where(l => l.Code == "2201").Sum(l => l.Credit));
    }

    [Fact]
    public async Task ManualStockPurchaseInvoice_PostsPaymentBlockedUntilAnotherAuditorReleases()
    {
        using var db = await SeededAsync();
        var supplier = await SavePartyAsync(db, "S", "SUP-MANUAL-STOCK", 0m);
        var doc = BuildDoc(InvDocKind.PurchaseInvoice, supplier.LedgerId, supplier.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, doc.Kind)!.Status);
        Assert.Equal("Blocked", ScalarText(db,
            $"SELECT decision FROM purchase_match_evaluations WHERE company_code='{CompanyCode}' AND invoice_doc_id={doc.DocId};"));
        Assert.Contains("MANUAL_STOCK_INVOICE_NO_RECEIPT", ScalarText(db,
            $"SELECT reason_codes_json FROM purchase_match_evaluations WHERE company_code='{CompanyCode}' AND invoice_doc_id={doc.DocId};"));

        long paymentLedgerId;
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var payment = connection.CreateCommand();
            payment.CommandText = $"""
                INSERT INTO party_ledger
                    (company_id, party_kind, party_id, doc_kind, doc_id, doc_no,
                     entry_date, debit, credit, currency_code, note)
                VALUES
                    ('{CompanyCode}', 'S', {supplier.LedgerId}, 'PAY', 9101, 'PAY-MANUAL-STOCK',
                     '2026-03-10', 100, 0, 'SAR', 'Manual stock payment')
                RETURNING ledger_id;
                """;
            paymentLedgerId = Convert.ToInt64(payment.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        var reconciliation = new ReconciliationRepository("SQLite", db.ConnectionString);
        var blocked = await Assert.ThrowsAsync<AppError>(() =>
            reconciliation.AllocateAsync(CompanyCode, "S", paymentLedgerId,
                "PURCHASE", doc.DocId, 100m, Actor));
        Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, blocked.Code);
        Assert.Contains("three-way match", blocked.Message, StringComparison.OrdinalIgnoreCase);

        var evaluationId = Guid.Parse(ScalarText(db,
            $"SELECT evaluation_id FROM purchase_match_evaluations WHERE company_code='{CompanyCode}' AND invoice_doc_id={doc.DocId};"));
        var matchRepository = new PurchaseMatchPolicyRepository("SQLite", db.ConnectionString);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            matchRepository.RecordOverrideAsync(
                CompanyCode, doc.DocId, evaluationId, Actor, "Self release attempt"));
        await matchRepository.RecordOverrideAsync(
            CompanyCode, doc.DocId, evaluationId, "auditor-02", "Receipt verified by auditor");
        await reconciliation.AllocateAsync(CompanyCode, "S", paymentLedgerId,
            "PURCHASE", doc.DocId, 100m, Actor);
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM payment_allocations WHERE doc_table='PURCHASE' AND doc_id={doc.DocId};"));
    }

    [Fact]
    public async Task ManualServicePurchaseInvoice_PostsPassWithoutReceipt()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO items
                    (item_id, company_id, code, name, is_stocked, is_service, item_type, avg_cost, is_deleted)
                VALUES (43, '{CompanyCode}', 'SVC-43', 'Service', 0, 1, 'service', 0, 0);
                """;
            cmd.ExecuteNonQuery();
        }
        var supplier = await SavePartyAsync(db, "S", "SUP-MANUAL-SERVICE", 0m);
        var doc = BuildDoc(InvDocKind.PurchaseInvoice, supplier.LedgerId, supplier.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        doc.Lines[0].ItemId = 43;
        doc.Lines[0].ItemCode = "SVC-43";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal("Pass", ScalarText(db,
            $"SELECT decision FROM purchase_match_evaluations WHERE company_code='{CompanyCode}' AND invoice_doc_id={doc.DocId};"));
        Assert.Contains("MANUAL_SERVICE_NO_RECEIPT", ScalarText(db,
            $"SELECT reason_codes_json FROM purchase_match_evaluations WHERE company_code='{CompanyCode}' AND invoice_doc_id={doc.DocId};"));
    }

    [Fact]
    public async Task ManualStockPurchaseInvoice_PaidAtPosting_IsRefusedBeforePosting()
    {
        using var db = await SeededAsync();
        var supplier = await SavePartyAsync(db, "S", "SUP-MANUAL-PAID", 0m);
        var doc = BuildDoc(InvDocKind.PurchaseInvoice, supplier.LedgerId, supplier.Code,
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 100m,
            method: InvPaymentMethod.Cash);
        InvRepo.SaveDraft(doc);

        var error = Assert.Throws<InvalidOperationException>(() =>
            InvRepo.Post(doc.DocId, doc.Kind, Actor));
        Assert.Contains("payment-blocked", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(InvDocStatus.Draft, InvRepo.Load(doc.DocId, doc.Kind)!.Status);
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM purchase_match_evaluations WHERE invoice_doc_id={doc.DocId};"));
    }

    [Fact]
    public async Task PurchaseInvoiceReturn_AuditsReleasedSupplierPaymentAllocation()
    {
        using var db = await SeededAsync();
        var supplier = await SavePartyAsync(db, "S", "SUP-RET-1", creditLimit: 0m);
        var stockBefore = StockQty(db);

        var invoice = BuildDoc(InvDocKind.PurchaseInvoice, supplier.LedgerId, "SUP-RET-1",
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(invoice);
        InvRepo.Post(invoice.DocId, invoice.Kind, Actor);

        long paymentLedgerId;
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var payment = connection.CreateCommand();
            payment.CommandText = """
                INSERT INTO party_ledger
                    (company_id, party_kind, party_id, doc_kind, doc_no, entry_date,
                     debit, credit, currency_code, note)
                VALUES
                    ($company, 'S', $party, 'PAY', 'PAY-RET-1', '2026-11-10',
                     100, 0, 'SAR', 'Supplier payment used for invoice settlement')
                RETURNING ledger_id;
                """;
            payment.Parameters.AddWithValue("$company", CompanyCode);
            payment.Parameters.AddWithValue("$party", supplier.LedgerId);
            paymentLedgerId = Convert.ToInt64(payment.ExecuteScalar(), CultureInfo.InvariantCulture);

            using var allocation = connection.CreateCommand();
            allocation.CommandText = """
                INSERT INTO payment_allocations
                    (allocation_id, company_id, document_company_id, party_kind, party_id,
                     payment_ledger_id, doc_table, doc_id, doc_no, amount, allocated_by, note)
                VALUES
                    ($allocation, $company, $documentCompany, 'S', $party,
                     $payment, 'PURCHASE', $doc, $docNo, 100, $actor, 'Full supplier invoice settlement');
                """;
            allocation.Parameters.AddWithValue("$allocation", Guid.NewGuid().ToString("D"));
            allocation.Parameters.AddWithValue("$company", CompanyCode);
            allocation.Parameters.AddWithValue("$documentCompany", CompanyCode);
            allocation.Parameters.AddWithValue("$party", supplier.LedgerId);
            allocation.Parameters.AddWithValue("$payment", paymentLedgerId);
            allocation.Parameters.AddWithValue("$doc", invoice.DocId);
            allocation.Parameters.AddWithValue("$docNo", invoice.DocNo);
            allocation.Parameters.AddWithValue("$actor", Actor);
            allocation.ExecuteNonQuery();

            using var paid = connection.CreateCommand();
            paid.CommandText = "UPDATE purchase_documents SET paid_amount=100 WHERE doc_id=$doc AND company_id=$company;";
            paid.Parameters.AddWithValue("$doc", invoice.DocId);
            paid.Parameters.AddWithValue("$company", CompanyCode);
            Assert.Equal(1, paid.ExecuteNonQuery());
        }

        var reversalId = InvRepo.ReversePostedInvoice(
            invoice.DocId, InvDocKind.PurchaseInvoice, "Supplier returned the full delivery", Actor);

        Assert.Equal(stockBefore, StockQty(db));
        Assert.Equal(0m, Scalar(db,
            $"SELECT paid_amount FROM purchase_documents WHERE doc_id={invoice.DocId};"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM payment_allocations WHERE company_id='{CompanyCode}' AND doc_table='PURCHASE' AND doc_id={invoice.DocId};"));
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM payment_allocation_reversal_audit WHERE company_id='{CompanyCode}' AND doc_table='PURCHASE' AND doc_id={invoice.DocId};"));
        Assert.Equal(100m, Scalar(db,
            $"SELECT amount FROM payment_allocation_reversal_audit WHERE company_id='{CompanyCode}' AND doc_table='PURCHASE' AND doc_id={invoice.DocId};"));
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM payment_allocation_reversal_audit WHERE company_id='{CompanyCode}' AND doc_table='PURCHASE' AND doc_id={invoice.DocId} AND released_by='{Actor}';"));

        var returnDoc = InvRepo.Load(reversalId, InvDocKind.PurchaseReturn);
        Assert.NotNull(returnDoc);
        var persistedInvoice = InvRepo.Load(invoice.DocId, InvDocKind.PurchaseInvoice);
        Assert.NotNull(persistedInvoice);
        Assert.Equal(persistedInvoice!.StoredGrandTotal, returnDoc!.StoredGrandTotal);

        var journalId = ScalarText(db,
            $"SELECT journal_entry_id FROM journal_entries WHERE source_doc_type='PRT' AND source_doc_id='{reversalId}' AND status=1;");
        Assert.Equal(journalId, ScalarText(db,
            $"SELECT reversal_journal_id FROM payment_allocation_reversal_audit WHERE company_id='{CompanyCode}' AND doc_id={invoice.DocId};"));

        var reconciliation = new ReconciliationRepository("SQLite", db.ConnectionString);
        var availablePayments = await reconciliation.GetPaymentsAsync(CompanyCode, "S");
        var reopenedPayment = Assert.Single(availablePayments, row => row.LedgerId == paymentLedgerId);
        Assert.Equal(100m, reopenedPayment.Available);
    }

    // ------------------------------------------------------------ (b)

    [Fact]
    public async Task ExtraCharges_StoredTotal_PostsIncludingCharges()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-1", creditLimit: 0m);

        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, "CUST-1",
            qty: 10m, price: 100m, taxRate: 0m, discount: 0m, extra: 75m, paid: 0m);
        InvRepo.SaveDraft(doc);
        Assert.Equal(1075m, StoredGrand(db, "sales_documents", doc.DocId));

        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(1075m, LedgerSum(db, party.LedgerId, "SAL", debit: true));
        var entry = SingleEntry(db, "SAL", doc.DocId);
        Assert.Equal(1075m, entry.Lines.Where(l => l.Code == "301").Sum(l => l.Credit));
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));
    }

    // ------------------------------------------------------------ (c)

    [Fact]
    public async Task Quotation_Post_CreatesNoReceivableNoGlNoStockMovement()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-1", creditLimit: 0m);
        var stockBefore = StockQty(db);

        var doc = BuildDoc(InvDocKind.Quotation, party.LedgerId, "CUST-1",
            qty: 5m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m,
            paid: 500m, method: InvPaymentMethod.Cash);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var loaded = InvRepo.Load(doc.DocId, InvDocKind.Quotation);
        Assert.Equal(InvDocStatus.Posted, loaded!.Status);
        Assert.Equal(string.Empty, loaded.JournalDocNo);
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'QUO' AND source_doc_id = '{doc.DocId}';"));
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM item_stock_movements WHERE document_no = '{doc.DocNo}';"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id = '{doc.DocId}';"));
        Assert.Equal(stockBefore, StockQty(db));
    }

    // ------------------------------------------------------------ (d)

    [Fact]
    public async Task PaidInvoice_Reversal_Unsettles_AndNetsEverythingToZero()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-1", creditLimit: 0m);
        var stockBefore = StockQty(db);

        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, "CUST-1",
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 100m,
            method: InvPaymentMethod.Cash);
        doc.PartyAccountName = "131 - Cash";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        // Settled at posting: balance 0, one allocation, paid_amount 100.
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        Assert.Equal(0m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", "CUST-1")).Balance);
        Assert.Equal(1m, Scalar(db, $"SELECT COUNT(*) FROM payment_allocations WHERE doc_id = {doc.DocId};"));
        Assert.Equal(100m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {doc.DocId};"));

        var reversalId = InvRepo.ReversePostedInvoice(doc.DocId, InvDocKind.SalesInvoice, "step5 test", Actor);

        // Party balance restored to exactly zero net; allocations gone;
        // the original is back to unpaid; stock restored.
        var balance = await repo.GetPartyBalanceAsync(CompanyCode, "C", "CUST-1");
        Assert.Equal(balance.Debit, balance.Credit);
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM payment_allocations WHERE doc_id = {doc.DocId};"));
        Assert.Equal(0m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {doc.DocId};"));
        Assert.Equal(stockBefore, StockQty(db));

        // The reversal document stores the SAME grand total as the
        // original (header money fields copied), so stored totals cancel.
        var reversal = InvRepo.Load(reversalId, InvDocKind.SalesReturn);
        Assert.Equal(100m, reversal!.StoredGrandTotal);

        // GL nets to zero: cash, receivable, inventory and COGS accounts
        // individually, and revenue net of its contra (sales 301 vs
        // sales returns 302 are distinct accounts by design).
        decimal GlNet(string code) => Scalar(db, $"""
            SELECT COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0)
            FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.status = 1 AND a.account_code = '{code}';
            """);
        Assert.Equal(0m, GlNet("131"));  // cash collected, then mirrored out
        Assert.Equal(0m, GlNet("1201")); // receivable
        Assert.Equal(0m, GlNet("1203")); // inventory
        Assert.Equal(0m, GlNet("401"));  // COGS
        Assert.Equal(0m, GlNet("301") + GlNet("302")); // revenue vs returns contra
    }

    // ------------------------------------------------------------ (e)

    [Fact]
    public async Task CreditGuard_EvaluatesTheStoredTotal()
    {
        using var db = await SeededAsync();
        // Limit 1,100: the stored 1,050 passes; the pre-Step-5 recomputed
        // figure (1,150, header discount dropped) would have blocked.
        var party = await SavePartyAsync(db, "C", "CUST-1", creditLimit: 1100m);

        var doc = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, "CUST-1",
            qty: 10m, price: 100m, taxRate: 15m, discount: 100m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor); // must NOT throw

        // A further 100 on top of the posted 1,050 exceeds 1,100 and the
        // guard blocks with ACC-5006 — evaluated on stored figures.
        var second = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, "CUST-1",
            qty: 1m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(second);
        var error = Assert.Throws<AppError>(() => InvRepo.Post(second.DocId, second.Kind, Actor));
        Assert.Equal(ErrorCodes.CreditLimitExceeded, error.Code);
    }

    // ------------------------------------------------------------ kind guards

    [Fact]
    public async Task StockIn_WithParty_CreatesNoPartyLedgerRow()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "S", "SUP-1", creditLimit: 0m);
        var stockBefore = StockQty(db);

        var doc = BuildDoc(InvDocKind.StockIn, party.LedgerId, "SUP-1",
            qty: 5m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m,
            paid: 50m, method: InvPaymentMethod.Cash);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id = '{doc.DocId}';"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id = '{doc.DocId}' AND source_doc_type IN ('SAL', 'PUR');"));
        Assert.Equal(stockBefore + 5m, StockQty(db));
    }


    // ------------------------------------------------------------ stock document reversal (ENT/EXT/OPN)

    private static decimal StockValue(TestDb db)
        => Scalar(db, "SELECT COALESCE(stock_value, 0) FROM item_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 1 AND item_id = 42;");

    [Fact]
    public async Task StockInReversal_CreatesLinkedStockOut_AtOriginalMovementCost()
    {
        using var db = await SeededAsync();
        // Seed: 1,000 @ 40 = 40,000. ENT adds 5 @ 10 = 50.
        var doc = BuildDoc(InvDocKind.StockIn, null, string.Empty,
            qty: 5m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);
        Assert.Equal(1005m, StockQty(db));
        Assert.Equal(40050m, StockValue(db));

        var reversalId = InvRepo.ReversePostedInvoice(
            doc.DocId, InvDocKind.StockIn, "Entered twice", Actor);

        // Quantity AND value return exactly to the pre-ENT position:
        // the reversal issue removes the original 50, not 5 at the
        // blended average (~199).
        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(40000m, StockValue(db));
        var reversal = InvRepo.Load(reversalId, InvDocKind.StockOut);
        Assert.NotNull(reversal);
        Assert.Equal(InvDocStatus.Posted, reversal!.Status);
        Assert.Equal(doc.DocId, reversal.OriginalDocId);
        Assert.Equal(InvDocKind.StockIn, reversal.OriginalDocKind);
        Assert.Equal(doc.DocNo, reversal.OriginalDocNo);
        // Original stays Posted; the pair nets.
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, InvDocKind.StockIn)!.Status);
        Assert.Equal(-50m, Scalar(db,
            $"SELECT cost_amount FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{reversal.DocNo}' AND movement_type = 'EXT';"));
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_kind = 'StockIn' AND original_doc_id = {doc.DocId} AND reversal_doc_kind = 'StockOut' AND reversal_doc_id = {reversalId} AND status = 'Completed' AND reason = 'Entered twice' AND actor = '{Actor}';"));
        // Inventory-only: no journal, no party ledger for either side.
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id IN ('{doc.DocId}', '{reversalId}');"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM party_ledger WHERE doc_id IN ({doc.DocId}, {reversalId});"));
        Assert.True(InvRepo.HasCompletedReversal(doc.DocId, InvDocKind.StockIn));

        // Double reversal and reversing the reversal are both refused.
        var again = Assert.Throws<AppError>(() => InvRepo.ReversePostedInvoice(
            doc.DocId, InvDocKind.StockIn, "Again", Actor));
        Assert.Equal(ErrorCodes.StockDocumentNotReversible, again.Code);
        var reverseReversal = Assert.Throws<AppError>(() => InvRepo.ReversePostedInvoice(
            reversalId, InvDocKind.StockOut, "Undo the undo", Actor));
        Assert.Equal(ErrorCodes.StockDocumentReversalBlocked, reverseReversal.Code);
        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(40000m, StockValue(db));
    }

    [Theory]
    [InlineData(InvDocKind.StockOut, InvDocKind.StockIn)]
    [InlineData(InvDocKind.OpeningStock, InvDocKind.StockOut)]
    public async Task StockOutAndOpeningReversal_NetQuantityAndValue(
        InvDocKind kind, InvDocKind reversalKind)
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(kind, null, string.Empty,
            qty: 5m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);
        var qtyAfterPost = StockQty(db);
        var valueAfterPost = StockValue(db);
        Assert.NotEqual(1000m, qtyAfterPost);
        Assert.NotEqual(40000m, valueAfterPost);

        var reversalId = InvRepo.ReverseStockDocument(doc.DocId, kind, "Wrong document", Actor);

        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(40000m, StockValue(db));
        var reversal = InvRepo.Load(reversalId, reversalKind);
        Assert.NotNull(reversal);
        Assert.Equal(InvDocStatus.Posted, reversal!.Status);
        Assert.Equal(doc.DocNo, reversal.OriginalDocNo);
        // Movement costs net to zero across the pair.
        Assert.Equal(0m, Scalar(db,
            $"SELECT COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no IN ('{doc.DocNo}', '{reversal.DocNo}');"));
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {doc.DocId} AND reversal_doc_id = {reversalId} AND status = 'Completed';"));
    }

    [Fact]
    public async Task StockDocumentReversal_DraftAndMissingReason_AreRefused()
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(InvDocKind.StockIn, null, string.Empty,
            qty: 5m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);

        var draft = Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.StockIn, "Too early", Actor));
        Assert.Equal(ErrorCodes.StockDocumentNotReversible, draft.Code);
        Assert.Throws<ArgumentException>(() => InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.StockIn, "  ", Actor));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {doc.DocId};"));
        Assert.Equal(1000m, StockQty(db));
    }

    [Fact]
    public async Task StockInReversal_WhenStockConsumed_BlocksAndRollsBack()
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(InvDocKind.StockIn, null, string.Empty,
            qty: 5m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);
        // Consume almost everything: only 2 remain, the ENT's 5 cannot
        // be issued back out.
        var consume = BuildDoc(InvDocKind.StockOut, null, string.Empty,
            qty: 1003m, price: 0m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(consume);
        InvRepo.Post(consume.DocId, consume.Kind, Actor);
        Assert.Equal(2m, StockQty(db));

        Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.StockIn, "Entered twice", Actor));

        // One transaction: no compensating document, no reversal row,
        // stock untouched.
        Assert.Equal(2m, StockQty(db));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {doc.DocId};"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM purchase_documents WHERE original_doc_id = {doc.DocId};"));
    }

    [Fact]
    public async Task StockInReversal_MirrorsBatchAndSerialAllocations()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"UPDATE items SET has_batch = 1, has_serial = 1 WHERE company_id = '{CompanyCode}' AND item_id = 42;";
            cmd.ExecuteNonQuery();
        }
        var doc = BuildDoc(InvDocKind.StockIn, null, string.Empty,
            qty: 2m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor, new Dictionary<int, LineBatchSerialCapture>
        {
            [1] = new(
                new List<BatchAllocationRequest> { new("B-REV", 2m, "2027-01-01") },
                new List<SerialSelection> { new("S-REV-1"), new("S-REV-2") },
                false)
        });
        Assert.Equal(1002m, StockQty(db));

        var reversalId = InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.StockIn, "Wrong batch received", Actor);

        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(40000m, StockValue(db));
        // The original batch is emptied and the original serials left
        // stock — no substitutes were allocated.
        Assert.Equal(0m, Scalar(db, """
            SELECT COALESCE(bb.qty_on_hand, 0) FROM stock_batch_balances bb
            JOIN stock_batches b ON b.batch_id = bb.batch_id
            WHERE b.batch_no = 'B-REV' AND bb.warehouse_id = 1;
            """));
        Assert.Equal(2m, Scalar(db,
            "SELECT COUNT(*) FROM stock_serials WHERE serial_no IN ('S-REV-1', 'S-REV-2') AND status = 'Delivered';"));
        var reversal = InvRepo.Load(reversalId, InvDocKind.StockOut);
        Assert.Equal(-20m, Scalar(db,
            $"SELECT cost_amount FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{reversal!.DocNo}' AND movement_type = 'EXT';"));
    }

    [Fact]
    public async Task StockReversalCost_SurvivesRecalculateCosts()
    {
        using var db = await SeededAsync();
        // Build the whole position from movements so the replay has a
        // complete history: empty the seed, opening 1,000 @ 40, ENT
        // 5 @ 10, then reverse the ENT at its exact 50.
        var empty = BuildDoc(InvDocKind.StockOut, null, string.Empty,
            qty: 1000m, price: 0m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(empty);
        InvRepo.Post(empty.DocId, empty.Kind, Actor);
        var opening = BuildDoc(InvDocKind.OpeningStock, null, string.Empty,
            qty: 1000m, price: 40m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(opening);
        InvRepo.Post(opening.DocId, opening.Kind, Actor);
        var doc = BuildDoc(InvDocKind.StockIn, null, string.Empty,
            qty: 5m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);
        var reversalId = InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.StockIn, "Entered twice", Actor);
        var reversal = InvRepo.Load(reversalId, InvDocKind.StockOut);
        Assert.Equal(40000m, StockValue(db));

        var service = new StockRecalculationService("SQLite", db.ConnectionString);
        await service.RecalculateAsync(
            CompanyCode, null, 42, new DateOnly(2026, 1, 1), "reversal cost check", Actor);

        // Replay keeps the reversal issue at exactly 50 instead of
        // re-pricing it at the blended average.
        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(40000m, StockValue(db));
        Assert.Equal(-50m, Scalar(db,
            $"SELECT cost_amount FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{reversal!.DocNo}' AND movement_type = 'EXT';"));
    }

    // Step 9 (F-1 closure): TRN/CNT are no longer blocked with
    // ACC-5014 — they post through their dedicated engines.
    [Fact]
    public async Task StockTransfer_PostsTwoSided_AndConservesValue()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_deleted) VALUES (2, '{CompanyCode}', 2, 'Second', 'Second', 0);";
            cmd.ExecuteNonQuery();
        }
        var doc = BuildDoc(InvDocKind.StockTransfer, null, "", qty: 3m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        doc.TargetWarehouseId = 2;
        doc.TargetWarehouseName = "Second";
        InvRepo.SaveDraft(doc);

        // The destination persists with the document (migration 064).
        var saved = InvRepo.Load(doc.DocId, InvDocKind.StockTransfer);
        Assert.Equal(2, saved!.TargetWarehouseId);

        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(997m, StockQty(db));
        Assert.Equal(3m, Scalar(db, "SELECT COALESCE(available_qty, 0) FROM item_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 2 AND item_id = 42;"));
        // Value is conserved: 1,000 @ 40 = 40,000 before and after.
        Assert.Equal(40000m, Scalar(db, "SELECT COALESCE(SUM(stock_value), 0) FROM item_stock_balances WHERE company_id = '" + CompanyCode + "' AND item_id = 42;"));
        var posted = InvRepo.Load(doc.DocId, InvDocKind.StockTransfer);
        Assert.Equal(InvDocStatus.Posted, posted!.Status);
        Assert.StartsWith("TRF-", posted.JournalDocNo);
        // No party ledger, no GL: a transfer is not a sale or a payment.
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id = '{doc.DocId}';"));
    }

    [Fact]
    public async Task StockTransfer_RetryDoesNotDuplicateStockMovements()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_deleted) VALUES (2, '{CompanyCode}', 2, 'Second', 'Second', 0);";
            cmd.ExecuteNonQuery();
        }

        var doc = BuildDoc(InvDocKind.StockTransfer, null, "", qty: 3m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        doc.TargetWarehouseId = 2;
        doc.TargetWarehouseName = "Second";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var sourceAfterPost = StockQty(db);
        var destinationAfterPost = Scalar(db, "SELECT COALESCE(available_qty, 0) FROM item_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 2 AND item_id = 42;");
        var movementCountAfterPost = Scalar(db, $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN');");

        Assert.Throws<InvalidOperationException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));

        Assert.Equal(sourceAfterPost, StockQty(db));
        Assert.Equal(destinationAfterPost, Scalar(db, "SELECT COALESCE(available_qty, 0) FROM item_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 2 AND item_id = 42;"));
        Assert.Equal(movementCountAfterPost, Scalar(db, $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN');"));
        Assert.Equal(2m, movementCountAfterPost);
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, InvDocKind.StockTransfer)!.Status);
    }

    [Fact]
    public async Task StockTransfer_FailedEngineRevertsPostingClaimWithoutStockEffects()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_deleted) VALUES (2, '{CompanyCode}', 2, 'Second', 'Second', 0);";
            cmd.ExecuteNonQuery();
        }

        var doc = BuildDoc(InvDocKind.StockTransfer, null, "", qty: 1001m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        doc.TargetWarehouseId = 2;
        doc.TargetWarehouseName = "Second";
        InvRepo.SaveDraft(doc);

        Assert.Throws<StkPost.StockTransferException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));

        Assert.Equal(InvDocStatus.Draft, InvRepo.Load(doc.DocId, doc.Kind)!.Status);
        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN');"));
    }

    [Fact]
    public async Task InventoryCount_PostsDeltaOnly_NotFullCountedQty()
    {
        using var db = await SeededAsync();
        Assert.Equal(1000m, StockQty(db)); // book quantity

        // Counted 1003 against book 1000: the movement must be +3,
        // not +1003 (the pre-Step-5 fabrication).
        var doc = BuildDoc(InvDocKind.InventoryCount, null, "", qty: 1003m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(1003m, StockQty(db));
        Assert.Equal(3m, Scalar(db, $"SELECT COALESCE(SUM(qty_in), 0) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND item_id = 42 AND movement_type = 'COUNT_CLOSE';"));
        var posted = InvRepo.Load(doc.DocId, InvDocKind.InventoryCount);
        Assert.Equal(InvDocStatus.Posted, posted!.Status);
    }

    [Fact]
    public async Task InventoryCount_RetryDoesNotDuplicateStockMovements()
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(InvDocKind.InventoryCount, null, "", qty: 1003m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var stockAfterPost = StockQty(db);
        var movementCountAfterPost = Scalar(db, $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type = 'COUNT_CLOSE';");

        Assert.Throws<InvalidOperationException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));

        Assert.Equal(stockAfterPost, StockQty(db));
        Assert.Equal(movementCountAfterPost, Scalar(db, $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type = 'COUNT_CLOSE';"));
        Assert.Equal(1m, movementCountAfterPost);
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, InvDocKind.InventoryCount)!.Status);
    }

    // ------------------------------------------------------------ TRN/CNT reversal (P1)

    private static void AddSecondWarehouse(TestDb db)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_deleted) VALUES (2, '{CompanyCode}', 2, 'Second', 'Second', 0);";
        cmd.ExecuteNonQuery();
    }

    private static decimal WarehouseQty(TestDb db, long warehouseId)
        => Scalar(db, $"SELECT COALESCE(available_qty, 0) FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = {warehouseId} AND item_id = 42;");

    private static decimal WarehouseValue(TestDb db, long warehouseId)
        => Scalar(db, $"SELECT COALESCE(stock_value, 0) FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = {warehouseId} AND item_id = 42;");

    [Fact]
    public async Task StockTransferReversal_SwapsWarehouses_AndNetsQuantityAndValue()
    {
        using var db = await SeededAsync();
        AddSecondWarehouse(db);
        var doc = BuildDoc(InvDocKind.StockTransfer, null, "", qty: 3m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        doc.TargetWarehouseId = 2;
        doc.TargetWarehouseName = "Second";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);
        Assert.Equal(997m, WarehouseQty(db, 1));
        Assert.Equal(3m, WarehouseQty(db, 2));
        Assert.Equal(120m, WarehouseValue(db, 2)); // 3 at the seed rate 40

        // The service layer enforces the transfer key when the
        // session predicate is supplied.
        var denied = Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.StockTransfer, "Wrong destination", Actor, _ => false));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        Assert.Equal(3m, WarehouseQty(db, 2));

        var reversalId = InvRepo.ReversePostedInvoice(
            doc.DocId, InvDocKind.StockTransfer, "Wrong destination", Actor, _ => true);

        Assert.Equal(1000m, WarehouseQty(db, 1));
        Assert.Equal(0m, WarehouseQty(db, 2));
        Assert.Equal(40000m, WarehouseValue(db, 1));
        Assert.Equal(0m, WarehouseValue(db, 2));
        var reversal = InvRepo.Load(reversalId, InvDocKind.StockTransfer);
        Assert.NotNull(reversal);
        Assert.Equal(InvDocStatus.Posted, reversal!.Status);
        Assert.Equal(2, reversal.WarehouseId);
        Assert.Equal(1, reversal.TargetWarehouseId);
        Assert.Equal(doc.DocId, reversal.OriginalDocId);
        Assert.Equal(doc.DocNo, reversal.OriginalDocNo);
        Assert.StartsWith("TRF-", reversal.JournalDocNo);
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, InvDocKind.StockTransfer)!.Status);
        // Both movement pairs net to zero quantity and cost, and the
        // compensating transfer recorded its own operation receipt.
        Assert.Equal(0m, Scalar(db,
            $"SELECT COALESCE(SUM(qty_in - qty_out), 0) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN');"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN');"));
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM stock_posting_operations WHERE operation_key = 'INV:StockTransfer:{reversalId}' AND document_no = '{reversal.JournalDocNo}';"));
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_kind = 'StockTransfer' AND original_doc_id = {doc.DocId} AND reversal_doc_kind = 'StockTransfer' AND reversal_doc_id = {reversalId} AND status = 'Completed' AND reason = 'Wrong destination' AND actor = '{Actor}';"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_id IN ('{doc.DocId}', '{reversalId}');"));

        var again = Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.StockTransfer, "Again", Actor));
        Assert.Equal(ErrorCodes.StockDocumentNotReversible, again.Code);
        var reverseReversal = Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            reversalId, InvDocKind.StockTransfer, "Undo the undo", Actor));
        Assert.Equal(ErrorCodes.StockDocumentReversalBlocked, reverseReversal.Code);
        Assert.Equal(1000m, WarehouseQty(db, 1));
    }

    [Fact]
    public async Task StockTransferReversal_WhenDestinationConsumed_BlocksAndRollsBack()
    {
        using var db = await SeededAsync();
        AddSecondWarehouse(db);
        var doc = BuildDoc(InvDocKind.StockTransfer, null, "", qty: 3m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        doc.TargetWarehouseId = 2;
        doc.TargetWarehouseName = "Second";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);
        // Consume 2 of the 3 at the destination (downstream use).
        var consume = BuildDoc(InvDocKind.StockOut, null, "", qty: 2m, price: 0m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        consume.WarehouseId = 2;
        consume.Lines[0].WarehouseId = 2;
        InvRepo.SaveDraft(consume);
        InvRepo.Post(consume.DocId, consume.Kind, Actor);
        Assert.Equal(1m, WarehouseQty(db, 2));

        Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.StockTransfer, "Wrong destination", Actor));

        Assert.Equal(997m, WarehouseQty(db, 1));
        Assert.Equal(1m, WarehouseQty(db, 2));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {doc.DocId};"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM purchase_documents WHERE original_doc_id = {doc.DocId};"));
    }

    [Fact]
    public async Task InventoryCountReversal_SurplusAndShortage_NetQuantityAndValue()
    {
        using var db = await SeededAsync();

        // Surplus: counted 1003 against book 1000 (+3 at the balance
        // rate 40 = +120), then reversed back to the book position.
        var surplus = BuildDoc(InvDocKind.InventoryCount, null, "", qty: 1003m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(surplus);
        InvRepo.Post(surplus.DocId, surplus.Kind, Actor);
        Assert.Equal(1003m, StockQty(db));
        Assert.Equal(40120m, StockValue(db));

        var denied = Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            surplus.DocId, InvDocKind.InventoryCount, "Counted the wrong shelf", Actor, _ => false));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);

        var surplusReversalId = InvRepo.ReversePostedInvoice(
            surplus.DocId, InvDocKind.InventoryCount, "Counted the wrong shelf", Actor, _ => true);
        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(40000m, StockValue(db));
        var surplusReversal = InvRepo.Load(surplusReversalId, InvDocKind.InventoryCount);
        Assert.NotNull(surplusReversal);
        Assert.Equal(InvDocStatus.Posted, surplusReversal!.Status);
        Assert.Equal(surplus.DocId, surplusReversal.OriginalDocId);
        Assert.StartsWith("CNT-", surplusReversal.JournalDocNo);
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM stock_posting_operations WHERE operation_key = 'INV:InventoryCount:{surplusReversalId}' AND document_no = '{surplusReversal.JournalDocNo}';"));
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_kind = 'InventoryCount' AND original_doc_id = {surplus.DocId} AND reversal_doc_id = {surplusReversalId} AND status = 'Completed' AND reason = 'Counted the wrong shelf';"));
        var again = Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            surplus.DocId, InvDocKind.InventoryCount, "Again", Actor));
        Assert.Equal(ErrorCodes.StockDocumentNotReversible, again.Code);
        var reverseReversal = Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            surplusReversalId, InvDocKind.InventoryCount, "Undo the undo", Actor));
        Assert.Equal(ErrorCodes.StockDocumentReversalBlocked, reverseReversal.Code);

        // Shortage: counted 997 against book 1000 (-3), reversed by
        // receiving the exact delta back at its exact cost.
        var shortage = BuildDoc(InvDocKind.InventoryCount, null, "", qty: 997m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(shortage);
        InvRepo.Post(shortage.DocId, shortage.Kind, Actor);
        Assert.Equal(997m, StockQty(db));
        Assert.Equal(39880m, StockValue(db));

        InvRepo.ReverseStockDocument(
            shortage.DocId, InvDocKind.InventoryCount, "Missed a pallet", Actor);
        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(40000m, StockValue(db));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type = 'COUNT_CLOSE';"));
    }

    [Fact]
    public async Task InventoryCountReversal_WhenSurplusConsumed_BlocksAndRollsBack()
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(InvDocKind.InventoryCount, null, "", qty: 1003m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);
        var consume = BuildDoc(InvDocKind.StockOut, null, "", qty: 1002m, price: 0m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(consume);
        InvRepo.Post(consume.DocId, consume.Kind, Actor);
        Assert.Equal(1m, StockQty(db));

        Assert.Throws<AppError>(() => InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.InventoryCount, "Counted the wrong shelf", Actor));

        Assert.Equal(1m, StockQty(db));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {doc.DocId};"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM purchase_documents WHERE original_doc_id = {doc.DocId};"));
    }

    [Fact]
    public async Task InventoryCountReversal_ZeroDelta_RecordsLinkedReversalWithoutMovements()
    {
        using var db = await SeededAsync();
        var doc = BuildDoc(InvDocKind.InventoryCount, null, "", qty: 1000m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);
        Assert.Equal(1000m, StockQty(db));

        var reversalId = InvRepo.ReverseStockDocument(
            doc.DocId, InvDocKind.InventoryCount, "Count sheet duplicated", Actor);

        Assert.Equal(1000m, StockQty(db));
        Assert.Equal(40000m, StockValue(db));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type = 'COUNT_CLOSE';"));
        Assert.Equal(InvDocStatus.Posted,
            InvRepo.Load(reversalId, InvDocKind.InventoryCount)!.Status);
    }

    [Fact]
    public void PostingPolicy_MatrixIsAsDesigned()
    {
        Assert.True(InvPostingPolicy.For(InvDocKind.SalesInvoice).PartyLedger);
        Assert.True(InvPostingPolicy.For(InvDocKind.PosSale).Settlement);
        Assert.False(InvPostingPolicy.For(InvDocKind.SalesReturn).Settlement);
        Assert.False(InvPostingPolicy.For(InvDocKind.Quotation).Gl);
        Assert.False(InvPostingPolicy.For(InvDocKind.Quotation).PartyLedger);
        Assert.False(InvPostingPolicy.For(InvDocKind.Quotation).Stock);
        Assert.False(InvPostingPolicy.For(InvDocKind.StockIn).PartyLedger);
        Assert.True(InvPostingPolicy.For(InvDocKind.StockIn).Stock);
        // Owner rule 2026-11-24: stock entry/exit post to inventory
        // ONLY — no journal voucher.
        Assert.False(InvPostingPolicy.For(InvDocKind.StockIn).Gl);
        Assert.False(InvPostingPolicy.For(InvDocKind.StockOut).Gl);
        Assert.True(InvPostingPolicy.For(InvDocKind.StockOut).Stock);
        Assert.False(InvPostingPolicy.For(InvDocKind.StockOut).PartyLedger);
        // Opening goods (Man 2026-12-26): stock ONLY at cost, no
        // journal voucher — the inventory balance already sits in
        // the opening journal among every account balance.
        Assert.False(InvPostingPolicy.For(InvDocKind.OpeningStock).Gl);
        Assert.True(InvPostingPolicy.For(InvDocKind.OpeningStock).Stock);
        Assert.False(InvPostingPolicy.For(InvDocKind.OpeningStock).PartyLedger);
        // Step 9: TRN/CNT are routed to their dedicated engines — no
        // generic effects, and no longer blocked.
        Assert.False(InvPostingPolicy.For(InvDocKind.StockTransfer).Blocked);
        Assert.False(InvPostingPolicy.For(InvDocKind.InventoryCount).Blocked);
        Assert.False(InvPostingPolicy.For(InvDocKind.StockTransfer).Gl);
        Assert.False(InvPostingPolicy.For(InvDocKind.StockTransfer).PartyLedger);
        Assert.False(InvPostingPolicy.For(InvDocKind.InventoryCount).Gl);
        Assert.False(InvPostingPolicy.For(InvDocKind.InventoryCount).PartyLedger);
    }

    // ------------------------------------------------------------ B3 (G16/G17/G18/G4/G23)

    private static InvDoc BuildReturn(InvDoc original, Party party, decimal qty, decimal refund, InvPaymentMethod method)
        => new()
        {
            Kind = InvDocKind.SalesReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
            DocDate = new DateTime(2026, 3, 12),
            PartyId = party.LedgerId,
            PartyCode = party.Code,
            PartyName = party.NameEn,
            WarehouseId = 1,
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            PaidAmount = refund,
            PaymentMethod = refund > 0m ? method : InvPaymentMethod.Credit,
            OriginalDocId = original.DocId,
            OriginalDocKind = InvDocKind.SalesInvoice,
            OriginalDocNo = original.DocNo,
            Notes = "Customer return",
            Lines =
            {
                new InvLine
                {
                    LineNo = 1,
                    ItemId = original.Lines[0].ItemId,
                    ItemCode = original.Lines[0].ItemCode,
                    Description = original.Lines[0].Description,
                    Unit = original.Lines[0].Unit,
                    Qty = qty,
                    UnitPrice = original.Lines[0].UnitPrice,
                    DiscountPct = original.Lines[0].DiscountPct,
                    TaxCode = original.Lines[0].TaxCode,
                    TaxRate = original.Lines[0].TaxRate,
                    TaxCalculationMode = original.Lines[0].TaxCalculationMode,
                    WarehouseId = original.Lines[0].WarehouseId
                }
            }
        };

    [Fact]
    public async Task PartialReturn_AutoAllocatesCreditNote_AndReducesOriginalOpenAmount()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-B3-1", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        Assert.Equal(150m, Scalar(db, $"SELECT grand_total - paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));

        var creditNote = BuildReturn(original, party, qty: 2m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);

        // G16: the origin's open amount fell by the return's total (60),
        // settled by an allocation whose source is the credit note's
        // own party-ledger entry (G17's model).
        Assert.Equal(60m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        Assert.Equal(90m, Scalar(db, $"SELECT grand_total - paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        var creditLedgerId = Scalar(db,
            $"SELECT ledger_id FROM party_ledger WHERE doc_kind = 'SRT' AND doc_id = {creditNote.DocId} AND credit > 0;");
        Assert.Equal(60m, Scalar(db,
            $"SELECT amount FROM payment_allocations WHERE payment_ledger_id = {creditLedgerId} AND doc_table = 'SALES' AND doc_id = {original.DocId};"));

        // Party-ledger position agrees with the document position: 90 owed.
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        Assert.Equal(90m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", party.Code)).Balance);
    }

    [Fact]
    public async Task CreditNote_IsAllocatable_ToASecondInvoice()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-B3-2", 100000m);

        // Invoice 1 fully paid at posting (open 0), so the return's
        // credit cannot auto-allocate to it and stays fully available.
        var first = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 20m, taxRate: 0m, discount: 0m, extra: 0m, paid: 100m,
            method: InvPaymentMethod.Cash);
        first.PartyAccountName = "131 - Cash";
        InvRepo.SaveDraft(first);
        InvRepo.Post(first.DocId, first.Kind, Actor);

        var creditNote = BuildReturn(first, party, qty: 2m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);

        var second = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 4m, price: 20m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(second);
        InvRepo.Post(second.DocId, second.Kind, Actor);

        var reconciliation = new ReconciliationRepository("SQLite", db.ConnectionString);
        var payments = await reconciliation.GetPaymentsAsync(CompanyCode, "C");
        var creditRow = Assert.Single(payments, row => row.DocKind == "SRT");
        Assert.Equal(40m, creditRow.Amount);
        Assert.Equal(40m, creditRow.Available);

        await reconciliation.AllocateAsync(CompanyCode, "C", creditRow.LedgerId,
            "SALES", second.DocId, 40m, Actor);
        Assert.Equal(40m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {second.DocId};"));

        // The credit is exhausted: nothing remains to allocate.
        var after = await reconciliation.GetPaymentsAsync(CompanyCode, "C");
        Assert.DoesNotContain(after, row => row.DocKind == "SRT");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reconciliation.AllocateAsync(CompanyCode, "C", creditRow.LedgerId,
                "SALES", second.DocId, 1m, Actor));
    }

    [Fact]
    public async Task RefundReturn_PostsCashLeg_AndLedgerMirror()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-B3-3", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 40m, taxRate: 0m, discount: 0m, extra: 0m, paid: 120m,
            method: InvPaymentMethod.Cash);
        original.PartyAccountName = "131 - Cash";
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);

        // Return total 80, of which 30 is handed back in cash.
        var creditNote = BuildReturn(original, party, qty: 2m, refund: 30m, InvPaymentMethod.Cash);
        creditNote.PartyAccountName = "131 - Cash";
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);

        // GL: returns debit 80; cash credited for the refund, receivable
        // credited only for the remaining net credit (50).
        var entry = SingleEntry(db, "SRT", creditNote.DocId);
        Assert.Equal(80m, entry.Lines.Where(l => l.Code == "302").Sum(l => l.Debit));
        Assert.Equal(30m, entry.Lines.Where(l => l.Code == "131").Sum(l => l.Credit));
        Assert.Equal(50m, entry.Lines.Where(l => l.Code == "1201").Sum(l => l.Credit));
        Assert.Equal(entry.Lines.Sum(l => l.Debit), entry.Lines.Sum(l => l.Credit));

        // Party ledger: full credit 80 mirrored by a refund debit 30.
        Assert.Equal(80m, Scalar(db,
            $"SELECT COALESCE(SUM(credit), 0) FROM party_ledger WHERE doc_kind = 'SRT' AND doc_id = {creditNote.DocId};"));
        Assert.Equal(30m, Scalar(db,
            $"SELECT COALESCE(SUM(debit), 0) FROM party_ledger WHERE doc_kind = 'SRT' AND doc_id = {creditNote.DocId};"));

        // The net credit (50) settled the origin: 120 + 50 paid, 30
        // open, and the party balance agrees (200 − 120 − 50 = 30).
        Assert.Equal(170m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        Assert.Equal(30m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", party.Code)).Balance);
    }

    [Fact]
    public async Task RefundReturn_AboveAmountActuallyPaid_IsRefusedWithSal7010()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-B3-4", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 2m, price: 50m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);

        // The customer paid nothing toward this invoice: any cash
        // refund is refused with SAL-7010 and the return stays a draft
        // with no ledger effects.
        var creditNote = BuildReturn(original, party, qty: 1m, refund: 10m, InvPaymentMethod.Cash);
        InvRepo.SaveDraft(creditNote);
        var error = Assert.Throws<AppError>(() => InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor));
        Assert.Equal(ErrorCodes.AllocationExceedsOpenAmount, error.Code);
        Assert.Equal("SAL-7010", error.Code);
        Assert.Equal(InvDocStatus.Draft, InvRepo.Load(creditNote.DocId, InvDocKind.SalesReturn)!.Status);
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {creditNote.DocId};"));
        Assert.Equal(0m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
    }

    // ------------------------------------------------------------ SRT reversal
    // docs/REVERSAL_MATRIX.md: a posted invoice-sourced sales return
    // reverses into a re-invoice; credit-note allocations transfer to
    // it, targets reopen, cumulative-return accounting is restored.

    [Fact]
    public async Task SalesReturnReversal_Reinvoices_TransfersAllocation_RestoresReturnable()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-SRT-REV-1", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);

        var creditNote = BuildReturn(original, party, qty: 2m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);
        Assert.Equal(997m, StockQty(db));
        Assert.Equal(60m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        var creditLedgerId = Scalar(db,
            $"SELECT ledger_id FROM party_ledger WHERE doc_kind = 'SRT' AND doc_id = {creditNote.DocId} AND credit > 0;");

        var reversalId = InvRepo.ReversePostedInvoice(
            creditNote.DocId, InvDocKind.SalesReturn, "Return was entered in error", Actor);

        // Re-invoice posted for the return total, settled by the
        // transferred credit-note allocation; the origin reopened.
        var reinvoice = InvRepo.Load(reversalId, InvDocKind.SalesInvoice);
        Assert.NotNull(reinvoice);
        Assert.Equal(InvDocStatus.Posted, reinvoice!.Status);
        Assert.Equal(60m, reinvoice.StoredGrandTotal);
        Assert.Equal(60m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {reversalId};"));
        Assert.Equal(0m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        Assert.Equal(60m, Scalar(db,
            $"SELECT amount FROM payment_allocations WHERE payment_ledger_id = {creditLedgerId} AND doc_table = 'SALES' AND doc_id = {reversalId};"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM payment_allocations WHERE payment_ledger_id = {creditLedgerId} AND doc_id = {original.DocId};"));

        // Stock, party balance and GL are back to the pre-return state;
        // the SRT stays Posted (report netting) with a Completed
        // reversal record as its marker.
        Assert.Equal(995m, StockQty(db));
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        Assert.Equal(150m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", party.Code)).Balance);
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(creditNote.DocId, InvDocKind.SalesReturn)!.Status);
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_kind = 'SalesReturn' AND original_doc_id = {creditNote.DocId} AND reversal_doc_kind = 'SalesInvoice' AND reversal_doc_id = {reversalId} AND status = 'Completed';"));
        decimal GlNet(string code) => Scalar(db, $"""
            SELECT COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0)
            FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.status = 1 AND a.account_code = '{code}';
            """);
        Assert.Equal(150m, GlNet("1201"));
        Assert.Equal(-150m, GlNet("301") + GlNet("302"));

        // The reversed credit note is no longer an allocation source,
        // a second reversal is refused, and the goods can be returned
        // again (cumulative accounting excludes the reversed SRT).
        var reconciliation = new ReconciliationRepository("SQLite", db.ConnectionString);
        var payments = await reconciliation.GetPaymentsAsync(CompanyCode, "C");
        Assert.DoesNotContain(payments, row => row.DocKind == "SRT");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reconciliation.AllocateAsync(CompanyCode, "C", (long)creditLedgerId,
                "SALES", original.DocId, 1m, Actor));
        Assert.Throws<InvalidOperationException>(() =>
            InvRepo.ReversePostedInvoice(creditNote.DocId, InvDocKind.SalesReturn, "again", Actor));
        Assert.Equal(0m, InvRepo.GetAlreadyReturnedQuantities(
            original.DocId, InvDocKind.SalesInvoice).GetValueOrDefault(1));

        var secondReturn = BuildReturn(original, party, qty: 2m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(secondReturn);
        InvRepo.Post(secondReturn.DocId, InvDocKind.SalesReturn, Actor);
        Assert.Equal(997m, StockQty(db));
        Assert.Equal(60m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
    }

    [Fact]
    public async Task SalesReturnReversal_WithCashRefund_NetsCashAndReopensOrigin()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-SRT-REV-2", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 40m, taxRate: 0m, discount: 0m, extra: 0m, paid: 120m,
            method: InvPaymentMethod.Cash);
        original.PartyAccountName = "131 - Cash";
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);

        var creditNote = BuildReturn(original, party, qty: 2m, refund: 30m, InvPaymentMethod.Cash);
        creditNote.PartyAccountName = "131 - Cash";
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);
        Assert.Equal(170m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));

        var reversalId = InvRepo.ReversePostedInvoice(
            creditNote.DocId, InvDocKind.SalesReturn, "Customer kept the goods", Actor);

        // Re-invoice 80 = refund 30 collected back + 50 transferred
        // credit allocation; origin back to 120 paid / 80 open.
        Assert.Equal(80m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {reversalId};"));
        Assert.Equal(120m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        // The SRT's own paid_amount (the refund) is history, not zeroed.
        Assert.Equal(30m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {creditNote.DocId};"));
        Assert.Equal(995m, StockQty(db));
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        Assert.Equal(80m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", party.Code)).Balance);
        decimal GlNet(string code) => Scalar(db, $"""
            SELECT COALESCE(SUM(l.debit),0) - COALESCE(SUM(l.credit),0)
            FROM journal_entry_lines l
            JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE e.status = 1 AND a.account_code = '{code}';
            """);
        Assert.Equal(120m, GlNet("131"));  // collected, refunded, collected back
        Assert.Equal(80m, GlNet("1201"));  // receivable back to the open amount
        Assert.Equal(-200m, GlNet("301") + GlNet("302"));
    }

    [Fact]
    public async Task SalesReturnReversal_UnallocatedCreditRemainder_SettlesReinvoices()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-SRT-REV-5", 100000m);
        // Origin fully paid at posting: the return's credit cannot
        // auto-allocate and stays fully unallocated.
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 2m, price: 50m, taxRate: 0m, discount: 0m, extra: 0m, paid: 100m,
            method: InvPaymentMethod.Cash);
        original.PartyAccountName = "131 - Cash";
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        var creditNote = BuildReturn(original, party, qty: 1m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);
        var reconciliation = new ReconciliationRepository("SQLite", db.ConnectionString);
        var creditRow = Assert.Single(
            await reconciliation.GetPaymentsAsync(CompanyCode, "C"), row => row.DocKind == "SRT");
        Assert.Equal(50m, creditRow.Available);

        var reversalId = InvRepo.ReversePostedInvoice(
            creditNote.DocId, InvDocKind.SalesReturn, "Return was entered in error", Actor);

        // The remainder settles the re-invoice: aggregate open amount
        // is back to zero and the credit is consumed exactly once.
        Assert.Equal(50m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {reversalId};"));
        Assert.Equal(50m, Scalar(db,
            $"SELECT amount FROM payment_allocations WHERE payment_ledger_id = {creditRow.LedgerId} AND doc_table = 'SALES' AND doc_id = {reversalId};"));
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        Assert.Equal(0m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", party.Code)).Balance);
        Assert.DoesNotContain(
            await reconciliation.GetPaymentsAsync(CompanyCode, "C"), row => row.DocKind == "SRT");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reconciliation.AllocateAsync(CompanyCode, "C", creditRow.LedgerId,
                "SALES", original.DocId, 1m, Actor));
    }

    [Fact]
    public async Task SalesReturnReversal_GuardsRefuseBeforeReservation()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-SRT-REV-3", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);

        // Damaged-condition return: goods never re-entered sellable
        // stock, so a re-issue reversal is refused.
        var damaged = BuildW6Return(original, 2m, "Damaged", "DAMAGEDTRANSIT");
        InvRepo.SaveDraft(damaged);
        InvRepo.RestoreSalesReturnLineNumbers(damaged.DocId, new[] { 1 });
        SrtRepo.RecordInspection(damaged.DocId, new Dictionary<int, string> { [1] = "Damaged" }, Actor);
        InvRepo.Post(damaged.DocId, InvDocKind.SalesReturn, Actor);
        var damagedError = Assert.Throws<InvalidOperationException>(() =>
            InvRepo.ReversePostedInvoice(damaged.DocId, InvDocKind.SalesReturn, "undo", Actor));
        Assert.Contains("Damaged", damagedError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {damaged.DocId};"));

        // Batch/serial-tracked item: refused while tracked, and
        // the refusal leaves no reservation, so reversing succeeds
        // once the guard no longer applies.
        var creditNote = BuildReturn(original, party, qty: 1m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE items SET has_serial = 1 WHERE item_id = 42;";
            cmd.ExecuteNonQuery();
        }
        var trackedError = Assert.Throws<InvalidOperationException>(() =>
            InvRepo.ReversePostedInvoice(creditNote.DocId, InvDocKind.SalesReturn, "undo", Actor));
        Assert.Contains("tracked", trackedError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {creditNote.DocId};"));
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "UPDATE items SET has_serial = 0 WHERE item_id = 42;";
            cmd.ExecuteNonQuery();
        }
        var reversalId = InvRepo.ReversePostedInvoice(
            creditNote.DocId, InvDocKind.SalesReturn, "undo", Actor);
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(reversalId, InvDocKind.SalesInvoice)!.Status);

        // A return generated by reversing an invoice cannot itself be
        // reversed (its origin was unsettled, not credit-allocated).
        var generatedReturnId = InvRepo.ReversePostedInvoice(
            reversalId, InvDocKind.SalesInvoice, "undo the re-invoice", Actor);
        var generatedError = Assert.Throws<InvalidOperationException>(() =>
            InvRepo.ReversePostedInvoice(generatedReturnId, InvDocKind.SalesReturn, "undo again", Actor));
        Assert.Contains("generated by reversing", generatedError.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_kind = 'SalesReturn' AND original_doc_id = {generatedReturnId};"));
    }

    [Fact]
    public async Task SalesReturnReversal_PostFailure_LeavesFailedReservationAndUntouchedSettlement()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-SRT-REV-4", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        var creditNote = BuildReturn(original, party, qty: 2m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);
        Assert.Equal(997m, StockQty(db));

        // The returned goods are gone: the re-invoice cannot issue.
        var stockOut = BuildDoc(InvDocKind.StockOut, null, string.Empty,
            qty: 997m, price: 0m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(stockOut);
        InvRepo.Post(stockOut.DocId, InvDocKind.StockOut, Actor);
        Assert.Equal(0m, StockQty(db));

        Assert.Throws<InvalidOperationException>(() =>
            InvRepo.ReversePostedInvoice(creditNote.DocId, InvDocKind.SalesReturn, "undo", Actor));

        // Multi-transaction failure state (REVERSAL_MATRIX atomicity):
        // reservation Failed with the draft linked, settlement and
        // balances untouched, no posted re-invoice. The Failed
        // reservation is RESUMABLE (crash-window recovery): once the
        // cause is fixed the same draft posts and finalizes, instead
        // of locking the document for manual reconciliation forever.
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_kind = 'SalesReturn' AND original_doc_id = {creditNote.DocId} AND status = 'Failed' AND reversal_doc_id IS NOT NULL;"));
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(creditNote.DocId, InvDocKind.SalesReturn)!.Status);
        Assert.Equal(60m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM sales_documents WHERE doc_kind = 'SAL' AND status = 'Posted' AND original_doc_id = {creditNote.DocId};"));
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        Assert.Equal(90m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", party.Code)).Balance);
        var failedDraftId = (long)Scalar(db,
            $"SELECT reversal_doc_id FROM document_reversals WHERE original_doc_id = {creditNote.DocId};");

        var restock = BuildDoc(InvDocKind.StockIn, null, string.Empty,
            qty: 997m, price: 0m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(restock);
        InvRepo.Post(restock.DocId, InvDocKind.StockIn, Actor);

        var reversalId = InvRepo.ReversePostedInvoice(
            creditNote.DocId, InvDocKind.SalesReturn, "retry after restock", Actor);
        Assert.Equal(failedDraftId, reversalId);
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(reversalId, InvDocKind.SalesInvoice)!.Status);
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {creditNote.DocId} AND status = 'Completed' AND reversal_doc_id = {reversalId};"));
        Assert.Equal(60m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {reversalId};"));
        Assert.Equal(0m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        Assert.Equal(150m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", party.Code)).Balance);
    }

    [Fact]
    public async Task SalesReturnReversal_CrashAfterPostBeforeFinalize_ResumeFinalizesOnly()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-SRT-REV-6", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        var creditNote = BuildReturn(original, party, qty: 2m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);

        // Simulate crash window (3): reversal document Posted,
        // reservation still Pending, finalize never ran.
        var reinvoice = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 2m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        reinvoice.OriginalDocId = creditNote.DocId;
        reinvoice.OriginalDocKind = InvDocKind.SalesReturn;
        reinvoice.OriginalDocNo = creditNote.DocNo;
        reinvoice.Notes = $"Automatic reversal of {creditNote.DocNo} (ID {creditNote.DocId}). Reason: crash";
        InvRepo.SaveDraft(reinvoice);
        InvRepo.Post(reinvoice.DocId, InvDocKind.SalesInvoice, Actor);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO document_reversals
                    (reversal_id, company_id, original_doc_kind, original_doc_id,
                     reversal_doc_kind, reversal_doc_id, reason, actor, created_at, status)
                VALUES ('crash3', '{CompanyCode}', 'SalesReturn', {creditNote.DocId},
                        'SalesInvoice', {reinvoice.DocId}, 'crash', '{Actor}', '2026-12-17T00:00:00Z', 'Pending');
                """;
            cmd.ExecuteNonQuery();
        }
        Assert.Equal(60m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));

        var reversalId = InvRepo.ReversePostedInvoice(
            creditNote.DocId, InvDocKind.SalesReturn, "resume finalize", Actor);

        // Same document finalized (not re-posted): allocation moved,
        // origin reopened, reservation Completed exactly once.
        Assert.Equal(reinvoice.DocId, reversalId);
        Assert.Equal(60m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {reversalId};"));
        Assert.Equal(0m, Scalar(db, $"SELECT paid_amount FROM sales_documents WHERE doc_id = {original.DocId};"));
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {creditNote.DocId} AND status = 'Completed';"));
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        Assert.Equal(150m, (await repo.GetPartyBalanceAsync(CompanyCode, "C", party.Code)).Balance);
    }

    [Fact]
    public async Task SalesReturnReversal_OrphanDraftBeforeLink_IsAdoptedNotDuplicated()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-SRT-REV-7", 100000m);
        var original = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 5m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(original);
        InvRepo.Post(original.DocId, original.Kind, Actor);
        var creditNote = BuildReturn(original, party, qty: 2m, refund: 0m, InvPaymentMethod.Credit);
        InvRepo.SaveDraft(creditNote);
        InvRepo.Post(creditNote.DocId, InvDocKind.SalesReturn, Actor);

        // Crash between SaveDraft and linking: generated Draft exists,
        // reservation still Pending with reversal_doc_id NULL.
        var orphan = BuildDoc(InvDocKind.SalesInvoice, party.LedgerId, party.Code,
            qty: 2m, price: 30m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        orphan.OriginalDocId = creditNote.DocId;
        orphan.OriginalDocKind = InvDocKind.SalesReturn;
        orphan.OriginalDocNo = creditNote.DocNo;
        orphan.Notes = $"Automatic reversal of {creditNote.DocNo} (ID {creditNote.DocId}). Reason: crash";
        InvRepo.SaveDraft(orphan);
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                INSERT INTO document_reversals
                    (reversal_id, company_id, original_doc_kind, original_doc_id,
                     reversal_doc_kind, reversal_doc_id, reason, actor, created_at, status)
                VALUES ('crash2', '{CompanyCode}', 'SalesReturn', {creditNote.DocId},
                        'SalesInvoice', NULL, 'crash', '{Actor}', '2026-12-17T00:00:00Z', 'Pending');
                """;
            cmd.ExecuteNonQuery();
        }

        var reversalId = InvRepo.ReversePostedInvoice(
            creditNote.DocId, InvDocKind.SalesReturn, "resume orphan", Actor);
        Assert.Equal(orphan.DocId, reversalId);
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(reversalId, InvDocKind.SalesInvoice)!.Status);
        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM sales_documents WHERE doc_kind = 'SAL' AND original_doc_id = {creditNote.DocId};"));
    }

    [Fact]
    public async Task Quotation_ValidTill_RoundTripsThroughInvRepo()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-B3-5", 100000m);
        var quote = BuildDoc(InvDocKind.Quotation, party.LedgerId, party.Code,
            qty: 1m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        quote.ValidTill = new DateTime(2026, 12, 31);
        InvRepo.SaveDraft(quote);

        var loaded = InvRepo.Load(quote.DocId, InvDocKind.Quotation);
        Assert.NotNull(loaded);
        Assert.Equal(new DateTime(2026, 12, 31), loaded!.ValidTill);

        loaded.ValidTill = new DateTime(2027, 1, 15);
        InvRepo.SaveDraft(loaded);
        Assert.Equal(new DateTime(2027, 1, 15),
            InvRepo.Load(quote.DocId, InvDocKind.Quotation)!.ValidTill);

        var cleared = InvRepo.Load(quote.DocId, InvDocKind.Quotation)!;
        cleared.ValidTill = null;
        InvRepo.SaveDraft(cleared);
        Assert.Null(InvRepo.Load(quote.DocId, InvDocKind.Quotation)!.ValidTill);
    }

    [Fact]
    public async Task JournalDraft_WithPartyLink_WritesLinkInsideTheDraftTransaction()
    {
        using var db = await SeededAsync();
        var party = await SavePartyAsync(db, "C", "CUST-B3-6", 100000m);
        var store = new JournalRepository("SQLite", db.ConnectionString);
        Guid AccountId(string code)
        {
            using var connection = new SqliteConnection(db.ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "SELECT account_id FROM chart_of_accounts WHERE company_id = $company AND account_code = $code;";
            cmd.Parameters.AddWithValue("$company", db.CompanyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", code);
            var value = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            Assert.False(string.IsNullOrWhiteSpace(value), $"Account {code} missing from the fixture chart.");
            return Guid.Parse(value!);
        }

        var linked = new ShouTech.Domain.Entities.JournalEntry(new DateOnly(2026, 3, 10), "Receipt with party link", null, "SAR", 1m, "RCV-B3-1");
        linked.AddLine(AccountId("131"), 100m, 0m);
        linked.AddLine(AccountId("301"), 0m, 100m);
        var link = new VoucherPartyLinkRequest(
            CompanyCode, "C", party.LedgerId, party.Code, "RCV", "RCV-B3-1", 100m, "SAR");
        await store.SaveDraftAsync(db.CompanyId, linked, Actor, default, link);

        Assert.Equal(1m, Scalar(db,
            $"SELECT COUNT(*) FROM voucher_party_links WHERE journal_entry_id = '{linked.Id:D}';"));
        Assert.Equal(100m, Scalar(db,
            $"SELECT amount FROM voucher_party_links WHERE journal_entry_id = '{linked.Id:D}';"));

        var unlinked = new ShouTech.Domain.Entities.JournalEntry(new DateOnly(2026, 3, 10), "Plain draft", null, "SAR", 1m, "JV-B3-2");
        unlinked.AddLine(AccountId("131"), 50m, 0m);
        unlinked.AddLine(AccountId("301"), 0m, 50m);
        await store.SaveDraftAsync(db.CompanyId, unlinked, Actor);
        Assert.Equal(0m, Scalar(db,
            $"SELECT COUNT(*) FROM voucher_party_links WHERE journal_entry_id = '{unlinked.Id:D}';"));
    }

    // ------------------------------------------------------------ fixture

    // Step 9 (DS-02 / I-8): DocSearch opens the document it found.
    // Order-chain invoices are stored under the company GUID (the
    // order family's key) while InvRepo's native rows use the company
    // CODE; Load must find either key, or opening a converted invoice
    // from search read as "not found" and the window fell back to a
    // blank document.
    [Fact]
    public async Task Load_FindsGuidKeyedDocument_SoDocSearchOpensIt()
    {
        using var db = await SeededAsync();
        long docId;
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO sales_documents
                    (company_id, doc_kind, doc_no, doc_date, party_name, currency_code,
                     exchange_rate, tax_rate, subtotal, discount_amount, tax_amount,
                     grand_total, paid_amount, status, is_deleted)
                VALUES ($guid, 'SAL', 'SAL-CHAIN-1', '2026-11-02', 'Chain Party', 'SAR',
                        1, 0, 250, 0, 0, 250, 0, 'Posted', 0);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$guid", db.CompanyId.ToString("D"));
            docId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        var loaded = InvRepo.Load(docId, InvDocKind.SalesInvoice);
        Assert.NotNull(loaded);
        Assert.Equal(docId, loaded!.DocId);
        Assert.Equal("SAL-CHAIN-1", loaded.DocNo);
        // This fixture intentionally has no lines; verify the persisted
        // header amount rather than the line-derived display total.
        Assert.Equal(250m, loaded.StoredGrandTotal);
        Assert.Equal(InvDocStatus.Posted, loaded.Status);
    }

    private static InvDoc BuildDoc(InvDocKind kind, long? partyId, string partyCode,
        decimal qty, decimal price, decimal taxRate, decimal discount, decimal extra, decimal paid,
        InvPaymentMethod method = InvPaymentMethod.Credit)
        => new()
        {
            Kind = kind,
            DocNo = InvRepo.NextDocNo(kind),
            DocDate = new DateTime(2026, 3, 10),
            PartyId = partyId,
            PartyCode = partyCode,
            PartyName = "Posting Party",
            WarehouseId = 1,
            CurrencyCode = "SAR",
            LinesDiscountAmount = discount,
            LinesExtraAmount = extra,
            PaidAmount = paid,
            PaymentMethod = method,
            Lines = { new InvLine { LineNo = 1, ItemId = 42, ItemCode = "MAT-42", Qty = qty, UnitPrice = price, TaxCode = taxRate > 0m ? "IP5-VAT15" : string.Empty, TaxRate = taxRate, WarehouseId = 1 } }
        };

    private static async Task<Party> SavePartyAsync(
        TestDb db, string kind, string code, decimal creditLimit, string? glAccountCode = null)
    {
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        var party = new Party
        {
            Kind = kind,
            Code = code,
            NameEn = "Posting Party",
            CreditLimit = creditLimit,
            GlAccountCode = glAccountCode
        };
        await repo.SavePartyAsync(CompanyCode, party, Actor);
        Assert.True(party.LedgerId > 0);
        return party;
    }

    private sealed record EntryRow(System.Collections.Generic.List<(string Code, decimal Debit, decimal Credit)> Lines);

    private static EntryRow SingleEntry(TestDb db, string sourceType, long sourceId)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        string id;
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = """
                SELECT journal_entry_id FROM journal_entries
                WHERE source_doc_type = $type AND source_doc_id = $source AND status = 1 AND reversal_of_entry_id IS NULL;
                """;
            cmd.Parameters.AddWithValue("$type", sourceType);
            cmd.Parameters.AddWithValue("$source", sourceId.ToString(CultureInfo.InvariantCulture));
            id = Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture)!;
            Assert.False(string.IsNullOrWhiteSpace(id), $"No posted GL entry for {sourceType}/{sourceId}");
        }
        var lines = new System.Collections.Generic.List<(string, decimal, decimal)>();
        using var linesCmd = connection.CreateCommand();
        linesCmd.CommandText = """
            SELECT a.account_code, l.debit, l.credit FROM journal_entry_lines l
            JOIN chart_of_accounts a ON a.account_id = l.account_id
            WHERE l.journal_entry_id = $id;
            """;
        linesCmd.Parameters.AddWithValue("$id", id);
        using var lr = linesCmd.ExecuteReader();
        while (lr.Read()) lines.Add((lr.GetString(0), lr.GetDecimal(1), lr.GetDecimal(2)));
        return new EntryRow(lines);
    }

    private static decimal StoredGrand(TestDb db, string table, long docId)
        => Scalar(db, $"SELECT grand_total FROM {table} WHERE doc_id = {docId};");

    private static decimal LedgerSum(TestDb db, long partyId, string docKind, bool debit)
        => Scalar(db, $"SELECT COALESCE(SUM({(debit ? "debit" : "credit")}), 0) FROM party_ledger WHERE company_id = '{CompanyCode}' AND party_id = {partyId} AND doc_kind = '{docKind}';");

    private static decimal StockQty(TestDb db)
        => Scalar(db, "SELECT COALESCE(available_qty, 0) FROM item_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 1 AND item_id = 42;");

    private static string ScalarText(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToString(cmd.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
    }

    private static decimal Scalar(TestDb db, string sql)
    {
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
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
        var root = Path.Combine(Path.GetTempPath(), "invpost-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "invpost.db");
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
        AppState.SetCompany(CompanyCode, "InvPost Test Co", "InvPost Test Co");

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en) VALUES ($id, $code, 'InvPost Test Co', 'InvPost Test Co');";
            cmd.Parameters.AddWithValue("$id", companyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", CompanyCode);
            cmd.ExecuteNonQuery();

            using var taxSetup = connection.CreateCommand();
            taxSetup.CommandText = """
                INSERT INTO company_tax_settings(company_code, country_code, tax_enabled, tax_scheme)
                VALUES ('IP5', 'SA', 1, 'VAT');
                INSERT INTO company_tax_rules
                    (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                     rate, calculation_mode, is_recoverable, output_account_code, input_account_code,
                     effective_from, is_default, is_active)
                VALUES ('IP5', 'SA', 'IP5-VAT15', 'Standard VAT', 'VAT', 'Standard',
                        15, 'Exclusive', 1, '2205', '1205', '2026-01-01', 1, 1);
                """;
            taxSetup.ExecuteNonQuery();
        }

        var structure = new AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);
        if (DateTime.Today.Year != 2026)
            await structure.CreateFiscalYearAsync(companyId, DateTime.Today.Year, Actor);

        foreach (var (code, name) in new[]
        {
            ("131", "Cash"), ("132", "Bank"), ("1201", "Receivable"), ("1203", "Inventory"),
            ("1205", "Input VAT"), ("2201", "Payable"), ("2203", "GRNI"), ("2205", "Output VAT"), ("301", "Sales"), ("302", "Sales Returns"), ("401", "COGS"),
            ("402", "Purchases"), ("403", "Purchase Returns"),
            ("2104", "Retained Earnings")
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
            // stock_value is engine-maintained (qty x average); seed it
            // consistently or a zero-delta count (no movement, hence no
            // engine recompute) would appear to wipe the value.
            Exec($"INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, average_cost, last_cost, stock_value) VALUES ('{CompanyCode}', 1, 42, 1000, 40, 40, 40000);");
        }

        return new TestDb { Root = root, DbPath = dbPath, CompanyId = companyId };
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

/// <summary>Shared-critical C2: a linked return's line numbers are
/// the ORIGINAL invoice's line numbers. Saving must preserve them
/// (a return of original line 3 stays line 3), while ordinary
/// documents still renumber by position.</summary>
public sealed class LinkedReturnLineIdentityTests
{
    [Fact]
    public void RenumberLines_LinkedReturn_PreservesOriginalLineNumbers()
    {
        var doc = new InvDoc
        {
            Kind = InvDocKind.SalesReturn,
            OriginalDocId = 99,
            OriginalDocKind = InvDocKind.SalesInvoice,
            Lines = new List<InvLine>
            {
                new() { LineNo = 3, ItemCode = "A", Qty = 1m },
                new() { LineNo = 7, ItemCode = "B", Qty = 2m }
            }
        };
        doc.RenumberLines();
        Assert.Equal(3, doc.Lines[0].LineNo);
        Assert.Equal(7, doc.Lines[1].LineNo);

        // A newly added / duplicated row carries no identity: it
        // gets a fresh number past the preserved ones, so posting
        // validation refuses it as not-on-the-original instead of
        // silently re-pointing it at another original line.
        doc.Lines.Add(new InvLine { LineNo = 0, ItemCode = "C", Qty = 1m });
        doc.Lines.Add(new InvLine { LineNo = 3, ItemCode = "A", Qty = 1m });
        doc.RenumberLines();
        Assert.Equal(3, doc.Lines[0].LineNo);
        Assert.Equal(7, doc.Lines[1].LineNo);
        Assert.Equal(8, doc.Lines[2].LineNo);
        Assert.Equal(9, doc.Lines[3].LineNo);
    }

    [Fact]
    public void RenumberLines_OrdinaryDocument_RenumbersByPosition()
    {
        var doc = new InvDoc
        {
            Kind = InvDocKind.SalesInvoice,
            Lines = new List<InvLine>
            {
                new() { LineNo = 5, ItemCode = "A", Qty = 1m },
                new() { LineNo = 9, ItemCode = "B", Qty = 1m }
            }
        };
        doc.RenumberLines();
        Assert.Equal(1, doc.Lines[0].LineNo);
        Assert.Equal(2, doc.Lines[1].LineNo);
    }
}
