using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShouTech.App.Interaction;
using ShouTech.App.Views;

namespace ShouTech.App.Services;

/// <summary>Application-wide policy for editable and read-only data tables.
/// Domain windows own their columns and persistence; this engine owns shared
/// Excel-like interaction, virtualization and visual defaults.</summary>
public static class GridEngine
{
    private static int GetGridOrdinal(Window owner, DataGrid target)
    {
        var grids = new List<DataGrid>();
        var seen = new HashSet<DataGrid>();
        CollectGrids(owner, grids, seen, visual: true);
        CollectGrids(owner, grids, seen, visual: false);
        var ordinal = grids.IndexOf(target);
        return ordinal >= 0 ? ordinal : grids.Count;
    }

    private static void CollectGrids(
        DependencyObject root, List<DataGrid> grids, HashSet<DataGrid> seen, bool visual)
    {
        if (root is DataGrid grid)
        {
            if (seen.Add(grid))
                grids.Add(grid);
            return;
        }

        if (visual)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
                CollectGrids(VisualTreeHelper.GetChild(root, index), grids, seen, visual: true);
        }
        else
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject dependency)
                    CollectGrids(dependency, grids, seen, visual: false);
        }
    }

    private static void AttachResponsiveLayout(DataGrid grid)
    {
        var owner = Window.GetWindow(grid);
        if (owner is null)
            return;
        if (!owner.IsLoaded)
        {
            owner.Loaded += (_, _) => AttachResponsiveLayout(grid);
            return;
        }

        if (owner is BaseWin baseWindow)
        {
            baseWindow.AttachDynamicGridLayout(grid);
            return;
        }

        GridLayoutBehavior.Attach(grid, owner, GetGridOrdinal(owner, grid));
    }

    /// <summary>Applies a stable document-family accent to one schedule only.
    /// It scopes semantic accent resources to the grid so sibling windows
    /// and the application-wide theme are never recolored.</summary>
    public static void ApplyDocumentAccent(DataGrid grid, string accentBrushKey)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (string.IsNullOrWhiteSpace(accentBrushKey))
            return;

        if (grid.TryFindResource(accentBrushKey) is not System.Windows.Media.SolidColorBrush source)
            return;

        var accent = source.Clone();
        var selected = new System.Windows.Media.SolidColorBrush(
            System.Windows.Media.Color.FromArgb(0x32, accent.Color.R, accent.Color.G, accent.Color.B));
        if (selected.CanFreeze)
            selected.Freeze();
        if (accent.CanFreeze)
            accent.Freeze();

        grid.Resources["AccentBrush"] = accent;
        grid.Resources["FocusRingBrush"] = accent;
        grid.Resources["TableHeaderBrush"] = accent;
        grid.Resources["TableHeaderBorderBrush"] = accent;
        grid.Resources["TableSelectedBrush"] = selected;
    }

    /// <summary>
    /// Lets designated descriptive columns consume the remaining viewport
    /// width so the table expands with its window instead of leaving a
    /// centered block of fixed-width columns.
    /// </summary>
    public static void ApplyFillColumns(DataGrid grid, params DataGridColumn[] columns)
    {
        ArgumentNullException.ThrowIfNull(grid);
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.VerticalAlignment = VerticalAlignment.Stretch;
        grid.MinWidth = 0;
        foreach (var column in columns)
        {
            if (column is not null)
                column.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        }
    }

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
        // Selection is resolved by VisuDataGridStyle from IsReadOnly.
        // Leave explicit per-window contracts (FullRow, Single, etc.) intact.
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
        grid.Loaded += (_, _) => AttachResponsiveLayout(grid);
        if (grid.IsLoaded)
            AttachResponsiveLayout(grid);
    }
}
