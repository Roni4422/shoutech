using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Persists every table's column order, visibility, and user-resized width
/// in the current company/user preference bag. The owner window supplies
/// a stable per-window grid ordinal when no explicit grid name exists.
/// </summary>
public static class GridLayoutBehavior
{
    private sealed class GridState
    {
        public required string Scope { get; init; }
        public bool Restoring { get; set; }
        public bool Restored { get; set; }
        public bool HasSavedLayout { get; set; }
        public bool BoundaryApplied { get; set; }
        public bool HostRowPromoted { get; set; }
        public bool HostRowChecked { get; set; }
        public bool SaveQueued { get; set; }
        public bool UserLayoutChanged { get; set; }
        public HashSet<DataGridColumn> Hooked { get; } = new();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid, GridState> States = new();

    public static void Attach(DataGrid grid, Window owner, int ordinal)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(owner);
        if (States.TryGetValue(grid, out _))
            return;

        var company = AppState.CurrentCompanyCode ?? "no-company";
        var user = AppState.CurrentUser?.Username ?? "anonymous";
        var windowKey = owner.GetType().Name;
        var gridKey = string.IsNullOrWhiteSpace(grid.Name) ? $"Grid{ordinal + 1}" : grid.Name.Trim();
        var state = new GridState
        {
            Scope = $"{company}/{user}/Grid_{windowKey}_{gridKey}"
        };
        States.Add(grid, state);

        grid.Loaded += (_, _) =>
        {
            RestoreWhenReady(grid, state);
            ApplyBoundaryLayout(grid, state);
            ApplyResponsiveHostRow(grid, state);
            HookColumns(grid, state);
        };
        grid.LayoutUpdated += (_, _) =>
        {
            RestoreWhenReady(grid, state);
            ApplyBoundaryLayout(grid, state);
            ApplyResponsiveHostRow(grid, state);
            HookColumns(grid, state);
        };
        DependencyPropertyDescriptor.FromProperty(FrameworkElement.FlowDirectionProperty, typeof(DataGrid))
            ?.AddValueChanged(grid, (_, _) =>
            {
                grid.HorizontalAlignment = HorizontalAlignment.Stretch;
                grid.VerticalAlignment = VerticalAlignment.Stretch;
            });
        grid.ColumnReordered += (_, _) =>
        {
            state.UserLayoutChanged = true;
            QueueSave(grid, state);
        };
        grid.ColumnDisplayIndexChanged += (_, _) =>
        {
            state.UserLayoutChanged = true;
            QueueSave(grid, state);
        };
        grid.Unloaded += (_, _) => Save(grid, state);
        owner.Closed += (_, _) => Save(grid, state);

        if (grid.IsLoaded)
        {
            RestoreWhenReady(grid, state);
            ApplyBoundaryLayout(grid, state);
            ApplyResponsiveHostRow(grid, state);
            HookColumns(grid, state);
        }
    }

    private static void ApplyBoundaryLayout(DataGrid grid, GridState state)
    {
        // Stretch the table in both dimensions. Keep saved user widths intact;
        // otherwise let the most descriptive visible column absorb spare width.
        grid.HorizontalAlignment = HorizontalAlignment.Stretch;
        grid.VerticalAlignment = VerticalAlignment.Stretch;
        if (state.BoundaryApplied || state.HasSavedLayout || grid.Columns.Count == 0)
            return;

        var flexibleColumn = grid.Columns
            .Where(column => column.Visibility == Visibility.Visible)
            .Where(column => column is not DataGridCheckBoxColumn)
            .OrderByDescending(IsReadableColumn)
            .ThenByDescending(column => column.ActualWidth)
            .FirstOrDefault()
            ?? grid.Columns.LastOrDefault(column => column.Visibility == Visibility.Visible);
        if (flexibleColumn is null)
            return;

        flexibleColumn.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        state.BoundaryApplied = true;
    }

    private static bool IsReadableColumn(DataGridColumn column)
    {
        var identity = (column.SortMemberPath ?? string.Empty) + " "
            + (column.Header?.ToString() ?? string.Empty);
        return identity.Contains("Name", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Description", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Statement", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Item", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Account", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Customer", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Supplier", StringComparison.OrdinalIgnoreCase)
            || identity.Contains("Warehouse", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyResponsiveHostRow(DataGrid grid, GridState state)
    {
        if (state.HostRowChecked || !grid.IsLoaded || !grid.IsVisible)
            return;

        state.HostRowChecked = true;
        DependencyObject current = grid;
        while (true)
        {
            var parent = LogicalTreeHelper.GetParent(current)
                ?? VisualTreeHelper.GetParent(current);
            if (parent is null || parent is Window)
                return;

            if (parent is StackPanel stack && stack.Orientation == Orientation.Vertical)
                return;
            if (parent is ScrollViewer scroll
                && scroll.VerticalScrollBarVisibility != ScrollBarVisibility.Disabled)
                return;

            if (parent is Grid host && current is UIElement hostChild
                && host.RowDefinitions.Count > 1)
            {
                var rowIndex = Grid.GetRow(hostChild);
                if (rowIndex >= 0 && rowIndex < host.RowDefinitions.Count)
                {
                    var row = host.RowDefinitions[rowIndex];
                    var columnIndex = Grid.GetColumn(hostChild);
                    var hasSiblingInCell = host.Children
                        .OfType<UIElement>()
                        .Any(child => !ReferenceEquals(child, hostChild)
                            && child.Visibility == Visibility.Visible
                            && Grid.GetRow(child) == rowIndex
                            && Grid.GetColumn(child) == columnIndex);
                    if (row.Height.IsAuto && !hasSiblingInCell)
                    {
                        row.Height = new GridLength(1, GridUnitType.Star);
                        state.HostRowPromoted = true;
                        return;
                    }
                }
            }

            current = parent;
        }
    }

    private static void RestoreWhenReady(DataGrid grid, GridState state)
    {
        // Some report and lookup grids create their columns after Loaded.
        // Defer preference restoration until those dynamic columns exist.
        if (state.Restored || grid.Columns.Count == 0)
            return;

        state.HasSavedLayout = WinPref.LoadReportColumns(state.Scope) is { Count: > 0 };
        Restore(grid, state);
        state.Restored = true;
    }

    private static void Restore(DataGrid grid, GridState state)
    {
        var saved = WinPref.LoadReportColumns(state.Scope);
        if (saved is null || saved.Count == 0)
            return;

        state.Restoring = true;
        try
        {
            var columns = grid.Columns
                .Select((column, index) => (Column: column, Key: ColumnKey(column, index)))
                .ToDictionary(item => item.Key, item => item.Column, StringComparer.Ordinal);

            foreach (var item in saved.OrderBy(item => item.Order))
            {
                if (!columns.TryGetValue(item.Key, out var column))
                    continue;
                column.Visibility = item.Visible ? Visibility.Visible : Visibility.Collapsed;
                if (double.IsFinite(item.Width) && item.Width is > 30 and < 2400)
                    column.Width = new DataGridLength(item.Width);
            }

            foreach (var item in saved.OrderBy(item => item.Order))
            {
                if (columns.TryGetValue(item.Key, out var column)
                    && item.Order >= 0 && item.Order < grid.Columns.Count)
                    column.DisplayIndex = item.Order;
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, ex, "GridLayoutBehavior.Restore");
        }
        finally
        {
            grid.Dispatcher.BeginInvoke(new Action(() => state.Restoring = false), DispatcherPriority.Loaded);
        }
    }

    private static void HookColumns(DataGrid grid, GridState state)
    {
        foreach (var column in grid.Columns)
        {
            if (!state.Hooked.Add(column))
                continue;

            DependencyPropertyDescriptor.FromProperty(DataGridColumn.WidthProperty, typeof(DataGridColumn))
                ?.AddValueChanged(column, (_, _) =>
                {
                    if (!state.Restoring
                        && Mouse.LeftButton == MouseButtonState.Pressed
                        && grid.IsMouseOver)
                    {
                        state.UserLayoutChanged = true;
                        QueueSave(grid, state);
                    }
                });
            DependencyPropertyDescriptor.FromProperty(DataGridColumn.VisibilityProperty, typeof(DataGridColumn))
                ?.AddValueChanged(column, (_, _) =>
                {
                    if (state.Restoring)
                        return;
                    state.UserLayoutChanged = true;
                    QueueSave(grid, state);
                });
        }
    }

    private static string ColumnKey(DataGridColumn column, int index)
    {
        string? path = column switch
        {
            DataGridBoundColumn bound when bound.Binding is Binding binding => binding.Path?.Path,
            DataGridComboBoxColumn combo => (combo.SelectedValueBinding as Binding)?.Path?.Path
                ?? (combo.SelectedItemBinding as Binding)?.Path?.Path,
            _ => null
        };
        return string.IsNullOrWhiteSpace(path) ? $"Column{index + 1}" : path.Trim();
    }

    private static void QueueSave(DataGrid grid, GridState state)
    {
        if (state.Restoring || !state.UserLayoutChanged || state.SaveQueued)
            return;
        state.SaveQueued = true;
        grid.Dispatcher.BeginInvoke(new Action(() =>
        {
            state.SaveQueued = false;
            Save(grid, state);
        }), DispatcherPriority.Background);
    }

    private static void Save(DataGrid grid, GridState state)
    {
        if (state.Restoring || !state.UserLayoutChanged || grid.Columns.Count == 0)
            return;
        try
        {
            var records = grid.Columns
                .Select((column, index) => new WinPref.ColumnRec
                {
                    Key = ColumnKey(column, index),
                    Visible = column.Visibility == Visibility.Visible,
                    Order = column.DisplayIndex,
                    Width = double.IsFinite(column.ActualWidth) && column.ActualWidth > 30
                        ? column.ActualWidth
                        : column.Width.IsAbsolute ? column.Width.Value : 100
                })
                .ToList();
            WinPref.SaveReportColumns(state.Scope, records);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, ex, "GridLayoutBehavior.Save");
        }
    }
}
