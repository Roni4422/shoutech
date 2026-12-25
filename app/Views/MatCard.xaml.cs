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
using ShouTech.App.Interaction;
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
    // Price types only (Man 2026-12-24): sale, purchase, cost,
    // half-wholesale, wholesale, special. Average sale, last
    // sale to customer and last purchase from supplier are
    // history-derived; distributor/supplier and retail/work/
    // export/online/minimum/approved are deleted everywhere.
    private decimal? _priceSale, _pricePurchase, _priceWholesale, _priceHalfWholesale,
        _priceSpecial, _priceCost;
    private string _barcode = "";
    private string _defaultUse = "";
    private List<MatComboOption> _defaultUseOptions = DefaultUseOptionList();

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

    public decimal? PriceHalfWholesale
    {
        get => _priceHalfWholesale;
        set { if (_priceHalfWholesale == value) return; _priceHalfWholesale = value; Notify(nameof(PriceHalfWholesale)); }
    }


    public decimal? PriceSpecial
    {
        get => _priceSpecial;
        set { if (_priceSpecial == value) return; _priceSpecial = value; Notify(nameof(PriceSpecial)); }
    }



    // Cost/supplier: real per-unit fields, persisted in
    // units_json; unit 1 also mirrors to the items.price_*
    // columns. Empty/zero = not set (resolver falls back:
    // cost->avg/standard, supplier->last purchase).
    // Negatives clamp to empty: the columns CHECK >= 0.
    public decimal? PriceCost
    {
        get => _priceCost;
        set { var v = value is > 0 ? value : null; if (_priceCost == v) return; _priceCost = v; Notify(nameof(PriceCost)); }
    }




    public string Barcode
    {
        get => _barcode;
        set { var v = value ?? ""; if (_barcode == v) return; _barcode = v; Notify(nameof(Barcode)); }
    }

    /// <summary>Phenix basic-unit marker (Man 2026-12-24,
    /// superseding the deleted Usage column): the column after
    /// Barcode chooses the basic sale/purchase unit shown first
    /// in invoices and POS — "Sale" (بيع), "Purchase" (شراء) or
    /// "Both" (بيع وشراء). EMPTY is the default unless the user
    /// sets it (piece = Sale, box = Purchase). Priority/default
    /// only, never exclusion: every unit stays selectable on
    /// both sides, and with no marker the existing
    /// sales/purchase/default-unit fallback applies unchanged.
    /// Persisted in units_json and mirrored to the
    /// unit1..unit5_default_use columns (migration 202).</summary>
    public string DefaultUse
    {
        get => _defaultUse;
        set
        {
            var v = NormalizeDefaultUse(value);
            if (_defaultUse == v) return;
            _defaultUse = v;
            Notify(nameof(DefaultUse));
            Notify(nameof(DefaultUseDisplay));
        }
    }

    /// <summary>Canonical stored keys are English; the Arabic
    /// labels and the exported "Sale and Purchase" wording are
    /// accepted on import and normalized to the key. Anything
    /// else (including empty) means no marker.</summary>
    public static string NormalizeDefaultUse(string? value) =>
        (value ?? "").Trim() switch
        {
            var v when string.Equals(v, "Sale", StringComparison.OrdinalIgnoreCase)
                || v == "بيع" => "Sale",
            var v when string.Equals(v, "Purchase", StringComparison.OrdinalIgnoreCase)
                || v == "شراء" => "Purchase",
            var v when string.Equals(v, "Both", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "Sale and Purchase", StringComparison.OrdinalIgnoreCase)
                || string.Equals(v, "Sale+Purchase", StringComparison.OrdinalIgnoreCase)
                || v == "بيع وشراء" => "Both",
            _ => ""
        };

    /// <summary>Search-cell display for the basic-unit marker
    /// (Man 2026-12-25, no combo in tables): shows the localized
    /// label; typing part of Sale/Purchase/Sale and Purchase
    /// (or the Arabic labels) resolves to the stored key.
    /// Partial text while typing never clears the marker.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string DefaultUseDisplay
    {
        get => _defaultUseOptions
            .FirstOrDefault(o => o.Key == _defaultUse)?.Display ?? _defaultUse;
        set
        {
            var typed = (value ?? "").Trim();
            if (typed.Length == 0)
            {
                DefaultUse = "";
                return;
            }
            var exact = NormalizeDefaultUse(typed);
            if (exact.Length > 0)
            {
                DefaultUse = exact;
                return;
            }
            var resolution = LookupSearch.Resolve(
                _defaultUseOptions.Where(o => o.Key.Length > 0),
                typed, o => o.Display, o => o.Key);
            if (resolution.Match is { } match)
                DefaultUse = match.Key;
        }
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public List<MatComboOption> DefaultUseOptions
    {
        get => _defaultUseOptions;
        set
        {
            _defaultUseOptions = value;
            Notify(nameof(DefaultUseOptions));
            Notify(nameof(DefaultUseDisplay));
        }
    }

    public static List<MatComboOption> DefaultUseOptionList() => new()
    {
        new("", ""), new("Sale", "Sale"),
        new("Purchase", "Purchase"), new("Both", "Sale and Purchase")
    };

    /// <summary>The marked basic unit for one document side, or
    /// null when no unit is marked (caller then uses the
    /// existing fallback). An exact-side marker wins over a
    /// "Both" marker; row order breaks any remaining tie, so
    /// imported duplicates still resolve deterministically.</summary>
    public static string? MarkedDefaultUnit(
        System.Collections.Generic.IEnumerable<MatUnitRow> rows, bool salesSide)
    {
        var exact = salesSide ? "Sale" : "Purchase";
        string? both = null;
        foreach (var row in rows)
        {
            if (string.IsNullOrWhiteSpace(row.UnitName)) continue;
            if (row.DefaultUse == exact) return row.UnitName.Trim();
            if (row.DefaultUse == "Both" && both is null)
                both = row.UnitName.Trim();
        }
        return both;
    }

    private string? _markColor;
    /// <summary>Audit mark colour key (Man 2026-12-24); rides
    /// units_json with the unit row and persists on card save.</summary>
    public string? MarkColor
    {
        get => _markColor;
        set { if (_markColor == value) return; _markColor = value; Notify(nameof(MarkColor)); }
    }

    /// <summary>Man 2026-12-23 units rule: at least one unit is
    /// mandatory; unit name required; the FIRST unit equivalent
    /// defaults to 1 when not entered; every other unit equivalent
    /// is mandatory positive. Returns an error key or null, and
    /// applies the first-unit default in place. Units unlimited.</summary>
    public static string? ValidateUnits(
        System.Collections.Generic.IReadOnlyList<MatUnitRow> rows)
    {
        var active = rows.Where(u => u.HasContent).ToList();
        if (active.Count == 0 || active.All(u => string.IsNullOrWhiteSpace(u.UnitName)))
            return "MatCard.ErrNoUnit";
        if (active.Any(u => string.IsNullOrWhiteSpace(u.UnitName)))
            return "MatCard.ErrUnitName";
        if (!(active[0].Factor > 0)) active[0].Factor = 1m;
        if (active.Skip(1).Any(u => !(u.Factor > 0)))
            return "MatCard.ErrUnitEquivalent";
        // One basic unit per side (Man 2026-12-24): at most one
        // unit may carry the sale marker (Sale or Both) and at
        // most one the purchase marker (Purchase or Both), so
        // the invoice/POS default is never ambiguous.
        if (active.Count(u => u.DefaultUse is "Sale" or "Both") > 1
            || active.Count(u => u.DefaultUse is "Purchase" or "Both") > 1)
            return "MatCard.ErrDefaultUseDuplicate";
        return null;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasContent =>
        !string.IsNullOrWhiteSpace(UnitName)
        || Factor.HasValue
        || PriceSale.HasValue || PricePurchase.HasValue || PriceWholesale.HasValue
        || PriceHalfWholesale.HasValue || PriceSpecial.HasValue
        || PriceCost.HasValue
        || !string.IsNullOrWhiteSpace(Barcode)
        || DefaultUse.Length > 0;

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

public sealed class MatClassOption
{
    public MatClassOption(string key, string display, string code = "", string name = "", string nameEn = "")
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
//  MatCard - Item Card window
// ====================================================================
public partial class MatCard : BaseWin, IInfoContextProvider
{
    protected override string? ScheduleTintName => "Amber";

    // ---------- State ----------
    private readonly ObservableCollection<MatUnitRow> _units = new();
    private readonly ObservableCollection<MatAttrRow> _attrs = new();
    private List<MatRepo.MatRec> _cache = new();
    private List<MatClassOption> _classOptions = new();
    private List<MatComboOption> _groupOptions = new();
    private HashSet<string> _activeGroupCodes = new(StringComparer.OrdinalIgnoreCase);
    private string? _selectedGroupCode;
    private List<string> _unitSuggestions = new();
    private int _index = -1;
    private bool _isNew;
    private bool _isEditing;
    private byte[]? _pendingImageData;
    private string? _pendingImageMime;
    // >0 while code (not the user) sets the class combo: binding a
    // saved item or presetting a new one's class must never fire
    // the renumber-per-class question.
    private int _classPromptSuppress;
    private long _currentId;
    private MatRepo.MatRec? _loaded;
    private string? _editSnapshot;

    // Global Information Window provider (INFO_WINDOW_STUDY): the
    // card's loaded item.
    public InfoRef? CurrentInfoRef
        => _currentId != 0 ? new InfoRef(InfoKind.Item, Id: _currentId) : null;

    public InfoContext? CurrentInfoContext => null;

    private static readonly Regex NumericInputRegex =
        new(@"^[0-9]*\.?[0-9]*$", RegexOptions.Compiled);

    private const int UnitWorkspaceRows = 8; // visible open rows; unlimited, blank row follows (owner 2026-12-23)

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

        // Price types only (Man 2026-12-24).
        var numericPaths = new[]
        {
            "Factor", "PriceSale", "PricePurchase", "PriceCost",
            "PriceHalfWholesale", "PriceWholesale", "PriceSpecial",
                    };

        if (!numericPaths.Contains(path)) return;

        if (!NumericInputRegex.IsMatch(e.Text))
            e.Handled = true;
    }

    private new static T? FindAncestor<T>(DependencyObject? child) where T : DependencyObject
    {
        while (child != null)
        {
            if (child is T t) return t;
            child = WpfTree.ParentOf(child);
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
            typed => Task.FromResult(FetchTypedItemNumber(typed)),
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
            GridEngine.ApplyStandard(DgUnits);
            GridEngine.ApplyStandard(DgAttributes);
            DgUnits.ItemsSource = _units;
            // Header right-click (Man 2026-12-24): unit + equivalent
            // mandatory in the column checkbox list, as in Table
            // Properties; every other unit column optional.
            if (DgUnits.Columns.Count > 2)
            {
                DataGridTableBehavior.SetColumnMandatory(DgUnits.Columns[1], true);
                DataGridTableBehavior.SetColumnMandatory(DgUnits.Columns[2], true);
            }
            ApplyDefaultUnitColumnLayout();
            ApplySavedUnitColumns();
            if (DgUnits.Columns.Count > 9)
                GridSrchCell.Attach<MatComboOption>(
                    DgUnits, DgUnits.Columns[9],
                    () => LocalizedDefaultUseOptions()
                        .Where(o => o.Key.Length > 0),
                    o => o.Display, o => o.Key,
                    (row, match) => ((MatUnitRow)row).DefaultUse = match.Key,
                    row => ((MatUnitRow)row).DefaultUse = "");
            DgUnits.PreparingCellForEdit += DgUnits_PreparingCellForEdit;
            DgUnits.BeginningEdit += (_, e) =>
            {
                // Every units cell is editable (Man 2026-12-23):
                // beginning an edit enters card edit mode instead
                // of cancelling against a read-only grid.
                if (!_isEditing && _currentId != 0)
                    SetEditMode(true);
                if (e.Row.Item is MatUnitRow row
                    && string.IsNullOrWhiteSpace(row.UnitName)
                    && e.Column is DataGridBoundColumn { Binding: System.Windows.Data.Binding { Path.Path: not "UnitName" } })
                    e.Cancel = false; // typing in any cell is allowed; save validates unit/equivalent
            };
            DgUnits.PreviewMouseLeftButtonDown += (_, _) =>
            {
                // Clicking a unit cell must respond (Man live
                // 2026-12-23): enter edit mode so typing works
                // immediately instead of a dead read-only cell.
                if (!_isEditing && _currentId != 0)
                    SetEditMode(true);
            };
            DgAttributes.ItemsSource = _attrs;
            _units.CollectionChanged += (_, _) => RenumberUnits();

            InitCombos();
            InitGroupSearch();
            EnsureUnitRows(UnitWorkspaceRows);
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
                "Failed to load item data:\n" +
                ex.GetType().Name + ": " + ex.Message +
                (ex.InnerException != null ? "\n" + ex.InnerException.Message : ""),
                "Item Card",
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
    /// Opens the card at a specific item (used by MatDirWin's
    /// Open/double-click — previously the selection was discarded and the
    /// card always showed the first item in the cache).
    /// </summary>
    public void OpenItem(long itemId)
    {
        var idx = _cache.FindIndex(x => x.Id == itemId);
        if (idx < 0)
        {
            ReloadCache();
            idx = _cache.FindIndex(x => x.Id == itemId);
        }
        if (idx >= 0)
            NavigateToIndex(idx);
    }

    /// <summary>Directory edit-item: open the card already in
    /// edit mode (owner 2026-12-18: edit only through MatCard).</summary>
    public void OpenItemForEdit(long itemId)
    {
        OpenItem(itemId);
        if (_currentId == itemId && _currentId != 0)
            SetEditMode(true);
    }

    /// <summary>Directory delete-item: open the card with its
    /// Delete button focused - deletion itself happens only here,
    /// never in the directory (owner 2026-12-18).</summary>
    public void OpenItemForDelete(long itemId)
    {
        OpenItem(itemId);
        if (_currentId == itemId && _currentId != 0)
            Dispatcher.BeginInvoke(new Action(() => BtnDelete.Focus()),
                System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Directory duplicate: a new unsaved card carrying this
    /// item's data (units, prices, class, items group) with a
    /// fresh class number and blank barcodes/GTIN, ready to rename
    /// and save. Stock quantity never copies.</summary>
    public void OpenAsCopy(long itemId)
    {
        OpenItem(itemId);
        if (_currentId != itemId || _loaded is null)
            return;
        var copy = CloneSparse(_loaded);
        copy.Id = 0;
        copy.QtyOnHand = 0;
        copy.Gtin = null;
        _loaded = copy;
        _isNew = true;
        _currentId = 0;
        _index = _cache.Count;
        BindToUi(copy);
        foreach (var unit in _units)
            unit.Barcode = string.Empty;
        TxtGtin.Clear();
        try
        {
            TxtCode.Text = ShouTech.App.Configuration.UsrPref.Load().CardCodeIncrement
                ? ToWesternDigits(string.IsNullOrWhiteSpace(copy.Class)
                    ? MatRepo.PreviewCode()
                    : MatRepo.PreviewRenumberForClass(copy.Class.Trim()))
                : string.Empty;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "MatCard.xaml.OpenAsCopy");
            TxtCode.Clear();
        }
        TxtCode.IsReadOnly = false;
        SetEditMode(true);
        UpdateNav();
        ShowSection(0);
        TxtName.Focus();
        TxtName.SelectAll();
    }

    /// <summary>New item started from the directory under a
    /// parent CLASS: preset that class (never the items group - the
    /// two entities are separate, owner 2026-12-17) and preview the
    /// next number under it, so no renumber question is needed.</summary>
    public void SetNewClass(string? classCode)
    {
        if (!_isNew || !_isEditing || string.IsNullOrWhiteSpace(classCode))
            return;

        SetClass(classCode.Trim());
        RefreshNewItemCodePreview();
    }

    private void RefreshNewItemCodePreview()
    {
        if (!_isNew || !_isEditing)
            return;

        try
        {
            if (!ShouTech.App.Configuration.UsrPref.Load().CardCodeIncrement)
                return;
            var classCode = GetComboKey(CmbClass)?.Trim() ?? string.Empty;
            TxtCode.Text = ToWesternDigits(string.IsNullOrWhiteSpace(classCode)
                ? MatRepo.PreviewCode()
                : MatRepo.PreviewCodeForClass(classCode));
            TxtCode.IsReadOnly = false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.RefreshNewItemCodePreview");
            TxtCode.Clear();
            MessageBox.Show(this,
                L("MatCard.ErrNumberGeneration", "A new item number could not be generated. Check the company database and numbering configuration, then try again."),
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
        Title = L("Inventory.ItemCard", "Item Card");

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
        Title = L("Inventory.ItemCard", "Item Card");

        if (DgUnits != null && DgUnits.Columns.Count >= 11)
        {
            DgUnits.Columns[0].Header  = "#";
            DgUnits.Columns[1].Header  = L("MatCard.Unit",         "Unit");
            DgUnits.Columns[2].Header  = L("MatCard.Factor",       "Equivalent");
            DgUnits.Columns[3].Header  = L("MatCard.Sale",         "Sale");
            DgUnits.Columns[4].Header  = L("MatCard.Purchase",     "Purchase");
            DgUnits.Columns[5].Header  = L("MatCard.Wholesale",    "Wholesale");
            DgUnits.Columns[6].Header  = L("MatCard.Special",      "Special");
            DgUnits.Columns[7].Header  = L("MatCard.CostPrice",    "Cost");
            DgUnits.Columns[8].Header  = L("MatCard.Barcode",      "Barcode");
            DgUnits.Columns[9].Header  = L("MatCard.DefaultUse",   "Basic unit");
            DgUnits.Columns[10].Header = L("MatCard.HalfWholesale","Half-wholesale");
            if (BtnTableProps != null)
                BtnTableProps.Content = L("MatCard.TableProperties", "Table properties");
        }

        if (DgAttributes != null && DgAttributes.Columns.Count >= 3)
        {
            DgAttributes.Columns[0].Header = L("MatCard.AttrGroup", "Group");
            DgAttributes.Columns[1].Header = L("MatCard.AttrKey",   "Key");
            DgAttributes.Columns[2].Header = L("MatCard.AttrValue", "Value");
            if (DgAttributes.Columns.Count >= 7)
            {
                DgAttributes.Columns[3].Header = L("Specs.Unit", "Unit");
                DgAttributes.Columns[4].Header = L("Specs.Type", "Type");
                DgAttributes.Columns[5].Header = L("Specs.Required", "Required");
                DgAttributes.Columns[6].Header = L("Specs.Allowed", "Allowed values");
            }
        }

        RefreshComboDisplays();
        InitClasses(GetComboKey(CmbClass));
    }

    private void UpdateNavigationArrows()
    {
        // Arrow shape/direction: central BaseWin styling.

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

        InitGroups();
        InitWarehouses();
        RefreshComboDisplays();
        InitClasses();
        InitUnitSuggestions();
    }

    // ----------------------------------------------------------------
    //  Units grid autocomplete (owner directive 2026-11-17): the unit
    //  cell is a contextual-search text cell fed from the saved units
    //  (units master + names already saved on items). Typing filters
    //  by CONTAINS and opens the suggestion list.
    //
    //  Enter semantics (owner, refined 2026-11-17): the list opening is
    //  not a choice. If the user has NOT deliberately highlighted a
    //  suggestion (no arrow-key navigation, pointer not resting on a
    //  list item), Enter commits the TYPED text — a brand-new unit name
    //  is accepted exactly as typed — and then moves horizontally per
    //  the central grid rule. Only a deliberate highlight (arrows, or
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

    private void DgUnits_PreparingCellForEdit(object? sender, DataGridPreparingCellForEditEventArgs e)
    {
        try
        {
            // Owner 2026-12-10: the unit column is NOT a combo. It is a
            // contextual-search text cell: type a new unit as-is, or type
            // part of an existing unit and matching units appear to
            // select. Enter commits the typed text unless a suggestion
            // was deliberately highlighted with the arrows.
            if (e.Column is not DataGridBoundColumn { Binding: System.Windows.Data.Binding { Path.Path: "UnitName" } } || e.EditingElement is not TextBox textBox)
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

    private static TChild? FindVisualChild<TChild>(DependencyObject parent)
        where TChild : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is TChild hit) return hit;
            var nested = FindVisualChild<TChild>(child);
            if (nested != null) return nested;
        }
        return null;
    }

    private void InitClasses(string? preferredValue = null)
	{
		preferredValue ??= GetComboKey(CmbClass);

		// Owner semantics (2026-11-17): the Class combo lists the
		// classes managed through the Class Card window (ClsWin). The
		// trace showed ClsWin's cards live in item_groups — the
		// item_classes table behind the old source is orphaned (its
		// repository has no callers and no window populates it), so the combo
		// now reads the SAME MatRepo.LoadClasses() source ClsWin manages,
		// presented in ClsWin's tree order (parents before their children).
		// The selection still persists to items.class_code, and the
		// stored-value fallback below keeps a legacy value (e.g. an old
		// item_classes id) displayed instead of silently cleared.
		List<MatRepo.MatGroupRec> cards = new();
		try
		{
			cards = MatRepo.LoadClasses() ?? new();
		}
		catch (Exception ex)
		{
			AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.InitClasses");
			cards = new();
		}

		var isArabic = string.Equals(App.CurrentLanguageCode?.Trim(), "ar", StringComparison.OrdinalIgnoreCase);
		_classOptions = OrderCardsAsTree(cards)
			.Where(card => !string.IsNullOrWhiteSpace(card.Code))
			.Select(card =>
			{
				var name = isArabic
					? (string.IsNullOrWhiteSpace(card.Name) ? card.NameEn : card.Name)
					: (string.IsNullOrWhiteSpace(card.NameEn) ? card.Name : card.NameEn);
				var display = string.IsNullOrWhiteSpace(name)
					? card.Code
					: $"{card.Code} - {name}";
				return new MatClassOption(card.Code, display, card.Code, card.Name, card.NameEn);
			})
			.ToList();

		if (!string.IsNullOrWhiteSpace(preferredValue) && !_classOptions.Any(option =>
				string.Equals(option.Key, preferredValue, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(option.Code, preferredValue, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(option.Name, preferredValue, StringComparison.OrdinalIgnoreCase)
				|| string.Equals(option.NameEn, preferredValue, StringComparison.OrdinalIgnoreCase)))
		{
			_classOptions.Add(new MatClassOption(preferredValue, preferredValue));
		}

		_classPromptSuppress++;
		try { CmbClass.ItemsSource = _classOptions; }
		finally { _classPromptSuppress--; }
		SetClass(preferredValue);
	}

	/// <summary>
	/// Orders group/class cards the way ClsWin's tree presents them: each
	/// root followed by its children (depth-first, siblings in store order).
	/// Cards whose parent is missing from the set keep their store order at
	/// the end instead of being dropped.
	/// </summary>
	private static List<MatRepo.MatGroupRec> OrderCardsAsTree(List<MatRepo.MatGroupRec> cards)
	{
		var alive = cards.Where(c => c != null && !c.IsDeleted).ToList();
		var codes = new HashSet<string>(
			alive.Select(c => c.Code).Where(c => !string.IsNullOrWhiteSpace(c)),
			StringComparer.OrdinalIgnoreCase);
		var ordered = new List<MatRepo.MatGroupRec>();
		var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

		void Place(MatRepo.MatGroupRec card)
		{
			if (!placed.Add(card.Code)) return;
			ordered.Add(card);
			foreach (var child in alive.Where(c =>
					!string.IsNullOrWhiteSpace(c.ParentCode)
					&& string.Equals(c.ParentCode, card.Code, StringComparison.OrdinalIgnoreCase)))
				Place(child);
		}

		foreach (var root in alive.Where(c =>
				string.IsNullOrWhiteSpace(c.ParentCode) || !codes.Contains(c.ParentCode!)))
			Place(root);
		foreach (var rest in alive)
			Place(rest);

		return ordered;
	}

    private void SetClass(string? value)
    {
        _classPromptSuppress++;
        try
        {
        if (string.IsNullOrWhiteSpace(value))
        {
            CmbClass.SelectedIndex = -1;
            return;
        }

        var option = _classOptions.FirstOrDefault(item =>
            string.Equals(item.Key, value, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Code, value, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.Name, value, StringComparison.OrdinalIgnoreCase)
            || string.Equals(item.NameEn, value, StringComparison.OrdinalIgnoreCase));

        CmbClass.SelectedValue = option?.Key;
        }
        finally { _classPromptSuppress--; }
    }

    // ----------------------------------------------------------------
    //  Color palette - user-selectable, persisted in items.color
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

    private void InitGroups(string? preferredValue = null)
    {
        preferredValue ??= _selectedGroupCode;
        RefreshGroupOptions();
        SetSelectedGroup(preferredValue);
    }

    // Reloads the itemsGroup options from the database without
    // touching the field text. The picker and the live search call
    // this on every open/query: the constructor snapshot went stale
    // (groups created in the itemsGroup window while this card was
    // open never appeared, so the picker opened empty). A blank
    // legacy status counts as active, and a group with no name in
    // either language still lists by its code instead of vanishing.
    private void RefreshGroupOptions()
    {
        _groupOptions = new List<MatComboOption>();
        _activeGroupCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var language = App.CurrentLanguageCode?.Trim().ToLowerInvariant();
            foreach (var item in MatRepo.LoadItemsGroups() ?? new List<MatRepo.MatGroupRec>())
            {
                if (item == null || item.IsDeleted || string.IsNullOrWhiteSpace(item.Code))
                    continue;
                var code = item.Code.Trim();
                var name = language == "ar"
                    ? (string.IsNullOrWhiteSpace(item.Name) ? item.NameEn : item.Name)
                    : (string.IsNullOrWhiteSpace(item.NameEn) ? item.Name : item.NameEn);
                if (string.IsNullOrWhiteSpace(name))
                    name = code;
                var active = string.IsNullOrWhiteSpace(item.Status)
                    || string.Equals(item.Status.Trim(), "Active", StringComparison.OrdinalIgnoreCase);
                if (active) _activeGroupCodes.Add(code);
                var display = active ? name.Trim() : $"{name.Trim()} — {L("MatCard.GroupInactive", "Inactive")}";
                _groupOptions.Add(new MatComboOption(code, display));
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.InitGroups");
        }
    }

    private void SetSelectedGroup(string? groupCode)
    {
        _selectedGroupCode = null;
        var option = _groupOptions.FirstOrDefault(item =>
            string.Equals(item.Key, groupCode?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (option is null)
        {
            if (TxtGroupName is not null)
                TxtGroupName.Text = string.Empty;
            return;
        }

        _selectedGroupCode = option.Key;
        if (TxtGroupName is not null)
            TxtGroupName.Text = option.Display;
    }

    // itemsGroup (مجموعات المواد) is distinct from class (الصنف): this
    // field searches items groups live by any part of the name or code.
    // Inactive groups are not offered, except the item's existing
    // assignment, which stays visible and preserved until changed.
    private void InitGroupSearch()
    {
        _ = new LookupSuggest<MatComboOption>(
            TxtGroupName,
            query =>
            {
                RefreshGroupOptions();
                return Task.FromResult<IReadOnlyList<MatComboOption>>(
                _groupOptions
                    .Where(item => _activeGroupCodes.Contains(item.Key)
                        || string.Equals(item.Key, _selectedGroupCode, StringComparison.OrdinalIgnoreCase))
                    .Where(item => string.IsNullOrWhiteSpace(query)
                        || item.Display.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase)
                        || item.Key.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))
                    .OrderBy(item => item.Display, StringComparer.CurrentCultureIgnoreCase)
                    .ToList());
            },
            item => item.Display,
            item => SetSelectedGroup(item.Key),
            _ =>
            {
                GroupSearch_Click(this, new RoutedEventArgs());
                return true;
            });
        TxtGroupName.LostFocus += (_, _) =>
        {
            var typed = TxtGroupName.Text?.Trim() ?? string.Empty;
            if (typed.Length == 0)
            {
                SetSelectedGroup(null);
                return;
            }
            var exact = _groupOptions.FirstOrDefault(item =>
                string.Equals(item.Display, typed, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Key, typed, StringComparison.OrdinalIgnoreCase));
            // Unmatched free text never becomes a saved group: restore
            // the current selection's display instead.
            SetSelectedGroup(exact?.Key ?? _selectedGroupCode);
        };
    }

    private void GroupSearch_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            RefreshGroupOptions();
            var options = _groupOptions.Where(item => _activeGroupCodes.Contains(item.Key)).ToList();
            var dialog = new Window
            {
                Title = L("MatCard.SelectItemGroup", "Select items group"),
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Width = 460,
                Height = 520,
                MinWidth = 340,
                MinHeight = 300,
                ResizeMode = ResizeMode.CanResize,
                Background = (Brush)FindResource("BackgroundBrush"),
                Foreground = (Brush)FindResource("TextPrimary"),
                FlowDirection = FlowDirection,
                FontFamily = FontFamily,
                FontSize = FontSize
            };

            var root = new Grid { Margin = new Thickness(12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var search = new TextBox
            {
                Margin = new Thickness(0, 0, 0, 8),
                Height = 32,
                VerticalContentAlignment = VerticalAlignment.Center,
                ToolTip = L("MatCard.SearchGroup", "Search groups by name")
            };
            Grid.SetRow(search, 0);
            root.Children.Add(search);

            var list = new ListBox
            {
                DisplayMemberPath = nameof(MatComboOption.Display),
                ItemsSource = options,
                BorderBrush = (Brush)FindResource("BorderBrush")
            };
            var view = System.Windows.Data.CollectionViewSource.GetDefaultView(options);
            view.Filter = item => item is MatComboOption option &&
                (string.IsNullOrWhiteSpace(search.Text)
                 || option.Display.Contains(search.Text.Trim(), StringComparison.CurrentCultureIgnoreCase)
                 || option.Key.Contains(search.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            list.ItemsSource = view;
            var selected = options.FirstOrDefault(item =>
                string.Equals(item.Key, _selectedGroupCode, StringComparison.OrdinalIgnoreCase));
            if (selected is not null)
                list.SelectedItem = selected;
            search.TextChanged += (_, _) => view.Refresh();
            search.PreviewKeyDown += (_, args) =>
            {
                if (args.Key == Key.Down && list.Items.Count > 0)
                {
                    list.Focus();
                    if (list.SelectedIndex < 0) list.SelectedIndex = 0;
                    args.Handled = true;
                }
            };
            list.MouseDoubleClick += (_, _) =>
            {
                if (list.SelectedItem is MatComboOption)
                    dialog.DialogResult = true;
            };
            Grid.SetRow(list, 1);
            root.Children.Add(list);
            if (options.Count == 0)
            {
                var empty = new TextBlock
                {
                    Text = L("MatCard.NoGroupsEmpty", "No items groups yet. Create one in the items groups window, then reopen this picker."),
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(12),
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    TextAlignment = TextAlignment.Center,
                    Foreground = (Brush)FindResource("TextSecondary")
                };
                Grid.SetRow(empty, 1);
                root.Children.Add(empty);
            }

            var buttons = new WrapPanel
            {
                Margin = new Thickness(0, 10, 0, 0)
            };
            var clear = new Button
            {
                Content = L("MatCard.NoGroup", "No group"),
                MinWidth = 90,
                Margin = new Thickness(0, 0, 8, 0)
            };
            clear.Click += (_, _) => { list.SelectedItem = null; dialog.Tag = "clear"; dialog.DialogResult = true; };
            var cancel = new Button { Content = L("Common.Cancel", "Cancel"), MinWidth = 90, Margin = new Thickness(0, 0, 8, 0) };
            cancel.Click += (_, _) => dialog.DialogResult = false;
            var choose = new Button { Content = L("Common.Select", "Select"), MinWidth = 90, IsDefault = true };
            choose.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(clear);
            buttons.Children.Add(cancel);
            buttons.Children.Add(choose);
            Grid.SetRow(buttons, 2);
            root.Children.Add(buttons);
            dialog.Content = root;

            if (dialog.ShowDialog() != true)
                return;

            if (Equals(dialog.Tag, "clear"))
                SetSelectedGroup(null);
            else if (list.SelectedItem is MatComboOption choice)
                SetSelectedGroup(choice.Key);

            if (_isNew && _isEditing)
                RefreshNewItemCodePreview();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.GroupSearch_Click");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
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

        RefreshDefaultUseOptions();
    }

    // Basic-unit marker options (Man 2026-12-24): empty (the
    // default), Sale, Purchase, Sale and Purchase — localized
    // labels over the stored English keys.
    private static List<MatComboOption> LocalizedDefaultUseOptions() => new()
    {
        new("", ""),
        new("Sale", L("MatCard.DefaultUseSale", "Sale")),
        new("Purchase", L("MatCard.DefaultUsePurchase", "Purchase")),
        new("Both", L("MatCard.DefaultUseBoth", "Sale and Purchase"))
    };

    private void RefreshDefaultUseOptions()
    {
        var options = LocalizedDefaultUseOptions();
        foreach (var row in _units)
            row.DefaultUseOptions = options;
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
    private void EnsureUnitRows(int count)
    {
        var options = LocalizedDefaultUseOptions();
        while (_units.Count < count)
            _units.Add(new MatUnitRow
            {
                LineNo = _units.Count + 1,
                DefaultUseOptions = options
            });
        // Units are UNLIMITED (owner 2026-12-18): always keep a
        // blank row after the last filled one, however many units
        // the item already has (20, 200, more).
        while (_units.Count > 0 && _units[^1].HasContent)
            _units.Add(new MatUnitRow
            {
                LineNo = _units.Count + 1,
                DefaultUseOptions = options
            });
    }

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
                "Unable to load item:\n" + ex.Message,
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
            return MatRepo.GetNextItemIdPreview()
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
            // typing here can never modify a stored item number.
            TxtItemNo.Text = CurrentSerialNumber();
        }
        catch (Exception exL769)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL769, "MatCard.xaml.UpdateNav");
        }

        UpdateNavigationArrows();
    }

    /// <summary>
    /// Typing another serial/auto number fetches the item carrying
    /// that number. Enter and leaving the field both fetch it through
    /// the central serial-search contract; an exact item code is
    /// accepted when no serial number matches. A number with no
    /// matching record leaves the current record in place, restores
    /// its number (or last + 1 on a new card), and surfaces a
    /// catalog-coded warning (no silent failure).
    /// </summary>
    private bool FetchTypedItemNumber(string typed)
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
                    new InvalidOperationException($"No item record carries number {text}."),
                    "MatCard.FetchTypedItemNumber");
                ShowWarn("MatCard.RecordNumberNotFound");
                return false;
            }

            return NavigateToIndex(idx);
        }
        catch (Exception exNav)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, exNav, "MatCard.FetchTypedItemNumber");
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
        _classPromptSuppress++;
        try { CmbClass.SelectedIndex = -1; }
        finally { _classPromptSuppress--; }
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
        _pendingImageData = null;
        _pendingImageMime = null;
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
        SetSelectedGroup(null);
        CmbAbcClass.SelectedIndex = -1;
        CmbPriceCurrency.SelectedIndex = -1;
        CmbCostMethod.SelectedIndex = -1;
        CmbDefaultWarehouse.SelectedIndex = -1;
        CmbDefaultWarehouse.Text = "";

        _units.Clear();
        EnsureUnitRows(UnitWorkspaceRows);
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
        SetSelectedGroup(m.GroupCode);
        SetCombo(CmbStatus, m.Status);
        SetCombo(CmbItemType, m.ItemType);
        ChkInactive.IsChecked =
            string.Equals(m.Status, "Inactive", StringComparison.OrdinalIgnoreCase);
        SetClass(m.Class);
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
        TxtCost.Text = m.Cost.ToString(CultureInfo.InvariantCulture);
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

            void AddUnit(string? name, decimal factor, string? barcode,
                string? defaultUse, bool first)
            {
                if (string.IsNullOrWhiteSpace(name) && !first) return;
                _units.Add(new MatUnitRow
                {
                    LineNo = _units.Count + 1,
                    UnitName = name ?? "",
                    Factor = factor > 0 ? factor : (decimal?)null,
                    Barcode = barcode ?? "",
                    DefaultUse = defaultUse ?? ""
                });
            }

            AddUnit(m.Unit1, m.Unit1Factor, m.Unit1Barcode, m.Unit1DefaultUse, true);
            AddUnit(m.Unit2, m.Unit2Factor, m.Unit2Barcode, m.Unit2DefaultUse, false);
            AddUnit(m.Unit3, m.Unit3Factor, m.Unit3Barcode, m.Unit3DefaultUse, false);
            AddUnit(m.Unit4, m.Unit4Factor, m.Unit4Barcode, m.Unit4DefaultUse, false);
            AddUnit(m.Unit5, m.Unit5Factor, m.Unit5Barcode, m.Unit5DefaultUse, false);

            // Legacy price fields map onto unit #1
            var u1 = _units.FirstOrDefault();
            if (u1 != null)
            {
                u1.PriceSale        = N(m.PriceList);
                u1.PriceWholesale   = N(m.PriceWholesale);
                u1.PriceSpecial     = N(m.PriceSpecial);
                u1.PriceCost        = N(m.PriceCost);
            }
        }

        if (restoredUnits && _units.FirstOrDefault() is { } firstUnit)
        {
            decimal? N(decimal v) => v == 0 ? (decimal?)null : v;
            firstUnit.PriceCost ??= N(m.PriceCost);
        }

        EnsureUnitRows(UnitWorkspaceRows);
        RefreshDefaultUseOptions();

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
        _pendingImageData = m.ImageData;
        _pendingImageMime = m.ImageMime;
        if (_pendingImageData is { Length: > 0 }) LoadImageBytes(_pendingImageData);
        else LoadImage(m.ImagePath);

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
    //  Service-item consistency (owner rule, 2026-11-17): the item
    //  type, the Service flag and the Stocked flag are three views of
    //  one fact — a service item is NON-STOCK. Each control's own
    //  gesture wins and brings the other two into agreement, so the
    //  card can never present (or save) a "service but stock-tracked"
    //  item. Collect applies the same normalization to the record
    //  itself, and the posting layer refuses stock effects for service
    //  items regardless of which view a legacy row carries.
    // ----------------------------------------------------------------
    private bool _syncingServiceState;

    private void ItemType_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingServiceState) return;
        _syncingServiceState = true;
        try
        {
            var type = GetComboKey(CmbItemType);
            var isService = string.Equals(type, "Service", StringComparison.OrdinalIgnoreCase);
            ChkIsService.IsChecked = isService;
            // Service AND NonStock are never stock.
            if (ItemStockRule.IsNonStockType(type)) ChkIsStocked.IsChecked = false;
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
            // Explicitly marking the item as stocked ends
            // service/non-stock state.
            ChkIsService.IsChecked = false;
            if (ItemStockRule.IsNonStockType(GetComboKey(CmbItemType)))
                SetCombo(CmbItemType, "Stock");
        }
        finally { _syncingServiceState = false; }
    }

    /// <summary>
    /// Brings the three service controls into agreement for a record being
    /// displayed: a legacy row whose type says Service but whose flags
    /// disagree (or vice versa) is shown — and will re-save — as a service
    /// item: type Service, Service on, Stocked off.
    /// </summary>
    private void NormalizeServiceControls()
    {
        if (_syncingServiceState) return;
        var isService = ChkIsService.IsChecked == true
            || string.Equals(GetComboKey(CmbItemType), "Service", StringComparison.OrdinalIgnoreCase);
        var isNonStock = ItemStockRule.IsNonStockType(GetComboKey(CmbItemType));
        if (!isService && !isNonStock) return;
        _syncingServiceState = true;
        try
        {
            if (isService)
            {
                SetCombo(CmbItemType, "Service");
                ChkIsService.IsChecked = true;
            }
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
        m.GroupCode = SN(GetSelectedGroupCode());
        m.Status = GetComboKey(CmbStatus) ?? "Active";
        m.ItemType = GetComboKey(CmbItemType) ?? "Stock";
        m.Class = GetComboKey(CmbClass);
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

        // Service/non-stock rule (owner, 2026-11-17; NonStock
        // 2026-12-23): any non-stock indication normalizes all
        // three stored views — such an item must never reach the
        // posting layer as tracked. MatRepo.Save applies the same
        // normalization for non-card writers.
        (m.ItemType, m.IsService, m.IsStocked) =
            ItemStockRule.Normalize(m.ItemType, m.IsService, m.IsStocked);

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

        // Unit-equivalent rule: a named unit must carry a positive
        // equivalent (vs the first unit); a blank/zero equivalent
        // would silently deduct wrong stock quantities at posting.
        if (MatUnitRow.ValidateUnits(active) is { } unitError)
            throw new InvalidOperationException(L(unitError, "At least one unit with name and equivalent is required."));
        var unitNames = active.Where(u => !string.IsNullOrWhiteSpace(u.UnitName))
            .Select(u => u.UnitName.Trim()).ToList();
        if (unitNames.Count != unitNames.Distinct(StringComparer.OrdinalIgnoreCase).Count())
            throw new InvalidOperationException(L("MatCard.ErrDuplicateUnit", "Unit names must be unique."));

        // Renaming a unit must not orphan the purchase/sales unit
        // references: remap by line position from the loaded record.
        if (_loaded != null)
        {
            var oldNames = MatRepo.UnitsOf(_loaded).Select(u => u.UnitName).ToArray();
            string? Remap(string? reference)
            {
                if (string.IsNullOrWhiteSpace(reference)) return reference;
                for (var i = 0; i < oldNames.Length && i < active.Count; i++)
                {
                    if (string.Equals(oldNames[i], reference, StringComparison.OrdinalIgnoreCase)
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
        // Basic-unit marker mirror (migration 202): first five
        // units in columns, every unit in units_json below.
        m.Unit1DefaultUse = u1?.DefaultUse ?? "";
        m.Unit2DefaultUse = u2?.DefaultUse ?? "";
        m.Unit3DefaultUse = u3?.DefaultUse ?? "";
        m.Unit4DefaultUse = u4?.DefaultUse ?? "";
        m.Unit5DefaultUse = u5?.DefaultUse ?? "";
        m.DefaultUnit = m.Unit1;

        m.PriceList        = Z(u1?.PriceSale);
        m.PriceWholesale   = Z(u1?.PriceWholesale);
        m.PriceSpecial     = Z(u1?.PriceSpecial);
        m.PriceCost        = Z(u1?.PriceCost);
        // loaded record via CloneSparse. (It was previously overwritten
        // with the constant 0 on every save — silent data loss.)
        m.UnitsJson = JsonSerializer.Serialize(active);

        // The section's Cost field (TxtCost, already collected above) is
        // authoritative for items.cost. Unit 1's purchase price keeps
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
        // Picture is item data in the database (Man 2026-12-25):
        // the picked bytes win; a legacy path-only picture is
        // absorbed into the blob on save when the file is here.
        if (_pendingImageData is null && m.ImagePath is { Length: > 0 } legacy &&
            File.Exists(legacy) && new FileInfo(legacy).Length <= 5 * 1024 * 1024)
        {
            _pendingImageData = File.ReadAllBytes(legacy);
            _pendingImageMime = MimeOf(legacy);
        }
        m.ImageData = _pendingImageData;
        m.ImageMime = _pendingImageMime;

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
            SubClass = src.SubClass, Grade = src.Grade,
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
            MarginTargetPct = src.MarginTargetPct,
            DiscountMaxPct = src.DiscountMaxPct, AllowInvoiceDisc = src.AllowInvoiceDisc,
            LotSize = src.LotSize, OrderMultiple = src.OrderMultiple,
            EconomicOrderQty = src.EconomicOrderQty,
            ReplenishmentMethod = src.ReplenishmentMethod,
            AlertBeforeExpiryDays = src.AlertBeforeExpiryDays, HasLot = src.HasLot,
            TaxCode = src.TaxCode, TaxAccount = src.TaxAccount, TaxType = src.TaxType,
            IsZeroRated = src.IsZeroRated, CommissionPct = src.CommissionPct,
            BonusQty = src.BonusQty, BonusItemCode = src.BonusItemCode,
            MinSaleQty = src.MinSaleQty, MaxSaleQty = src.MaxSaleQty,
            ImagePath = src.ImagePath, ImageData = src.ImageData, ImageMime = src.ImageMime,
            ImagePath2 = src.ImagePath2, AttachmentPath = src.AttachmentPath,
            Description = src.Description,
            InternalNotes = src.InternalNotes, SpecSheet = src.SpecSheet,
            LabelText = src.LabelText, UnitsJson = src.UnitsJson,
            // QtyOnHand is stock-maintained and read-only in this window, but
            // MatRepo.Save binds it — omitting it here made every card save
            // overwrite items.qty_on_hand with 0 (data loss).
            QtyOnHand = src.QtyOnHand,
            PricesJson = src.PricesJson, AttributesJson = src.AttributesJson,
            ExtraBarcodes = src.ExtraBarcodes?.ToList() ?? new(),
            PriceLines = src.PriceLines?.ToList() ?? new(),
            Suppliers = src.Suppliers?.ToList() ?? new()
        };
    }

    private string? GetSelectedGroupCode() => _selectedGroupCode;

    private static string? GetComboKey(ComboBox? combo)
    {
        if (combo == null) return null;
        if (combo.SelectedItem is MatComboOption option) return option.Key;
        if (combo.SelectedItem is MatClassOption classOption) return classOption.Key;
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
            if (item is MatClassOption cat)
                return string.Equals(cat.Key, key, StringComparison.OrdinalIgnoreCase);
            return string.Equals(item?.ToString(), key, StringComparison.OrdinalIgnoreCase);
        });

        if (match != null) { combo.SelectedItem = match; return; }

        // Stored-value fallback (same pattern as InitClasses/InitGroups):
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
            // Grid cell editors manage their own edit state; the
            // card-level loop must not freeze units cells.
            if (FindAncestor<DataGrid>(tb) != null) continue;
            if (tb.Name == "TxtQtyOnHand") { tb.IsReadOnly = true; continue; }
            if (tb.Name == "TxtCode" && !_isNew) { tb.IsReadOnly = true; continue; }
            if (tb.Name == "TxtGoto") { tb.IsReadOnly = false; continue; }
            if (tb.Name == "TxtItemNo") { tb.IsReadOnly = false; continue; }
            tb.IsReadOnly = readOnly;
        }

        foreach (var cb in FindVisualChildren<ComboBox>(this))
        {
            if (FindAncestor<DataGrid>(cb) != null) continue;
            cb.IsEnabled = editing;
        }

        foreach (var ck in FindVisualChildren<CheckBox>(this))
            ck.IsEnabled = editing;

        DgUnits.IsReadOnly = readOnly;
        DgAttributes.IsReadOnly = readOnly;

        BtnSave.IsEnabled = editing;
        BtnUnitAdd.IsEnabled = editing;
        BtnUnitRemove.IsEnabled = editing;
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
                .Append(unit.PriceSpecial?.ToString(CultureInfo.InvariantCulture)).Append('|')
                .Append(unit.PriceCost?.ToString(CultureInfo.InvariantCulture)).Append('|')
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
        {
            DgUnits.CurrentCell = new DataGridCellInfo(row, DgUnits.Columns[1]);
            DgUnits.BeginEdit();
        }
    }

    private void RemoveUnit_Click(object sender, RoutedEventArgs e)
    {
        if (!_isEditing || DgUnits.SelectedItem is not MatUnitRow selected) return;
        DgUnits.CommitEdit(DataGridEditingUnit.Cell, true);
        DgUnits.CommitEdit(DataGridEditingUnit.Row, true);
        _units.Remove(selected);
        EnsureUnitRows(UnitWorkspaceRows);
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
            var newClassCode = GetComboKey(CmbClass)?.Trim() ?? string.Empty;
            TxtCode.Text = ToWesternDigits(string.IsNullOrWhiteSpace(newClassCode)
                ? MatRepo.PreviewCode()
                : MatRepo.PreviewCodeForClass(newClassCode));
        }
        catch (Exception exL1320)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1320, "MatCard.xaml.New_Click");
            TxtCode.Clear();
            SetEditMode(false);
            UpdateNav();
            MessageBox.Show(this,
                L("MatCard.ErrNumberGeneration", "A new item number could not be generated. Check the company database and numbering configuration, then try again."),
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

    // Owner 2026-12-18: adding a item to a parent class when its
    // number is random relative to that class asks, in a small
    // OK/Cancel dialog, whether to renumber the item according
    // to the parent class. OK renumbers to the next number under
    // the parent class; Cancel keeps the current number (the class
    // assignment itself stands either way). Applies to a new card
    // and to editing a saved item alike; programmatic class
    // sets never ask.
    private void Class_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_classPromptSuppress > 0 || !_isEditing)
            return;
        var classCode = GetComboKey(CmbClass)?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(classCode))
            return;
        OfferRenumberPerClass(classCode, explainWhenNotNeeded: false);
    }

    /// <summary>Directory renumber-per-class: same question, asked
    /// explicitly; explains itself when no renumber applies.</summary>
    public void RequestRenumberPerClass()
    {
        var classCode = GetComboKey(CmbClass)?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(classCode))
        {
            MessageBox.Show(this,
                L("MatCard.RenumberNoClass", "Assign a parent class first, then renumber according to it."),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        if (!_isEditing)
            SetEditMode(true);
        OfferRenumberPerClass(classCode, explainWhenNotNeeded: true);
    }

    private void OfferRenumberPerClass(string classCode, bool explainWhenNotNeeded)
    {
        var current = TxtCode.Text?.Trim() ?? string.Empty;
        try
        {
            if (MatRepo.CodeFollowsClassScheme(current, classCode))
            {
                if (explainWhenNotNeeded)
                    MessageBox.Show(this,
                        L("MatCard.RenumberNotNeeded", "The item number already follows its parent class."),
                        Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (current.Length == 0)
            {
                // Nothing to renumber: a blank new code simply takes
                // the next class number when auto-numbering is on.
                if (_isNew && ShouTech.App.Configuration.UsrPref.Load().CardCodeIncrement)
                {
                    TxtCode.Text = ToWesternDigits(MatRepo.PreviewCodeForClass(classCode));
                    TxtCode.IsReadOnly = false;
                }
                return;
            }
            var next = MatRepo.PreviewRenumberForClass(
                classCode, _isNew ? null : _currentId);
            var question = L("MatCard.RenumberPerClassPrompt",
                    "Do you want to renumber the item according to the parent class?")
                + "\n" + current + " \u2192 " + next;
            if (!DlgSvc.ConfirmOkCancel(this, question, Title))
                return; // Cancel keeps the current number.
            TxtCode.Text = ToWesternDigits(next);
            // The approved renumber is editable in this session even
            // for a saved item (its code is otherwise read-only);
            // Save persists it with the class assignment.
            TxtCode.IsReadOnly = false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                "MatCard.xaml.OfferRenumberPerClass");
            MessageBox.Show(this,
                L("MatCard.ErrNumberGeneration", "A new item number could not be generated. Check the company database and numbering configuration, then try again."),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (_currentId == 0) return;
        SetEditMode(true);
    }



    // «خصائص الجدول» (Man 2026-12-23): small button at the top of
    // the units table; checkboxes add/remove any column, persisted
    // per user/company/window through WinPref.
    // XAML column order; display order is set in
    // ApplyDefaultUnitColumnLayout (Man 2026-12-23).
    // Nine price types only (Man 2026-12-24): sale, purchase,
    // cost, half-wholesale, wholesale, special
    // (average/last sale/last purchase are derived, never columns).
    private static readonly string[] UnitColumnKeys =
    {
        "LineNo", "UnitName", "Factor", "PriceSale", "PricePurchase",
        "PriceWholesale", "PriceSpecial",
        "PriceCost", "Barcode", "DefaultUse",
        "PriceHalfWholesale"
    };

    private void ApplyDefaultUnitColumnLayout()
    {
        // Default visible only, in Man's order (2026-12-24):
        // unit, equivalent, sale, half-wholesale, wholesale,
        // barcode, basic-unit marker (after barcode). Every
        // other column (purchase, special, cost,
        // line number) appears only when checked in
        // Table Properties.
        string[] visible =
        {
            "UnitName", "Factor", "PriceSale",
            "PriceHalfWholesale", "PriceWholesale", "Barcode",
            "DefaultUse"
        };
        var order = 0;
        foreach (var key in visible)
        {
            var index = Array.IndexOf(UnitColumnKeys, key);
            DgUnits.Columns[index].Visibility = Visibility.Visible;
            DgUnits.Columns[index].DisplayIndex = order++;
        }
        for (var i = 0; i < UnitColumnKeys.Length; i++)
        {
            if (visible.Contains(UnitColumnKeys[i])) continue;
            DgUnits.Columns[i].Visibility = Visibility.Collapsed;
            DgUnits.Columns[i].DisplayIndex = order++;
        }
    }

    private static string UnitColumnScope() =>
        $"{AppState.CurrentCompanyCode ?? "no-company"}/{AppState.CurrentUser?.Username ?? "anonymous"}/MatCard:Units";

    private void ApplySavedUnitColumns()
    {
        try
        {
            var saved = WinPref.LoadReportColumns(UnitColumnScope());
            if (saved is null || saved.Count == 0) return;
            foreach (var rec in saved)
            {
                var index = Array.IndexOf(UnitColumnKeys, rec.Key);
                if (index < 0 || index >= DgUnits.Columns.Count) continue;
                DgUnits.Columns[index].Visibility =
                    rec.Visible ? Visibility.Visible : Visibility.Collapsed;
                DgUnits.Columns[index].DisplayIndex =
                    Math.Clamp(rec.Order, 0, DgUnits.Columns.Count - 1);
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.ApplySavedUnitColumns");
        }
    }

    private void TableProps_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var items = DgUnits.Columns
                .Select((column, index) => (column, index))
                .OrderBy(x => x.column.DisplayIndex)
                .Select(x => new ColChsWin.Item
                {
                    Key = UnitColumnKeys[x.index],
                    Header = x.column.Header?.ToString() ?? UnitColumnKeys[x.index],
                    Visible = x.column.Visibility == Visibility.Visible,
                    Locked = x.index is 1 or 2 // unit + equivalent mandatory
                }).ToList();
            var win = new ColChsWin(items) { Owner = this };
            if (win.ShowDialog() != true) return;
            var recs = new List<WinPref.ColumnRec>();
            for (var i = 0; i < win.Result.Count; i++)
            {
                var chosen = win.Result[i];
                var index = Array.IndexOf(UnitColumnKeys, chosen.Key);
                if (index < 0) continue;
                DgUnits.Columns[index].Visibility =
                    chosen.Visible ? Visibility.Visible : Visibility.Collapsed;
                DgUnits.Columns[index].DisplayIndex = i;
                recs.Add(new WinPref.ColumnRec
                {
                    Key = chosen.Key, Visible = chosen.Visible, Order = i,
                    Width = DgUnits.Columns[index].ActualWidth
                });
            }
            WinPref.SaveReportColumns(UnitColumnScope(), recs);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.TableProps_Click");
        }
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

            if (MatUnitRow.ValidateUnits(_units.Where(u => u.HasContent).ToList()) is { } unitError)
            {
                MessageBox.Show(this,
                    L(unitError, "At least one unit with name and equivalent is required."),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                DgUnits.Focus();
                return;
            }

            var record = Collect();
            var saved = MatRepo.Save(record, _isNew);
            // Mark the record persisted before the membership transaction. If that
            // transaction fails, retrying Save must update this record, not duplicate it.
            _isNew = false;
            _currentId = saved.Id;
            MatRepo.EnsureUnitNames(MatRepo.UnitsOf(record).Select(u => u.UnitName));

            _isNew = false;
            _currentId = saved.Id;
            ReloadCache();
            InitUnitSuggestions();

            // After a successful save, immediately prepare the next new card.
            // The committed code is permanent; the next displayed code is only
            // a preview and is not consumed unless another save succeeds.
            var savedBarcode = record.Unit1Barcode;
            New_Click(this, new RoutedEventArgs());
            // Options -> Card barcode increment: only when the user
            // opted in, the following card starts with the saved
            // numeric barcode + 1 (width preserved). Otherwise New
            // leaves every barcode cell blank.
            if (ShouTech.App.Configuration.UsrPref.Load().CardBarcodeIncrement &&
                IncrementNumericBarcode(savedBarcode) is { } nextBarcode &&
                _units.Count > 0)
                _units[0].Barcode = nextBarcode;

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
                Title = "Export Item Card",
                Filter = "Excel Workbook (.xlsx)|*.xlsx",
                DefaultExt = ".xlsx",
                AddExtension = true,
                FileName = string.IsNullOrWhiteSpace(record.Code) ? "Item.xlsx" : record.Code + ".xlsx"
            };

            if (dialog.ShowDialog(this) != true) return;
            ItemExcelExchange.Export(dialog.FileName, record);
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
                Title = "Import Item Card",
                Filter = "Excel Workbook (.xlsx)|*.xlsx",
                Multiselect = false
            };

            if (dialog.ShowDialog(this) != true) return;

            var imported = ItemExcelExchange.Import(dialog.FileName);
            if (imported == null)
            {
                MessageBox.Show(this, "The workbook does not contain a valid ShouTech Item Card map.", Title, MessageBoxButton.OK, MessageBoxImage.Warning);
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
                    ? "Item imported into the form. Review it and click Save to create the item."
                    : "Item imported into the form. Review the changes and click Save to update the item.",
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.ExcelImport_Click"); MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error); }
    }

    private void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (_currentId == 0) return;

        if (!DlgSvc.ConfirmDestructive(this, L("MatCard.ConfirmDelete", "Delete or disable this item?"), Title))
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
        return DlgSvc.ConfirmDestructive(this, L("MatCard.ConfirmDiscard", "Discard the unsaved changes to this item?"), Title, "Common.Discard", "Discard");
    }

    /// <summary>Numeric barcode + 1 preserving leading-zero width;
    /// non-numeric barcodes are never altered.</summary>
    internal static string? IncrementNumericBarcode(string? barcode)
    {
        var text = ToWesternDigits(barcode?.Trim() ?? string.Empty);
        if (text.Length == 0 || !text.All(char.IsDigit)) return null;
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ||
            value == long.MaxValue)
            return null;
        return (value + 1).ToString("D" + text.Length.ToString(CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture);
    }

    internal static int ResolveNavigationTarget(int currentIndex, int recordCount, int offset)
    {
        if (recordCount <= 0) return -1;
        if (offset == int.MinValue) return 0;
        if (offset == int.MaxValue) return recordCount - 1;
        // The blank new record sits at index recordCount; Next from
        // there stays on the new record instead of jumping back.
        if (currentIndex >= recordCount && offset > 0) return recordCount;
        return Math.Clamp(currentIndex + offset, 0, recordCount - 1);
    }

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
			title: L("Inventory.SearchItem", "Search Item"),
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
        // The selected color is persisted with the item record on save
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
            Filter = "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All|*.*",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true) return;
        try
        {
            if (new FileInfo(dialog.FileName).Length > 5 * 1024 * 1024)
            {
                MessageBox.Show(this, L("MatCard.ImageTooLarge", "The image is larger than 5 MB."),
                    Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var bytes = File.ReadAllBytes(dialog.FileName);
            LoadImageBytes(bytes); // validates decodability before accept
            _pendingImageData = bytes;
            _pendingImageMime = MimeOf(dialog.FileName);
            TxtImagePath.Text = dialog.FileName;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatCard.xaml.BrowseImage_Click");
            ImgPreview.Source = null;
        }
    }

    private void ClearImage_Click(object sender, RoutedEventArgs e)
    {
        _pendingImageData = null;
        _pendingImageMime = null;
        TxtImagePath.Clear();
        ImgPreview.Source = null;
    }

    private static string MimeOf(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".bmp" => "image/bmp",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            _ => "application/octet-stream"
        };

    private void LoadImageBytes(byte[] bytes)
    {
        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.StreamSource = new MemoryStream(bytes);
        bitmap.EndInit();
        bitmap.Freeze();
        ImgPreview.Source = bitmap;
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
            LoadImageBytes(File.ReadAllBytes(path));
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
//  ItemExcelExchange
//  Real .xlsx round-trip for one item card: a minimal OpenXML
//  workbook (zip + worksheet XML, inline strings) holding one
//  "Field | Value" row per scalar MatRec property. No external
//  spreadsheet library is needed; Excel/LibreOffice open the file
//  natively, and Import reads the same map back (inline strings,
//  shared strings, or plain values).
// ====================================================================
internal static class ItemExcelExchange
{
    private const string SheetName = "Item";

    public static void Export(string path, MatRepo.MatRec record)
    {
        var rows = new System.Text.StringBuilder();
        var row = 1;
        void AddRow(string field, string value)
        {
            rows.Append(CultureInfo.InvariantCulture, $"<row r=\"{row}\"><c r=\"A{row}\" t=\"inlineStr\"><is><t>{Escape(field)}</t></is></c><c r=\"B{row}\" t=\"inlineStr\"><is><t>{Escape(value)}</t></is></c></row>");
            row++;
        }
        AddRow("ShouTechItemCard", "1");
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
        if (!map.ContainsKey("ShouTechItemCard"))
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
