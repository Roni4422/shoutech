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
    public static void ApplyStandard(DataGrid grid, string rowBrushKey = "TableSurfaceBrush",
        string alternateRowBrushKey = "TableAlternateRowBrush", bool showRowNumbers = true,
        bool enableContextMenu = true)
    {
        ArgumentNullException.ThrowIfNull(grid);
        grid.AutoGenerateColumns = false;
        grid.AlternationCount = 2;
        // Editable tables behave like spreadsheets: cells, not
        // entire rows, are active. READ-ONLY tables (reports,
        // search results) select the whole row so the selected
        // row visibly changes color instead of a lone cell
        // jumping around with no row highlight (2026-12-16).
        if (grid.IsReadOnly)
        {
            grid.SelectionUnit = DataGridSelectionUnit.FullRow;
            grid.SelectionMode = DataGridSelectionMode.Single;
        }
        else
        {
            grid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
            grid.SelectionMode = DataGridSelectionMode.Extended;
        }
        grid.EnableRowVirtualization = true;
        grid.EnableColumnVirtualization = true;
        VirtualizingPanel.SetIsVirtualizing(grid, true);
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        ScrollViewer.SetCanContentScroll(grid, true);
        grid.HeadersVisibility = showRowNumbers ? DataGridHeadersVisibility.All : DataGridHeadersVisibility.Column;
        grid.RowHeaderWidth = showRowNumbers ? 38 : 0;
        grid.CanUserResizeRows = false;
        grid.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        grid.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        grid.SetResourceReference(DataGrid.RowBackgroundProperty, rowBrushKey);
        grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, alternateRowBrushKey);
        if (showRowNumbers)
            DataGridTableBehavior.SetShowRowNumbers(grid, true);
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
