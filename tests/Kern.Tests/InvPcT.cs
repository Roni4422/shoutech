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
            method: InvPaymentMethod.Checks);
        doc.PartyAccountName = "132 - Banks";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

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
                    MaterialId = original.Lines[0].MaterialId,
                    MaterialCode = original.Lines[0].MaterialCode,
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
                    MaterialId = original.Lines[0].MaterialId,
                    MaterialCode = original.Lines[0].MaterialCode,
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
            new[] { new SrtRepo.RmaLine(1, original.Lines[0].MaterialId, original.Lines[0].MaterialCode,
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
        Assert.Equal(original.Lines[0].MaterialId, line.MaterialId);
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
                    MaterialId = original.Lines[0].MaterialId,
                    MaterialCode = original.Lines[0].MaterialCode,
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
            $"SELECT COUNT(*) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{damaged.DocNo}';"));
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
            LEFT JOIN cls_stock_balances b
              ON b.warehouse_id = w.warehouse_id AND b.company_id = '{CompanyCode}' AND b.material_id = 42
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

        SrtRepo.Approve(gated.DocId, Actor, _ => true);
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
                    LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item",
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
                    LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Description = "Item 42",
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
                    MaterialId = original.Lines[0].MaterialId,
                    MaterialCode = original.Lines[0].MaterialCode,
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
                    MaterialId = original.Lines[0].MaterialId,
                    MaterialCode = original.Lines[0].MaterialCode,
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
            $"SELECT COALESCE(SUM(cost_amount), 0) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{deliveryNo}' AND material_id = 42;"));
        Assert.Equal(0m, Scalar(db,
            $"SELECT COALESCE(SUM(cost_amount), 0) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{invoiceNo}' AND material_id = 42;"));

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
            $"SELECT COUNT(*) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{doc.DocNo}';");

        Assert.Throws<InvalidOperationException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));

        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, doc.Kind)!.Status);
        Assert.Equal(postedStock, StockQty(db));
        Assert.Equal(stockBefore - 2m, postedStock);
        Assert.Equal(journalCount, Scalar(db,
            $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'SAL' AND source_doc_id = '{doc.DocId}';"));
        Assert.Equal(ledgerCount, Scalar(db,
            $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
        Assert.Equal(movementCount, Scalar(db,
            $"SELECT COUNT(*) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{doc.DocNo}';"));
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
        Assert.Equal(900m, entry.Lines.Where(l => l.Code == "402").Sum(l => l.Debit));
        Assert.Equal(150m, entry.Lines.Where(l => l.Code == "1205").Sum(l => l.Debit));
        Assert.Equal(1050m, entry.Lines.Where(l => l.Code == "2201").Sum(l => l.Credit));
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
            qty: 5m, price: 100m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var loaded = InvRepo.Load(doc.DocId, InvDocKind.Quotation);
        Assert.Equal(InvDocStatus.Posted, loaded!.Status);
        Assert.Equal(string.Empty, loaded.JournalDocNo);
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'QUO' AND source_doc_id = '{doc.DocId}';"));
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM cls_stock_movements WHERE document_no = '{doc.DocNo}';"));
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
            qty: 5m, price: 10m, taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM party_ledger WHERE doc_id = {doc.DocId};"));
        Assert.Equal(stockBefore + 5m, StockQty(db));
    }

    // Step 9 (F-1 closure): TRN/CNT are no longer blocked with
    // ACC-5014 — they post through their dedicated engines.
    [Fact]
    public async Task MaterialHistoryMove_ReportsActualPhases_AndDoesNotReportCompletionWhenRolledBack()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE cls SET default_unit='EA' WHERE company_id='IP5' AND material_id=42;
                INSERT INTO cls (material_id, company_id, code, name, default_unit, is_stocked, avg_cost, is_deleted)
                VALUES (43, 'IP5', 'MAT-43', 'Merged Item', 'EA', 1, 0, 0);
                """;
            command.ExecuteNonQuery();
        }

        var updates = new List<StkPost.MaterialHistoryMoveProgress>();
        var progress = new InlineProgress<StkPost.MaterialHistoryMoveProgress>(updates.Add);
        var error = Assert.Throws<StkPost.MaterialHistoryMoveException>(
            () => StkPost.MoveMaterialHistory(42, 43, progress));

        Assert.Equal("INV-MRG-004", error.ErrorCode);
        Assert.Contains(updates, item => item.PhaseKey == "Inventory.MaterialMovePhase.Starting");
        Assert.Contains(updates, item => item.PhaseKey == "Inventory.MaterialMovePhase.Connected");
        Assert.Contains(updates, item => item.PhaseKey == "Inventory.MaterialMovePhase.Units");
        Assert.DoesNotContain(updates, item => item.PhaseKey == "Inventory.MaterialMovePhase.Scope");
        Assert.DoesNotContain(updates, item => item.PhaseKey == "Inventory.MaterialMovePhase.Sales");
        Assert.DoesNotContain(updates, item => item.PhaseKey == "Inventory.MaterialMovePhase.Related");
        Assert.DoesNotContain(updates, item => item.PhaseKey == "Inventory.MaterialMovePhase.Balances");
        Assert.DoesNotContain(updates, item => item.PhaseKey == "Inventory.MaterialMovePhase.Completed");
        Assert.All(updates, item => Assert.InRange(item.Percent, 0, 99));
        Assert.Equal(0m, Scalar(db,
            "SELECT COUNT(*) FROM cls_stock_balances WHERE company_id='IP5' AND material_id=43;"));
        Assert.Equal(0m, Scalar(db,
            "SELECT COUNT(*) FROM cls_stock_movements WHERE company_id='IP5' AND material_id=43;"));
    }

    [Fact]
    public async Task MaterialHistoryMove_RejectsDifferentUnitDefinitions_OnSqlite()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE cls
                SET default_unit='EA'
                WHERE company_id='IP5' AND material_id=42;
                INSERT INTO cls (
                    material_id, company_id, code, name, default_unit,
                    is_stocked, avg_cost, is_deleted)
                VALUES (43, 'IP5', 'MAT-43', 'Merged Item', 'BOX', 1, 0, 0);
                """;
            command.ExecuteNonQuery();
        }

        var error = Assert.Throws<StkPost.MaterialHistoryMoveException>(
            () => StkPost.MoveMaterialHistory(42, 43));

        Assert.Equal("INV-MRG-003", error.ErrorCode);
        Assert.Equal(0m, Scalar(db,
            "SELECT COUNT(*) FROM cls_stock_balances WHERE company_id='IP5' AND material_id=43;"));
        Assert.Equal(0m, Scalar(db,
            "SELECT COUNT(*) FROM cls_stock_movements WHERE company_id='IP5' AND material_id=43;"));
    }

    [Fact]
    public async Task MaterialHistoryMove_RejectsDifferentCostMethods_OnSqlite()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE cls
                SET cost_method='FIFO'
                WHERE company_id='IP5' AND material_id=42;
                INSERT INTO cls (
                    material_id, company_id, code, name, default_unit,
                    is_stocked, avg_cost, is_deleted)
                VALUES (43, 'IP5', 'MAT-43', 'Merged Item', '', 1, 0, 0);
                """;
            command.ExecuteNonQuery();
        }

        var error = Assert.Throws<StkPost.MaterialHistoryMoveException>(
            () => StkPost.MoveMaterialHistory(42, 43));

        Assert.Equal("INV-MRG-008", error.ErrorCode);
    }

    [Fact]
    public async Task MaterialHistoryMove_RejectsDifferentTrackingSettings_OnSqlite()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO cls (
                    material_id, company_id, code, name, default_unit,
                    has_batch, is_stocked, avg_cost, is_deleted)
                VALUES (43, 'IP5', 'MAT-43', 'Merged Item', '', 1, 1, 0, 0);
                """;
            command.ExecuteNonQuery();
        }

        var error = Assert.Throws<StkPost.MaterialHistoryMoveException>(
            () => StkPost.MoveMaterialHistory(42, 43));

        Assert.Equal("INV-MRG-009", error.ErrorCode);
    }

    [Fact]
    public async Task StockTransfer_PostsTwoSided_AndConservesValue()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name, warehouse_name_en, is_deleted) VALUES (2, '{CompanyCode}', 2, 'Second', 'Second', 0);";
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
        Assert.Equal(3m, Scalar(db, "SELECT COALESCE(available_qty, 0) FROM cls_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 2 AND material_id = 42;"));
        // Value is conserved: 1,000 @ 40 = 40,000 before and after.
        Assert.Equal(40000m, Scalar(db, "SELECT COALESCE(SUM(stock_value), 0) FROM cls_stock_balances WHERE company_id = '" + CompanyCode + "' AND material_id = 42;"));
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
            cmd.CommandText = $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name, warehouse_name_en, is_deleted) VALUES (2, '{CompanyCode}', 2, 'Second', 'Second', 0);";
            cmd.ExecuteNonQuery();
        }

        var doc = BuildDoc(InvDocKind.StockTransfer, null, "", qty: 3m, price: 10m,
            taxRate: 0m, discount: 0m, extra: 0m, paid: 0m);
        doc.TargetWarehouseId = 2;
        doc.TargetWarehouseName = "Second";
        InvRepo.SaveDraft(doc);
        InvRepo.Post(doc.DocId, doc.Kind, Actor);

        var sourceAfterPost = StockQty(db);
        var destinationAfterPost = Scalar(db, "SELECT COALESCE(available_qty, 0) FROM cls_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 2 AND material_id = 42;");
        var movementCountAfterPost = Scalar(db, $"SELECT COUNT(*) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN');");

        Assert.Throws<InvalidOperationException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));

        Assert.Equal(sourceAfterPost, StockQty(db));
        Assert.Equal(destinationAfterPost, Scalar(db, "SELECT COALESCE(available_qty, 0) FROM cls_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 2 AND material_id = 42;"));
        Assert.Equal(movementCountAfterPost, Scalar(db, $"SELECT COUNT(*) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN');"));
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
            cmd.CommandText = $"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name, warehouse_name_en, is_deleted) VALUES (2, '{CompanyCode}', 2, 'Second', 'Second', 0);";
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
        Assert.Equal(0m, Scalar(db, $"SELECT COUNT(*) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN');"));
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
        Assert.Equal(3m, Scalar(db, $"SELECT COALESCE(SUM(qty_in), 0) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND material_id = 42 AND movement_type = 'COUNT_CLOSE';"));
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
        var movementCountAfterPost = Scalar(db, $"SELECT COUNT(*) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type = 'COUNT_CLOSE';");

        Assert.Throws<InvalidOperationException>(() => InvRepo.Post(doc.DocId, doc.Kind, Actor));

        Assert.Equal(stockAfterPost, StockQty(db));
        Assert.Equal(movementCountAfterPost, Scalar(db, $"SELECT COUNT(*) FROM cls_stock_movements WHERE company_id = '{CompanyCode}' AND movement_type = 'COUNT_CLOSE';"));
        Assert.Equal(1m, movementCountAfterPost);
        Assert.Equal(InvDocStatus.Posted, InvRepo.Load(doc.DocId, InvDocKind.InventoryCount)!.Status);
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
        Assert.False(InvPostingPolicy.For(InvDocKind.OpeningStock).Gl);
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
                    MaterialId = original.Lines[0].MaterialId,
                    MaterialCode = original.Lines[0].MaterialCode,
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
            Lines = { new InvLine { LineNo = 1, MaterialId = 42, MaterialCode = "MAT-42", Qty = qty, UnitPrice = price, TaxCode = taxRate > 0m ? "IP5-VAT15" : string.Empty, TaxRate = taxRate, WarehouseId = 1 } }
        };

    private static async Task<Party> SavePartyAsync(TestDb db, string kind, string code, decimal creditLimit)
    {
        var repo = new MasterCardRepository("SQLite", db.ConnectionString);
        var party = new Party { Kind = kind, Code = code, NameEn = "Posting Party", CreditLimit = creditLimit };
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
        => Scalar(db, "SELECT COALESCE(available_qty, 0) FROM cls_stock_balances WHERE company_id = '" + CompanyCode + "' AND warehouse_id = 1 AND material_id = 42;");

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

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

[Fact]
    public async Task MaterialHistoryMove_ReassignsLinkedRowsAndPreservesPostedSnapshots()
    {
        using var db = await SeededAsync();
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();

        void Exec(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        string ReadText(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(command.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
        }

        Exec($"""
            UPDATE cls
            SET unit1='EA', unit1_factor=1, default_unit='EA',
                purchase_unit='EA', sales_unit='EA'
            WHERE company_id='{CompanyCode}' AND material_id=42;
            INSERT INTO cls
                (material_id, company_id, code, name, is_stocked, avg_cost, is_deleted,
                 unit1, unit1_factor, default_unit, purchase_unit, sales_unit, units_json)
            VALUES
                (43, '{CompanyCode}', 'MAT-43', 'Target material', 1, 0, 0,
                 'EA', 1, 'EA', 'EA', 'EA', '[]');
            INSERT INTO cls
                (material_id, company_id, code, name, is_stocked, avg_cost, is_deleted, bonus_item_code)
            VALUES
                (44, '{CompanyCode}', 'MAT-44', 'Bonus owner', 1, 0, 0, 'MAT-42');
            INSERT INTO cls_cat (cls_id, company_id, category_code, name)
            VALUES (4200, '{db.CompanyId:D}', 'CLASS-42', 'Class 42');
            INSERT INTO customer_prices
                (id, company_id, party_code, cls_code, price, is_active, is_deleted)
            VALUES
                ('MR-PRICE-1', '{CompanyCode}', 'CUST-1', 'MAT-42', 12.5, 1, 0);
            INSERT INTO mfg_boms
                (id, company_id, cls_code, cls_name, version, is_active, is_default, output_qty, output_unit, is_deleted)
            VALUES
                ('MR-BOM-1', '{CompanyCode}', 'MAT-42', 'Source material', 1, 1, 1, 1, 'EA', 0);
            INSERT INTO mfg_planning_runs (id, company_id, run_date, status)
            VALUES ('MR-PLAN-1', '{CompanyCode}', '2026-04-15', 'Completed');
            INSERT INTO mfg_planned_orders
                (id, run_id, company_id, cls_code, cls_name, qty, unit_code, status)
            VALUES ('MR-PLAN-ORDER-1', 'MR-PLAN-1', '{CompanyCode}', 'MAT-42', 'Source material', 2, 'EA', 'Planned');
            INSERT INTO mfg_purchase_suggestions
                (id, run_id, company_id, cls_code, cls_name, qty, unit_code, status)
            VALUES ('MR-PLAN-PUR-1', 'MR-PLAN-1', '{CompanyCode}', 'MAT-42', 'Source material', 2, 'EA', 'Suggested');
            INSERT INTO itm_grp_promo_rule
                (id, company_id, itm_grp_id, title, offer_type, discount_pct, min_qty,
                 gift_cls_code, gift_qty, valid_from, valid_to, priority, is_active)
            VALUES
                ('MR-GIFT-1', '{CompanyCode}', 1, 'Material history gift', 'GIFT', 0, 1,
                 'MAT-42', 1, '2026-04-15T00:00:00', '2026-04-16T00:00:00', 1, 1);
            INSERT INTO sales_documents
                (doc_id, company_id, doc_kind, doc_no, doc_date, status)
            VALUES
                (9001, '{CompanyCode}', 'SAL', 'SAL-MRG-1', '2026-04-15', 'Posted');
            INSERT INTO sales_document_lines
                (line_id, doc_id, line_no, material_id, cls_code, description, unit,
                 qty, unit_price, discount_pct, tax_rate, line_subtotal, line_tax, line_total, warehouse_id)
            VALUES
                (9001, 9001, 1, 42, 'MAT-42', 'Original source description', 'EA',
                 2, 12.5, 3, 5, 24.25, 1.2125, 25.4625, 1);
            INSERT INTO cls_stock_movements
                (stock_movement_id, company_id, warehouse_id, material_id, movement_date,
                 movement_type, document_no, qty_in, qty_out, unit_cost, note)
            VALUES
                (9002, '{CompanyCode}', 1, 42, '2026-01-02', 'OPN', 'OPEN-42', 100, 0, 40, 'Opening movement'),
                (9003, '{CompanyCode}', 1, 42, '2026-12-20', 'PUR', 'PUR-42', 20, 0, 40, 'Latest movement');
            INSERT INTO stock_cost_layers
                (company_id, warehouse_id, material_id, source_movement_id, layer_date,
                 qty_in, qty_remaining, unit_cost, is_open)
            VALUES
                ('{CompanyCode}', 1, 42, 9002, '2026-01-02', 100, 80, 40, 1);
            INSERT INTO stock_batches
                (batch_id, company_id, material_id, batch_no)
            VALUES
                (9004, '{CompanyCode}', 42, 'BATCH-42');
            INSERT INTO stock_serials
                (serial_id, company_id, material_id, serial_no, batch_id)
            VALUES
                (9005, '{CompanyCode}', 42, 'SERIAL-42', 9004);
            INSERT INTO stock_reservations
                (reservation_id, company_id, company_code, sales_order_id, sales_order_no,
                 source_line_no, source_line_id, warehouse_id, material_id, cls_code,
                 ordered_qty, reserved_qty, status)
            VALUES
                ('MR-RES-1', '{CompanyCode}', '{CompanyCode}', 9200, 'SO-9200',
                 1, 9001, 1, 42, 'MAT-42', 2, 1, 'Active');
            INSERT INTO stock_revaluation_jobs
                (job_id, company_id, warehouse_id, material_id, from_date, reason)
            VALUES
                ('MR-JOB-1', '{CompanyCode}', 1, 42, '2026-01-01', 'History move test');
            INSERT INTO stock_revaluation_job_lines
                (job_id, company_id, warehouse_id, material_id, qty_on_hand, old_avg_cost, old_value)
            VALUES
                ('MR-JOB-1', '{CompanyCode}', 1, 42, 100, 40, 4000);
            INSERT INTO crm_opportunities (opp_id, company_id, title)
            VALUES ('MR-OPP-1', '{CompanyCode}', 'History move opportunity');
            INSERT INTO crm_opportunity_items
                (item_id, company_id, opportunity_id, line_no, material_id, cls_code, description)
            VALUES ('MR-OPP-L1', '{CompanyCode}', 'MR-OPP-1', 1, 42, 'MAT-42', 'Open opportunity line');
            INSERT INTO pos_held_bills (id, company_id, held_no, cashier)
            VALUES ('MR-HELD-1', '{CompanyCode}', 'HB-MRG-1', 'tester');
            INSERT INTO pos_held_bill_lines
                (id, held_id, line_no, material_id, cls_code, description)
            VALUES ('MR-HELD-L1', 'MR-HELD-1', 1, 42, 'MAT-42', 'Held bill line');
            INSERT INTO pos_cart_drafts (id, company_id, terminal_code, idempotency_key)
            VALUES ('MR-DRAFT-1', '{CompanyCode}', 'TERM-MRG', 'KEY-MRG-1');
            INSERT INTO pos_cart_draft_lines
                (id, draft_id, line_no, material_id, cls_code, description)
            VALUES ('MR-DRAFT-L1', 'MR-DRAFT-1', 1, 42, 'MAT-42', 'Draft cart line');
            INSERT INTO manufacturing_orders
                (order_id, company_id, order_no, order_date, finished_material_id, finished_cls_code, finished_cls_name, quantity, status)
            VALUES (9006, '{CompanyCode}', 'MO-MRG-1', '2026-04-16', 42, 'MAT-42', 'Source material', 3, 'Posted');
            INSERT INTO manufacturing_order_lines
                (line_id, company_id, order_id, line_no, material_id, cls_code, cls_name, unit_code, quantity)
            VALUES (9007, '{CompanyCode}', 9006, 1, 42, 'MAT-42', 'Source material', 'EA', 3);
            INSERT INTO sales_picking
                (picking_id, company_id, sales_order_id, status)
            VALUES (9008, '{CompanyCode}', 9001, 'Draft');
            INSERT INTO sales_picking_lines
                (picking_line_id, picking_id, source_line_no, material_id, cls_code, description, ordered_qty)
            VALUES (9009, 9008, 1, 42, 'MAT-42', 'Picking source material', 2);
            INSERT INTO spr_price_overrides
                (id, company_id, material_id, cls_code, rule_code, actor)
            VALUES ('MR-OVERRIDE-1', '{CompanyCode}', 42, 'MAT-42', 'TEST', 'tester');
            INSERT INTO sct_contract_lines
                (line_id, company_id, contract_id, line_no, material_id, cls_code, description)
            VALUES ('MR-CONTRACT-L1', '{CompanyCode}', 'MR-CONTRACT-1', 1, 42, 'MAT-42', 'Contract source material');
            INSERT INTO swa_warranties
                (company_id, serial_id, serial_no, material_id, cls_code, sale_date, expiry_date)
            VALUES ('{CompanyCode}', 9005, 'SERIAL-42', 42, 'MAT-42', '2026-04-15', '2027-04-15');
            """);

        var progressUpdates = new List<StkPost.MaterialHistoryMoveProgress>();
        var progress = new InlineProgress<StkPost.MaterialHistoryMoveProgress>(progressUpdates.Add);
        var result = StkPost.MoveMaterialHistory(42, 43, progress);

        Assert.NotEmpty(progressUpdates);
        Assert.Equal(100, progressUpdates[^1].Percent);
        Assert.Equal("Inventory.MaterialMovePhase.Completed", progressUpdates[^1].PhaseKey);
        Assert.All(progressUpdates.Zip(progressUpdates.Skip(1)),
            pair => Assert.True(pair.First.Percent <= pair.Second.Percent,
                "Material history progress must never move backwards."));
        Assert.Contains(progressUpdates, item =>
            item.PhaseKey == "Inventory.MaterialMovePhase.Balances" && item.RowsAffected > 0);
        Assert.Equal("2026-01-02", result.FirstMovementDate);
        Assert.Equal("2026-12-20", result.LastMovementDate);
        Assert.Equal(1, result.DocumentLines);
        Assert.Equal(2, result.Movements);
        Assert.Equal(0, result.ReferencesAfter);
        Assert.True(result.ReferencesBefore >= 10);
        Assert.Contains("sales_document_lines=1", result.ReferenceSummary);
        Assert.Equal(0m, Scalar(db, "SELECT COUNT(*) FROM cls_stock_balances WHERE company_id='IP5' AND material_id=42 AND is_deleted=0;"));
        Assert.Equal(1m, Scalar(db, "SELECT COUNT(*) FROM cls_stock_balances WHERE company_id='IP5' AND material_id=42 AND is_deleted=1;"));
        Assert.Equal(0m, Scalar(db, "SELECT available_qty FROM cls_stock_balances WHERE company_id='IP5' AND warehouse_id=1 AND material_id=42;"));
        Assert.Equal(1000m, Scalar(db, "SELECT available_qty FROM cls_stock_balances WHERE company_id='IP5' AND warehouse_id=1 AND material_id=43;"));
        Assert.Equal(40m, Scalar(db, "SELECT average_cost FROM cls_stock_balances WHERE company_id='IP5' AND warehouse_id=1 AND material_id=43;"));
        Assert.Equal(40000m, Scalar(db, "SELECT stock_value FROM cls_stock_balances WHERE company_id='IP5' AND warehouse_id=1 AND material_id=43;"));
        Assert.Equal(2m, Scalar(db, "SELECT COUNT(*) FROM cls_stock_movements WHERE company_id='IP5' AND material_id=43;"));
        Assert.Equal(0m, Scalar(db, "SELECT COUNT(*) FROM cls_stock_movements WHERE company_id='IP5' AND material_id=42;"));
        Assert.Equal(1m, Scalar(db, "SELECT COUNT(*) FROM stock_batches WHERE company_id='IP5' AND material_id=43;"));
        Assert.Equal(1m, Scalar(db, "SELECT COUNT(*) FROM stock_serials WHERE company_id='IP5' AND material_id=43;"));
        Assert.Equal(1m, Scalar(db, "SELECT COUNT(*) FROM stock_cost_layers WHERE company_id='IP5' AND material_id=43;"));
        Assert.Equal(1m, Scalar(db, "SELECT COUNT(*) FROM stock_reservations WHERE company_code='IP5' AND material_id=43;"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM crm_opportunity_items WHERE item_id='MR-OPP-L1';"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM pos_held_bill_lines WHERE id='MR-HELD-L1';"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM pos_cart_draft_lines WHERE id='MR-DRAFT-L1';"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM spr_price_overrides WHERE id='MR-OVERRIDE-1';"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM sct_contract_lines WHERE line_id='MR-CONTRACT-L1';"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM swa_warranties WHERE serial_id=9005;"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM stock_reservations WHERE reservation_id='MR-RES-1';"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM crm_opportunity_items WHERE item_id='MR-OPP-L1';"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM pos_held_bill_lines WHERE id='MR-HELD-L1';"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM pos_cart_draft_lines WHERE id='MR-DRAFT-L1';"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM sales_document_lines WHERE doc_id=9001 AND line_no=1;"));
        Assert.Equal("MAT-42", ReadText("SELECT cls_code FROM sales_document_lines WHERE doc_id=9001 AND line_no=1;"));
        Assert.Equal("Original source description", ReadText("SELECT description FROM sales_document_lines WHERE doc_id=9001 AND line_no=1;"));
        Assert.Equal(2m, Scalar(db, "SELECT qty FROM sales_document_lines WHERE doc_id=9001 AND line_no=1;"));
        Assert.Equal(12.5m, Scalar(db, "SELECT unit_price FROM sales_document_lines WHERE doc_id=9001 AND line_no=1;"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM customer_prices WHERE id='MR-PRICE-1';"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM mfg_boms WHERE id='MR-BOM-1';"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM mfg_planned_orders WHERE id='MR-PLAN-ORDER-1';"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM mfg_purchase_suggestions WHERE id='MR-PLAN-PUR-1';"));
        Assert.Equal("MAT-43", ReadText("SELECT gift_cls_code FROM itm_grp_promo_rule WHERE id='MR-GIFT-1';"));
        Assert.Equal(43m, Scalar(db,
            "SELECT finished_material_id FROM manufacturing_orders WHERE order_id=9006;"));
        Assert.Equal("MAT-43", ReadText("SELECT finished_cls_code FROM manufacturing_orders WHERE order_id=9006;"));
        Assert.Equal(43m, Scalar(db,
            "SELECT material_id FROM manufacturing_order_lines WHERE line_id=9007;"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM manufacturing_order_lines WHERE line_id=9007;"));
        Assert.Equal(43m, Scalar(db,
            "SELECT material_id FROM sales_picking_lines WHERE picking_line_id=9009;"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM sales_picking_lines WHERE picking_line_id=9009;"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM spr_price_overrides WHERE id='MR-OVERRIDE-1';"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM sct_contract_lines WHERE line_id='MR-CONTRACT-L1';"));
        Assert.Equal("MAT-43", ReadText("SELECT cls_code FROM swa_warranties WHERE serial_id=9005;"));
        Assert.Equal("MAT-43", ReadText("SELECT bonus_item_code FROM cls WHERE company_id='IP5' AND material_id=44;"));
        Assert.Equal("4200", ReadText($"SELECT cls_id FROM cls_cat WHERE company_id='{db.CompanyId:D}' AND category_code='CLASS-42';"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM stock_revaluation_jobs WHERE job_id='MR-JOB-1';"));
        Assert.Equal(43m, Scalar(db, "SELECT material_id FROM stock_revaluation_job_lines WHERE job_id='MR-JOB-1';"));
    }

[Fact]
    public async Task MaterialHistoryMove_RejectsDifferentUnitConversionsBeforeAnyChange()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                UPDATE cls
                SET unit1='EA', unit1_factor=1, default_unit='EA',
                    purchase_unit='EA', sales_unit='EA'
                WHERE company_id='{CompanyCode}' AND material_id=42;
                INSERT INTO cls
                    (material_id, company_id, code, name, is_stocked, avg_cost, is_deleted,
                     unit1, unit1_factor, default_unit, purchase_unit, sales_unit, units_json)
                VALUES
                    (43, '{CompanyCode}', 'MAT-43', 'Target material', 1, 0, 0,
                     'EA', 12, 'EA', 'EA', 'EA', '[]');
                """;
            command.ExecuteNonQuery();
        }

        var error = Assert.Throws<StkPost.MaterialHistoryMoveException>(
            () => StkPost.MoveMaterialHistory(42, 43));

        Assert.Equal("INV-MRG-003", error.ErrorCode);
        Assert.Equal(1000m, Scalar(db,
            "SELECT available_qty FROM cls_stock_balances WHERE company_id='IP5' AND warehouse_id=1 AND material_id=42;"));
        Assert.Equal(0m, Scalar(db,
            "SELECT COUNT(*) FROM cls_stock_balances WHERE company_id='IP5' AND material_id=43;"));
    }

[Fact]
    public async Task MaterialHistoryMove_RejectsIncompatibleValuationAndTrackingProfiles()
    {
        using var db = await SeededAsync();
        using var connection = new SqliteConnection(db.ConnectionString);
        connection.Open();

        void Exec(string sql)
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.ExecuteNonQuery();
        }

        Exec($"""
            UPDATE cls
            SET unit1='EA', unit1_factor=1, default_unit='EA',
                purchase_unit='EA', sales_unit='EA'
            WHERE company_id='{CompanyCode}' AND material_id=42;
            INSERT INTO cls
                (material_id, company_id, code, name, is_stocked, is_service, item_type,
                 cost_method, cost_currency, has_serial, is_deleted,
                 unit1, unit1_factor, default_unit, purchase_unit, sales_unit, units_json)
            VALUES
                (43, '{CompanyCode}', 'MAT-43', 'Target material', 1, 0, 'Stock',
                 'FIFO', '', 0, 0, 'EA', 1, 'EA', 'EA', 'EA', '[]');
            """);

        var valuationError = Assert.Throws<StkPost.MaterialHistoryMoveException>(
            () => StkPost.MoveMaterialHistory(42, 43));
        Assert.Equal("INV-MRG-008", valuationError.ErrorCode);

        Exec("UPDATE cls SET cost_method='WeightedAvg', has_serial=1 WHERE company_id='IP5' AND material_id=43;");

        var trackingError = Assert.Throws<StkPost.MaterialHistoryMoveException>(
            () => StkPost.MoveMaterialHistory(42, 43));
        Assert.Equal("INV-MRG-009", trackingError.ErrorCode);
        Assert.Equal(1000m, Scalar(db,
            "SELECT available_qty FROM cls_stock_balances WHERE company_id='IP5' AND warehouse_id=1 AND material_id=42;"));
    }

[Fact]
    public async Task MaterialHistoryMove_UniqueConflictRollsBackEveryEarlierUpdate()
    {
        using var db = await SeededAsync();
        using (var connection = new SqliteConnection(db.ConnectionString))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                UPDATE cls
                SET unit1='EA', unit1_factor=1, default_unit='EA',
                    purchase_unit='EA', sales_unit='EA'
                WHERE company_id='{CompanyCode}' AND material_id=42;
                INSERT INTO cls
                    (material_id, company_id, code, name, is_stocked, avg_cost, is_deleted,
                     unit1, unit1_factor, default_unit, purchase_unit, sales_unit, units_json)
                VALUES
                    (43, '{CompanyCode}', 'MAT-43', 'Target material', 1, 0, 0,
                     'EA', 1, 'EA', 'EA', 'EA', '[]');
                INSERT INTO cls_stock_movements
                    (company_id, warehouse_id, material_id, movement_date, movement_type,
                     document_no, qty_in, qty_out, unit_cost)
                VALUES
                    ('{CompanyCode}', 1, 42, '2026-03-01', 'OPN', 'OPEN-ROLLBACK', 10, 0, 40);
                INSERT INTO sales_documents
                    (doc_id, company_id, doc_kind, doc_no, doc_date, status)
                VALUES
                    (9101, '{CompanyCode}', 'SAL', 'SAL-ROLLBACK', '2026-03-02', 'Posted');
                INSERT INTO sales_document_lines
                    (doc_id, line_no, material_id, cls_code, description, unit, qty, unit_price)
                VALUES
                    (9101, 1, 42, 'MAT-42', 'Rollback snapshot', 'EA', 1, 40);
                INSERT INTO stock_reservations
                    (reservation_id, company_id, company_code, sales_order_id, sales_order_no,
                     source_line_no, warehouse_id, material_id, ordered_qty, reserved_qty)
                VALUES
                    ('MR-RES-SOURCE', '{CompanyCode}', '{CompanyCode}', 9300, 'SO-9300',
                     1, 1, 42, 1, 1),
                    ('MR-RES-TARGET', '{CompanyCode}', '{CompanyCode}', 9300, 'SO-9300',
                     1, 1, 43, 1, 1);
                """;
            command.ExecuteNonQuery();
        }

        var error = Assert.Throws<StkPost.MaterialHistoryMoveException>(
            () => StkPost.MoveMaterialHistory(42, 43));

        Assert.Equal("INV-MRG-005", error.ErrorCode);
        Assert.Equal(1m, Scalar(db,
            "SELECT COUNT(*) FROM cls_stock_movements WHERE company_id='IP5' AND material_id=42;"));
        Assert.Equal(0m, Scalar(db,
            "SELECT COUNT(*) FROM cls_stock_movements WHERE company_id='IP5' AND material_id=43;"));
        Assert.Equal(42m, Scalar(db,
            "SELECT material_id FROM sales_document_lines WHERE doc_id=9101 AND line_no=1;"));
        Assert.Equal(1000m, Scalar(db,
            "SELECT available_qty FROM cls_stock_balances WHERE company_id='IP5' AND warehouse_id=1 AND material_id=42;"));
        Assert.Equal(0m, Scalar(db,
            "SELECT COUNT(*) FROM cls_stock_balances WHERE company_id='IP5' AND material_id=43;"));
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

        var migration = await SchemaMigrator.ApplyAllAsync("SQLite", dbPath);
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
            cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name, company_name_en) VALUES ($id, $code, 'InvPost Test Co', 'InvPost Test Co');";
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

        foreach (var (code, name) in new[]
        {
            ("131", "Cash"), ("132", "Bank"), ("1201", "Receivable"), ("1203", "Inventory"),
            ("1205", "Input VAT"), ("2201", "Payable"), ("2205", "Output VAT"), ("301", "Sales"), ("302", "Sales Returns"), ("401", "COGS"),
            ("402", "Purchases"), ("403", "Purchase Returns")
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
            Exec($"INSERT INTO cls (material_id, company_id, code, name, is_stocked, avg_cost, is_deleted) VALUES (42, '{CompanyCode}', 'MAT-42', 'Item', 1, 40, 0);");
            Exec($"INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name, warehouse_name_en, is_deleted) VALUES (1, '{CompanyCode}', 1, 'Main', 'Main', 0);");
            Exec($"INSERT INTO cls_stock_balances (company_id, warehouse_id, material_id, available_qty, average_cost, last_cost) VALUES ('{CompanyCode}', 1, 42, 1000, 40, 40);");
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
