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
        // One visual contract for code-built and XAML grids. Existing
        // window/column-specific styles remain authoritative when supplied.
        if (grid.ReadLocalValue(FrameworkElement.StyleProperty) == DependencyProperty.UnsetValue)
            grid.SetResourceReference(FrameworkElement.StyleProperty, "VisuDataGridStyle");
        if (grid.ReadLocalValue(DataGrid.RowStyleProperty) == DependencyProperty.UnsetValue)
            grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        if (grid.ReadLocalValue(DataGrid.CellStyleProperty) == DependencyProperty.UnsetValue)
            grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        if (grid.ReadLocalValue(DataGrid.ColumnHeaderStyleProperty) == DependencyProperty.UnsetValue)
            grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");

        grid.AutoGenerateColumns = false;
        grid.AlternationCount = 2;
        // Preserve a window's explicit selection contract. Otherwise,
        // editable tables select cells while read-only tables select rows.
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
