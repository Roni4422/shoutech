using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Localization;

namespace ShouTech.App.Services;

/// <summary>
/// Applies one predictable sort contract to every standard ERP grid:
/// first click descending, second click on the same header ascending.
/// Sorting is performed by the bound value, not its formatted cell text.
/// </summary>
public static class GridSortBehavior
{
    private sealed class SortState
    {
        public DataGridColumn? Column { get; set; }
        public ListSortDirection? Direction { get; set; }
    }

    private static readonly ConditionalWeakTable<DataGrid, SortState> States = new();

    public static void Attach(DataGrid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (States.TryGetValue(grid, out _))
            return;

        var state = new SortState();
        States.Add(grid, state);
        grid.CanUserSortColumns = true;
        grid.Sorting += (_, args) => Sort(grid, state, args);
    }

    public static ListSortDirection NextDirection(bool sameColumn, ListSortDirection? currentDirection)
    {
        if (!sameColumn || currentDirection != ListSortDirection.Descending)
            return ListSortDirection.Descending;

        return ListSortDirection.Ascending;
    }

    private static void Sort(DataGrid grid, SortState state, DataGridSortingEventArgs args)
    {
        args.Handled = true;

        var column = args.Column;
        var propertyPath = column.SortMemberPath;
        if (string.IsNullOrWhiteSpace(propertyPath))
            propertyPath = GetBindingPath(column);

        if (string.IsNullOrWhiteSpace(propertyPath) || grid.ItemsSource is null)
            return;

        var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
        if (view is null || !view.CanSort)
            return;

        var sameColumn = ReferenceEquals(state.Column, column);
        var direction = NextDirection(sameColumn, state.Direction);

        try
        {
            using (view.DeferRefresh())
            {
                view.SortDescriptions.Clear();
                view.SortDescriptions.Add(new SortDescription(propertyPath, direction));
            }

            foreach (var item in grid.Columns)
                item.SortDirection = null;

            column.SortDirection = direction;
            state.Column = column;
            state.Direction = direction;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(
                ErrorCodes.NonFatalInternalFailure,
                ex,
                "GridSortBehavior.Sort");
        }
    }

    private static string? GetBindingPath(DataGridColumn column)
    {
        return column switch
        {
            DataGridBoundColumn bound when bound.Binding is Binding binding => binding.Path?.Path,
            DataGridComboBoxColumn combo => (combo.SelectedValueBinding as Binding)?.Path?.Path
                ?? (combo.SelectedItemBinding as Binding)?.Path?.Path,
            _ => null
        };
    }
}
