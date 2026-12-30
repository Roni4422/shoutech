using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using ShouTech.App.Interaction;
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
        public bool SaveQueued { get; set; }
        // Only a real user layout change persists (studied pick from
        // work/quality-gate-37-42, Man 2026-12-30): opening a window
        // must not save the central default shape as a "user layout",
        // which defeated the name-first default on every reopen.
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
            Restore(grid, state);
            HookColumns(grid, state);
        };
        // Columns are often built after the grid first loads (report
        // definitions, tab content); hook late columns when they are
        // added. (Dec-16 regression fix: this used to subscribe to
        // LayoutUpdated, which fires on every layout pass of every
        // grid in every window and re-walked the column list.)
        grid.Columns.CollectionChanged += (_, _) => HookColumns(grid, state);
        grid.ColumnReordered += (_, _) => MarkUserLayoutChanged(grid);
        grid.ColumnDisplayIndexChanged += (_, _) => QueueSave(grid, state);
        grid.Unloaded += (_, _) => Save(grid, state);
        owner.Closed += (_, _) => Save(grid, state);

        if (grid.IsLoaded)
        {
            Restore(grid, state);
            HookColumns(grid, state);
        }
    }

    /// <summary>True when the user has a saved column layout for
    /// this grid. The central entry-table shape (name column
    /// first) is the DEFAULT order; a saved user order (header
    /// drag / reorder dialog, Man 2026-12-24) must survive every
    /// reopen and tab switch instead of being forced back and
    /// re-saved over the user's choice.</summary>
    /// <summary>Records that the USER changed this grid's column
    /// layout (header drag, right-click expand/shrink/move/hide,
    /// reorder dialog, fit). Central shape/fill passes never call
    /// this, so their widths/order are never persisted as user
    /// choice.</summary>
    public static void MarkUserLayoutChanged(DataGrid grid)
    {
        if (!States.TryGetValue(grid, out var state) || state.Restoring)
            return;
        state.UserLayoutChanged = true;
        QueueSave(grid, state);
    }

    public static bool HasSavedLayout(DataGrid grid)
    {
        if (!States.TryGetValue(grid, out var state))
            return false;
        var saved = WinPref.LoadReportColumns(state.Scope);
        return saved is { Count: > 0 };
    }

    // NOTE: no boundary-layout pass here. The previous pass ran on
    // every LayoutUpdated, un-stretched the grid to one physical edge
    // and rewrote every star (fill) column to Auto, which collapsed
    // the fill column and the schedule area in most windows and
    // fought virtualization. Column widths/order/visibility are the
    // only layout this behavior owns; the window owns placement and
    // the central style owns direction (RTL mirrors automatically).

    private static void Restore(DataGrid grid, GridState state)
    {
        var saved = WinPref.LoadReportColumns(state.Scope);
        if (saved is null || saved.Count == 0)
            return;

        state.Restoring = true;
        try
        {
            // Duplicate binding paths (e.g. two columns over one
            // property) must not abort the whole restore.
            var columns = new Dictionary<string, DataGridColumn>(StringComparer.Ordinal);
            for (var index = 0; index < grid.Columns.Count; index++)
                columns.TryAdd(ColumnKey(grid.Columns[index], index), grid.Columns[index]);

            foreach (var item in saved.OrderBy(item => item.Order))
            {
                if (!columns.TryGetValue(item.Key, out var column))
                    continue;
                // A saved layout must never reveal a permission-gated
                // column or hide a mandatory one (Man 2026-12-24).
                if (!DataGridTableBehavior.GetColumnChoosable(column))
                    continue;
                column.Visibility = item.Visible ||
                                    DataGridTableBehavior.GetColumnMandatory(column)
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                column.Width = SavedWidth(item, column.Width);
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
                    // A header gripper drag is the user resizing;
                    // central fill/star passes are not.
                    if (Mouse.LeftButton == MouseButtonState.Pressed)
                        MarkUserLayoutChanged(grid);
                    else
                        QueueSave(grid, state);
                });
            DependencyPropertyDescriptor.FromProperty(DataGridColumn.VisibilityProperty, typeof(DataGridColumn))
                ?.AddValueChanged(column, (_, _) => QueueSave(grid, state));
        }
    }

    private static string ColumnKey(DataGridColumn column, int index)
    {
        string? path = column switch
        {
            DataGridBoundColumn bound when bound.Binding is Binding binding => binding.Path?.Path,
            _ => null
        };
        return string.IsNullOrWhiteSpace(path) ? $"Column{index + 1}" : path.Trim();
    }

    /// <summary>Saved width with its unit: star stays star (fill
    /// survives reopen at any window size), auto stays auto,
    /// legacy records without a unit are pixel widths and the
    /// central fill pass re-stars the fill column after restore.</summary>
    public static DataGridLength SavedWidth(
        WinPref.ColumnRec item, DataGridLength current)
    {
        if (string.Equals(item.Unit, "Star", StringComparison.Ordinal))
            return new DataGridLength(
                item.Weight > 0 ? item.Weight : 1,
                DataGridLengthUnitType.Star);
        if (string.Equals(item.Unit, "Auto", StringComparison.Ordinal))
            return DataGridLength.Auto;
        if (string.Equals(item.Unit,
                "SizeToCells", StringComparison.Ordinal))
            return DataGridLength.SizeToCells;
        if (string.Equals(item.Unit,
                "SizeToHeader", StringComparison.Ordinal))
            return DataGridLength.SizeToHeader;
        return double.IsFinite(item.Width)
               && item.Width is > 30 and < 2400
            ? new DataGridLength(item.Width)
            : current;
    }

    /// <summary>Capture a column into a saved record preserving
    /// its width unit, for the windows that save column choices
    /// themselves instead of through this behavior.</summary>
    public static WinPref.ColumnRec Capture(
        string key, bool visible, int order, DataGridColumn column)
        => new()
        {
            Key = key,
            Visible = visible,
            Order = order,
            Width = column.Width.IsAbsolute
                ? column.Width.Value
                : column.ActualWidth > 0 ? column.ActualWidth : 100,
            Unit = column.Width.UnitType.ToString(),
            Weight = column.Width.UnitType
                == DataGridLengthUnitType.Star
                ? column.Width.Value : 0
        };

    private static void QueueSave(DataGrid grid, GridState state)
    {
        if (state.Restoring || state.SaveQueued || !state.UserLayoutChanged)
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
                    Width = column.Width.IsAbsolute
                        ? column.Width.Value
                        : double.IsFinite(column.ActualWidth)
                            && column.ActualWidth > 30
                            ? column.ActualWidth : 100,
                    Unit = column.Width.UnitType.ToString(),
                    Weight = column.Width.UnitType
                        == DataGridLengthUnitType.Star
                        ? column.Width.Value : 0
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
