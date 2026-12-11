using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;

namespace ShouTech.Application.Services;

/// <summary>
/// Sales/purchase order service over the commercial-document engine.
/// Orders and quotations are commitment documents: they post no GL and no
/// stock (ERPNext pattern). All invariants are validated here before the
/// repository is touched; the repository re-validates state inside its
/// transactions as a second line of defence.
/// </summary>
public sealed class OrderService
{
    /// <summary>RBAC codes (PermCat) gating chain conversion/posting at
    /// this service entry: the window passes its session predicate
    /// (AppHost.Permissions.Has) and a denied call writes nothing —
    /// the check runs before any document number is allocated or any
    /// repository write is attempted (Stage 2 sales).</summary>
    public const string OrderConvertPermission = "SALES.ORDER.CONVERT";
    public const string QuotationConvertPermission = "SALES.QUOTATION.CONVERT";
    public const string InvoicePostPermission = "SALES.INVOICE.POST";

    private static void RequirePermission(Func<string, bool> hasPermission, string permission)
    {
        ArgumentNullException.ThrowIfNull(hasPermission);
        if (!hasPermission(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{permission}' permission.");
    }

    private readonly IOrderDocumentRepository _orders;
    private readonly ICommercialDocumentRepository _chain;
    private readonly Func<string, bool>? _hasPermission;

    /// <param name="hasPermission">Session predicate from the composition
    /// root; when supplied, mutations gate here, not only in windows.
    /// Null only for trusted internal/test hosts.</param>
    public OrderService(IOrderDocumentRepository orders, ICommercialDocumentRepository chain,
        Func<string, bool>? hasPermission = null)
    {
        _orders = orders ?? throw new ArgumentNullException(nameof(orders));
        _chain = chain ?? throw new ArgumentNullException(nameof(chain));
        _hasPermission = hasPermission;
    }

    private void Require(string permission)
    {
        if (_hasPermission is not null && !_hasPermission(permission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"This operation requires the '{permission}' permission.");
    }

    private void RequireForKind(string docKind, string action)
    {
        var code = (docKind, action) switch
        {
            (CommercialDocKinds.SalesQuotation, "CREATE") => "SALES.QUOTATION.CREATE",
            (CommercialDocKinds.SalesQuotation, "UPDATE") => "SALES.QUOTATION.UPDATE",
            (CommercialDocKinds.SalesInvoice, "CREATE") => "SALES.INVOICE.CREATE",
            (CommercialDocKinds.SalesInvoice, "UPDATE") => "SALES.INVOICE.UPDATE",
            (CommercialDocKinds.PurchaseInvoice, "CREATE") => "PURCH.INVOICE.CREATE",
            (CommercialDocKinds.PurchaseInvoice, "UPDATE") => "PURCH.INVOICE.UPDATE",
            (_, "CREATE") when SideFor(docKind) == CommercialDocSide.Sales => "SALES.ORDER.CREATE",
            (_, "UPDATE") when SideFor(docKind) == CommercialDocSide.Sales => "SALES.ORDER.UPDATE",
            (_, "CREATE") => "PURCH.ORDER.CREATE",
            _ => "PURCH.ORDER.UPDATE",
        };
        Require(code);
    }

    internal IOrderDocumentRepository Orders => _orders;

    /// <summary>
    /// Sales-commission generation hook (Phase 09, W7b), invoked after a
    /// chain SALES INVOICE posts: (companyKey, docId, userId) -&gt; task.
    /// Set by the composition root (AppHost) to CommService generation.
    /// The hook is FAIL-SOFT by contract: the delegate catches and
    /// reports its own failures, because a commission problem must never
    /// break invoice posting. Null (tests, headless hosts) disables
    /// generation on this path; the commission window's period actions
    /// and the native InvoiceWin hook cover the other paths.
    /// </summary>
    public Func<string, long, string, CancellationToken, Task>? CommissionHook { get; set; }

    public static CommercialDocSide SideFor(string docKind) => docKind switch
    {
        CommercialDocKinds.SalesOrder or CommercialDocKinds.SalesQuotation or CommercialDocKinds.DeliveryNote or CommercialDocKinds.SalesInvoice => CommercialDocSide.Sales,
        CommercialDocKinds.PurchaseOrder or CommercialDocKinds.RequestForQuotation or CommercialDocKinds.SupplierQuotation or CommercialDocKinds.PurchaseReceipt or CommercialDocKinds.PurchaseReceiptReturn or CommercialDocKinds.PurchaseInvoice or CommercialDocKinds.PurchaseRequisition => CommercialDocSide.Purchase,
        _ => throw new ArgumentException($"Unknown document kind '{docKind}'.", nameof(docKind))
    };

    public static bool IsOrderKind(string docKind) =>
        docKind is CommercialDocKinds.SalesOrder or CommercialDocKinds.PurchaseOrder
            or CommercialDocKinds.SalesQuotation or CommercialDocKinds.RequestForQuotation or CommercialDocKinds.SupplierQuotation
            or CommercialDocKinds.PurchaseRequisition;

    public async Task<long> CreateOrderAsync(CommercialDocumentDraft draft, string userId, CancellationToken cancellationToken = default)
        => await CreateOrderAsync(draft, userId, null, cancellationToken).ConfigureAwait(false);

    /// <summary>Creates an order draft with an optional authorized W7a
    /// price override (supplied only when the user holds
    /// SALES.PRICE.OVERRIDE / SALES.DISCOUNT.OVERRIDE; audited by the
    /// guard in spr_price_overrides instead of blocking SAL-7018/7019/7020).</summary>
    public async Task<long> CreateOrderAsync(CommercialDocumentDraft draft, string userId, PriceOverrideContext? priceOverride, CancellationToken cancellationToken = default)
    {
        RequireForKind(draft.DocKind, "CREATE");
        ValidateOrderDraft(draft);
        return await _orders.CreateDraftAsync(SideFor(draft.DocKind), draft, userId, cancellationToken, priceOverride).ConfigureAwait(false);
    }

    public async Task UpdateOrderAsync(long docId, CommercialDocumentDraft draft, string userId, CancellationToken cancellationToken = default)
        => await UpdateOrderAsync(docId, draft, userId, null, cancellationToken).ConfigureAwait(false);

    /// <summary>Updates an order draft with an optional authorized W7a price override (see CreateOrderAsync).</summary>
    public async Task UpdateOrderAsync(long docId, CommercialDocumentDraft draft, string userId, PriceOverrideContext? priceOverride, CancellationToken cancellationToken = default)
    {
        RequireForKind(draft.DocKind, "UPDATE");
        ValidateOrderDraft(draft);
        await _orders.UpdateDraftAsync(SideFor(draft.DocKind), docId, draft, userId, cancellationToken, priceOverride).ConfigureAwait(false);
    }

    public Task<CommercialDocumentSnapshot?> FindByIdAsync(CommercialDocSide side, long docId, CancellationToken cancellationToken = default)
        => _orders.FindByIdAsync(side, docId, cancellationToken);

    public Task<CommercialDocumentSnapshot?> FindByNumberAsync(CommercialDocSide side, Guid companyId, string docKind, string docNo, CancellationToken cancellationToken = default)
        => _orders.FindByNumberAsync(side, companyId, docKind, docNo, cancellationToken);

    public Task<string> NextDocNoAsync(CommercialDocSide side, Guid companyId, string docKind, CancellationToken cancellationToken = default)
        => _orders.NextDocNoAsync(side, companyId, docKind, cancellationToken);

    public async Task UpdatePurchaseRequisitionDraftAsync(long requisitionId,CommercialDocumentDraft draft,string userId,CancellationToken cancellationToken=default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(requisitionId);
        if(draft.DocKind!=CommercialDocKinds.PurchaseRequisition||draft.PartyId is not null)
            throw new InvalidOperationException("Only a supplier-neutral purchase requisition draft can be updated.");
        await _orders.UpdateDraftAsync(CommercialDocSide.Purchase,requisitionId,draft,userId,cancellationToken).ConfigureAwait(false);
    }

    public Task PostOrderAsync(CommercialDocSide side, long docId, string userId, CancellationToken cancellationToken = default)
    { Require(side == CommercialDocSide.Sales ? "SALES.ORDER.CREATE" : "PURCH.ORDER.CREATE"); return _orders.PostOrderAsync(side, docId, userId, cancellationToken); }

    /// <summary>
    /// Posts an order with an optional authorized credit override (W1):
    /// the caller (the window, where the session's permissions are
    /// visible) supplies the override context only when the posting user
    /// holds SALES.CREDIT.OVERRIDE; the guard then audits the breach in
    /// credit_overrides instead of hard-blocking with ACC-5006.
    /// </summary>
    public Task PostOrderAsync(CommercialDocSide side, long docId, string userId, CreditOverrideContext? creditOverride, CancellationToken cancellationToken = default)
        => _orders.PostOrderAsync(side, docId, userId, cancellationToken, creditOverride);

    /// <summary>Posts an order with authorized credit AND W7a price
    /// overrides (each supplied only when the posting user holds the
    /// matching permission; both guards audit their breaches).</summary>
    public Task PostOrderAsync(CommercialDocSide side, long docId, string userId, CreditOverrideContext? creditOverride, PriceOverrideContext? priceOverride, CancellationToken cancellationToken = default)
        => _orders.PostOrderAsync(side, docId, userId, cancellationToken, creditOverride, priceOverride);

    /// <summary>
    /// Creates a draft delivery note from the remaining quantities on a posted
    /// sales order. The chain repository records the source link atomically;
    /// posting is a separate operation so the warehouse can review the draft.
    /// </summary>
    public async Task<(long DeliveryId, string DeliveryDocNo)> CreateSalesDeliveryAsync(
        long salesOrderId,
        DateOnly deliveryDate,
        string userId,
        Func<string, bool> hasPermission,
        IReadOnlyDictionary<int, decimal>? quantityBySourceLine = null,
        long? warehouseId = null,
        CancellationToken cancellationToken = default,
        decimal deliveryCost = 0m)
    {
        RequirePermission(hasPermission, OrderConvertPermission);
        if (deliveryCost < 0m) throw new InvalidOperationException("Delivery cost cannot be negative.");
        if (salesOrderId <= 0) throw new ArgumentOutOfRangeException(nameof(salesOrderId));
        var order = await _chain.FindSalesByIdAsync(salesOrderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sales order was not found.");
        if (order.DocKind != CommercialDocKinds.SalesOrder)
            throw new AppError(ErrorCodes.ChainTransitionNotAllowed,
                $"Documents cannot be converted from '{order.DocKind}' to '{CommercialDocKinds.DeliveryNote}'.",
                order.DocKind, CommercialDocKinds.DeliveryNote);
        if (order.Status != CommercialDocumentStatus.Posted)
            throw new AppError(ErrorCodes.ChainSourceNotPosted,
                $"The source document '{order.DocNo}' must be posted before it can be converted.",
                order.DocNo);

        var deliveryDocNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Sales, order.CompanyId, CommercialDocKinds.DeliveryNote, cancellationToken).ConfigureAwait(false);
        var chain = new SalesChainService(_chain);
        var deliveryId = await chain.CreateFromSourceAsync(
            salesOrderId, deliveryDocNo, deliveryDate, userId,
            quantityBySourceLine, warehouseId, cancellationToken, deliveryCost).ConfigureAwait(false);
        return (deliveryId, deliveryDocNo);
    }

    // ------------------------------------------------------------- picking (W4)

    /// <summary>
    /// Stages a warehouse picking for a posted sales order (spec §4):
    /// lines pre-filled with the remaining-to-deliver quantity per
    /// source line. The picking posts nothing; confirming it records
    /// what was actually picked, and a confirmed picking feeds
    /// delivery-note creation in the delivery window.
    /// </summary>
    public async Task<long> CreatePickingFromOrderAsync(long salesOrderId, string userId, CancellationToken cancellationToken = default)
    {
        if (salesOrderId <= 0) throw new ArgumentOutOfRangeException(nameof(salesOrderId));
        var order = await _orders.FindByIdAsync(CommercialDocSide.Sales, salesOrderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sales order was not found.");
        if (order.DocKind != CommercialDocKinds.SalesOrder)
            throw new AppError(ErrorCodes.ChainTransitionNotAllowed,
                $"Documents cannot be converted from '{order.DocKind}' to a picking.",
                order.DocKind, "Picking");
        if (order.Status != CommercialDocumentStatus.Posted)
            throw new AppError(ErrorCodes.ChainSourceNotPosted,
                $"The source document '{order.DocNo}' must be posted before it can be converted.",
                order.DocNo);
        return await _orders.CreatePickingFromOrderAsync(salesOrderId, userId, cancellationToken).ConfigureAwait(false);
    }

    public Task<SalesPickingSnapshot?> GetPickingAsync(long pickingId, CancellationToken cancellationToken = default)
        => _orders.GetPickingAsync(pickingId, cancellationToken);

    /// <summary>The order's latest confirmed picking, whose picked
    /// quantities delivery creation defaults from; null when none.</summary>
    public Task<SalesPickingSnapshot?> FindConfirmedPickingAsync(Guid companyId, long salesOrderId, CancellationToken cancellationToken = default)
        => _orders.FindConfirmedPickingAsync(companyId, salesOrderId, cancellationToken);

    /// <summary>Confirms a draft picking. Picking more than the order's
    /// remaining-to-deliver quantity on a line fails with SAL-7012.</summary>
    public Task ConfirmPickingAsync(long pickingId, IReadOnlyDictionary<int, decimal> pickedBySourceLine, string userId, CancellationToken cancellationToken = default)
        => _orders.ConfirmPickingAsync(pickingId, pickedBySourceLine, userId, cancellationToken);

    public Task CancelPickingAsync(long pickingId, string userId, CancellationToken cancellationToken = default)
        => _orders.CancelPickingAsync(pickingId, userId, cancellationToken);

    /// <summary>True when a posted sales invoice is linked to the
    /// delivery note — the gate the delivery desk's Returned flow uses
    /// to decide between reversing the DLV and the invoice-return
    /// route.</summary>
    public async Task<bool> HasPostedSalesInvoiceAsync(long deliveryDocId, CancellationToken cancellationToken = default)
    {
        if (deliveryDocId <= 0) throw new ArgumentOutOfRangeException(nameof(deliveryDocId));
        var delivery = await _chain.FindSalesByIdAsync(deliveryDocId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Delivery note was not found.");
        var links = await _chain.GetSalesLinksFromAsync(delivery.CompanyId, deliveryDocId, cancellationToken).ConfigureAwait(false);
        foreach (var link in links.Where(link => link.TargetDocKind == CommercialDocKinds.SalesInvoice))
        {
            var invoice = await _chain.FindSalesByIdAsync(link.TargetDocId, cancellationToken).ConfigureAwait(false);
            if (invoice is not null && invoice.Status == CommercialDocumentStatus.Posted)
                return true;
        }
        return false;
    }

    /// <summary>
    /// Creates a draft sales invoice from a posted delivery note. The invoice
    /// inherits the delivered lines and carries a DLV-to-SAL document link.
    /// </summary>
    public async Task<(long InvoiceId, string InvoiceDocNo)> CreateSalesInvoiceFromDeliveryAsync(
        long deliveryDocId,
        DateOnly invoiceDate,
        string userId,
        Func<string, bool> hasPermission,
        IReadOnlyDictionary<int, decimal>? quantityBySourceLine = null,
        CancellationToken cancellationToken = default)
    {
        RequirePermission(hasPermission, OrderConvertPermission);
        if (deliveryDocId <= 0) throw new ArgumentOutOfRangeException(nameof(deliveryDocId));
        var delivery = await _chain.FindSalesByIdAsync(deliveryDocId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Delivery note was not found.");
        if (delivery.DocKind != CommercialDocKinds.DeliveryNote)
            throw new AppError(ErrorCodes.ChainTransitionNotAllowed,
                $"Documents cannot be converted from '{delivery.DocKind}' to '{CommercialDocKinds.SalesInvoice}'.",
                delivery.DocKind, CommercialDocKinds.SalesInvoice);
        if (delivery.Status != CommercialDocumentStatus.Posted)
            throw new AppError(ErrorCodes.ChainSourceNotPosted,
                $"The source document '{delivery.DocNo}' must be posted before it can be converted.",
                delivery.DocNo);

        // Partial invoicing (sales cycle B4, gap G14): a delivery may be
        // billed by several invoices over time, so a posted invoice no
        // longer blocks creating the next one — the posting path
        // allocates the delivery cost pro-rata and refuses quantities
        // beyond what was delivered (SAL-7009). Only a duplicate DRAFT
        // for the same delivery is blocked: two open drafts would race
        // for the same uninvoiced quantity.
        var existingLinks = await _chain.GetSalesLinksFromAsync(
            delivery.CompanyId, deliveryDocId, cancellationToken).ConfigureAwait(false);
        foreach (var existingLink in existingLinks.Where(link =>
                     link.TargetDocKind == CommercialDocKinds.SalesInvoice))
        {
            var existingInvoice = await _chain.FindSalesByIdAsync(
                existingLink.TargetDocId, cancellationToken).ConfigureAwait(false);
            if (existingInvoice is not null &&
                existingInvoice.Status == CommercialDocumentStatus.Draft)
                throw new InvalidOperationException(
                    $"Delivery note '{delivery.DocNo}' already has a draft sales invoice '{existingInvoice.DocNo}'. Post or cancel it before creating another.");
        }

        var invoiceDocNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Sales, delivery.CompanyId, CommercialDocKinds.SalesInvoice, cancellationToken).ConfigureAwait(false);
        var chain = new SalesChainService(_chain);
        var invoiceId = await chain.CreateFromSourceAsync(
            deliveryDocId, invoiceDocNo, invoiceDate, userId, quantityBySourceLine, null, cancellationToken).ConfigureAwait(false);
        return (invoiceId, invoiceDocNo);
    }

    /// <summary>
    /// CONSOLIDATED INVOICE (W5): creates ONE draft sales invoice from
    /// several posted delivery notes (full remaining quantities), with
    /// the next SAL document number allocated here like every other
    /// chain conversion. The chain service enforces the same-party /
    /// same-currency guards and per-line remaining quantities.
    /// </summary>
    public async Task<(long InvoiceId, string InvoiceDocNo)> CreateConsolidatedInvoiceAsync(
        IReadOnlyList<long> deliveryDocIds,
        DateOnly invoiceDate,
        string userId,
        Func<string, bool> hasPermission,
        CancellationToken cancellationToken = default)
    {
        RequirePermission(hasPermission, OrderConvertPermission);
        ArgumentNullException.ThrowIfNull(deliveryDocIds);
        if (deliveryDocIds.Count == 0)
            throw new ArgumentException("At least one delivery note is required for a consolidated invoice.", nameof(deliveryDocIds));
        var firstDelivery = await _chain.FindSalesByIdAsync(deliveryDocIds[0], cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Delivery note was not found.");
        var invoiceDocNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Sales, firstDelivery.CompanyId, CommercialDocKinds.SalesInvoice, cancellationToken).ConfigureAwait(false);
        var selections = deliveryDocIds
            .Select(id => new ConsolidatedDeliverySelection(id))
            .ToList();
        var invoiceId = await new SalesChainService(_chain).CreateConsolidatedInvoiceAsync(
            selections, invoiceDocNo, invoiceDate, userId, cancellationToken).ConfigureAwait(false);
        return (invoiceId, invoiceDocNo);
    }

    /// <summary>
    /// The posted delivery notes of one sales order with their billing
    /// state (W5): delivered totals against quantities already billed
    /// by posted invoices, per delivery. Feeds the consolidated-invoice
    /// picker in SalesDeliveryWin.
    /// </summary>
    public async Task<IReadOnlyList<OrderDeliveryBillingInfo>> GetOrderDeliveriesAsync(
        long orderId, CancellationToken cancellationToken = default)
    {
        if (orderId <= 0) throw new ArgumentOutOfRangeException(nameof(orderId));
        var order = await _chain.FindSalesByIdAsync(orderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sales order was not found.");
        if (order.DocKind != CommercialDocKinds.SalesOrder)
            throw new AppError(ErrorCodes.ChainTransitionNotAllowed,
                $"Documents cannot be converted from '{order.DocKind}' to '{CommercialDocKinds.DeliveryNote}'.",
                order.DocKind, CommercialDocKinds.DeliveryNote);

        var links = await _chain.GetSalesLinksFromAsync(order.CompanyId, orderId, cancellationToken).ConfigureAwait(false);
        var result = new List<OrderDeliveryBillingInfo>();
        foreach (var link in links.Where(link => link.TargetDocKind == CommercialDocKinds.DeliveryNote))
        {
            var delivery = await _chain.FindSalesByIdAsync(link.TargetDocId, cancellationToken).ConfigureAwait(false);
            if (delivery is null || delivery.Status != CommercialDocumentStatus.Posted)
                continue;
            var billedByLine = await _chain.GetFulfilledQuantitiesBySourceLineAsync(
                delivery.CompanyId, delivery.DocId, CommercialDocKinds.SalesInvoice, cancellationToken).ConfigureAwait(false);
            result.Add(new OrderDeliveryBillingInfo(
                delivery.DocId,
                delivery.DocNo,
                delivery.DocDate,
                delivery.Status,
                delivery.Lines.Sum(line => line.Qty),
                billedByLine.Values.Sum()));
        }
        return result;
    }

    /// <summary>Posts a sales-chain draft, including the DLV-linked invoice accounting path.</summary>
    public async Task PostSalesChainDocumentAsync(long documentId, string userId, Func<string, bool> hasPermission, CancellationToken cancellationToken = default)
        => await PostSalesChainDocumentAsync(documentId, userId, hasPermission, null, cancellationToken).ConfigureAwait(false);

    /// <summary>Posts a sales-chain draft with an optional authorized
    /// W7a price override (SAL-7018/7019/7020 audited instead of blocked).</summary>
    public async Task PostSalesChainDocumentAsync(long documentId, string userId, Func<string, bool> hasPermission, PriceOverrideContext? priceOverride, CancellationToken cancellationToken = default)
    {
        // Read-only kind lookup first so the right permission gates the
        // post; a denied call has written nothing at this point.
        ArgumentNullException.ThrowIfNull(hasPermission);
        var document = await _chain.FindSalesByIdAsync(documentId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sales document was not found.");
        RequirePermission(hasPermission,
            document.DocKind == CommercialDocKinds.SalesInvoice ? InvoicePostPermission : OrderConvertPermission);
        await _chain.PostSalesAsync(documentId, userId, cancellationToken, priceOverride).ConfigureAwait(false);
        await RefreshStoredChainProgressAsync(documentId, cancellationToken).ConfigureAwait(false);
        if (CommissionHook is not null)
        {
            var posted = await _chain.FindSalesByIdAsync(documentId, cancellationToken).ConfigureAwait(false);
            if (posted is not null && posted.DocKind == CommercialDocKinds.SalesInvoice)
                await CommissionHook(posted.CompanyId.ToString("D", CultureInfo.InvariantCulture), documentId, userId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reverses a posted chain delivery note or sales invoice (stock +
    /// GL + party ledger compensated, document cancelled, reversal
    /// audited). The repository enforces the dependency guards
    /// (SAL-7005 downstream invoice, SAL-7006 payments, SAL-7007 state).
    /// </summary>
    public async Task ReverseSalesChainDocumentAsync(long documentId, string reason, string userId, CancellationToken cancellationToken = default)
    {
        Require("SALES.INVOICE.REVERSE");
        if (documentId <= 0) throw new ArgumentOutOfRangeException(nameof(documentId));
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A reversal reason is required.", nameof(reason));
        var document = await _chain.FindSalesByIdAsync(documentId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sales document was not found.");
        await _chain.ReverseChainDocumentAsync(
            document.CompanyId, documentId, reason, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Posts a delivery note through the stock-valuation chain in one transaction.</summary>
    public async Task PostSalesDeliveryAsync(long deliveryDocId, string userId, Func<string, bool> hasPermission, CancellationToken cancellationToken = default)
    {
        RequirePermission(hasPermission, OrderConvertPermission);
        await _chain.PostSalesAsync(deliveryDocId, userId, cancellationToken).ConfigureAwait(false);
        await RefreshStoredChainProgressAsync(deliveryDocId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Refreshes the stored per_delivered / per_billed of the sales order
    /// behind a freshly posted chain document. The posting itself commits
    /// in CommercialDocumentRepository (a different workstream owns that
    /// region); this refresh runs immediately after it through the single
    /// recompute helper, following the document_links chain back to the
    /// order (SAL → its SO link, or SAL → DLV → SO; DLV → SO).
    /// </summary>
    private async Task RefreshStoredChainProgressAsync(long postedDocId, CancellationToken cancellationToken)
    {
        var posted = await _chain.FindSalesByIdAsync(postedDocId, cancellationToken).ConfigureAwait(false);
        if (posted is null)
            return;
        long? orderId = posted.DocKind == CommercialDocKinds.SalesOrder ? posted.DocId : null;
        if (orderId is null)
        {
            var linksTo = await _chain.GetSalesLinksToAsync(posted.CompanyId, postedDocId, cancellationToken).ConfigureAwait(false);
            foreach (var link in linksTo)
            {
                if (link.SourceDocKind == CommercialDocKinds.SalesOrder)
                {
                    orderId = link.SourceDocId;
                    break;
                }
            }
            if (orderId is null)
            {
                foreach (var link in linksTo)
                {
                    if (link.SourceDocKind != CommercialDocKinds.DeliveryNote)
                        continue;
                    var deliveryLinks = await _chain.GetSalesLinksToAsync(posted.CompanyId, link.SourceDocId, cancellationToken).ConfigureAwait(false);
                    foreach (var deliveryLink in deliveryLinks)
                    {
                        if (deliveryLink.SourceDocKind == CommercialDocKinds.SalesOrder)
                        {
                            orderId = deliveryLink.SourceDocId;
                            break;
                        }
                    }
                    if (orderId is not null)
                        break;
                }
            }
        }
        if (orderId is not null)
            await _orders.RecalculateStoredProgressAsync(orderId.Value, cancellationToken).ConfigureAwait(false);
    }

    public async Task<(long ReceiptId, string ReceiptDocNo)> CreatePurchaseReceiptAsync(Guid companyId, long purchaseOrderId, DateOnly receiptDate, IReadOnlyList<CommercialLineDraft> receivedLines, string userId, string? deliveryNoteNo = null, CancellationToken cancellationToken = default)
    {
        var order = await _orders.FindByIdAsync(CommercialDocSide.Purchase, purchaseOrderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Purchase order was not found.");
        if (order.CompanyId != companyId)
            throw new InvalidOperationException("The purchase order belongs to a different company.");
        if (order.DocKind != CommercialDocKinds.PurchaseOrder)
            throw new InvalidOperationException("A goods receipt must be created from a purchase order.");
        var receiptDocNo = await _orders.NextDocNoAsync(CommercialDocSide.Purchase, order.CompanyId, CommercialDocKinds.PurchaseReceipt, cancellationToken).ConfigureAwait(false);
        var receiptId = await _orders.CreatePurchaseReceiptAsync(companyId, purchaseOrderId, receiptDocNo, receiptDate, receivedLines, userId, deliveryNoteNo, cancellationToken).ConfigureAwait(false);
        return (receiptId, receiptDocNo);
    }

    public Task<IReadOnlyList<PurchaseReceiptReturnableLine>> GetPurchaseReceiptReturnableLinesAsync(
        Guid companyId, long receiptId, CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(receiptId);
        return _orders.GetPurchaseReceiptReturnableLinesAsync(companyId, receiptId, cancellationToken);
    }

    /// <summary>Returns unbilled goods to a supplier from a posted receipt, reversing GRNI and stock in one transaction.</summary>
    public async Task<(long ReturnId, string ReturnDocNo)> CreatePurchaseReceiptReturnAsync(
        Guid companyId, long receiptId, DateOnly returnDate,
        IReadOnlyList<CommercialLineDraft> returnedLines, string userId, string? reason = null,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (receiptId <= 0) throw new ArgumentOutOfRangeException(nameof(receiptId));
        ArgumentNullException.ThrowIfNull(returnedLines);
        if (returnedLines.Count == 0) throw new InvalidOperationException("At least one return line is required.");
        var docNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Purchase, companyId, CommercialDocKinds.PurchaseReceiptReturn, cancellationToken).ConfigureAwait(false);
        var returnId = await _orders.CreatePurchaseReceiptReturnAsync(
            companyId, receiptId, docNo, returnDate, returnedLines, userId, reason, cancellationToken).ConfigureAwait(false);
        return (returnId, docNo);
    }

    /// <summary>
    /// Reverses a posted goods receipt (RCV) or goods receipt return
    /// (RCR): stock and GRNI compensated, document cancelled, reversal
    /// audited with a mandatory reason. The repository enforces the
    /// dependency guards (PUR-1017 downstream invoice/return/landed
    /// cost/QC, PUR-1018 state/history).
    /// </summary>
    public async Task ReversePurchaseReceiptDocumentAsync(
        Guid companyId, long documentId, string reason, string userId,
        DateOnly? reversalDate = null,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (documentId <= 0) throw new ArgumentOutOfRangeException(nameof(documentId));
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A reversal reason is required.", nameof(reason));
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));
        await _orders.ReversePurchaseReceiptDocumentAsync(
            companyId, documentId, reason, userId, reversalDate, cancellationToken).ConfigureAwait(false);
    }

    public async Task<(long InvoiceId, string InvoiceDocNo)> CreatePurchaseInvoiceAsync(
        Guid companyId, long purchaseOrderId, DateOnly invoiceDate,
        IReadOnlyList<CommercialLineDraft> invoiceLines, string userId,
        string? supplierBillNo = null, DateOnly? billDate = null,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        ArgumentNullException.ThrowIfNull(invoiceLines);
        var order = await _orders.FindByIdAsync(CommercialDocSide.Purchase, purchaseOrderId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Purchase order was not found.");
        if (order.CompanyId != companyId)
            throw new InvalidOperationException("The purchase order belongs to a different company.");
        if (order.DocKind != CommercialDocKinds.PurchaseOrder)
            throw new InvalidOperationException("A supplier invoice must be created from a purchase order.");
        var invoiceDocNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Purchase, companyId, CommercialDocKinds.PurchaseInvoice, cancellationToken).ConfigureAwait(false);
        var invoiceId = await _orders.CreatePurchaseInvoiceAsync(
            companyId, purchaseOrderId, invoiceDocNo, invoiceDate, invoiceLines, userId,
            supplierBillNo, billDate, cancellationToken).ConfigureAwait(false);
        return (invoiceId, invoiceDocNo);
    }

    // ------------------------------------------- lifecycle (W23, migration 098)

    /// <summary>Amends a sales quotation/order as a new revision via the
    /// chain repository (both repositories share sales_documents).</summary>
    public Task<int> AmendSalesDocumentAsync(long docId, CommercialDocumentDraft amended, int expectedRevision, string userId, string? reason = null, CancellationToken cancellationToken = default)
        => new SalesChainService(_chain).AmendAsync(docId, amended, expectedRevision, userId, reason, cancellationToken);

    /// <summary>The stored approval state of a sales document
    /// (SalesApprovalState values; NotRequired when never submitted).</summary>
    public async Task<string> GetSalesApprovalStateAsync(long docId, CancellationToken cancellationToken = default)
    {
        var document = await _chain.FindSalesByIdAsync(docId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sales document was not found.");
        return document.ApprovalState;
    }

    /// <summary>The document's current revision number (migration 098).</summary>
    public async Task<int> GetSalesRevisionNoAsync(long docId, CancellationToken cancellationToken = default)
    {
        var document = await _chain.FindSalesByIdAsync(docId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sales document was not found.");
        return document.RevisionNo;
    }

    /// <summary>Submits a sales quotation/order/invoice draft for approval.</summary>
    public Task SubmitSalesForApprovalAsync(long docId, string userId, CancellationToken cancellationToken = default)
        => _chain.SubmitForApprovalAsync(docId, userId, cancellationToken);

    /// <summary>Approves a Pending sales document (kind APPROVE permission enforced).</summary>
    public Task ApproveSalesDocumentAsync(long docId, string userId, Func<string, bool> hasPermission, CancellationToken cancellationToken = default)
        => new SalesChainService(_chain).ApproveAsync(docId, userId, hasPermission, cancellationToken);

    /// <summary>Rejects a Pending sales document; the reason is mandatory.</summary>
    public Task RejectSalesDocumentAsync(long docId, string userId, string reason, Func<string, bool> hasPermission, CancellationToken cancellationToken = default)
        => new SalesChainService(_chain).RejectAsync(docId, userId, reason, hasPermission, cancellationToken);

    /// <summary>Preserved prior revisions of a sales document (read-only).</summary>
    public Task<IReadOnlyList<DocumentRevisionSnapshot>> GetSalesRevisionsAsync(long docId, CancellationToken cancellationToken = default)
        => _chain.GetRevisionsAsync(docId, cancellationToken);

    /// <summary>Approval/amendment history of a sales document.</summary>
    public Task<IReadOnlyList<ApprovalHistoryEntry>> GetSalesApprovalHistoryAsync(long docId, CancellationToken cancellationToken = default)
        => _chain.GetApprovalHistoryAsync(docId, cancellationToken);

    /// <summary>Company sales-approval policy (sau_sales_settings.
    /// require_approval, default OFF): when ON, a native sales
    /// document must be Approved before it may post. Read/written by
    /// the Options window company section (Stage 2 sales).</summary>
    public Task<bool> IsSalesApprovalRequiredAsync(Guid companyId, CancellationToken cancellationToken = default)
        => _chain.IsApprovalRequiredAsync(companyId, cancellationToken);

    /// <summary>Sets the company sales-approval policy flag
    /// (sau_sales_settings.require_approval).</summary>
    public Task SetSalesApprovalRequiredAsync(Guid companyId, bool required, string userId, CancellationToken cancellationToken = default)
    {
        // Flipping the approval policy itself is a sensitive control.
        Require("SALES.INVOICE.APPROVE");
        return _chain.SetApprovalRequiredAsync(companyId, required, userId, cancellationToken);
    }

    /// <summary>
    /// AUTHORIZED SHORTCUT (W23): creates a sales invoice draft directly
    /// from a posted quotation (SALES.QUOTATION.DIRECTINVOICE required).
    /// </summary>
    public async Task<(long InvoiceId, string InvoiceDocNo)> CreateInvoiceFromQuotationAsync(
        long quotationDocId, DateOnly invoiceDate, string userId, Func<string, bool> hasPermission,
        IReadOnlyDictionary<int, decimal>? quantityBySourceLine = null, CancellationToken cancellationToken = default)
    {
        var quotation = await _chain.FindSalesByIdAsync(quotationDocId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Quotation was not found.");
        var invoiceDocNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Sales, quotation.CompanyId, CommercialDocKinds.SalesInvoice, cancellationToken).ConfigureAwait(false);
        var invoiceId = await new SalesChainService(_chain).CreateInvoiceFromQuotationAsync(
            quotationDocId, invoiceDocNo, invoiceDate, userId, hasPermission, quantityBySourceLine, cancellationToken).ConfigureAwait(false);
        return (invoiceId, invoiceDocNo);
    }

    // ------------------------------------------------------------ P1 / P6

    public Task<IReadOnlyList<RfqInvitation>> GetRfqInvitationsAsync(Guid companyId, long rfqDocId, CancellationToken cancellationToken = default)
        => _orders.GetRfqInvitationsAsync(companyId, rfqDocId, cancellationToken);

    public Task InviteSuppliersToRfqAsync(Guid companyId, long rfqDocId,
        IReadOnlyList<(long PartyId, string? PartyCode, string? PartyName)> suppliers,
        string userId, CancellationToken cancellationToken = default)
        => _orders.AddRfqInvitationsAsync(companyId, rfqDocId, suppliers, userId, cancellationToken);

    public Task DeclineRfqInvitationAsync(Guid companyId, long rfqDocId, long partyId, string userId, CancellationToken cancellationToken = default)
        => _orders.SetRfqInvitationStatusAsync(companyId, rfqDocId, partyId, "Declined", userId, cancellationToken);

    /// <summary>P6: ERPNext-style amend of a cancelled PO (new draft copy, linked).</summary>
    public async Task<(long PurchaseOrderId, string PurchaseOrderNo)> AmendPurchaseOrderAsync(
        Guid companyId, long cancelledPoId, DateOnly docDate, string userId,
        CancellationToken cancellationToken = default)
    {
        var original = await _orders.FindByIdAsync(CommercialDocSide.Purchase, cancelledPoId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Purchase order was not found.");
        if (original.CompanyId != companyId)
            throw new InvalidOperationException("The purchase order belongs to a different company.");
        var docNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Purchase, companyId, CommercialDocKinds.PurchaseOrder, cancellationToken).ConfigureAwait(false);
        var newId = await _orders.AmendPurchaseOrderAsync(companyId, cancelledPoId, docNo, docDate, userId, cancellationToken).ConfigureAwait(false);
        return (newId, docNo);
    }

    public Task CloseOrderAsync(CommercialDocSide side, long docId, string userId, CancellationToken cancellationToken = default)
        => _orders.SetStatusAsync(side, docId, CommercialDocumentStatus.Closed, userId, cancellationToken);

    /// <summary>
    /// Cancels an order/quotation with a documented reason (sales-cycle
    /// specification sections 3/14): the reason is mandatory and is
    /// persisted with the cancelling actor and timestamp.
    /// </summary>
    public async Task CancelOrderAsync(CommercialDocSide side, long docId, string userId, CancellationToken cancellationToken = default, string? reason = null)
    {
        if (string.IsNullOrWhiteSpace(reason))
            throw new ArgumentException("A cancellation reason is required.", nameof(reason));
        await _orders.SetStatusAsync(
            side, docId, CommercialDocumentStatus.Cancelled, userId, cancellationToken, reason.Trim()).ConfigureAwait(false);
    }

    public async Task MarkQuotationLostAsync(long docId, string userId, CancellationToken cancellationToken = default)
    {
        var quotation = await _orders.FindByIdAsync(CommercialDocSide.Sales, docId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Sales quotation was not found.");
        if (quotation.DocKind != CommercialDocKinds.SalesQuotation)
            throw new AppError(ErrorCodes.ChainTransitionNotAllowed,
                $"Documents cannot be converted from '{quotation.DocKind}' to '{CommercialDocumentStatus.Lost}'.",
                quotation.DocKind, CommercialDocumentStatus.Lost);
        if (quotation.Status != CommercialDocumentStatus.Posted)
            throw new AppError(ErrorCodes.ChainSourceNotPosted,
                $"The source document '{quotation.DocNo}' must be posted before it can be converted.",
                quotation.DocNo);
        await _orders.SetStatusAsync(
            CommercialDocSide.Sales, docId, CommercialDocumentStatus.Lost, userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Expires every Posted sales quotation of the company whose validity
    /// ended before <paramref name="asOf"/> (valid_till &lt; asOf). Each
    /// expiry goes through the repository's guarded Posted → Expired
    /// transition for quotations, so a quotation with posted downstream
    /// documents is left untouched. Returns how many quotations expired.
    /// </summary>
    public async Task<int> ExpirePostedQuotationsAsync(Guid companyId, DateOnly asOf, CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        var posted = await _orders.ListAsync(
            CommercialDocSide.Sales, companyId, CommercialDocKinds.SalesQuotation,
            CommercialDocumentStatus.Posted, null, null, null, int.MaxValue, cancellationToken).ConfigureAwait(false);
        var expired = 0;
        foreach (var quotation in posted)
        {
            if (quotation.ValidTill is not { } validTill || validTill >= asOf)
                continue;
            await _orders.SetStatusAsync(
                CommercialDocSide.Sales, quotation.DocId, CommercialDocumentStatus.Expired,
                "system", cancellationToken).ConfigureAwait(false);
            expired++;
        }
        return expired;
    }

    public async Task MarkSupplierQuotationLostAsync(long docId, string userId, CancellationToken cancellationToken = default)
    {
        var quotation = await _orders.FindByIdAsync(CommercialDocSide.Purchase, docId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Supplier quotation was not found.");
        if (quotation.DocKind != CommercialDocKinds.SupplierQuotation ||
            quotation.Status != CommercialDocumentStatus.Posted)
            throw new InvalidOperationException("Only a posted supplier quotation can be marked as lost.");
        await _orders.SetStatusAsync(
            CommercialDocSide.Purchase, docId, CommercialDocumentStatus.Lost, userId, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<CommercialDocumentSummary>> SearchAsync(CommercialDocSide side, Guid companyId, string? docKind, string? status, string? search, DateOnly? from, DateOnly? to, int limit = 500, CancellationToken cancellationToken = default)
        => _orders.ListAsync(side, companyId, docKind, status, search, from, to, limit, cancellationToken);

    public Task<OrderProgress> GetProgressAsync(CommercialDocSide side, long docId, CancellationToken cancellationToken = default)
        => _orders.GetProgressAsync(side, docId, cancellationToken);

    /// <summary>
    /// Converts a posted order into a posted invoice with only the remaining
    /// unbilled quantities (single transaction in the repository).
    /// </summary>
    public async Task<(long InvoiceId, string InvoiceDocNo)> ConvertToInvoiceAsync(CommercialDocSide side, long orderDocId, DateOnly invoiceDate, string userId, Func<string, bool> hasPermission, CancellationToken cancellationToken = default)
    {
        if (side == CommercialDocSide.Sales)
        {
            // The converted invoice is born Posted: converting and
            // posting are both exercised, so both permissions gate.
            RequirePermission(hasPermission, OrderConvertPermission);
            RequirePermission(hasPermission, InvoicePostPermission);
        }
        if (side == CommercialDocSide.Purchase)
            throw new InvalidOperationException("Supplier invoices must use CreatePurchaseInvoiceAsync with the active company and received line quantities.");
        var order = await _orders.FindByIdAsync(side, orderDocId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Order was not found.");
        var invoiceKind = side == CommercialDocSide.Sales ? CommercialDocKinds.SalesInvoice : CommercialDocKinds.PurchaseInvoice;
        var invoiceDocNo = await _orders.NextDocNoAsync(side, order.CompanyId, invoiceKind, cancellationToken).ConfigureAwait(false);
        var invoiceId = await _orders.ConvertToInvoiceAsync(side, orderDocId, invoiceDocNo, invoiceDate, userId, cancellationToken).ConfigureAwait(false);
        // Commission generation, exactly like a chain-posted invoice
        // (fail-soft hook; conversion must not skip the rep's entry).
        if (CommissionHook is not null)
            await CommissionHook(order.CompanyId.ToString("D", CultureInfo.InvariantCulture), invoiceId, userId, cancellationToken).ConfigureAwait(false);
        return (invoiceId, invoiceDocNo);
    }

    /// <summary>
    /// Converts a posted, unexpired quotation into a sales order via the
    /// selling chain (link recorded in document_links). Expired quotations
    /// are blocked (RS-6): extend the validity on the draft instead.
    /// </summary>
    public async Task<long> ConvertQuotationToOrderAsync(long quotationDocId, DateOnly orderDate, string userId, Func<string, bool> hasPermission, CancellationToken cancellationToken = default)
    {
        RequirePermission(hasPermission, QuotationConvertPermission);
        var quotation = await _chain.FindSalesByIdAsync(quotationDocId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Quotation was not found.");
        if (quotation.DocKind != CommercialDocKinds.SalesQuotation)
            throw new AppError(ErrorCodes.ChainTransitionNotAllowed,
                $"Documents cannot be converted from '{quotation.DocKind}' to '{CommercialDocKinds.SalesOrder}'.",
                quotation.DocKind, CommercialDocKinds.SalesOrder);
        if (quotation.ValidTill is { } validTill && validTill < DateOnly.FromDateTime(DateTime.Today))
            throw new AppError(ErrorCodes.QuotationExpired,
                $"Quotation '{quotation.DocNo}' expired on {validTill.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)} and can no longer be converted.",
                quotation.DocNo, validTill.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        var chain = new SalesChainService(_chain);
        var docNo = await _orders.NextDocNoAsync(CommercialDocSide.Sales, quotation.CompanyId, CommercialDocKinds.SalesOrder, cancellationToken).ConfigureAwait(false);
        return await chain.CreateFromSourceAsync(quotationDocId, docNo, orderDate, userId, null, null, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Records a supplier's offer against a posted RFQ. The quote lines must
    /// map one-to-one to the requested lines; the original quantities and
    /// source line numbers are retained for an auditable comparison.
    /// </summary>
    public async Task<(long QuotationId, string QuotationNo)> CreateSupplierQuotationFromRfqAsync(
        long rfqId, long supplierId, string supplierCode, string supplierName,
        string supplierQuotationNumber, DateOnly quotationDate, DateOnly validTill,
        string currencyCode, decimal exchangeRate, IReadOnlyList<CommercialLineDraft> quotedLines,
        string userId, DateOnly? deliveryDate = null, string? terms = null,
        CancellationToken cancellationToken = default)
    {
        if (rfqId <= 0 || supplierId <= 0) throw new ArgumentOutOfRangeException(nameof(rfqId));
        if (string.IsNullOrWhiteSpace(supplierCode) || string.IsNullOrWhiteSpace(supplierName))
            throw new ArgumentException("Supplier identity is required.");
        if (string.IsNullOrWhiteSpace(supplierQuotationNumber))
            throw new ArgumentException("The supplier's quotation reference is required.", nameof(supplierQuotationNumber));
        if (string.IsNullOrWhiteSpace(currencyCode) || exchangeRate <= 0m)
            throw new ArgumentException("A valid quotation currency and exchange rate are required.");
        if (validTill < quotationDate) throw new InvalidOperationException("Quotation validity cannot precede its date.");
        if (deliveryDate is { } promised && promised < quotationDate)
            throw new InvalidOperationException("Promised delivery cannot precede the quotation date.");
        ArgumentNullException.ThrowIfNull(quotedLines);

        var rfq = await _orders.FindByIdAsync(CommercialDocSide.Purchase, rfqId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Request for quotation was not found.");
        if (rfq.DocKind != CommercialDocKinds.RequestForQuotation || rfq.Status != CommercialDocumentStatus.Posted)
            throw new InvalidOperationException("A supplier quotation must respond to a posted request for quotation.");
        if (rfq.ValidTill is { } deadline && quotationDate > deadline)
            throw new InvalidOperationException("The request for quotation response deadline has passed.");
        if (quotedLines.Count != rfq.Lines.Count)
            throw new InvalidOperationException("A supplier quotation must respond to every requested line.");

        var requested = rfq.Lines.ToDictionary(line => line.LineNo);
        var seen = new HashSet<int>();
        foreach (var line in quotedLines)
        {
            if (line.SourceLineNo is not { } sourceLineNo || !requested.TryGetValue(sourceLineNo, out var source))
                throw new InvalidOperationException("Every supplier quotation line must reference an original RFQ line.");
            if (!seen.Add(sourceLineNo) || line.Qty != source.Qty ||
                line.MaterialId != source.MaterialId ||
                !string.Equals(line.MaterialCode, source.MaterialCode, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Supplier quotation lines must match the RFQ items and requested quantities exactly.");
        }

        var docNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Purchase, rfq.CompanyId, CommercialDocKinds.SupplierQuotation, cancellationToken).ConfigureAwait(false);
        var draft = new CommercialDocumentDraft(
            rfq.CompanyId, CommercialDocKinds.SupplierQuotation, docNo, quotationDate,
            supplierId, supplierName.Trim(), rfq.WarehouseId, currencyCode.Trim().ToUpperInvariant(),
            exchangeRate, $"Supplier quotation: {supplierQuotationNumber.Trim()}\n{terms}".Trim(),
            quotedLines, supplierCode.Trim(), deliveryDate, validTill,
            WarehouseName: rfq.WarehouseName,
            PaymentTerms: string.IsNullOrWhiteSpace(terms) ? null : terms.Trim(),
            ReferenceNo: supplierQuotationNumber.Trim(),
            TaxProgramCode: rfq.TaxProgramCode);
        var quotationId = await _orders.CreateLinkedDraftAsync(
            CommercialDocSide.Purchase, draft, CommercialDocKinds.RequestForQuotation, rfqId,
            userId, cancellationToken).ConfigureAwait(false);
        // P1: an SQ created against the RFQ for this supplier flips
        // their invitation to Quoted (no-op when none was recorded).
        await _orders.SetRfqInvitationStatusAsync(
            rfq.CompanyId, rfqId, supplierId, "Quoted", userId, cancellationToken).ConfigureAwait(false);
        return (quotationId, docNo);
    }

    /// <summary>Returns the posted supplier responses linked to an RFQ for side-by-side evaluation.</summary>
    public async Task<IReadOnlyList<SupplierQuotationOffer>> CompareSupplierQuotationsAsync(
        long rfqId, CancellationToken cancellationToken = default)
    {
        var rfq = await _orders.FindByIdAsync(CommercialDocSide.Purchase, rfqId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Request for quotation was not found.");
        if (rfq.DocKind != CommercialDocKinds.RequestForQuotation)
            throw new InvalidOperationException("Supplier quotations can only be compared against a request for quotation.");
        var links = await _orders.GetLinksFromAsync(rfq.CompanyId, rfqId, cancellationToken).ConfigureAwait(false);
        var offers = new List<SupplierQuotationOffer>();
        foreach (var link in links.Where(x => x.SourceDocKind == CommercialDocKinds.RequestForQuotation &&
                     x.TargetDocKind == CommercialDocKinds.SupplierQuotation))
        {
            var quote = await _orders.FindByIdAsync(CommercialDocSide.Purchase, link.TargetDocId, cancellationToken).ConfigureAwait(false);
            if (quote is null || quote.Status != CommercialDocumentStatus.Posted ||
                quote.DocKind != CommercialDocKinds.SupplierQuotation)
                continue;
            var quotedLines = quote.Lines.Select(line => new SupplierQuotationLineOffer(
                line.LineNo,
                line.MaterialId,
                line.MaterialCode,
                line.Description,
                line.Unit,
                line.Qty,
                line.UnitPrice,
                line.DiscountPct,
                line.TaxRate,
                line.LineTotal,
                decimal.Round(line.LineTotal * quote.ExchangeRate, 4, MidpointRounding.AwayFromZero)))
                .ToArray();
            offers.Add(new SupplierQuotationOffer(
                quote.DocId, quote.DocNo, quote.PartyName ?? quote.PartyCode ?? "Unknown supplier",
                quote.CurrencyCode, quote.ExchangeRate, quote.Subtotal, quote.TaxAmount,
                quote.GrandTotal, quote.DocDate, quote.ValidTill, quote.DeliveryDate, quote.Status,
                quotedLines));
        }
        return offers.OrderBy(x => x.GrandTotal * x.ExchangeRate)
            .ThenBy(x => x.DeliveryDate ?? DateOnly.MaxValue)
            .ToArray();
    }

    /// <summary>
    /// Creates a draft PO from an accepted, unexpired supplier quotation.
    /// P2: with <paramref name="awardedLineNos"/> the award is a SPLIT
    /// award — the PO contains only the awarded SQ lines (per-line link
    /// rows are the PO lines' SourceLineNo). Without it, the whole
    /// quotation is awarded (the historical default). P3 fidelity: the
    /// SQ's currency/rate, payment terms, incoterm and external
    /// reference carry onto the PO header.
    /// </summary>
    public async Task<(long PurchaseOrderId, string PurchaseOrderNo)> CreatePurchaseOrderFromSupplierQuotationAsync(
        long supplierQuotationId, DateOnly orderDate, string userId,
        IReadOnlyCollection<int>? awardedLineNos = null,
        CancellationToken cancellationToken = default)
    {
        var quote = await _orders.FindByIdAsync(CommercialDocSide.Purchase, supplierQuotationId, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("Supplier quotation was not found.");
        if (quote.DocKind != CommercialDocKinds.SupplierQuotation || quote.Status != CommercialDocumentStatus.Posted)
            throw new InvalidOperationException("Only a posted supplier quotation can be converted to a purchase order.");
        if (quote.ValidTill is { } expiry && orderDate > expiry)
            throw new InvalidOperationException("The supplier quotation has expired; obtain a renewed offer before ordering.");
        var links = await _orders.GetLinksFromAsync(quote.CompanyId, quote.DocId, cancellationToken).ConfigureAwait(false);
        foreach (var link in links.Where(x => x.TargetDocKind == CommercialDocKinds.PurchaseOrder))
        {
            var existing = await _orders.FindByIdAsync(CommercialDocSide.Purchase, link.TargetDocId, cancellationToken).ConfigureAwait(false);
            if (existing is not null && existing.Status != CommercialDocumentStatus.Cancelled)
                throw new InvalidOperationException("This supplier quotation already has an active purchase order.");
        }

        var awarded = awardedLineNos is { Count: > 0 }
            ? quote.Lines.Where(line => awardedLineNos.Contains(line.LineNo)).ToArray()
            : quote.Lines.ToArray();
        if (awarded.Length == 0)
            throw new InvalidOperationException("A split award must name at least one supplier-quotation line.");

        var docNo = await _orders.NextDocNoAsync(
            CommercialDocSide.Purchase, quote.CompanyId, CommercialDocKinds.PurchaseOrder, cancellationToken).ConfigureAwait(false);
        var lines = awarded.Select(line => new CommercialLineDraft(
            line.MaterialId, line.MaterialCode, line.Description, line.Unit, line.Qty,
            line.UnitPrice, line.DiscountPct, line.TaxRate, line.WarehouseId, line.LineNo,
            UomFactor: line.UomFactor, LineRequiredBy: line.LineRequiredBy, TaxCode: line.TaxCode)).ToArray();
        // Award fidelity: the SQ stores its external reference + terms
        // in Notes ("Supplier quotation: <ref>\n<terms>") until P3's
        // header columns; recover both onto the PO header explicitly.
        string? externalRef = quote.ReferenceNo;
        string? terms = quote.PaymentTerms;
        if (externalRef is null && quote.Notes is { } sqNotes
            && sqNotes.StartsWith("Supplier quotation:", StringComparison.Ordinal))
        {
            var body = sqNotes["Supplier quotation:".Length..].Trim();
            var split = body.IndexOf('\n');
            externalRef = (split >= 0 ? body[..split] : body).Trim();
            if (split >= 0 && body[(split + 1)..].Trim() is { Length: > 0 } rest)
                terms ??= rest;
            if (externalRef.Length == 0) externalRef = null;
        }
        var draft = new CommercialDocumentDraft(
            quote.CompanyId, CommercialDocKinds.PurchaseOrder, docNo, orderDate,
            quote.PartyId, quote.PartyName, quote.WarehouseId, quote.CurrencyCode,
            quote.ExchangeRate, $"Created from supplier quotation {quote.DocNo}",
            lines, quote.PartyCode, quote.DeliveryDate, null,
            quote.CostCenter, quote.BranchName, WarehouseName: quote.WarehouseName,
            RequiredByDate: quote.RequiredByDate,
            PaymentTerms: terms, Incoterm: quote.Incoterm, ReferenceNo: externalRef);
        var orderId = await _orders.CreateLinkedDraftAsync(
            CommercialDocSide.Purchase, draft, CommercialDocKinds.SupplierQuotation,
            supplierQuotationId, userId, cancellationToken).ConfigureAwait(false);
        return (orderId, docNo);
    }

    private static void ValidateOrderDraft(CommercialDocumentDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (!IsOrderKind(draft.DocKind))
            throw new InvalidOperationException($"Document kind '{draft.DocKind}' is not an order kind.");
        if (draft.DeliveryDate is { } delivery && delivery < draft.DocDate)
            throw new InvalidOperationException("Delivery date cannot precede the order date.");
        if (draft.ValidTill is { } validTill && validTill < draft.DocDate)
            throw new InvalidOperationException("Validity date cannot precede the document date.");
        // A party named on the order must be a resolved master party:
        // free-text names post happily and fail only at conversion.
        if ((!string.IsNullOrWhiteSpace(draft.PartyCode) || !string.IsNullOrWhiteSpace(draft.PartyName))
            && draft.PartyId is null)
            throw new InvalidOperationException("The order party does not match a saved customer/supplier. Choose the party from the search list.");
        foreach (var line in draft.Lines)
        {
            if (line.Qty <= 0m)
                throw new InvalidOperationException("Order line quantities must be greater than zero.");
            if (line.UnitPrice < 0m)
                throw new InvalidOperationException("Order line prices cannot be negative.");
            if (line.MaterialId is null)
                throw new InvalidOperationException($"Order line '{line.MaterialCode}' does not match a saved material. Choose the material from the search list.");
        }
    }
}
