using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

// ====================================================================
//  MatUnitRow - one row in the Units & Prices grid
// ====================================================================
public sealed class MatUnitRow : INotifyPropertyChanged
{
    private int _lineNo;
    private string _unitName = "";
    private decimal? _factor;
    private decimal? _priceSale, _pricePurchase, _priceWholesale, _priceRetail,
        _priceSpecial, _priceExport, _priceDistributor;
    private string _barcode = "";

    public event PropertyChangedEventHandler? PropertyChanged;

    public int LineNo
    {
        get => _lineNo;
        set { if (_lineNo == value) return; _lineNo = value; Notify(nameof(LineNo)); }
    }

    public string UnitName
    {
        get => _unitName;
        set { var v = value ?? ""; if (_unitName == v) return; _unitName = v; Notify(nameof(UnitName)); }
    }

    public decimal? Factor
    {
        get => _factor;
        set
        {
            var v = (value is null || value < 0) ? null : value;
            if (_factor == v) return;
            _factor = v;
            Notify(nameof(Factor));
        }
    }

    public decimal? PriceSale
    {
        get => _priceSale;
        set { if (_priceSale == value) return; _priceSale = value; Notify(nameof(PriceSale)); }
    }

    public decimal? PricePurchase
    {
        get => _pricePurchase;
        set { if (_pricePurchase == value) return; _pricePurchase = value; Notify(nameof(PricePurchase)); }
    }

    public decimal? PriceWholesale
    {
        get => _priceWholesale;
        set { if (_priceWholesale == value) return; _priceWholesale = value; Notify(nameof(PriceWholesale)); }
    }

    public decimal? PriceRetail
    {
        get => _priceRetail;
        set { if (_priceRetail == value) return; _priceRetail = value; Notify(nameof(PriceRetail)); }
    }

    public decimal? PriceSpecial
    {
        get => _priceSpecial;
        set { if (_priceSpecial == value) return; _priceSpecial = value; Notify(nameof(PriceSpecial)); }
    }

    public decimal? PriceExport
    {
        get => _priceExport;
        set { if (_priceExport == value) return; _priceExport = value; Notify(nameof(PriceExport)); }
    }

    public decimal? PriceDistributor
    {
        get => _priceDistributor;
        set { if (_priceDistributor == value) return; _priceDistributor = value; Notify(nameof(PriceDistributor)); }
    }

    public string Barcode
    {
        get => _barcode;
        set { var v = value ?? ""; if (_barcode == v) return; _barcode = v; Notify(nameof(Barcode)); }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasContent =>
        !string.IsNullOrWhiteSpace(UnitName)
        || Factor.HasValue
        || PriceSale.HasValue || PricePurchase.HasValue || PriceWholesale.HasValue
        || PriceRetail.HasValue || PriceSpecial.HasValue || PriceExport.HasValue
        || PriceDistributor.HasValue || !string.IsNullOrWhiteSpace(Barcode);

    private void Notify(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

// ====================================================================
//  MatComboOption - combo item with a stable key + localized display
// ====================================================================
public sealed class MatComboOption
{
    public MatComboOption(string key, string display)
    {
        Key = key ?? string.Empty;
        Display = display ?? string.Empty;
    }

    public string Key { get; }
    public string Display { get; }

    public override string ToString() => Display;
}

public sealed class MatCategoryOption
{
    public MatCategoryOption(string key, string display, string code = "", string name = "", string nameEn = "")
    {
        Key = key;
        Display = display;
        Code = code;
        Name = name;
        NameEn = nameEn;
    }

    public string Key { get; }
    public string Display { get; }
    public string Code { get; }
    public string Name { get; }
    public string NameEn { get; }

    public override string ToString() => Display;
}

// ====================================================================
//  MatCard - Material Card window
// ====================================================================
public partial class MatCard : BaseWin, IInfoContextProvider
{
    protected override string? ScheduleTintName => "Amber";

    // ---------- State ----------
    private readonly ObservableCollection<MatUnitRow> _units = new();
    private readonly ObservableCollection<MatAttrRow> _attrs = new();
    private List<MatRepo.MatRec> _cache = new();
    private List<MatCategoryOption> _categoryOptions = new();
    private List<MatComboOption> _itemsGroupOptions = new();
    private HashSet<string> _activeItemsGroupCodes = new(StringComparer.OrdinalIgnoreCase);
    private System.ComponentModel.ICollectionView? _itemsGroupView;
    private TextBox? _itemsGroupSearchTextBox;
    private string _itemsGroupSearchText = string.Empty;
    private string? _selectedItemsGroupCode;
    private List<string> _unitSuggestions = new();
    private int _index = -1;
    private bool _isNew;
    private bool _isEditing;
    private long _currentId;
    private MatRepo.MatRec? _loaded;
    private string? _editSnapshot;

    // Global Information Window provider (INFO_WINDOW_STUDY): the
    // card's loaded material.
    public InfoRef? CurrentInfoRef
        => _currentId != 0 ? new InfoRef(InfoKind.Material, Id: _currentId) : null;

    public InfoContext? CurrentInfoContext => null;

    private static readonly Regex NumericInputRegex =
        new(@"^[0-9]*\.?[0-9]*$", RegexOptions.Compiled);

    // ================================================================
    //  Static constructor: numeric input filter for cells
    // ================================================================
    static MatCard()
    {
        EventManager.RegisterClassHandler(
            typeof(DataGridCell),
            TextCompositionManager.PreviewTextInputEvent,
            new TextCompositionEventHandler(OnAnyDataGridCellPreviewTextInput),
            handledEventsToo: true);

        EventManager.RegisterClassHandler(
            typeof(TextBox),
            TextCompositionManager.PreviewTextInputEvent,
            new TextCompositionEventHandler(OnTextBoxPreviewTextInput),
            handledEventsToo: true);
    }

    private static void OnAnyDataGridCellPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        // Numeric-only cells are filtered by each TextBox handler registered below.
        // This cell-level hook exists so the class handler runs before the TextBox
        // handler and can veto input if necessary. Current implementation is a no-op.
    }

    private static void OnTextBoxPreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        if (sender is not TextBox tb) return;

        // Only filter when the TextBox is inside a DataGrid cell whose column
        // is a numeric column. TextBoxes outside grids (regular form fields)
        // accept any input.
        var cell = FindAncestor<DataGridCell>(tb);
        if (cell == null) return;

        var column = cell.Column as DataGridTextColumn;
        if (column == null) return;

        // Identify numeric columns by binding path.
        var path = (column.Binding as System.Windows.Data.Binding)?.Path?.Path;
        if (string.IsNullOrEmpty(path)) return;

        var numericPaths = new[]
        {
            "Factor", "PriceSale", "PricePurchase", "PriceWholesale",
            "PriceRetail", "PriceSpecial", "PriceExport", "PriceDistributor"
        };

        if (!numericPaths.Contains(path)) return;

        if (!NumericInputRegex.IsMatch(e.Text))
            e.Handled = true;
    }

    private static T? FindAncestor<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T t) return t;
            child = VisualTreeHelper.GetParent(child);
        }
        return null;
    }

    private static string ToWesternDigits(string value)
    {
        if (string.IsNullOrEmpty(value)) return value;
        var chars = value.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] >= '\u0660' && chars[i] <= '\u0669')
                chars[i] = (char)('0' + (chars[i] - '\u0660'));
            else if (chars[i] >= '\u06F0' && chars[i] <= '\u06F9')
                chars[i] = (char)('0' + (chars[i] - '\u06F0'));
        }
        return new string(chars);
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent == null) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) yield return t;
            foreach (var descendant in FindVisualChildren<T>(child))
                yield return descendant;
        }
    }

    // ================================================================
    //  Constructor
    // ================================================================
    public MatCard()
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);
        AttachSerialSearch(
            TxtItemNo,
            typed => Task.FromResult(FetchTypedMaterialNumber(typed)),
            CurrentSerialNumber);
        ApplyDirection();

        try
        {
            AppServiceHost.Localization.LanguageChanged += OnLanguageChanged;
            Closed += (_, _) =>
            {
                try { AppServiceHost.Localization.LanguageChanged -= OnLanguageChanged; }
                catch (Exception exL287)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL287, "MatCard.xaml.MatCard");
                }
                RestoreOwnerWindow();
            };
        }
        catch (Exception exL291)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL291, "MatCard.xaml.MatCard");
        }

        try
        {
            DgUnits.CanUserAddRows = false;
            DgAttributes.CanUserAddRows = true;
            // Unit grid already has a persisted LineNo data column; avoid
            // duplicating it with the shared row header. Attribute rows use
            // the standard row header and shared Excel-like interaction.
            GridEngine.ApplyStandard(DgUnits, showRowNumbers: false);
            GridEngine.ApplyStandard(DgAttributes);
            DgUnits.ItemsSource = _units;
            DgUnits.PreparingCellForEdit += DgUnits_PreparingCellForEdit;
            DgAttributes.ItemsSource = _attrs;
            _units.CollectionChanged += (_, _) => RenumberUnits();

            InitCombos();
            ReloadCache();

            // Data-entry windows open ready for a new record. Existing
            // records remain available through the navigator/directory;
            // merely opening this card must not consume its preview number.
            New_Click(this, new RoutedEventArgs());
            ShowSection(0);
            UpdateStatusBar();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.MatCard");
            MessageBox.Show(
                "Failed to load material data:\n" +
                ex.GetType().Name + ": " + ex.Message +
                (ex.InnerException != null ? "\n" + ex.InnerException.Message : ""),
                "Material Card",
                MessageBoxButton.OK,
                MessageBoxImage.Error);

            try
            {
                _cache = new();
                _index = -1;
                ClearForm();
                SetEditMode(false);
                ShowSection(0);
            }
            catch (Exception exL337)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL337, "MatCard.xaml.MatCard");
            }
        }
    }

    /// <summary>
    /// Opens the card at a specific material (used by MatDirWin's
    /// Open/double-click — previously the selection was discarded and the
    /// card always showed the first material in the cache).
    /// </summary>
    public void OpenMaterial(long materialId)
    {
        var idx = _cache.FindIndex(x => x.Id == materialId);
        if (idx < 0)
        {
            ReloadCache();
            idx = _cache.FindIndex(x => x.Id == materialId);
        }
        if (idx >= 0)
            NavigateToIndex(idx);
    }

    public void SetNewItemsGroup(string? groupCode)
    {
        if (!_isNew || !_isEditing || string.IsNullOrWhiteSpace(groupCode))
            return;

        SetSelectedItemsGroup(groupCode.Trim());
    }

    public void SetNewCategory(string? categoryCode)
    {
        if (!_isNew || !_isEditing || string.IsNullOrWhiteSpace(categoryCode))
            return;

        SetCategory(categoryCode.Trim());
        RefreshNewMaterialCodePreview();
    }

    private void RefreshNewMaterialCodePreview()
    {
        if (!_isNew || !_isEditing)
            return;

        try
        {
            if (!ShouTech.App.Configuration.UsrPref.Load().CardCodeIncrement)
                return;
            var categoryCode = GetComboKey(CmbCategory)?.Trim() ?? string.Empty;
            TxtCode.Text = ToWesternDigits(
                string.IsNullOrWhiteSpace(categoryCode)
                    ? MatRepo.PreviewCode()
                    : MatRepo.PreviewCodeForCategory(categoryCode));
            TxtCode.IsReadOnly = false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.RefreshNewMaterialCodePreview");
            TxtCode.Clear();
            MessageBox.Show(this,
                L("MatCard.ErrNumberGeneration", "A new material number could not be generated. Check the company database and numbering configuration, then try again."),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ================================================================
    //  Restore owner window when this dialog closes
    // ================================================================
    private void RestoreOwnerWindow()
    {
        try
        {
            var owner = Owner;
            if (owner == null) return;
            if (owner.WindowState == WindowState.Minimized)
                owner.WindowState = WindowState.Normal;
            owner.Activate();
        }
        catch (Exception exL354)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL354, "MatCard.xaml.RestoreOwnerWindow");
        }
    }

    // ================================================================
    //  Localization + direction
    // ================================================================
    private void ApplyDirection()
    {
        // Central service sets Window.FlowDirection and Western digit rendering.
        // Every DataTrigger in the styles that binds to Window.FlowDirection
        // fires automatically, so no manual per-control alignment is needed.
        LangDirSv.ApplyToWindow(this, App.CurrentLanguageCode);

        // Window title (already localized through LocProps, kept here for
        // title bar refresh on live language switch).
        Title = L("Inventory.MaterialCard", "Material Card");

        // Localization pass over the visual tree (loc:LocProps.Key / ToolTipKey).
        try { UiLoczr.ApplyToWindow(this); } catch (Exception exL372) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL372, "MatCard.xaml.ApplyDirection"); }

        // Keep identifiers centered while allowing their reading direction to follow the UI language.
        if (TxtCode != null)
        {
            TxtCode.TextAlignment = TextAlignment.Center;
        }

        RefreshLocalizedTexts();
        UpdateNavigationArrows();
        UpdateStatusBar();
    }

    private static bool IsRtl => LangDirSv.IsRtl(App.CurrentLanguageCode);

    private static string L(string key, string fallback) => Loc.Get(key, fallback);

    private void RefreshLocalizedTexts()
    {
        Title = L("Inventory.MaterialCard", "Material Card");

        if (DgUnits != null && DgUnits.Columns.Count >= 11)
        {
            DgUnits.Columns[0].Header  = "#";
            DgUnits.Columns[1].Header  = L("MatCard.Unit",        "Unit");
            DgUnits.Columns[2].Header  = L("MatCard.Factor",      "Factor");
            DgUnits.Columns[3].Header  = L("MatCard.Sale",        "Sale");
            DgUnits.Columns[4].Header  = L("MatCard.Purchase",    "Purchase");
            DgUnits.Columns[5].Header  = L("MatCard.Wholesale",   "Wholesale");
            DgUnits.Columns[6].Header  = L("MatCard.Retail",      "Retail");
            DgUnits.Columns[7].Header  = L("MatCard.Special",     "Special");
            DgUnits.Columns[8].Header  = L("MatCard.Export",      "Export");
            DgUnits.Columns[9].Header  = L("MatCard.Distributor", "Distributor");
            DgUnits.Columns[10].Header = L("MatCard.Barcode",     "Barcode");
        }

        if (DgAttributes != null && DgAttributes.Columns.Count >= 3)
        {
            DgAttributes.Columns[0].Header = L("MatCard.AttrGroup", "Group");
            DgAttributes.Columns[1].Header = L("MatCard.AttrKey",   "Key");
            DgAttributes.Columns[2].Header = L("MatCard.AttrValue", "Value");
        }

        RefreshComboDisplays();
        InitItemsGroups(_selectedItemsGroupCode);
        InitCategories(GetComboKey(CmbCategory));
    }

    private void UpdateNavigationArrows()
    {
        // Glyphs are owned exclusively by RecordNavButtonStyle.
        // Keep this method responsible only for navigation availability.

        // A new card sits one position past the last saved record.
        // Its arrows must still reach the saved records: first,
        // previous, previous-ten and last are available, while next
        // has nowhere further to go. The constructor calculates the
        // arrow state before the cache loads, so New_Click refreshes
        // it after ReloadCache; otherwise every arrow stays disabled.
        var hasRecords = _cache.Count > 0;
        var canPrevious = hasRecords && _index > 0;
        var canNext = hasRecords && _index < _cache.Count - 1;
        BtnNavFirst.IsEnabled = hasRecords && (_isNew || _index > 0);
        BtnNavPrevTen.IsEnabled = canPrevious;
        BtnNavPrev.IsEnabled = canPrevious;
        BtnNavNext.IsEnabled = canNext;
        BtnNavNextTen.IsEnabled = canNext;
        BtnNavLast.IsEnabled = hasRecords && (_isNew || _index < _cache.Count - 1);
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        try { Dispatcher.Invoke(ApplyDirection); }
        catch (Exception exL432) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL432, "MatCard.xaml.OnLanguageChanged"); ApplyDirection(); }
    }

    // ================================================================
    //  Combos
    // ================================================================
    private void InitCombos()
    {
        CmbItemType.ItemsSource = new[]
        {
            new MatComboOption("Stock",    L("MatCard.ItemType.Stock",    "Stock")),
            new MatComboOption("Service",  L("MatCard.ItemType.Service",  "Service")),
            new MatComboOption("NonStock", L("MatCard.ItemType.NonStock", "Non-stock")),
            new MatComboOption("Kit",      L("MatCard.ItemType.Kit",      "Kit"))
        };

        CmbStatus.ItemsSource = new[]
        {
            new MatComboOption("Active",   L("MatCard.Status.Active",   "Active")),
            new MatComboOption("Inactive", L("MatCard.Status.Inactive", "Inactive"))
        };

        CmbCostMethod.ItemsSource = new[]
        {
            new MatComboOption("WeightedAvg",  L("MatCard.CostMethod.WeightedAvg",  "Weighted Average")),
            new MatComboOption("FIFO",         L("MatCard.CostMethod.FIFO",         "FIFO")),
            new MatComboOption("LIFO",         L("MatCard.CostMethod.LIFO",         "LIFO")),
            new MatComboOption("Standard",     L("MatCard.CostMethod.Standard",     "Standard")),
            new MatComboOption("LastPurchase", L("MatCard.CostMethod.LastPurchase", "Last Purchase"))
        };

        CmbAbcClass.ItemsSource = new[]
        {
            new MatComboOption("A", "A"),
            new MatComboOption("B", "B"),
            new MatComboOption("C", "C")
        };

        CmbPriceCurrency.ItemsSource = new[]
        {
            new MatComboOption("SYP", "SYP"),
            new MatComboOption("USD", "USD"),
            new MatComboOption("EUR", "EUR"),
            new MatComboOption("TRY", "TRY"),
            new MatComboOption("SAR", "SAR"),
            new MatComboOption("AED", "AED")
        };

        CmbColor.ItemsSource = BuildColorOptions();
        CmbColor.SelectedIndex = 0;

        InitItemsGroups();
        InitWarehouses();
        RefreshComboDisplays();
        InitCategories();
        InitUnitSuggestions();
    }

    // ----------------------------------------------------------------
    //  Units grid autocomplete (owner directive 2026-11-17): the unit
    //  cell is a contextual-search text cell fed from the saved units
    //  (units master + names already saved on materials). Typing filters
    //  by CONTAINS and opens the suggestion list.
    //
    //  Enter semantics (owner, refined 2026-11-17): the list opening is
    //  not a choice. If the user has NOT deliberately highlighted a
    //  suggestion (no arrow-key navigation, pointer not resting on a
    //  list item), Enter commits the TYPED text — a brand-new unit name
    //  is accepted exactly as typed — and then advances to the next row in the same column. Only a deliberate highlight (arrows, or
    //  the pointer over an item) makes Enter accept the suggestion.
    //  Escape dismisses the list and leaves the typed text intact.
    //  _unitComboNavigated carries the "deliberate highlight" state for
    //  the current edit session: set by Up/Down, cleared by fresh
    //  typing (text input, Back, Delete) and at every edit start.
    // ----------------------------------------------------------------
    private void InitUnitSuggestions()
    {
        // EnableAutoComplete governs the suggestion list.
        if (!ShouTech.App.Configuration.UsrPref.Load().EnableAutoComplete)
        {
            _unitSuggestions = new List<string>();
            return;
        }
        try
        {
            var names = new HashSet<string>(
                MatRepo.LoadUnitNameSuggestions(), StringComparer.OrdinalIgnoreCase);
            foreach (var row in _units)
                if (!string.IsNullOrWhiteSpace(row.UnitName))
                    names.Add(row.UnitName.Trim());
            _unitSuggestions = names
                .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.InitUnitSuggestions");
            _unitSuggestions = new List<string>();
        }
    }

    private void DgUnits_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (DgUnits.IsReadOnly || e.ChangedButton != MouseButton.Left)
            return;

        var cell = FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject);
        if (cell == null || cell.IsReadOnly || cell.IsEditing)
            return;

        var row = cell.DataContext as MatUnitRow;
        var column = cell.Column;
        if (row == null || column == null)
            return;

        // Let the DataGrid complete its normal single-click selection first,
        // then enter edit mode in that same cell without requiring a second click.
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            if (!IsLoaded || DgUnits.IsReadOnly || !cell.IsVisible
                || !ReferenceEquals(cell.DataContext, row) || column.IsReadOnly)
                return;

            DgUnits.SelectedItem = row;
            DgUnits.CurrentCell = new DataGridCellInfo(row, column);
            DgUnits.Focus();
            DgUnits.BeginEdit();
        }));
    }

    private void DgUnits_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Enter || e.KeyboardDevice.Modifiers != ModifierKeys.None
            || DgUnits.IsReadOnly || !_isEditing)
            return;

        // LookupSuggest owns Enter when its suggestion popup is active or a
        // suggestion was deliberately highlighted. Only handle the normal
        // grid Enter after the editor has had its chance.
        if (Keyboard.FocusedElement is not TextBox editor
            || !ReferenceEquals(FindAncestor<DataGrid>(editor), DgUnits))
            return;

        var currentColumn = DgUnits.CurrentCell.Column;
        var currentRow = DgUnits.CurrentItem as MatUnitRow;
        if (currentRow == null)
            return;

        if (!DgUnits.CommitEdit(DataGridEditingUnit.Cell, true)
            || !DgUnits.CommitEdit(DataGridEditingUnit.Row, true))
            return;

        var nextIndex = _units.IndexOf(currentRow) + 1;
        MatUnitRow? nextRow = nextIndex < _units.Count ? _units[nextIndex] : null;

        if (nextRow == null)
        {
            // Match a spreadsheet table: Enter on the last populated row
            // creates the next row; empty trailing rows are never multiplied.
            if (!currentRow.HasContent)
                return;

            nextRow = new MatUnitRow { LineNo = _units.Count + 1 };
            _units.Add(nextRow);
        }

        var targetColumn = currentColumn != null && !currentColumn.IsReadOnly
            ? currentColumn
            : DgUnits.Columns
                .Where(column => !column.IsReadOnly && column.Visibility == Visibility.Visible)
                .OrderBy(column => column.DisplayIndex)
                .FirstOrDefault();

        if (targetColumn == null)
            return;

        e.Handled = true;
        BeginUnitCellEdit(nextRow, targetColumn, selectAll: true);
    }

    private void BeginUnitCellEdit(MatUnitRow row, DataGridColumn column, bool selectAll)
    {
        if (DgUnits.IsReadOnly || column.IsReadOnly || !_units.Contains(row))
            return;

        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
        {
            if (!IsLoaded || DgUnits.IsReadOnly || !_units.Contains(row)
                || column.Visibility != Visibility.Visible)
                return;

            DgUnits.SelectedItem = row;
            DgUnits.ScrollIntoView(row, column);
            DgUnits.UpdateLayout();
            DgUnits.CurrentCell = new DataGridCellInfo(row, column);
            DgUnits.Focus();
            DgUnits.BeginEdit();

            if (!selectAll)
                return;

            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Input, new Action(() =>
            {
                var cell = FindVisualChildren<DataGridCell>(DgUnits)
                    .FirstOrDefault(candidate => ReferenceEquals(candidate.DataContext, row)
                        && ReferenceEquals(candidate.Column, column));
                if (cell == null)
                    return;

                var textBox = FindVisualChildren<TextBox>(cell).FirstOrDefault();
                if (textBox == null)
                    return;

                textBox.Focus();
                textBox.SelectAll();
            }));
        }));
    }

    private void DgUnits_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        try
        {
            // Handle Enter at the editor before the DataGrid's own keyboard
            // class handler. LookupSuggest gets first refusal in PreviewKeyDown;
            // if it accepts a highlighted suggestion, this KeyDown never runs.
            if (e.EditingElement is TextBox gridEditor)
            {
                gridEditor.KeyDown -= DgUnits_KeyDown;
                gridEditor.KeyDown += DgUnits_KeyDown;
            }

            // Owner 2026-12-10: the unit column is NOT a combo. It is a
            // contextual-search text cell: type a new unit as-is, or type
            // part of an existing unit and matching units appear to
            // select. Enter commits the typed text unless a suggestion
            // was deliberately highlighted with the arrows.
            if (e.Column.DisplayIndex != 1 || e.EditingElement is not TextBox textBox)
                return;
            if (textBox.Tag is LookupSuggest<string>)
                return;
            InitUnitSuggestions();
            textBox.Tag = new LookupSuggest<string>(
                textBox,
                query => Task.FromResult<IReadOnlyList<string>>(
                    _unitSuggestions
                        .Where(x => x.Contains(query, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase)
                        .ToList()),
                name => name,
                name =>
                {
                    textBox.Text = name;
                    textBox.CaretIndex = name.Length;
                    if (e.Row.Item is MatUnitRow row)
                        row.UnitName = name;
                },
                typedWinsOnEnter: true);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.DgUnits_PreparingCellForEdit");
        }
    }

	private void InitCategories(string? preferredValue = null)
	{
		preferredValue ??= GetComboKey(CmbCategory);

		List<MatRepo.ProductCategoryRec> categories;
		try
		{
			categories = MatRepo.LoadProductCategories();
		}
		catch (Exception ex)
		{
			AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.InitCategories");
			categories = new();
		}

		var isArabic = string.Equals(
			App.CurrentLanguageCode?.Trim(), "ar", StringComparison.OrdinalIgnoreCase);
		_categoryOptions = OrderCategoriesAsTree(categories)
			.Where(category => !string.IsNullOrWhiteSpace(category.Code))
			.Select(category =>
			{
				var localizedName = isArabic
					? (string.IsNullOrWhiteSpace(category.Name) ? category.NameEn : category.Name)
					: (string.IsNullOrWhiteSpace(category.NameEn) ? category.Name : category.NameEn);
				var display = string.IsNullOrWhiteSpace(localizedName)
					? category.Code
					: $"{category.Code} - {localizedName}";
				return new MatCategoryOption(category.Code, display, category.Code, category.Name, category.NameEn);
			})
			.ToList();

		if (!string.IsNullOrWhiteSpace(preferredValue) && !_categoryOptions.Any(option =>
				string.Equals(option.Key, preferredValue, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(option.Code, preferredValue, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(option.Name, preferredValue, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(option.NameEn, preferredValue, StringComparison.OrdinalIgnoreCase)))
		{
			_categoryOptions.Add(new MatCategoryOption(preferredValue, preferredValue));
		}

		CmbCategory.ItemsSource = _categoryOptions;
		SetCategory(preferredValue);
	}

	private static List<MatRepo.ProductCategoryRec> OrderCategoriesAsTree(
		List<MatRepo.ProductCategoryRec> categories)
	{
		var active = categories
			.Where(category => category != null && !string.IsNullOrWhiteSpace(category.Id))
			.ToList();
		var byId = active.ToDictionary(category => category.Id, StringComparer.OrdinalIgnoreCase);
		var ordered = new List<MatRepo.ProductCategoryRec>();
		var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		void Append(MatRepo.ProductCategoryRec parent)
		{
			if (!visited.Add(parent.Id))
				return;
			ordered.Add(parent);
			foreach (var child in active
				.Where(category => string.Equals(category.ParentCategoryId, parent.Id, StringComparison.OrdinalIgnoreCase))
				.OrderBy(category => category.Code, StringComparer.OrdinalIgnoreCase))
				Append(child);
		}

		foreach (var root in active
			.Where(category => string.IsNullOrWhiteSpace(category.ParentCategoryId)
				|| !byId.ContainsKey(category.ParentCategoryId!))
			.OrderBy(category => category.Code, StringComparer.OrdinalIgnoreCase))
			Append(root);

		foreach (var remaining in active.OrderBy(category => category.Code, StringComparer.OrdinalIgnoreCase))
			Append(remaining);

		return ordered;
	}

    private void SetCategory(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            CmbCategory.SelectedIndex = -1;
            return;
        }

        var option = _categoryOptions.FirstOrDefault(item =>
            string.Equals(item.Key, value, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Code, value, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Name, value, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.NameEn, value, StringComparison.OrdinalIgnoreCase));

        CmbCategory.SelectedValue = option?.Key;
    }

    // ----------------------------------------------------------------
    //  Color palette - user-selectable, persisted in materials.color
    // ----------------------------------------------------------------
    private static readonly string[] ColorKeys =
    {
        "None", "White", "Black", "Red", "Green", "Blue",
        "Yellow", "Orange", "Brown", "Gray", "Silver", "Gold"
    };

    private static List<MatComboOption> BuildColorOptions() =>
        ColorKeys
            .Select(k => new MatComboOption(k, L("MatCard.Color." + k, k)))
            .ToList();

    // ----------------------------------------------------------------
    //  Warehouses - default-warehouse combo
    // ----------------------------------------------------------------
    private void InitWarehouses()
    {
        var warehouses = new List<MatComboOption>();
        try
        {
            var list = MatRepo.LoadWarehouses();
            if (list != null)
            {
                var lang = App.CurrentLanguageCode?.Trim().ToLowerInvariant();
                foreach (var w in list)
                {
                    if (w == null || w.IsDeleted) continue;
                    var code = w.Code.ToString(CultureInfo.InvariantCulture);
                    var name = lang == "ar"
                        ? (string.IsNullOrWhiteSpace(w.Name) ? w.NameEn : w.Name)
                        : (string.IsNullOrWhiteSpace(w.NameEn) ? w.Name : w.NameEn);
                    var display = string.IsNullOrWhiteSpace(name)
                        ? code
                        : code + " - " + name;
                    warehouses.Add(new MatComboOption(code, display));
                }
            }
        }
        catch (Exception exL597)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL597, "MatCard.xaml.InitWarehouses");
            // The warehouse store may be unavailable; the combo stays editable
            // so the user can still type a warehouse code manually.
        }
        CmbDefaultWarehouse.ItemsSource = warehouses;
    }

    private void InitItemsGroups(string? preferredValue = null)
    {
        preferredValue ??= _selectedItemsGroupCode;
        _itemsGroupOptions = new List<MatComboOption>();
        _activeItemsGroupCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var language = App.CurrentLanguageCode?.Trim().ToLowerInvariant();

            // Use the same ItemsGroup source as the ItemsGroup maintenance
            // window. The legacy ItemsGroupRepo query can expose stale or
            // unrelated group rows when its backing table is out of sync.
            foreach (var item in MatRepo.LoadGroups().Where(group => !group.IsDeleted))
            {
                if (string.IsNullOrWhiteSpace(item.Code))
                    continue;

                var name = language == "ar"
                    ? (string.IsNullOrWhiteSpace(item.Name) ? item.NameEn : item.Name)
                    : (string.IsNullOrWhiteSpace(item.NameEn) ? item.Name : item.NameEn);
                if (string.IsNullOrWhiteSpace(name))
                    continue;

                var code = item.Code.Trim();
                var active = string.Equals(item.Status, "Active", StringComparison.OrdinalIgnoreCase);
                if (active)
                    _activeItemsGroupCodes.Add(code);

                var display = active
                    ? name.Trim()
                    : $"{name.Trim()} — {L("MatCard.GroupInactive", "Inactive")}";
                _itemsGroupOptions.Add(new MatComboOption(code, display));
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.InitItemsGroups");
        }

        _itemsGroupSearchText = string.Empty;
        _itemsGroupView = System.Windows.Data.CollectionViewSource.GetDefaultView(_itemsGroupOptions);
        _itemsGroupView.Filter = FilterItemsGroup;

        if (CmbItemsGroup is not null)
        {
            CmbItemsGroup.ItemsSource = _itemsGroupView;
            CmbItemsGroup.DisplayMemberPath = nameof(MatComboOption.Display);
            CmbItemsGroup.SelectedValuePath = nameof(MatComboOption.Key);
        }

        SetSelectedItemsGroup(preferredValue);
    }

    private void SetSelectedItemsGroup(string? groupCode)
    {
        var option = _itemsGroupOptions.FirstOrDefault(item =>
            string.Equals(item.Key, groupCode?.Trim(), StringComparison.OrdinalIgnoreCase));
        _selectedItemsGroupCode = option?.Key;

        if (CmbItemsGroup is not null)
            CmbItemsGroup.SelectedItem = option;
    }

    private bool FilterItemsGroup(object item)
    {
        if (item is not MatComboOption option)
            return false;

        // Keep an already assigned inactive group visible so editing and
        // saving an older material does not silently discard its membership.
        var isCurrentInactive = string.Equals(
            option.Key, _selectedItemsGroupCode, StringComparison.OrdinalIgnoreCase)
            && !_activeItemsGroupCodes.Contains(option.Key);
        if (!_activeItemsGroupCodes.Contains(option.Key) && !isCurrentInactive)
            return false;

        var query = _itemsGroupSearchText.Trim();
        return query.Length == 0
            || option.Display.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || option.Key.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void ItemsGroup_Loaded(object sender, RoutedEventArgs e)
    {
        if (CmbItemsGroup is null)
            return;

        CmbItemsGroup.ApplyTemplate();
        if (CmbItemsGroup.Template.FindName("PART_EditableTextBox", CmbItemsGroup) is not TextBox searchBox)
            return;

        if (_itemsGroupSearchTextBox is not null)
            _itemsGroupSearchTextBox.TextChanged -= ItemsGroupSearchText_Changed;

        _itemsGroupSearchTextBox = searchBox;
        _itemsGroupSearchTextBox.TextChanged += ItemsGroupSearchText_Changed;
    }

    private void ItemsGroupSearchText_Changed(object sender, TextChangedEventArgs e)
    {
        if (_itemsGroupView is null || _itemsGroupSearchTextBox is null)
            return;

        _itemsGroupSearchText = _itemsGroupSearchTextBox.Text;
        _itemsGroupView.Refresh();
    }

    private void ItemsGroup_DropDownOpened(object sender, EventArgs e)
    {
        if (_itemsGroupView is null)
            return;

        // Show all available groups when opening; typing in the field then
        // narrows the list by any part of the localized group name or code.
        _itemsGroupSearchText = string.Empty;
        _itemsGroupView.Refresh();
        _itemsGroupSearchTextBox?.Focus();
        _itemsGroupSearchTextBox?.SelectAll();
    }

    private void ItemsGroup_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (CmbItemsGroup?.SelectedItem is MatComboOption option)
            _selectedItemsGroupCode = option.Key;
        else
            _selectedItemsGroupCode = null;
    }

    private void RefreshComboDisplays()
    {
        RefreshStaticCombo(CmbItemType, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Stock"]    = L("MatCard.ItemType.Stock",    "Stock"),
            ["Service"]  = L("MatCard.ItemType.Service",  "Service"),
            ["NonStock"] = L("MatCard.ItemType.NonStock", "Non-stock"),
            ["Kit"]      = L("MatCard.ItemType.Kit",      "Kit")
        });

        RefreshStaticCombo(CmbStatus, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Active"]   = L("MatCard.Status.Active",   "Active"),
            ["Inactive"] = L("MatCard.Status.Inactive", "Inactive")
        });

        RefreshStaticCombo(CmbCostMethod, new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["WeightedAvg"]  = L("MatCard.CostMethod.WeightedAvg",  "Weighted Average"),
            ["FIFO"]         = L("MatCard.CostMethod.FIFO",         "FIFO"),
            ["LIFO"]         = L("MatCard.CostMethod.LIFO",         "LIFO"),
            ["Standard"]     = L("MatCard.CostMethod.Standard",     "Standard"),
            ["LastPurchase"] = L("MatCard.CostMethod.LastPurchase", "Last Purchase")
        });

        var colorLabels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in ColorKeys)
            colorLabels[key] = L("MatCard.Color." + key, key);
        RefreshStaticCombo(CmbColor, colorLabels);
    }

    private static void RefreshStaticCombo(ComboBox combo, IReadOnlyDictionary<string, string> labels)
    {
        var selected = GetComboKey(combo);
        var options = labels.Select(x => new MatComboOption(x.Key, x.Value)).ToList();
        combo.ItemsSource = options;
        if (!string.IsNullOrWhiteSpace(selected)) SetCombo(combo, selected);
    }

    // ================================================================
    //  Grid row management
    // ================================================================
    private void RenumberUnits()
    {
        for (var i = 0; i < _units.Count; i++)
            _units[i].LineNo = i + 1;
    }

    private void ReloadCache()
    {
        try
        {
            _cache = MatRepo.LoadAll() ?? new();
        }
        catch (Exception exL721)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL721, "MatCard.xaml.ReloadCache");
            _cache = new();
        }
    }

    private void LoadCurrent()
    {
        if (_index < 0 || _index >= _cache.Count)
        {
            ClearForm();
            return;
        }

        try
        {
            MatRepo.MatRec? full = null;
            try { full = MatRepo.LoadById(_cache[_index].Id, true); }
            catch (Exception exL739)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL739, "MatCard.xaml.LoadCurrent");
            }

            var m = full ?? _cache[_index];
            _loaded = m;
            _currentId = m.Id;
            _isNew = false;
            PublishInfoSelection();

            BindToUi(m);
            SetEditMode(false);
            UpdateNav();
            UpdateStatusBar();
            TxtMeta.Text = "ID: " + m.Id;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.LoadCurrent");
            MessageBox.Show(this,
                "Unable to load material:\n" + ex.Message,
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
            ClearForm();
            SetEditMode(false);
        }
    }

    private string CurrentSerialNumber()
    {
        if (!_isNew && _index >= 0 && _index < _cache.Count)
            return _cache[_index].Id.ToString(CultureInfo.InvariantCulture);
        try
        {
            return MatRepo.GetNextMaterialIdPreview()
                .ToString(CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "MatCard.CurrentSerialNumber");
            return ResolveNextSerialNumber(_cache.Select(x => x.Id))
                .ToString(CultureInfo.InvariantCulture);
        }
    }

    private void UpdateNav()
    {
        try
        {
            // Opening/New shows last saved serial + 1. The preview is
            // search/display only; Collect always uses _currentId, so
            // typing here can never modify a stored material number.
            TxtItemNo.Text = CurrentSerialNumber();
        }
        catch (Exception exL769)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL769, "MatCard.xaml.UpdateNav");
        }

        UpdateNavigationArrows();
    }

    /// <summary>
    /// Typing another serial/auto number fetches the material carrying
    /// that number. Enter and leaving the field both fetch it through
    /// the central serial-search contract; an exact material code is
    /// accepted when no serial number matches. A number with no
    /// matching record leaves the current record in place, restores
    /// its number (or last + 1 on a new card), and surfaces a
    /// catalog-coded warning (no silent failure).
    /// </summary>
    private bool FetchTypedMaterialNumber(string typed)
    {
        try
        {
            var text = ToWesternDigits(typed.Trim());
            RefreshNavigationCache();
            var idx = -1;
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                idx = _cache.FindIndex(x => x.Id == number);
            if (idx < 0)
            {
                idx = _cache.FindIndex(x => string.Equals(
                    ToWesternDigits(x.Code ?? string.Empty), text,
                    StringComparison.OrdinalIgnoreCase));
            }
            if (idx < 0)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                    new InvalidOperationException($"No material record carries number {text}."),
                    "MatCard.FetchTypedMaterialNumber");
                ShowWarn("MatCard.RecordNumberNotFound");
                return false;
            }

            return NavigateToIndex(idx);
        }
        catch (Exception exNav)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, exNav, "MatCard.FetchTypedMaterialNumber");
            return false;
        }
    }

    private void RefreshNavigationCache()
    {
        var currentId = _currentId;
        var wasNew = _isNew;
        ReloadCache();
        if (wasNew)
        {
            _index = _cache.Count;
            return;
        }
        if (currentId > 0)
        {
            var idx = _cache.FindIndex(x => x.Id == currentId);
            if (idx >= 0)
            {
                _index = idx;
                return;
            }
        }
        _index = _cache.Count == 0 ? 0 : Math.Clamp(_index, 0, _cache.Count - 1);
    }

    private void ShowSection(int index)
    {
        if (PanelDesc == null) return;

        PanelDesc.Visibility     = index == 0 ? Visibility.Visible : Visibility.Collapsed;
        PanelUnits.Visibility    = index == 1 ? Visibility.Visible : Visibility.Collapsed;
        PanelStock.Visibility    = index == 2 ? Visibility.Visible : Visibility.Collapsed;
        PanelAccounts.Visibility = index == 3 ? Visibility.Visible : Visibility.Collapsed;
        PanelExtra.Visibility    = index == 4 ? Visibility.Visible : Visibility.Collapsed;

        var on  = (Style)FindResource("SecBtnOn");
        var off = (Style)FindResource("SecBtn");

        NavDesc.Style     = index == 0 ? on : off;
        NavUnits.Style    = index == 1 ? on : off;
        NavStock.Style    = index == 2 ? on : off;
        NavAccounts.Style = index == 3 ? on : off;
        NavExtra.Style    = index == 4 ? on : off;
    }

    private void NavSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button btn) return;
        if (btn.Tag is not string tag) return;
        if (!int.TryParse(tag, NumberStyles.Integer, CultureInfo.InvariantCulture, out var section)) return;
        ShowSection(section);
    }

    // ================================================================
    //  Clear / Bind / Collect
    // ================================================================
    private void ClearForm()
    {
        _currentId = 0;
        _loaded = null;

        TxtCode.Clear();
        TxtItemNo.Clear();
        TxtGoto.Clear();
        TxtStockHint.Text = "";
        TxtName.Clear();
        CmbCategory.SelectedIndex = -1;
        TxtBrand.Clear();
        TxtModel.Clear();
        TxtSizeSpec.Clear();
        TxtManufacturer.Clear();
        TxtOriginCountry.Clear();
        TxtSource.Clear();
        TxtAltCode.Clear();
        TxtGtin.Clear();
        TxtSupplierCode.Clear();
        TxtNotes.Clear();
        TxtMinQty.Text = "0";
        TxtMaxQty.Text = "0";
        TxtCost.Text = "0";
        TxtTaxRate.Text = "0";
        TxtQtyOnHand.Text = "0";
        TxtReorderQty.Text = "0";
        TxtSafetyStock.Text = "0";
        TxtShelfBin.Clear();
        TxtLeadTimeDays.Text = "0";
        TxtWeightNet.Text = "0";
        TxtWeightGross.Text = "0";
        TxtShelfLifeDays.Text = "0";
        TxtImagePath.Clear();
        TxtAccInventory.Clear();
        TxtAccSales.Clear();
        TxtAccSalesReturn.Clear();
        TxtAccCogs.Clear();
        TxtAccPurchase.Clear();
        TxtAccPurchaseReturn.Clear();
        TxtAccExpense.Clear();
        TxtAccWip.Clear();

        ChkInactive.IsChecked = false;
        ChkIsStocked.IsChecked = true;
        ChkIsPurchased.IsChecked = true;
        ChkIsSold.IsChecked = true;
        ChkIsProduced.IsChecked = false;
        ChkIsService.IsChecked = false;
        ChkHasSerial.IsChecked = false;
        ChkHasExpiry.IsChecked = false;
        ChkHasBatch.IsChecked = false;
        ChkIsTaxable.IsChecked = false;
        ChkPriceIncludesTax.IsChecked = false;
        ChkAllowNegative.IsChecked = false;
        ChkTrackLocation.IsChecked = false;
        ChkQualityCheck.IsChecked = false;
        ChkAllowSale.IsChecked = true;
        ChkAllowPurchase.IsChecked = true;
        ChkAllowReturn.IsChecked = true;
        ChkSalesBlocked.IsChecked = false;

        SetCombo(CmbStatus, "Active");
        SetCombo(CmbItemType, "Stock");
        SetCombo(CmbColor, "None");
        SetSelectedItemsGroup(null);
        CmbAbcClass.SelectedIndex = -1;
        CmbPriceCurrency.SelectedIndex = -1;
        CmbCostMethod.SelectedIndex = -1;
        CmbDefaultWarehouse.SelectedIndex = -1;
        CmbDefaultWarehouse.Text = "";

        _units.Clear();
        _attrs.Clear();
        ImgPreview.Source = null;
        TxtMeta.Text = "";
    }

    private static decimal D(string? value)
    {
        if (decimal.TryParse(value?.Trim(), NumberStyles.Any, CultureInfo.InvariantCulture, out var result))
            return result;
        if (decimal.TryParse(value?.Trim(), NumberStyles.Any, CultureInfo.CurrentCulture, out result))
            return result;
        return 0;
    }

    private static int I(string? value)
    {
        return int.TryParse(value?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result
            : 0;
    }

    private static string S(string? value) => value?.Trim() ?? "";

    private static string? SN(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private void BindToUi(MatRepo.MatRec m)
    {
        TxtCode.Text = ToWesternDigits(m.Code ?? string.Empty);
        TxtItemNo.Text = m.Id > 0 ? m.Id.ToString(CultureInfo.InvariantCulture) : "";
        TxtName.Text = m.Name;
        SetSelectedItemsGroup(m.GroupCode);
        SetCombo(CmbStatus, m.Status);
        SetCombo(CmbItemType, m.ItemType);
        ChkInactive.IsChecked =
            string.Equals(m.Status, "Inactive", StringComparison.OrdinalIgnoreCase);
        SetCategory(m.Category);
        TxtBrand.Text = m.Brand ?? "";
        TxtModel.Text = m.Model ?? "";
        SetCombo(CmbColor, string.IsNullOrWhiteSpace(m.Color) ? "None" : m.Color);
        TxtSizeSpec.Text = m.SizeSpec ?? "";
        TxtManufacturer.Text = m.Manufacturer ?? "";
        TxtOriginCountry.Text = m.OriginCountry ?? "";
        TxtSource.Text = m.Source ?? "";
        TxtAltCode.Text = m.AltCode ?? "";
        TxtGtin.Text = m.Gtin ?? "";
        TxtSupplierCode.Text = m.SupplierCode ?? "";
        SetCombo(CmbAbcClass, m.AbcClass);
        TxtNotes.Text = m.Notes ?? "";

        ChkIsStocked.IsChecked = m.IsStocked;
        ChkIsPurchased.IsChecked = m.IsPurchased;
        ChkIsSold.IsChecked = m.IsSold;
        ChkIsProduced.IsChecked = m.IsProduced;
        ChkIsService.IsChecked = m.IsService;

        TxtMinQty.Text = m.MinQty.ToString(CultureInfo.InvariantCulture);
        TxtMaxQty.Text = m.MaxQty.ToString(CultureInfo.InvariantCulture);
        SetCombo(CmbPriceCurrency, m.PriceCurrency);
        TxtCost.Text = CompanyNumberFormat.FormatMoney(m.Cost, CultureInfo.CurrentCulture);
        SetCombo(CmbCostMethod, m.CostMethod);
        TxtTaxRate.Text = m.TaxRate.ToString(CultureInfo.InvariantCulture);
        ChkIsTaxable.IsChecked = m.IsTaxable;
        ChkPriceIncludesTax.IsChecked = m.PriceIncludesTax;
        ChkHasSerial.IsChecked = m.HasSerial;
        ChkHasExpiry.IsChecked = m.HasExpiry;
        ChkHasBatch.IsChecked = m.HasBatch;
        TxtShelfLifeDays.Text = m.ShelfLifeDays.ToString(CultureInfo.InvariantCulture);

        _units.Clear();
        var restoredUnits = false;
        if (!string.IsNullOrWhiteSpace(m.UnitsJson))
        {
            try
            {
                var savedUnits = JsonSerializer.Deserialize<List<MatUnitRow>>(m.UnitsJson);
                if (savedUnits is { Count: > 0 })
                {
                    foreach (var unit in savedUnits)
                        _units.Add(unit);
                    RenumberUnits();
                    restoredUnits = true;
                }
            }
            catch (JsonException exL960)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL960, "MatCard.xaml.BindToUi");
                // Unrecognized payloads fall back to the legacy unit columns below.
            }
        }

        if (!restoredUnits)
        {
            decimal? N(decimal v) => v == 0 ? (decimal?)null : v;

            void AddUnit(string? name, decimal factor, string? barcode, bool first)
            {
                if (string.IsNullOrWhiteSpace(name) && !first) return;
                _units.Add(new MatUnitRow
                {
                    LineNo = _units.Count + 1,
                    UnitName = name ?? "",
                    Factor = factor > 0 ? factor : (decimal?)null,
                    Barcode = barcode ?? ""
                });
            }

            AddUnit(m.Unit1, m.Unit1Factor, m.Unit1Barcode, true);
            AddUnit(m.Unit2, m.Unit2Factor, m.Unit2Barcode, false);
            AddUnit(m.Unit3, m.Unit3Factor, m.Unit3Barcode, false);
            AddUnit(m.Unit4, m.Unit4Factor, m.Unit4Barcode, false);
            AddUnit(m.Unit5, m.Unit5Factor, m.Unit5Barcode, false);

            // Legacy price fields map onto unit #1
            var u1 = _units.FirstOrDefault();
            if (u1 != null)
            {
                u1.PriceSale        = N(m.PriceList);
                u1.PriceRetail      = N(m.PriceRetail);
                u1.PriceWholesale   = N(m.PriceWholesale);
                u1.PriceSpecial     = N(m.PriceSpecial);
                u1.PriceExport      = N(m.PriceExport);
                u1.PriceDistributor = N(m.PriceDistributor);
            }
        }

        TxtQtyOnHand.Text = m.QtyOnHand.ToString(CultureInfo.InvariantCulture);
        TxtReorderQty.Text = m.ReorderQty.ToString(CultureInfo.InvariantCulture);
        TxtSafetyStock.Text = m.SafetyStock.ToString(CultureInfo.InvariantCulture);
        SetCombo(CmbDefaultWarehouse, m.DefaultWarehouse);
        TxtShelfBin.Text = m.ShelfBin ?? "";
        TxtLeadTimeDays.Text = m.LeadTimeDays.ToString(CultureInfo.InvariantCulture);
        TxtWeightNet.Text = m.WeightNet.ToString(CultureInfo.InvariantCulture);
        TxtWeightGross.Text = m.WeightGross.ToString(CultureInfo.InvariantCulture);
        ChkAllowNegative.IsChecked = m.AllowNegative;
        ChkTrackLocation.IsChecked = m.TrackLocation;
        ChkQualityCheck.IsChecked = m.QualityCheckRequired;

        TxtAccInventory.Text = m.AccInventory ?? "";
        TxtAccSales.Text = m.AccSales ?? "";
        TxtAccSalesReturn.Text = m.AccSalesReturn ?? "";
        TxtAccCogs.Text = m.AccCogs ?? "";
        TxtAccPurchase.Text = m.AccPurchase ?? "";
        TxtAccPurchaseReturn.Text = m.AccPurchaseReturn ?? "";
        TxtAccExpense.Text = m.AccExpense ?? "";
        TxtAccWip.Text = m.AccWip ?? "";

        ChkAllowSale.IsChecked = m.AllowSale;
        ChkAllowPurchase.IsChecked = m.AllowPurchase;
        ChkAllowReturn.IsChecked = m.AllowReturn;
        ChkSalesBlocked.IsChecked = m.SalesBlocked;

        TxtImagePath.Text = m.ImagePath ?? "";
        LoadImage(m.ImagePath);

        _attrs.Clear();
        if (m.Attributes is { Count: > 0 })
        {
            foreach (var a in m.Attributes)
                _attrs.Add(a);
        }

        NormalizeServiceControls();
    }

    private void Inactive_Changed(object sender, RoutedEventArgs e)
    {
        if (CmbStatus == null || CmbStatus.ItemsSource == null) return;
        SetCombo(CmbStatus, ChkInactive.IsChecked == true ? "Inactive" : "Active");
    }

    private void Status_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var status = GetComboKey(CmbStatus);
        if (string.Equals(status, "Active", StringComparison.OrdinalIgnoreCase))
            ChkInactive.IsChecked = false;
        else if (string.Equals(status, "Inactive", StringComparison.OrdinalIgnoreCase))
            ChkInactive.IsChecked = true;
    }

    // ----------------------------------------------------------------
    //  Service-material consistency (owner rule, 2026-11-17): the item
    //  type, the Service flag and the Stocked flag are three views of
    //  one fact — a service material is NON-STOCK. Each control's own
    //  gesture wins and brings the other two into agreement, so the
    //  card can never present (or save) a "service but stock-tracked"
    //  material. Collect applies the same normalization to the record
    //  itself, and the posting layer refuses stock effects for service
    //  materials regardless of which view a legacy row carries.
    // ----------------------------------------------------------------
    private bool _syncingServiceState;

    private void ItemType_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingServiceState) return;
        _syncingServiceState = true;
        try
        {
            var isService = string.Equals(
                GetComboKey(CmbItemType), "Service", StringComparison.OrdinalIgnoreCase);
            ChkIsService.IsChecked = isService;
            if (isService) ChkIsStocked.IsChecked = false;
        }
        finally { _syncingServiceState = false; }
    }

    private void IsService_Changed(object sender, RoutedEventArgs e)
    {
        if (_syncingServiceState) return;
        _syncingServiceState = true;
        try
        {
            if (ChkIsService.IsChecked == true)
            {
                SetCombo(CmbItemType, "Service");
                ChkIsStocked.IsChecked = false;
            }
            else if (string.Equals(GetComboKey(CmbItemType), "Service", StringComparison.OrdinalIgnoreCase))
            {
                SetCombo(CmbItemType, "Stock");
            }
        }
        finally { _syncingServiceState = false; }
    }

    private void IsStocked_Checked(object sender, RoutedEventArgs e)
    {
        // XAML applies IsChecked="True" while InitializeComponent is still
        // constructing controls in document order. ChkIsService and/or
        // CmbItemType may not have been created when this handler first runs.
        if (_syncingServiceState || ChkIsService is null || CmbItemType is null)
            return;

        _syncingServiceState = true;
        try
        {
            // Explicitly marking the material as stocked ends service state.
            ChkIsService.IsChecked = false;
            if (string.Equals(GetComboKey(CmbItemType), "Service", StringComparison.OrdinalIgnoreCase))
                SetCombo(CmbItemType, "Stock");
        }
        finally { _syncingServiceState = false; }
    }

    /// <summary>
    /// Brings the three service controls into agreement for a record being
    /// displayed: a legacy row whose type says Service but whose flags
    /// disagree (or vice versa) is shown — and will re-save — as a service
    /// material: type Service, Service on, Stocked off.
    /// </summary>
    private void NormalizeServiceControls()
    {
        if (_syncingServiceState) return;
        var isService = ChkIsService.IsChecked == true
            || string.Equals(GetComboKey(CmbItemType), "Service", StringComparison.OrdinalIgnoreCase);
        if (!isService) return;
        _syncingServiceState = true;
        try
        {
            SetCombo(CmbItemType, "Service");
            ChkIsService.IsChecked = true;
            ChkIsStocked.IsChecked = false;
        }
        finally { _syncingServiceState = false; }
    }

    private MatRepo.MatRec Collect()
    {
        var m = _loaded != null ? CloneSparse(_loaded) : new MatRepo.MatRec();

        m.Id = _currentId;
        m.Code = S(TxtCode.Text);
        m.Name = S(TxtName.Text);
        m.GroupCode = SN(GetSelectedItemsGroupCode());
        m.Status = GetComboKey(CmbStatus) ?? "Active";
        m.ItemType = GetComboKey(CmbItemType) ?? "Stock";
        m.Category = GetComboKey(CmbCategory);
        m.Brand = SN(TxtBrand.Text);
        m.Model = SN(TxtModel.Text);
        m.Color = GetComboKey(CmbColor);
        m.SizeSpec = SN(TxtSizeSpec.Text);
        m.Manufacturer = SN(TxtManufacturer.Text);
        m.OriginCountry = SN(TxtOriginCountry.Text);
        m.Source = SN(TxtSource.Text);
        m.AltCode = SN(TxtAltCode.Text);
        m.Gtin = SN(TxtGtin.Text);
        m.SupplierCode = SN(TxtSupplierCode.Text);
        m.AbcClass = SN(GetComboKey(CmbAbcClass));
        m.Notes = S(TxtNotes.Text);

        m.IsStocked = ChkIsStocked.IsChecked == true;
        m.IsPurchased = ChkIsPurchased.IsChecked == true;
        m.IsSold = ChkIsSold.IsChecked == true;
        m.IsProduced = ChkIsProduced.IsChecked == true;
        m.IsService = ChkIsService.IsChecked == true;

        // Service-material rule (owner, 2026-11-17): any service indication
        // normalizes all three stored views — a service material is
        // non-stock and must never reach the posting layer as tracked.
        if (string.Equals(m.ItemType, "Service", StringComparison.OrdinalIgnoreCase) || m.IsService)
        {
            m.ItemType = "Service";
            m.IsService = true;
            m.IsStocked = false;
        }

        m.MinQty = D(TxtMinQty.Text);
        m.MaxQty = D(TxtMaxQty.Text);
        m.PriceCurrency = S(GetComboKey(CmbPriceCurrency));
        m.Cost = D(TxtCost.Text);
        m.CostMethod = S(GetComboKey(CmbCostMethod));
        m.TaxRate = D(TxtTaxRate.Text);
        m.IsTaxable = ChkIsTaxable.IsChecked == true;
        m.PriceIncludesTax = ChkPriceIncludesTax.IsChecked == true;
        m.HasSerial = ChkHasSerial.IsChecked == true;
        m.HasExpiry = ChkHasExpiry.IsChecked == true;
        m.HasBatch = ChkHasBatch.IsChecked == true;
        m.ShelfLifeDays = I(TxtShelfLifeDays.Text);

        var active = _units.Where(u => u.HasContent).ToList();
        for (var i = 0; i < active.Count; i++) active[i].LineNo = i + 1;

        // A row with unit metadata but no name cannot participate in a
        // deterministic conversion sequence; require the name before saving.
        if (active.Any(unit => string.IsNullOrWhiteSpace(unit.UnitName)))
            throw new InvalidOperationException(L("MatCard.ErrUnitName", "Every configured unit needs a name."));

        // The first configured unit is the stock base unit. Its equivalent
        // is always exactly one, including when the user leaves the cell blank.
        if (active.Count > 0)
            active[0].Factor = 1m;

        // Every additional unit must define a positive conversion against
        // the first (base) unit to keep invoice and stock posting aligned.
        for (var i = 1; i < active.Count; i++)
        {
            if (!(active[i].Factor > 0))
                throw new InvalidOperationException(L("MatCard.ErrUnitEquivalent", "Each additional unit needs a positive equivalent."));
        }
        var unitNames = active.Where(u => !string.IsNullOrWhiteSpace(u.UnitName))
            .Select(u => u.UnitName.Trim()).ToList();
        if (unitNames.Count != unitNames.Distinct(StringComparer.OrdinalIgnoreCase).Count())
            throw new InvalidOperationException(L("MatCard.ErrDuplicateUnit", "Unit names must be unique."));

        // A unit referenced by any sales or purchase document is historical:
        // preserve its name and conversion factor, and keep the base unit stable.
        // Price and barcode metadata remain editable because they do not restate stock.
        if (_loaded != null)
        {
            var usedUnitNames = MatRepo.GetUsedUnitNames(_loaded.Id);
            if (usedUnitNames.Count > 0)
            {
                var oldUnitsForValidation = new List<MatUnitRow>();
                if (!string.IsNullOrWhiteSpace(_loaded.UnitsJson))
                {
                    try
                    {
                        oldUnitsForValidation = JsonSerializer.Deserialize<List<MatUnitRow>>(_loaded.UnitsJson) ?? new();
                    }
                    catch (JsonException)
                    {
                        oldUnitsForValidation.Clear();
                    }
                }
                if (oldUnitsForValidation.Count == 0)
                {
                    var legacyNamesForValidation = new[] { _loaded.Unit1, _loaded.Unit2, _loaded.Unit3, _loaded.Unit4, _loaded.Unit5 };
                    var legacyFactorsForValidation = new[] { _loaded.Unit1Factor, _loaded.Unit2Factor, _loaded.Unit3Factor, _loaded.Unit4Factor, _loaded.Unit5Factor };
                    oldUnitsForValidation = legacyNamesForValidation.Select((name, index) => new MatUnitRow
                    {
                        UnitName = name ?? "",
                        Factor = legacyFactorsForValidation[index]
                    }).ToList();
                }

                var oldBaseIndex = oldUnitsForValidation.FindIndex(unit => !string.IsNullOrWhiteSpace(unit.UnitName));
                var oldBaseUnit = oldBaseIndex >= 0 ? oldUnitsForValidation[oldBaseIndex].UnitName.Trim() : null;
                var newBaseUnit = active.FirstOrDefault()?.UnitName?.Trim();
                if (oldBaseIndex >= 0)
                    oldUnitsForValidation[oldBaseIndex].Factor = 1m;

                if (!string.Equals(oldBaseUnit, newBaseUnit, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(L("MatCard.ErrUnitUsed", "The base unit cannot change after any unit has been used in sales or purchase documents."));

                foreach (var usedName in usedUnitNames)
                {
                    var oldUnit = oldUnitsForValidation.FirstOrDefault(unit =>
                        string.Equals(unit.UnitName?.Trim(), usedName, StringComparison.OrdinalIgnoreCase));
                    var newUnit = active.FirstOrDefault(unit =>
                        string.Equals(unit.UnitName?.Trim(), usedName, StringComparison.OrdinalIgnoreCase));
                    var oldFactor = oldUnit?.Factor ?? 0m;
                    var newFactor = newUnit?.Factor ?? 0m;
                    if (oldUnit == null || newUnit == null || oldFactor != newFactor)
                        throw new InvalidOperationException(L("MatCard.ErrUnitUsed", "A unit used in sales or purchase documents cannot be renamed, removed, or have its conversion changed."));
                }
            }

            // Renaming a unit must not orphan the purchase/sales unit
            // references: remap by line position from the loaded record.

            var oldUnits = new List<MatUnitRow>();
            if (!string.IsNullOrWhiteSpace(_loaded.UnitsJson))
            {
                try
                {
                    oldUnits = JsonSerializer.Deserialize<List<MatUnitRow>>(_loaded.UnitsJson) ?? new();
                }
                catch (JsonException)
                {
                    oldUnits.Clear();
                }
            }
            if (oldUnits.Count == 0)
            {
                var legacyNames = new[] { _loaded.Unit1, _loaded.Unit2, _loaded.Unit3, _loaded.Unit4, _loaded.Unit5 };
                oldUnits = legacyNames.Select(name => new MatUnitRow { UnitName = name ?? "" }).ToList();
            }

            string? Remap(string? reference)
            {
                if (string.IsNullOrWhiteSpace(reference)) return reference;
                for (var i = 0; i < oldUnits.Count && i < active.Count; i++)
                {
                    if (string.Equals(oldUnits[i].UnitName, reference, StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(active[i].UnitName, reference, StringComparison.OrdinalIgnoreCase))
                        return active[i].UnitName;
                }
                return reference;
            }
            m.PurchaseUnit = Remap(m.PurchaseUnit);
            m.SalesUnit = Remap(m.SalesUnit);
        }

        var u1 = active.ElementAtOrDefault(0);
        var u2 = active.ElementAtOrDefault(1);
        var u3 = active.ElementAtOrDefault(2);
        var u4 = active.ElementAtOrDefault(3);
        var u5 = active.ElementAtOrDefault(4);

        decimal Z(decimal? v) => v ?? 0m;

        m.Unit1 = u1?.UnitName ?? ""; m.Unit1Factor = Z(u1?.Factor); m.Unit1Barcode = SN(u1?.Barcode);
		m.Unit2 = u2?.UnitName ?? ""; m.Unit2Factor = Z(u2?.Factor); m.Unit2Barcode = SN(u2?.Barcode);
		m.Unit3 = u3?.UnitName ?? ""; m.Unit3Factor = Z(u3?.Factor); m.Unit3Barcode = SN(u3?.Barcode);
		m.Unit4 = u4?.UnitName ?? ""; m.Unit4Factor = Z(u4?.Factor); m.Unit4Barcode = SN(u4?.Barcode);
		m.Unit5 = u5?.UnitName ?? ""; m.Unit5Factor = Z(u5?.Factor); m.Unit5Barcode = SN(u5?.Barcode);
        m.DefaultUnit = m.Unit1;

        m.PriceList        = Z(u1?.PriceSale);
        m.PriceRetail      = Z(u1?.PriceRetail);
        m.PriceWholesale   = Z(u1?.PriceWholesale);
        m.PriceSpecial     = Z(u1?.PriceSpecial);
        m.PriceExport      = Z(u1?.PriceExport);
        m.PriceDistributor = Z(u1?.PriceDistributor);
        // PriceMin has no field on this card: it is preserved from the
        // loaded record via CloneSparse. (It was previously overwritten
        // with the constant 0 on every save — silent data loss.)
        m.UnitsJson = JsonSerializer.Serialize(active);

        // The section's Cost field (TxtCost, already collected above) is
        // authoritative for materials.cost. Unit 1's purchase price keeps
        // its own store (units_json) — it previously overwrote the Cost
        // field's value on every save, so the field never round-tripped
        // whenever the grid's purchase cell was filled.

        m.ReorderQty = D(TxtReorderQty.Text);
        m.SafetyStock = D(TxtSafetyStock.Text);
        m.DefaultWarehouse = SN(GetComboKey(CmbDefaultWarehouse));
        m.ShelfBin = SN(TxtShelfBin.Text);
        m.LeadTimeDays = I(TxtLeadTimeDays.Text);
        m.WeightNet = D(TxtWeightNet.Text);
        m.WeightGross = D(TxtWeightGross.Text);
        m.AllowNegative = ChkAllowNegative.IsChecked == true;
        m.TrackLocation = ChkTrackLocation.IsChecked == true;
        m.QualityCheckRequired = ChkQualityCheck.IsChecked == true;

        m.AccInventory = SN(TxtAccInventory.Text);
        m.AccSales = SN(TxtAccSales.Text);
        m.AccSalesReturn = SN(TxtAccSalesReturn.Text);
        m.AccCogs = SN(TxtAccCogs.Text);
        m.AccPurchase = SN(TxtAccPurchase.Text);
        m.AccPurchaseReturn = SN(TxtAccPurchaseReturn.Text);
        m.AccExpense = SN(TxtAccExpense.Text);
        m.AccWip = SN(TxtAccWip.Text);

        m.AllowSale = ChkAllowSale.IsChecked == true;
        m.AllowPurchase = ChkAllowPurchase.IsChecked == true;
        m.AllowReturn = ChkAllowReturn.IsChecked == true;
        m.SalesBlocked = ChkSalesBlocked.IsChecked == true;

        m.ImagePath = SN(TxtImagePath.Text);

        // Renumber attribute order by grid position (same treatment as the
        // unit rows' LineNo): rows added in the grid carry SortOrder 0 and
        // would otherwise jump to the top on reload, which orders by
        // sort_order.
        var attrs = _attrs.Where(a => !string.IsNullOrWhiteSpace(a.Key)).ToList();
        for (var i = 0; i < attrs.Count; i++) attrs[i].SortOrder = i + 1;
        m.Attributes = attrs;

        return m;
    }

    private static MatRepo.MatRec CloneSparse(MatRepo.MatRec src)
    {
        return new MatRepo.MatRec
        {
            Id = src.Id,
            ShortName = src.ShortName, SearchName = src.SearchName,
            OldCode = src.OldCode, CustomerCode = src.CustomerCode,
            ManufacturerCode = src.ManufacturerCode, HsCode = src.HsCode,
            SkuExternal = src.SkuExternal, PosName = src.PosName,
            SubCategory = src.SubCategory, Grade = src.Grade,
            Class1 = src.Class1, Class2 = src.Class2, Class3 = src.Class3,
            Class4 = src.Class4, Class5 = src.Class5,
            ProductLine = src.ProductLine,
            Season = src.Season, LifecycleStatus = src.LifecycleStatus,
            MakeOrBuy = src.MakeOrBuy, StockStage = src.StockStage,
            WeightUnit = src.WeightUnit, Volume = src.Volume, VolumeUnit = src.VolumeUnit,
            Length = src.Length, Width = src.Width, Height = src.Height, DimUnit = src.DimUnit,
            Area = src.Area, AreaUnit = src.AreaUnit,
            PackQty = src.PackQty, UnitsPerParcel = src.UnitsPerParcel,
            BrandOwner = src.BrandOwner, WarrantyMonths = src.WarrantyMonths,
            CatalogueRef = src.CatalogueRef, WebUrl = src.WebUrl, Tags = src.Tags,
            PurchaseUnit = src.PurchaseUnit, SalesUnit = src.SalesUnit,
            StandardCost = src.StandardCost, LastPurchaseCost = src.LastPurchaseCost,
            AvgCost = src.AvgCost, CostCurrency = src.CostCurrency,
            OverheadPct = src.OverheadPct, LandedCost = src.LandedCost,
            LastPurchaseDate = src.LastPurchaseDate,
            PriceMin = src.PriceMin,
            PriceOnline = src.PriceOnline, MarginTargetPct = src.MarginTargetPct,
            DiscountMaxPct = src.DiscountMaxPct, AllowInvoiceDisc = src.AllowInvoiceDisc,
            LotSize = src.LotSize, OrderMultiple = src.OrderMultiple,
            EconomicOrderQty = src.EconomicOrderQty,
            ReplenishmentMethod = src.ReplenishmentMethod,
            AlertBeforeExpiryDays = src.AlertBeforeExpiryDays, HasLot = src.HasLot,
            TaxCode = src.TaxCode, TaxAccount = src.TaxAccount, TaxType = src.TaxType,
            IsZeroRated = src.IsZeroRated, CommissionPct = src.CommissionPct,
            BonusQty = src.BonusQty, BonusItemCode = src.BonusItemCode,
            MinSaleQty = src.MinSaleQty, MaxSaleQty = src.MaxSaleQty,
            ImagePath2 = src.ImagePath2, AttachmentPath = src.AttachmentPath,
            Description = src.Description,
            InternalNotes = src.InternalNotes, SpecSheet = src.SpecSheet,
            LabelText = src.LabelText, UnitsJson = src.UnitsJson,
            // QtyOnHand is stock-maintained and read-only in this window, but
            // MatRepo.Save binds it — omitting it here made every card save
            // overwrite materials.qty_on_hand with 0 (data loss).
            QtyOnHand = src.QtyOnHand,
            PricesJson = src.PricesJson, AttributesJson = src.AttributesJson,
            ExtraBarcodes = src.ExtraBarcodes?.ToList() ?? new(),
            PriceLines = src.PriceLines?.ToList() ?? new(),
            Suppliers = src.Suppliers?.ToList() ?? new()
        };
    }

    private string? GetSelectedItemsGroupCode() => _selectedItemsGroupCode;

    private static string? GetComboKey(ComboBox? combo)
    {
        if (combo == null) return null;
        if (combo.SelectedItem is MatComboOption option) return option.Key;
        if (combo.SelectedItem is MatCategoryOption categoryOption) return categoryOption.Key;
        if (combo.SelectedItem != null)
        {
            var selected = combo.SelectedItem.ToString();
            return string.IsNullOrWhiteSpace(selected) ? null : ExtractCode(selected);
        }
        return string.IsNullOrWhiteSpace(combo.Text) ? null : ExtractCode(combo.Text);
    }

    private static void SetCombo(ComboBox? combo, string? value)
    {
        if (combo == null) return;
        if (string.IsNullOrWhiteSpace(value)) { combo.SelectedIndex = -1; combo.Text = ""; return; }

        var key = value.Trim();
        var match = combo.Items.Cast<object>().FirstOrDefault(item =>
        {
            if (item is MatComboOption option)
                return string.Equals(option.Key, key, StringComparison.OrdinalIgnoreCase);
            if (item is MatCategoryOption cat)
                return string.Equals(cat.Key, key, StringComparison.OrdinalIgnoreCase);
            return string.Equals(item?.ToString(), key, StringComparison.OrdinalIgnoreCase);
        });

        if (match != null) { combo.SelectedItem = match; return; }

        // Stored-value fallback (same pattern as InitCategories/InitItemsGroups):
        // a value outside the built-in option list — e.g. a currency, status
        // or color written by an import or another module — must still
        // display and round-trip. On a non-editable combo the old behavior
        // (SelectedIndex=-1 + Text) showed nothing and Collect then saved
        // null, silently clearing the stored value on every save.
        if (combo.ItemsSource is IEnumerable<object> current
            && current.All(i => i is MatComboOption))
        {
            var options = current.Cast<MatComboOption>().ToList();
            var fallback = new MatComboOption(key, key);
            options.Add(fallback);
            combo.ItemsSource = options;
            combo.SelectedItem = fallback;
            return;
        }

        combo.SelectedIndex = -1;
        combo.Text = key;
    }

    private static string? ExtractCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var value = text.Trim();
        var index = value.IndexOf(" -", StringComparison.Ordinal);
        return index > 0 ? value[..index].Trim() : value;
    }

    // ================================================================
    //  Edit mode
    // ================================================================
    private void SetEditMode(bool editing)
    {
        _isEditing = editing;
        var readOnly = !editing;

        foreach (var tb in FindVisualChildren<TextBox>(this))
        {
            if (tb.Name == "TxtQtyOnHand") { tb.IsReadOnly = true; continue; }
            if (tb.Name == "TxtCode" && !_isNew) { tb.IsReadOnly = true; continue; }
            if (tb.Name == "TxtGoto") { tb.IsReadOnly = false; continue; }
            if (tb.Name == "TxtItemNo") { tb.IsReadOnly = false; continue; }
            tb.IsReadOnly = readOnly;
        }

        foreach (var cb in FindVisualChildren<ComboBox>(this))
            cb.IsEnabled = editing;

        foreach (var ck in FindVisualChildren<CheckBox>(this))
            ck.IsEnabled = editing;

        DgUnits.IsReadOnly = readOnly;
        DgAttributes.IsReadOnly = readOnly;

        BtnSave.IsEnabled = editing;
        BtnUnitAdd.IsEnabled = editing;
        BtnUnitRemove.IsEnabled = editing;
        BtnCancel.IsEnabled = editing;
        BtnEdit.IsEnabled = !editing && _currentId != 0;
        BtnDelete.IsEnabled = !editing && _currentId != 0;
        BtnNew.IsEnabled = !editing;
        _editSnapshot = editing ? CaptureEditState() : null;
    }

    private string CaptureEditState()
    {
        var state = new StringBuilder();
        foreach (var tb in FindVisualChildren<TextBox>(this))
        {
            if (tb.Name is "TxtItemNo" or "TxtGoto") continue;
            if (FindAncestor<DataGrid>(tb) != null) continue;
            state.Append("T:").Append(tb.Name).Append('=').Append(tb.Text).Append('\n');
        }
        foreach (var cb in FindVisualChildren<ComboBox>(this))
        {
            if (FindAncestor<DataGrid>(cb) != null) continue;
            state.Append("C:").Append(cb.Name).Append('=')
                .Append(GetComboKey(cb) ?? cb.Text).Append('\n');
        }
        foreach (var ck in FindVisualChildren<CheckBox>(this))
        {
            if (FindAncestor<DataGrid>(ck) != null) continue;
            state.Append("K:").Append(ck.Name).Append('=')
                .Append(ck.IsChecked).Append('\n');
        }
        foreach (var unit in _units.Where(u => u.HasContent))
        {
            state.Append("U:").Append(unit.UnitName).Append('|')
                .Append(unit.Factor?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.PriceSale?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.PricePurchase?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.PriceWholesale?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.PriceRetail?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.PriceSpecial?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.PriceExport?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.PriceDistributor?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.Barcode).Append('\n');
        }
        foreach (var attr in _attrs)
            state.Append("A:").Append(attr.Group).Append('|').Append(attr.Key)
                .Append('|').Append(attr.Value).Append('\n');
        return state.ToString();
    }

    private void AddUnit_Click(object sender, RoutedEventArgs e)
    {
        if (!_isEditing) return;
        DgUnits.CommitEdit(DataGridEditingUnit.Cell, true);
        DgUnits.CommitEdit(DataGridEditingUnit.Row, true);

        var row = new MatUnitRow { LineNo = _units.Count + 1 };
        _units.Add(row);
        DgUnits.SelectedItem = row;
        DgUnits.ScrollIntoView(row);

        if (DgUnits.Columns.Count > 1)
            BeginUnitCellEdit(row, DgUnits.Columns[1], selectAll: false);
    }

    private void RemoveUnit_Click(object sender, RoutedEventArgs e)
    {
        if (!_isEditing || DgUnits.SelectedItem is not MatUnitRow selected) return;
        DgUnits.CommitEdit(DataGridEditingUnit.Cell, true);
        DgUnits.CommitEdit(DataGridEditingUnit.Row, true);
        _units.Remove(selected);
        RenumberUnits();
    }

    // ================================================================
    //  Commands
    // ================================================================
    private void New_Click(object sender, RoutedEventArgs e)
    {
        _isNew = true;
        _index = _cache.Count;
        _currentId = 0;
        _loaded = null;
        ClearForm();
        // Options -> Display: card code increment after add. When
        // off, the code stays blank for manual entry.
        if (!ShouTech.App.Configuration.UsrPref.Load().CardCodeIncrement)
        {
            TxtCode.Clear();
            TxtCode.IsReadOnly = false;
            SetEditMode(true);
            UpdateNav();
            ShowSection(0);
            TxtName.Focus();
            return;
        }
        try
        {
            var categoryCode = GetComboKey(CmbCategory)?.Trim() ?? string.Empty;
            TxtCode.Text = ToWesternDigits(
                string.IsNullOrWhiteSpace(categoryCode)
                    ? MatRepo.PreviewCode()
                    : MatRepo.PreviewCodeForCategory(categoryCode));
        }
        catch (Exception exL1320)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1320, "MatCard.xaml.New_Click");
            TxtCode.Clear();
            SetEditMode(false);
            UpdateNav();
            MessageBox.Show(this,
                L("MatCard.ErrNumberGeneration", "A new material number could not be generated. Check the company database and numbering configuration, then try again."),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        TxtCode.IsReadOnly = false;
        // Owner 2026-12-10: New clears ALL fields and grid cells,
        // including the barcode cells - nothing is pre-filled.
        SetEditMode(true);
        UpdateNav();
        ShowSection(0);
        TxtName.Focus();
    }

    private void Category_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_isNew || !_isEditing
            || !ShouTech.App.Configuration.UsrPref.Load().CardCodeIncrement)
            return;

        try
        {
            var categoryCode = GetComboKey(CmbCategory)?.Trim() ?? string.Empty;
            TxtCode.Text = ToWesternDigits(
                string.IsNullOrWhiteSpace(categoryCode)
                    ? MatRepo.PreviewCode()
                    : MatRepo.PreviewCodeForCategory(categoryCode));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.Category_SelectionChanged");
            TxtCode.Clear();
            MessageBox.Show(this,
                L("MatCard.ErrNumberGeneration", "A new material number could not be generated. Check the company database and numbering configuration, then try again."),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_currentId == 0) return;
        SetEditMode(true);
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        if (_isNew)
        {
            // Discard the unsaved draft and refresh the non-consuming preview.
            New_Click(this, new RoutedEventArgs());
            return;
        }
        LoadCurrent();
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!_isEditing) return;

        if (string.IsNullOrWhiteSpace(TxtCode.Text) ||
            string.IsNullOrWhiteSpace(TxtName.Text))
        {
            MessageBox.Show(this,
                L("MatCard.ErrRequired", "Code and name are required."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        // Invalid numbers must stop the save, not silently become 0.
        foreach (var (box, labelKey) in new[]
        {
            (TxtMinQty, "MatCard.MinQty"), (TxtMaxQty, "MatCard.MaxQty"),
            (TxtCost, "MatCard.Cost"), (TxtTaxRate, "MatCard.TaxRate"),
            (TxtReorderQty, "MatCard.ReorderQty"), (TxtSafetyStock, "MatCard.SafetyStock"),
            (TxtWeightNet, "MatCard.WeightNet"), (TxtWeightGross, "MatCard.WeightGross")
        })
        {
            var text = box.Text?.Trim();
            if (!string.IsNullOrEmpty(text)
                && !decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out _)
                && !decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out _))
            {
                MessageBox.Show(this, L("MatCard.ErrInvalidNumber", "Enter a valid number."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                box.Focus();
                return;
            }
        }
        foreach (var box in new[] { TxtShelfLifeDays, TxtLeadTimeDays })
        {
            var text = box.Text?.Trim();
            if (!string.IsNullOrEmpty(text) && !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                MessageBox.Show(this, L("MatCard.ErrInvalidNumber", "Enter a valid number."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                box.Focus();
                return;
            }
        }

        try
        {
            if (!TryCommitGridEdits()) return;

            var record = Collect();
            var saved = MatRepo.Save(record, _isNew);
            // Mark the record persisted before the membership transaction. If that
            // transaction fails, retrying Save must update this record, not duplicate it.
            _isNew = false;
            _currentId = saved.Id;
            var savedUnitNames = string.IsNullOrWhiteSpace(record.UnitsJson)
                ? new[] { record.Unit1, record.Unit2, record.Unit3, record.Unit4, record.Unit5 }
                : (JsonSerializer.Deserialize<List<MatUnitRow>>(record.UnitsJson) ?? new())
                    .Select(unit => unit.UnitName)
                    .ToArray();
            MatRepo.EnsureUnitNames(savedUnitNames);

            _isNew = false;
            _currentId = saved.Id;
            ReloadCache();
            InitUnitSuggestions();

            // After a successful save, immediately prepare the next new card.
            // The committed code is permanent; the next displayed code is only
            // a preview and is not consumed unless another save succeeds.
            New_Click(this, new RoutedEventArgs());

            MessageBox.Show(this,
                L("MatCard.Saved", "Saved successfully."),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.Save_Click");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool TryCommitGridEdits()
    {
        if (DgUnits.CommitEdit(DataGridEditingUnit.Cell, true)
            && DgUnits.CommitEdit(DataGridEditingUnit.Row, true)
            && DgAttributes.CommitEdit(DataGridEditingUnit.Cell, true)
            && DgAttributes.CommitEdit(DataGridEditingUnit.Row, true))
            return true;

        MessageBox.Show(this,
            L("MatCard.ErrGridValidation", "Please correct the invalid table values before saving."),
            Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void ExcelExport_Click(object sender, RoutedEventArgs e)
    {
        // Invalid numbers must stop the save, not silently become 0.
        foreach (var (box, labelKey) in new[]
        {
            (TxtMinQty, "MatCard.MinQty"), (TxtMaxQty, "MatCard.MaxQty"),
            (TxtCost, "MatCard.Cost"), (TxtTaxRate, "MatCard.TaxRate"),
            (TxtReorderQty, "MatCard.ReorderQty"), (TxtSafetyStock, "MatCard.SafetyStock"),
            (TxtWeightNet, "MatCard.WeightNet"), (TxtWeightGross, "MatCard.WeightGross")
        })
        {
            var text = box.Text?.Trim();
            if (!string.IsNullOrEmpty(text)
                && !decimal.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out _)
                && !decimal.TryParse(text, NumberStyles.Any, CultureInfo.CurrentCulture, out _))
            {
                MessageBox.Show(this, L("MatCard.ErrInvalidNumber", "Enter a valid number."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                box.Focus();
                return;
            }
        }
        foreach (var box in new[] { TxtShelfLifeDays, TxtLeadTimeDays })
        {
            var text = box.Text?.Trim();
            if (!string.IsNullOrEmpty(text) && !int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                MessageBox.Show(this, L("MatCard.ErrInvalidNumber", "Enter a valid number."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                box.Focus();
                return;
            }
        }

        try
        {
            if (!TryCommitGridEdits()) return;

            var record = Collect();
            var dialog = new SaveFileDialog
            {
                Title = "Export Material Card",
                Filter = "Excel Workbook (.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                AddExtension = true,
                FileName = string.IsNullOrWhiteSpace(record.Code) ? "Material.xlsx" : record.Code + ".xlsx"
            };

            if (dialog.ShowDialog(this) != true) return;
            MaterialExcelExchange.Export(dialog.FileName, record);
        }
        catch (Exception ex) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.ExcelExport_Click"); MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void ExcelImport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dialog = new OpenFileDialog
            {
                Title = "Import Material Card",
                Filter = "Excel Workbook (.xlsx)|*.xlsx",
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true) return;

            var imported = MaterialExcelExchange.Import(dialog.FileName);
            if (imported == null)
            {
                MessageBox.Show(this, "The workbook does not contain a valid ShouTech Material Card map.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var existing = imported.Id > 0 ? MatRepo.LoadById(imported.Id, true) : null;
            if (existing == null && !string.IsNullOrWhiteSpace(imported.Code))
                existing = MatRepo.LoadAll().FirstOrDefault(x => string.Equals(x.Code, imported.Code, StringComparison.OrdinalIgnoreCase));

            imported.Id = existing?.Id ?? 0;
            _currentId = imported.Id;
            _isNew = existing == null;
            _loaded = imported;

            // Bind the imported record itself: LoadCurrent would rebind
            // the stored record and discard the import.
            BindToUi(imported);
            _index = existing == null
                ? _cache.Count
                : Math.Max(0, _cache.FindIndex(x => x.Id == existing.Id));
            SetEditMode(true);
            UpdateNav();
            UpdateStatusBar();

            MessageBox.Show(this,
                _isNew
                    ? "Material imported into the form. Review it and click Save to create the material."
                    : "Material imported into the form. Review the changes and click Save to update the material.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.ExcelImport_Click"); MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_currentId == 0) return;

        if (!DlgSvc.ConfirmDestructive(this, L("MatCard.ConfirmDelete", "Delete or disable this material?"), Title))
            return;

        try
        {
            MatRepo.SoftDelete(_currentId);
            ReloadCache();
            if (_cache.Count == 0)
                New_Click(this, new RoutedEventArgs());
            else { _index = Math.Min(_index, _cache.Count - 1); LoadCurrent(); }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.Delete_Click");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Navigation while editing would silently discard the
    /// unsaved card: ask first. A freshly opened blank new card has
    /// no unsaved work, so its arrows move without a prompt.</summary>
    private bool ConfirmDiscardEdits()
    {
        if (!_isEditing)
            return true;
        if (_editSnapshot != null
            && string.Equals(_editSnapshot, CaptureEditState(), StringComparison.Ordinal))
            return true;
        return DlgSvc.ConfirmDestructive(this, L("MatCard.ConfirmDiscard", "Discard the unsaved changes to this material?"), Title, "Common.Discard", "Discard");
    }

    internal static int ResolveNavigationTarget(int currentIndex, int recordCount, int offset)
        => BaseWin.ResolveSerialNavigationTarget(currentIndex, recordCount, offset);

    private bool NavigateToIndex(int targetIndex)
    {
        if (targetIndex < 0 || targetIndex >= _cache.Count) return false;
        if (!_isNew && targetIndex == _index)
        {
            UpdateNav();
            return true;
        }
        if (!ConfirmDiscardEdits())
        {
            UpdateNav();
            return false;
        }
        _index = targetIndex;
        LoadCurrent();
        return !_isNew && _index == targetIndex;
    }

    private void NavigateBy(int offset)
    {
        RefreshNavigationCache();
        NavigateToIndex(ResolveNavigationTarget(_index, _cache.Count, offset));
    }

    private void NavFirst_Click(object sender, RoutedEventArgs e) => NavigateBy(int.MinValue);

    private void NavPrev_Click(object sender, RoutedEventArgs e) => NavigateBy(-1);

    private void NavPrevTen_Click(object sender, RoutedEventArgs e) => NavigateBy(-10);

    private void NavNext_Click(object sender, RoutedEventArgs e) => NavigateBy(1);

    private void NavNextTen_Click(object sender, RoutedEventArgs e) => NavigateBy(10);

    private void NavLast_Click(object sender, RoutedEventArgs e) => NavigateBy(int.MaxValue);

    // ================================================================
    //  Quick navigation
    // ================================================================
    private void Goto_Click(object sender, RoutedEventArgs e)
    {
        NavigateToQuery(TxtGoto.Text);
    }

    private void TxtGoto_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateToQuery(TxtGoto.Text);
            e.Handled = true;
        }
    }

    private void NavigateToQuery(string? query)
	{
		if (!ConfirmDiscardEdits()) return;
		var q = (query ?? "").Trim();
		if (q.Length == 0) return;

		// Try direct match on Code first
		var idx = _cache.FindIndex(x =>
			string.Equals(x.Code, q, StringComparison.OrdinalIgnoreCase));
		if (idx >= 0)
		{
			_index = idx;
			LoadCurrent();
			TxtCode.Focus();
			return;
		}

		// Otherwise open the search window
		var items = _cache.Select(m =>
		{
			string code     = m.Code         ?? "";
			string name     = m.Name       ?? "";
			string group    = m.GroupCode    ?? "";
			string gtin     = m.Gtin         ?? "";
			string altCode  = m.AltCode      ?? "";
			string supplier = m.SupplierCode ?? "";

			return new SerWinItem
			{
				Payload    = m,
				Id         = m.Id,
				SearchText = string.Join(" ", code, name, group, gtin, altCode, supplier),
				Values = new Dictionary<string, object?>
				{
					["Code"]   = m.Code     ?? "",
					["Name"]   = m.Name   ?? "",
					["Group"]  = m.GroupCode ?? "",
					["Status"] = m.Status   ?? ""
				}
			};
		}).ToList();

		var cols = new List<SerWinColumn>          // <-- was SerWinCol
		{
			new() { Key = "Code",   Header = L("MatCard.Code",        "Code"),   Width = 90 },
			new() { Key = "Name",   Header = L("MatCard.Name",        "Name"),   Fill = true },
			new() { Key = "Group",  Header = L("MatCard.Group",       "Group"),  Width = 90 },
			new() { Key = "Status", Header = L("MatCard.StatusLabel", "Status"), Width = 80 }
		};

		var picked = SerWin.Pick(
			owner: this,
			title: L("Inventory.SearchMaterial", "Search Material"),
			items: items,
			columns: cols,
			initialQuery: q);

		if (picked?.Payload is not MatRepo.MatRec mat) return;

		idx = _cache.FindIndex(x => x.Id == mat.Id);
		if (idx >= 0)
		{
			_index = idx;
			LoadCurrent();
			TxtCode.Focus();
		}
	}

    // ================================================================
    //  Color VisuId
    // ================================================================
    private void Color_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // The selected color is persisted with the material record on save
        // (see Collect); no live UI side effects are required here.
    }

    // ================================================================
    //  Status bar (company + user)
    // ================================================================
    private void UpdateStatusBar()
    {
        try
        {
            var company = GetCurrentCompanyName();
            var user = GetCurrentUsername();

            if (TxtStatusCompany != null)
                TxtStatusCompany.Text = string.IsNullOrWhiteSpace(company) ? "\u2014" : company;
            if (TxtStatusUser != null)
                TxtStatusUser.Text = string.IsNullOrWhiteSpace(user) ? "\u2014" : user;
        }
        catch (Exception exL1609)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1609, "MatCard.xaml.UpdateStatusBar");
        }
    }

    private static string GetCurrentCompanyName()
    {
        try
        {
            var t = typeof(AppState);
            foreach (var name in new[] { "CurrentCompanyName", "CompanyName" })
            {
                var p = t.GetProperty(name,
                    System.Reflection.BindingFlags.Public |
                    System.Reflection.BindingFlags.Static);
                if (p != null)
                {
                    var v = p.GetValue(null)?.ToString();
                    if (!string.IsNullOrWhiteSpace(v)) return v!;
                }
            }
        }
        catch (Exception exL1629)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1629, "MatCard.xaml.GetCurrentCompanyName");
        }
        return AppState.CurrentCompanyCode ?? "";
    }

    private static string GetCurrentUsername()
    {
        try
        {
            // AppState.CurrentUser is a UserInfo OBJECT: stringifying it
            // renders the type name ("...Services.UserInfo") into the
            // status bar. Read the display name off the object instead —
            // the same value ShellContext.CurrentUserName exposes.
            var user = AppState.CurrentUser;
            if (user != null)
            {
                if (!string.IsNullOrWhiteSpace(user.FullName)) return user.FullName;
                if (!string.IsNullOrWhiteSpace(user.Username)) return user.Username;
            }
        }
        catch (Exception exL1654)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1654, "MatCard.xaml.GetCurrentUsername");
        }
        return "";
    }

    // ================================================================
    //  Image
    // ================================================================
    private void BrowseImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif|All|*.*"
        };

        if (dialog.ShowDialog(this) == true)
        {
            TxtImagePath.Text = dialog.FileName;
            LoadImage(dialog.FileName);
        }
    }

    private void LoadImage(string? path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            {
                ImgPreview.Source = null;
                return;
            }

            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.UriSource = new Uri(path);
            bitmap.EndInit();
            ImgPreview.Source = bitmap;
        }
        catch (Exception exL1692)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1692, "MatCard.xaml.LoadImage");
            ImgPreview.Source = null;
        }
    }

    // ================================================================
    //  Print barcode
    // ================================================================
    private void PrintBarcode_Click(object sender, RoutedEventArgs e)
    {
        if (_isEditing)
        {
            DgUnits.CommitEdit(DataGridEditingUnit.Cell, true);
            DgUnits.CommitEdit(DataGridEditingUnit.Row, true);
        }

        var code = _units.FirstOrDefault(u => !string.IsNullOrWhiteSpace(u.Barcode))?.Barcode;
        if (string.IsNullOrWhiteSpace(code)) code = TxtGtin.Text;
        if (string.IsNullOrWhiteSpace(code)) code = TxtCode.Text;
        code = code?.Trim() ?? "";

        if (string.IsNullOrWhiteSpace(code))
        {
            MessageBox.Show(this,
                L("MatCard.NoBarcode", "No barcode or code available to print."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var name = TxtName.Text.Trim();

        var price = _units.FirstOrDefault(u => u.PriceSale is > 0)?.PriceSale;
        var currency = GetComboKey(CmbPriceCurrency);

        var printed = ShouTech.App.Common.BarcodeLabelPrinter.Print(
            this,
            L("MatCard.BarcodePrint", "Print barcode") + " - " + code,
            name,
            code,
            ShouTech.App.Common.BarcodeLabelPrinter.FormatPrice(price, currency));

        if (printed)
        {
            MessageBox.Show(this,
                L("MatCard.BarcodePrinted", "The barcode label was sent to the printer."),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    // ================================================================
    //  Close
    // ================================================================
    private void Close_Click(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void ApplyLocalizedText()
    {
        RefreshLocalizedTexts();
    }

}
// ====================================================================
//  MaterialExcelExchange
//  Real .xlsx round-trip for one material card: a minimal OpenXML
//  workbook (zip + worksheet XML, inline strings) holding one
//  "Field | Value" row per scalar MatRec property. No external
//  spreadsheet library is needed; Excel/LibreOffice open the file
//  natively, and Import reads the same map back (inline strings,
//  shared strings, or plain values).
// ====================================================================
internal static class MaterialExcelExchange
{
    private const string SheetName = "Material";

    public static void Export(string path, MatRepo.MatRec record)
    {
        var rows = new System.Text.StringBuilder();
        var row = 1;
        void AddRow(string field, string value)
        {
            rows.Append(CultureInfo.InvariantCulture, $"<row r=\"{row}\"><c r=\"A{row}\" t=\"inlineStr\"><is><t>{Escape(field)}</t></is></c><c r=\"B{row}\" t=\"inlineStr\"><is><t>{Escape(value)}</t></is></c></row>");
            row++;
        }
        AddRow("ShouTechMaterialCard", "1");
        foreach (var prop in typeof(MatRepo.MatRec).GetProperties())
        {
            if (!prop.CanRead || !prop.CanWrite) continue;
            var value = prop.GetValue(record);
            AddRow(prop.Name, value switch
            {
                null => string.Empty,
                bool b => b ? "1" : "0",
                IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
                _ => value.ToString() ?? string.Empty
            });
        }
        var sheet = "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>"
            + rows + "</sheetData></worksheet>";
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Create);
        void AddEntry(string name, string content)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), new System.Text.UTF8Encoding(false));
            writer.Write(content);
        }
        AddEntry("[Content_Types].xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\">"
            + "<Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/>"
            + "<Default Extension=\"xml\" ContentType=\"application/xml\"/>"
            + "<Override PartName=\"/xl/workbook.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml\"/>"
            + "<Override PartName=\"/xl/worksheets/sheet1.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/></Types>");
        AddEntry("_rels/.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"xl/workbook.xml\"/></Relationships>");
        AddEntry("xl/workbook.xml",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">"
            + $"<sheets><sheet name=\"{SheetName}\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
        AddEntry("xl/_rels/workbook.xml.rels",
            "<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>"
            + "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\">"
            + "<Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
        AddEntry("xl/worksheets/sheet1.xml", sheet);
    }

    public static MatRepo.MatRec? Import(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);
        using var zip = new System.IO.Compression.ZipArchive(stream, System.IO.Compression.ZipArchiveMode.Read);
        var sheetEntry = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? throw new InvalidDataException("Workbook has no worksheet.");
        var shared = new List<string>();
        var sharedEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (sharedEntry is not null)
        {
            using var reader = new StreamReader(sharedEntry.Open());
            var doc = System.Xml.Linq.XDocument.Parse(reader.ReadToEnd());
            foreach (var si in doc.Descendants().Where(e => e.Name.LocalName == "si"))
                shared.Add(string.Concat(si.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value)));
        }
        string CellText(System.Xml.Linq.XElement cell)
        {
            var type = cell.Attribute("t")?.Value;
            if (type == "inlineStr")
                return string.Concat(cell.Descendants().Where(e => e.Name.LocalName == "t").Select(e => e.Value));
            var v = cell.Elements().FirstOrDefault(e => e.Name.LocalName == "v")?.Value ?? string.Empty;
            return type == "s" && int.TryParse(v, out var idx) && idx >= 0 && idx < shared.Count ? shared[idx] : v;
        }
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using (var reader = new StreamReader(sheetEntry.Open()))
        {
            var doc = System.Xml.Linq.XDocument.Parse(reader.ReadToEnd());
            foreach (var rowEl in doc.Descendants().Where(e => e.Name.LocalName == "row"))
            {
                var cells = rowEl.Elements().Where(e => e.Name.LocalName == "c").ToList();
                if (cells.Count >= 2)
                    map[CellText(cells[0])] = CellText(cells[1]);
            }
        }
        if (!map.ContainsKey("ShouTechMaterialCard"))
            return null;
        var record = new MatRepo.MatRec();
        foreach (var prop in typeof(MatRepo.MatRec).GetProperties())
        {
            if (!prop.CanWrite || !map.TryGetValue(prop.Name, out var raw))
                continue;
            var target = Nullable.GetUnderlyingType(prop.PropertyType) ?? prop.PropertyType;
            object? converted = target switch
            {
                _ when target == typeof(string) => raw,
                _ when target == typeof(bool) => raw is "1" or "true" or "True",
                _ when target == typeof(decimal) => decimal.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : 0m,
                _ when target == typeof(int) => int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : 0,
                _ when target == typeof(long) => long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l) ? l : 0L,
                _ when target == typeof(double) => double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var db) ? db : 0d,
                _ => null
            };
            if (converted is not null || target == typeof(string))
                prop.SetValue(record, converted);
        }
        return record;
    }

    private static string Escape(string value) => System.Security.SecurityElement.Escape(value) ?? string.Empty;
}
