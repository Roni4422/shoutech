using System;
using System.Collections;
using System.Globalization;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Applies one predictable sort contract to every standard ERP grid:
/// first click ascending, second click on the same header descending.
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
        // Respect a window that explicitly disabled header sorting.
        if (grid.ReadLocalValue(DataGrid.CanUserSortColumnsProperty) ==
                System.Windows.DependencyProperty.UnsetValue)
            grid.CanUserSortColumns = true;
        grid.Sorting += (_, args) => Sort(grid, state, args);
    }

    public static ListSortDirection NextDirection(bool sameColumn, ListSortDirection? currentDirection)
    {
        // Owner 2027-01-01: first click on a header sorts ascending,
        // the second click on the same header sorts descending. The
        // sort never clears back to unsorted.
        if (!sameColumn || currentDirection != ListSortDirection.Ascending)
            return ListSortDirection.Ascending;

        return ListSortDirection.Descending;
    }

    /// <summary>True when this column can be sorted now: the grid
    /// and column allow sorting and a bound path exists. The
    /// header right-click menu offers Sort ascending/descending
    /// only then (Man 2026-12-24 header contract).</summary>
    public static bool CanSort(DataGrid grid, DataGridColumn column)
        => grid.CanUserSortColumns && column.CanUserSort
            && grid.ItemsSource is not null
            && !string.IsNullOrWhiteSpace(
                string.IsNullOrWhiteSpace(column.SortMemberPath)
                    ? GetBindingPath(column)
                    : column.SortMemberPath);

    /// <summary>Sort by one column in an explicit direction — the
    /// header menu's Sort ascending / Sort descending, sharing
    /// the exact mechanism (bound value, dictionary comparer,
    /// sort arrow, toggle state) with the header click.</summary>
    public static void SortBy(
        DataGrid grid, DataGridColumn column, ListSortDirection direction)
    {
        Attach(grid);
        if (States.TryGetValue(grid, out var state))
            Sort(grid, state, column, direction);
    }

    private static void Sort(DataGrid grid, SortState state, DataGridSortingEventArgs args)
    {
        args.Handled = true;
        var sameColumn = ReferenceEquals(state.Column, args.Column);
        Sort(grid, state, args.Column,
            NextDirection(sameColumn, state.Direction));
    }

    private static void Sort(
        DataGrid grid, SortState state,
        DataGridColumn column, ListSortDirection direction)
    {
        var propertyPath = column.SortMemberPath;
        if (string.IsNullOrWhiteSpace(propertyPath))
            propertyPath = GetBindingPath(column);

        if (string.IsNullOrWhiteSpace(propertyPath) || grid.ItemsSource is null)
            return;

        var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
        if (view is null || !view.CanSort)
            return;

        try
        {
            using (view.DeferRefresh())
            {
                view.SortDescriptions.Clear();
                if (TryGetIndexerKey(propertyPath, out var key))
                {
                    if (view is not ListCollectionView listView)
                        return;
                    listView.CustomSort = new DictionaryValueComparer(key, direction);
                }
                else
                {
                    if (view is ListCollectionView listView)
                        listView.CustomSort = null;
                    view.SortDescriptions.Add(new SortDescription(propertyPath, direction));
                }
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

    private static bool TryGetIndexerKey(string path, out string key)
    {
        key = string.Empty;
        if (path.Length < 3 || path[0] != '[' || path[^1] != ']')
            return false;

        key = path[1..^1].Trim();
        return key.Length > 0;
    }

    private sealed class DictionaryValueComparer : IComparer
    {
        private readonly string _key;
        private readonly ListSortDirection _direction;

        public DictionaryValueComparer(string key, ListSortDirection direction)
        {
            _key = key;
            _direction = direction;
        }

        public int Compare(object? left, object? right)
        {
            var leftValue = ReadDictionaryValue(left, _key);
            var rightValue = ReadDictionaryValue(right, _key);
            return _direction == ListSortDirection.Descending
                ? CompareValues(rightValue, leftValue)
                : CompareValues(leftValue, rightValue);
        }
    }

    private static object? ReadDictionaryValue(object? item, string key)
    {
        if (item is IDictionary<string, object?> generic
            && generic.TryGetValue(key, out var genericValue))
            return genericValue;

        if (item is IDictionary dictionary && dictionary.Contains(key))
            return dictionary[key];

        return null;
    }

    private static int CompareValues(object? left, object? right)
    {
        if (ReferenceEquals(left, right))
            return 0;
        if (left is null)
            return -1;
        if (right is null)
            return 1;

        if (left is IComparable comparable)
        {
            try
            {
                if (left.GetType() == right.GetType())
                    return comparable.CompareTo(right);

                var targetType = Nullable.GetUnderlyingType(left.GetType()) ?? left.GetType();
                var converted = Convert.ChangeType(right, targetType, CultureInfo.InvariantCulture);
                return comparable.CompareTo(converted);
            }
            catch (Exception ex)
            {
                // Mixed or non-convertible values fall back to stable
                // text comparison; the failure is catalog-reported.
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                    "GridSortBehavior.CompareValues");
            }
        }

        return StringComparer.CurrentCulture.Compare(
            Convert.ToString(left, CultureInfo.CurrentCulture),
            Convert.ToString(right, CultureInfo.CurrentCulture));
    }

    private static string? GetBindingPath(DataGridColumn column)
    {
        return column switch
        {
            DataGridBoundColumn bound when bound.Binding is Binding binding => binding.Path?.Path,
            _ => null
        };
    }
}
