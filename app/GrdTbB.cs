using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Interaction;

/// <summary>One audited report row (Man 2026-12-30): returned by
/// the provider registered through
/// <see cref="DataGridTableBehavior.SetRowAuditProvider"/> for a
/// row that has been audited, null for a row that has not. The
/// tooltip says who audited it and when; the central behavior
/// paints the checked indicator beside the row number and the
/// permanent light-green line highlight from this alone.</summary>
public sealed record RowAuditInfo(string Tooltip);

/// <summary>
/// Standard Excel-like table behavior used by every DataGrid in the ERP.
/// Provides row selection, a consistent right-click menu, row insertion/deletion,
/// row-height expansion and copy helpers without requiring per-window XAML.
/// Also owns the keyboard contract for every grid: Enter commits the cell and
/// moves to the next editable cell in reading order (Shift+Enter reverses),
/// wrapping across rows instead of dropping down the column.
/// </summary>
public static class DataGridTableBehavior
{
    public static readonly DependencyProperty EnableStandardContextMenuProperty =
        DependencyProperty.RegisterAttached(
            "EnableStandardContextMenu",
            typeof(bool),
            typeof(DataGridTableBehavior),
            new PropertyMetadata(false, OnEnableChanged));

    private const double NormalRowHeight = 22d;
    private const double ExpandedRowHeight = 38d;

    public static void SetEnableStandardContextMenu(DependencyObject element, bool value) =>
        element.SetValue(EnableStandardContextMenuProperty, value);

    public static bool GetEnableStandardContextMenu(DependencyObject element) =>
        (bool)element.GetValue(EnableStandardContextMenuProperty);

    // ------------------------------------------------------------------
    // Right-mouse mechanism (Man 2026-12-24): ONE central mechanism for
    // every table. Right-click on a column header controls showing /
    // hiding columns (checkboxes, Table Properties rule: only adding /
    // removing columns). Right-click on a cell gives the actions of
    // that table's family: invoices a rich data/table set, vouchers
    // their own set (debit/credit), cards/units theirs, reports and
    // pickers read-only actions only. Fields outside tables are the
    // BaseWin central menu, a different set again. Phenix / Sahli Soft
    // are functional reference only; the sets below are ShouTech's own
    // and every entry performs a real action or does not appear.
    // ------------------------------------------------------------------

    /// <summary>Table family deciding the cell right-click set.</summary>
    public enum GridCtxFamily
    {
        Entry,
        Invoice,
        Voucher,
        Card,
        Report,
        Picker
    }

    public static readonly DependencyProperty ContextFamilyProperty =
        DependencyProperty.RegisterAttached(
            "ContextFamily",
            typeof(GridCtxFamily),
            typeof(DataGridTableBehavior),
            new PropertyMetadata(GridCtxFamily.Entry));

    public static void SetContextFamily(DependencyObject element, GridCtxFamily value) =>
        element.SetValue(ContextFamilyProperty, value);

    public static GridCtxFamily GetContextFamily(DependencyObject element) =>
        (GridCtxFamily)element.GetValue(ContextFamilyProperty);

    /// <summary>Explicit opt-out from the central selection contract
    /// for the rare grid whose selection is its function (analysis
    /// pivot cell drill, commission multi-settle). Every other grid
    /// is normalized by read-only state, whenever that state flips:
    /// assignment order in a window constructor must never leave a
    /// report selecting cells or an entry grid selecting whole rows
    /// (the F2Ui order defect behind "some grids" not painting the
    /// clicked row, Man 2026-12-30).</summary>
    public static readonly DependencyProperty PreserveSelectionContractProperty =
        DependencyProperty.RegisterAttached(
            "PreserveSelectionContract",
            typeof(bool),
            typeof(DataGridTableBehavior),
            new PropertyMetadata(false));

    public static void SetPreserveSelectionContract(DependencyObject element, bool value) =>
        element.SetValue(PreserveSelectionContractProperty, value);

    public static bool GetPreserveSelectionContract(DependencyObject element) =>
        (bool)element.GetValue(PreserveSelectionContractProperty);

    /// <summary>One selection contract program-wide: read-only
    /// report/picker grids select the whole row (one uniform
    /// colour); editable entry grids select cells with range
    /// support. Re-applied on every IsReadOnly flip.</summary>
    public static void NormalizeSelectionContract(DataGrid grid)
    {
        if (GetPreserveSelectionContract(grid))
            return;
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
    }

    /// <summary>Central chrome styles for a grid that did not choose
    /// its own: without these a local Style assignment (or a plain
    /// dialog outside BaseWin) falls back to WPF default cell/row
    /// paint — focus rectangle, system highlight, bordered editor.</summary>
    public static void EnsureCentralStyles(DataGrid grid)
    {
        if (grid.ReadLocalValue(FrameworkElement.StyleProperty)
                == DependencyProperty.UnsetValue)
            grid.SetResourceReference(
                FrameworkElement.StyleProperty, "VisuDataGridStyle");
        if (grid.ReadLocalValue(DataGrid.ColumnHeaderStyleProperty)
                == DependencyProperty.UnsetValue)
            grid.SetResourceReference(
                DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        if (grid.ReadLocalValue(DataGrid.RowHeaderStyleProperty)
                == DependencyProperty.UnsetValue)
            grid.SetResourceReference(
                DataGrid.RowHeaderStyleProperty, "VisuDataGridRowHeaderStyle");
        if (grid.ReadLocalValue(DataGrid.RowStyleProperty)
                == DependencyProperty.UnsetValue)
            grid.SetResourceReference(
                DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        if (grid.ReadLocalValue(DataGrid.CellStyleProperty)
                == DependencyProperty.UnsetValue)
            grid.SetResourceReference(
                DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        grid.BorderThickness = new Thickness(0);
        grid.GridLinesVisibility = DataGridGridLinesVisibility.None;
        grid.FocusVisualStyle = null;
    }

    /// <summary>Mandatory column: shown in the header checkbox list
    /// checked and locked, so it can never be hidden (invoice core
    /// columns, unit + equivalent, account + debit + credit).</summary>
    public static readonly DependencyProperty ColumnMandatoryProperty =
        DependencyProperty.RegisterAttached(
            "ColumnMandatory",
            typeof(bool),
            typeof(DataGridTableBehavior),
            new PropertyMetadata(false));

    public static void SetColumnMandatory(DependencyObject element, bool value) =>
        element.SetValue(ColumnMandatoryProperty, value);

    public static bool GetColumnMandatory(DependencyObject element) =>
        (bool)element.GetValue(ColumnMandatoryProperty);

    /// <summary>False removes a column from the header checkbox list
    /// entirely (permission-gated columns such as invoice margin):
    /// right-click must never reveal what the user may not see.</summary>
    public static readonly DependencyProperty ColumnChoosableProperty =
        DependencyProperty.RegisterAttached(
            "ColumnChoosable",
            typeof(bool),
            typeof(DataGridTableBehavior),
            new PropertyMetadata(true));

    public static void SetColumnChoosable(DependencyObject element, bool value) =>
        element.SetValue(ColumnChoosableProperty, value);

    public static bool GetColumnChoosable(DependencyObject element) =>
        (bool)element.GetValue(ColumnChoosableProperty);

    /// <summary>Family for an owner window, by window identity. One
    /// mapping for the whole program; BaseWin stamps it on every grid
    /// it attaches and style-only grids fall back to it at menu time.</summary>
    public static GridCtxFamily FamilyForWindow(Window? owner)
    {
        if (owner == null)
            return GridCtxFamily.Entry;
        for (var type = owner.GetType(); type != null; type = type.BaseType)
        {
            if (type.Name == "RptBase")
                return GridCtxFamily.Report;
        }
        return owner.GetType().Name switch
        {
            "InvoiceWin" or "OrdWin" or "PosWin" or "PosSalesWin" or
            "PosReturnWin" or "RmaWin" or "SalDlW" or "SupQtW" or
            "PurRqW" or "ComIvW" => GridCtxFamily.Invoice,
            "JrnWin" or "CshWin" or "ChqWin" or "PayRecWin" or
            "InvPayWin" or "BankRecWin" or "RecurWin" => GridCtxFamily.Voucher,
            "MatCard" or "CstCard" or "AccCard" or "BnkCard" or
            "CcCard" or "CurCard" or "RepCard" or "ClsWin" or
            "WhsWin" or "MtGrW" or "BinWin" or "SerWin" or
            "SplWin" => GridCtxFamily.Card,
            "PickWin" or "PtySrW" or "BatSrW" or "DocSearchWin"
                => GridCtxFamily.Picker,
            var name when name.Contains("Rpt", StringComparison.Ordinal) ||
                          name.Contains("Report", StringComparison.Ordinal)
                => GridCtxFamily.Report,
            _ => GridCtxFamily.Entry
        };
    }

    /// <summary>True when the right-click landed on a column header
    /// (not a cell, not the row header): the header menu, never the
    /// cell menu, belongs there.</summary>
    public static bool IsColumnHeader(DependencyObject? source) =>
        FindParent<System.Windows.Controls.Primitives.DataGridColumnHeader>(source) != null;

    /// <summary>True when the right-click landed on the service
    /// row-number cell (Man 2026-12-24): that cell owns the row
    /// menu (audit mark colours, insert/delete/duplicate line),
    /// never the cell menu and never the column menu.</summary>
    public static bool IsRowHeader(DependencyObject? source) =>
        FindParent<System.Windows.Controls.Primitives.DataGridRowHeader>(source) != null;

    // Windows with genuinely window-owned cell actions (invoice price
    // levels, stock-count verbs, report row actions) register them
    // here instead of subscribing ContextMenuOpening themselves:
    // handler order then cannot clobber the central menu, and the
    // header menu always wins on a header right-click.
    private sealed class CellMenuState
    {
        public Func<ContextMenu?>? Factory;
        public Action<ContextMenu>? Augment;
        // Audit-mark persistence for a SAVED document line: the
        // window writes the colour straight to the stored line
        // (posted documents included — marking is audit, not an
        // edit of the document) and returns true. False/null =
        // the mark rides the row model and persists on Save.
        public Func<object, string?, bool>? MarkPersist;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid, CellMenuState>
        CellMenuStates = new();

    // Column layout (Man 2026-12-24): every table header supports
    // expand column, shrink back to the column's default width,
    // move/reorder columns and dragging a header to a new place.
    // Order, visibility and widths persist per company/user/window/
    // table through GridLayoutBehavior (BaseWin attaches it; named
    // grids in other windows attach centrally on load below).
    private sealed class ColumnLayoutState
    {
        public DataGridLength DefaultWidth;
        public bool HasDefault;
        public bool Expanded;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGridColumn, ColumnLayoutState>
        ColumnLayoutStates = new();

    private static ColumnLayoutState LayoutStateOf(DataGridColumn column) =>
        ColumnLayoutStates.GetOrCreateValue(column);

    private static void CaptureDefaultWidths(DataGrid grid)
    {
        foreach (var column in grid.Columns)
        {
            var state = LayoutStateOf(column);
            if (state.HasDefault)
                continue;
            state.DefaultWidth = column.Width;
            state.HasDefault = true;
        }
    }

    private static void Grid_ColumnsChangedForLayout(object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        if (sender is DataGrid grid)
            CaptureDefaultWidths(grid);
    }

    private static void Grid_LoadedForLayout(object sender, RoutedEventArgs e)
    {
        if (sender is not DataGrid grid)
            return;
        // Dragging a header to a new place (e.g. barcode after sale)
        // and resizing by the gripper work in every table.
        grid.CanUserReorderColumns = true;
        grid.CanUserResizeColumns = true;
        CaptureDefaultWidths(grid);
        // Named grids outside BaseWin still persist their layout;
        // unnamed grids keep the BaseWin ordinal scope.
        if (!string.IsNullOrWhiteSpace(grid.Name) &&
            Window.GetWindow(grid) is { } owner)
            GridLayoutBehavior.Attach(grid, owner, 0);
    }

    /// <summary>Window-owned cell menu replacing the family set
    /// (header right-click still gets the central column menu).</summary>
    public static void SetCellMenuFactory(DataGrid grid, Func<ContextMenu?> factory)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(factory);
        CellMenuStates.GetOrCreateValue(grid).Factory = factory;
        SetEnableStandardContextMenu(grid, true);
    }

    /// <summary>Registers how an audit mark on a saved document
    /// line persists immediately (see CellMenuState.MarkPersist).</summary>
    public static void SetMarkPersist(DataGrid grid,
        Func<object, string?, bool> persist)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(persist);
        CellMenuStates.GetOrCreateValue(grid).MarkPersist = persist;
        SetEnableStandardContextMenu(grid, true);
    }

    /// <summary>Window-owned actions appended to the family set.</summary>
    public static void SetCellMenuAugment(DataGrid grid, Action<ContextMenu> augment)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(augment);
        CellMenuStates.GetOrCreateValue(grid).Augment = augment;
        SetEnableStandardContextMenu(grid, true);
    }

    // ------------------------------------------------------------------
    // Excel-like row numbers (owner grid spec 2026-11-24 15:07 item 1):
    // a fixed row-header column whose cells carry the 1-based row
    // position — chrome, not editable data. LoadingRow stamps the
    // number per realized row, so virtualized grids with countless
    // rows stay correct (GetIndex is the item's position in the view,
    // O(1)). Opt in per grid: SetShowRowNumbers(grid, true).
    // ------------------------------------------------------------------

    public static readonly DependencyProperty ShowRowNumbersProperty =
        DependencyProperty.RegisterAttached(
            "ShowRowNumbers",
            typeof(bool),
            typeof(DataGridTableBehavior),
            new PropertyMetadata(false, OnShowRowNumbersChanged));

    public static void SetShowRowNumbers(DependencyObject element, bool value) =>
        element.SetValue(ShowRowNumbersProperty, value);

    public static bool GetShowRowNumbers(DependencyObject element) =>
        (bool)element.GetValue(ShowRowNumbersProperty);

    /// <summary>Width of the row-number column (Man 2026-12-30):
    /// as small as the largest number needs and no more — the
    /// digit count of the biggest row number times one bold-11
    /// digit (about 7.5px) plus a small padding (8px), with a
    /// reasonable 18px floor for one-digit tables. The column
    /// grows by the least amount when the number gains a digit.
    /// <paramref name="auditSpace"/> adds exactly 16px for the
    /// audited-row check indicator (a 14px scaled check box plus
    /// its 2px gap) and is passed only while audited rows exist,
    /// so an unaudited table never carries empty check space.
    /// Pure and static so the sizing contract is testable.</summary>
    public static double RowNumberWidth(int rowCount, bool auditSpace)
    {
        var digits = rowCount <= 0
            ? 1
            : rowCount.ToString(CultureInfo.InvariantCulture).Length;
        var width = Math.Max(18d, digits * 7.5d + 8d);
        return auditSpace ? width + 16d : width;
    }

    // Report row audit (Man 2026-12-30): a report registers how
    // to tell whether one of its rows has been audited. Only an
    // audited row shows a check indicator beside its number —
    // never an empty check box on every line — with a permanent
    // light-green highlight across the line; the orange
    // selection colour wins only while the row is selected.
    private sealed class RowAuditState
    {
        public Func<object, RowAuditInfo?>? Provider;
        public Func<bool>? HasAuditedRows;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid, RowAuditState>
        RowAuditStates = new();

    /// <summary>Registers (or, with a null provider, removes)
    /// the row-audit provider of a report grid.
    /// <paramref name="provider"/> returns the audit info of one
    /// row item, or null when that row is not audited;
    /// <paramref name="hasAuditedRows"/> tells whether any row
    /// is audited right now and alone decides whether the number
    /// column carries the 16px check-indicator space — supply it
    /// whenever audited rows can exist, or the indicator crowds
    /// the number. Registering repaints and resizes at once;
    /// after the audit state changes without re-registering, call
    /// <see cref="RefreshRowNumbers"/>.</summary>
    public static void SetRowAuditProvider(DataGrid grid,
        Func<object, RowAuditInfo?>? provider,
        Func<bool>? hasAuditedRows)
    {
        ArgumentNullException.ThrowIfNull(grid);
        if (provider == null)
            RowAuditStates.Remove(grid);
        else
        {
            var state = RowAuditStates.GetOrCreateValue(grid);
            state.Provider = provider;
            state.HasAuditedRows = hasAuditedRows;
        }
        ApplyRowHeaderWidth(grid);
        RefreshRowNumbers(grid);
    }

    private static RowAuditInfo? RowAuditOf(DataGrid grid, object? item)
    {
        if (item == null ||
            !RowAuditStates.TryGetValue(grid, out var state) ||
            state.Provider == null)
            return null;
        try
        {
            return state.Provider(item);
        }
        catch (Exception exAudit)
        {
            // A faulty provider must not lose the row number:
            // report numbered, paint the row unaudited.
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exAudit, "DataGridTableBehavior.RowAuditProvider");
            return null;
        }
    }

    private static bool HasAuditSpace(DataGrid grid)
    {
        if (!RowAuditStates.TryGetValue(grid, out var state) ||
            state.Provider == null || state.HasAuditedRows == null)
            return false;
        try
        {
            return state.HasAuditedRows();
        }
        catch (Exception exAudit)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exAudit, "DataGridTableBehavior.RowAuditHasRows");
            return false;
        }
    }

    /// <summary>The computed width governs the number column
    /// always (Man 2026-12-30): the strip is fixed chrome the
    /// user does not resize, so no earlier or wider value is
    /// preserved — it fits the largest number, plus the check
    /// space only while audited rows exist, and shrinks back
    /// when they are gone.</summary>
    public static void ApplyRowHeaderWidth(DataGrid grid)
    {
        if (!GetShowRowNumbers(grid))
            return;
        var width = RowNumberWidth(grid.Items.Count, HasAuditSpace(grid));
        if (double.IsNaN(grid.RowHeaderWidth) ||
            Math.Abs(grid.RowHeaderWidth - width) > 0.01d)
            grid.RowHeaderWidth = width;
    }

    private static void OnShowRowNumbersChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
            return;

        if (e.NewValue is true)
        {
            // The service row-number column stands BEFORE the name
            // column in every entry table (Man 2026-12-24): a local
            // HeadersVisibility=Column / RowHeaderWidth=0 left over
            // in a window must not hide it (that is exactly how the
            // invoice lines lost their numbers). Only an explicit
            // ShowRowNumbers=false removes the column.
            grid.HeadersVisibility = DataGridHeadersVisibility.All;
            // Computed from the row count (and audited rows),
            // never the old fixed 38 (Man 2026-12-30).
            ApplyRowHeaderWidth(grid);
            grid.LoadingRow -= Grid_LoadingRowNumber;
            grid.LoadingRow += Grid_LoadingRowNumber;
            grid.UnloadingRow -= Grid_UnloadingRowNumber;
            grid.UnloadingRow += Grid_UnloadingRowNumber;
            grid.SelectionChanged -= Grid_RowMarkSelectionChanged;
            grid.SelectionChanged += Grid_RowMarkSelectionChanged;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged -=
                Grid_RowNumbersCollectionChanged;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged +=
                Grid_RowNumbersCollectionChanged;
            if (!RowNumberRegistry.Any(r =>
                    r.TryGetTarget(out var known) && ReferenceEquals(known, grid)))
                RowNumberRegistry.Add(new WeakReference<DataGrid>(grid));
        }
        else
        {
            grid.LoadingRow -= Grid_LoadingRowNumber;
            grid.UnloadingRow -= Grid_UnloadingRowNumber;
            grid.SelectionChanged -= Grid_RowMarkSelectionChanged;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged -=
                Grid_RowNumbersCollectionChanged;
            grid.HeadersVisibility = DataGridHeadersVisibility.Column;
            grid.RowHeaderWidth = 0;
        }
    }

    // Insert/delete/move/sort shifts every following number:
    // restamp the realized rows once the change settles.
    private static void Grid_RowNumbersCollectionChanged(object? sender,
        NotifyCollectionChangedEventArgs e)
    {
        foreach (var grid in RowNumberGrids())
            if (ReferenceEquals(grid.Items, sender))
                RefreshRowNumbers(grid);
    }

    // The grids carrying row numbers, found through their items
    // view owner: CollectionChanged sender is the view, not the
    // grid, so realized rows are restamped from the row side.
    // Weak registry of grids carrying row numbers (the
    // CollectionChanged sender is the items view, not the grid).
    private static readonly List<WeakReference<DataGrid>> RowNumberRegistry = new();

    private static IEnumerable<DataGrid> RowNumberGrids()
    {
        for (var i = RowNumberRegistry.Count - 1; i >= 0; i--)
        {
            if (RowNumberRegistry[i].TryGetTarget(out var grid))
            {
                if (GetShowRowNumbers(grid))
                    yield return grid;
            }
            else
                RowNumberRegistry.RemoveAt(i);
        }
    }

    /// <summary>Restamps every realized row's number, mark and
    /// audit indicator, and recomputes the number-column width
    /// from the current row count and audited-row presence, so
    /// the column widens by the check space when the first row
    /// is audited and shrinks back when none remain
    /// (Man 2026-12-30). Reports call this after their audit
    /// state changes.</summary>
    public static void RefreshRowNumbers(DataGrid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        grid.Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                ApplyRowHeaderWidth(grid);
                foreach (var row in FindVisualChildren<DataGridRow>(grid))
                    PaintRowNumberAndMark(grid, row);
            }
            catch (Exception exNumbers)
            {
                // Numbering chrome must never surface as the
                // generic dispatcher SYS-0002 (Man 2026-12-26,
                // Print Barcode): report numbered, keep the grid.
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                    exNumbers, "DataGridTableBehavior.RefreshRowNumbers");
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    private static void Grid_LoadingRowNumber(object? sender, DataGridRowEventArgs e)
    {
        if (sender is DataGrid grid)
            PaintRowNumberAndMark(grid, e.Row);
    }

    private static void Grid_UnloadingRowNumber(object? sender, DataGridRowEventArgs e)
    {
        // Recycled rows must not carry the previous line's mark
        // colour or number into the next line.
        e.Row.ClearValue(DataGridRow.BackgroundProperty);
        e.Row.Header = null;
    }

    private static void Grid_RowMarkSelectionChanged(object sender,
        SelectionChangedEventArgs e)
    {
        // Selection colour wins while a marked row is selected;
        // the mark tint returns when selection moves away. The
        // row-number cell keeps the strong mark colour either way.
        if (sender is DataGrid grid)
            RefreshRowNumbers(grid);
    }

    /// <summary>Stamps the 1-based Western-digit row number and
    /// the audit-mark colours (strong on the number cell, tint
    /// across the line) on one realized row. Every number stands
    /// between its own top and bottom border, aligned with its
    /// row's edges (Man 2026-12-30), and an audited report row
    /// carries its checked indicator beside the number with the
    /// permanent light-green line highlight.</summary>
    private static void PaintRowNumberAndMark(DataGrid grid, DataGridRow row)
    {
      try
      {
        var index = row.GetIndex();
        if (index < 0)
            return;
        // Western digits 1234567890 in every language (Man rule):
        // CurrentCulture turned these Arabic-Indic under ar.
        var number = (index + 1).ToString(CultureInfo.InvariantCulture);
        var mark = RowMarkOf(row.Item);
        var audit = RowAuditOf(grid, row.Item);
        var numberText = new TextBlock
        {
            FlowDirection = FlowDirection.LeftToRight,
            Text = number,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        FrameworkElement content = numberText;
        if (audit != null)
        {
            // The check box appears ONLY on an audited row, as an
            // indicator beside the number — never an empty box on
            // every line (Man 2026-12-30). It is not an editor:
            // not focusable, not a tab stop, hit-test invisible,
            // so it steals neither focus nor clicks; the tooltip
            // therefore lives on the number cell itself. The 20px
            // Win11 box is scaled to 14px so indicator plus its
            // 2px gap is exactly the 16px RowNumberWidth adds.
            // Number first, indicator after it: in the LTR header
            // strip the number keeps the reading-start side and
            // the indicator sits toward the cells in both
            // directions.
            var check = new CheckBox
            {
                IsChecked = true,
                Focusable = false,
                IsTabStop = false,
                IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(2, 0, 0, 0),
                LayoutTransform = new ScaleTransform(0.7d, 0.7d),
                ToolTip = string.IsNullOrWhiteSpace(audit.Tooltip)
                    ? null
                    : audit.Tooltip
            };
            var panel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                FlowDirection = FlowDirection.LeftToRight,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            panel.Children.Add(numberText);
            panel.Children.Add(check);
            content = panel;
        }
        // The cell content fills the whole header cell (the row
        // header style stretches its content), so its 1px top and
        // bottom borders sit exactly on this row's two edges at
        // any scroll, sort or row height. The right border stays
        // where it was — on the row-header style alone — so no
        // edge is drawn twice.
        var cell = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(0, 1, 0, 1),
            SnapsToDevicePixels = true,
            Child = content
        };
        cell.SetResourceReference(Border.BorderBrushProperty, "DividerBrush");
        if (mark != null)
        {
            // A colour mark and an audit can meet on one row:
            // the mark keeps the number cell, the audit keeps
            // its check indicator and the green line highlight.
            cell.Background = MarkBrush(mark, strong: true);
            numberText.Foreground = Brushes.Black;
        }
        else
            // Transparent, not null: the header surface shows
            // through, and the whole cell stays hit-testable so
            // the audit tooltip answers anywhere on the number.
            cell.Background = Brushes.Transparent;
        if (audit != null && !string.IsNullOrWhiteSpace(audit.Tooltip))
            cell.ToolTip = audit.Tooltip;
        row.Header = cell;
        if (row.IsSelected || row.IsKeyboardFocusWithin)
            // The orange selection colour wins while the row is
            // selected/focused; the tint returns after.
            row.ClearValue(DataGridRow.BackgroundProperty);
        else if (audit != null)
            // Permanent light-green audited highlight (#DCF2E2,
            // the green mark tint) across the whole line.
            row.Background = MarkBrush("green", strong: false);
        else if (mark != null)
            row.Background = MarkBrush(mark, strong: false);
        else
            row.ClearValue(DataGridRow.BackgroundProperty);
      }
      catch (Exception exPaint)
      {
        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
            exPaint, "DataGridTableBehavior.PaintRowNumberAndMark");
      }
    }

    // ------------------------------------------------------------------
    // Audit line marks (Man 2026-12-24): an auditor colours a line
    // (yellow = check, green = agreed, red = problem, ...). The
    // stored value is one of the fixed English keys below; the
    // colour shows on the row-number cell and as a line tint.
    // Where the row model carries a writable MarkColor property
    // (invoice/journal lines) the mark rides the model and
    // persists with the document line (migration 201); on any
    // other table it is a session mark on the row object, so
    // reports and pickers can be marked while reviewing without
    // pretending to persist what has no stored line.
    // ------------------------------------------------------------------

    /// <summary>The fixed audit-mark colour keys, in menu order.</summary>
    public static readonly string[] MarkColorKeys =
        { "yellow", "green", "red", "blue", "orange", "purple" };

    /// <summary>Normalizes a stored mark value to a known key,
    /// or null for unmarked/unknown (unknown never paints).</summary>
    public static string? NormalizeMark(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var key = value.Trim().ToLowerInvariant();
        return MarkColorKeys.Contains(key) ? key : null;
    }

    private static SolidColorBrush MarkBrush(string key, bool strong)
    {
        var color = (key, strong) switch
        {
            ("yellow", true) => Color.FromRgb(0xFF, 0xD5, 0x4D),
            ("yellow", false) => Color.FromRgb(0xFF, 0xF3, 0xC4),
            ("green", true) => Color.FromRgb(0x7E, 0xD4, 0x8F),
            ("green", false) => Color.FromRgb(0xDC, 0xF2, 0xE2),
            ("red", true) => Color.FromRgb(0xF2, 0x8B, 0x82),
            ("red", false) => Color.FromRgb(0xFD, 0xE3, 0xE0),
            ("blue", true) => Color.FromRgb(0x8A, 0xB4, 0xF8),
            ("blue", false) => Color.FromRgb(0xE1, 0xEA, 0xFD),
            ("orange", true) => Color.FromRgb(0xFC, 0xB0, 0x6E),
            ("orange", false) => Color.FromRgb(0xFE, 0xEC, 0xDB),
            ("purple", true) => Color.FromRgb(0xC5, 0x8E, 0xE8),
            ("purple", false) => Color.FromRgb(0xF0, 0xE2, 0xFA),
            _ => Colors.Transparent
        };
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private sealed class SessionMark
    {
        public string? Color;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, SessionMark>
        SessionMarks = new();

    private static System.Reflection.PropertyInfo? MarkPropertyOf(object? item) =>
        item?.GetType().GetProperty("MarkColor",
            BindingFlags.Instance | BindingFlags.Public) is { CanRead: true, CanWrite: true } property
            && property.PropertyType == typeof(string)
            ? property
            : null;

    /// <summary>The audit mark on a row: the model's MarkColor
    /// when it has one, else the session mark.</summary>
    public static string? RowMarkOf(object? item)
    {
        if (item == null)
            return null;
        if (MarkPropertyOf(item) is { } property)
            return NormalizeMark(property.GetValue(item) as string);
        return SessionMarks.TryGetValue(item, out var mark)
            ? NormalizeMark(mark.Color)
            : null;
    }

    /// <summary>Sets/clears the audit mark on the given rows,
    /// persists saved document lines through the window's
    /// registered writer, and repaints. Returns the rows marked.</summary>
    public static int SetRowMark(DataGrid grid, IEnumerable<object> items,
        string? color)
    {
        var key = NormalizeMark(color);
        var rows = items.Where(i => i != null).Distinct().ToList();
        Func<object, string?, bool>? persist = null;
        if (CellMenuStates.TryGetValue(grid, out var state))
            persist = state.MarkPersist;
        foreach (var item in rows)
        {
            if (MarkPropertyOf(item) is { } property)
                property.SetValue(item, key);
            else
                SessionMarks.GetOrCreateValue(item).Color = key;
            if (persist != null)
            {
                try
                {
                    persist(item, key);
                }
                catch (Exception exMark)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                        exMark, "DataGridTableBehavior.SetRowMark");
                }
            }
        }
        RefreshRowNumbers(grid);
        return rows.Count;
    }

    /// <summary>The audit-mark submenu (colour choices with
    /// swatches, current colour checked, clear when marked),
    /// shared by the row-number menu, the cell menu and
    /// window-owned menus such as the invoice line menu.</summary>
    public static MenuItem BuildMarkMenuItem(DataGrid grid)
    {
        var targets = MarkTargets(grid);
        var current = targets.Count > 0 ? RowMarkOf(targets[0]) : null;
        var menu = new MenuItem
        {
            Header = Loc.Get("DataGrid.Context.MarkLine", "Mark line (audit)")
        };
        foreach (var key in MarkColorKeys)
        {
            var captured = key;
            var item = new MenuItem
            {
                Header = Loc.Get($"DataGrid.Context.Mark.{key}",
                    char.ToUpperInvariant(key[0]) + key[1..]),
                IsCheckable = true,
                IsChecked = current == key,
                Icon = new Border
                {
                    Width = 14,
                    Height = 14,
                    Background = MarkBrush(key, strong: true),
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(1)
                }
            };
            item.Click += (_, _) => SetRowMark(grid, MarkTargets(grid),
                current == captured ? null : captured);
            menu.Items.Add(item);
        }
        if (targets.Any(t => RowMarkOf(t) != null))
        {
            menu.Items.Add(new Separator());
            var clear = new MenuItem
            {
                Header = Loc.Get("DataGrid.Context.ClearMark", "Clear mark")
            };
            clear.Click += (_, _) => SetRowMark(grid, MarkTargets(grid), null);
            menu.Items.Add(clear);
        }
        return menu;
    }

    // Marking acts on the whole selection when the clicked row is
    // part of it (Excel), else on the clicked/selected row alone.
    private static List<object> MarkTargets(DataGrid grid)
    {
        var selected = grid.SelectedItems.Cast<object>().ToList();
        if (selected.Count > 0)
            return selected;
        return grid.SelectedItem != null
            ? new List<object> { grid.SelectedItem }
            : new List<object>();
    }

    // ------------------------------------------------------------------
    // Schedule fill (owner defect 2026-12-01): a schedule presents its
    // rows across the whole grid area, like Al-Ameen/Phenix schedules —
    // ruled, banded row space below the entered lines instead of a
    // blank void under a single row. WPF only realizes rows for bound
    // items, so the empty area is painted centrally: a tiled drawing
    // of two banded rows (surface + alternate, divider line under
    // each, gutter line at the row-header edge) offset below the
    // column headers. The tile phase follows the vertical scroll
    // offset, so the empty bands continue the same white/tint
    // alternation as the realized rows even at the bottom of a long
    // schedule. Real rows paint over the fill.
    // ------------------------------------------------------------------

    public static readonly DependencyProperty EnableScheduleFillProperty =
        DependencyProperty.RegisterAttached(
            "EnableScheduleFill",
            typeof(bool),
            typeof(DataGridTableBehavior),
            new PropertyMetadata(false, OnEnableScheduleFillChanged));

    public static void SetEnableScheduleFill(DependencyObject element, bool value) =>
        element.SetValue(EnableScheduleFillProperty, value);

    public static bool GetEnableScheduleFill(DependencyObject element) =>
        (bool)element.GetValue(EnableScheduleFillProperty);

    private static void OnEnableScheduleFillChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
            return;

        if (e.NewValue is true)
        {
            if (!ScheduleFillRegistry.Any(r =>
                    r.TryGetTarget(out var known) &&
                    ReferenceEquals(known, grid)))
                ScheduleFillRegistry.Add(new WeakReference<DataGrid>(grid));
            grid.Loaded -= Grid_ScheduleFillRefresh;
            grid.Loaded += Grid_ScheduleFillRefresh;
            grid.SizeChanged -= Grid_ScheduleFillRefresh;
            grid.SizeChanged += Grid_ScheduleFillRefresh;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged -=
                Grid_ScheduleFillItemsChanged;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged +=
                Grid_ScheduleFillItemsChanged;
            RebuildScheduleFill(grid);
        }
        else
        {
            grid.Loaded -= Grid_ScheduleFillRefresh;
            grid.SizeChanged -= Grid_ScheduleFillRefresh;
            ((INotifyCollectionChanged)grid.Items).CollectionChanged -=
                Grid_ScheduleFillItemsChanged;
        }
    }

    private static void Grid_ScheduleFillItemsChanged(
        object? sender, NotifyCollectionChangedEventArgs e)
    {
        // The empty numbered rows continue after the last real
        // row, so adding/removing a line renumbers the fill.
        foreach (var grid in ScheduleFillGrids())
            if (ReferenceEquals(grid.Items, sender))
                QueueScheduleFill(grid);
    }

    private static readonly List<WeakReference<DataGrid>>
        ScheduleFillRegistry = new();

    private static IEnumerable<DataGrid> ScheduleFillGrids()
    {
        for (var i = ScheduleFillRegistry.Count - 1; i >= 0; i--)
        {
            if (ScheduleFillRegistry[i].TryGetTarget(out var grid))
            {
                if (GetEnableScheduleFill(grid))
                    yield return grid;
            }
            else
                ScheduleFillRegistry.RemoveAt(i);
        }
    }

    /// <summary>Rebuilds every enabled schedule fill under a root (used after a window tint is applied).</summary>
    public static void RefreshScheduleFills(DependencyObject root)
    {
        if (root is DataGrid grid && GetEnableScheduleFill(grid))
            QueueScheduleFill(grid);
        foreach (var descendant in FindVisualChildren<DataGrid>(root))
        {
            if (GetEnableScheduleFill(descendant))
                QueueScheduleFill(descendant);
        }
    }

    private static void Grid_ScheduleFillRefresh(object? sender, EventArgs e)
    {
        if (sender is DataGrid grid)
        {
            HookScheduleFillScroll(grid);
            QueueScheduleFill(grid);
        }
    }

    private static void HookScheduleFillScroll(DataGrid grid)
    {
        var scrollViewer = FindVisualChildren<ScrollViewer>(grid).FirstOrDefault();
        if (scrollViewer == null)
            return;
        scrollViewer.ScrollChanged -= Grid_ScheduleFillScrollChanged;
        scrollViewer.ScrollChanged += Grid_ScheduleFillScrollChanged;
    }

    private static void Grid_ScheduleFillScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0)
            return;
        var grid = FindAncestorDataGrid(sender as DependencyObject);
        if (grid != null && GetEnableScheduleFill(grid))
            QueueScheduleFill(grid);
    }

    private static DataGrid? FindAncestorDataGrid(DependencyObject? node)
    {
        while (node != null)
        {
            if (node is DataGrid grid)
                return grid;
            node = WpfTree.ParentOf(node);
        }
        return null;
    }

    // Repaint coalescing (Ultimate 1.3): scroll/size/items storms
    // used to rebuild the whole frozen DrawingBrush synchronously
    // per event — the grid repainted without coalescing and felt
    // unsmooth. One queued rebuild per grid per dispatcher pass;
    // the rebuild itself reads live size/offset at run time, so
    // coalescing never paints stale geometry.
    private static readonly HashSet<DataGrid> ScheduleFillPending = new();

    private static void QueueScheduleFill(DataGrid grid)
    {
        if (!ScheduleFillPending.Add(grid))
            return;
        grid.Dispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Render,
            new Action(() =>
            {
                ScheduleFillPending.Remove(grid);
                if (GetEnableScheduleFill(grid))
                    RebuildScheduleFill(grid);
            }));
    }

    private static void RebuildScheduleFill(DataGrid grid)
    {
        try
        {
            // Painted bands must match the REAL row height:
            // 24 Arabic / 22 other at 11pt, growing with the
            // grid font through MinRowHeight (UiScaleSvc).
            var rowHeight = Math.Max(
                grid.RowHeight > 0
                    ? grid.RowHeight
                    : grid.TryFindResource("TableRowHeight") is double tableRowHeight
                        ? tableRowHeight
                        : NormalRowHeight,
                grid.MinRowHeight);
            if (rowHeight <= 0)
                return;

            var headerHeight = 0d;
            foreach (var presenter in FindVisualChildren<System.Windows.Controls.Primitives.DataGridColumnHeadersPresenter>(grid))
            {
                if (presenter.ActualHeight > 0)
                {
                    headerHeight = presenter.ActualHeight;
                    break;
                }
            }
            if (headerHeight <= 0)
                headerHeight = grid.ColumnHeaderHeight > 0
                    ? grid.ColumnHeaderHeight
                    : grid.TryFindResource("TableHeaderHeight") is double tableHeaderHeight
                        ? tableHeaderHeight
                        : 34d;

            var width = grid.ActualWidth > 0 ? grid.ActualWidth : 800d;
            var surface = ScheduleBrush(grid, grid.RowBackground, "TableSurfaceBrush");
            var alternate = ScheduleBrush(grid, grid.AlternatingRowBackground, "TableAlternateRowBrush");
            var divider = ScheduleBrush(grid, null, "DividerBrush");

            // Full-height bands with continuing row numbers
            // (Man 2026-12-25: numbering was incomplete — two
            // numbered rows and an inactive void below). Empty
            // rows are numbered exactly like real rows; real
            // rows paint over the fill.
            var height = grid.ActualHeight > 0 ? grid.ActualHeight : 600d;
            var verticalOffset = FindVisualChildren<ScrollViewer>(grid)
                .FirstOrDefault()?.VerticalOffset ?? 0d;
            // Item-unit scrolling (CanContentScroll, the central
            // contract) reports the offset in ROWS, not pixels:
            // dividing by rowHeight misnumbered the painted empty
            // rows and flipped the zebra phase after any scroll.
            var itemScroll = ScrollViewer.GetCanContentScroll(grid);
            var firstIndex = itemScroll
                ? Math.Max(0, (int)Math.Floor(verticalOffset))
                : Math.Max(0, (int)Math.Floor(verticalOffset / rowHeight));
            var phase = itemScroll
                ? 0d
                : verticalOffset - firstIndex * rowHeight;
            var showNumbers = GetShowRowNumbers(grid) &&
                grid.HeadersVisibility is DataGridHeadersVisibility.All
                    or DataGridHeadersVisibility.Row &&
                grid.RowHeaderWidth > 0;
            var numberBrush = grid.Foreground is SolidColorBrush fg
                ? fg : Brushes.Gray;
            var drawing = new DrawingGroup();
            var rowCount = (int)Math.Ceiling(
                (height - headerHeight + phase) / rowHeight) + 1;
            for (var i = 0; i < rowCount; i++)
            {
                var index = firstIndex + i;
                var y = headerHeight - phase + i * rowHeight;
                drawing.Children.Add(new GeometryDrawing(
                    index % 2 == 0 ? surface : alternate, null,
                    new RectangleGeometry(new Rect(0, y, width, rowHeight))));
                drawing.Children.Add(new GeometryDrawing(divider, null,
                    new RectangleGeometry(
                        new Rect(0, y + rowHeight - 1, width, 1))));
                if (showNumbers && index >= grid.Items.Count)
                {
                    var text = new FormattedText(
                        (index + 1).ToString(CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        new Typeface(grid.FontFamily, grid.FontStyle,
                            grid.FontWeight, grid.FontStretch),
                        grid.FontSize > 0 ? grid.FontSize : 11d,
                        numberBrush,
                        VisualTreeHelper.GetDpi(grid).PixelsPerDip);
                    // Painted numbers sit in the row-header
                    // gutter at the reading-start side (right in
                    // Arabic, left otherwise), under the real
                    // header strip. The background DrawingBrush
                    // is mirrored with the grid's FlowDirection:
                    // logical x=0 lands on the physical start
                    // side, but the glyphs themselves arrive
                    // mirrored/reversed (Man 2026-12-26, Print
                    // Barcode: empty-row numbers at the far side
                    // with reversed digits, so numbering read as
                    // missing). Pre-mirror the text geometry in
                    // RTL so the brush mirror restores readable
                    // Western digits in the gutter.
                    var gutterX = 0d;
                    var origin = new Point(
                        gutterX + Math.Max(0,
                            (grid.RowHeaderWidth - text.Width) / 2),
                        y + Math.Max(0, (rowHeight - text.Height) / 2));
                    var numberGeometry = text.BuildGeometry(origin);
                    if (grid.FlowDirection ==
                            FlowDirection.RightToLeft)
                    {
                        var centerX = origin.X + text.Width / 2;
                        numberGeometry.Transform = new MatrixTransform(
                            -1, 0, 0, 1, 2 * centerX, 0);
                    }
                    drawing.Children.Add(new GeometryDrawing(
                        numberBrush, null, numberGeometry));
                }
            }
            if (showNumbers)
            {
                var gutterX = grid.RowHeaderWidth - 1;
                drawing.Children.Add(new GeometryDrawing(divider, null,
                    new RectangleGeometry(
                        new Rect(gutterX, headerHeight, 1,
                            Math.Max(0, height - headerHeight)))));
            }

            var brush = new DrawingBrush(drawing)
            {
                TileMode = TileMode.None,
                ViewportUnits = BrushMappingMode.Absolute,
                Viewport = new Rect(0, 0, width, height),
                Stretch = Stretch.Fill
            };
            brush.Freeze();
            grid.Background = brush;
        }
        catch (Exception exFill)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exFill, "DataGridTableBehavior.RebuildScheduleFill");
        }
    }

    private static Brush ScheduleBrush(DataGrid grid, Brush? actual, string resourceKey)
    {
        if (actual is SolidColorBrush solid)
            return solid;
        if (grid.TryFindResource(resourceKey) is Brush resource)
            return resource;
        return Brushes.Transparent;
    }

    // ------------------------------------------------------------------
    // Trailing blank row (owner defect 2026-12-01): an entry schedule
    // always offers the next line. When the last row stops being blank
    // (a committed cell edit, a picked item, a paste), one fresh
    // blank row is appended, so Enter wraps into it and the schedule
    // grows as the user types — no "new line" button press per row.
    // The window owns what a blank row is (its defaults) and what
    // "blank" means; this behavior owns when to append. Blank rows
    // never persist: every entry window's save path already filters
    // them, and the behavior only appends while the grid is editable.
    // ------------------------------------------------------------------

    private sealed class TrailingBlankState
    {
        public required Func<object> CreateItem;
        public required Func<object, bool> IsBlank;
        public Func<bool>? CanEdit;
        public bool Ensuring;
        public INotifyCollectionChanged? HookedSource;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid, TrailingBlankState>
        TrailingBlankStates = new();

    public static void EnableTrailingBlankRow(
        DataGrid grid,
        Func<object> createItem,
        Func<object, bool> isBlank,
        Func<bool>? canEdit = null)
    {
        ArgumentNullException.ThrowIfNull(grid);
        ArgumentNullException.ThrowIfNull(createItem);
        ArgumentNullException.ThrowIfNull(isBlank);

        if (TrailingBlankStates.TryGetValue(grid, out var existing))
        {
            existing.CreateItem = createItem;
            existing.IsBlank = isBlank;
            existing.CanEdit = canEdit;
        }
        else
        {
            TrailingBlankStates.Add(grid, new TrailingBlankState
            {
                CreateItem = createItem,
                IsBlank = isBlank,
                CanEdit = canEdit
            });
            grid.CellEditEnding -= Grid_TrailingBlankCellEditEnding;
            grid.CellEditEnding += Grid_TrailingBlankCellEditEnding;
            DependencyPropertyDescriptor
                .FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))
                .AddValueChanged(grid, Grid_TrailingBlankSourceChanged);
        }

        HookTrailingBlankSource(grid);
        EnsureTrailingBlankRow(grid);
    }

    private static void Grid_TrailingBlankSourceChanged(object? sender, EventArgs e)
    {
        if (sender is DataGrid grid)
        {
            HookTrailingBlankSource(grid);
            EnsureTrailingBlankRow(grid);
        }
    }

    private static void HookTrailingBlankSource(DataGrid grid)
    {
        if (!TrailingBlankStates.TryGetValue(grid, out var state))
            return;

        var source = grid.ItemsSource as INotifyCollectionChanged;
        if (ReferenceEquals(state.HookedSource, source))
            return;

        if (state.HookedSource != null)
            state.HookedSource.CollectionChanged -= Grid_TrailingBlankCollectionChanged;
        state.HookedSource = source;
        if (source != null)
            source.CollectionChanged += Grid_TrailingBlankCollectionChanged;
    }

    private static void Grid_TrailingBlankCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        foreach (var pair in TrailingBlankStates)
        {
            if (ReferenceEquals(pair.Value.HookedSource, sender))
                EnsureTrailingBlankRow(pair.Key);
        }
    }

    private static void Grid_TrailingBlankCellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (sender is not DataGrid grid || e.EditAction != DataGridEditAction.Commit)
            return;

        // Background: the window's own commit handling (item
        // resolution, price fill) is queued ahead of this and must
        // settle before blankness is judged.
        grid.Dispatcher.BeginInvoke(
            new Action(() => EnsureTrailingBlankRow(grid)),
            System.Windows.Threading.DispatcherPriority.Background);
    }

    private static void EnsureTrailingBlankRow(DataGrid grid)
    {
        if (!TrailingBlankStates.TryGetValue(grid, out var state) || state.Ensuring)
            return;
        if (grid.IsReadOnly || !grid.IsEnabled || state.CanEdit?.Invoke() == false)
            return;
        if (grid.ItemsSource is not IList list || list.IsReadOnly || list.IsFixedSize)
            return;

        state.Ensuring = true;
        try
        {
            if (list.Count == 0 || !state.IsBlank(list[^1]!))
                list.Add(state.CreateItem());
        }
        catch (Exception exBlank)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exBlank, "DataGridTableBehavior.EnsureTrailingBlankRow");
        }
        finally
        {
            state.Ensuring = false;
        }
    }

    private static double GetNormalRowHeight(DataGrid grid) =>
        Math.Max(grid.TryFindResource("TableRowHeight") is double rowHeight
            ? rowHeight : NormalRowHeight, grid.MinRowHeight);

    // ------------------------------------------------------------------
    // Real empty active rows (Man 2026-12-25 residual): below the
    // entered lines the schedule fill is painted bands, not cells.
    // Clicking that area used to activate the LAST FILLED row —
    // the user clicked empty row 10 and edited line 2. Now the
    // click (or Enter past the last cell) materializes ONE real
    // blank line, numbered sequentially by the service column,
    // and activates its first editable/search cell. Only entry
    // schedules by column semantics qualify (name-search column
    // beside its code sibling, editable, writable collection);
    // reports and sourced/read-only grids never grow a line.
    // One row, never a viewport of fake items: counts, totals
    // and save paths see no invented lines, large grids keep
    // virtualization, and a still-blank generic line is removed
    // when focus leaves the grid so it can never post.
    // ------------------------------------------------------------------

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        DataGrid, HashSet<object>> GenericBlankRows = new();

    private static string? ColumnSegment(DataGridColumn column)
        => ColumnBindingPath(column)?.Split('.')[^1];

    private static bool IsEntrySchedule(DataGrid grid)
    {
        if (grid.IsReadOnly || !grid.IsEnabled
            || grid.ItemsSource is not IList list
            || list.IsReadOnly || list.IsFixedSize)
            return false;
        var paths = grid.Columns
            .Select(ColumnSegment)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var name = paths.Contains("Description")
            || paths.Contains("ItemName") || paths.Contains("AccountName")
            || paths.Contains("PartyName") || paths.Contains("CustomerName")
            || paths.Contains("SupplierName");
        var code = paths.Contains("ItemCode") || paths.Contains("AccountCode")
            || paths.Contains("PartyCode") || paths.Contains("CustomerCode")
            || paths.Contains("SupplierCode")
            // Landed-cost charges bind Code + Description + Amount
            // (no Unit): still an entry schedule whose empty area
            // must open the next charge line (issue 40 census).
            || (paths.Contains("Description") && paths.Contains("Code"));
        // Stem pairs beyond the item/account/party families
        // (payroll ComponentName + ComponentCode, and any future
        // XxxName + XxxCode entry line) are entry schedules too;
        // a lone Name/Code definition identity is not.
        var stemPair = paths.Any(p => p.Length > 4
            && p.EndsWith("Name", StringComparison.Ordinal)
            && paths.Contains(p[..^4] + "Code"));
        var editable = grid.Columns
            .Where(c => c.Visibility == Visibility.Visible
                        && IsEditableColumn(grid, c))
            .ToList();
        if (editable.Count == 0)
            return false;
        if ((name && code) || stemPair)
            return true;
        // Generalized entry schedule (Man 2026-12-30): any writable
        // grid whose lines the user creates by typing — an editable
        // identity/name column, or at least two editable data
        // columns beyond sourced quantity/amount/check cells —
        // grows the next real numbered line from its empty area.
        // Sourced grids (identity read-only, only qty/amount/check/
        // statement editable) never invent lines.
        var dataEditable = editable
            .Where(c => c is not DataGridCheckBoxColumn)
            .ToList();
        var identityEditable = dataEditable.Any(c =>
            ColumnSegment(c) is "Name" or "Description" or "Title"
            || (ColumnSegment(c) is { Length: > 4 } segment
                && segment.EndsWith("Name", StringComparison.Ordinal)));
        if (identityEditable)
            return true;
        var sourcedOnly = new HashSet<string>(StringComparer.Ordinal)
        {
            "Qty", "Quantity", "Amount", "Price", "Statement",
            "Notes", "Note", "Checked", "Selected", "IsSelected"
        };
        return dataEditable.Count >= 2
            && dataEditable.Any(c =>
                ColumnSegment(c) is { } segment
                && !sourcedOnly.Contains(segment));
    }

    private static bool IsGenericBlankRow(DataGrid grid, object item)
    {
        // Blank = no identity chosen yet. Quantity/condition
        // defaults a fresh line carries do not make it a line.
        var segments = grid.Columns.Select(ColumnSegment)
            .OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var column in grid.Columns)
        {
            var segment = ColumnSegment(column);
            // Identity = the known code/name columns, plus any
            // XxxName/XxxCode stem pair the schedule carries
            // (payroll component, employee): typing there makes
            // the line real, so focus loss must never remove it.
            var stemIdentity = segment is { Length: > 4 }
                && ((segment.EndsWith("Name", StringComparison.Ordinal)
                        && segments.Contains(segment[..^4] + "Code"))
                    || (segment.EndsWith("Code", StringComparison.Ordinal)
                        && segments.Contains(segment[..^4] + "Name")));
            if (!stemIdentity && segment is not ("Code" or "ItemCode"
                    or "Description" or "ItemName" or "AccountCode"
                    or "AccountName" or "PartyCode" or "PartyName"
                    or "CustomerCode" or "CustomerName"
                    or "SupplierCode" or "SupplierName" or "Barcode"))
                continue;
            var value = ReadColumnValue(column, item);
            if (value is string text
                ? !string.IsNullOrWhiteSpace(text)
                : value is not null)
                return false;
        }
        // Anything the user typed in an editable cell — quantity,
        // price, notes — makes the line theirs: focus loss must
        // never silently discard it just because no identity was
        // chosen yet. Compare against a fresh line's defaults so
        // untouched defaults (qty 1, today's date) stay blank.
        object? fresh = null;
        try
        {
            var ctor = item.GetType().GetConstructor(
                BindingFlags.Instance | BindingFlags.Public
                    | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
            fresh = ctor?.Invoke(null);
        }
        catch (Exception exFresh)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure,
                exFresh, "DataGridTableBehavior.IsGenericBlankRow");
        }
        if (fresh is null)
            return true;
        foreach (var column in grid.Columns)
        {
            if (!IsEditableColumn(grid, column, item)
                || ColumnSegment(column) is "LineNo" or "LineId")
                continue;
            var value = ReadColumnValue(column, item);
            var fallback = ReadColumnValue(column, fresh);
            if (value is string text)
            {
                if (!string.IsNullOrWhiteSpace(text)
                    && !string.Equals(text, fallback as string,
                        StringComparison.Ordinal))
                    return false;
            }
            else if (!Equals(value, fallback))
                return false;
        }
        return true;
    }

    private static object? CreateBlankItem(DataGrid grid, IList list)
    {
        var type = list.GetType().GetInterfaces()
                .Concat(new[] { list.GetType() })
                .Where(i => i.IsGenericType
                    && i.GetGenericTypeDefinition() == typeof(IList<>))
                .Select(i => i.GetGenericArguments()[0])
                .FirstOrDefault()
            ?? (list.Count > 0 ? list[^1]?.GetType() : null)
            ?? grid.Items.Cast<object>()
                .FirstOrDefault(i =>
                    i != CollectionView.NewItemPlaceholder)?.GetType();
        if (type is null || type.IsAbstract || type == typeof(object)
            || type == typeof(string))
            return null;
        var ctor = type.GetConstructor(
            BindingFlags.Instance | BindingFlags.Public
                | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        if (ctor is null)
            return null;
        var item = ctor.Invoke(null);
        // Sourced-return lines key quantities by LineNo: a new
        // line takes the next sequential number, never 0/a dup.
        var lineNo = type.GetProperty("LineNo",
            BindingFlags.Instance | BindingFlags.Public);
        if (lineNo is { CanWrite: true }
            && (lineNo.PropertyType == typeof(int)
                || lineNo.PropertyType == typeof(long)))
            lineNo.SetValue(item, Convert.ChangeType(
                list.Count + 1, lineNo.PropertyType,
                CultureInfo.InvariantCulture));
        return item;
    }

    /// <summary>The real next line for an empty-area click /
    /// Enter past the end: the registered trailing blank, an
    /// already-blank last line, or one newly materialized blank
    /// entry line. False when this grid must not grow lines.</summary>
    private static bool TryMaterializeBlankRow(
        DataGrid grid, out object? item, out DataGridColumn? column)
    {
        item = null;
        column = VisibleColumns(grid)
            .Where(c => IsEditableColumn(grid, c))
            .OrderByDescending(c => ColumnSegment(c) is
                "Description" or "ItemName" or "AccountName"
                or "PartyName" or "CustomerName" or "SupplierName"
                || (ColumnSegment(c) is { Length: > 4 } segment
                    && segment.EndsWith("Name", StringComparison.Ordinal)))
            .ThenBy(c => c.DisplayIndex)
            .FirstOrDefault();
        if (column is null || grid.IsReadOnly || !grid.IsEnabled)
            return false;
        try
        {
            if (TrailingBlankStates.TryGetValue(grid, out var state))
            {
                EnsureTrailingBlankRow(grid);
                if (grid.ItemsSource is IList registered
                    && registered.Count > 0
                    && state.IsBlank(registered[^1]!))
                {
                    item = registered[^1];
                    return true;
                }
                return false;
            }
            if (!IsEntrySchedule(grid)
                || grid.ItemsSource is not IList list)
                return false;
            if (list.Count > 0 && list[^1] is { } last
                && IsGenericBlankRow(grid, last))
            {
                item = last;
                return true;
            }
            var created = CreateBlankItem(grid, list);
            if (created is null)
                return false;
            list.Add(created);
            var blanks = GenericBlankRows.GetOrCreateValue(grid);
            if (blanks.Count == 0)
            {
                grid.LostKeyboardFocus -= Grid_GenericBlankLostFocus;
                grid.LostKeyboardFocus += Grid_GenericBlankLostFocus;
            }
            blanks.Add(created);
            item = created;
            return true;
        }
        catch (Exception exBlank)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exBlank, "DataGridTableBehavior.TryMaterializeBlankRow");
            return false;
        }
    }

    private static void Grid_GenericBlankLostFocus(
        object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is not DataGrid grid
            || e.NewFocus is DependencyObject focus
                && FindParent<DataGrid>(focus) == grid
            || !GenericBlankRows.TryGetValue(grid, out var blanks)
            || grid.ItemsSource is not IList list
            || list.IsReadOnly || list.IsFixedSize)
            return;
        // A generic blank the user never filled is not a line:
        // remove it before any Save/Post button can count it.
        foreach (var blank in blanks.ToList())
            if (IsGenericBlankRow(grid, blank))
            {
                list.Remove(blank);
                blanks.Remove(blank);
            }
    }

    private static void OnEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid) return;

        if (e.NewValue is true)
        {
            // CellOrRowHeader preserves row-header selection while allowing
            // a real current cell. FullRow disables the Excel-like cell editor.
            // A window that explicitly set its selection contract locally
            // (search/picker dialogs: FullRow + Single/Extended) keeps it:
            // stomping it here broke their row selection and multi-pick.
            if (grid.ReadLocalValue(DataGrid.SelectionUnitProperty) == DependencyProperty.UnsetValue)
                grid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
            if (grid.ReadLocalValue(DataGrid.SelectionModeProperty) == DependencyProperty.UnsetValue)
                grid.SelectionMode = DataGridSelectionMode.Extended;
            grid.ContextMenuOpening -= Grid_ContextMenuOpening;
            grid.ContextMenuOpening += Grid_ContextMenuOpening;
            grid.PreviewMouseRightButtonDown -= Grid_PreviewMouseRightButtonDown;
            grid.PreviewMouseRightButtonDown += Grid_PreviewMouseRightButtonDown;
            // Header drag-reorder + resize in every table (Man
            // 2026-12-24), even where a window disabled them locally.
            grid.CanUserReorderColumns = true;
            grid.CanUserResizeColumns = true;
            CaptureDefaultWidths(grid);
            grid.Columns.CollectionChanged -= Grid_ColumnsChangedForLayout;
            grid.Columns.CollectionChanged += Grid_ColumnsChangedForLayout;
            grid.Loaded -= Grid_LoadedForLayout;
            grid.Loaded += Grid_LoadedForLayout;
            if (grid.IsLoaded)
                Grid_LoadedForLayout(grid, new RoutedEventArgs());
        }
        else
        {
            grid.ContextMenuOpening -= Grid_ContextMenuOpening;
            grid.PreviewMouseRightButtonDown -= Grid_PreviewMouseRightButtonDown;
            grid.Columns.CollectionChanged -= Grid_ColumnsChangedForLayout;
            grid.Loaded -= Grid_LoadedForLayout;
        }
    }

    public static readonly DependencyProperty EnableCellInteractionProperty =
        DependencyProperty.RegisterAttached(
            "EnableCellInteraction",
            typeof(bool),
            typeof(DataGridTableBehavior),
            new PropertyMetadata(false, OnCellInteractionChanged));

    public static void SetEnableCellInteraction(DependencyObject element, bool value) =>
        element.SetValue(EnableCellInteractionProperty, value);

    public static bool GetEnableCellInteraction(DependencyObject element) =>
        (bool)element.GetValue(EnableCellInteractionProperty);

    private static void OnCellInteractionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
            return;

        if (e.NewValue is true)
        {
            grid.PreviewMouseLeftButtonDown -= Grid_PreviewMouseLeftButtonDown;
            grid.PreviewMouseLeftButtonDown += Grid_PreviewMouseLeftButtonDown;
            grid.PreviewMouseMove -= Grid_PreviewMouseMove;
            grid.PreviewMouseMove += Grid_PreviewMouseMove;
            grid.PreviewMouseLeftButtonUp -= Grid_PreviewMouseLeftButtonUp;
            grid.PreviewMouseLeftButtonUp += Grid_PreviewMouseLeftButtonUp;
            grid.PreviewTextInput -= Grid_PreviewTextInput;
            grid.PreviewTextInput += Grid_PreviewTextInput;
            grid.PreviewTouchDown -= Grid_PreviewTouchDown;
            grid.PreviewTouchDown += Grid_PreviewTouchDown;
            grid.PreviewStylusDown -= Grid_PreviewStylusDown;
            grid.PreviewStylusDown += Grid_PreviewStylusDown;
            grid.PreparingCellForEdit -= Grid_PreparingCellForEdit;
            grid.PreparingCellForEdit += Grid_PreparingCellForEdit;
            grid.RemoveHandler(Keyboard.PreviewKeyDownEvent,
                new KeyEventHandler(Grid_PreviewKeyDown));
            grid.AddHandler(Keyboard.PreviewKeyDownEvent,
                new KeyEventHandler(Grid_PreviewKeyDown),
                handledEventsToo: true);
            // Search (Ctrl+F/F3) and the central sort contract ride
            // the same style switch, so grids created after their
            // window loaded (tab content, late dialogs, warehouse
            // sub-grids) are not left without working search/sort.
            // BaseWin later supplies the preference scope.
            GridSearchBehavior.Attach(grid);
            GridSortBehavior.Attach(grid);
            EnsureCentralStyles(grid);
            NormalizeSelectionContract(grid);
            var sheet = StateOf(grid);
            if (!sheet.ReadOnlyHooked)
            {
                sheet.ReadOnlyHooked = true;
                DependencyPropertyDescriptor
                    .FromProperty(DataGrid.IsReadOnlyProperty, typeof(DataGrid))
                    .AddValueChanged(grid, (_, _) =>
                        NormalizeSelectionContract(grid));
            }
        }
        else
        {
            grid.PreviewMouseLeftButtonDown -= Grid_PreviewMouseLeftButtonDown;
            grid.PreviewMouseMove -= Grid_PreviewMouseMove;
            grid.PreviewMouseLeftButtonUp -= Grid_PreviewMouseLeftButtonUp;
            grid.PreviewTextInput -= Grid_PreviewTextInput;
            grid.PreviewTouchDown -= Grid_PreviewTouchDown;
            grid.PreviewStylusDown -= Grid_PreviewStylusDown;
            grid.PreparingCellForEdit -= Grid_PreparingCellForEdit;
            grid.RemoveHandler(Keyboard.PreviewKeyDownEvent,
                new KeyEventHandler(Grid_PreviewKeyDown));
        }
    }

    private static void Grid_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        // Central schedule-editor contract: local column editor styles
        // cannot widen the editor beyond the 18px row or change its
        // compact padding. The cell border carries the edit outline.
        if (e.EditingElement is not Control editor)
            return;

        // Minimum, not fixed: 24 Arabic / 22 other at 11pt,
        // growing with a larger grid font instead of clipping.
        editor.ClearValue(FrameworkElement.HeightProperty);
        editor.SetResourceReference(FrameworkElement.MinHeightProperty, "TableRowHeight");
        editor.SetResourceReference(Control.FontSizeProperty, "TableFontSize");
        editor.Padding = new Thickness(3, 0, 3, 0);
        editor.BorderThickness = new Thickness(0);
        editor.Background = Brushes.Transparent;
        editor.FocusVisualStyle = null;
        editor.VerticalContentAlignment = VerticalAlignment.Center;
        if (editor is FrameworkElement element)
            element.Margin = new Thickness(0);
        // Excel arrival: text selected, typing replaces at once.
        // F2 arrival instead keeps the text with caret at the end.
        if (editor is TextBox textBox)
        {
            if (sender is DataGrid grid)
            {
                var state = StateOf(grid);
                if (state.PendingText.Length > 0 &&
                    ReferenceEquals(state.PendingItem, e.Row.Item) &&
                    ReferenceEquals(state.PendingColumn, e.Column))
                {
                    // Characters typed before the editor existed
                    // replace the cell content (Excel typing); they
                    // are never overwritten by SelectAll.
                    textBox.Text = state.PendingText;
                    textBox.CaretIndex = textBox.Text.Length;
                    state.PendingText = string.Empty;
                    state.PendingItem = null;
                    state.PendingColumn = null;
                }
                else if (state.CaretAtEndOnEdit)
                {
                    state.CaretAtEndOnEdit = false;
                    textBox.CaretIndex = textBox.Text.Length;
                }
                else
                    textBox.SelectAll();
            }
            else
                textBox.SelectAll();
        }
    }

    private static void Grid_PreviewTouchDown(object? sender, TouchEventArgs e)
    {
        if (sender is DataGrid grid)
            ActivateCell(grid, e.OriginalSource as DependencyObject, e.GetTouchPoint(grid).Position);
    }

    private static void Grid_PreviewStylusDown(object sender, StylusDownEventArgs e)
    {
        if (sender is DataGrid grid)
            ActivateCell(grid, e.OriginalSource as DependencyObject, e.GetPosition(grid));
    }

    /// <summary>
    /// Enters edit mode on the first click in an editable data cell.
    /// Native controls keep their own click behavior, and read-only formula
    /// cells / report grids are never forced into edit mode.
    /// </summary>
    private static void Grid_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid)
            ActivateCell(grid, e.OriginalSource as DependencyObject, e.GetPosition(grid));
    }

    /// <summary>
    /// Activates an editable cell from mouse, touch, or pen input. The native
    /// DataGrid still receives the input so embedded controls and selection
    /// retain their normal behavior; editing starts after selection settles.
    /// </summary>
    private static void ActivateCell(DataGrid grid, DependencyObject? source, Point position)
    {
        if (!grid.IsEnabled)
            return;
        if (FindParent<System.Windows.Controls.Primitives
                .DataGridColumnHeader>(source) != null ||
            FindParent<System.Windows.Controls.Primitives.ScrollBar>(source) != null)
            return;

        var cell = FindParent<DataGridCell>(source);
        var row = cell != null
            ? FindParent<DataGridRow>(cell)
            : FindParent<DataGridRow>(source);

        // The numbering strip selects its row; it never materializes
        // a blank line or starts an edit (Man 2026-12-30 audit: the
        // row header fell into the empty-area path).
        if (FindParent<System.Windows.Controls.Primitives
                .DataGridRowHeader>(source) != null)
        {
            if (row?.Item != null)
            {
                var first = VisibleColumns(grid).FirstOrDefault();
                SelectItem(grid, row.Item, first);
                var anchorState = StateOf(grid);
                anchorState.SelectionAnchor = new GridCellNavigator.CellPosition(
                    grid.Items.IndexOf(row.Item), 0);
                anchorState.DragAnchor = null;
                grid.Focus();
            }
            return;
        }

        if (cell == null || row?.Item == null)
        {
            // The empty banded area below the lines is part of the
            // table, not a dead void: clicking it activates the next
            // real numbered line in the column the user clicked
            // (Excel), falling back to the first editable column.
            if (grid.IsReadOnly)
            {
                grid.Focus();
                return;
            }
            var clicked = ColumnAtPoint(grid, position);
            if (!TryMaterializeBlankRow(grid, out var blank, out var firstEditable)
                || blank is null || firstEditable is null)
            {
                grid.Focus();
                return;
            }
            var target = clicked != null &&
                         IsEditableColumn(grid, clicked, blank)
                ? clicked
                : firstEditable;
            SelectItem(grid, blank, target);
            grid.ScrollIntoView(blank, target);
            BeginEditSync(grid, blank, target);
            return;
        }

        // Selection and the range anchor follow EVERY click, read-only
        // cells and button/toggle/combo cells included, so keyboard
        // navigation and Copy never act on a stale cell.
        SelectItem(grid, row.Item, cell.Column);
        var state = StateOf(grid);
        var columns = VisibleColumns(grid);
        state.DragAnchor = new GridCellNavigator.CellPosition(
            grid.Items.IndexOf(row.Item), columns.IndexOf(cell.Column));
        state.DragStart = position;
        state.SelectionAnchor = state.DragAnchor;

        if (grid.IsReadOnly || cell.IsReadOnly ||
            !IsEditableColumn(grid, cell.Column, row.Item))
        {
            grid.Focus();
            return;
        }
        if (FindParent<ComboBox>(source) != null ||
            FindParent<System.Windows.Controls.Primitives.ButtonBase>(source) != null ||
            FindParent<System.Windows.Controls.Primitives.ToggleButton>(source) != null)
            return;
        // Already editing this cell: the click places the caret /
        // selects a word natively; never restart the edit.
        if (cell.IsEditing)
            return;

        // Excel-like (Man 2026-12-23/30): a single click enters edit
        // SYNCHRONOUSLY. The old Background-queued activation raced
        // fast typing: characters typed before the editor existed
        // were overwritten by the queued BeginEdit + SelectAll.
        BeginEditSync(grid, row.Item, cell.Column);
    }

    /// <summary>Starts editing item+column now; only a not-yet
    /// generated (virtualized) container retries, once, at Loaded
    /// priority and only while it is still the current cell.</summary>
    private static void BeginEditSync(DataGrid grid, object item, DataGridColumn column)
    {
        var state = StateOf(grid);
        var token = ++state.EditToken;
        grid.CurrentCell = new DataGridCellInfo(item, column);
        grid.Focus();
        if (grid.BeginEdit())
            return;
        grid.Dispatcher.BeginInvoke(new Action(() =>
        {
            if (!grid.IsLoaded || grid.IsReadOnly || !grid.IsEnabled ||
                StateOf(grid).EditToken != token ||
                !ReferenceEquals(grid.CurrentCell.Item, item) ||
                !ReferenceEquals(grid.CurrentCell.Column, column))
                return;
            grid.Focus();
            grid.BeginEdit();
        }), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>The visible column under a point in grid coordinates,
    /// honoring RTL mirroring and the numbering strip width.</summary>
    private static DataGridColumn? ColumnAtPoint(DataGrid grid, Point position)
    {
        var x = position.X;
        if (grid.FlowDirection == FlowDirection.RightToLeft)
            x = grid.ActualWidth - x;
        x -= grid.RowHeaderWidth;
        if (x < 0)
            return null;
        foreach (var column in VisibleColumns(grid))
        {
            var width = column.ActualWidth > 0
                ? column.ActualWidth
                : column.Width.IsAbsolute ? column.Width.Value : 100;
            if (x < width)
                return column;
            x -= width;
        }
        return null;
    }

    /// <summary>Selects an item without ever violating the grid's
    /// SelectionUnit contract. Under SelectionUnit.Cell, assigning
    /// SelectedItem (or row IsSelected) throws "SelectionUnit
    /// prevents rows from being selected" — the Analysis-tab
    /// SYS-0002 cascade (Man 2026-12-25, invoice aging + service
    /// items). Cell grids select the cell; row grids select the
    /// row and keep the current cell for keyboard navigation.</summary>
    internal static void SelectItem(DataGrid grid, object? item,
        DataGridColumn? column = null)
    {
        if (item is null)
        {
            if (grid.SelectionUnit != DataGridSelectionUnit.Cell)
                grid.SelectedItem = null;
            else
                grid.SelectedCells.Clear();
            return;
        }
        column ??= grid.Columns.FirstOrDefault(
            c => c.Visibility == Visibility.Visible);
        if (grid.SelectionUnit == DataGridSelectionUnit.Cell)
        {
            if (column is not null)
            {
                grid.CurrentCell = new DataGridCellInfo(item, column);
                grid.SelectedCells.Clear();
                grid.SelectedCells.Add(new DataGridCellInfo(item, column));
            }
            return;
        }
        grid.SelectedItem = item;
        if (column is not null)
            grid.CurrentCell = new DataGridCellInfo(item, column);
    }

    private static void Grid_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not DataGrid grid) return;

        var row = FindParent<DataGridRow>(e.OriginalSource as DependencyObject);
        if (row?.Item == null) return;

        // Right-clicking a cell makes THAT cell current before the
        // menu opens, so Copy Cell / Clear Cell / Paste act on the
        // clicked cell, never a stale one (Man 2026-12-24).
        var cell = FindParent<DataGridCell>(e.OriginalSource as DependencyObject);
        // Inside an existing multi-cell range the range survives and
        // only the current cell moves; otherwise the clicked cell
        // becomes the selection, even in an already-selected row
        // (the old guard left Copy/Clear/Paste on a stale column).
        if (cell != null && grid.SelectionUnit == DataGridSelectionUnit.Cell &&
            grid.SelectedCells.Count > 1 &&
            grid.SelectedCells.Any(c => ReferenceEquals(c.Item, row.Item) &&
                                        ReferenceEquals(c.Column, cell.Column)))
            grid.CurrentCell = new DataGridCellInfo(row.Item, cell.Column);
        else
            SelectItem(grid, row.Item, cell?.Column);
    }

    private sealed class GridSheetState
    {
        public GridCellNavigator.CellPosition? SelectionAnchor;
        public GridCellNavigator.CellPosition? DragAnchor;
        public Point DragStart;
        public int EditToken;
        public bool ReadOnlyHooked;
        public bool CaretAtEndOnEdit;
        public string PendingText = string.Empty;
        public object? PendingItem;
        public DataGridColumn? PendingColumn;
        public bool PendingQueued;
        public int MoveToken;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DataGrid, GridSheetState>
        SheetStates = new();

    private static GridSheetState StateOf(DataGrid grid) =>
        SheetStates.GetOrCreateValue(grid);

    private static List<DataGridColumn> VisibleColumns(DataGrid grid) =>
        grid.Columns
            .Where(c => c.Visibility == Visibility.Visible)
            .OrderBy(c => c.DisplayIndex)
            .ToList();

    /// <summary>Man 2026-12-26: in EVERY entry grid, typing text or a
    /// number and pressing Enter commits and moves to the next cell in
    /// the row. "Next" must be a cell the user can actually type in:
    /// a computed/one-way/getter-only column whose IsReadOnly flag was
    /// never set is not an entry cell, and landing there (BeginEdit
    /// silently failing) broke the Enter walk in that family. The
    /// binding target decides, centrally, for every window.</summary>
    private static bool IsEditableColumn(
        DataGrid grid, DataGridColumn column, object? sampleItem = null)
    {
        if (grid.IsReadOnly || !grid.IsEnabled || column.IsReadOnly)
            return false;
        if (column is DataGridTemplateColumn template)
            return template.CellEditingTemplate is not null
                || template.CellEditingTemplateSelector is not null
                || template.CellTemplate is not null
                || template.CellTemplateSelector is not null;
        if (column is not DataGridBoundColumn bound)
            return true;
        if (bound.Binding is Binding binding)
        {
            if (binding.Mode is BindingMode.OneWay or BindingMode.OneTime)
                return false;
            if (string.IsNullOrWhiteSpace(binding.Path?.Path))
                return true;
        }
        var item = sampleItem
            ?? grid.Items.Cast<object?>().FirstOrDefault(i =>
                i is not null
                && i != CollectionView.NewItemPlaceholder);
        // No row yet to judge the target against: the column flag and
        // binding mode above are all that can be known.
        return item is null || ResolveTarget(column, item) is not null;
    }

    /// <summary>Commit gate for the Enter/Tab walk: a cancelled commit
    /// (unresolved search cell, unconvertible number) keeps the user
    /// in the cell they typed in instead of advancing and abandoning
    /// the invalid text. Returns false when the walk must not move.</summary>
    private static bool TryCommitEdit(DataGrid grid)
    {
        if (!grid.CommitEdit(DataGridEditingUnit.Cell, true))
            return false;
        return grid.CommitEdit(DataGridEditingUnit.Row, true);
    }

    private static bool IsEditing(DataGrid grid)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused)
            return false;
        var cell = FindParent<DataGridCell>(focused);
        return cell is { IsEditing: true } &&
               ReferenceEquals(FindParent<DataGrid>(cell), grid);
    }

    private static GridCellNavigator.CellPosition? CurrentPosition(
        DataGrid grid, List<DataGridColumn> columns, object? originItem, DataGridColumn? originColumn)
    {
        var item = originItem ?? grid.CurrentCell.Item ?? grid.SelectedItem;
        if (item == null)
            return null;
        var row = grid.Items.IndexOf(item);
        var column = originColumn ?? grid.CurrentCell.Column;
        var col = column == null ? -1 : columns.IndexOf(column);
        return row < 0 ? null : new GridCellNavigator.CellPosition(row, col);
    }

    private static void SetSelectionRange(
        DataGrid grid, List<DataGridColumn> columns, GridCellNavigator.CellRange range)
    {
        grid.SelectedCells.Clear();
        foreach (var cell in GridCellNavigator.SelectionCells(range))
        {
            if (cell.Row < 0 || cell.Row >= grid.Items.Count ||
                cell.Column < 0 || cell.Column >= columns.Count)
                continue;
            grid.SelectedCells.Add(new DataGridCellInfo(grid.Items[cell.Row], columns[cell.Column]));
        }
    }

    private static GridCellNavigator.CellRange SelectionRangeOf(
        DataGrid grid, List<DataGridColumn> columns)
    {
        var positions = new List<GridCellNavigator.CellPosition>();
        foreach (var selected in grid.SelectedCells)
        {
            var row = grid.Items.IndexOf(selected.Item);
            var col = columns.IndexOf(selected.Column);
            if (row >= 0 && col >= 0)
                positions.Add(new GridCellNavigator.CellPosition(row, col));
        }

        if (positions.Count == 0)
        {
            var current = CurrentPosition(grid, columns, null, null);
            if (current is { } pos && pos.Column >= 0)
                return new GridCellNavigator.CellRange(pos.Row, pos.Column, pos.Row, pos.Column);
            return new GridCellNavigator.CellRange(0, 0, 0, 0);
        }

        return new GridCellNavigator.CellRange(
            positions.Min(p => p.Row), positions.Min(p => p.Column),
            positions.Max(p => p.Row), positions.Max(p => p.Column));
    }

    private static void MoveCurrent(
        DataGrid grid, List<DataGridColumn> columns,
        GridCellNavigator.CellPosition target, bool edit)
    {
        var item = grid.Items[target.Row];
        var column = columns[target.Column];
        SelectItem(grid, item, column);
        grid.ScrollIntoView(item, column);
        // Coalesce rapid arrow/Enter moves: only the latest target
        // activates its editor; passing cells never BeginEdit.
        var token = ++StateOf(grid).MoveToken;
        grid.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (StateOf(grid).MoveToken != token)
                    return;
                if (edit && IsEditableColumn(grid, column, item))
                    FocusAndBeginEdit(grid, item, column);
                else
                    FocusCurrentCell(grid, item, column);
            }),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private static int PageSizeOf(DataGrid grid)
    {
        var rowHeight = GetNormalRowHeight(grid);
        if (rowHeight <= 0 || double.IsNaN(grid.ActualHeight) || grid.ActualHeight <= 0)
            return 10;
        return Math.Clamp((int)(grid.ActualHeight / rowHeight), 1, 100);
    }

    /// <summary>
    /// Shared Excel navigation: arrows, Ctrl+arrow edge jumps, Home/End,
    /// Ctrl+Home/End, PageUp/PageDown, and Man's horizontal Enter. With
    /// Shift the selection range extends from its anchor instead of moving
    /// a single cell. Read-only grids navigate and select, never edit.
    /// </summary>
    private static void Navigate(
        DataGrid grid, Key key, bool ctrl, bool shift,
        object? originItem, DataGridColumn? originColumn, bool edit)
    {
        var columns = VisibleColumns(grid);
        if (columns.Count == 0 || grid.Items.Count == 0)
            return;

        // Enter/Tab advance to the next editable cell; arrows land on
        // every cell like Excel and edit only where editable.
        var sample = originItem ?? grid.CurrentCell.Item ?? grid.SelectedItem;
        var reachable = columns.Select(c =>
            key != Key.Enter || !edit || IsEditableColumn(grid, c, sample)).ToArray();
        var current = CurrentPosition(grid, columns, originItem, originColumn);
        if (current is not { } pos)
        {
            var start = GridCellNavigator.GridCorner(reachable, grid.Items.Count, toEnd: false);
            if (start is { } first)
            {
                StateOf(grid).SelectionAnchor = first;
                MoveCurrent(grid, columns, first, edit);
            }
            return;
        }

        if (pos.Column < 0)
            pos = new GridCellNavigator.CellPosition(pos.Row, 0);

        var rtl = grid.FlowDirection == FlowDirection.RightToLeft;
        GridCellNavigator.CellPosition? target = key switch
        {
            Key.Enter => GridCellNavigator.Advance(
                reachable, grid.Items.Count, pos, shift ? -1 : 1),
            Key.Left => ctrl
                ? GridCellNavigator.JumpToEdge(reachable, grid.Items.Count, pos, 0, rtl ? 1 : -1)
                : GridCellNavigator.MoveDirectional(reachable, grid.Items.Count, pos, 0, rtl ? 1 : -1),
            Key.Right => ctrl
                ? GridCellNavigator.JumpToEdge(reachable, grid.Items.Count, pos, 0, rtl ? -1 : 1)
                : GridCellNavigator.MoveDirectional(reachable, grid.Items.Count, pos, 0, rtl ? -1 : 1),
            Key.Up => ctrl
                ? GridCellNavigator.JumpToEdge(reachable, grid.Items.Count, pos, -1, 0)
                : GridCellNavigator.MoveDirectional(reachable, grid.Items.Count, pos, -1, 0),
            Key.Down => ctrl
                ? GridCellNavigator.JumpToEdge(reachable, grid.Items.Count, pos, 1, 0)
                : GridCellNavigator.MoveDirectional(reachable, grid.Items.Count, pos, 1, 0),
            Key.Home => ctrl
                ? GridCellNavigator.GridCorner(reachable, grid.Items.Count, toEnd: false)
                : GridCellNavigator.RowEdge(reachable, grid.Items.Count, pos, toEnd: false),
            Key.End => ctrl
                ? GridCellNavigator.GridCorner(reachable, grid.Items.Count, toEnd: true)
                : GridCellNavigator.RowEdge(reachable, grid.Items.Count, pos, toEnd: true),
            Key.PageUp => GridCellNavigator.PageMove(
                reachable, grid.Items.Count, pos, PageSizeOf(grid), -1),
            Key.PageDown => GridCellNavigator.PageMove(
                reachable, grid.Items.Count, pos, PageSizeOf(grid), 1),
            _ => null
        };

        if (target is not { } destination)
        {
            // Enter past the last editable cell opens the real
            // next line (entry schedules only), instead of
            // wrapping or staying on the filled last row.
            if ((key == Key.Enter || key == Key.Down)
                && !shift && !ctrl && edit
                && TryMaterializeBlankRow(grid, out var blank,
                    out var blankColumn)
                && blank is not null && blankColumn is not null)
            {
                var row = grid.Items.IndexOf(blank);
                var col = columns.IndexOf(blankColumn);
                if (row >= 0 && col >= 0)
                {
                    var next = new GridCellNavigator.CellPosition(row, col);
                    StateOf(grid).SelectionAnchor = next;
                    MoveCurrent(grid, columns, next, edit: true);
                }
            }
            return;
        }

        var state = StateOf(grid);
        if (shift && key != Key.Enter)
        {
            var anchor = state.SelectionAnchor ?? pos;
            state.SelectionAnchor = anchor;
            SetSelectionRange(grid, columns,
                GridCellNavigator.NormalizeSelection(anchor, destination));
            MoveCurrent(grid, columns, destination, edit: false);
            return;
        }

        state.SelectionAnchor = destination;
        MoveCurrent(grid, columns, destination, edit);
    }

    private static void Grid_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not DataGrid grid || grid.IsReadOnly || !grid.IsEnabled)
            return;
        if (IsEditing(grid) || IsColumnHeaderFocused())
            return;
        if (string.IsNullOrEmpty(e.Text) || e.Text.Any(char.IsControl))
            return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0)
            return;

        var columns = VisibleColumns(grid);
        var current = CurrentPosition(grid, columns, null, null);
        if (current is not { } pos || pos.Column < 0)
            return;

        var column = columns[pos.Column];
        if (!IsEditableColumn(grid, column, grid.Items[pos.Row]))
            return;

        var item = grid.Items[pos.Row];
        var typed = LangDirSv.WesternDigits(e.Text);
        e.Handled = true;
        // Buffer first, then activate synchronously: fast typing
        // appends to the buffer instead of each queued activation
        // overwriting the previous character (Man 2026-12-30:
        // grids not smooth). PreparingCellForEdit consumes the
        // buffer; if the editor already exists the flush inserts
        // at the caret.
        var state = StateOf(grid);
        if (ReferenceEquals(state.PendingItem, item) &&
            ReferenceEquals(state.PendingColumn, column))
            state.PendingText += typed;
        else
        {
            state.PendingText = typed;
            state.PendingItem = item;
            state.PendingColumn = column;
        }
        BeginEditSync(grid, item, column);
        if (!state.PendingQueued)
        {
            state.PendingQueued = true;
            grid.Dispatcher.BeginInvoke(new Action(() =>
            {
                state.PendingQueued = false;
                if (state.PendingText.Length == 0)
                    return;
                if (Keyboard.FocusedElement is DependencyObject focused &&
                    FindParent<TextBox>(focused) is { } editor &&
                    ReferenceEquals(FindParent<DataGrid>(editor), grid) &&
                    ReferenceEquals(grid.CurrentCell.Item, state.PendingItem) &&
                    ReferenceEquals(grid.CurrentCell.Column, state.PendingColumn))
                {
                    var at = editor.SelectionStart;
                    editor.Text = editor.Text[..at] + state.PendingText +
                                  editor.Text[(at + editor.SelectionLength)..];
                    editor.CaretIndex = at + state.PendingText.Length;
                    state.PendingText = string.Empty;
                    state.PendingItem = null;
                    state.PendingColumn = null;
                }
            }), System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private static void Grid_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not DataGrid grid || !grid.IsEnabled)
            return;
        if (e.LeftButton != MouseButtonState.Pressed)
            return;

        var state = StateOf(grid);
        if (state.DragAnchor is not { } anchor)
            return;

        var cell = FindParent<DataGridCell>(e.OriginalSource as DependencyObject);
        var row = cell == null ? null : FindParent<DataGridRow>(cell);
        if (cell == null || row?.Item == null)
            return;

        // A click is not a drag: require real movement past the
        // system drag threshold before cancelling the edit and
        // starting a range selection.
        var position = e.GetPosition(grid);
        if (Math.Abs(position.X - state.DragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - state.DragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var columns = VisibleColumns(grid);
        var pos = new GridCellNavigator.CellPosition(
            grid.Items.IndexOf(row.Item), columns.IndexOf(cell.Column));
        if (pos.Row < 0 || pos.Column < 0 || pos == anchor)
            return;

        state.EditToken++;
        if (IsEditing(grid))
        {
            grid.CancelEdit(DataGridEditingUnit.Cell);
            grid.CancelEdit(DataGridEditingUnit.Row);
        }

        state.SelectionAnchor = anchor;
        SetSelectionRange(grid, columns,
            GridCellNavigator.NormalizeSelection(anchor, pos));
        grid.CurrentCell = new DataGridCellInfo(row.Item, cell.Column);
        e.Handled = true;
    }

    private static void Grid_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (sender is DataGrid grid)
            StateOf(grid).DragAnchor = null;
    }

    // ------------------------------------------------------------------
    // Binding-target resolution shared by copy/paste/clear/fill.
    // Columns bind through plain properties, nested paths, dictionary
    // indexers ("[Code]", "Values[Name]"), combo selected-value and
    // template ClipboardContentBinding/SortMemberPath hooks. The old
    // resolver understood only a first-segment property of a bound
    // column, so copy produced blanks and paste/clear aborted in
    // report, search-dialog and template-column warehouse windows.
    // ------------------------------------------------------------------

    private sealed record BindingTarget(
        object Owner, PropertyInfo? Property, string? IndexerKey, Type ValueType)
    {
        public object? Get() => IndexerKey is not null
            ? ((IDictionary)Owner).Contains(IndexerKey) ? ((IDictionary)Owner)[IndexerKey] : null
            : Property!.GetValue(Owner);

        public void Set(object? value)
        {
            if (IndexerKey is not null)
                ((IDictionary)Owner)[IndexerKey] = value;
            else
                Property!.SetValue(Owner, value);
        }
    }

    private static string? ColumnBindingPath(DataGridColumn column)
        => GridSearchBehavior.ColumnPath(column);

    private static object? ReadSegment(object current, GridBindingPath.Segment segment)
    {
        if (segment.IsIndexer)
        {
            if (current is IDictionary<string, object?> map)
                return map.TryGetValue(segment.Name, out var value) ? value : null;
            if (current is IDictionary dictionary)
                return dictionary.Contains(segment.Name) ? dictionary[segment.Name] : null;
            return null;
        }
        if (current is IDictionary<string, object?> named)
            return named.TryGetValue(segment.Name, out var namedValue) ? namedValue : null;
        if (current is IDictionary plain)
            return plain.Contains(segment.Name) ? plain[segment.Name] : null;
        var property = current.GetType().GetProperty(segment.Name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
        return property is { } readable && readable.GetIndexParameters().Length == 0
            ? readable.GetValue(current)
            : null;
    }

    private static object? ReadColumnValue(DataGridColumn column, object item)
    {
        var path = ColumnBindingPath(column);
        if (string.IsNullOrWhiteSpace(path))
            return null;
        object? current = item;
        foreach (var segment in GridBindingPath.Parse(path))
        {
            if (current is null)
                return null;
            current = ReadSegment(current, segment);
        }
        return current;
    }

    private static BindingTarget? ResolveTarget(DataGridColumn column, object item)
    {
        var path = ColumnBindingPath(column);
        if (string.IsNullOrWhiteSpace(path))
            return null;
        var segments = GridBindingPath.Parse(path);
        if (segments.Count == 0)
            return null;

        object? owner = item;
        for (var i = 0; i < segments.Count - 1; i++)
        {
            if (owner is null)
                return null;
            owner = ReadSegment(owner, segments[i]);
        }
        if (owner is null)
            return null;

        var last = segments[^1];
        if (last.IsIndexer)
        {
            if (owner is not IDictionary dictionary)
                return null;
            var existing = dictionary.Contains(last.Name) ? dictionary[last.Name] : null;
            return new BindingTarget(owner, null, last.Name,
                existing?.GetType() ?? typeof(string));
        }
        if (owner is IDictionary)
            return new BindingTarget(owner, null, last.Name, typeof(string));

        var property = owner.GetType().GetProperty(last.Name,
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
        return property is { CanWrite: true } writable &&
               writable.GetIndexParameters().Length == 0
            ? new BindingTarget(owner, writable, null, writable.PropertyType)
            : null;
    }

    private static void ClearSelectedCells(DataGrid grid)
    {
        var columns = VisibleColumns(grid);
        if (columns.Count == 0 || grid.Items.Count == 0)
            return;

        // Read-only/unwritable cells in the range are skipped, not
        // fatal: a schedule range almost always spans a code/total
        // column, and aborting made Delete/Ctrl+X unusable there.
        var range = SelectionRangeOf(grid, columns);
        var staged = new List<(BindingTarget target, object? value)>();
        foreach (var cell in GridCellNavigator.SelectionCells(range))
        {
            var column = columns[cell.Column];
            if (column.IsReadOnly)
                continue;
            var target = ResolveTarget(column, grid.Items[cell.Row]);
            if (target is null)
                continue;
            TryConvertValue(string.Empty, target.ValueType, out var value);
            staged.Add((target, value));
        }

        foreach (var (target, value) in staged)
            target.Set(value);
    }

    private static void FillDown(DataGrid grid)
    {
        var columns = VisibleColumns(grid);
        if (columns.Count == 0 || grid.Items.Count == 0)
            return;

        var range = SelectionRangeOf(grid, columns);
        if (range.BottomRow <= range.TopRow)
            return;

        var staged = new List<(BindingTarget target, object? value)>();
        foreach (var (source, targetCell) in GridCellNavigator.FillDownPlan(range))
        {
            var column = columns[targetCell.Column];
            if (column.IsReadOnly)
                continue;
            var target = ResolveTarget(column, grid.Items[targetCell.Row]);
            if (target is null)
                continue;
            staged.Add((target, ReadColumnValue(column, grid.Items[source.Row])));
        }

        foreach (var (target, value) in staged)
            target.Set(value);
    }

    private static void Grid_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Under an input method (IME / text services, common with Arabic layouts)
        // the real key arrives as Key.ImeProcessed; resolve it so Enter is seen.
        var effectiveKey = e.Key switch
        {
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.System => e.SystemKey,
            _ => e.Key
        };

        if (sender is not DataGrid grid || !grid.IsEnabled)
            return;

        // A window-local grid handler that already claimed the
        // key (unit picker, search-insert) owns it: this handler
        // is registered handledEventsToo for late grids, but it
        // must never ALSO commit+advance after the local action.
        if (e.Handled)
            return;

        if (IsColumnHeaderFocused())
            return;

        var ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        var shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        var alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;

        // A ComboBox editor with its drop-down open owns the keyboard
        // (arrows pick, Esc closes); Enter accepts the selection first
        // and then advances, in the deferred slot the normal path uses.
        if (!grid.IsReadOnly && IsComboDropDownOpenInCell(grid))
        {
            if (effectiveKey == Key.Enter && !ctrl && !alt)
            {
                var comboItem = grid.CurrentCell.Item ?? grid.SelectedItem;
                var comboColumn = grid.CurrentCell.Column;
                var comboDirection = shift ? -1 : 1;
                grid.Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        if (TryCommitEdit(grid))
                            MoveToNextEditableCell(grid, comboItem, comboColumn, edit: true, comboDirection);
                    }),
                    System.Windows.Threading.DispatcherPriority.Input);
            }
            return;
        }

        // A DatePicker editor owns the arrow keys while editing
        // (owner directive 2026-12-02: arrows control the date
        // segments); the central DateArw handler steps/moves the
        // segments, and Shift+arrows keep text selection. Enter
        // and Tab still belong to the grid contract below.
        if (!grid.IsReadOnly && !ctrl && !alt &&
            effectiveKey is Key.Left or Key.Right or Key.Up or Key.Down &&
            IsDateEditorFocused(grid))
        {
            return;
        }

        // A centrally wired contextual-search cell editor owns
        // Enter: unique match placed in place, none/multiple opens
        // the entity search window, then CommitAndAdvance commits
        // and moves horizontally. Window-wired cell suggestions
        // keep this handler's commit+resolve Enter.
        if (effectiveKey == Key.Enter && !ctrl && !alt
            && ShouTech.App.Views.ContextualSearchRegistry.OwnsEnter(
                Keyboard.FocusedElement as DependencyObject))
            return;

        var navigationKey = effectiveKey is Key.Left or Key.Right or Key.Up or Key.Down
            or Key.Home or Key.End or Key.PageUp or Key.PageDown or Key.Enter;

        // Man 2026-12-23: Enter moves HORIZONTALLY; keyboard arrows
        // move cell to cell in all directions (RTL mirrors
        // horizontal in Navigate). Only Home/End keep caret duty
        // while editing text.
        if (!grid.IsReadOnly && !ctrl && !alt && IsEditing(grid) &&
            effectiveKey is Key.Home or Key.End &&
            Keyboard.FocusedElement is DependencyObject editorFocus &&
            FindParent<TextBox>(editorFocus) is { AcceptsReturn: false })
        {
            return;
        }

        // Read-only (report/browse) grids: navigate, select, and copy —
        // never edit.
        if (grid.IsReadOnly)
        {
            if (ctrl && !alt && effectiveKey == Key.C)
            {
                CopySelection(grid);
                e.Handled = true;
                return;
            }
            if (ctrl && !alt && effectiveKey == Key.A)
            {
                grid.SelectAll();
                e.Handled = true;
                return;
            }
            if (effectiveKey == Key.Tab)
            {
                // Man 2026-12-30: Tab is window navigation, never
                // cell navigation. It leaves the grid for the next
                // field/button of the window (Shift+Tab backwards);
                // arrows and Enter move inside the grid.
                e.Handled = true;
                grid.Dispatcher.BeginInvoke(
                    new Action(() => ExitGridByTab(grid, shift)),
                    System.Windows.Threading.DispatcherPriority.Input);
                return;
            }
            // Enter in a read-only grid belongs to the window
            // (accept the picker row, open/drill the record): the
            // horizontal-Enter contract is for entry grids. Swallowing
            // it here made item-search Enter jump the selection
            // instead of opening the chosen item.
            if (!navigationKey || effectiveKey == Key.Enter)
                return;

            e.Handled = true;
            var browseItem = grid.CurrentCell.Item ?? grid.SelectedItem;
            var browseColumn = grid.CurrentCell.Column;
            grid.Dispatcher.BeginInvoke(
                new Action(() => Navigate(grid, effectiveKey, ctrl, shift, browseItem, browseColumn, edit: false)),
                System.Windows.Threading.DispatcherPriority.Input);
            return;
        }

        if (effectiveKey == Key.Escape)
        {
            if (IsEditing(grid))
            {
                // Excel: Escape cancels THIS cell only; sibling cells
                // already committed in the row keep their values.
                var escItem = grid.CurrentCell.Item;
                var escColumn = grid.CurrentCell.Column;
                grid.CancelEdit(DataGridEditingUnit.Cell);
                e.Handled = true;
                if (escItem != null && escColumn != null)
                    grid.Dispatcher.BeginInvoke(new Action(() =>
                        FocusCurrentCell(grid, escItem, escColumn)),
                        System.Windows.Threading.DispatcherPriority.Input);
            }
            return;
        }

        // Inside a text editor, Ctrl+C/X/V/A are the editor's own
        // clipboard, not the grid's range clipboard.
        if (ctrl && !alt && IsEditing(grid) &&
            effectiveKey is Key.C or Key.X or Key.V or Key.A &&
            Keyboard.FocusedElement is DependencyObject clipFocus &&
            FindParent<TextBox>(clipFocus) != null)
            return;

        if (ctrl && !alt)
        {
            // Fill-down / delete-rows must not act on a stale model
            // while an edit is uncommitted.
            if (effectiveKey is Key.D or Key.OemMinus or Key.Subtract &&
                IsEditing(grid) && !TryCommitEdit(grid))
            {
                e.Handled = true;
                return;
            }
            switch (effectiveKey)
            {
                case Key.C:
                    CopySelection(grid);
                    e.Handled = true;
                    return;
                case Key.V:
                    PasteClipboard(grid);
                    e.Handled = true;
                    return;
                case Key.X:
                    CopySelection(grid);
                    ClearSelectedCells(grid);
                    e.Handled = true;
                    return;
                case Key.A:
                    grid.SelectAll();
                    e.Handled = true;
                    return;
                case Key.D:
                    FillDown(grid);
                    e.Handled = true;
                    return;
                case Key.OemPlus:
                case Key.Add:
                    if (shift)
                    {
                        InsertRow(grid);
                        e.Handled = true;
                        return;
                    }
                    break;
                case Key.OemMinus:
                case Key.Subtract:
                    DeleteSelectedRows(grid);
                    e.Handled = true;
                    return;
            }
        }

        if (effectiveKey == Key.Insert && !ctrl && !alt)
        {
            InsertRow(grid);
            e.Handled = true;
            return;
        }

        if (effectiveKey == Key.Delete && !IsEditing(grid))
        {
            ClearSelectedCells(grid);
            e.Handled = true;
            return;
        }

        if (effectiveKey == Key.F2)
        {
            // Excel F2 edits in place with the caret at the end;
            // typing (not F2) replaces the content.
            if (IsEditing(grid) &&
                Keyboard.FocusedElement is DependencyObject f2Focus &&
                FindParent<TextBox>(f2Focus) is { } f2Editor)
            {
                f2Editor.CaretIndex = f2Editor.Text.Length;
                f2Editor.SelectionLength = 0;
            }
            else
            {
                var columns = VisibleColumns(grid);
                var current = CurrentPosition(grid, columns, null, null);
                if (current is { } pos && pos.Column >= 0
                    && IsEditableColumn(grid, columns[pos.Column], grid.Items[pos.Row]))
                {
                    StateOf(grid).CaretAtEndOnEdit = true;
                    FocusAndBeginEdit(grid, grid.Items[pos.Row], columns[pos.Column]);
                }
            }
            e.Handled = true;
            return;
        }

        if (effectiveKey == Key.Tab)
        {
            // Man 2026-12-30: Tab leaves the grid for the window's
            // next field/button; it never advances a cell. A failed
            // commit keeps the user in the cell, as with Enter.
            e.Handled = true;
            grid.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (TryCommitEdit(grid))
                    ExitGridByTab(grid, shift);
            }), System.Windows.Threading.DispatcherPriority.Input);
            return;
        }

        if (!navigationKey)
            return;

        if (effectiveKey == Key.Enter)
        {
            if (ctrl || alt)
                return;
            // A multi-line cell editor keeps Enter as a newline.
            if (IsInMultiLineCellEditor(grid))
                return;
        }
        else if (Keyboard.FocusedElement is not DependencyObject focused ||
                 (FindParent<DataGridCell>(focused) == null &&
                  !ReferenceEquals(focused, grid) &&
                  FindParent<DataGrid>(focused) == null))
        {
            // Focus on the grid itself (empty area, row header,
            // search close) still navigates; only focus outside
            // the grid or on a column header yields.
            return;
        }

        var originItem = grid.CurrentCell.Item ?? grid.SelectedItem;
        var originColumn = grid.CurrentCell.Column;
        // Excel-like (Man 2026-12-23): merely moving to a cell —
        // arrows, Home/End, Page, Enter — makes it ready to type
        // in at once, no double-click activation. Shift+arrow is
        // range selection and does not edit. Read-only cells and
        // read-only grids are landed on but never edited
        // (FocusAndBeginEdit guards both).
        var editOnMove = !(shift && effectiveKey != Key.Enter);

        e.Handled = true;
        grid.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (!TryCommitEdit(grid))
                    return;
                Navigate(grid, effectiveKey, ctrl, shift, originItem, originColumn, edit: editOnMove);
            }),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private static bool IsColumnHeaderFocused() =>
        Keyboard.FocusedElement is DependencyObject focused
        && FindParent<System.Windows.Controls.Primitives.DataGridColumnHeader>(focused) != null;

    /// <summary>
    /// True when the keyboard focus sits in a ComboBox that belongs to a cell
    /// of this grid and its drop-down is open. Such a ComboBox must receive
    /// Enter itself so it can accept the highlighted selection.
    /// </summary>
    private static bool IsComboDropDownOpenInCell(DataGrid grid)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return false;

        var combo = FindParent<ComboBox>(focused);
        if (combo is not { IsDropDownOpen: true }) return false;

        var cell = FindParent<DataGridCell>(combo);
        return cell != null && ReferenceEquals(FindParent<DataGrid>(cell), grid);
    }

    /// <summary>
    /// True when the keyboard focus sits in a DatePicker editor
    /// of this grid; arrow keys there control the date segments
    /// (central DateArw behavior) instead of navigating cells.
    /// </summary>
    private static bool IsDateEditorFocused(DataGrid grid)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return false;

        var picker = FindParent<DatePicker>(focused);
        if (picker == null) return false;

        var cell = FindParent<DataGridCell>(picker);
        return cell != null && ReferenceEquals(FindParent<DataGrid>(cell), grid);
    }

    /// <summary>
    /// True when the keyboard focus sits in a multi-line TextBox cell editor
    /// of this grid; Enter there inserts a newline instead of navigating.
    /// </summary>
    private static bool IsInMultiLineCellEditor(DataGrid grid)
    {
        if (Keyboard.FocusedElement is not DependencyObject focused) return false;

        var textBox = FindParent<TextBox>(focused);
        if (textBox is not { AcceptsReturn: true }) return false;

        var cell = FindParent<DataGridCell>(textBox);
        return cell != null && ReferenceEquals(FindParent<DataGrid>(cell), grid);
    }

    /// <summary>Commits the current cell/row edit and moves to the
    /// next editable cell in reading order — the Enter advance,
    /// exposed for centrally wired contextual-search cell editors
    /// after a unique match or picker choice is placed.</summary>
    public static void CommitAndAdvance(
        DataGrid grid, object? originItem, DataGridColumn? originColumn, int direction = 1)
    {
        if (TryCommitEdit(grid))
            MoveToNextEditableCell(grid, originItem, originColumn, edit: true, direction);
    }

    /// <summary>
    /// Enter moves to the next editable cell in the same row and starts editing
    /// it; Shift+Enter moves to the previous editable cell. "Next" follows
    /// DisplayIndex, which is the reading order (it already mirrors under
    /// RightToLeft), so the movement matches the reading direction (right to
    /// left in Arabic, left to right otherwise). After the last editable cell
    /// of a row the move continues at the first editable cell of the next row
    /// (reverse: the last editable cell of the previous row); when there is no
    /// further editable cell the focus stays where it is. The item list is
    /// re-read here, after the edit committed, so a row the window auto-created
    /// during the commit is entered naturally. The target computation itself
    /// lives in <see cref="GridCellNavigator"/> and is unit-tested there.
    /// </summary>
    private static void MoveToNextEditableCell(
        DataGrid grid, object? originItem, DataGridColumn? originColumn, bool edit = true, int direction = 1)
    {
        // All visible columns in reading order. In view mode (edit: false)
        // every column reports IsReadOnly, so all of them count as targets.
        var columns = grid.Columns
            .Where(c => c.Visibility == Visibility.Visible)
            .OrderBy(c => c.DisplayIndex)
            .ToList();

        if (columns.Count == 0 || grid.Items.Count == 0) return;

        var reachable = columns
            .Select(c => !edit || IsEditableColumn(grid, c, originItem))
            .ToArray();

        var currentItem = originItem ?? grid.CurrentCell.Item ?? grid.SelectedItem;

        GridCellNavigator.CellPosition start;
        if (currentItem == null)
        {
            // No current cell at all: forward starts before the first column
            // of the first row, backward after the last column of the last row.
            start = direction >= 0
                ? new GridCellNavigator.CellPosition(0, -1)
                : new GridCellNavigator.CellPosition(grid.Items.Count - 1, columns.Count);
        }
        else
        {
            var row = grid.Items.IndexOf(currentItem);
            if (row < 0) return;

            var currentColumn = originColumn ?? grid.CurrentCell.Column;
            var col = currentColumn == null
                ? (direction >= 0 ? -1 : columns.Count)
                : columns.IndexOf(currentColumn);

            start = new GridCellNavigator.CellPosition(row, col);
        }

        var target = GridCellNavigator.Advance(reachable, grid.Items.Count, start, direction);
        if (target == null)
        {
            // Tab / combo Enter / search-cell Enter past the last
            // editable cell opens the real next line exactly like
            // Enter in Navigate does — before this, those paths
            // dead-ended on the filled last row (issue 40 audit).
            if (direction > 0 && edit
                && TryMaterializeBlankRow(grid, out var blank,
                    out var blankColumn)
                && blank is not null && blankColumn is not null)
            {
                SelectItem(grid, blank, blankColumn);
                grid.ScrollIntoView(blank, blankColumn);
                grid.Dispatcher.BeginInvoke(new Action(() =>
                    FocusAndBeginEdit(grid, blank, blankColumn)),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
            return;
        }

        var targetItem = grid.Items[target.Value.Row];
        var targetColumn = columns[target.Value.Column];

        SelectItem(grid, targetItem, targetColumn);
        grid.ScrollIntoView(targetItem, targetColumn);

        var token = ++StateOf(grid).MoveToken;
        grid.Dispatcher.BeginInvoke(
            new Action(() =>
            {
                if (StateOf(grid).MoveToken != token)
                    return;
                if (edit && IsEditableColumn(grid, targetColumn, targetItem))
                    FocusAndBeginEdit(grid, targetItem, targetColumn);
                else
                    FocusCurrentCell(grid, targetItem, targetColumn);
            }),
            System.Windows.Threading.DispatcherPriority.Input);
    }

    private static void FocusAndBeginEdit(DataGrid grid, object item, DataGridColumn column)
    {
        if (!IsEditableColumn(grid, column, item))
            return;

        try
        {
            FocusCurrentCell(grid, item, column);

            // Focusing can reset the current cell; make sure it is the target.
            grid.CurrentCell = new DataGridCellInfo(item, column);

            if (!grid.BeginEdit())
            {
                // The cell container may not be generated yet (virtualized row or
                // column): retry once after layout has settled.
                grid.Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        try
                        {
                            if (!ReferenceEquals(grid.CurrentCell.Item, item) ||
                                !ReferenceEquals(grid.CurrentCell.Column, column))
                                return;
                            FocusCurrentCell(grid, item, column);
                            grid.CurrentCell = new DataGridCellInfo(item, column);
                            grid.BeginEdit();
                        }
                        catch (Exception exL369)
                        {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL369, "DataGridTableBehavior.FocusAndBeginEdit");
                        }
                    }),
                    System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
        catch (Exception exL374)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL374, "DataGridTableBehavior.FocusAndBeginEdit");
        }
    }

    private static bool FocusCurrentCell(DataGrid grid, object item, DataGridColumn column)
    {
        try
        {
            // Realize the row and (with column virtualization) the
            // column. No forced UpdateLayout passes: they defeated
            // virtualization and made selection jump on long grids;
            // the caller retries at ApplicationIdle if the container
            // is not realized yet.
            grid.ScrollIntoView(item, column);

            var row = grid.ItemContainerGenerator.ContainerFromItem(item) as DataGridRow;
            if (row == null)
            {
                grid.ScrollIntoView(item);
                row = grid.ItemContainerGenerator.ContainerFromItem(item) as DataGridRow;
            }

            if (row != null)
            {
                foreach (var cell in FindVisualChildren<DataGridCell>(row))
                {
                    if (ReferenceEquals(cell.Column, column))
                    {
                        cell.Focus();
                        return true;
                    }
                }
            }

            grid.Focus();
        }
        catch (Exception exL409)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL409, "DataGridTableBehavior.FocusCurrentCell");
        }

        return false;
    }

    /// <summary>
    /// Man 2026-12-30: a grid is ONE Tab stop of its window. Tab
    /// arriving at the grid lands on its first cell (first row,
    /// first editable column in reading order; first visible
    /// column in a read-only grid), ready to write at once in an
    /// entry grid. The next Tab leaves the grid again — see
    /// ExitGridByTab and BaseWin's window Tab handler.
    /// </summary>
    public static void FocusFirstCell(DataGrid grid)
    {
        try
        {
            var columns = VisibleColumns(grid);
            if (columns.Count == 0 || grid.Items.Count == 0)
            {
                grid.Focus();
                return;
            }
            var item = grid.Items[0];
            var column = grid.IsReadOnly
                ? columns[0]
                : columns.FirstOrDefault(c => IsEditableColumn(grid, c, item))
                  ?? columns[0];
            SelectItem(grid, item, column);
            grid.ScrollIntoView(item, column);
            grid.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!grid.IsReadOnly && IsEditableColumn(grid, column, item))
                    FocusAndBeginEdit(grid, item, column);
                else
                    FocusCurrentCell(grid, item, column);
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }
        catch (Exception exFirst)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed,
                exFirst, "DataGridTableBehavior.FocusFirstCell");
        }
    }

    /// <summary>Tab out of a grid whose window has no central Tab
    /// handler (plain dialogs): move focus to the next/previous
    /// tab stop outside the grid. BaseWin windows intercept Tab
    /// first and land on the exact next field/button below.</summary>
    private static void ExitGridByTab(DataGrid grid, bool reverse)
    {
        var direction = reverse
            ? FocusNavigationDirection.Previous
            : FocusNavigationDirection.Next;
        if (!grid.MoveFocus(new TraversalRequest(direction)))
        {
            // Nothing after/before the grid: wrap to the window's
            // first/last tab stop rather than trapping focus.
            var window = Window.GetWindow(grid);
            window?.MoveFocus(new TraversalRequest(
                reverse ? FocusNavigationDirection.Last
                        : FocusNavigationDirection.First));
        }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        if (root == null) yield break;

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed) yield return typed;

            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }

    /// <summary>
    /// Excel Ctrl+C: copies the selected cell rectangle as TSV (the full
    /// rectangle, blanks included), in reading order. Works on read-only
    /// grids too; copying never edits.
    /// </summary>
    private static void CopySelection(DataGrid grid)
    {
        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);

        var columns = VisibleColumns(grid);
        if (columns.Count == 0 || grid.Items.Count == 0) return;

        var range = SelectionRangeOf(grid, columns);
        var rows = new List<IReadOnlyList<string>>();
        for (var r = range.TopRow; r <= range.BottomRow; r++)
        {
            var cells = new List<string>();
            for (var c = range.LeftColumn; c <= range.RightColumn; c++)
                cells.Add(GetCellText(columns[c], grid.Items[r]));
            rows.Add(cells);
        }

        try { Clipboard.SetText(GridCellNavigator.SerializeTsv(rows)); }
        catch (Exception exL452)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL452, "DataGridTableBehavior.CopySelection");
        }
    }

    /// <summary>
    /// Excel Ctrl+V: pastes a TSV block anchored at the current cell, by
    /// VISIBLE column position. The whole paste is staged first — any
    /// read-only target, unwritable binding, or unconvertible value aborts
    /// the paste with a cataloged EXL error and nothing is applied.
    /// Rows beyond the existing ones are created only when every cell
    /// staged cleanly. Pasted values land through the same bound
    /// properties as typed values, so window validation and persistence
    /// see exactly what typing would produce.
    /// </summary>
    private static void PasteClipboard(DataGrid grid)
    {
        if (!Clipboard.ContainsText()) return;

        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);

        var raw = Clipboard.GetText();
        if (string.IsNullOrWhiteSpace(raw)) return;

        var rows = GridCellNavigator.ParseTsv(raw);
        rows.RemoveAll(r => r.All(string.IsNullOrEmpty));
        if (rows.Count == 0) return;

        var columns = VisibleColumns(grid);
        if (columns.Count == 0) return;

        var anchor = columns.IndexOf(grid.CurrentCell.Column);
        if (anchor < 0) anchor = 0;

        if (rows.Count > 1 && LooksLikeHeaderRow(rows[0], columns, anchor))
            rows.RemoveAt(0);

        if (rows.Count == 0) return;

        var itemType = GetItemType(grid.ItemsSource);
        if (itemType == null)
        {
            ShowPasteError(grid, "EXL-3001", "TargetTable");
            return;
        }

        var existing = grid.CurrentCell.Item;
        var startRow = existing == null ? grid.Items.Count : grid.Items.IndexOf(existing);
        if (startRow < 0) startRow = grid.Items.Count;

        var needsNewRows = startRow + rows.Count > grid.Items.Count;
        if (needsNewRows &&
            (grid.ItemsSource is not IList { IsReadOnly: false, IsFixedSize: false }))
        {
            ShowPasteError(grid, "EXL-3005", "TargetTable");
            return;
        }

        var errors = new List<string>();
        var staged = new List<(object item, List<(BindingTarget target, object? value)> values)>();
        var appliedCells = 0;

        for (var r = 0; r < rows.Count; r++)
        {
            var item = startRow + r < grid.Items.Count
                ? grid.Items[startRow + r]
                : CreateItem(itemType);

            if (item == null)
            {
                errors.Add(FormatPasteIssue("EXL-3001", $"row={r + 1}"));
                continue;
            }

            var values = new List<(BindingTarget target, object? value)>();
            for (var c = 0; c < rows[r].Count; c++)
            {
                var targetIndex = anchor + c;
                if (targetIndex >= columns.Count)
                {
                    errors.Add(FormatPasteIssue("EXL-3002", $"row={r + 1}"));
                    break;
                }

                var column = columns[targetIndex];
                // Read-only/unwritable columns (item code, totals)
                // are skipped so a block copied from Excel still lands
                // in the editable columns; conversion failures in an
                // editable column still abort the whole paste.
                if (column.IsReadOnly)
                    continue;
                var target = ResolveTarget(column, item);
                if (target is null)
                    continue;

                if (!TryConvertValue(rows[r][c], target.ValueType, out var value))
                {
                    errors.Add(FormatPasteIssue("EXL-3004", $"row={r + 1};column={targetIndex + 1};value={rows[r][c]}"));
                    continue;
                }

                values.Add((target, value));
                appliedCells++;
            }

            staged.Add((item, values));
        }

        if (errors.Count == 0 && appliedCells == 0)
            errors.Add(FormatPasteIssue("EXL-3003", "no editable target cell"));

        if (errors.Count > 0)
        {
            ShowPasteError(grid, "EXL-3004", string.Join(Environment.NewLine, errors.Take(12)) +
                (errors.Count > 12 ? Environment.NewLine + $"... {errors.Count - 12} more errors." : ""));
            return;
        }

        if (grid.ItemsSource is IList list)
        {
            foreach (var entry in staged)
            {
                if (!list.Contains(entry.item))
                    list.Add(entry.item);

                foreach (var (target, value) in entry.values)
                    target.Set(value);

                SelectItem(grid, entry.item);
            }
        }
        else
        {
            foreach (var entry in staged)
                foreach (var (target, value) in entry.values)
                    target.Set(value);
        }

        var last = staged.LastOrDefault().item;
        if (last != null)
        {
            var lastColumnIndex = Math.Min(anchor + rows[^1].Count - 1, columns.Count - 1);
            grid.CurrentCell = new DataGridCellInfo(last, columns[lastColumnIndex]);
            grid.ScrollIntoView(last, columns[lastColumnIndex]);
            StateOf(grid).SelectionAnchor = new GridCellNavigator.CellPosition(
                startRow, anchor);
            SetSelectionRange(grid, columns, new GridCellNavigator.CellRange(
                startRow, anchor,
                startRow + rows.Count - 1, lastColumnIndex));
        }
    }

    private static bool LooksLikeHeaderRow(
        List<string> row,
        List<DataGridColumn> columns,
        int anchor)
    {
        var matches = 0;
        var checkedCells = 0;

        for (var i = 0; i < row.Count && anchor + i < columns.Count; i++)
        {
            var text = NormalizeHeader(row[i]);
            if (text.Length == 0) continue;

            checkedCells++;
            var column = columns[anchor + i];
            var binding = GetBindingPropertyName(column);
            var header = GetHeaderText(column);

            if (text == NormalizeHeader(binding) || text == NormalizeHeader(header))
                matches++;
        }

        return checkedCells > 0 && matches >= Math.Max(1, Math.Min(2, checkedCells));
    }

    private static string? GetBindingPropertyName(DataGridColumn column)
    {
        var segments = GridBindingPath.Parse(ColumnBindingPath(column));
        return segments.Count == 0 ? null : segments[0].Name;
    }

    private static string GetHeaderText(DataGridColumn column)
    {
        return column.Header switch
        {
            string s => s,
            TextBlock tb => tb.Text,
            ContentControl cc when cc.Content is string s => s,
            _ => column.Header?.ToString() ?? string.Empty
        };
    }

    private static string NormalizeHeader(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        var chars = value.Trim()
            .Where(c => char.IsLetterOrDigit(c))
            .ToArray();

        return new string(chars).ToUpperInvariant();
    }

    private static object? CreateItem(Type itemType)
    {
        try { return Activator.CreateInstance(itemType); }
        catch (Exception exL659) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL659, "DataGridTableBehavior.CreateItem"); return null; }
    }

    private static bool TryConvertValue(string text, Type targetType, out object? value)
    {
        text = text.Trim();
        var nullable = Nullable.GetUnderlyingType(targetType);
        var type = nullable ?? targetType;

        if (text.Length == 0)
        {
            value = nullable != null || !type.IsValueType ? null : Activator.CreateInstance(type);
            return true;
        }

        if (type == typeof(string))
        {
            value = text;
            return true;
        }

        if (type == typeof(decimal))
        {
            if (decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var d) ||
                decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowLeadingSign,
                    CultureInfo.CurrentCulture, out d))
            {
                value = d;
                return true;
            }
        }
        else if (type == typeof(int) &&
                 int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
        {
            value = i;
            return true;
        }
        else if (type == typeof(long) &&
                 long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
        {
            value = l;
            return true;
        }
        else if (type == typeof(double) &&
                 double.TryParse(text, NumberStyles.Float | NumberStyles.AllowThousands,
                     CultureInfo.InvariantCulture, out var dbl))
        {
            value = dbl;
            return true;
        }
        else if (type == typeof(Guid) && Guid.TryParse(text, out var g))
        {
            value = g;
            return true;
        }
        else if (type == typeof(bool) && bool.TryParse(text, out var b))
        {
            value = b;
            return true;
        }
        else if (type == typeof(DateTime) && DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out var dt))
        {
            value = dt;
            return true;
        }
        else if (type.IsEnum && Enum.TryParse(type, text, true, out var e))
        {
            value = e;
            return true;
        }

        value = null;
        return false;
    }

    private static string FormatPasteIssue(string code, string context)
    {
        var definition = ErrorCatalog.Resolve(code);
        return $"[{definition.Code}] {definition.Name} | {definition.CatalogRef} | {context}";
    }

    private static void ShowPasteError(DataGrid grid, string code, string details)
    {
        var definition = ErrorCatalog.Resolve(code);
        var message = $"[{definition.Code}] {definition.Name}\nCatalog: {definition.CatalogRef}\nSeverity: {definition.Severity}\n{definition.Message}";
        if (!string.IsNullOrWhiteSpace(details))
            message += $"\nDetails: {details}";

        var owner = Window.GetWindow(grid);
        var icon = string.Equals(definition.Severity, "Critical", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(definition.Severity, "Error", StringComparison.OrdinalIgnoreCase)
            ? MessageBoxImage.Error
            : MessageBoxImage.Warning;
        MessageBox.Show(owner, message, "Data Operation Error", MessageBoxButton.OK, icon);
    }

    private static void Grid_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if (sender is not DataGrid grid) return;

        var menu = grid.ContextMenu;
        if (menu == null)
        {
            menu = new ContextMenu { FlowDirection = grid.FlowDirection };
            grid.ContextMenu = menu;
        }

        menu.FlowDirection = grid.FlowDirection;
        menu.Items.Clear();

        // Header right-click (Man 2026-12-24): column layout for
        // the clicked column (expand, shrink to default, move,
        // reorder) plus the showing/hiding checkbox list, whatever
        // family the table is and whatever cell menu its window
        // registered. Dragging the header itself also reorders.
        if (IsColumnHeader(e.OriginalSource as DependencyObject) &&
            grid.Columns.Any(GetColumnChoosable))
        {
            var header = FindParent<System.Windows.Controls.Primitives.DataGridColumnHeader>(
                e.OriginalSource as DependencyObject);
            if (header?.Column is { } clicked)
                AddColumnLayoutItems(menu, grid, clicked);
            AddColumnItems(menu.Items, grid);
            return;
        }

        // Row-number cell right-click (Man 2026-12-24): the
        // service column owns the ROW menu — audit mark colours
        // first, then the family's line actions — whatever cell
        // menu the window registered. The column-header rule
        // above still wins on a column header.
        if (IsRowHeader(e.OriginalSource as DependencyObject))
        {
            BuildRowHeaderMenu(menu, grid);
            TrimSeparators(menu);
            return;
        }

        // Window-owned cell menu (invoice prices, stock count):
        // replaces the family set, header rule above still wins.
        if (CellMenuStates.TryGetValue(grid, out var cellState) &&
            cellState.Factory?.Invoke() is { } ownMenu)
        {
            ownMenu.FlowDirection = grid.FlowDirection;
            grid.ContextMenu = ownMenu;
            return;
        }

        var ownerWindow = Window.GetWindow(grid);
        var family = grid.ReadLocalValue(ContextFamilyProperty) == DependencyProperty.UnsetValue
            ? FamilyForWindow(ownerWindow)
            : GetContextFamily(grid);
        if (grid.IsReadOnly && family is GridCtxFamily.Entry or GridCtxFamily.Card)
            family = GridCtxFamily.Report;

        // Item Movement (owner 2026-12-18): right-mouse on a
        // grid row carrying a item opens حركة مادة preset to
        // it; falls back to the window's item selection.
        var moveRef = ownerWindow is ShouTech.App.Services.IInfoContextProvider moveProvider
            ? moveProvider.CurrentInfoRef
            : ShouTech.App.Services.InfoContextHub.LastRef;
        var moveCode = ShouTech.App.Views.Reports.MatMoveEntry.ResolveCode(
            moveRef, grid.SelectedItem);
        if (moveCode != null)
        {
            Add(menu, "Inventory.ItemMovement", "Item Movement", (_, _) =>
                ShouTech.App.Views.Reports.MatMoveEntry.Open(ownerWindow, moveCode), true);
        }
        var hasInfo = (ownerWindow is ShouTech.App.Services.IInfoContextProvider provider
                && provider.CurrentInfoRef != null)
            || ShouTech.App.Services.InfoContextHub.LastRef != null;
        if (hasInfo)
        {
            Add(menu, "Context.Information", "Information", (_, _) =>
            {
                if (ownerWindow is ShouTech.App.Services.IInfoContextProvider p
                    && p.CurrentInfoRef is { } reference)
                    ShouTech.App.Views.InfoWin.ShowFor(reference, p.CurrentInfoContext, ownerWindow);
                else
                    ShouTech.App.Views.InfoWin.ShowLast(ownerWindow);
            }, true);
        }
        Add(menu, "Common.Search", "Search",
            (_, _) => GridSearchBehavior.OpenSearch(grid), grid.Items.Count > 0);
        AddSeparator(menu);

        var selectedCount = grid.SelectedItems.Count;
        var canEdit = !grid.IsReadOnly && grid.IsEnabled;
        var canModify = canEdit && CanModifyItems(grid.ItemsSource);
        var canInsert = canEdit && CanInsertItem(grid.ItemsSource);
        var rowIndex = grid.SelectedItem == null
            ? -1
            : grid.Items.IndexOf(grid.SelectedItem);
        var editable = family is not (GridCtxFamily.Report or GridCtxFamily.Picker);

        // Entry families (invoice / voucher / card / entry): the
        // rich data set. Read-only and picker tables never offer an
        // edit action, and an action that cannot run now (posted
        // document, no selection, empty clipboard) does not appear
        // at all instead of sitting disabled.
        if (editable && canInsert)
        {
            Add(menu, "DataGrid.Context.InsertRowAbove", "Insert row above",
                (_, _) => InsertRowAt(grid, 0), rowIndex >= 0);
            Add(menu, "DataGrid.Context.InsertRow", "Insert row",
                (_, _) => InsertRowAt(grid, 1), true);
            Add(menu, "DataGrid.Context.DuplicateRow", "Duplicate row",
                (_, _) => DuplicateRow(grid), canModify && rowIndex >= 0);
        }
        if (editable && canModify && rowIndex >= 0)
        {
            Add(menu, "DataGrid.Context.MoveRowUp", "Move row up",
                (_, _) => MoveRow(grid, -1), rowIndex > 0);
            Add(menu, "DataGrid.Context.MoveRowDown", "Move row down",
                (_, _) => MoveRow(grid, 1), rowIndex < grid.Items.Count - 1);
            Add(menu, "DataGrid.Context.Delete", "Delete row",
                (_, _) => DeleteSelectedRows(grid), selectedCount > 0);
            Add(menu, "DataGrid.Context.ClearRow", "Clear row",
                (_, _) => ClearRow(grid), true);
            Add(menu, "DataGrid.Context.ClearCell", "Clear cell",
                (_, _) => ClearCell(grid),
                grid.CurrentCell.Column is { IsReadOnly: false });
        }
        // Voucher set: debit/credit handling a journal/cash line
        // needs and an invoice line does not.
        if (family == GridCtxFamily.Voucher && canEdit && rowIndex >= 0 &&
            DebitCreditColumns(grid) is not null)
        {
            Add(menu, "DataGrid.Context.SwapDebitCredit", "Swap debit / credit",
                (_, _) => SwapDebitCredit(grid), true);
        }
        AddSeparator(menu);

        Add(menu, "DataGrid.Context.CopyCell", "Copy cell",
            (_, _) => CopyCurrentCell(grid), grid.CurrentCell.Item != null);
        Add(menu, "DataGrid.Context.CopyRow", "Copy row",
            (_, _) => CopySelectedRows(grid), selectedCount > 0);
        Add(menu, "DataGrid.Context.CopySelection", "Copy selection",
            (_, _) => CopySelection(grid), grid.Items.Count > 0);
        Add(menu, "DataGrid.Context.CopySelectionTotal", "Copy selection total",
            (_, _) => CopySelectionTotal(grid), grid.Items.Count > 0);
        if (editable && canEdit)
        {
            Add(menu, "DataGrid.Context.Paste", "Paste from Excel",
                (_, _) => PasteClipboard(grid), Clipboard.ContainsText());
            var range = SelectionRangeOf(grid, VisibleColumns(grid));
            Add(menu, "DataGrid.Context.FillDown", "Fill down",
                (_, _) => FillDown(grid), range.BottomRow > range.TopRow);
        }
        AddSeparator(menu);

        Add(menu, "DataGrid.Context.SelectAll", "Select all",
            (_, _) => grid.SelectAll(), grid.Items.Count > 0);
        Add(menu, "DataGrid.Context.ClearSelection", "Clear selection",
            (_, _) => grid.UnselectAll(), selectedCount > 0);
        AddSeparator(menu);

        // Audit mark from a cell too (the row-number cell is its
        // home; the cell menu carries the same submenu).
        if (selectedCount > 0)
            menu.Items.Add(BuildMarkMenuItem(grid));
        AddSeparator(menu);

        // Table properties from a cell too: the same checkbox list
        // the header opens, as a submenu.
        var columnsItem = new MenuItem
        {
            Header = Loc.Get("MatCard.TableProperties", "Table properties")
        };
        AddColumnItems(columnsItem.Items, grid);
        if (columnsItem.Items.Count > 0)
            menu.Items.Add(columnsItem);
        Add(menu, "DataGrid.Context.FitColumns", "Fit columns",
            (_, _) => FitColumns(grid), grid.Columns.Count > 0);
        Add(menu, "DataGrid.Context.Expand", "Expand table",
            (_, _) => grid.RowHeight = ExpandedRowHeight,
            grid.Items.Count > 0 && grid.RowHeight < ExpandedRowHeight);
        var normalRowHeight = GetNormalRowHeight(grid);
        Add(menu, "DataGrid.Context.NormalSize", "Reset table size",
            (_, _) => grid.RowHeight = normalRowHeight,
            Math.Abs(grid.RowHeight - normalRowHeight) > 0.1);

        // Window-owned extra row actions (report drill-downs).
        if (CellMenuStates.TryGetValue(grid, out var augmentState))
            augmentState.Augment?.Invoke(menu);

        TrimSeparators(menu);
    }

    /// <summary>The row-number cell menu (Man 2026-12-24), by
    /// table family: audit mark colours on every table (marking
    /// is review, allowed on posted/read-only lines too);
    /// insert/duplicate/move/delete/clear line only where the
    /// family edits lines and the grid can; voucher debit/credit
    /// swap on vouchers; copy/select-all everywhere. No dead or
    /// disabled entries.</summary>
    private static void BuildRowHeaderMenu(ContextMenu menu, DataGrid grid)
    {
        var ownerWindow = Window.GetWindow(grid);
        var family = grid.ReadLocalValue(ContextFamilyProperty) == DependencyProperty.UnsetValue
            ? FamilyForWindow(ownerWindow)
            : GetContextFamily(grid);
        var canEdit = !grid.IsReadOnly && grid.IsEnabled;
        var editable = family is not (GridCtxFamily.Report or GridCtxFamily.Picker)
                       && canEdit;
        var canModify = editable && CanModifyItems(grid.ItemsSource);
        var canInsert = editable && CanInsertItem(grid.ItemsSource);
        var rowIndex = grid.SelectedItem == null
            ? -1
            : grid.Items.IndexOf(grid.SelectedItem);
        var selectedCount = grid.SelectedItems.Count;

        if (selectedCount > 0)
            menu.Items.Add(BuildMarkMenuItem(grid));
        AddSeparator(menu);

        if (canInsert)
        {
            Add(menu, "DataGrid.Context.InsertRowAbove", "Insert row above",
                (_, _) => InsertRowAt(grid, 0), rowIndex >= 0);
            Add(menu, "DataGrid.Context.InsertRow", "Insert row",
                (_, _) => InsertRowAt(grid, 1), true);
            Add(menu, "DataGrid.Context.DuplicateRow", "Duplicate row",
                (_, _) => DuplicateRow(grid), canModify && rowIndex >= 0);
        }
        if (canModify && rowIndex >= 0)
        {
            Add(menu, "DataGrid.Context.MoveRowUp", "Move row up",
                (_, _) => MoveRow(grid, -1), rowIndex > 0);
            Add(menu, "DataGrid.Context.MoveRowDown", "Move row down",
                (_, _) => MoveRow(grid, 1), rowIndex < grid.Items.Count - 1);
            Add(menu, "DataGrid.Context.Delete", "Delete row",
                (_, _) => DeleteSelectedRows(grid), selectedCount > 0);
            Add(menu, "DataGrid.Context.ClearRow", "Clear row",
                (_, _) => ClearRow(grid), true);
        }
        if (family == GridCtxFamily.Voucher && canEdit && rowIndex >= 0 &&
            DebitCreditColumns(grid) is not null)
        {
            Add(menu, "DataGrid.Context.SwapDebitCredit", "Swap debit / credit",
                (_, _) => SwapDebitCredit(grid), true);
        }
        AddSeparator(menu);
        Add(menu, "DataGrid.Context.CopyRow", "Copy row",
            (_, _) => CopySelectedRows(grid), selectedCount > 0);
        Add(menu, "DataGrid.Context.SelectAll", "Select all",
            (_, _) => grid.SelectAll(), grid.Items.Count > 0);
        Add(menu, "Common.Search", "Search",
            (_, _) => GridSearchBehavior.OpenSearch(grid), grid.Items.Count > 0);
    }

    /// <summary>Clicked-column layout actions on the header menu
    /// (Man 2026-12-24): expand the column, shrink it back to its
    /// default width after expanding, move it earlier/later or to
    /// either end, and reorder all columns in the chooser dialog.
    /// Every change persists through GridLayoutBehavior. Actions
    /// that cannot run now do not appear.</summary>
    private static void AddColumnLayoutItems(ContextMenu menu, DataGrid grid,
        DataGridColumn column)
    {
        var state = LayoutStateOf(column);
        if (!state.HasDefault)
        {
            state.DefaultWidth = column.Width;
            state.HasDefault = true;
        }
        var current = column.ActualWidth > 0
            ? column.ActualWidth
            : column.Width.IsAbsolute ? column.Width.Value : 100;
        // Sort ascending/descending on the clicked column (Man
        // 2026-12-24 header contract: add/remove columns AND
        // sort). Same central mechanism as the header click;
        // offered only when the column can really sort.
        var canSort = GridSortBehavior.CanSort(grid, column);
        Add(menu, "DataGrid.Context.SortAscending", "Sort ascending",
            (_, _) => GridSortBehavior.SortBy(grid, column,
                System.ComponentModel.ListSortDirection.Ascending),
            canSort);
        Add(menu, "DataGrid.Context.SortDescending", "Sort descending",
            (_, _) => GridSortBehavior.SortBy(grid, column,
                System.ComponentModel.ListSortDirection.Descending),
            canSort);
        if (canSort)
            AddSeparator(menu);
        Add(menu, "DataGrid.Context.ExpandColumn", "Expand column",
            (_, _) => ExpandColumn(grid, column), current < 1600);
        var widerThanDefault = state.Expanded ||
            (state.DefaultWidth.IsAbsolute &&
             current > state.DefaultWidth.Value + 1);
        Add(menu, "DataGrid.Context.ShrinkColumnDefault",
            "Shrink column to default",
            (_, _) => ShrinkColumnToDefault(grid, column), widerThanDefault);

        var visible = grid.Columns
            .Where(c => c.Visibility == Visibility.Visible)
            .OrderBy(c => c.DisplayIndex)
            .ToList();
        var at = visible.IndexOf(column);
        if (at >= 0 && visible.Count > 1)
        {
            Add(menu, "DataGrid.Context.MoveColumnEarlier",
                "Move column earlier",
                (_, _) => MoveColumn(grid, column, -1), at > 0);
            Add(menu, "DataGrid.Context.MoveColumnLater",
                "Move column later",
                (_, _) => MoveColumn(grid, column, 1),
                at < visible.Count - 1);
            Add(menu, "DataGrid.Context.MoveColumnStart",
                "Move column to start",
                (_, _) => MoveColumnToEdge(grid, column, true), at > 0);
            Add(menu, "DataGrid.Context.MoveColumnEnd",
                "Move column to end",
                (_, _) => MoveColumnToEdge(grid, column, false),
                at < visible.Count - 1);
        }
        Add(menu, "DataGrid.Context.ReorderColumns", "Reorder columns",
            (_, _) => ReorderColumns(grid),
            grid.Columns.Count(GetColumnChoosable) > 1);
        AddSeparator(menu);
    }

    private static void ExpandColumn(DataGrid grid, DataGridColumn column)
    {
        var state = LayoutStateOf(column);
        if (!state.HasDefault)
        {
            state.DefaultWidth = column.Width;
            state.HasDefault = true;
        }
        var current = column.ActualWidth > 0
            ? column.ActualWidth
            : column.Width.IsAbsolute ? column.Width.Value : 100;
        var expanded = Math.Clamp(Math.Max(current * 1.5, current + 40),
            40, 1600);
        column.Width = new DataGridLength(expanded);
        state.Expanded = true;
        GridLayoutBehavior.MarkUserLayoutChanged(grid);
    }

    private static void ShrinkColumnToDefault(DataGrid grid, DataGridColumn column)
    {
        var state = LayoutStateOf(column);
        if (!state.HasDefault)
            return;
        column.Width = state.DefaultWidth;
        state.Expanded = false;
        GridLayoutBehavior.MarkUserLayoutChanged(grid);
    }

    /// <summary>Swap the column with its visible neighbour in
    /// reading order (DisplayIndex order, mirrored under RTL).</summary>
    private static void MoveColumn(DataGrid grid, DataGridColumn column,
        int delta)
    {
        var visible = grid.Columns
            .Where(c => c.Visibility == Visibility.Visible)
            .OrderBy(c => c.DisplayIndex)
            .ToList();
        var at = visible.IndexOf(column);
        var target = at + delta;
        if (at < 0 || target < 0 || target >= visible.Count)
            return;
        var neighbour = visible[target];
        (column.DisplayIndex, neighbour.DisplayIndex) =
            (neighbour.DisplayIndex, column.DisplayIndex);
        GridLayoutBehavior.MarkUserLayoutChanged(grid);
    }

    private static void MoveColumnToEdge(DataGrid grid,
        DataGridColumn column, bool start)
    {
        // Reassign every DisplayIndex so hidden columns keep their
        // relative places and the moved column lands at the edge.
        var ordered = grid.Columns.OrderBy(c => c.DisplayIndex).ToList();
        ordered.Remove(column);
        if (start)
            ordered.Insert(0, column);
        else
            ordered.Add(column);
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].DisplayIndex = i;
        GridLayoutBehavior.MarkUserLayoutChanged(grid);
    }

    /// <summary>Reorder + show/hide all choosable columns in the
    /// shared chooser dialog; mandatory columns stay visible and
    /// locked, permission-gated columns never appear, and hidden
    /// columns keep their relative slots.</summary>
    private static void ReorderColumns(DataGrid grid)
    {
        var choosable = grid.Columns
            .Select((column, index) => (column, index))
            .Where(x => GetColumnChoosable(x.column))
            .OrderBy(x => x.column.DisplayIndex)
            .ToList();
        if (choosable.Count <= 1)
            return;
        var items = choosable.Select(x =>
        {
            var header = GetHeaderText(x.column);
            if (string.IsNullOrWhiteSpace(header))
                header = ColumnBindingPath(x.column) ??
                    $"{Loc.Get("DataGrid.Context.Column", "Column")} {(x.index + 1).ToString(CultureInfo.InvariantCulture)}";
            return new ShouTech.App.Views.ColChsWin.Item
            {
                Key = x.index.ToString(CultureInfo.InvariantCulture),
                Header = header,
                Visible = x.column.Visibility == Visibility.Visible,
                Locked = GetColumnMandatory(x.column)
            };
        }).ToList();
        var win = new ShouTech.App.Views.ColChsWin(items)
        {
            Owner = Window.GetWindow(grid)
        };
        if (win.ShowDialog() != true)
            return;
        var chosen = win.Result
            .Select(item => grid.Columns[int.Parse(item.Key,
                CultureInfo.InvariantCulture)])
            .ToList();
        foreach (var item in win.Result)
        {
            var column = grid.Columns[int.Parse(item.Key,
                CultureInfo.InvariantCulture)];
            column.Visibility = item.Visible ||
                                GetColumnMandatory(column)
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
        // Choosable columns take the dialog order in the slots they
        // already occupy; gated columns keep their places.
        var ordered = grid.Columns.OrderBy(c => c.DisplayIndex).ToList();
        var next = 0;
        for (var i = 0; i < ordered.Count; i++)
            if (GetColumnChoosable(ordered[i]))
                ordered[i] = chosen[next++];
        for (var i = 0; i < ordered.Count; i++)
            ordered[i].DisplayIndex = i;
        GridLayoutBehavior.MarkUserLayoutChanged(grid);
    }

    /// <summary>Header checkbox list: every choosable column by
    /// name, checked = shown. Toggling only adds/removes the column
    /// (Table Properties rule); visibility persists per
    /// company/user/window/table through GridLayoutBehavior, which
    /// BaseWin attaches to every table. Mandatory columns stay
    /// checked and locked, permission-gated columns never appear,
    /// and the last visible column cannot be hidden.</summary>
    private static void AddColumnItems(ItemCollection items, DataGrid grid)
    {
        var columns = grid.Columns
            .Select((column, index) => (column, index))
            .Where(x => GetColumnChoosable(x.column))
            .OrderBy(x => x.column.DisplayIndex)
            .ToList();
        foreach (var (column, index) in columns)
        {
            var header = GetHeaderText(column);
            if (string.IsNullOrWhiteSpace(header))
            {
                var path = ColumnBindingPath(column);
                header = string.IsNullOrWhiteSpace(path)
                    ? $"{Loc.Get("DataGrid.Context.Column", "Column")} {(index + 1).ToString(CultureInfo.InvariantCulture)}"
                    : path;
            }
            var mandatory = GetColumnMandatory(column);
            var item = new MenuItem
            {
                Header = header,
                IsCheckable = true,
                IsChecked = column.Visibility == Visibility.Visible,
                IsEnabled = !mandatory,
                StaysOpenOnClick = true
            };
            System.Windows.Automation.AutomationProperties.SetName(item, header);
            var captured = column;
            item.Click += (_, _) =>
            {
                // IsChecked already flipped; hiding the last visible
                // column is refused and the check restored.
                if (!item.IsChecked &&
                    grid.Columns.Count(c => c.Visibility == Visibility.Visible) <= 1)
                {
                    item.IsChecked = true;
                    return;
                }
                captured.Visibility = item.IsChecked
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                GridLayoutBehavior.MarkUserLayoutChanged(grid);
            };
            items.Add(item);
        }
        if (columns.Any(x => !GetColumnMandatory(x.column) &&
                             x.column.Visibility != Visibility.Visible))
        {
            items.Add(new Separator());
            var showAll = new MenuItem
            {
                Header = Loc.Get("DataGrid.Context.ShowAllColumns", "Show all columns"),
                StaysOpenOnClick = true
            };
            showAll.Click += (_, _) =>
            {
                foreach (var (column, _) in columns)
                    column.Visibility = Visibility.Visible;
                GridLayoutBehavior.MarkUserLayoutChanged(grid);
                foreach (var entry in items.OfType<MenuItem>())
                    entry.IsChecked = true;
            };
            items.Add(showAll);
        }
    }

    private static void AddSeparator(ContextMenu menu)
    {
        if (menu.Items.Count > 0 && menu.Items[^1] is not Separator)
            menu.Items.Add(new Separator());
    }

    private static void TrimSeparators(ContextMenu menu)
    {
        while (menu.Items.Count > 0 && menu.Items[^1] is Separator)
            menu.Items.RemoveAt(menu.Items.Count - 1);
        while (menu.Items.Count > 0 && menu.Items[0] is Separator)
            menu.Items.RemoveAt(0);
    }

    private static void Add(ContextMenu menu, string key, string fallback, RoutedEventHandler action, bool enabled)
    {
        // No dead entries: an action that cannot run now does not
        // appear, instead of sitting greyed in the menu.
        if (!enabled)
            return;
        var item = new MenuItem
        {
            Header = Loc.Get(key, fallback)
        };
        item.Click += action;
        menu.Items.Add(item);
    }

    private static bool CanModifyItems(object? source)
    {
        if (source is IList list) return !list.IsReadOnly && !list.IsFixedSize;
        return source is IEditableCollectionView editable && !editable.IsEditingItem;
    }

    private static bool CanInsertItem(object? source)
    {
        if (source is IList list)
        {
            if (list.IsReadOnly || list.IsFixedSize) return false;
            var itemType = GetItemType(source);
            return itemType != null && itemType.GetConstructor(Type.EmptyTypes) != null;
        }

        return source is IEditableCollectionView editable && editable.CanAddNew;
    }

    private static Type? GetItemType(object? source)
    {
        if (source == null) return null;
        var type = source.GetType();
        if (type.IsGenericType) return type.GetGenericArguments().FirstOrDefault();
        return type.GetInterfaces()
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IList<>))
            ?.GetGenericArguments()[0];
    }

    private static void InsertRow(DataGrid grid) => InsertRowAt(grid, 1);

    /// <summary>Insert a blank row above (offset 0) or below
    /// (offset 1) the selected row; the window's trailing-blank and
    /// save paths treat it exactly like a typed new line.</summary>
    private static void InsertRowAt(DataGrid grid, int offset)
    {
        if (!CanInsertItem(grid.ItemsSource)) return;

        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);

        var source = grid.ItemsSource;
        if (source is IList list)
        {
            var type = GetItemType(source);
            if (type == null) return;

            object? item;
            try
            {
                // The window's own blank-line factory (invoice tax/
                // warehouse defaults, voucher defaults) wins over a
                // bare Activator row, so an inserted line is exactly
                // the line typing would have produced.
                item = TrailingBlankStates.TryGetValue(grid, out var blank)
                    ? blank.CreateItem()
                    : Activator.CreateInstance(type);
            }
            catch (Exception exL854) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL854, "DataGridTableBehavior.InsertRow"); return; }
            if (item == null) return;

            var index = grid.SelectedIndex >= 0 ? grid.SelectedIndex + offset : list.Count;
            index = Math.Clamp(index, 0, list.Count);
            list.Insert(index, item);
            SelectItem(grid, item);
            grid.ScrollIntoView(item);
            return;
        }

        if (source is IEditableCollectionView editable && editable.CanAddNew)
        {
            var item = editable.AddNew();
            editable.CommitNew();
            SelectItem(grid, item);
            grid.ScrollIntoView(item);
        }
    }


    /// <summary>Duplicate the selected row as a NEW line: writable
    /// scalar values copy, row identity (Id / LineNo) never does, so
    /// a duplicated voucher/card/order line cannot claim the source
    /// row's persisted identity. InvoiceWin keeps its own duplicate
    /// (linked-return line identity) through its registered menu.</summary>
    private static void DuplicateRow(DataGrid grid)
    {
        if (grid.IsReadOnly || grid.SelectedItem == null ||
            grid.ItemsSource is not IList list || list.IsReadOnly || list.IsFixedSize)
            return;
        var source = grid.SelectedItem;
        var type = source.GetType();
        if (type.GetConstructor(Type.EmptyTypes) == null)
            return;
        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        object copy;
        try
        {
            copy = Activator.CreateInstance(type)!;
            foreach (var property in type.GetProperties(
                         BindingFlags.Instance | BindingFlags.Public))
            {
                if (!property.CanRead || !property.CanWrite ||
                    property.GetIndexParameters().Length > 0 ||
                    property.Name is "Id" or "LineNo" or "RowId" or "Uid"
                        or "MarkColor" ||
                    typeof(IEnumerable).IsAssignableFrom(property.PropertyType) &&
                    property.PropertyType != typeof(string))
                    continue;
                property.SetValue(copy, property.GetValue(source));
            }
        }
        catch (Exception exDup)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exDup,
                "DataGridTableBehavior.DuplicateRow");
            return;
        }
        var index = list.IndexOf(source);
        list.Insert(index + 1, copy);
        SelectItem(grid, copy, grid.CurrentCell.Column);
        grid.ScrollIntoView(copy);
    }

    private static void MoveRow(DataGrid grid, int delta)
    {
        if (grid.IsReadOnly || grid.SelectedItem == null ||
            grid.ItemsSource is not IList list || list.IsReadOnly || list.IsFixedSize)
            return;
        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        var item = grid.SelectedItem;
        var index = list.IndexOf(item);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= list.Count)
            return;
        list.RemoveAt(index);
        list.Insert(target, item);
        SelectItem(grid, item, grid.CurrentCell.Column);
        grid.ScrollIntoView(item);
    }

    /// <summary>Clear the editable visible cells of the selected
    /// row; hidden columns keep their data (not shown, not erased)
    /// and read-only totals recompute through the row's own
    /// notifications, exactly as clearing by typing would.</summary>
    private static void ClearRow(DataGrid grid)
    {
        if (grid.IsReadOnly || grid.SelectedItem == null)
            return;
        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        foreach (var column in VisibleColumns(grid))
        {
            if (column.IsReadOnly)
                continue;
            var target = ResolveTarget(column, grid.SelectedItem);
            if (target == null)
                continue;
            TryConvertValue(string.Empty, target.ValueType, out var value);
            target.Set(value);
        }
    }

    private static void ClearCell(DataGrid grid)
    {
        if (grid.IsReadOnly || grid.CurrentCell.Item == null ||
            grid.CurrentCell.Column is not { IsReadOnly: false } column)
            return;
        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        var target = ResolveTarget(column, grid.CurrentCell.Item);
        if (target == null)
            return;
        TryConvertValue(string.Empty, target.ValueType, out var value);
        target.Set(value);
    }

    private static (DataGridColumn Debit, DataGridColumn Credit)? DebitCreditColumns(DataGrid grid)
    {
        DataGridColumn? debit = null;
        DataGridColumn? credit = null;
        foreach (var column in grid.Columns)
        {
            if (column.IsReadOnly)
                continue;
            var path = ColumnBindingPath(column) ?? string.Empty;
            if (path.Contains("Debit", StringComparison.OrdinalIgnoreCase))
                debit ??= column;
            else if (path.Contains("Credit", StringComparison.OrdinalIgnoreCase))
                credit ??= column;
        }
        return debit != null && credit != null ? (debit, credit) : null;
    }

    /// <summary>Voucher line turned around: debit becomes credit and
    /// credit becomes debit, through the bound properties so totals
    /// and the balance badge follow.</summary>
    private static void SwapDebitCredit(DataGrid grid)
    {
        if (grid.IsReadOnly || grid.SelectedItem == null ||
            DebitCreditColumns(grid) is not { } pair)
            return;
        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);
        var debitTarget = ResolveTarget(pair.Debit, grid.SelectedItem);
        var creditTarget = ResolveTarget(pair.Credit, grid.SelectedItem);
        if (debitTarget == null || creditTarget == null)
            return;
        var debitValue = debitTarget.Get();
        var creditValue = creditTarget.Get();
        // Text-bound amounts swap as text; numeric as numbers. A
        // failed conversion leaves the line untouched.
        if (!TryConvertValue(
                Convert.ToString(creditValue, CultureInfo.InvariantCulture) ?? string.Empty,
                debitTarget.ValueType, out var newDebit) ||
            !TryConvertValue(
                Convert.ToString(debitValue, CultureInfo.InvariantCulture) ?? string.Empty,
                creditTarget.ValueType, out var newCredit))
            return;
        debitTarget.Set(newDebit);
        creditTarget.Set(newCredit);
    }

    private static void DeleteSelectedRows(DataGrid grid)
    {
        if (grid.IsReadOnly || grid.SelectedItems.Count == 0) return;

        grid.CommitEdit(DataGridEditingUnit.Cell, true);
        grid.CommitEdit(DataGridEditingUnit.Row, true);

        var selected = grid.SelectedItems.Cast<object>().ToList();
        if (grid.ItemsSource is IList list && !list.IsReadOnly && !list.IsFixedSize)
        {
            foreach (var item in selected)
                if (list.Contains(item)) list.Remove(item);
            return;
        }

        if (grid.ItemsSource is IEditableCollectionView editable)
        {
            foreach (var item in selected)
            {
                try { editable.Remove(item); }
                catch (Exception exL894)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL894, "DataGridTableBehavior.DeleteSelectedRows");
                }
            }
        }
    }

    private static void CopySelectedRows(DataGrid grid)
    {
        var rows = grid.SelectedItems.Cast<object>().ToList();
        if (rows.Count == 0) return;

        var columns = grid.Columns
            .OrderBy(c => c.DisplayIndex)
            .Where(c => c.Visibility == Visibility.Visible)
            .ToList();

        var lines = rows.Select(row => string.Join("\t", columns.Select(c => GetCellText(c, row))));
        Clipboard.SetText(string.Join(Environment.NewLine, lines));
    }

    private static void CopyCurrentCell(DataGrid grid)
    {
        if (grid.CurrentCell.Item == null) return;
        var column = grid.CurrentCell.Column;
        if (column == null) return;
        Clipboard.SetText(GetCellText(column, grid.CurrentCell.Item));
    }

    private static void FitColumns(DataGrid grid)
    {
        foreach (var column in grid.Columns.Where(c => c.Visibility == Visibility.Visible))
            column.Width = new DataGridLength(1, DataGridLengthUnitType.SizeToCells);
        GridLayoutBehavior.MarkUserLayoutChanged(grid);
    }

    private static string GetCellText(DataGridColumn column, object row)
    {
        var value = ReadColumnValue(column, row);
        return value switch
        {
            null => string.Empty,
            IFormattable formattable => formattable.ToString(null, System.Globalization.CultureInfo.CurrentCulture) ?? string.Empty,
            _ => value.ToString() ?? string.Empty
        };
    }

    /// <summary>Excel-style selection total: sums the numeric cells of
    /// the selected rectangle and copies the total. Returns false when
    /// the selection holds no numeric cell.</summary>
    private static bool CopySelectionTotal(DataGrid grid)
    {
        var columns = VisibleColumns(grid);
        if (columns.Count == 0 || grid.Items.Count == 0)
            return false;
        var range = SelectionRangeOf(grid, columns);
        decimal total = 0;
        var any = false;
        foreach (var cell in GridCellNavigator.SelectionCells(range))
        {
            var value = ReadColumnValue(columns[cell.Column], grid.Items[cell.Row]);
            if (value is null or bool)
                continue;
            if (decimal.TryParse(
                    Convert.ToString(value, CultureInfo.InvariantCulture),
                    NumberStyles.Any, CultureInfo.InvariantCulture, out var number))
            {
                total += number;
                any = true;
            }
        }
        if (!any)
            return false;
        try
        {
            Clipboard.SetText(total.ToString("0.####", CultureInfo.InvariantCulture));
            return true;
        }
        catch (Exception exTotal)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exTotal,
                "DataGridTableBehavior.CopySelectionTotal");
            return false;
        }
    }

    private static T? FindParent<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T result) return result;
            child = WpfTree.ParentOf(child);
        }
        return null;
    }
}
