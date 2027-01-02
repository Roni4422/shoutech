using System;
using System.Collections.Generic;
using System.Linq;
using System.Diagnostics;
using System.IO;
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

namespace Kern.Tests
{
    /// <summary>
    /// Fix Phase Step 9 — order-chain wiring + DocSearch open:
    ///   (a) DocSearch's load path returns THE stored document (id +
    ///       totals) for order and invoice kinds, and search matches
    ///       both company keys the document tables carry (Guid for the
    ///       order/chain family, code for the invoice family);
    ///   (b) order → invoice conversion end-to-end: the invoice carries
    ///       the order's lines/totals, its GL entry is balanced and
    ///       carries COGS at the valuation engine's cost, stock is
    ///       deducted (sales) / received (purchase) at engine cost, and
    ///       billed progress updates truthfully — including a partial
    ///       conversion that bills only the remaining quantities;
    ///   (c) quotation → sales order through OrderService (the service
    ///       DocSearch's Convert button now calls).
    /// TRN/CNT engine posting is proven in InvPostCorrectnessTests.
    /// Execution requires Windows (net8.0-windows testhost); the same
    /// scenarios are verified headlessly by
    /// ~/workspace/research/fix-step9/step9_harness.py
    /// (see docs/FIX_PHASE_STEP1.md).
    /// </summary>
    public class OrderChainStep9Tests
    {
        private const string Actor = "step9-test";
        private const string CompanyCode = "ORDER-GL";

        [Fact]
        public async Task SupplierQuotation_CanBeMarkedLost_WithoutTouchingSalesDocuments()
        {
            var (service, orders, companyId, _, cleanup) = await CreateAsync();
            try
            {
                var rfqId = await service.CreateOrderAsync(
                    new CommercialDocumentDraft(
                        companyId, CommercialDocKinds.RequestForQuotation, "RFQ-LOST-01",
                        new DateOnly(2026, 11, 2), null, null, 1, "USD", 1m, null,
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 10m) }),
                    Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, rfqId, Actor);

                var (quotationId, _) = await service.CreateSupplierQuotationFromRfqAsync(
                    rfqId, 9, "SUP-1", "Step9 Supplier", "SUP-Q-LOST-01",
                    new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 30),
                    "USD", 1m,
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 9m, SourceLineNo: 1) },
                    Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, quotationId, Actor);

                await service.MarkSupplierQuotationLostAsync(quotationId, Actor);

                var lost = await orders.FindByIdAsync(CommercialDocSide.Purchase, quotationId);
                Assert.NotNull(lost);
                Assert.Equal(CommercialDocKinds.SupplierQuotation, lost!.DocKind);
                Assert.Equal(CommercialDocumentStatus.Lost, lost.Status);
                var rfq = await orders.FindByIdAsync(CommercialDocSide.Purchase, rfqId);
                Assert.NotNull(rfq);
                Assert.Equal(CommercialDocumentStatus.Posted, rfq!.Status);
            }
            finally
            {
                cleanup();
            }
        }

        // ------------------------------------------------------------ (b) sales

        [Fact]
        public async Task SalesOrder_TwoLines_Convert_PostsStockAtCost_AndBalancedGlWithCogs()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.SalesOrder, "SO-9101",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 4m, 25m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 2m, 30m)), Actor);
                await service.PostOrderAsync(CommercialDocSide.Sales, orderId, Actor);

                var (invoiceId, invoiceDocNo) = await service.ConvertToInvoiceAsync(
                    CommercialDocSide.Sales, orderId, new DateOnly(2026, 11, 2), Actor, _ => true);
                Assert.StartsWith("SAL-", invoiceDocNo);

                var invoice = await orders.FindByIdAsync(CommercialDocSide.Sales, invoiceId);
                Assert.NotNull(invoice);
                Assert.Equal(CommercialDocKinds.SalesInvoice, invoice!.DocKind);
                Assert.Equal(CommercialDocumentStatus.Posted, invoice.Status);
                Assert.Equal(2, invoice.Lines.Count);
                Assert.Equal(160m, invoice.GrandTotal); // 4x25 + 2x30

                // Stock deducted at ENGINE cost (10 and 20), never at
                // the selling prices (25 and 30).
                Assert.Equal(96m, BalanceQty(connectionString, 42));
                Assert.Equal(960m, BalanceValue(connectionString, 42));
                Assert.Equal(48m, BalanceQty(connectionString, 43));
                Assert.Equal(960m, BalanceValue(connectionString, 43));
                Assert.Equal(-40m, MovementCost(connectionString, invoiceDocNo, 42));
                Assert.Equal(-40m, MovementCost(connectionString, invoiceDocNo, 43));

                // GL: balanced; Dr Receivable 160 / Cr Revenue 160 and
                // Dr COGS 80 / Cr Inventory 80 (4x10 + 2x20).
                var gl = GlByAccount(connectionString, "SAL", invoiceId);
                Assert.Equal(160m, gl["1201"].Debit);
                Assert.Equal(160m, gl["301"].Credit);
                Assert.Equal(80m, gl["401"].Debit);
                Assert.Equal(80m, gl["1203"].Credit);
                decimal totalDebit = 0m, totalCredit = 0m;
                foreach (var v in gl.Values) { totalDebit += v.Debit; totalCredit += v.Credit; }
                Assert.Equal(totalDebit, totalCredit);

                // Billed progress is truthful; a second conversion is
                // refused because nothing remains unbilled.
                var progress = await service.GetProgressAsync(CommercialDocSide.Sales, orderId);
                Assert.Equal(100m, progress.PerBilled);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.ConvertToInvoiceAsync(CommercialDocSide.Sales, orderId, new DateOnly(2026, 11, 3), Actor, _ => true));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseOrderReceipt_QcRequiredItem_IsDivertedToQuarantineWithDraftInspection()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var quality = new QualityService(new QualityRepository("SQLite", connectionString));
                var parameter = new QualityParameter
                {
                    Code = "TEMP",
                    NameEn = "Temperature",
                    ParamType = QualityParamTypes.Numeric,
                    Unit = "C"
                };
                await quality.SaveParameterAsync(CompanyCode, parameter, Actor);
                var template = new QualityTemplate
                {
                    Code = "IN-STD",
                    NameEn = "Incoming standard",
                    InspectionType = QualityInspectionTypes.Incoming,
                    Lines = new List<QualityTemplateLine>
                    {
                        new()
                        {
                            ParamId = parameter.Id,
                            MinValue = 90m,
                            MaxValue = 110m,
                            IsMandatory = true,
                            Sort = 0
                        }
                    }
                };
                await quality.SaveTemplateAsync(CompanyCode, template, Actor);
                await quality.SetItemQualityAsync(
                    CompanyCode, 42, true, false, template.Id, null, Actor);

                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-QC-9201",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 18),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);

                var quarantineId = (long)Scalar(connectionString,
                    $"SELECT warehouse_id FROM warehouses WHERE company_id = '{CompanyCode}' AND is_quarantine = 1;");
                Assert.True(quarantineId > 0);
                Assert.Equal(100m, Scalar(connectionString,
                    $"SELECT available_qty FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = 1 AND item_id = 42;"));
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT available_qty FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = {quarantineId} AND item_id = 42;"));

                var inspections = await quality.GetInspectionsAsync(CompanyCode, pendingOnly: true);
                var inspection = Assert.Single(inspections, row => row.RefDocNo == receiptNo);
                Assert.Equal(QualityInspectionTypes.Incoming, inspection.InspectionType);
                Assert.Equal(QualityInspectionStatuses.Draft, inspection.Status);
                Assert.Equal(2m, inspection.TotalQty);
                Assert.Equal(1L, inspection.WarehouseId);
                Assert.Equal(quarantineId, inspection.QuarantineWarehouseId);

                var receiptGl = GlByAccount(connectionString, "RCV", receiptId);
                Assert.Equal(24m, receiptGl["1203"].Debit);
                Assert.Equal(24m, receiptGl["2203"].Credit);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptReturn_BeforeInvoice_ReducesNetReceiptAndLeavesOnlyGoodQtyBillable()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9110",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
                Assert.Equal(103m, BalanceQty(connectionString, 42));
                Assert.Equal(36m, GlByAccount(connectionString, "RCV", receiptId)["2203"].Credit);

                var (returnId, returnNo) = await service.CreatePurchaseReceiptReturnAsync(
                    companyId, receiptId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 12m, SourceLineNo: 1) }, Actor);
                var receiptReturn = await orders.FindByIdAsync(CommercialDocSide.Purchase, returnId);
                Assert.NotNull(receiptReturn);
                Assert.Equal(CommercialDocKinds.PurchaseReceiptReturn, receiptReturn!.DocKind);
                Assert.Equal(CommercialDocumentStatus.Posted, receiptReturn.Status);
                Assert.Equal(12m, receiptReturn.GrandTotal);
                Assert.Equal(102m, BalanceQty(connectionString, 42));
                var returnGl = GlByAccount(connectionString, "RCR", returnId);
                Assert.Equal(12m, returnGl["2203"].Debit);
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'RCR' AND doc_id = {returnId};"));
                decimal returnDebit = 0m, returnCredit = 0m;
                foreach (var amount in returnGl.Values) { returnDebit += amount.Debit; returnCredit += amount.Credit; }
                Assert.Equal(returnDebit, returnCredit);
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_receipt_return_line_allocations WHERE return_doc_id = {returnId};"));

                var availableAfterReturn = await service.GetPurchaseReceiptReturnableLinesAsync(companyId, receiptId);
                Assert.Equal(2m, Assert.Single(availableAfterReturn).ReturnableQty);
                var netProgress = await service.GetProgressAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(40m, netProgress.PerFulfilled);
                Assert.Equal(0m, netProgress.PerBilled);

                var (firstInvoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 4),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 13m) }, Actor);
                var firstInvoice = await orders.FindByIdAsync(CommercialDocSide.Purchase, firstInvoiceId);
                Assert.Equal(2m, firstInvoice!.Lines[0].Qty);
                Assert.Equal(102m, BalanceQty(connectionString, 42));
                Assert.Equal(0m, Assert.Single(
                    await service.GetPurchaseReceiptReturnableLinesAsync(companyId, receiptId)).ReturnableQty);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreatePurchaseReceiptReturnAsync(
                        companyId, receiptId, new DateOnly(2026, 11, 4),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 12m, SourceLineNo: 1) }, Actor));

                var (secondReceiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 5),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
                var secondReceipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, secondReceiptId);
                Assert.Equal(3m, secondReceipt!.Lines[0].Qty);

                var (secondInvoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 6),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 13m) }, Actor);
                var secondInvoice = await orders.FindByIdAsync(CommercialDocSide.Purchase, secondInvoiceId);
                Assert.Equal(3m, secondInvoice!.Lines[0].Qty);

                var finalProgress = await service.GetProgressAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(100m, finalProgress.PerFulfilled);
                Assert.Equal(100m, finalProgress.PerBilled);
                Assert.StartsWith("RCR-", returnNo);
                Assert.StartsWith("RCV-", receiptNo);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptReversal_CancelsReceipt_NetsGrni_PostsVariance_AndFreesPoQuantity()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-REV-01",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
                Assert.Equal(103m, BalanceQty(connectionString, 42));
                Assert.Equal(1036m, BalanceValue(connectionString, 42));

                await service.ReversePurchaseReceiptDocumentAsync(
                    companyId, receiptId, "Wrong goods received", Actor, new DateOnly(2026, 11, 3));

                var receipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, receiptId);
                Assert.Equal(CommercialDocumentStatus.Cancelled, receipt!.Status);
                Assert.Equal(100m, BalanceQty(connectionString, 42));
                // Issue leaves at moving-average cost; stock value and
                // GL inventory move by the same amount, GRNI nets to
                // zero, and the difference lands in Purchase Returns.
                var reversalCost = MovementCost(connectionString, receiptNo + "-REV", 42);
                Assert.True(reversalCost < 0m);
                Assert.Equal(1036m + reversalCost, BalanceValue(connectionString, 42));
                Assert.Equal(0m, Scalar(connectionString, """
                    SELECT COALESCE(SUM(l.debit - l.credit), 0)
                    FROM journal_entry_lines l
                    JOIN chart_of_accounts a ON a.account_id = l.account_id
                    WHERE a.account_code = '2203';
                    """));
                Assert.Equal(36m + reversalCost, Scalar(connectionString, """
                    SELECT COALESCE(SUM(l.debit - l.credit), 0)
                    FROM journal_entry_lines l
                    JOIN chart_of_accounts a ON a.account_id = l.account_id
                    WHERE a.account_code = '1203';
                    """));
                Assert.Equal(-(36m + reversalCost), Scalar(connectionString, """
                    SELECT COALESCE(SUM(l.debit - l.credit), 0)
                    FROM journal_entry_lines l
                    JOIN chart_of_accounts a ON a.account_id = l.account_id
                    WHERE a.account_code = '403';
                    """));
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_kind = 'RCV' AND original_doc_id = {receiptId} AND status = 'Completed' AND reason = 'Wrong goods received';"));
                Assert.Equal(0m, (await service.GetProgressAsync(CommercialDocSide.Purchase, orderId)).PerFulfilled);
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT per_received FROM purchase_documents WHERE doc_id = {orderId};"));

                // Double reversal is refused with the catalog code, and
                // the freed PO quantity can be received again in full.
                var error = await Assert.ThrowsAsync<AppError>(() =>
                    service.ReversePurchaseReceiptDocumentAsync(companyId, receiptId, "Again", Actor, new DateOnly(2026, 11, 3)));
                Assert.Equal(ErrorCodes.PurchaseReceiptNotReversible, error.Code);
                var (secondReceiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);
                Assert.True(secondReceiptId > 0);
                Assert.Equal(105m, BalanceQty(connectionString, 42));

                // The cancelled first receipt must not block invoicing
                // against its posted replacement.
                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 4),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);
                var invoice = await orders.FindByIdAsync(CommercialDocSide.Purchase, invoiceId);
                Assert.Equal(CommercialDocumentStatus.Posted, invoice!.Status);
                Assert.Equal(100m, (await service.GetProgressAsync(CommercialDocSide.Purchase, orderId)).PerBilled);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptReturnReversal_RestoresStockGrniAndReturnableQty()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-REV-02",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
                var (returnId, returnNo) = await service.CreatePurchaseReceiptReturnAsync(
                    companyId, receiptId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 12m, SourceLineNo: 1) }, Actor);
                Assert.Equal(102m, BalanceQty(connectionString, 42));
                var valueAfterReturn = BalanceValue(connectionString, 42);
                var returnCost = MovementCost(connectionString, returnNo, 42);
                Assert.True(returnCost < 0m);

                // The receipt itself is blocked while the return stands.
                var blocked = await Assert.ThrowsAsync<AppError>(() =>
                    service.ReversePurchaseReceiptDocumentAsync(companyId, receiptId, "Undo receipt", Actor, new DateOnly(2026, 11, 4)));
                Assert.Equal(ErrorCodes.PurchaseReceiptReversalBlocked, blocked.Code);
                Assert.Equal(102m, BalanceQty(connectionString, 42));

                await service.ReversePurchaseReceiptDocumentAsync(
                    companyId, returnId, "Return was a mistake", Actor, new DateOnly(2026, 11, 4));

                var receiptReturn = await orders.FindByIdAsync(CommercialDocSide.Purchase, returnId);
                Assert.Equal(CommercialDocumentStatus.Cancelled, receiptReturn!.Status);
                Assert.Equal(103m, BalanceQty(connectionString, 42));
                // Re-entry at the original return movement cost exactly.
                Assert.Equal(valueAfterReturn - returnCost, BalanceValue(connectionString, 42));
                Assert.Equal(-returnCost, MovementCost(connectionString, returnNo + "-REV", 42));
                // GRNI is back to the full receipt accrual.
                Assert.Equal(-36m, Scalar(connectionString, """
                    SELECT COALESCE(SUM(l.debit - l.credit), 0)
                    FROM journal_entry_lines l
                    JOIN chart_of_accounts a ON a.account_id = l.account_id
                    WHERE a.account_code = '2203';
                    """));
                Assert.Equal(3m, Assert.Single(
                    await service.GetPurchaseReceiptReturnableLinesAsync(companyId, receiptId)).ReturnableQty);
                Assert.Equal(60m, (await service.GetProgressAsync(CommercialDocSide.Purchase, orderId)).PerFulfilled);
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_kind = 'RCR' AND original_doc_id = {returnId} AND status = 'Completed';"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptReversal_BlockedByMatchedInvoice_LeavesEverythingUntouched()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-REV-03",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
                await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);

                var error = await Assert.ThrowsAsync<AppError>(() =>
                    service.ReversePurchaseReceiptDocumentAsync(companyId, receiptId, "Undo receipt", Actor, new DateOnly(2026, 11, 4)));
                Assert.Equal(ErrorCodes.PurchaseReceiptReversalBlocked, error.Code);

                var receipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, receiptId);
                Assert.Equal(CommercialDocumentStatus.Posted, receipt!.Status);
                Assert.Equal(103m, BalanceQty(connectionString, 42));
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM document_reversals WHERE original_doc_id = {receiptId};"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptMatching_IgnoresRetainedMatchesForInactiveInvoices()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9111",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);

                var (inactiveInvoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);

                // Simulate retained match rows from an inactive legacy invoice.
                // Normal application flows reverse posted operational documents;
                // they do not directly cancel them.
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var update = connection.CreateCommand();
                    update.CommandText = """
                        UPDATE purchase_documents
                        SET status = 'Cancelled'
                        WHERE company_id = $company AND doc_id = $invoice AND doc_kind = 'PUR';
                        """;
                    update.Parameters.AddWithValue("$company", companyId.ToString("D"));
                    update.Parameters.AddWithValue("$invoice", inactiveInvoiceId);
                    Assert.Equal(1, update.ExecuteNonQuery());
                }

                var returnable = await service.GetPurchaseReceiptReturnableLinesAsync(companyId, receiptId);
                Assert.Equal(2m, Assert.Single(returnable).ReturnableQty);

                // A replacement invoice must also be able to consume the same
                // receipt quantity; stale matches must not cause a false overbill.
                var (replacementInvoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 4),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);
                Assert.True(replacementInvoiceId > 0);
                Assert.Equal(0m, Assert.Single(
                    await service.GetPurchaseReceiptReturnableLinesAsync(companyId, receiptId)).ReturnableQty);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseInvoice_SubsetSourceLine_MatchesExactReceiptLine()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9112",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 2m, 20m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 2m, 20m)
                    }, Actor);
                var receipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, receiptId);
                Assert.NotNull(receipt);
                Assert.Equal(2, receipt!.Lines.Count);

                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 1m, 20m, SourceLineNo: 2) }, Actor);
                var invoice = await orders.FindByIdAsync(CommercialDocSide.Purchase, invoiceId);
                Assert.NotNull(invoice);
                Assert.Single(invoice!.Lines);

                Assert.Equal(receipt.Lines[1].LineId, (long)Scalar(connectionString,
                    $"SELECT receipt_line_id FROM purchase_receipt_invoice_matches WHERE invoice_doc_id = {invoiceId};"));
                Assert.Equal(invoice.Lines[0].LineId, (long)Scalar(connectionString,
                    $"SELECT invoice_line_id FROM purchase_receipt_invoice_matches WHERE invoice_doc_id = {invoiceId};"));
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT matched_qty FROM purchase_receipt_invoice_matches WHERE invoice_doc_id = {invoiceId};"));
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT COALESCE(SUM(matched_qty), 0) FROM purchase_receipt_invoice_matches WHERE invoice_doc_id = {invoiceId} AND item_id = 42;"));

                var evaluationSnapshot = ScalarText(connectionString,
                    $"SELECT result_snapshot_json FROM purchase_match_evaluations WHERE company_code = '{CompanyCode}' AND invoice_doc_id = {invoiceId};");
                Assert.Contains("\"matchDetails\":[{", evaluationSnapshot, StringComparison.Ordinal);
                Assert.Contains("\"receiptLineId\":" + receipt.Lines[1].LineId, evaluationSnapshot, StringComparison.Ordinal);
                Assert.Contains("\"invoiceLineId\":" + invoice.Lines[0].LineId, evaluationSnapshot, StringComparison.Ordinal);
                Assert.Contains("\"matchedQty\":1", evaluationSnapshot, StringComparison.Ordinal);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptReturn_SubsetLine_PreservesSourceLineAndNewReturnLineIdentity()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9111",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 2m, 20m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 2m, 20m)
                    }, Actor);
                var receipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, receiptId);
                Assert.NotNull(receipt);
                Assert.Equal(2, receipt!.Lines.Count);

                var (returnId, _) = await service.CreatePurchaseReceiptReturnAsync(
                    companyId, receiptId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 1m, 20m, SourceLineNo: 2) }, Actor);
                var returned = await orders.FindByIdAsync(CommercialDocSide.Purchase, returnId);
                Assert.NotNull(returned);
                Assert.Single(returned!.Lines);

                Assert.Equal(receipt.Lines[1].LineId, (long)Scalar(connectionString,
                    $"SELECT original_line_id FROM purchase_receipt_return_line_allocations WHERE return_doc_id = {returnId};"));
                Assert.Equal(returned.Lines[0].LineId, (long)Scalar(connectionString,
                    $"SELECT return_line_id FROM purchase_receipt_return_line_allocations WHERE return_doc_id = {returnId};"));
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT returned_qty FROM purchase_receipt_return_line_allocations WHERE return_doc_id = {returnId};"));
                Assert.Equal(102m, BalanceQty(connectionString, 42));
                Assert.Equal(51m, BalanceQty(connectionString, 43));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseOrder_ReceiptThenInvoice_AccruesAndClearsGrniWithoutDoubleReceiving()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9101",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                // First receipt is partial. It increases inventory and credits GRNI,
                // but it must not create a supplier payable before the bill arrives.
                var (firstReceiptId, firstReceiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
                var firstReceipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, firstReceiptId);
                Assert.Equal(CommercialDocKinds.PurchaseReceipt, firstReceipt!.DocKind);
                Assert.Equal(CommercialDocumentStatus.Posted, firstReceipt.Status);
                Assert.Equal(36m, firstReceipt.GrandTotal);
                Assert.Equal(103m, BalanceQty(connectionString, 42));
                Assert.Equal(1036m, BalanceValue(connectionString, 42));
                Assert.Equal(36m, MovementCost(connectionString, firstReceiptNo, 42));
                Assert.Equal(12m, Scalar(connectionString, "SELECT last_purchase_cost FROM items WHERE item_id = 42;"));

                var receiptGl = GlByAccount(connectionString, "RCV", firstReceiptId);
                Assert.Equal(36m, receiptGl["1203"].Debit);
                Assert.Equal(36m, receiptGl["2203"].Credit);
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'RCV' AND doc_id = {firstReceiptId};"));

                var firstProgress = await service.GetProgressAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(60m, firstProgress.PerFulfilled);
                Assert.Equal(0m, firstProgress.PerBilled);

                // The first supplier bill may consume only part of the first receipt.
                var (firstInvoiceId, firstInvoiceNo) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 13m) }, Actor);
                var firstInvoice = await orders.FindByIdAsync(CommercialDocSide.Purchase, firstInvoiceId);
                Assert.Equal(2m, firstInvoice!.Lines[0].Qty);
                Assert.Equal(26m, firstInvoice.GrandTotal);
                Assert.Equal(103m, BalanceQty(connectionString, 42));
                Assert.Equal(1036m, BalanceValue(connectionString, 42));
                Assert.Equal(0m, MovementCost(connectionString, firstInvoiceNo, 42));
                var firstInvoiceGl = GlByAccount(connectionString, "PUR", firstInvoiceId);
                Assert.Equal(24m, firstInvoiceGl["2203"].Debit);
                Assert.Equal(2m, firstInvoiceGl["415"].Debit);
                Assert.Equal(26m, firstInvoiceGl["2201"].Credit);

                var partiallyBilled = await service.GetProgressAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(60m, partiallyBilled.PerFulfilled);
                Assert.Equal(40m, partiallyBilled.PerBilled);

                // Receive the balance in a second receipt, then bill the remaining
                // one unit from receipt one plus both units from receipt two.
                var (secondReceiptId, secondReceiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);
                Assert.Equal(105m, BalanceQty(connectionString, 42));
                Assert.Equal(1060m, BalanceValue(connectionString, 42));
                Assert.Equal(24m, MovementCost(connectionString, secondReceiptNo, 42));

                var (invoiceId, invoiceDocNo) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 4),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 13m) }, Actor);
                var invoice = await orders.FindByIdAsync(CommercialDocSide.Purchase, invoiceId);
                Assert.Equal(CommercialDocKinds.PurchaseInvoice, invoice!.DocKind);
                Assert.Equal(3m, invoice.Lines[0].Qty);
                Assert.Equal(39m, invoice.GrandTotal);
                Assert.Equal(105m, BalanceQty(connectionString, 42));
                Assert.Equal(1060m, BalanceValue(connectionString, 42));
                Assert.Equal(0m, MovementCost(connectionString, invoiceDocNo, 42));

                var invoiceGl = GlByAccount(connectionString, "PUR", invoiceId);
                Assert.Equal(36m, invoiceGl["2203"].Debit);
                Assert.Equal(3m, invoiceGl["415"].Debit);
                Assert.Equal(39m, invoiceGl["2201"].Credit);
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_receipt_invoice_matches WHERE invoice_doc_id = {invoiceId};"));
                Assert.Equal(3m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_receipt_invoice_matches WHERE purchase_order_id = {orderId};"));
                Assert.Equal(5m, Scalar(connectionString,
                    $"SELECT SUM(matched_qty) FROM purchase_receipt_invoice_matches WHERE purchase_order_id = {orderId};"));
                Assert.Equal(5m, Scalar(connectionString,
                    $"SELECT SUM(variance_base_amount) FROM purchase_receipt_invoice_matches WHERE purchase_order_id = {orderId};"));
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'PUR' AND doc_id = {firstInvoiceId} AND credit = 26;"));
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'PUR' AND doc_id = {invoiceId} AND credit = 39;"));

                var progress = await service.GetProgressAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(100m, progress.PerFulfilled);
                Assert.Equal(100m, progress.PerBilled);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreatePurchaseInvoiceAsync(companyId, orderId, new DateOnly(2026, 11, 5),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 13m) }, Actor));

                // A third receipt is an over-receipt and must fail without changing stock.
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 5),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 12m) }, Actor));
                Assert.Equal(105m, BalanceQty(connectionString, 42));
                Assert.NotEqual(firstReceiptId, secondReceiptId);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task SalesDeliveryService_CreatesLinkedDraftAndPostsStockForPartialQuantity()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.SalesOrder, "SO-9111",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 25m),
                        partyId: 7, partyCode: "CUS-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Sales, orderId, Actor);

                var (deliveryId, deliveryNo) = await service.CreateSalesDeliveryAsync(
                    orderId,
                    new DateOnly(2026, 11, 10),
                    Actor, _ => true,
                    new Dictionary<int, decimal> { [1] = 2m });

                Assert.StartsWith("DLV-", deliveryNo);
                var draft = await orders.FindByIdAsync(CommercialDocSide.Sales, deliveryId);
                Assert.NotNull(draft);
                Assert.Equal(CommercialDocKinds.DeliveryNote, draft!.DocKind);
                Assert.Equal(CommercialDocumentStatus.Draft, draft.Status);
                Assert.Equal(2m, Assert.Single(draft.Lines).Qty);

                await service.PostSalesDeliveryAsync(deliveryId, Actor, _ => true);

                var posted = await orders.FindByIdAsync(CommercialDocSide.Sales, deliveryId);
                Assert.NotNull(posted);
                Assert.Equal(CommercialDocumentStatus.Posted, posted!.Status);
                Assert.Equal(98m, BalanceQty(connectionString, 42));
                var progress = await service.GetProgressAsync(CommercialDocSide.Sales, orderId);
                Assert.Equal(40m, progress.PerFulfilled);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task SalesDeliveryInvoice_UsesDeliveryCostWithoutIssuingStockAgain()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.SalesOrder, "SO-DLV-COGS",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 25m),
                        partyId: 7, partyCode: "CUS-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Sales, orderId, Actor);

                var (deliveryId, deliveryNo) = await service.CreateSalesDeliveryAsync(
                    orderId, new DateOnly(2026, 11, 10), Actor, _ => true,
                    new Dictionary<int, decimal> { [1] = 2m });
                await service.PostSalesDeliveryAsync(deliveryId, Actor, _ => true);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.ConvertToInvoiceAsync(CommercialDocSide.Sales, orderId,
                        new DateOnly(2026, 11, 11), Actor, _ => true));

                var (invoiceId, invoiceNo) = await service.CreateSalesInvoiceFromDeliveryAsync(
                    deliveryId, new DateOnly(2026, 11, 11), Actor, _ => true);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreateSalesInvoiceFromDeliveryAsync(
                        deliveryId, new DateOnly(2026, 11, 12), Actor, _ => true));
                await service.PostSalesChainDocumentAsync(invoiceId, Actor, _ => true);

                var invoice = await orders.FindByIdAsync(CommercialDocSide.Sales, invoiceId);
                Assert.NotNull(invoice);
                Assert.Equal(CommercialDocKinds.SalesInvoice, invoice!.DocKind);
                Assert.Equal(CommercialDocumentStatus.Posted, invoice.Status);
                Assert.Equal(50m, invoice.GrandTotal);

                // The delivery issued two units at the valuation cost of 10.
                // The invoice posts COGS from that movement without issuing again.
                Assert.Equal(98m, BalanceQty(connectionString, 42));
                Assert.Equal(-20m, MovementCost(connectionString, deliveryNo, 42));
                Assert.Equal(0m, MovementCost(connectionString, invoiceNo, 42));

                var gl = GlByAccount(connectionString, "SAL", invoiceId);
                Assert.Equal(50m, gl["1201"].Debit);
                Assert.Equal(50m, gl["301"].Credit);
                Assert.Equal(20m, gl["401"].Debit);
                Assert.Equal(20m, gl["1203"].Credit);

                var orderProgress = await service.GetProgressAsync(CommercialDocSide.Sales, orderId);
                Assert.Equal(100m, orderProgress.PerFulfilled);
                Assert.Equal(100m, orderProgress.PerBilled);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task ConcurrentSalesInvoices_CannotBillTheSameOrderQuantityTwice()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.SalesOrder, "SO-9110",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 30m),
                        partyId: 7, partyCode: "CUS-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Sales, orderId, Actor);

                async Task<string?> TryCreateInvoiceAsync()
                {
                    try
                    {
                        await service.ConvertToInvoiceAsync(
                            CommercialDocSide.Sales, orderId, new DateOnly(2026, 11, 10), Actor, _ => true);
                        return null;
                    }
                    catch (Exception exception)
                    {
                        return exception.ToString();
                    }
                }

                var outcomes = await Task.WhenAll(
                    TryCreateInvoiceAsync(),
                    TryCreateInvoiceAsync());

                Assert.Single(outcomes, outcome => outcome is null);
                Assert.All(outcomes.Where(outcome => outcome is not null),
                    failure => Assert.Contains("fully billed", failure!, StringComparison.OrdinalIgnoreCase));

                var companyKey = companyId.ToString("D");
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM sales_documents WHERE company_id = '{companyKey}' AND doc_kind = '{CommercialDocKinds.SalesInvoice}' AND is_deleted = 0;"));
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT COALESCE(SUM(l.qty), 0) FROM sales_document_lines l INNER JOIN sales_documents d ON d.doc_id = l.doc_id WHERE d.company_id = '{companyKey}' AND d.doc_kind = '{CommercialDocKinds.SalesInvoice}' AND d.is_deleted = 0;"));
                var progress = await service.GetProgressAsync(CommercialDocSide.Sales, orderId);
                Assert.Equal(100m, progress.PerBilled);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task ConcurrentSupplierInvoices_CannotBillTheSameReceivedQuantityTwice()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9110",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 30m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 9),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 30m) }, Actor);

                async Task<string?> TryCreateInvoiceAsync()
                {
                    try
                    {
                        await service.CreatePurchaseInvoiceAsync(
                            companyId, orderId, new DateOnly(2026, 11, 10),
                            new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 30m) }, Actor);
                        return null;
                    }
                    catch (Exception exception)
                    {
                        return exception.ToString();
                    }
                }

                var outcomes = await Task.WhenAll(
                    TryCreateInvoiceAsync(),
                    TryCreateInvoiceAsync());

                Assert.Single(outcomes, outcome => outcome is null);
                Assert.All(outcomes.Where(outcome => outcome is not null),
                    failure => Assert.Contains("received", failure!, StringComparison.OrdinalIgnoreCase));
                var companyKey = companyId.ToString("D");
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_documents WHERE company_id = '{companyKey}' AND doc_kind = '{CommercialDocKinds.PurchaseInvoice}' AND is_deleted = 0;"));
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT COALESCE(SUM(l.qty), 0) FROM purchase_document_lines l INNER JOIN purchase_documents d ON d.doc_id = l.doc_id WHERE d.company_id = '{companyKey}' AND d.doc_kind = '{CommercialDocKinds.PurchaseInvoice}' AND d.is_deleted = 0;"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task SupplierPaymentVoucher_ReconcilesAgainstGuidScopedPurchaseInvoice()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9103",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 30m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 6),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 30m) }, Actor);
                var (invoiceId, invoiceNo) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 7),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 30m) }, Actor);
                Assert.StartsWith("PUR-", invoiceNo);

                var journalRepository = new JournalRepository("SQLite", connectionString);
                var journal = new JournalService(journalRepository);
                var payableAccount = await journalRepository.ResolveAccountIdAsync(companyId, "2201");
                var cashAccount = await journalRepository.ResolveAccountIdAsync(companyId, "131");
                var paymentId = await journal.CreateDraftAsync(
                    companyId, new DateOnly(2026, 11, 8), "Supplier payment PAY-9103", Actor,
                    new[]
                    {
                        new JournalLineRequest(payableAccount, 60m, 0m, "Settle supplier invoice"),
                        new JournalLineRequest(cashAccount, 0m, 60m, "Cash payment")
                    },
                    currencyCode: "SAR", exchangeRate: 1m, documentNumber: "PAY-9103");

                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        INSERT INTO voucher_party_links
                            (journal_entry_id, company_id, party_kind, party_id, party_code, doc_kind, doc_no, amount, currency_code, created_by)
                        VALUES
                            ($journal, $company, 'S', 9, 'SUP-1', 'PAY', 'PAY-9103', 60, 'SAR', $actor);
                        """;
                    command.Parameters.AddWithValue("$journal", paymentId.ToString("D"));
                    command.Parameters.AddWithValue("$company", CompanyCode);
                    command.Parameters.AddWithValue("$actor", Actor);
                    command.ExecuteNonQuery();
                }
                await journal.PostAsync(paymentId, Actor);

                var reconciliation = new ReconciliationRepository("SQLite", connectionString);
                var openBefore = await reconciliation.GetOpenDocumentsAsync(CompanyCode, "S");
                Assert.Single(openBefore);
                var invoiceRow = Assert.Single(openBefore, row => row.DocId == invoiceId);
                Assert.Equal(60m, invoiceRow.OpenAmount);

                var payment = Assert.Single(await reconciliation.GetPaymentsAsync(CompanyCode, "S"),
                    row => row.DocNo == "PAY-9103");
                Assert.Equal(60m, payment.Available);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    reconciliation.AllocateAsync(CompanyCode, "S", payment.LedgerId, "PURCHASE", orderId, 60m, Actor));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    reconciliation.AllocateAsync(CompanyCode, "S", payment.LedgerId, "PURCHASE", receiptId, 60m, Actor));
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT paid_amount FROM purchase_documents WHERE doc_id IN ({orderId}, {receiptId});"));
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM payment_allocations WHERE company_id = '{CompanyCode}';"));
                await reconciliation.AllocateAsync(
                    CompanyCode, "S", payment.LedgerId, "PURCHASE", invoiceId, 60m, Actor,
                    "Full settlement of supplier invoice");

                Assert.Equal(60m, Scalar(connectionString,
                    $"SELECT paid_amount FROM purchase_documents WHERE doc_id = {invoiceId};"));
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM payment_allocations WHERE company_id = '{CompanyCode}' AND document_company_id = '{companyId:D}' AND doc_table = 'PURCHASE' AND doc_id = {invoiceId} AND amount = 60;"));
                Assert.Empty(await reconciliation.GetOpenDocumentsAsync(CompanyCode, "S"));
                Assert.Empty(await reconciliation.GetPaymentsAsync(CompanyCode, "S"));

                // Reversing the voucher releases the invoice allocation and
                // makes the original append-only ledger row permanently
                // ineligible as a payment source, including direct API calls.
                await journal.ReverseAsync(paymentId, Actor, "Regression test reversal");
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT paid_amount FROM purchase_documents WHERE doc_id = {invoiceId};"));
                Assert.Empty(await reconciliation.GetPaymentsAsync(CompanyCode, "S"));
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    reconciliation.AllocateAsync(
                        CompanyCode, "S", payment.LedgerId, "PURCHASE", invoiceId, 60m, Actor));
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM payment_allocations WHERE company_id = '{CompanyCode}';"));
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM payment_allocation_reversal_audit WHERE company_id = '{CompanyCode}' AND payment_ledger_id = {payment.LedgerId};"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task NonStockServiceReceipt_AccruesToExpenseWithoutCreatingInventory()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = "UPDATE items SET is_stocked = 0, is_service = 1 WHERE item_id = 43;";
                    command.ExecuteNonQuery();
                }

                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9104",
                        new CommercialLineDraft(43, "MAT-43", "Consulting service", "HOUR", 2m, 50m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 9),
                    new[] { new CommercialLineDraft(43, "MAT-43", "Consulting service", "HOUR", 2m, 50m) }, Actor);
                Assert.Equal(50m, BalanceQty(connectionString, 43));
                Assert.Equal(0m, MovementCost(connectionString, receiptNo, 43));
                var receiptGl = GlByAccount(connectionString, "RCV", receiptId);
                Assert.Equal(100m, receiptGl["402"].Debit);
                Assert.Equal(100m, receiptGl["2203"].Credit);
                Assert.False(receiptGl.ContainsKey("1203"));

                var (invoiceId, invoiceNo) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 10),
                    new[] { new CommercialLineDraft(43, "MAT-43", "Consulting service", "HOUR", 2m, 45m) }, Actor);
                Assert.Equal(0m, MovementCost(connectionString, invoiceNo, 43));
                var invoiceGl = GlByAccount(connectionString, "PUR", invoiceId);
                Assert.Equal(100m, invoiceGl["2203"].Debit);
                Assert.Equal(10m, invoiceGl["415"].Credit);
                Assert.Equal(90m, invoiceGl["2201"].Credit);
                Assert.Equal(50m, BalanceQty(connectionString, 43));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task DuplicateItemLines_DistributeReceiptAndInvoiceProgressBySourceLine()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9105",
                        new CommercialLineDraft(42, "MAT-42", "Item 42 - first price", "PCS", 2m, 10m),
                        new CommercialLineDraft(42, "MAT-42", "Item 42 - second price", "PCS", 3m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 11),
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42 - first PO line", "PCS", 2m, 11m, 0m, 0m, null, 1),
                        new CommercialLineDraft(42, "MAT-42", "Item 42 - second PO line", "PCS", 1m, 11m, 0m, 0m, null, 2)
                    }, Actor);
                var receipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, receiptId);
                Assert.Equal(2, receipt!.Lines.Count);
                Assert.Equal(2m, receipt.Lines[0].Qty);
                Assert.Equal(1m, receipt.Lines[1].Qty);
                Assert.Equal(10m, receipt.Lines[0].UnitPrice);
                Assert.Equal(12m, receipt.Lines[1].UnitPrice);
                Assert.Equal(103m, BalanceQty(connectionString, 42));
                Assert.Equal(1032m, BalanceValue(connectionString, 42));
                Assert.Equal(32m, MovementCost(connectionString, receiptNo, 42));

                var receivedProgress = await service.GetProgressAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(2m, receivedProgress.Lines[0].FulfilledQty);
                Assert.Equal(1m, receivedProgress.Lines[1].FulfilledQty);
                Assert.Equal(60m, receivedProgress.PerFulfilled);

                var (invoiceId, invoiceNo) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 12),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 11m) }, Actor);
                Assert.Equal(0m, MovementCost(connectionString, invoiceNo, 42));
                var invoiceGl = GlByAccount(connectionString, "PUR", invoiceId);
                Assert.Equal(32m, invoiceGl["2203"].Debit);
                Assert.Equal(1m, invoiceGl["415"].Debit);
                Assert.Equal(33m, invoiceGl["2201"].Credit);

                var billedProgress = await service.GetProgressAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(2m, billedProgress.Lines[0].BilledQty);
                Assert.Equal(1m, billedProgress.Lines[1].BilledQty);
                Assert.Equal(60m, billedProgress.PerFulfilled);
                Assert.Equal(60m, billedProgress.PerBilled);
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_receipt_invoice_matches WHERE invoice_doc_id = {invoiceId};"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceipt_ExplicitSourceLineSelectionDoesNotFallBackToEarlierDuplicateItemLine()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9106",
                        new CommercialLineDraft(42, "MAT-42", "First source line", "PCS", 2m, 10m),
                        new CommercialLineDraft(42, "MAT-42", "Second source line", "PCS", 3m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 13),
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Second source line", "PCS",
                            1m, 12m, 0m, 0m, null, 2)
                    }, Actor);

                var receipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, receiptId);
                Assert.NotNull(receipt);
                var receivedLine = Assert.Single(receipt!.Lines);
                Assert.Equal(2, receivedLine.LineNo);
                Assert.Equal(12m, receivedLine.UnitPrice);
                Assert.Equal(1m, receivedLine.Qty);

                var progress = await service.GetProgressAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(0m, progress.Lines.Single(line => line.Description == "First source line").FulfilledQty);
                Assert.Equal(1m, progress.Lines.Single(line => line.Description == "Second source line").FulfilledQty);
                Assert.Equal(12m, MovementCost(connectionString, receiptNo, 42));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task SupplierInvoice_TaxIsRejectedWhenCompanyTaxWasNotOptedIn()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9106",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 100m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 13),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 100m) }, Actor);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreatePurchaseInvoiceAsync(companyId, orderId, new DateOnly(2026, 11, 14),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 100m, 0m, 15m) }, Actor));

                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_documents WHERE doc_kind = 'PUR' AND company_id = '{companyId:D}';"));
                Assert.Equal(1100m, BalanceValue(connectionString, 42));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseInvoice_CannotBeCreatedBeforeAnyGoodsReceipt()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-9102",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 15m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreatePurchaseInvoiceAsync(companyId, orderId, new DateOnly(2026, 11, 4),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 15m) }, Actor));

                var invoices = await service.SearchAsync(CommercialDocSide.Purchase, companyId,
                    CommercialDocKinds.PurchaseInvoice, null, null, null, null, 50);
                Assert.Empty(invoices);
                Assert.Equal(100m, BalanceQty(connectionString, 42));
                Assert.Equal(1000m, BalanceValue(connectionString, 42));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PartialConversion_BillsOnlyTheRemainingQuantities()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.SalesOrder, "SO-9102",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 10m, 25m)), Actor);
                await service.PostOrderAsync(CommercialDocSide.Sales, orderId, Actor);

                // Pre-bill 4 of the 10 through the chain path (a posted
                // SAL linked to the order — the chain SAL itself moves
                // no stock, it only books the receivable).
                var chain = new CommercialDocumentRepository("SQLite", connectionString);
                var preId = await chain.CreateSalesDraftAsync(
                    Order(companyId, CommercialDocKinds.SalesInvoice, "SAL-PRE-9102",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 4m, 25m)), Actor);
                await chain.PostSalesAsync(preId, Actor);
                await chain.AddLinkAsync(companyId, CommercialDocKinds.SalesOrder, orderId,
                    CommercialDocKinds.SalesInvoice, preId, Actor);

                var midProgress = await service.GetProgressAsync(CommercialDocSide.Sales, orderId);
                Assert.Equal(40m, midProgress.PerBilled);
                Assert.Equal(100m, BalanceQty(connectionString, 42)); // pre-bill moved no stock

                // Conversion bills ONLY the remaining 6 — and moves
                // stock for exactly those 6.
                var (invoiceId, _) = await service.ConvertToInvoiceAsync(
                    CommercialDocSide.Sales, orderId, new DateOnly(2026, 11, 2), Actor, _ => true);
                var invoice = await orders.FindByIdAsync(CommercialDocSide.Sales, invoiceId);
                Assert.Equal(6m, invoice!.Lines[0].Qty);
                Assert.Equal(150m, invoice.GrandTotal);
                Assert.Equal(94m, BalanceQty(connectionString, 42));

                var progress = await service.GetProgressAsync(CommercialDocSide.Sales, orderId);
                Assert.Equal(100m, progress.PerBilled);
            }
            finally
            {
                cleanup();
            }
        }

        // ------------------------------------------------------------ (a) DocSearch load path

        [Fact]
        public async Task DocSearchLoadPath_ReturnsTheStoredDocument_ForOrderAndInvoice()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.SalesOrder, "SO-9103",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 25m)), Actor);
                await service.PostOrderAsync(CommercialDocSide.Sales, orderId, Actor);

                // The order row DocSearch opens: FindById returns THAT
                // document (id + totals), not a blank.
                var order = await orders.FindByIdAsync(CommercialDocSide.Sales, orderId);
                Assert.NotNull(order);
                Assert.Equal(orderId, order!.DocId);
                Assert.Equal(75m, order.GrandTotal);

                var (invoiceId, _) = await service.ConvertToInvoiceAsync(
                    CommercialDocSide.Sales, orderId, new DateOnly(2026, 11, 2), Actor, _ => true);
                var invoice = await orders.FindByIdAsync(CommercialDocSide.Sales, invoiceId);
                Assert.NotNull(invoice);
                Assert.Equal(invoiceId, invoice!.DocId);
                Assert.Equal(75m, invoice.GrandTotal);
                Assert.Equal(CommercialDocumentStatus.Posted, invoice.Status);

                // Search sees both families: the Guid-keyed documents
                // above AND a native invoice-family row keyed by the
                // company CODE (the row shape InvRepo writes).
                await using (var connection = new SqliteConnection(connectionString))
                {
                    await connection.OpenAsync();
                    await using var insert = connection.CreateCommand();
                    insert.CommandText = """
                        INSERT INTO sales_documents
                            (company_id, doc_kind, doc_no, doc_date, party_name, currency_code,
                             exchange_rate, subtotal, discount_amount, tax_amount, grand_total,
                             paid_amount, status, is_deleted)
                        VALUES
                            ($code, 'SAL', 'SAL-NATIVE-9103', '2026-11-01', 'Native Party', 'SAR',
                             1, 77, 0, 0, 77, 0, 'Posted', 0);
                        """;
                    insert.Parameters.AddWithValue("$code", CompanyCode);
                    await insert.ExecuteNonQueryAsync();
                }

                var found = await service.SearchAsync(CommercialDocSide.Sales, companyId,
                    CommercialDocKinds.SalesInvoice, null, "NATIVE", null, null, 50);
                Assert.Single(found);
                Assert.Equal("SAL-NATIVE-9103", found[0].DocNo);
                Assert.Equal(77m, found[0].GrandTotal);
            }
            finally
            {
                cleanup();
            }
        }

        // ------------------------------------------------------------ (c) QUO -> SO

        [Fact]
        public async Task Quotation_ConvertToOrder_CreatesLinkedSalesOrderDraft()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var chain = new CommercialDocumentRepository("SQLite", connectionString);
                var quotationId = await chain.CreateSalesDraftAsync(
                    Order(companyId, CommercialDocKinds.SalesQuotation, "QUO-9101",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 25m)), Actor);
                await chain.PostSalesAsync(quotationId, Actor);

                var orderDocId = await service.ConvertQuotationToOrderAsync(
                    quotationId, new DateOnly(2026, 11, 2), Actor, _ => true);

                var created = await chain.FindSalesByIdAsync(orderDocId);
                Assert.NotNull(created);
                Assert.Equal(CommercialDocKinds.SalesOrder, created!.DocKind);
                Assert.Equal(CommercialDocumentStatus.Draft, created.Status);
                Assert.Equal(50m, created.GrandTotal);

                var links = await orders.GetLinksFromAsync(companyId, quotationId);
                Assert.Contains(links, l => l.TargetDocId == orderDocId
                    && l.TargetDocKind == CommercialDocKinds.SalesOrder);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseRfq_CollectsComparesAndAwardsSupplierQuotesByBaseCurrency()
        {
            var (service, orders, companyId, _, cleanup) = await CreateAsync();
            try
            {
                var rfq = new CommercialDocumentDraft(
                    companyId, CommercialDocKinds.RequestForQuotation, "RFQ-COMP-01",
                    new DateOnly(2026, 11, 1), null, null, 1, "SAR", 1m,
                    "Competitive sourcing request",
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 10m, 0m, SourceLineNo: 1),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 5m, 0m, SourceLineNo: 2)
                    },
                    ValidTill: new DateOnly(2026, 11, 15));
                var rfqId = await service.CreateOrderAsync(rfq, Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, rfqId, Actor);

                var (expensiveQuoteId, _) = await service.CreateSupplierQuotationFromRfqAsync(
                    rfqId, 91, "SUP-91", "Supplier 91", "Q-91",
                    new DateOnly(2026, 11, 3), new DateOnly(2026, 11, 14),
                    "EUR", 1.1m,
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 10m, 12m, SourceLineNo: 1),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 5m, 30m, SourceLineNo: 2)
                    }, Actor, new DateOnly(2026, 11, 12), "Delivery included");
                await service.PostOrderAsync(CommercialDocSide.Purchase, expensiveQuoteId, Actor);

                var (winningQuoteId, _) = await service.CreateSupplierQuotationFromRfqAsync(
                    rfqId, 92, "SUP-92", "Supplier 92", "Q-92",
                    new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 14),
                    "USD", 0.9m,
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 10m, 13m, SourceLineNo: 1),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 5m, 25m, SourceLineNo: 2)
                    }, Actor, new DateOnly(2026, 11, 10), "Earlier delivery");
                await service.PostOrderAsync(CommercialDocSide.Purchase, winningQuoteId, Actor);

                var offers = await service.CompareSupplierQuotationsAsync(rfqId);
                Assert.Equal(2, offers.Count);
                Assert.Equal(winningQuoteId, offers[0].DocId);
                Assert.Equal(2, offers[0].Lines.Count);
                Assert.Equal(229.5m, offers[0].Lines.Sum(line => line.BaseCurrencyLineTotal));
                Assert.Equal(new DateOnly(2026, 11, 10), offers[0].DeliveryDate);
                Assert.Equal(10m, offers[0].Lines[0].Quantity);
                Assert.Equal(13m, offers[0].Lines[0].UnitPrice);
                Assert.Equal(1, offers[0].Lines[0].RfqLineNo);

                var (purchaseOrderId, purchaseOrderNo) =
                    await service.CreatePurchaseOrderFromSupplierQuotationAsync(
                        winningQuoteId, new DateOnly(2026, 11, 5), Actor);
                var purchaseOrder = await orders.FindByIdAsync(
                    CommercialDocSide.Purchase, purchaseOrderId);
                Assert.NotNull(purchaseOrder);
                Assert.Equal(CommercialDocKinds.PurchaseOrder, purchaseOrder!.DocKind);
                Assert.Equal(CommercialDocumentStatus.Draft, purchaseOrder.Status);
                Assert.Equal("SUP-92", purchaseOrder.PartyCode);
                Assert.Equal("USD", purchaseOrder.CurrencyCode);
                Assert.Equal(2, purchaseOrder.Lines.Count);
                Assert.Equal(13m, purchaseOrder.Lines[0].UnitPrice);
                Assert.Equal(255m, purchaseOrder.GrandTotal);
                Assert.StartsWith("PO-", purchaseOrderNo);

                var quoteLinks = await orders.GetLinksFromAsync(companyId, winningQuoteId);
                Assert.Contains(quoteLinks, link =>
                    link.TargetDocId == purchaseOrderId &&
                    link.TargetDocKind == CommercialDocKinds.PurchaseOrder);

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreatePurchaseOrderFromSupplierQuotationAsync(
                        winningQuoteId, new DateOnly(2026, 11, 6), Actor));
            }
            finally
            {
                cleanup();
            }
        }

        // ------------------------------------------------------------ B1 (purchase-cycle completion)

        private static void ExecSql(string connectionString, string sql)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        [Fact]
        public async Task B1_QcRequiredReceipt_DivertsToQuarantine_AndReleaseMovesAcceptedQty()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                ExecSql(connectionString, """
                    INSERT INTO items (item_id, company_id, code, name, unit1, is_stocked, quality_check_required, is_deleted)
                    VALUES (44, 'ORDER-GL', 'MAT-44', 'Item 44', 'PCS', 1, 1, 0);
                    INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, reserved_qty, average_cost, last_cost, is_deleted)
                    VALUES ('ORDER-GL', 1, 44, 0, 0, 10, 10, 0);
                    """);
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-B1-QC",
                        new CommercialLineDraft(44, "MAT-44", "Item 44", "PCS", 5m, 10m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(44, "MAT-44", "Item 44", "PCS", 5m, 10m) }, Actor, "DN-QC-1");

                // Q1: nothing sellable yet; all 5 sit in quarantine under a Draft inspection.
                Assert.Equal(0m, BalanceQty(connectionString, 44));
                Assert.Equal(5m, Scalar(connectionString, """
                    SELECT COALESCE(available_qty, 0) FROM item_stock_balances
                    WHERE company_id = 'ORDER-GL' AND item_id = 44
                      AND warehouse_id = (SELECT warehouse_id FROM warehouses WHERE company_id = 'ORDER-GL' AND is_quarantine = 1);
                    """));
                var inspectionId = Guid.Parse(ScalarText(connectionString,
                    $"SELECT inspection_id FROM quality_inspections WHERE ref_doc_no = '{receiptNo}';"));
                Assert.Equal("Draft", ScalarText(connectionString,
                    $"SELECT status FROM quality_inspections WHERE inspection_id = '{inspectionId}';"));
                // Q3: the delivery-note number is persisted on the receipt header.
                var receipt = await orders.FindByIdAsync(CommercialDocSide.Purchase, receiptId);
                Assert.Equal("DN-QC-1", receipt!.DeliveryNoteNo);

                // Existing QC release path: accept 4, reject 1 (stays in quarantine).
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var tx = connection.BeginTransaction();
                    ShouTech.Infrastructure.QualityGate.CompleteInTransaction(
                        connection, tx, "SQLite", CompanyCode, inspectionId,
                        acceptedQty: 4m, rejectedQty: 1m, disposition: "Quarantine",
                        inspector: Actor, notes: null, dateText: "2026-11-03");
                    tx.Commit();
                }
                Assert.Equal(4m, BalanceQty(connectionString, 44));
                Assert.Equal(1m, Scalar(connectionString, """
                    SELECT COALESCE(available_qty, 0) FROM item_stock_balances
                    WHERE company_id = 'ORDER-GL' AND item_id = 44
                      AND warehouse_id = (SELECT warehouse_id FROM warehouses WHERE company_id = 'ORDER-GL' AND is_quarantine = 1);
                    """));
            }
            finally { cleanup(); }
        }

        [Fact]
        public async Task B1_OverReceipt_ToleranceBlocksBeyondAndAllowsWithin()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-B1-TOL",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 10m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                // Default policy (none configured): any over-receipt is blocked (Q4 default 0).
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 2),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 11m, 12m) }, Actor));

                ExecSql(connectionString, """
                    INSERT INTO purchase_match_policies (company_code, is_enabled, receipt_over_tolerance_pct)
                    VALUES ('ORDER-GL', 0, 10);
                    """);
                // 11 = ordered x 1.10 is allowed...
                await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 11m, 12m) }, Actor);
                // ...one more unit exceeds the tolerance ceiling.
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 3),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 12m) }, Actor));
            }
            finally { cleanup(); }
        }

        [Fact]
        public async Task B1_StoredPercentages_AndDerivedStatus_Transitions()
        {
            var (service, orders, companyId, _, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-B1-PCT",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 10m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);

                await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 4m, 12m) }, Actor);
                var snap = await orders.FindByIdAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(40m, snap!.PerReceived);
                Assert.Equal(0m, snap.PerBilled);
                Assert.Equal("To Receive and Bill", snap.DerivedOrderStatus);

                await service.CreatePurchaseInvoiceAsync(companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 4m, 12m) }, Actor);
                await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 6m, 12m) }, Actor);
                snap = await orders.FindByIdAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(100m, snap!.PerReceived);
                Assert.Equal(40m, snap.PerBilled);
                Assert.Equal("To Bill", snap.DerivedOrderStatus);

                await service.CreatePurchaseInvoiceAsync(companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 6m, 12m) }, Actor);
                snap = await orders.FindByIdAsync(CommercialDocSide.Purchase, orderId);
                Assert.Equal(100m, snap!.PerBilled);
                Assert.Equal("Completed", snap.DerivedOrderStatus);
            }
            finally { cleanup(); }
        }

        [Fact]
        public async Task B1_CancelCascadesDraftChildren_BlockedByPosted_AndAmendCopies()
        {
            var (service, orders, companyId, _, cleanup) = await CreateAsync();
            try
            {
                // PRQ -> draft PO link: cancelling the PRQ cancels the draft PO in the same transaction (P6).
                var prqId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseRequisition, "PRQ-B1-1",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                var childPoId = await orders.CreateLinkedDraftAsync(
                    CommercialDocSide.Purchase,
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-B1-CHILD",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m),
                        partyId: 9, partyCode: "SUP-1"),
                    CommercialDocKinds.PurchaseRequisition, prqId, Actor);
                await service.CancelOrderAsync(CommercialDocSide.Purchase, prqId, Actor, reason: "Requisition withdrawn");
                Assert.Equal(CommercialDocumentStatus.Cancelled,
                    (await orders.FindByIdAsync(CommercialDocSide.Purchase, childPoId))!.Status);

                // Posted downstream blocks the cancel.
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-B1-CXL",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 12m) }, Actor);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    service.CancelOrderAsync(CommercialDocSide.Purchase, orderId, Actor, reason: "Cancellation requested"));

                // Amend: cancel a clean PO, amend it -> new linked draft copy.
                var order2Id = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-B1-AMD",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 7m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, order2Id, Actor);
                await service.CancelOrderAsync(CommercialDocSide.Purchase, order2Id, Actor, reason: "Order amendment");
                var (amendedId, _) = await service.AmendPurchaseOrderAsync(companyId, order2Id, new DateOnly(2026, 11, 5), Actor);
                var amended = await orders.FindByIdAsync(CommercialDocSide.Purchase, amendedId);
                Assert.Equal(CommercialDocumentStatus.Draft, amended!.Status);
                Assert.Equal(order2Id, amended.AmendedFromDocId);
                Assert.Equal(7m, amended.Lines[0].Qty);
                Assert.Equal(CommercialDocumentStatus.Cancelled,
                    (await orders.FindByIdAsync(CommercialDocSide.Purchase, order2Id))!.Status);
            }
            finally { cleanup(); }
        }

        [Fact]
        public async Task B1_ChainInvoice_DuplicateBillNo_RejectedWithPur1011()
        {
            var (service, orders, companyId, _, cleanup) = await CreateAsync();
            try
            {
                async Task<long> PostedPoWithReceipt(string docNo)
                {
                    var poId = await service.CreateOrderAsync(
                        Order(companyId, CommercialDocKinds.PurchaseOrder, docNo,
                            new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                            partyId: 9, partyCode: "SUP-1"), Actor);
                    await service.PostOrderAsync(CommercialDocSide.Purchase, poId, Actor);
                    await service.CreatePurchaseReceiptAsync(companyId, poId, new DateOnly(2026, 11, 2),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);
                    return poId;
                }

                var po1 = await PostedPoWithReceipt("PO-B1-BILL1");
                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, po1, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) },
                    Actor, "BILL-77", new DateOnly(2026, 10, 30));
                var invoice = await orders.FindByIdAsync(CommercialDocSide.Purchase, invoiceId);
                Assert.Equal("BILL-77", invoice!.ReferenceNo);
                Assert.Equal(new DateOnly(2026, 10, 30), invoice.BillDate);

                var po2 = await PostedPoWithReceipt("PO-B1-BILL2");
                var error = await Assert.ThrowsAsync<AppError>(() =>
                    service.CreatePurchaseInvoiceAsync(
                        companyId, po2, new DateOnly(2026, 11, 3),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) },
                        Actor, " bill-77 ", new DateOnly(2026, 10, 30)));
                Assert.Equal("PUR-1011", error.Code);
            }
            finally { cleanup(); }
        }

        [Fact]
        public async Task B1_ChainInvoice_WritesTaxTransactions()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                ExecSql(connectionString, """
                    INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted)
                    VALUES ('12050000-0000-4000-8000-000000000001', (SELECT company_id FROM companies WHERE company_code = 'ORDER-GL'), '1205', 'Input VAT', 'ASSET', 1, 1, 0);
                    INSERT INTO company_tax_settings (company_code, country_code, tax_enabled, tax_scheme)
                    VALUES ('ORDER-GL', 'SA', 1, 'VAT');
                    INSERT INTO company_tax_rules
                        (company_code, country_code, tax_code, tax_name, tax_type, tax_treatment,
                         rate, calculation_mode, is_recoverable, output_account_code, input_account_code,
                         effective_from, is_default, is_active)
                    VALUES ('ORDER-GL', 'SA', 'VAT15', 'Standard VAT', 'VAT', 'Standard',
                            15, 'Exclusive', 1, '2205', '1205', '2026-01-01', 1, 1);
                    """);
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-B1-TAX",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m, TaxRate: 15m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m, TaxRate: 15m) }, Actor);
                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m, TaxRate: 15m) }, Actor);

                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM tax_transactions WHERE source_doc_id = {invoiceId} AND tax_direction = 'INPUT';"));
                Assert.Equal(9m, Scalar(connectionString,
                    $"SELECT COALESCE(SUM(tax_amount), 0) FROM tax_transactions WHERE source_doc_id = {invoiceId};"));
                var gl = GlByAccount(connectionString, "PUR", invoiceId);
                Assert.Equal(9m, gl["1205"].Debit);
                Assert.Equal(69m, gl["2201"].Credit);
            }
            finally { cleanup(); }
        }

        [Fact]
        public async Task B1_RfqInvitations_FlipToQuoted_AndSplitAward()
        {
            var (service, orders, companyId, _, cleanup) = await CreateAsync();
            try
            {
                var rfq = new CommercialDocumentDraft(
                    companyId, CommercialDocKinds.RequestForQuotation, "RFQ-B1-01",
                    new DateOnly(2026, 11, 1), null, null, 1, "SAR", 1m, "B1 sourcing",
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 10m, 0m, SourceLineNo: 1),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 5m, 0m, SourceLineNo: 2)
                    },
                    ValidTill: new DateOnly(2026, 11, 15));
                var rfqId = await service.CreateOrderAsync(rfq, Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, rfqId, Actor);

                await service.InviteSuppliersToRfqAsync(companyId, rfqId,
                    new[] { (92L, (string?)"SUP-92", (string?)"Supplier 92") }, Actor);
                var invitations = await service.GetRfqInvitationsAsync(companyId, rfqId);
                Assert.Single(invitations);
                Assert.Equal("Invited", invitations[0].Status);

                var (quoteId, _) = await service.CreateSupplierQuotationFromRfqAsync(
                    rfqId, 92, "SUP-92", "Supplier 92", "Q-B1",
                    new DateOnly(2026, 11, 4), new DateOnly(2026, 11, 14), "USD", 0.9m,
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 10m, 13m, SourceLineNo: 1),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 5m, 25m, SourceLineNo: 2)
                    }, Actor, new DateOnly(2026, 11, 10), "Net 30");
                await service.PostOrderAsync(CommercialDocSide.Purchase, quoteId, Actor);
                invitations = await service.GetRfqInvitationsAsync(companyId, rfqId);
                Assert.Equal("Quoted", invitations[0].Status);
                Assert.NotNull(invitations[0].RespondedAt);

                // P2 split award: only line 1 -> the PO carries exactly that line.
                var (poId, _) = await service.CreatePurchaseOrderFromSupplierQuotationAsync(
                    quoteId, new DateOnly(2026, 11, 5), Actor, new[] { 1 });
                var po = await orders.FindByIdAsync(CommercialDocSide.Purchase, poId);
                Assert.Single(po!.Lines);
                Assert.Equal(42L, po.Lines[0].ItemId);
                Assert.Equal("USD", po.CurrencyCode);
                Assert.Equal("Net 30", po.PaymentTerms);
            }
            finally { cleanup(); }
        }

        [Fact]
        public async Task B1_PurchaseReturn_UnwindsMatch_AllowsReinvoicing_AndRewindRestores()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            var dbPath = connectionString.Replace("Data Source=", "", StringComparison.OrdinalIgnoreCase).Trim().TrimEnd(';');
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-B1-PRT",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                await service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);
                var (invoiceId, invoiceNo) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);
                Assert.Equal(5m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(matched_qty), 0) FROM purchase_receipt_invoice_matches;"));

                // Drive the manual PRT path (InvRepo) against the chain invoice.
                var settings = AppCfgSvc.Current;
                settings.ConnectionStrings["Default"] = new ConnectionStringSettings
                {
                    Provider = "SQLite",
                    ConnectionString = dbPath
                };
                settings.Database ??= new DatabaseSettings();
                settings.Database.DefaultProvider = "SQLite";
                AppState.SetCompany(CompanyCode, "Order GL Test", "Order GL Test");
                try
                {
                    long PostReturn(decimal qty, string creditRef)
                    {
                        var doc = new InvDoc
                        {
                            Kind = InvDocKind.PurchaseReturn,
                            DocNo = InvRepo.NextDocNo(InvDocKind.PurchaseReturn),
                            DocDate = new DateTime(2026, 11, 6),
                            PartyId = 9,
                            PartyCode = "SUP-1",
                            PartyName = "Test Party",
                            WarehouseId = 1,
                            CurrencyCode = "SAR",
                            ExchangeRate = 1m,
                            PaymentMethod = InvPaymentMethod.Credit,
                            OriginalDocId = invoiceId,
                            OriginalDocKind = InvDocKind.PurchaseInvoice,
                            OriginalDocNo = invoiceNo,
                            SupplierCreditNoteRef = creditRef,
                            Lines =
                            {
                                new InvLine
                                {
                                    LineNo = 1, ItemId = 42,
                                    ItemCode = "MAT-42", Description = "Item 42", Unit = "PCS",
                                    Qty = qty, UnitPrice = 12m, DiscountPct = 0m,
                                    TaxRate = 0m, WarehouseId = 1
                                }
                            }
                        };
                        InvRepo.SaveDraft(doc);
                        InvRepo.Post(doc.DocId, doc.Kind, Actor);
                        return doc.DocId;
                    }

                    var returnId = PostReturn(2m, "CN-SUP-9");
                    // I5: the PRT carries its OWN supplier credit-note reference.
                    Assert.Equal("CN-SUP-9", ScalarText(connectionString,
                        $"SELECT COALESCE(supplier_credit_note_ref, '') FROM purchase_documents WHERE doc_id = {returnId};"));
                    // I4: matched qty and stored per_billed unwind by the returned qty.
                    Assert.Equal(3m, Scalar(connectionString,
                        "SELECT COALESCE(SUM(matched_qty), 0) FROM purchase_receipt_invoice_matches;"));
                    Assert.Equal(60m, (await orders.FindByIdAsync(CommercialDocSide.Purchase, orderId))!.PerBilled);
                    Assert.Equal(1m, Scalar(connectionString,
                        $"SELECT COUNT(*) FROM purchase_return_match_unwinds WHERE return_doc_id = {returnId};"));

                    // A posted PRT reversal must reverse stock/AP, restore the
                    // exact receipt↔invoice matches, and remove the cancelled
                    // return from the PO's billed-progress calculation atomically.
                    var reversalId = InvRepo.ReversePostedInvoice(
                        returnId, InvDocKind.PurchaseReturn, "Supplier return entered in error", Actor);
                    var reversal = InvRepo.Load(reversalId, InvDocKind.PurchaseInvoice);
                    Assert.NotNull(reversal);
                    Assert.Equal(InvDocStatus.Posted, reversal.Status);
                    Assert.Equal(returnId, reversal.OriginalDocId);
                    Assert.True(InvRepo.HasCompletedReversal(returnId, InvDocKind.PurchaseReturn));
                    Assert.Equal("Cancelled", ScalarText(connectionString,
                        $"SELECT status FROM purchase_documents WHERE doc_id = {returnId};"));
                    Assert.Equal(5m, Scalar(connectionString,
                        "SELECT COALESCE(SUM(matched_qty), 0) FROM purchase_receipt_invoice_matches;"));
                    Assert.Equal(0m, Scalar(connectionString,
                        $"SELECT COUNT(*) FROM purchase_return_match_unwinds WHERE return_doc_id = {returnId};"));
                    Assert.Equal(100m, (await orders.FindByIdAsync(CommercialDocSide.Purchase, orderId))!.PerBilled);

                    // Return again and re-invoice the returned qty: succeeds only because of the unwind.
                    PostReturn(2m, "CN-SUP-10");
                    await service.CreatePurchaseInvoiceAsync(companyId, orderId, new DateOnly(2026, 11, 7),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);
                    Assert.Equal(5m, Scalar(connectionString,
                        "SELECT COALESCE(SUM(matched_qty), 0) FROM purchase_receipt_invoice_matches;"));
                    Assert.Equal(100m, (await orders.FindByIdAsync(CommercialDocSide.Purchase, orderId))!.PerBilled);
                }
                finally { AppState.ClearCompany(); }
            }
            finally { cleanup(); }
        }

        [Fact]
        public async Task OperationalOrderDraftEditAndPosting_RespectFiscalPeriod()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var outside = Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-OUTSIDE-PERIOD",
                    new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m))
                    with { DocDate = new DateOnly(2025, 5, 1) };
                var outsideError = await Assert.ThrowsAsync<AppError>(() =>
                    orders.CreateDraftAsync(CommercialDocSide.Purchase, outside, Actor));
                Assert.Equal(ErrorCodes.PeriodClosedPosting, outsideError.Code);

                var draft = Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-CLOSED-PERIOD",
                    new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m));
                var orderId = await service.CreateOrderAsync(draft, Actor);
                CloseFiscalPeriods(connectionString, companyId);

                var editError = await Assert.ThrowsAsync<AppError>(() =>
                    orders.UpdateDraftAsync(CommercialDocSide.Purchase, orderId,
                        draft with { DocDate = new DateOnly(2026, 10, 21) }, Actor));
                Assert.Equal(ErrorCodes.PeriodClosedPosting, editError.Code);

                var postError = await Assert.ThrowsAsync<AppError>(() =>
                    service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor));
                Assert.Equal(ErrorCodes.PeriodClosedPosting, postError.Code);
                Assert.Equal(CommercialDocumentStatus.Draft,
                    (await orders.FindByIdAsync(CommercialDocSide.Purchase, orderId))!.Status);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptCreationAfterPeriodClose_IsRejectedWithoutStockOrDocument()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-RCV-CLOSED",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                CloseFiscalPeriods(connectionString, companyId);

                var error = await Assert.ThrowsAsync<AppError>(() =>
                    service.CreatePurchaseReceiptAsync(companyId, orderId, new DateOnly(2026, 11, 2),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor));
                Assert.Equal(ErrorCodes.PeriodClosedPosting, error.Code);
                Assert.Equal(100m, BalanceQty(connectionString, 42));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind = 'RCV';"));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM item_stock_movements WHERE document_no LIKE 'RCV-%';"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptReturnAndReversalAfterPeriodClose_AreRejected()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-RCR-CLOSED",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);
                var quantityAfterReceipt = BalanceQty(connectionString, 42);
                CloseFiscalPeriods(connectionString, companyId);

                var returnError = await Assert.ThrowsAsync<AppError>(() =>
                    service.CreatePurchaseReceiptReturnAsync(companyId, receiptId, new DateOnly(2026, 11, 3),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 12m, SourceLineNo: 1) }, Actor));
                Assert.Equal(ErrorCodes.PeriodClosedPosting, returnError.Code);

                var reversalError = await Assert.ThrowsAsync<AppError>(() =>
                    service.ReversePurchaseReceiptDocumentAsync(companyId, receiptId,
                        "Closed-period reversal", Actor, new DateOnly(2026, 11, 4)));
                Assert.Equal(ErrorCodes.PeriodClosedPosting, reversalError.Code);

                Assert.Equal(quantityAfterReceipt, BalanceQty(connectionString, 42));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM purchase_documents WHERE doc_kind = 'RCR';"));
            }
            finally
            {
                cleanup();
            }
        }

        // ------------------------------------------------------------ fixture

        private static void CloseFiscalPeriods(string connectionString, Guid companyId)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE fiscal_periods SET status = 'CLOSED' WHERE company_id = $company;";
            command.Parameters.AddWithValue("$company", companyId.ToString("D"));
            Assert.True(command.ExecuteNonQuery() > 0);
        }

        private static CommercialDocumentDraft Order(
            Guid companyId, string kind, string docNo, CommercialLineDraft line,
            long partyId = 7, string partyCode = "CUST-1")
            => new(
                companyId, kind, docNo, new DateOnly(2026, 10, 20),
                partyId, "Test Party", 1, "SAR", 1m, null,
                new[] { line }, partyCode, new DateOnly(2026, 11, 1), null);

        private static CommercialDocumentDraft Order(
            Guid companyId, string kind, string docNo, CommercialLineDraft line1, CommercialLineDraft line2,
            long partyId = 7, string partyCode = "CUST-1")
            => new(
                companyId, kind, docNo, new DateOnly(2026, 10, 20),
                partyId, "Test Party", 1, "SAR", 1m, null,
                new[] { line1, line2 }, partyCode, new DateOnly(2026, 11, 1), null);

        private static decimal BalanceQty(string connectionString, long itemId)
            => Scalar(connectionString,
                $"SELECT COALESCE(available_qty, 0) FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = 1 AND item_id = {itemId};");

        private static decimal BalanceValue(string connectionString, long itemId)
            => Scalar(connectionString,
                $"SELECT COALESCE(stock_value, 0) FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = 1 AND item_id = {itemId};");

        private static decimal MovementCost(string connectionString, string docNo, long itemId)
            => Scalar(connectionString,
                $"SELECT COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id = '{CompanyCode}' AND document_no = '{docNo}' AND item_id = {itemId};");

        private static System.Collections.Generic.Dictionary<string, (decimal Debit, decimal Credit)> GlByAccount(
            string connectionString, string sourceType, long sourceId)
        {
            var result = new System.Collections.Generic.Dictionary<string, (decimal, decimal)>();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT a.account_code, COALESCE(SUM(l.debit), 0), COALESCE(SUM(l.credit), 0)
                FROM journal_entries e
                JOIN journal_entry_lines l ON l.journal_entry_id = e.journal_entry_id
                JOIN chart_of_accounts a ON a.account_id = l.account_id
                WHERE e.source_doc_type = $type AND e.source_doc_id = $source
                  AND e.status = 1 AND e.reversal_of_entry_id IS NULL
                GROUP BY a.account_code;
                """;
            cmd.Parameters.AddWithValue("$type", sourceType);
            cmd.Parameters.AddWithValue("$source", sourceId.ToString(System.Globalization.CultureInfo.InvariantCulture));
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                result[reader.GetString(0)] = (reader.GetDecimal(1), reader.GetDecimal(2));
            return result;
        }

        private static decimal Scalar(string connectionString, string sql)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToDecimal(cmd.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
        }

        private static System.Collections.Generic.Dictionary<string, (decimal Debit, decimal Credit)> JournalAccountsById(
            string connectionString, Guid journalId)
        {
            var rows = new System.Collections.Generic.Dictionary<string, (decimal Debit, decimal Credit)>();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT a.account_code, COALESCE(SUM(l.debit),0), COALESCE(SUM(l.credit),0)
                FROM journal_entries e
                JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id
                JOIN chart_of_accounts a ON a.account_id=l.account_id
                WHERE e.journal_entry_id=$id AND e.status=1
                GROUP BY a.account_code;
                """;
            command.Parameters.AddWithValue("$id", journalId.ToString("D"));
            using var reader = command.ExecuteReader();
            while (reader.Read())
                rows[reader.GetString(0)] = (reader.GetDecimal(1), reader.GetDecimal(2));
            return rows;
        }

        private static void SeedShipperParty(string connectionString)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO parties (id, company_id, kind, code, name_en, credit_limit, is_active, is_deleted, created_by, ledger_id)
                VALUES ($id, $company, 'S', 'SHIP-1', 'Shipper One', 0, 1, 0, $actor, 10);
                """;
            cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
            cmd.Parameters.AddWithValue("$company", CompanyCode);
            cmd.Parameters.AddWithValue("$actor", Actor);
            cmd.ExecuteNonQuery();
        }

        private static async Task SellOneUnitAsync(string connectionString, string docNo, string date)
        {
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            StockValuationEngine.Apply(connection, transaction, "SQLite",
                new StockMovementRequest(CompanyCode, 1, 42, date, "SAL",
                    docNo, QtyIn: 0m, QtyOut: 1m));
            await transaction.CommitAsync();
        }

        [Fact]
        public async Task PurchaseLandedCost_PostAndReverse_RevaluesRemainingStockAndConsumedCost()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-LC-9101",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);

                // Consume one unit after receipt. The landed-cost voucher
                // must capitalize the two units still attributable to the
                // receipt and recognize the consumed third in COGS.
                await using (var connection = new SqliteConnection(connectionString))
                {
                    await connection.OpenAsync();
                    await using var transaction = await connection.BeginTransactionAsync();
                    StockValuationEngine.Apply(connection, transaction, "SQLite",
                        new StockMovementRequest(CompanyCode, 1, 42, "2026-11-03", "SAL",
                            "SAL-LC-9101", QtyIn: 0m, QtyOut: 1m));
                    await transaction.CommitAsync();
                }

                var quantityBefore = BalanceQty(connectionString, 42);
                var valueBefore = BalanceValue(connectionString, 42);
                var landedCosts = new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository("SQLite", connectionString), _ => true);
                var landedCostId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9101", new DateOnly(2026, 11, 3),
                    "SAR", 1m,
                    new[]
                    {
                        new PurchaseLandedCostChargeDraft(
                            "FREIGHT", "Inbound freight", 20m, LandedCostAllocationBases.ByValue)
                    },
                    Actor);

                var journalId = await landedCosts.PostAsync(companyId, landedCostId, Actor);
                var posted = (await landedCosts.ListAsync(companyId, "LC-9101")).Single();
                Assert.Equal("Posted", posted.Status);
                Assert.Equal(journalId, posted.JournalEntryId);
                Assert.Equal(quantityBefore, BalanceQty(connectionString, 42));
                Assert.Equal(56m, MovementCost(connectionString, receiptNo, 42));
                Assert.True(BalanceValue(connectionString, 42) > valueBefore);

                static Dictionary<string, (decimal Debit, decimal Credit)> JournalAccounts(
                    string connectionString, Guid journalId)
                {
                    var rows = new Dictionary<string, (decimal Debit, decimal Credit)>();
                    using var connection = new SqliteConnection(connectionString);
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        SELECT a.account_code, COALESCE(SUM(l.debit),0), COALESCE(SUM(l.credit),0)
                        FROM journal_entries e
                        JOIN journal_entry_lines l ON l.journal_entry_id=e.journal_entry_id
                        JOIN chart_of_accounts a ON a.account_id=l.account_id
                        WHERE e.journal_entry_id=$id AND e.status=1
                        GROUP BY a.account_code;
                        """;
                    command.Parameters.AddWithValue("$id", journalId.ToString("D"));
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                        rows[reader.GetString(0)] = (reader.GetDecimal(1), reader.GetDecimal(2));
                    return rows;
                }

                var postedGl = JournalAccounts(connectionString, journalId);
                Assert.Equal(20m, postedGl.Values.Sum(x => x.Credit));
                Assert.Equal(20m, postedGl.Values.Sum(x => x.Debit));
                Assert.True(postedGl["1203"].Debit > 0m);
                Assert.True(postedGl["401"].Debit > 0m);
                Assert.Equal(20m, postedGl["2201"].Credit);

                var reversalJournalId = await landedCosts.ReverseAsync(
                    companyId, landedCostId, "LC-REV-9101",
                    new DateOnly(2026, 11, 4), "Reverse landed-cost test", Actor);
                var reversed = (await landedCosts.ListAsync(companyId, "LC-9101")).Single();
                Assert.Equal("Cancelled", reversed.Status);
                Assert.NotNull(reversed.ReversalId);
                Assert.Equal(quantityBefore, BalanceQty(connectionString, 42));
                Assert.Equal(valueBefore, BalanceValue(connectionString, 42));
                Assert.Equal(36m, MovementCost(connectionString, receiptNo, 42));

                var reversalGl = JournalAccounts(connectionString, reversalJournalId);
                Assert.Equal(20m, reversalGl.Values.Sum(x => x.Debit));
                Assert.Equal(20m, reversalGl.Values.Sum(x => x.Credit));
                Assert.Equal(20m, reversalGl["2201"].Debit);
                Assert.True(reversalGl["1203"].Credit > 0m);
                Assert.True(reversalGl["401"].Credit > 0m);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseLandedCost_PerChargePayee_CreditsPayeeLedgerNotSupplier()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                SeedShipperParty(connectionString);
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-LC-9201",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);

                var landedCosts = new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository("SQLite", connectionString), _ => true);
                var landedCostId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9201", new DateOnly(2026, 11, 3),
                    "SAR", 1m,
                    new[]
                    {
                        new PurchaseLandedCostChargeDraft(
                            "FREIGHT", "Inbound freight payable to shipper", 20m, LandedCostAllocationBases.ByValue,
                            PayeePartyId: 10)
                    },
                    Actor);
                var journalId = await landedCosts.PostAsync(companyId, landedCostId, Actor);

                // GL credit stays on AP control; the subledger credit goes
                // to the charge payee (shipper, party 10), NOT the supplier.
                var gl = JournalAccountsById(connectionString, journalId);
                Assert.Equal(20m, gl["2201"].Credit);
                Assert.Equal(20m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(credit), 0) FROM party_ledger WHERE doc_kind = 'LND' AND party_id = 10;"));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'LND' AND party_id = 9;"));

                // Reversal mirrors to the same payee.
                await landedCosts.ReverseAsync(companyId, landedCostId, "LC-REV-9201",
                    new DateOnly(2026, 11, 4), "Reverse payee test", Actor);
                Assert.Equal(20m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(debit), 0) FROM party_ledger WHERE doc_kind = 'LND-REV' AND party_id = 10;"));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM party_ledger WHERE doc_kind = 'LND-REV' AND party_id = 9;"));
            }
            finally
            {
                cleanup();
            }
        }

        private static async Task<long> PostCarrierFreightInvoiceAsync(
            string connectionString, Guid companyId, string docNo, decimal amount)
        {
            // A posted carrier freight invoice at the data layer the
            // landed-cost voucher sees: purchase_documents row + its posted
            // journal (Dr Freight-in 404 / Cr AP 2201) + the carrier's
            // party-ledger credit. The liability lives HERE; a linked
            // landed-cost charge must never create it a second time.
            await using var connection = new SqliteConnection(connectionString);
            await connection.OpenAsync();
            await using var transaction = await connection.BeginTransactionAsync();
            long docId;
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = (SqliteTransaction)transaction;
                insert.CommandText = """
                    INSERT INTO purchase_documents
                        (company_id, doc_kind, doc_no, doc_date, party_id, party_name,
                         currency_code, exchange_rate, subtotal, grand_total, status, created_by)
                    VALUES ($company, 'PUR', $no, '2026-11-02', 10, 'Shipper One',
                            'SAR', 1, $amount, $amount, 'Posted', $actor);
                    SELECT last_insert_rowid();
                    """;
                insert.Parameters.AddWithValue("$company", companyId.ToString("D"));
                insert.Parameters.AddWithValue("$no", docNo);
                insert.Parameters.AddWithValue("$amount", amount);
                insert.Parameters.AddWithValue("$actor", Actor);
                docId = Convert.ToInt64(insert.ExecuteScalar());
            }
            var gl = GlPosting.PostInTransaction(connection, transaction, "SQLite",
                new GlDocumentRequest(companyId, new DateOnly(2026, 11, 2),
                    $"Purchase invoice {docNo}", "PUR",
                    docId.ToString(System.Globalization.CultureInfo.InvariantCulture), docNo,
                    "SAR", 1m,
                    new[]
                    {
                        new GlLineRequest("404", amount, 0m),
                        new GlLineRequest("2201", 0m, amount)
                    }),
                Actor);
            PartyLedger.WriteEntry(connection, transaction, "SQLite", CompanyCode, "S", 10,
                "PUR", docId, docNo, "2026-11-02", 0m, amount, "SAR",
                $"Freight invoice {docNo}", gl.JournalEntryId.ToString("D"), 1m, 0m, amount);
            await transaction.CommitAsync();
            return docId;
        }

        private static async Task<(long ReceiptId, string ReceiptNo)> CreateGoodsReceiptAsync(
            OrderService service, Guid companyId, string suffix)
        {
            var orderId = await service.CreateOrderAsync(
                Order(companyId, CommercialDocKinds.PurchaseOrder, $"PO-LC-{suffix}",
                    new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m),
                    partyId: 9, partyCode: "SUP-1"), Actor);
            await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
            return await service.CreatePurchaseReceiptAsync(
                companyId, orderId, new DateOnly(2026, 11, 2),
                new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
        }

        private static PurchaseLandedCostChargeDraft LinkedFreightCharge(long freightDocumentId, decimal amount)
            => new("FREIGHT", "Freight already invoiced by carrier", amount,
                LandedCostAllocationBases.ByValue,
                CreditMode: LandedCostCreditModes.Linked, LinkedDocumentId: freightDocumentId);

        [Fact]
        public async Task PurchaseLandedCost_LinkedCharge_ReclassesExpenseWithoutDuplicatingLiability()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                SeedShipperParty(connectionString);
                var (receiptId, _) = await CreateGoodsReceiptAsync(service, companyId, "9211");
                await SellOneUnitAsync(connectionString, "SAL-LC-9211", "2026-11-03");
                var freightId = await PostCarrierFreightInvoiceAsync(connectionString, companyId, "PIN-FRT-9211", 500m);
                Assert.Equal(500m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(credit) - SUM(debit), 0) FROM party_ledger WHERE party_id = 10;"));

                var landedCosts = new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository("SQLite", connectionString), _ => true);
                var landedCostId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9211", new DateOnly(2026, 11, 3),
                    "SAR", 1m, new[] { LinkedFreightCharge(freightId, 500m) }, Actor);

                // The charge stored the document's supplier as payee and the
                // account resolved from the document's own journal (404).
                Assert.Equal(10m, Scalar(connectionString,
                    $"SELECT payee_party_id FROM purchase_landed_cost_charges WHERE landed_cost_id = '{landedCostId:D}';"));
                Assert.Equal("404", ScalarText(connectionString,
                    $"SELECT linked_account_code FROM purchase_landed_cost_charges WHERE landed_cost_id = '{landedCostId:D}';"));

                var journalId = await landedCosts.PostAsync(companyId, landedCostId, Actor);
                var gl = JournalAccountsById(connectionString, journalId);
                // Reclass: the 500 leaves Freight-in and lands in the
                // inventory/consumed split. NO new AP credit at all.
                Assert.False(gl.ContainsKey("2201"));
                Assert.Equal(500m, gl["404"].Credit);
                Assert.Equal(333.3333m, gl["1203"].Debit);
                Assert.Equal(166.6667m, gl["401"].Debit);

                // Carrier balance UNCHANGED; no landed-cost party rows exist.
                Assert.Equal(500m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(credit) - SUM(debit), 0) FROM party_ledger WHERE party_id = 10;"));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM party_ledger WHERE doc_kind IN ('LND', 'LND-REV');"));

                // The consumed document is no longer offered for linking.
                var linkable = await landedCosts.ListLinkableDocumentsAsync(companyId);
                Assert.DoesNotContain(linkable, x => x.DocumentId == freightId);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseLandedCost_LinkedDocument_CannotBeConsumedTwice()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                SeedShipperParty(connectionString);
                var (receiptId, _) = await CreateGoodsReceiptAsync(service, companyId, "9212");
                var freightId = await PostCarrierFreightInvoiceAsync(connectionString, companyId, "PIN-FRT-9212", 500m);

                var landedCosts = new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository("SQLite", connectionString), _ => true);
                var firstId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9212-A", new DateOnly(2026, 11, 3),
                    "SAR", 1m, new[] { LinkedFreightCharge(freightId, 500m) }, Actor);
                // A second draft may be created while the first is unposted…
                var secondId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9212-B", new DateOnly(2026, 11, 3),
                    "SAR", 1m, new[] { LinkedFreightCharge(freightId, 500m) }, Actor);

                await landedCosts.PostAsync(companyId, firstId, Actor);

                // …but posting it after the first consumed the document is
                // rejected with the catalogued duplicate-link error…
                var postError = await Assert.ThrowsAsync<AppError>(() =>
                    landedCosts.PostAsync(companyId, secondId, Actor));
                Assert.Equal(ErrorCodes.LandedCostDocumentAlreadyLinked, postError.Code);

                // …and so is creating a fresh draft against the consumed doc.
                var draftError = await Assert.ThrowsAsync<AppError>(() => landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9212-C", new DateOnly(2026, 11, 3),
                    "SAR", 1m, new[] { LinkedFreightCharge(freightId, 500m) }, Actor));
                Assert.Equal(ErrorCodes.LandedCostDocumentAlreadyLinked, draftError.Code);

                // Exactly one liability ever existed: the carrier's 500.
                Assert.Equal(500m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(credit) - SUM(debit), 0) FROM party_ledger WHERE party_id = 10;"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseLandedCost_LinkedReversal_RestoresExpenseExactlyAndFreesLink()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                SeedShipperParty(connectionString);
                var (receiptId, receiptNo) = await CreateGoodsReceiptAsync(service, companyId, "9213");
                await SellOneUnitAsync(connectionString, "SAL-LC-9213", "2026-11-03");
                var freightId = await PostCarrierFreightInvoiceAsync(connectionString, companyId, "PIN-FRT-9213", 500m);

                var landedCosts = new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository("SQLite", connectionString), _ => true);
                var landedCostId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9213", new DateOnly(2026, 11, 3),
                    "SAR", 1m, new[] { LinkedFreightCharge(freightId, 500m) }, Actor);
                await landedCosts.PostAsync(companyId, landedCostId, Actor);
                Assert.Equal(536m, MovementCost(connectionString, receiptNo, 42));

                var reversalJournalId = await landedCosts.ReverseAsync(
                    companyId, landedCostId, "LC-REV-9213",
                    new DateOnly(2026, 11, 4), "Reverse linked landed cost", Actor);
                var reversalGl = JournalAccountsById(connectionString, reversalJournalId);
                // The reclass unwinds exactly: Freight-in is debited back,
                // valuation returns to the receipt's original cost, and the
                // linked document itself is never touched.
                Assert.Equal(500m, reversalGl["404"].Debit);
                Assert.Equal(333.3333m, reversalGl["1203"].Credit);
                Assert.Equal(166.6667m, reversalGl["401"].Credit);
                Assert.Equal(36m, MovementCost(connectionString, receiptNo, 42));
                Assert.Equal(500m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(credit) - SUM(debit), 0) FROM party_ledger WHERE party_id = 10;"));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM party_ledger WHERE doc_kind IN ('LND', 'LND-REV');"));

                // The link is released: the document can be consumed again.
                var linkable = await landedCosts.ListLinkableDocumentsAsync(companyId);
                Assert.Contains(linkable, x => x.DocumentId == freightId);
                var relinkedId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9213-B", new DateOnly(2026, 11, 5),
                    "SAR", 1m, new[] { LinkedFreightCharge(freightId, 500m) }, Actor);
                var relinkedJournal = await landedCosts.PostAsync(companyId, relinkedId, Actor);
                Assert.Equal(500m, JournalAccountsById(connectionString, relinkedJournal)["404"].Credit);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseLandedCost_WeightBasis_AllocatesFromItemCardWeights()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var command = connection.CreateCommand();
                    command.CommandText = """
                        UPDATE items SET weight_net = 5 WHERE item_id = 42;
                        UPDATE items SET weight_net = 30 WHERE item_id = 43;
                        """;
                    command.ExecuteNonQuery();
                }
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-LC-9214",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 10m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 1m, 30m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 10m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 1m, 30m)
                    }, Actor);

                var landedCosts = new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository("SQLite", connectionString), _ => true);
                var landedCostId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9214", new DateOnly(2026, 11, 3),
                    "SAR", 1m,
                    new[]
                    {
                        new PurchaseLandedCostChargeDraft(
                            "FREIGHT", "Freight by weight", 90m, LandedCostAllocationBases.ByWeight)
                    },
                    Actor);
                // Line weights: 42 -> 2 x 5 = 10; 43 -> 1 x 30 = 30 (of 40).
                Assert.Equal(22.5m, Scalar(connectionString,
                    $"SELECT allocated_base_amount FROM purchase_landed_cost_allocations WHERE landed_cost_id = '{landedCostId:D}' AND item_id = 42;"));
                Assert.Equal(67.5m, Scalar(connectionString,
                    $"SELECT allocated_base_amount FROM purchase_landed_cost_allocations WHERE landed_cost_id = '{landedCostId:D}' AND item_id = 43;"));
                await landedCosts.PostAsync(companyId, landedCostId, Actor);
                Assert.Equal(42.5m, MovementCost(connectionString, receiptNo, 42));
                Assert.Equal(97.5m, MovementCost(connectionString, receiptNo, 43));
            }
            finally
            {
                cleanup();
            }
        }


        [Fact]
        public async Task PurchaseLandedCost_ReversalAfterAdditionalConsumption_ReplaysStoredSplitExactly()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-LC-9204",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
                await SellOneUnitAsync(connectionString, "SAL-LC-9204-A", "2026-11-03");

                var landedCosts = new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository("SQLite", connectionString), _ => true);
                var landedCostId = await landedCosts.CreateDraftAsync(
                    companyId, new[] { new PurchaseLandedCostReceiptSelection(receiptId) }, "LC-9204", new DateOnly(2026, 11, 3),
                    "SAR", 1m,
                    new[]
                    {
                        new PurchaseLandedCostChargeDraft(
                            "FREIGHT", "Inbound freight", 20m, LandedCostAllocationBases.ByValue)
                    },
                    Actor);
                var journalId = await landedCosts.PostAsync(companyId, landedCostId, Actor);
                var postedGl = JournalAccountsById(connectionString, journalId);
                Assert.Equal(13.3333m, postedGl["1203"].Debit);
                Assert.Equal(6.6667m, postedGl["401"].Debit);

                // The split is stored on the allocations at post time (L3).
                Assert.Equal(13.3333m, Scalar(connectionString,
                    $"SELECT inventory_amount FROM purchase_landed_cost_allocations WHERE landed_cost_id = '{landedCostId:D}';"));
                Assert.Equal(6.6667m, Scalar(connectionString,
                    $"SELECT consumed_amount FROM purchase_landed_cost_allocations WHERE landed_cost_id = '{landedCostId:D}';"));

                // Consume ANOTHER unit after posting. A recomputed split
                // would now be 6.6667 / 13.3333; the stored split must be
                // replayed instead, mirroring the original journal exactly.
                await SellOneUnitAsync(connectionString, "SAL-LC-9204-B", "2026-11-04");

                var reversalJournalId = await landedCosts.ReverseAsync(
                    companyId, landedCostId, "LC-REV-9204",
                    new DateOnly(2026, 11, 5), "Reverse after further consumption", Actor);
                var reversalGl = JournalAccountsById(connectionString, reversalJournalId);
                Assert.Equal(postedGl["1203"].Debit, reversalGl["1203"].Credit);
                Assert.Equal(postedGl["401"].Debit, reversalGl["401"].Credit);
                Assert.Equal(20m, reversalGl["2201"].Debit);
                Assert.Equal(36m, MovementCost(connectionString, receiptNo, 42));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseLandedCost_MultiReceiptVoucher_AllocatesAcrossReceiptsWithLineExclusion()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderA = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-LC-9205A",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 10m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 1m, 30m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderA, Actor);
                var (receiptA, receiptANo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderA, new DateOnly(2026, 11, 2),
                    new[]
                    {
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 10m),
                        new CommercialLineDraft(43, "MAT-43", "Item 43", "PCS", 1m, 30m)
                    }, Actor);

                var orderB = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-LC-9205B",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 10m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderB, Actor);
                var (receiptB, receiptBNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderB, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 10m) }, Actor);

                var line42A = (long)Scalar(connectionString,
                    $"SELECT line_id FROM purchase_document_lines WHERE doc_id = {receiptA} AND item_id = 42;");
                var line42B = (long)Scalar(connectionString,
                    $"SELECT line_id FROM purchase_document_lines WHERE doc_id = {receiptB} AND item_id = 42;");

                var landedCosts = new PurchaseLandedCostService(
                    new PurchaseLandedCostRepository("SQLite", connectionString), _ => true);

                // Excluding every line of a receipt is a catalogued error.
                var excluded = await Assert.ThrowsAsync<AppError>(() => landedCosts.CreateDraftAsync(
                    companyId,
                    new[]
                    {
                        new PurchaseLandedCostReceiptSelection(receiptA, new[] { line42A }),
                        new PurchaseLandedCostReceiptSelection(receiptB, Array.Empty<long>())
                    },
                    "LC-9205-X", new DateOnly(2026, 11, 3), "SAR", 1m,
                    new[]
                    {
                        new PurchaseLandedCostChargeDraft(
                            "FREIGHT", "Inbound freight", 10m, LandedCostAllocationBases.ByValue)
                    },
                    Actor));
                Assert.Equal(ErrorCodes.LandedCostReceiptSelectionInvalid, excluded.Code);

                // Receipt A's item-43 line is excluded; the charge is
                // distributed by value over A-42 (20) and B-42 (30) only.
                var landedCostId = await landedCosts.CreateDraftAsync(
                    companyId,
                    new[]
                    {
                        new PurchaseLandedCostReceiptSelection(receiptA, new[] { line42A }),
                        new PurchaseLandedCostReceiptSelection(receiptB)
                    },
                    "LC-9205", new DateOnly(2026, 11, 3), "SAR", 1m,
                    new[]
                    {
                        new PurchaseLandedCostChargeDraft(
                            "FREIGHT", "Inbound freight", 10m, LandedCostAllocationBases.ByValue)
                    },
                    Actor);
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_landed_cost_receipts WHERE landed_cost_id = '{landedCostId:D}';"));
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_landed_cost_allocations WHERE landed_cost_id = '{landedCostId:D}';"));
                Assert.Equal(4m, Scalar(connectionString,
                    $"SELECT allocated_base_amount FROM purchase_landed_cost_allocations WHERE landed_cost_id = '{landedCostId:D}' AND receipt_doc_id = {receiptA};"));
                Assert.Equal(6m, Scalar(connectionString,
                    $"SELECT allocated_base_amount FROM purchase_landed_cost_allocations WHERE landed_cost_id = '{landedCostId:D}' AND receipt_doc_id = {receiptB};"));

                var journalId = await landedCosts.PostAsync(companyId, landedCostId, Actor);
                var gl = JournalAccountsById(connectionString, journalId);
                Assert.Equal(10m, gl["2201"].Credit);
                Assert.Equal(24m, MovementCost(connectionString, receiptANo, 42));
                Assert.Equal(36m, MovementCost(connectionString, receiptBNo, 42));
                // The excluded line keeps its original receipt cost.
                Assert.Equal(30m, MovementCost(connectionString, receiptANo, 43));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseInvoice_PriceVariance_PostsToDedicatedPpvAccount()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-LC-9206",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 12m) }, Actor);

                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 13m) }, Actor);

                var gl = GlByAccount(connectionString, "PUR", invoiceId);
                Assert.Equal(24m, gl["2203"].Debit);
                Assert.Equal(2m, gl["415"].Debit);
                Assert.False(gl.ContainsKey("402"));
                Assert.Equal(26m, gl["2201"].Credit);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptReversal_LegalHoldBlocks_ThenReversesAtReversalDateNotBackdated()
        {
            var (service, orders, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-P1-REV",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m) }, Actor);
                Assert.Equal(103m, BalanceQty(connectionString, 42));

                void Exec(string sql)
                {
                    using var connection = new SqliteConnection(connectionString);
                    connection.Open();
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }
                Exec($"""
                    INSERT INTO doc_archive_state
                        (archive_id, company_id, subject_table, subject_key, doc_kind, doc_no, legal_hold, hold_reason, hold_by)
                    VALUES ('{Guid.NewGuid():D}', '{CompanyCode}', 'purchase_documents', '{receiptId}', 'RCV', '{receiptNo}', 1, 'Audit', '{Actor}');
                    """);
                var held = await Assert.ThrowsAsync<AppError>(() =>
                    service.ReversePurchaseReceiptDocumentAsync(
                        companyId, receiptId, "Undo receipt", Actor, new DateOnly(2026, 11, 10)));
                Assert.Equal(ErrorCodes.LegalHoldBlocksMutation, held.Code);
                Assert.Equal(CommercialDocumentStatus.Posted,
                    (await orders.FindByIdAsync(CommercialDocSide.Purchase, receiptId))!.Status);
                Assert.Equal(103m, BalanceQty(connectionString, 42));

                // Release the hold and close November: a December reversal
                // must post in December, never backdate into November.
                Exec("DELETE FROM doc_archive_state;");
                Exec("UPDATE fiscal_periods SET status = 'CLOSED' WHERE period_number = 11;");
                await service.ReversePurchaseReceiptDocumentAsync(
                    companyId, receiptId, "Undo receipt", Actor, new DateOnly(2026, 12, 5));
                Assert.Equal(100m, BalanceQty(connectionString, 42));
                Assert.Equal("2026-12-05", ScalarText(connectionString,
                    $"SELECT movement_date FROM item_stock_movements WHERE document_no = '{receiptNo}-REV';"));
                // Two December entries, none backdated into closed
                // November: the compensating reversal of the receipt
                // entry plus the valuation-variance entry (the reversal
                // issue leaves at the moving-average rate, not the
                // receipt's 12, so GL inventory needs the difference
                // posted to Purchase Returns to track stock value).
                Assert.Equal(2m, Scalar(connectionString, """
                    SELECT COUNT(*) FROM journal_entries
                    WHERE entry_date = '2026-12-05' AND status = 1;
                    """));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseReceiptReversal_BatchSerialIdentityExact_OtherReceiptUntouched()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var cmd = connection.CreateCommand();
                    cmd.CommandText = "UPDATE items SET has_batch = 1, has_serial = 1 WHERE item_id = 42; DELETE FROM item_stock_balances WHERE item_id = 42;";
                    cmd.ExecuteNonQuery();
                }
                CommercialLineDraft Tracked(string batch, string serial) => new(
                    42, "MAT-42", "Item 42", "PCS", 1m, 12m,
                    BatchAllocations: new[] { new CommercialBatchAllocationDraft(batch, 1m) },
                    Serials: new[] { new CommercialSerialSelectionDraft(serial, batch) });
                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-P1-TRACK",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, receiptNo) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { Tracked("B-1", "SN-1"), Tracked("B-2", "SN-2") }, Actor);
                await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { Tracked("B-3", "SN-3") }, Actor);

                await service.ReversePurchaseReceiptDocumentAsync(
                    companyId, receiptId, "Undo receipt", Actor, new DateOnly(2026, 11, 10));

                Assert.Equal(1m, BalanceQty(connectionString, 42));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(bb.qty_on_hand), 0) FROM stock_batch_balances bb JOIN stock_batches b ON b.batch_id = bb.batch_id WHERE b.batch_no IN ('B-1', 'B-2');"));
                Assert.Equal(1m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(bb.qty_on_hand), 0) FROM stock_batch_balances bb JOIN stock_batches b ON b.batch_id = bb.batch_id WHERE b.batch_no = 'B-3';"));
                Assert.Equal(2m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM stock_serials WHERE serial_no IN ('SN-1', 'SN-2') AND status = 'Delivered';"));
                Assert.Equal(1m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM stock_serials WHERE serial_no = 'SN-3' AND status = 'InStock';"));
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT COUNT(DISTINCT a.serial_id) FROM stock_movement_allocations a JOIN item_stock_movements m ON m.stock_movement_id = a.stock_movement_id WHERE m.document_no = '{receiptNo}-REV' AND a.qty < 0;"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task ThreeWayMatch_HeaderDiscountExtra_AgreedTermsPass_SupplierExtraBeyondPoBlocks()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var policy = connection.CreateCommand();
                    policy.CommandText = """
                        INSERT INTO purchase_match_policies
                            (company_code, is_enabled, require_receipt_match,
                             price_warning_percent, price_block_percent,
                             tax_warning_percent, tax_block_percent,
                             base_variance_warning_amount, base_variance_block_amount,
                             policy_version, created_by, updated_by)
                        VALUES ($company, 1, 1, 1, 5, 1, 5, 0.5, 1, 1, $actor, $actor)
                        """;
                    policy.Parameters.AddWithValue("$company", CompanyCode);
                    policy.Parameters.AddWithValue("$actor", Actor);
                    policy.ExecuteNonQuery();
                }

                // PO: 5 x 12 = 60, header discount 6, header extra 3 -> net 57.
                var orderId = await service.CreateOrderAsync(
                    new CommercialDocumentDraft(
                        companyId, CommercialDocKinds.PurchaseOrder, "PO-P1-MATCH",
                        new DateOnly(2026, 10, 20), 9, "Test Party", 1, "SAR", 1m, null,
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) },
                        "SUP-1", new DateOnly(2026, 11, 1), null,
                        DiscountAmount: 6m, ExtraAmount: 3m), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);
                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);

                // Header terms are allocated at RECEIPT: stored on the
                // receipt, folded into stock value (57, not 60) and
                // GRNI, so the invoice clears GRNI exactly.
                Assert.Equal(6m, Scalar(connectionString,
                    "SELECT discount_amount FROM purchase_documents WHERE doc_kind = 'RCV';"));
                Assert.Equal(3m, Scalar(connectionString,
                    "SELECT extra_amount FROM purchase_documents WHERE doc_kind = 'RCV';"));
                // Seeded balance is 1000 (100 x 10); the receipt adds
                // its NET 57, not the gross 60.
                Assert.Equal(1057m, Scalar(connectionString,
                    $"SELECT stock_value FROM item_stock_balances WHERE company_id = '{CompanyCode}' AND warehouse_id = 1 AND item_id = 42;"));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE a.account_code = '2203';"));
                Assert.Equal(6m, Scalar(connectionString,
                    $"SELECT discount_amount FROM purchase_documents WHERE doc_id = {invoiceId};"));
                Assert.Equal(3m, Scalar(connectionString,
                    $"SELECT extra_amount FROM purchase_documents WHERE doc_id = {invoiceId};"));
                // Agreed header terms are not a variance: net 57 vs expected 57.
                Assert.Equal("Pass", ScalarText(connectionString,
                    $"SELECT decision FROM purchase_match_evaluations WHERE company_code = '{CompanyCode}' AND invoice_doc_id = {invoiceId} ORDER BY evaluation_version DESC LIMIT 1;"));

                // Supplier extra beyond the PO terms (13 vs agreed 3) on
                // a legacy invoice with receipt matches but no prior
                // evaluation: on-demand evaluation counts the extra 10
                // as variance and blocks.
                long legacyId;
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var insert = connection.CreateCommand();
                    insert.CommandText = $"""
                        INSERT INTO purchase_documents
                            (company_id, doc_kind, doc_no, doc_date, party_id, party_name, warehouse_id,
                             currency_code, exchange_rate, subtotal, discount_amount, tax_amount,
                             grand_total, paid_amount, status, extra_amount, party_code)
                        SELECT company_id, doc_kind, doc_no || '-LEGACY', doc_date, party_id, party_name, warehouse_id,
                               currency_code, exchange_rate, subtotal, discount_amount, tax_amount,
                               67, 0, status, 13, party_code
                        FROM purchase_documents WHERE doc_id = {invoiceId};
                        SELECT last_insert_rowid();
                        """;
                    legacyId = Convert.ToInt64(insert.ExecuteScalar());
                    using var match = connection.CreateCommand();
                    match.CommandText = $"""
                        INSERT INTO purchase_receipt_invoice_matches
                        SELECT '{Guid.NewGuid():D}', company_id, purchase_order_id, receipt_doc_id, receipt_line_id,
                               {legacyId}, invoice_line_id + 1000, item_id, matched_qty, receipt_unit_cost,
                               receipt_exchange_rate, invoice_unit_cost, invoice_exchange_rate, receipt_base_amount,
                               invoice_base_amount, variance_base_amount, created_by, created_at
                        FROM purchase_receipt_invoice_matches WHERE invoice_doc_id = {invoiceId};
                        """;
                    match.ExecuteNonQuery();
                }
                var reevaluated = await new PurchaseMatchPolicyRepository("SQLite", connectionString)
                    .ReevaluateLatestAsync(CompanyCode, legacyId, "reviewer-02");
                Assert.Equal("Blocked", reevaluated.Decision);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PartialReceipts_HeaderTermsCumulativeRounding_SumsToPoTotal()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                // PO 3 x 10 = 30, header discount 0.05, extra 0.04.
                // Rounding each third independently carries 0.02+0.02+0.02
                // discount; cumulative allocation must sum to 0.05/0.04.
                var orderId = await service.CreateOrderAsync(
                    new CommercialDocumentDraft(
                        companyId, CommercialDocKinds.PurchaseOrder, "PO-PARTIAL-ROUND",
                        new DateOnly(2026, 10, 20), 9, "Test Party", 1, "SAR", 1m, null,
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 10m) },
                        "SUP-1", new DateOnly(2026, 11, 1), null,
                        DiscountAmount: 0.05m, ExtraAmount: 0.04m), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                for (var i = 0; i < 3; i++)
                    await service.CreatePurchaseReceiptAsync(
                        companyId, orderId, new DateOnly(2026, 11, 2 + i),
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 1m, 10m) }, Actor);

                Assert.Equal(0.05m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(discount_amount),0) FROM purchase_documents WHERE doc_kind = 'RCV';"));
                Assert.Equal(0.04m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(extra_amount),0) FROM purchase_documents WHERE doc_kind = 'RCV';"));
                // Net 29.99 reached inventory (1000 opening) and GRNI.
                Assert.Equal(1029.99m, BalanceValue(connectionString, 42));
                Assert.Equal(-29.99m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE a.account_code = '2203';"));

                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 6),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 3m, 10m) }, Actor);
                Assert.Equal(0.05m, Scalar(connectionString,
                    $"SELECT discount_amount FROM purchase_documents WHERE doc_id = {invoiceId};"));
                Assert.Equal(0m, Scalar(connectionString,
                    "SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE a.account_code = '415';"));
                // Rounded: SQLite SUM over REAL columns leaves ~1e-15.
                Assert.Equal(0m, decimal.Round(Scalar(connectionString,
                    "SELECT COALESCE(SUM(l.debit - l.credit),0) FROM journal_entry_lines l JOIN chart_of_accounts a ON a.account_id = l.account_id WHERE a.account_code = '2203';"), 2));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task LegacyReceipt_HeaderTerms_AdjustInventoryNotPriceVariance()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                // PO 5 x 12 = 60, discount 6, extra 3 -> net 57.
                var orderId = await service.CreateOrderAsync(
                    new CommercialDocumentDraft(
                        companyId, CommercialDocKinds.PurchaseOrder, "PO-LEGACY-TERMS",
                        new DateOnly(2026, 10, 20), 9, "Test Party", 1, "SAR", 1m, null,
                        new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) },
                        "SUP-1", new DateOnly(2026, 11, 1), null,
                        DiscountAmount: 6m, ExtraAmount: 3m), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                var (receiptId, _) = await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);

                // Simulate a receipt booked before header terms were
                // allocated at receipt: header terms absent, stock and
                // GRNI carried the gross line value (60, not 57).
                ExecSql(connectionString,
                    $"UPDATE purchase_documents SET discount_amount = 0, extra_amount = 0, grand_total = 60 WHERE doc_id = {receiptId};");
                ExecSql(connectionString,
                    $"UPDATE item_stock_balances SET stock_value = stock_value + 3 WHERE company_id = '{CompanyCode}' AND warehouse_id = 1 AND item_id = 42;");

                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 3),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);

                // GRNI cleared gross (60), agreed header terms (-3)
                // credited to Inventory, payable net (57), and nothing
                // dumped into purchase-price variance (415).
                var gl = GlByAccount(connectionString, "PUR", invoiceId);
                Assert.Equal(60m, gl["2203"].Debit);
                Assert.Equal(3m, gl["1203"].Credit);
                Assert.Equal(57m, gl["2201"].Credit);
                Assert.False(gl.TryGetValue("415", out var ppv) && (ppv.Debit != 0m || ppv.Credit != 0m));
                // Stock value revalued to the net cost (1000 opening + 57).
                Assert.Equal(1057m, BalanceValue(connectionString, 42));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseInvoice_BlockedThreeWayMatch_PreventsSupplierPaymentAllocation()
        {
            var (service, _, companyId, connectionString, cleanup) = await CreateAsync();
            try
            {
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var policy = connection.CreateCommand();
                    policy.CommandText = """
                        INSERT INTO purchase_match_policies
                            (company_code, is_enabled, require_receipt_match,
                             price_warning_percent, price_block_percent,
                             tax_warning_percent, tax_block_percent,
                             base_variance_warning_amount, base_variance_block_amount,
                             policy_version, created_by, updated_by)
                        VALUES
                            ($company, 1, 1, 1, 5, 1, 5, 0.5, 1, 1, $actor, $actor)
                        """;
                    policy.Parameters.AddWithValue("$company", CompanyCode);
                    policy.Parameters.AddWithValue("$actor", Actor);
                    policy.ExecuteNonQuery();
                }

                var orderId = await service.CreateOrderAsync(
                    Order(companyId, CommercialDocKinds.PurchaseOrder, "PO-MATCH-BLOCK",
                        new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m),
                        partyId: 9, partyCode: "SUP-1"), Actor);
                await service.PostOrderAsync(CommercialDocSide.Purchase, orderId, Actor);
                await service.CreatePurchaseReceiptAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 5m, 12m) }, Actor);

                var (invoiceId, _) = await service.CreatePurchaseInvoiceAsync(
                    companyId, orderId, new DateOnly(2026, 11, 2),
                    new[] { new CommercialLineDraft(42, "MAT-42", "Item 42", "PCS", 2m, 13m) }, Actor);

                Assert.Equal("Blocked", ScalarText(connectionString,
                    $"SELECT decision FROM purchase_match_evaluations WHERE company_code = '{CompanyCode}' AND invoice_doc_id = {invoiceId};"));

                long paymentLedgerId;
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var insert = connection.CreateCommand();
                    insert.CommandText = """
                        INSERT INTO party_ledger
                            (company_id, party_kind, party_id, doc_kind, doc_id, doc_no,
                             entry_date, debit, credit, currency_code, note)
                        VALUES
                            ($company, 'S', 9, 'PAY', 9001, 'PAY-MATCH-BLOCK',
                             '2026-11-02', 26, 0, 'SAR', 'Blocked match regression test');
                        SELECT last_insert_rowid();
                        """;
                    insert.Parameters.AddWithValue("$company", CompanyCode);
                    paymentLedgerId = Convert.ToInt64(insert.ExecuteScalar());
                }

                var reconciliation = new ReconciliationRepository("SQLite", connectionString);
                var error = await Assert.ThrowsAsync<AppError>(() =>
                    reconciliation.AllocateAsync(
                        CompanyCode, "S", paymentLedgerId, "PURCHASE", invoiceId, 1m, Actor));

                // The refusal must be the matching guard itself
                // (PUR-1022), not a permission or validation failure
                // that happens to throw first.
                Assert.Equal(ErrorCodes.PurchaseMatchPaymentBlocked, error.Code);
                Assert.Contains("three-way match", error.Message.ToLowerInvariant());
                Assert.Equal(0m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM payment_allocations WHERE doc_table = 'PURCHASE' AND doc_id = {invoiceId};"));

                var evaluationId = Guid.Parse(ScalarText(connectionString,
                    $"SELECT evaluation_id FROM purchase_match_evaluations WHERE company_code = '{CompanyCode}' AND invoice_doc_id = {invoiceId};"));
                var matchRepository = new PurchaseMatchPolicyRepository("SQLite", connectionString);
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    matchRepository.RecordOverrideAsync(
                        CompanyCode, invoiceId, evaluationId, Actor, "Self approval attempt"));
                await matchRepository.RecordOverrideAsync(
                    CompanyCode, invoiceId, evaluationId, "approver-02", "Approved by purchasing director");

                await reconciliation.AllocateAsync(
                    CompanyCode, "S", paymentLedgerId, "PURCHASE", invoiceId, 1m, Actor);

                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM payment_allocations WHERE doc_table = 'PURCHASE' AND doc_id = {invoiceId};"));

                var savedPolicy = await matchRepository.GetPolicyAsync(CompanyCode);
                Assert.NotNull(savedPolicy);
                await matchRepository.SavePolicyAsync(
                    CompanyCode,
                    savedPolicy with { PriceWarningPercent = savedPolicy.PriceWarningPercent + 0.25m },
                    savedPolicy.PolicyVersion,
                    "approver-02");

                // Policy changed after evaluation: cataloged AppError,
                // allocation refused, no second allocation row.
                await Assert.ThrowsAsync<AppError>(() =>
                    reconciliation.AllocateAsync(
                        CompanyCode, "S", paymentLedgerId, "PURCHASE", invoiceId, 1m, Actor));
                Assert.Equal(1m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM payment_allocations WHERE doc_table = 'PURCHASE' AND doc_id = {invoiceId};"));
            }
            finally
            {
                cleanup();
            }
        }

        private static string ScalarText(string connectionString, string sql)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            return Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        }

        [Fact]
        public async Task PurchaseMatchPolicyRepository_UsesOptimisticVersionAndPersistsSettings()
        {
            var (_, _, _, connectionString, cleanup) = await CreateAsync();
            try
            {
                var repository = new PurchaseMatchPolicyRepository("SQLite", connectionString);
                var initial = new PurchaseMatchPolicy(
                    true, true, 2m, 5m, 1m, 3m, 10m, 25m, 1);

                await repository.SavePolicyAsync(CompanyCode, initial, 0, Actor);
                var saved = await repository.GetPolicyAsync(CompanyCode);

                Assert.NotNull(saved);
                Assert.Equal(1, saved.PolicyVersion);
                Assert.True(saved.IsEnabled);
                Assert.Equal(2m, saved.PriceWarningPercent);

                var changed = saved with { PriceWarningPercent = 2.5m };
                await repository.SavePolicyAsync(CompanyCode, changed, saved.PolicyVersion, Actor);
                var updated = await repository.GetPolicyAsync(CompanyCode);

                Assert.NotNull(updated);
                Assert.Equal(2, updated.PolicyVersion);
                Assert.Equal(2.5m, updated.PriceWarningPercent);

                await Assert.ThrowsAsync<System.Data.DBConcurrencyException>(() =>
                    repository.SavePolicyAsync(CompanyCode, initial, 1, Actor));

                var afterConflict = await repository.GetPolicyAsync(CompanyCode);
                Assert.NotNull(afterConflict);
                Assert.Equal(2, afterConflict.PolicyVersion);
                Assert.Equal(2.5m, afterConflict.PriceWarningPercent);
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseMatchPolicyRepository_ReleaseIsAuditedAndOnlyTargetsLatestBlockedEvaluation()
        {
            var (_, _, _, connectionString, cleanup) = await CreateAsync();
            try
            {
                var evaluationId = Guid.NewGuid();
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var insert = connection.CreateCommand();
                    insert.CommandText = """
                        INSERT INTO purchase_match_evaluations
                            (evaluation_id, company_code, invoice_doc_id, evaluation_version,
                             policy_version, decision, reason_codes_json,
                             policy_snapshot_json, result_snapshot_json, evaluated_by)
                        VALUES
                            ($id, $company, 7001, 1, 1, 'Blocked', '["PRICE_BLOCKED"]',
                             '{}', '{"priceVariancePercent":8.3}', $actor)
                        """;
                    insert.Parameters.AddWithValue("$id", evaluationId.ToString("D"));
                    insert.Parameters.AddWithValue("$company", CompanyCode);
                    insert.Parameters.AddWithValue("$actor", Actor);
                    insert.ExecuteNonQuery();
                }

                var repository = new PurchaseMatchPolicyRepository("SQLite", connectionString);
                var overrideId = await repository.RecordOverrideAsync(
                    CompanyCode, 7001, evaluationId, "approver-02", "Approved by purchasing director");

                Assert.NotEqual(Guid.Empty, overrideId);
                Assert.Equal(1m, Scalar(connectionString,
                    "SELECT COUNT(*) FROM purchase_match_overrides WHERE company_code = '" + CompanyCode +
                    "' AND invoice_doc_id = 7001 AND evaluation_id = '" + evaluationId.ToString("D") + "' " +
                    "AND released_by = 'approver-02' AND release_reason = 'Approved by purchasing director';"));

                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var insert = connection.CreateCommand();
                    insert.CommandText = """
                        INSERT INTO purchase_match_evaluations
                            (evaluation_id, company_code, invoice_doc_id, evaluation_version,
                             policy_version, decision, reason_codes_json,
                             policy_snapshot_json, result_snapshot_json, evaluated_by)
                        VALUES
                            ($id, $company, 7001, 2, 1, 'Blocked', '["TAX_BLOCKED"]',
                             '{}', '{"taxVariancePercent":9}', $actor)
                        """;
                    insert.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                    insert.Parameters.AddWithValue("$company", CompanyCode);
                    insert.Parameters.AddWithValue("$actor", Actor);
                    insert.ExecuteNonQuery();
                }

                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    repository.RecordOverrideAsync(
                        CompanyCode, 7001, evaluationId, "approver-03", "Attempt stale release"));
            }
            finally
            {
                cleanup();
            }
        }

        [Fact]
        public async Task PurchaseMatchPolicyRepository_ReevaluationAppendsNewVersionAndPreservesSourceDetails()
        {
            var (_, _, _, connectionString, cleanup) = await CreateAsync();
            try
            {
                var repository = new PurchaseMatchPolicyRepository("SQLite", connectionString);
                await repository.SavePolicyAsync(
                    CompanyCode,
                    new PurchaseMatchPolicy(true, true, 1m, 5m, 1m, 5m, 1m, 5m, 1),
                    0,
                    Actor);

                var originalEvaluationId = Guid.NewGuid();
                using (var connection = new SqliteConnection(connectionString))
                {
                    connection.Open();
                    using var insert = connection.CreateCommand();
                    insert.CommandText = """
                        INSERT INTO purchase_match_evaluations
                            (evaluation_id, company_code, invoice_doc_id, evaluation_version,
                             policy_version, decision, reason_codes_json,
                             policy_snapshot_json, result_snapshot_json, evaluated_by)
                        VALUES
                            ($id, $company, 7002, 1, 1, 'Pass', '[]',
                             '{}', '{"priceVariancePercent":4,"taxVariancePercent":0,"absoluteBaseVariance":0,"matchDetails":[{"receiptLineId":77}]}', $actor)
                        """;
                    insert.Parameters.AddWithValue("$id", originalEvaluationId.ToString("D"));
                    insert.Parameters.AddWithValue("$company", CompanyCode);
                    insert.Parameters.AddWithValue("$actor", Actor);
                    insert.ExecuteNonQuery();
                }

                await repository.SavePolicyAsync(
                    CompanyCode,
                    new PurchaseMatchPolicy(true, true, 1m, 3m, 1m, 5m, 1m, 5m, 2),
                    1,
                    "policy-admin");

                var reevaluated = await repository.ReevaluateLatestAsync(
                    CompanyCode, 7002, "reviewer-02");

                Assert.Equal(2, reevaluated.EvaluationVersion);
                Assert.Equal(2, reevaluated.PolicyVersion);
                Assert.Equal("Blocked", reevaluated.Decision);
                Assert.Contains("\"receiptLineId\":77", reevaluated.ResultSnapshotJson, StringComparison.Ordinal);
                Assert.Equal(2m, Scalar(connectionString,
                    $"SELECT COUNT(*) FROM purchase_match_evaluations WHERE company_code = '{CompanyCode}' AND invoice_doc_id = 7002;"));
                Assert.Equal("Pass", ScalarText(connectionString,
                    $"SELECT decision FROM purchase_match_evaluations WHERE evaluation_id = '{originalEvaluationId:D}';"));
            }
            finally
            {
                cleanup();
            }
        }

        private static Task<(OrderService Service, OrderDocumentRepository Orders, Guid CompanyId, string ConnectionString, Action Cleanup)> CreateAsync()
        {
            var databasePath = Path.Combine(Path.GetTempPath(), $"shoutech-step9-{Guid.NewGuid():N}.sqlite3");
            var connectionString = $"Data Source={databasePath};";
            var companyId = Guid.NewGuid();

            ApplySqliteMigrations(databasePath);
            SeedGlCompany(connectionString, companyId, CompanyCode);
            SeedStock(connectionString, CompanyCode);

            var orders = new OrderDocumentRepository("SQLite", connectionString);
            var chain = new CommercialDocumentRepository("SQLite", connectionString);
            var service = new OrderService(orders, chain);
            Action cleanup = () =>
            {
                SqliteConnection.ClearAllPools();
                if (File.Exists(databasePath)) File.Delete(databasePath);
                foreach (var suffix in new[] { "-wal", "-shm" })
                {
                    var sidecar = databasePath + suffix;
                    if (File.Exists(sidecar)) File.Delete(sidecar);
                }
            };
            return Task.FromResult<(OrderService Service, OrderDocumentRepository Orders, Guid CompanyId, string ConnectionString, Action Cleanup)>((service, orders, companyId, connectionString, cleanup));
        }

        private static void SeedStock(string connectionString, string companyCode)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            void Exec(string sql, params (string Name, object Value)[] ps)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
                cmd.ExecuteNonQuery();
            }
            Exec("INSERT INTO warehouses (warehouse_id, company_id, warehouse_code, warehouse_name_ar, warehouse_name_en, is_active, is_deleted) VALUES (1, $code, 'WH-01', 'Main', 'Main', 1, 0);",
                ("$code", companyCode));
            Exec("INSERT INTO items (item_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (42, $code, 'MAT-42', 'Item 42', 1, 0, 'WeightedAvg', 0, 0);",
                ("$code", companyCode));
            Exec("INSERT INTO items (item_id, company_id, code, name, is_stocked, is_service, cost_method, allow_negative, is_deleted) VALUES (43, $code, 'MAT-43', 'Item 43', 1, 0, 'WeightedAvg', 0, 0);",
                ("$code", companyCode));
            Exec("INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ($code, 1, 42, 100, 0, 10, 10, 1000, 0);",
                ("$code", companyCode));
            Exec("INSERT INTO item_stock_balances (company_id, warehouse_id, item_id, available_qty, reserved_qty, average_cost, last_cost, stock_value, is_deleted) VALUES ($code, 1, 43, 50, 0, 20, 20, 1000, 0);",
                ("$code", companyCode));
        }

        private static void SeedGlCompany(string connectionString, Guid companyId, string companyCode)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            void Exec(string sql, params (string Name, object Value)[] ps)
            {
                using var cmd = connection.CreateCommand();
                cmd.CommandText = sql;
                foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
                cmd.ExecuteNonQuery();
            }
            Exec("INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ($id, $code, 'Step9 Test Co', 'Step9 Test Co', 'SAR');",
                ("$id", companyId.ToString("D")), ("$code", companyCode));
            Exec("INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed) VALUES ($c, 2026, '', '2026-01-01', '2026-12-31', 1, 0);",
                ("$c", companyId.ToString("D")));
            long yearId;
            using (var q = connection.CreateCommand()) { q.CommandText = "SELECT last_insert_rowid();"; yearId = (long)q.ExecuteScalar()!; }
            for (var m = 1; m <= 12; m++)
            {
                Exec("INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status) VALUES ($id, $c, $y, $n, $name, $s, $e, 'OPEN');",
                    ("$id", Guid.NewGuid().ToString("D")), ("$c", companyId.ToString("D")), ("$y", yearId), ("$n", m),
                    ("$name", $"2026-{m:D2}"), ("$s", $"2026-{m:D2}-01"),
                    ("$e", new DateTime(2026, m, 1).AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd")));
            }
            var currentYear = DateTime.Today.Year;
            if (currentYear != 2026)
            {
                Exec("INSERT INTO fiscal_years (company_id, fiscal_year, database_name, start_date, end_date, is_current, is_closed) VALUES ($c, $year, '', $start, $end, 1, 0);",
                    ("$c", companyId.ToString("D")), ("$year", currentYear),
                    ("$start", $"{currentYear}-01-01"), ("$end", $"{currentYear}-12-31"));
                using (var q = connection.CreateCommand()) { q.CommandText = "SELECT last_insert_rowid();"; yearId = (long)q.ExecuteScalar()!; }
                for (var m = 1; m <= 12; m++)
                {
                    Exec("INSERT INTO fiscal_periods (fiscal_period_id, company_id, fiscal_year_id, period_number, period_name, start_date, end_date, status) VALUES ($id, $c, $y, $n, $name, $s, $e, 'OPEN');",
                        ("$id", Guid.NewGuid().ToString("D")), ("$c", companyId.ToString("D")), ("$y", yearId), ("$n", m),
                        ("$name", $"{currentYear}-{m:D2}"), ("$s", $"{currentYear}-{m:D2}-01"),
                        ("$e", new DateTime(currentYear, m, 1).AddMonths(1).AddDays(-1).ToString("yyyy-MM-dd")));
                }
            }
            Exec("INSERT INTO parties (id, company_id, kind, code, name_en, credit_limit, is_active, is_deleted, created_by, ledger_id) VALUES ($id, $company, 'S', 'SUP-1', 'Step9 Supplier', 0, 1, 0, $actor, 9);",
                ("$id", Guid.NewGuid().ToString("D")), ("$company", companyCode), ("$actor", Actor));
            foreach (var (code, name, type) in new[]
            {
                ("1201", "Trade Accounts Receivable", "ASSET"), ("1203", "Merchandise Inventory", "ASSET"),
                ("2201", "Trade Accounts Payable", "LIABILITY"), ("2203", "Accrued Liabilities / GRNI", "LIABILITY"), ("2205", "Output VAT", "LIABILITY"), ("301", "Goods Sales Revenue", "REVENUE"),
                ("401", "Cost of Goods Sold", "EXPENSE"), ("402", "Merchandise Purchases", "EXPENSE"),
                ("403", "Purchase Returns", "EXPENSE"), ("404", "Freight-in", "EXPENSE"),
                ("415", "Purchase Price Variance", "EXPENSE"),
                ("131", "Cash on Hand", "ASSET")
            })
            {
                Exec("INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_postable, is_active, is_deleted) VALUES ($id, $c, $code, $name, $type, 1, 1, 0);",
                    ("$id", Guid.NewGuid().ToString("D")), ("$c", companyId.ToString("D")), ("$code", code), ("$name", name), ("$type", type));
            }
        }

        private static void ApplySqliteMigrations(string databasePath)
        {
            TstMig.ApplySqliteMigrations(databasePath);
        }
    }
}
