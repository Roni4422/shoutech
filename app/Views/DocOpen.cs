using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Infrastructure;

namespace ShouTech.App.Views;

/// <summary>
/// Opens a source document/operation in its owning window
/// (Man 2026-12-25): report tables are fixed display only and
/// double-clicking a row opens the operation that created it.
/// One central opener shared by document search and every
/// report, so a kind always lands in the same window.
/// </summary>
internal static class DocOpen
{
    /// <summary>Opens by kind code (DocSearchService.Kinds) +
    /// identity. Returns false for a kind with no owning window.</summary>
    public static bool Open(Window owner, string kind, long docId, string docNo)
    {
        switch (kind)
        {
            case DocSearchService.Kinds.SalesOrder:
            case DocSearchService.Kinds.DeliveryNote:
            {
                var ord = new OrdWin(OrdKind.Sales) { Owner = owner };
                ord.Show();
                _ = ord.LoadOrderAsync(docId);
                return true;
            }
            case DocSearchService.Kinds.PurchaseOrder:
            case DocSearchService.Kinds.PurchaseReceipt:
            {
                var ord = new OrdWin(OrdKind.Purchase) { Owner = owner };
                ord.Show();
                _ = ord.LoadOrderAsync(docId);
                return true;
            }
            case DocSearchService.Kinds.PosSale:
                new PosSalesWin(docId) { Owner = owner }.Show();
                return true;
            case DocSearchService.Kinds.Journal:
            {
                if (AppHost.Journal is null || AppHost.JournalStore is null)
                    return false;
                var jrn = new JrnWin(AppHost.Journal, AppHost.JournalStore)
                    { Owner = owner };
                jrn.Show();
                _ = jrn.LoadByNumberAsync(docNo);
                return true;
            }
            case DocSearchService.Kinds.ReceiptVoucher:
            case DocSearchService.Kinds.PaymentVoucher:
            {
                if (AppHost.Journal is null || AppHost.JournalStore is null)
                    return false;
                var csh = new CshWin(
                    kind == DocSearchService.Kinds.ReceiptVoucher
                        ? CshKind.Receipt : CshKind.Payment,
                    AppHost.Journal, AppHost.JournalStore) { Owner = owner };
                csh.Show();
                _ = csh.LoadByNumberAsync(docNo);
                return true;
            }
            case DocSearchService.Kinds.ChequeIn:
            case DocSearchService.Kinds.ChequeOut:
            {
                var chq = new ChqWin(
                    kind == DocSearchService.Kinds.ChequeIn
                        ? ChqKind.Incoming : ChqKind.Outgoing)
                    { Owner = owner };
                chq.Show();
                _ = chq.LoadByBatchNumberAsync(docNo);
                return true;
            }
        }
        var invoiceKind = kind switch
        {
            DocSearchService.Kinds.SalesInvoice => (InvDocKind?)InvDocKind.SalesInvoice,
            DocSearchService.Kinds.PurchaseInvoice => (InvDocKind?)InvDocKind.PurchaseInvoice,
            DocSearchService.Kinds.SalesQuotation => (InvDocKind?)InvDocKind.Quotation,
            DocSearchService.Kinds.SalesReturn => (InvDocKind?)InvDocKind.SalesReturn,
            DocSearchService.Kinds.PurchaseReturn => (InvDocKind?)InvDocKind.PurchaseReturn,
            DocSearchService.Kinds.StockIn => (InvDocKind?)InvDocKind.StockIn,
            DocSearchService.Kinds.StockOut => (InvDocKind?)InvDocKind.StockOut,
            DocSearchService.Kinds.StockTransfer => (InvDocKind?)InvDocKind.StockTransfer,
            DocSearchService.Kinds.OpeningStock => (InvDocKind?)InvDocKind.OpeningStock,
            DocSearchService.Kinds.InventoryCount => (InvDocKind?)InvDocKind.InventoryCount,
            _ => null
        };
        if (invoiceKind is null || docId <= 0)
            return false;
        var win = new InvoiceWin(docId, invoiceKind.Value) { Owner = owner };
        if (win.LoadedDocumentId != docId)
        {
            win.Close();
            return false;
        }
        win.Show();
        return true;
    }

    /// <summary>
    /// Opens the source operation behind one report row. Rows
    /// carrying a source id + kind open directly; rows carrying
    /// only a document number resolve it exactly (permission-
    /// filtered, company-scoped) through DocSearchService and
    /// open when exactly one document bears that number.
    /// Aggregated rows with no single source return false.
    /// </summary>
    public static async Task<bool> TryOpenRowAsync(
        Window owner,
        IReadOnlyDictionary<string, object?> row,
        string companyCode,
        string userId)
    {
        // Explicit drill identity (_Doc*) wins over display
        // columns: a ledger row's DocNo is the JOURNAL number
        // while _DocNo is the source document number — preferring
        // DocNo opened invoices by journal number (or failed).
        var docNo = Text(row, "_DocNo", "SourceDocNo", "DocNo",
            "DocumentNo", "VoucherNo", "JournalNo");
        var rawKind = Text(row, "_DocKind", "SourceKind",
            "DocKind", "DocumentKind", "Kind", "MoveTypeCode");
        var kind = NormalizeKind(rawKind);
        var docId = Number(row, "_DocId", "SourceDocId", "DocId", "DocumentId");
        var journalNo = Text(row, "_JournalNo", "JournalNo");
        // RCV is both a purchase-receipt document kind and the
        // receipt-voucher journal series; a ledger row carrying
        // its journal number is the voucher.
        if (string.Equals(rawKind?.Trim(), "RCV",
                StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(journalNo))
            kind = DocSearchService.Kinds.ReceiptVoucher;
        if (kind is not null && (docId > 0 || !string.IsNullOrWhiteSpace(docNo)))
        {
            if (Open(owner, kind, docId, docNo ?? string.Empty))
                return true;
            // Source document could not open directly (e.g. an
            // invoice line whose source id is not numeric): fall
            // back to the journal voucher that carries the line,
            // then to exact-number search below.
            if (!string.IsNullOrWhiteSpace(journalNo)
                && Open(owner, DocSearchService.Kinds.Journal, 0, journalNo))
                return true;
        }
        else if (!string.IsNullOrWhiteSpace(journalNo))
        {
            // Unknown source family (depreciation, manufacturing,
            // FX, opening...): the voucher itself is the source
            // operation the user can inspect.
            if (Open(owner, DocSearchService.Kinds.Journal, 0, journalNo))
                return true;
        }
        if (string.IsNullOrWhiteSpace(docNo)
            || AppHost.JournalStore is null)
            return false;
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            return false;
        var companyId = await AppHost.JournalStore
            .ResolveCompanyIdAsync(companyCode).ConfigureAwait(true);
        if (companyId == Guid.Empty)
            return false;
        var service = new DocSearchService(
            DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite",
            connectionString);
        var page = await service.SearchAsync(new DocSearchService.Request(
            companyId, AllowedKinds(), Query: docNo,
            Limit: DocSearchService.MaxLimit,
            PosOwnerScope: AppHost.Permissions.Has(PermCat.Pos.InvoiceCorrect)
                ? null : userId)).ConfigureAwait(true);
        var exact = page.Rows.Where(r =>
            string.Equals(r.DocNo, docNo, StringComparison.OrdinalIgnoreCase)
            && !r.Kind.StartsWith("ATT-", StringComparison.Ordinal)).ToList();
        if (exact.Count != 1)
            return false;
        var hit = exact[0];
        return Open(owner, hit.OwnerKind ?? hit.Kind,
            hit.OwnerDocId ?? hit.DocId ?? 0, hit.OwnerDocNo ?? hit.DocNo);
    }

    private static HashSet<string> AllowedKinds()
    {
        var allowed = new HashSet<string>();
        foreach (var kind in DocSearchService.Catalog)
        {
            var canView = kind.DocPermissionKey is { } docKey
                ? AppHost.Permissions.HasDoc(docKey, kind.GenericPermissionKey)
                : AppHost.Permissions.Has(kind.GenericPermissionKey);
            if (canView)
                allowed.Add(kind.Code);
        }
        return allowed;
    }

    internal static string? NormalizeKind(string? raw)
    {
        var value = (raw ?? string.Empty).Trim().ToUpperInvariant()
            .Replace("_", string.Empty).Replace("-", string.Empty)
            .Replace(" ", string.Empty);
        return value switch
        {
            "SAL" or "SALESINVOICE" or "SALE" => DocSearchService.Kinds.SalesInvoice,
            "SRT" or "SALESRETURN" => DocSearchService.Kinds.SalesReturn,
            "POS" or "POSSALE" => DocSearchService.Kinds.PosSale,
            "QUO" or "QUOTATION" or "SALESQUOTATION" => DocSearchService.Kinds.SalesQuotation,
            "SO" or "SALESORDER" => DocSearchService.Kinds.SalesOrder,
            "DLV" or "DELIVERYNOTE" => DocSearchService.Kinds.DeliveryNote,
            "PUR" or "PURCHASEINVOICE" or "PURCHASE" => DocSearchService.Kinds.PurchaseInvoice,
            "PRT" or "PURCHASERETURN" => DocSearchService.Kinds.PurchaseReturn,
            "PO" or "PURCHASEORDER" => DocSearchService.Kinds.PurchaseOrder,
            "RCV" or "PURCHASERECEIPT" or "RECEIPT" => DocSearchService.Kinds.PurchaseReceipt,
            "ENT" or "STOCKIN" or "ENTRY" => DocSearchService.Kinds.StockIn,
            "EXT" or "STOCKOUT" or "EXIT" => DocSearchService.Kinds.StockOut,
            "TRN" or "TRANSFER" or "TRANSFERIN" or "TRANSFEROUT"
                or "STOCKTRANSFER" => DocSearchService.Kinds.StockTransfer,
            "OPN" or "OPENINGSTOCK" or "OPENING" => DocSearchService.Kinds.OpeningStock,
            "CNT" or "COUNT" or "COUNTCLOSE" or "INVENTORYCOUNT"
                => DocSearchService.Kinds.InventoryCount,
            "JV" or "JOURNAL" or "JOURNALVOUCHER" => DocSearchService.Kinds.Journal,
            "VCHRCV" or "RECEIPTVOUCHER" => DocSearchService.Kinds.ReceiptVoucher,
            "VCHPAY" or "PAYMENTVOUCHER" => DocSearchService.Kinds.PaymentVoucher,
            "CHQIN" or "CHEQUEIN" => DocSearchService.Kinds.ChequeIn,
            "CHQOUT" or "CHEQUEOUT" => DocSearchService.Kinds.ChequeOut,
            // Journal source types for vouchers (RCV/PAY) and
            // cheque lifecycle entries: the owning window is the
            // voucher/cheque window, loaded by document number.
            "PAY" => DocSearchService.Kinds.PaymentVoucher,
            _ => null
        };
    }

    private static string? Text(
        IReadOnlyDictionary<string, object?> row, params string[] keys)
    {
        foreach (var key in keys)
            if (row.TryGetValue(key, out var value)
                && value is not null
                && !string.IsNullOrWhiteSpace(
                    Convert.ToString(value, CultureInfo.InvariantCulture)))
                return Convert.ToString(value, CultureInfo.InvariantCulture)!.Trim();
        return null;
    }

    private static long Number(
        IReadOnlyDictionary<string, object?> row, params string[] keys)
    {
        foreach (var key in keys)
            if (row.TryGetValue(key, out var value) && value is not null
                && long.TryParse(
                    Convert.ToString(value, CultureInfo.InvariantCulture),
                    NumberStyles.Integer, CultureInfo.InvariantCulture,
                    out var parsed) && parsed > 0)
                return parsed;
        return 0;
    }
}
