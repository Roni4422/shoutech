using System;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Interaction;

namespace ShouTech.App.Services;

/// <summary>Application-wide policy for editable and read-only data tables.
/// Domain windows own their columns and persistence; this engine owns shared
/// Excel-like interaction, virtualization and visual defaults.</summary>
public static class GridEngine
{
    /// <summary>Semantic document table tint (Man 2026-12-24):
    /// white zebra alternating with ONE distinct contrasting
    /// tint per document type, central mapping only.</summary>
    public static string DocumentTintKey(string documentKind) => documentKind switch
    {
        "SalesInvoice" or "PosSale" => "DocSaleRowBrush",
        "PurchaseInvoice" => "DocPurchaseRowBrush",
        "SalesReturn" => "DocSalesReturnRowBrush",
        "PurchaseReturn" => "DocPurchaseReturnRowBrush",
        "Voucher" or "CashVoucher" => "DocVoucherRowBrush",
        "ReceiptVoucher" => "DocReceiptRowBrush",
        "PaymentVoucher" => "DocPaymentRowBrush",
        "Journal" => "DocJournalRowBrush",
        "DailyJournal" => "DocDailyJournalRowBrush",
        "Cheque" => "DocChequeRowBrush",
        "StockIn" or "StockOut" or "StockTransfer" or "OpeningStock"
            or "InventoryCount" => "DocStockRowBrush",
        "Quotation" or "Order" => "DocOrderRowBrush",
        _ => "TableAlternateRowBrush"
    };

    public static void ApplyDocumentTint(DataGrid grid, string documentKind)
        => ApplyStandard(grid, "TableSurfaceBrush", DocumentTintKey(documentKind));

    public static void ApplyStandard(DataGrid grid, string rowBrushKey = "TableSurfaceBrush",
        string alternateRowBrushKey = "TableAlternateRowBrush", bool showRowNumbers = true,
        bool enableContextMenu = true)
    {
        ArgumentNullException.ThrowIfNull(grid);
        // Whole-program table contract (Man 2026-12-25): a table
        // fills its area, never begins mid-window at column width.
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.VerticalAlignment = VerticalAlignment.Stretch;
        if (double.IsFinite(grid.Width))
            grid.Width = double.NaN;
        if (double.IsFinite(grid.Height))
            grid.Height = double.NaN;
        grid.AutoGenerateColumns = false;
        grid.AlternationCount = 2;
        // Editable tables behave like spreadsheets: cells, not
        // entire rows, are active. READ-ONLY tables (reports,
        // search results) select the whole row so the selected
        // row visibly changes color. A window that explicitly
        // chose its contract locally (picker/search: FullRow)
        // always wins over both defaults.
        if (grid.ReadLocalValue(DataGrid.SelectionUnitProperty) == DependencyProperty.UnsetValue)
            grid.SelectionUnit = grid.IsReadOnly
                ? DataGridSelectionUnit.FullRow
                : DataGridSelectionUnit.CellOrRowHeader;
        if (grid.ReadLocalValue(DataGrid.SelectionModeProperty) == DependencyProperty.UnsetValue)
            grid.SelectionMode = grid.IsReadOnly
                ? DataGridSelectionMode.Single
                : DataGridSelectionMode.Extended;
        grid.EnableRowVirtualization = true;
        grid.EnableColumnVirtualization = true;
        VirtualizingPanel.SetIsVirtualizing(grid, true);
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(grid, true);
        if (grid.ReadLocalValue(DataGrid.HeadersVisibilityProperty) == DependencyProperty.UnsetValue)
            grid.HeadersVisibility = showRowNumbers ? DataGridHeadersVisibility.All : DataGridHeadersVisibility.Column;
        if (showRowNumbers || double.IsNaN(grid.RowHeaderWidth))
            grid.RowHeaderWidth = showRowNumbers ? 38 : 0;
        grid.CanUserResizeRows = false;
        grid.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        grid.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        grid.SetResourceReference(DataGrid.RowBackgroundProperty, rowBrushKey);
        grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, alternateRowBrushKey);
        // Explicit either way: the style default is numbers on,
        // so an opt-out must say so to the central behavior.
        DataGridTableBehavior.SetShowRowNumbers(grid, showRowNumbers);
        // Schedules present ruled, banded row space across the whole
        // grid area, not a blank void below the entered lines.
        DataGridTableBehavior.SetEnableScheduleFill(grid, true);
        DataGridTableBehavior.SetEnableCellInteraction(grid, true);
        if (enableContextMenu)
            DataGridTableBehavior.SetEnableStandardContextMenu(grid, true);
        GridSortBehavior.Attach(grid);
        GridSearchBehavior.Attach(grid);
    }
}
