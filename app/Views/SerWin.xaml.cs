using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

// ====================================================================
//  Column definition
// ====================================================================
/// <summary>Column definition for the search dialog.</summary>
public sealed class SerWinColumn
{
    public string Key    { get; init; } = "";
    public string Header { get; init; } = "";
    public double Width  { get; init; } = 100;
    public bool Fill     { get; init; }
    public HorizontalAlignment Align { get; init; } = HorizontalAlignment.Left;
}

// ====================================================================
//  Row item
// ====================================================================
/// <summary>One row shown in the search dialog.</summary>
public sealed class SerWinItem
{
    public object? Payload { get; init; }
    public long Id { get; init; }
    public string SearchText { get; init; } = "";
    public Dictionary<string, object?> Values { get; init; } = new();
}

// ====================================================================
//  SerWin — Enterprise search dialog
// ====================================================================
/// <summary>
/// Reusable search dialog for the entire application.
///
/// Behaviour:
///   • Searches only within the current company's database
///     (callers pass in items already scoped to that company).
///   • Follows the application language (ar/en/fr/tr) with RTL support.
///   • Persists its size in the preference database (system DB; legacy serwin.json migrated once).
///   • Reacts to live language changes (via AppServiceHost.Localization).
/// </summary>
public partial class SerWin : BaseWin
{
    protected override string? ScheduleTintName => "Onyx";
    // ---------- Collections ----------
    private readonly ObservableCollection<SerWinItem> _all  = new();
    private readonly ObservableCollection<SerWinItem> _view = new();

    // ---------- Preferences ----------
    private static UsrPref? _cachedPrefs;

    private static UsrPref GetPrefs()
    {
        if (_cachedPrefs != null) return _cachedPrefs;

        try { _cachedPrefs = UsrPref.Load(); }
        catch (Exception exL72) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL72, "SerWin.xaml.GetPrefs"); _cachedPrefs = new UsrPref(); }

        return _cachedPrefs;
    }

    // ---------- Log ----------
    private static string LogFile =>
        AppHost.Logging?.LogFilePath ??
        Path.Combine(
            LogServ.ResolveLogDirectory(),
            LogServ.OperationalLogFileName);

    private static void LogError(string context, Exception ex)
    {
        try
        {
            var dir = Path.GetDirectoryName(LogFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            File.AppendAllText(LogFile,
                $"[{AppClock.LocalNow:yyyy-MM-dd HH:mm:ss}] [SerWin] [{context}] " +
                $"{ex.GetType().Name}: {ex.Message}\r\n{ex.StackTrace}\r\n\r\n");
        }
        catch (Exception exL95)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL95, "SerWin.xaml.LogError");
        }
    }

    // ---------- Result ----------
    public SerWinItem? SelectedItem { get; private set; }
    public IReadOnlyList<SerWinItem> SelectedItems { get; private set; } = Array.Empty<SerWinItem>();
    private bool _allowMultiple;
    private bool _isModal;
    private bool _serialEditor;
    private bool _suppressSelectionTracking;
    private readonly HashSet<SerWinItem> _multiSelection = new();
    private int _currentIndex = -1;

    // ================================================================
    //  Constructor
    // ================================================================
    public SerWin()
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);

        DgResults.ItemsSource = _view;

        Loaded  += OnLoaded;
        Closing += OnClosing;
    }

    /// <summary>Standalone serial-number editor (Inventory &gt;
    /// Edit serial number): loads the company's stock serials,
    /// Enter/Edit renames the selected serial and persists it,
    /// Close closes. Before this the ribbon opened this picker
    /// with no items and no way to edit anything (2026-12-16).</summary>
    public static SerWin CreateSerialEditor()
    {
        var win = new SerWin { _serialEditor = true };
        win.Title = Loc.Get("Inventory.EditSerialNumber", "Edit serial number");
        return win;
    }

    private void LoadSerialEditor()
    {
        try
        {
            var serials = MatRepo.LoadSerials();
            var items = serials.Select(serial => new SerWinItem
            {
                Payload = serial,
                Id = serial.SerialId,
                SearchText = $"{serial.SerialNo} {serial.ItemCode} {serial.ItemName} {serial.Status} {serial.Warehouse}",
                Values = new Dictionary<string, object?>
                {
                    ["SerialNo"] = serial.SerialNo,
                    ["ItemCode"] = serial.ItemCode,
                    ["ItemName"] = serial.ItemName,
                    ["Status"] = serial.Status,
                    ["Warehouse"] = serial.Warehouse
                }
            }).ToList();
            var columns = new[]
            {
                new SerWinColumn { Key = "SerialNo", Header = Loc.Get("Reports.Col.SerialNo", "Serial No"), Width = 170 },
                new SerWinColumn { Key = "ItemCode", Header = Loc.Get("Reports.Col.ItemCode", "Item Code"), Width = 110 },
                new SerWinColumn { Key = "ItemName", Header = Loc.Get("Reports.Col.ItemName", "Item Name"), Fill = true },
                new SerWinColumn { Key = "Status", Header = Loc.Get("Reports.Col.Status", "Status"), Width = 100 },
                new SerWinColumn { Key = "Warehouse", Header = Loc.Get("Reports.Col.Warehouse", "Warehouse"), Width = 110 }
            };
            Configure(items, columns, TxtSearch.Text);
            InstallSerialLifecycleMenu();
            BtnOk.Content = Loc.Get("Buttons.Edit", "Edit");
            BtnCancel.Content = Loc.Get("Common.Close", "Close");
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    // ================================================================
    //  Lifecycle
    // ================================================================
    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            ApplyDirectionAndLanguage();
            
            RestoreWindowState();

            // React to language changes while the dialog is open.
            try
            {
                AppServiceHost.Localization.LanguageChanged += OnLanguageChanged;
                Closed += (_, _) =>
                {
                    try { AppServiceHost.Localization.LanguageChanged -= OnLanguageChanged; }
                    catch (Exception exL133)
                    {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL133, "SerWin.xaml.OnLoaded");
                    }
                };
            }
            catch (Exception exL136)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL136, "SerWin.xaml.OnLoaded");
            }

            if (_serialEditor)
                LoadSerialEditor();
            TxtSearch.Focus();
        }
        catch (Exception ex) { LogError(nameof(OnLoaded), ex); }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try { SaveWindowState(); }
        catch (Exception ex) { LogError(nameof(OnClosing), ex); }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        try { Dispatcher.Invoke(ApplyDirectionAndLanguage); }
        catch (Exception exL152) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL152, "SerWin.xaml.OnLanguageChanged"); try { ApplyDirectionAndLanguage(); } catch (Exception exL152b) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL152b, "SerWin.xaml.OnLanguageChanged"); } }
    }

    // ================================================================
    //  Language / direction
    // ================================================================
    private void ApplyDirectionAndLanguage()
    {
        try
        {
            // Central direction mechanism (also applied by BaseWin).
            LangDirSv.ApplyToWindow(this, App.CurrentLanguageCode);

            // The standalone serial editor's buttons are Edit/Close;
            // a language switch must not flip them back to the
            // picker's OK/Cancel.
            BtnOk.Content     = _serialEditor
                ? Loc.Get("Buttons.Edit", "Edit")
                : Loc.Get("SerWin.Ok",     "OK");
            BtnCancel.Content = _serialEditor
                ? Loc.Get("Common.Close", "Close")
                : Loc.Get("SerWin.Cancel", "Cancel");
        }
        catch (Exception ex) { LogError(nameof(ApplyDirectionAndLanguage), ex); }
    }

    // ================================================================
    //  Visual identity — uses cached, frozen brushes
    // ================================================================
    private static readonly Dictionary<string, SolidColorBrush> _brushes =
        new(StringComparer.OrdinalIgnoreCase);

    private static SolidColorBrush Brush(string hex)
    {
        if (_brushes.TryGetValue(hex, out var cached)) return cached;

        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)!);
        b.Freeze();
        _brushes[hex] = b;
        return b;
    }

    

    // ================================================================
    //  Preferences (size + position)
    // ================================================================
    private void RestoreWindowState()
    {
        try
        {
            var saved = SerWinPrefs.Load();

            if (saved.Width is >= 520 and <= 900) Width = saved.Width;
            else Width = 640;

            if (saved.Height is >= 340 and <= 700) Height = saved.Height;
            else Height = 430;

            if (double.IsFinite(saved.Left) &&
                double.IsFinite(saved.Top)  &&
                IsPositionOnScreen(saved.Left, saved.Top, Width, Height))
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = saved.Left;
                Top  = saved.Top;
            }
        }
        catch (Exception ex) { LogError(nameof(RestoreWindowState), ex); }
    }

    private void SaveWindowState()
    {
        try
        {
            var state = new SerWinPrefs();

            if (WindowState == WindowState.Normal)
            {
                state.Width  = Width;
                state.Height = Height;
                state.Left   = Left;
                state.Top    = Top;
            }
            else if (RestoreBounds.Width > 0)
            {
                state.Width  = RestoreBounds.Width;
                state.Height = RestoreBounds.Height;
                state.Left   = RestoreBounds.Left;
                state.Top    = RestoreBounds.Top;
            }
            else return;

            state.Save();
        }
        catch (Exception ex) { LogError(nameof(SaveWindowState), ex); }
    }

    private static bool IsPositionOnScreen(double left, double top, double w, double h)
    {
        if (!double.IsFinite(left) || !double.IsFinite(top) ||
            !double.IsFinite(w)    || !double.IsFinite(h))
            return false;

        var vl = SystemParameters.VirtualScreenLeft;
        var vt = SystemParameters.VirtualScreenTop;
        var vw = SystemParameters.VirtualScreenWidth;
        var vh = SystemParameters.VirtualScreenHeight;

        return left >= vl && top >= vt &&
               left + w <= vl + vw &&
               top + h  <= vt + vh;
    }

    // ================================================================
    //  Public API
    // ================================================================
    /// <summary>
    /// Shows the dialog and returns the selected item (or null).
    ///
    /// The items must already be scoped to the current company.
    /// Callers usually populate them from a Repo that filters by
    /// AppState.CurrentCompanyCode.
    /// </summary>
    public static SerWinItem? Pick(
        Window? owner,
        string title,
        IEnumerable<SerWinItem> items,
        IEnumerable<SerWinColumn> columns,
        string initialQuery = "")
    {
        var dlg = new SerWin();

        // This dialog has no taskbar button (SerWin.xaml), so it must
        // never be shown unowned — an unowned no-taskbar dialog that
        // loses the foreground is unrecoverable. Every current caller
        // passes its window; if a future one passes null, fall back to
        // the active window, then the application main window.
        var effectiveOwner = owner
            ?? System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
            ?? System.Windows.Application.Current?.MainWindow;

        if (effectiveOwner != null && effectiveOwner != dlg)
        {
            dlg.Owner = effectiveOwner;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dlg.Title = title ?? "Search";
        dlg.Configure(items, columns, initialQuery);
        dlg._isModal = true;

        var ok = dlg.ShowDialog();

        return ok == true ? dlg.SelectedItem : null;
    }

    internal static MatRepo.MatRec? PickItem(Window? owner, string initialQuery = "")
    {
        var picked = PickItems(owner, initialQuery);
        return picked.Count > 0 ? picked[0] : null;
    }

    internal static IReadOnlyList<MatRepo.MatRec> PickItems(Window? owner, string initialQuery = "")
    {
        var records = MatRepo.LoadAll();
        // Balance + price beside the item (owner POS video,
        // 2026-12-17): live available stock across warehouses and
        // the retail price; service items show no balance.
        Dictionary<long, decimal> balances;
        try { balances = MatRepo.StockBalanceMap(); }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "SerWin.PickItems.StockBalanceMap");
            balances = new Dictionary<long, decimal>();
        }
        var items = records.Select(item => new SerWinItem
        {
            Payload = item,
            Id = item.Id,
            SearchText = BuildItemSearchText(item),
            Values = new Dictionary<string, object?>
            {
                ["ID"] = item.Id,
                ["Code"] = item.Code,
                ["Name"] = item.Name,
                ["Barcode"] = !string.IsNullOrWhiteSpace(item.Gtin)
                    ? item.Gtin
                    : MatRepo.FirstUnitBarcode(item),
                ["Group"] = item.GroupCode,
                ["Balance"] = item.IsService ? null
                    : balances.TryGetValue(item.Id, out var balance) ? balance : item.QtyOnHand,
                ["Price"] = item.PriceList,
                ["Status"] = item.Status
            }
        }).ToList();

        var columns = new[]
        {
            new SerWinColumn
            {
                Key = "ID",
                Header = Loc.Get("Common.ID", "ID"),
                Width = 64
            },
            new SerWinColumn
            {
                Key = "Code",
                Header = Loc.Get("Reports.Col.ItemCode", "Item Code"),
                Width = 120
            },
            new SerWinColumn
            {
                Key = "Name",
                Header = Loc.Get("Reports.Col.ItemName", "Item Name"),
                Fill = true
            },
            new SerWinColumn
            {
                Key = "Barcode",
                Header = Loc.Get("Inventory.Barcode", "Barcode"),
                Width = 140
            },
            new SerWinColumn
            {
                Key = "Group",
                Header = Loc.Get("Inventory.Group", "Group"),
                Width = 100
            },
            new SerWinColumn
            {
                Key = "Balance",
                Header = Loc.Get("POS.Balance", "Balance"),
                Width = 100,
                Align = HorizontalAlignment.Right
            },
            new SerWinColumn
            {
                Key = "Price",
                Header = Loc.Get("POS.Price", "PRICE"),
                Width = 100,
                Align = HorizontalAlignment.Right
            },
            new SerWinColumn
            {
                Key = "Status",
                Header = Loc.Get("MatCard.StatusLabel", "Status"),
                Width = 90
            }
        };

        return PickMany(
            owner,
            Loc.Get("Inventory.SearchItem", "Search Item"),
            items,
            columns,
            initialQuery)
            .Select(item => item.Payload)
            .OfType<MatRepo.MatRec>()
            .ToList();
    }

    private static string BuildItemSearchText(MatRepo.MatRec item)
    {
        var values = new List<string>();
        var visited = new HashSet<object>(ReferenceEqualityComparer.Instance);

        void AddValue(object? value, int depth)
        {
            if (value is null || depth > 4)
                return;
            if (value is string text)
            {
                if (!string.IsNullOrWhiteSpace(text))
                    values.Add(text);
                return;
            }
            if (value.GetType().IsPrimitive || value is decimal || value is DateTime || value is Guid)
            {
                values.Add(Convert.ToString(value, CultureInfo.InvariantCulture) ?? "");
                return;
            }
            if (!visited.Add(value))
                return;
            if (value is System.Collections.IEnumerable sequence)
            {
                foreach (var item in sequence)
                    AddValue(item, depth + 1);
                return;
            }
            if (depth >= 4)
                return;
            foreach (var property in value.GetType().GetProperties(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public))
            {
                if (!property.CanRead || property.GetIndexParameters().Length != 0)
                    continue;
                try
                {
                    AddValue(property.GetValue(value), depth + 1);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "SerWin.BuildItemSearchText");
                }
            }
        }

        AddValue(item, 0);
        return string.Join(" ", values.Where(value => !string.IsNullOrWhiteSpace(value)));
    }

    /// <summary>
    /// Shows the reusable search dialog and returns every selected row.
    /// The dialog remains scoped to the items supplied by the caller.
    /// </summary>
    public static IReadOnlyList<SerWinItem> PickMany(
        Window? owner,
        string title,
        IEnumerable<SerWinItem> items,
        IEnumerable<SerWinColumn> columns,
        string initialQuery = "")
    {
        var dlg = new SerWin();
        var effectiveOwner = owner
            ?? System.Windows.Application.Current?.Windows.OfType<Window>().FirstOrDefault(w => w.IsActive)
            ?? System.Windows.Application.Current?.MainWindow;

        if (effectiveOwner != null && effectiveOwner != dlg)
        {
            dlg.Owner = effectiveOwner;
            dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        dlg._allowMultiple = true;
        dlg.DgResults.SelectionMode = DataGridSelectionMode.Extended;
        dlg.TxtSearch.ToolTip = Loc.Get(
            "SerWin.MultiSelectHint",
            "Click each row to select or clear it. Use OK to add all selected items.");
        dlg.Title = title ?? "Search";
        dlg.Configure(items, columns, initialQuery);
        dlg._isModal = true;
        return dlg.ShowDialog() == true ? dlg.SelectedItems : Array.Empty<SerWinItem>();
    }

    public void Configure(
        IEnumerable<SerWinItem> items,
        IEnumerable<SerWinColumn> columns,
        string initialQuery = "")
    {
        try
        {
            _all.Clear();
            if (items != null)
            {
                foreach (var it in items)
                    _all.Add(it);
            }

            BuildColumns(columns ?? Enumerable.Empty<SerWinColumn>());

            // Keep the caller's fragment so the picker opens on matching rows.
            TxtSearch.Text = initialQuery ?? string.Empty;
            ApplyFilter();
        }
        catch (Exception ex) { LogError(nameof(Configure), ex); }
    }

    // ================================================================
    //  Columns
    // ================================================================
    private void BuildColumns(IEnumerable<SerWinColumn> columns)
    {
        DgResults.Columns.Clear();

        foreach (var col in columns)
        {
            var dgCol = new DataGridTextColumn
            {
                Header = col.Header ?? "",
                Binding = new Binding($"Values[{col.Key}]"),
                IsReadOnly = true,
                Width = col.Fill
                    ? new DataGridLength(1, DataGridLengthUnitType.Star)
                    : new DataGridLength(col.Width)
            };

            if (col.Align != HorizontalAlignment.Left)
            {
                // BasedOn the central cell style: a bare style would
                // lose the cell borders / uniform row highlight and
                // restore the framework focus border (Man 2026-12-25).
                var style = new Style(typeof(DataGridCell),
                    TryFindResource("VisuDataGridCellStyle") as Style);
                style.Setters.Add(new Setter(
                    DataGridCell.HorizontalContentAlignmentProperty, col.Align));
                dgCol.CellStyle = style;
            }

            DgResults.Columns.Add(dgCol);
        }
    }

    // ================================================================
    //  Filtering
    // ================================================================
    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        // Typing must never reach the dispatcher unhandled
        // (SYS-0002 in the serial editor, Man 2026-12-25).
        try { ApplyFilter(); }
        catch (Exception ex) { LogError(nameof(TxtSearch_TextChanged), ex); }
    }

    private void ApplyFilter()
    {
        var q = TxtSearch.Text?.Trim() ?? "";

        // Preserve the user's place across keystrokes: refiltering
        // used to clear the selection and jump back to the first row
        // (row color jumping while typing).
        var previousItem = _currentIndex >= 0 && _currentIndex < _view.Count
            ? _view[_currentIndex]
            : DgResults.SelectedItem as SerWinItem;
        _suppressSelectionTracking = true;
        try
        {
            ClearRowSelection();
            _view.Clear();

            // Do not pre-filter SearchText with literal Contains here.
            // LookupSearch normalizes Arabic variants and scores the combined
            // searchable fields; an early literal filter would discard valid
            // matches before that shared matcher gets a chance to evaluate them.
            var src = LookupSearch.Rank(
                _all,
                q,
                item => string.Join(
                    " ",
                    new[] { item.SearchText }.Concat(
                        item.Values.Values.Select(value =>
                            Convert.ToString(value, CultureInfo.InvariantCulture)))),
                item => item.Values.TryGetValue("Code", out var code)
                    ? Convert.ToString(code, CultureInfo.InvariantCulture)
                    : null,
                take: 500);

            foreach (var it in src)
                _view.Add(it);

            _currentIndex = previousItem is not null ? _view.IndexOf(previousItem) : -1;
            if (_currentIndex < 0 && _view.Count > 0)
                _currentIndex = 0;
            if (_allowMultiple)
            {
                foreach (var it in _view)
                {
                    if (_multiSelection.Contains(it))
                        SelectRowItem(it);
                }
            }
            else if (_currentIndex >= 0)
            {
                SelectRowItem(_view[_currentIndex]);
            }
            if (_currentIndex >= 0 && DgResults.Columns.Count > 0)
                DgResults.CurrentCell = new DataGridCellInfo(
                    _view[_currentIndex], DgResults.Columns[0]);
        }
        finally
        {
            _suppressSelectionTracking = false;
        }
    }

    // Row selection respecting SelectionUnit: under Cell, touching
    // SelectedItems/IsSelected throws SYS-0002 (analysis cascade
    // family); select the cell instead. Picker grids are FullRow
    // locally, but a central style must never be able to crash them.
    private void SelectRowItem(SerWinItem item)
    {
        if (DgResults.SelectionUnit == DataGridSelectionUnit.Cell)
        {
            if (DgResults.Columns.Count > 0)
            {
                var cell = new DataGridCellInfo(item, DgResults.Columns[0]);
                DgResults.CurrentCell = cell;
                DgResults.SelectedCells.Clear();
                DgResults.SelectedCells.Add(cell);
            }
            return;
        }
        if (!DgResults.SelectedItems.Contains(item))
            DgResults.SelectedItems.Add(item);
    }

    private void ClearRowSelection()
    {
        if (DgResults.SelectionUnit == DataGridSelectionUnit.Cell)
            DgResults.SelectedCells.Clear();
        else
            ClearRowSelection();
    }

    private void DgResults_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_allowMultiple || _suppressSelectionTracking)
            return;

        foreach (var item in e.RemovedItems.OfType<SerWinItem>())
            _multiSelection.Remove(item);
        foreach (var item in e.AddedItems.OfType<SerWinItem>())
            _multiSelection.Add(item);
    }

    private void DgResults_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!_allowMultiple)
            return;

        DependencyObject? current = e.OriginalSource as DependencyObject;
        while (current != null && current is not DataGridRow)
            current = WpfTree.ParentOf(current);

        if (current is not DataGridRow row || row.Item is not SerWinItem)
            return;

        _currentIndex = DgResults.Items.IndexOf(row.Item);
        if (DgResults.SelectionUnit != DataGridSelectionUnit.Cell)
            row.IsSelected = !row.IsSelected;
        DgResults.Focus();
        e.Handled = true;
    }

    // ================================================================
    //  Keyboard & mouse
    // ================================================================
    private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                e.Handled = true;
                MoveSelection(+1);
                break;

            case Key.Up:
                e.Handled = true;
                MoveSelection(-1);
                break;

            case Key.Enter:
                e.Handled = true;
                Accept();
                break;

            case Key.Escape:
                e.Handled = true;
                Cancel();
                break;

            case Key.F5:
                e.Handled = true;
                if (_view.Count > 0) SelectRowItem(_view[0]);
                break;
        }
    }

    private void DgResults_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            Accept();
        }
        else if (e.Key == Key.Space && _allowMultiple)
        {
            e.Handled = true;
            ToggleCurrent();
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Cancel();
        }
    }

    private void ToggleCurrent()
    {
        if (_currentIndex < 0 || _currentIndex >= _view.Count)
            return;
        var item = _view[_currentIndex];
        if (!_multiSelection.Remove(item))
            _multiSelection.Add(item);
        _suppressSelectionTracking = true;
        try
        {
            ClearRowSelection();
            foreach (var it in _view)
                if (_multiSelection.Contains(it))
                    SelectRowItem(it);
        }
        finally
        {
            _suppressSelectionTracking = false;
        }
    }

    private void DgResults_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        var source = e.OriginalSource as DependencyObject;

        while (source != null && source is not DataGridRow)
            source = WpfTree.ParentOf(source);

        if (source is not DataGridRow) return;

        if (!_allowMultiple)
            Accept();
    }

    private void MoveSelection(int delta)
    {
        if (_view.Count == 0) return;

        var idx = _currentIndex;
        if (idx < 0) idx = 0;
        else idx += delta;

        if (idx < 0) idx = _view.Count - 1;
        if (idx >= _view.Count) idx = 0;

        _currentIndex = idx;
        DgResults.ScrollIntoView(_view[idx]);
        if (DgResults.Columns.Count > 0)
            DgResults.CurrentCell = new DataGridCellInfo(_view[idx], DgResults.Columns[0]);

        if (!_allowMultiple)
        {
            ClearRowSelection();
            SelectRowItem(_view[idx]);
            return;
        }
        // Multi-pick: arrowing moves the current row only. Setting
        // SelectedIndex here used to add every row passed over to
        // the picked set (rows changing color while navigating).
        _suppressSelectionTracking = true;
        try
        {
            ClearRowSelection();
            foreach (var it in _view)
                if (_multiSelection.Contains(it))
                    SelectRowItem(it);
        }
        finally
        {
            _suppressSelectionTracking = false;
        }
    }

    // ================================================================
    //  Accept / Cancel
    // ================================================================
    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        try { Accept(); }
        catch (Exception ex) { ReportWindowError(ex); }
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        try { Cancel(); }
        catch (Exception ex) { ReportWindowError(ex); }
    }

    private void Accept()
    {
        if (_serialEditor)
        {
            EditSelectedSerial();
            return;
        }
        if (_allowMultiple)
        {
            var selected = _multiSelection.ToList();
            // Enter with nothing toggled yet picks the current
            // (highlighted) item instead of doing nothing.
            if (selected.Count == 0 &&
                _currentIndex >= 0 && _currentIndex < _view.Count)
                selected.Add(_view[_currentIndex]);
            if (selected.Count == 0) return;
            SelectedItems = selected;
            SelectedItem = selected[0];
        }
        else
        {
            if (DgResults.SelectedItem is not SerWinItem item) return;
            SelectedItem = item;
            SelectedItems = new[] { item };
        }

        // DialogResult may only be set on a modal window; the
        // standalone ribbon window is shown non-modally and
        // setting it threw, so Cancel/OK appeared dead.
        if (_isModal)
            DialogResult = true;
        Close();
    }

    private void Cancel()
    {
        SelectedItem = null;
        if (_isModal)
            DialogResult = false;
        Close();
    }

    private void EditSelectedSerial()
    {
      try
      {
        if (DgResults.SelectedItem is not SerWinItem item
            || item.Payload is not MatRepo.SerialRec serial)
            return;
        var input = new TextBox { Text = serial.SerialNo, MinWidth = 300 };
        input.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
        var ok = new Button
        {
            Content = Loc.Get("Common.Save", "Save"),
            MinWidth = VisuId.ButtonMinWidth,
            Margin = new Thickness(0, 0, 6, 0),
            IsDefault = true
        };
        ok.SetResourceReference(StyleProperty, "VisuAccentButtonStyle");
        var cancel = new Button
        {
            Content = Loc.Get("Common.Cancel", "Cancel"),
            MinWidth = VisuId.ButtonMinWidth,
            IsCancel = true
        };
        cancel.SetResourceReference(StyleProperty, "VisuButtonStyle");
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        FlowAlign.End(buttons);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var root = new StackPanel { Margin = new Thickness(12) };
        root.Children.Add(new TextBlock
        {
            Text = $"{serial.ItemCode} - {serial.ItemName}",
            Margin = new Thickness(0, 0, 0, 8)
        });
        root.Children.Add(input);
        root.Children.Add(buttons);
        var dialog = new Window
        {
            Owner = this,
            Title = Loc.Get("Inventory.EditSerialNumber", "Edit serial number"),
            Content = root,
            Width = 380,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = FlowDirection
        };
        VisuId.ApplyWindow(dialog);
        ok.Click += (_, _) => { dialog.DialogResult = true; };
        input.Focus();
        input.SelectAll();
        if (dialog.ShowDialog() != true)
            return;
        try
        {
            if (!MatRepo.RenameSerial(serial.SerialId, input.Text))
            {
                DlgSvc.Warning(this, Loc.Get("Inventory.SerialEditDuplicate", "That serial number is empty or already used for this item."), Title);
                return;
            }
            LoadSerialEditor();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
      }
      catch (Exception ex)
      {
        ReportWindowError(ex);
      }
    }
    /// <summary>Serial lifecycle actions (Reserve / Release /
    /// Quarantine / Scrap) on the editor grid. Availability follows
    /// the canonical state machine; the service re-validates inside
    /// its transaction, so a stale menu can never force a move.</summary>
    private void InstallSerialLifecycleMenu()
    {
        var menu = new ContextMenu();
        foreach (var (target, key, fallback) in new[]
        {
            ("Reserved", "Inventory.SerialReserve", "Reserve serial"),
            ("InStock", "Inventory.SerialRelease", "Release to stock"),
            ("Quarantine", "Inventory.SerialQuarantine", "Quarantine serial"),
            ("Scrapped", "Inventory.SerialScrap", "Scrap serial")
        })
        {
            var item = new MenuItem { Header = Loc.Get(key, fallback), Tag = target };
            item.Click += (_, _) => TransitionSelectedSerial(target);
            menu.Items.Add(item);
        }
        menu.Opened += (_, _) =>
        {
            var serial = (DgResults.SelectedItem as SerWinItem)?.Payload as MatRepo.SerialRec;
            foreach (var entry in menu.Items.OfType<MenuItem>())
                entry.IsEnabled = serial is not null
                    && ShouTech.Infrastructure.SerialStatuses.CanTransition(
                        serial.Status, (string)entry.Tag);
        };
        DgResults.ContextMenu = menu;
    }

    private void TransitionSelectedSerial(string targetStatus)
    {
        try
        {
            if (DgResults.SelectedItem is not SerWinItem item
                || item.Payload is not MatRepo.SerialRec serial)
                return;
            if (!AppHost.Permissions.Has(PermCat.Inventory.StockAdjust))
            {
                MessageBox.Show(this,
                    Loc.Get("Inventory.SerialTransitionDenied",
                        "You do not have permission to change serial status."),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            if (targetStatus == "Scrapped"
                && MessageBox.Show(this,
                    Loc.Get("Inventory.SerialScrapConfirm",
                        "Scrap this serial? A scrapped serial can never be issued or returned."),
                    Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;
            MatRepo.TransitionSerial(serial.SerialId, targetStatus);
            LoadSerialEditor();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    protected override void ApplyLocalizedText()
    {
        // Captions via existing localization path.
    }

}

// ====================================================================
//  SerWin preferences — Source-generated JSON (no reflection at runtime)
// ====================================================================
internal sealed class SerWinPrefs
{
    public double Width  { get; set; } = 760;
    public double Height { get; set; } = 540;
    public double Left   { get; set; }
    public double Top    { get; set; }

    // Legacy file locations, migrated once into the database.
    private static readonly string FilePath = AppPaths.SearchWindowPrefs;
    private static readonly string LegacyFilePath =
        Path.Combine(AppPaths.Root, "serwin.json");

    // ---------- Cached serializer options (fixes CA1869) ----------
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true
    };

    // ---------- Load ----------
    public static SerWinPrefs Load()
    {
        try
        {
            var json = PrefDb.GetGlobal("serwin")
                ?? PrefDb.MigrateLegacyFile(FilePath,
                    () => PrefDb.GetGlobal("serwin"),
                    content => PrefDb.SetGlobal("serwin", content))
                ?? PrefDb.MigrateLegacyFile(LegacyFilePath,
                    () => PrefDb.GetGlobal("serwin"),
                    content => PrefDb.SetGlobal("serwin", content));
            if (string.IsNullOrWhiteSpace(json))
                return new SerWinPrefs();
            return JsonSerializer.Deserialize<SerWinPrefs>(json) ?? new SerWinPrefs();
        }
        catch (Exception exL593)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL593, "SerWin.xaml.Load");
            return new SerWinPrefs();
        }
    }

    // ---------- Save ----------
    public void Save()
    {
        if (PrefReset.SavesSuppressed)
            return;
        try
        {
            PrefDb.SetGlobal("serwin", JsonSerializer.Serialize(this, Options));
        }
        catch (Exception exL614)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL614, "SerWin.xaml.Save");
        }
    }
}