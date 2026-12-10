using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

public sealed class MatDirListItem
{
public enum Kind
{
Material,
Group
}


public Kind ItemKind { get; init; }

public long Id { get; init; }

public string Code { get; init; } = "";

public string Name { get; init; } = "";

public string NameEn { get; init; } = "";

public string? Category { get; init; }

public string? GroupCode { get; init; }

// Owner rule 2026-12-10: a material added to a category on its
// material card appears under that category. Category therefore
// wins; GroupCode is only a fallback for older records.
public string? DirectoryParentCode =>
    !string.IsNullOrWhiteSpace(Category) ? Category.Trim() : GroupCode?.Trim();

public string Status { get; init; } = "Active";

public string ItemType { get; init; } = "";

public bool IsService { get; init; }

public bool IsStocked { get; init; }

public bool IsPurchased { get; init; }

public bool IsSold { get; init; }

public bool IsProduced { get; init; }

public string DefaultUnit { get; init; } = "";

public string Barcode { get; init; } = "";

public decimal QtyOnHand { get; init; }

public string DisplayCode => LangDirSv.WesternDigits(Code);

public string DisplayName
{
    get
    {
        // Stored names only: Arabic UI prefers the stored Arabic/local
        // name; other languages prefer the stored English name when
        // one exists. Materials carry one stored name, so they fall
        // back to it without inventing a translation.
        var lang = App.CurrentLanguageCode ?? "en";
        if (lang.StartsWith("ar", StringComparison.OrdinalIgnoreCase))
            return LangDirSv.WesternDigits(string.IsNullOrWhiteSpace(Name) ? NameEn : Name);
        return LangDirSv.WesternDigits(string.IsNullOrWhiteSpace(NameEn) ? Name : NameEn);
    }
}

public string StatusLabel =>
    string.Equals(Status, "Inactive", StringComparison.OrdinalIgnoreCase)
        ? Loc.Get("MatCard.StatusInactive", "Inactive")
        : Loc.Get("MatCard.StatusActive", "Active");

public bool MatchesSearch(string? query) =>
    LookupSearch.MatchScore($"{Code} {Name} {NameEn}", query, Code) > 0;


}

/// <summary>
/// One node of the material directory tree (owner grid spec
/// item 6): a group (category) node carries child groups and
/// materials; a material node is a leaf. IsExpanded binds two-way
/// to the TreeViewItem so the template can swap the folder glyph
/// (closed / open) — modern Segoe MDL2 glyphs, per the owner's
/// modern-visuals rule.
/// </summary>
public sealed class MatDirNode : System.ComponentModel.INotifyPropertyChanged
{
    public MatDirNode(MatDirListItem item) => Item = item;

    public MatDirListItem Item { get; }

    public MatDirNode? Parent { get; set; }

    public ObservableCollection<MatDirNode> Children { get; } = new();

    public bool IsGroup => Item.ItemKind == MatDirListItem.Kind.Group;

    private bool _isExpanded;
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value)
                return;
            _isExpanded = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsExpanded)));
        }
    }

    private bool _isSelected;
    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value)
                return;
            _isSelected = value;
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(IsSelected)));
        }
    }

    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Material and category directory. The normal window is one window:
/// the material/category tree beside the category card (or the
/// selected material's summary, with the full MatCard as the deep
/// editor). View opens the same tree alone; document grids open it
/// as the material picker.
/// </summary>
public partial class MatDirWin : BaseWin, IInfoContextProvider, IWindowMode
{
    protected override string? ScheduleTintName => "Sand";

    public string ModeKey => _pickerMode ? "Picker" : _directoryMode ? "Directory" : "OneWindow";

    protected override string PrefKey => _pickerMode
        ? "MatDirWinPicker"
        : _directoryMode
            ? "MatDirWinDirectory"
            : "MatDirWin";

private readonly ObservableCollection<MatDirListItem> _all = new();
private readonly ObservableCollection<MatDirListItem> _view = new();
private readonly ObservableCollection<MatDirNode> _roots = new();

// Full category records (the CatWin/category path) and warehouses.
private List<MatRepo.MatGroupRec> _groupRecords = new();
private readonly List<MatRepo.WarehouseRec> _warehouses = new();

private MatRepo.MatGroupRec? _currentCategory;
private MatDirListItem? _currentMaterial;
private MatDirNode? _loadedNode;
private (MatDirListItem.Kind Kind, long Id)? _loadedSelection;
private string? _pendingImagePath;
private string? _newCategoryParentCode;
private bool _isNewCategory;
private bool _isEditingCategory;
private bool _categoryDirty;
private bool _suppressSelection;
private bool _suppressCategoryDirty;

// Picker mode (owner grid spec 2026-11-24 15:07 item 3): document
// grids whose typed material text matches nothing — or matches
// several materials — open THIS directory as the search window,
// pre-filtered with the typed text; double-click/Enter returns the
// chosen material. The directory is the search surface (the
// Al-Ameen pattern); no parallel lookup window exists.
private bool _pickerMode;

// Directory mode (View -> Material tree): the tree-only materials
// directory — search + folder tree, no card panel. Selecting a
// node (double-click / Enter / Open Card) opens it in the
// one-window directory + card.
private bool _directoryMode;

public MatDirListItem? PickedItem { get; private set; }

public static MatDirWin CreateDirectory()
{
    var win = new MatDirWin { _directoryMode = true };
    win.ApplyDirectoryMode();
    return win;
}

public static MatDirListItem? ShowPicker(Window owner, string? initialSearch)
{
    var win = new MatDirWin { Owner = owner };
    win.BeginPick(initialSearch);
    win.ShowDialog();
    return win.PickedItem;
}

private void BeginPick(string? initialSearch)
{
    _pickerMode = true;
    ApplyDirectoryMode();
    RbSearchMaterial.IsChecked = true;
    RbSearchCategory.IsEnabled = false;
    Reload();
    if (!string.IsNullOrWhiteSpace(initialSearch))
        TxtSearch.Text = initialSearch;
    TxtSearch.Focus();
    TxtSearch.SelectAll();
}

private void ApplyDirectoryMode()
{
    CardBorder.Visibility = Visibility.Collapsed;
    CardSplitter.Visibility = Visibility.Collapsed;
    CardColumn.Width = new GridLength(0);
    CardColumn.MinWidth = 0;
    ActionBorder.Visibility = Visibility.Collapsed;
    Width = 560;
    MinWidth = 420;
}

public MatDirWin()
{
    InitializeComponent();
    VisuId.ApplyWindow(this);

    AppHost.Localization.LanguageChanged += OnLanguageChanged;
    Closed += (_, _) => AppHost.Localization.LanguageChanged -= OnLanguageChanged;

    ApplyDirection();

    TvItems.ItemsSource = _roots;

    LoadWarehouses();
    Reload();
}

private static string T(string key, string fallback) => Loc.Get(key, fallback);

private static string Tf(string key, string fallback, params object[] args)
{
    var format = T(key, fallback);
    try { return string.Format(CultureInfo.CurrentCulture, format, args); }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatDirWin.Tf");
        return format;
    }
}

private void ApplyDirection()
{
    // Central direction mechanism (also applied by BaseWin); no local
    // language-prefix checks.
    LangDirSv.ApplyToWindow(this, App.CurrentLanguageCode);

    Title = T("Inventory.MaterialTree", "Material Directory");
    BtnSearch.Content = T("Buttons.Search", "Search");
    RbSearchMaterial.Content = T("Inventory.MaterialTreeTexts.SearchMaterial", "Material");
    RbSearchCategory.Content = T("Inventory.MaterialTreeTexts.SearchCategory", "Category");

    BtnExpandAll.Content = T("Inventory.MaterialTreeTexts.ExpandAll", "Expand all");
    BtnExpandAll.ToolTip = T("Inventory.MaterialTreeTexts.TipExpandAll", "Expand all material groups");
    BtnCollapseAll.Content = T("Inventory.MaterialTreeTexts.CollapseAll", "Collapse all");
    BtnCollapseAll.ToolTip = T("Inventory.MaterialTreeTexts.TipCollapseAll", "Collapse all material groups");

    BtnNewCategory.Content = T("Inventory.MaterialTreeTexts.NewCategory", "New category");
    BtnEdit.Content = T("Buttons.Edit", "Edit");
    BtnSaveCategory.Content = T("Buttons.Save", "Save");
    BtnDeleteCategory.Content = T("Inventory.MaterialTreeTexts.DeleteCategory", "Delete category");
    BtnNewMaterial.Content = T("Inventory.MaterialTreeTexts.NewMaterial", "New material");
    BtnPrint.Content = T("Buttons.Print", "Print");

    CtxOpen.Header = T("Inventory.MaterialTreeTexts.OpenCard", "Open Card");
    CtxNewCategory.Header = T("Inventory.MaterialTreeTexts.NewCategory", "New category");
    CtxNewMaterial.Header = T("Inventory.MaterialTreeTexts.NewMaterial", "New material");
    CtxEdit.Header = T("Buttons.Edit", "Edit");
    CtxSaveCategory.Header = T("Inventory.MaterialTreeTexts.SaveCategory", "Save category");
    CtxDeleteCategory.Header = T("Inventory.MaterialTreeTexts.DeleteCategory", "Delete category");
    CtxDeleteMaterial.Header = T("Inventory.MaterialTreeTexts.DeleteMaterial", "Delete material");
    CtxCopyCode.Header = T("Inventory.MaterialTreeTexts.CopyCode", "Copy Code");
    CtxCopyName.Header = T("Inventory.MaterialTreeTexts.CopyName", "Copy Name");
    CtxRefresh.Header = T("Buttons.Refresh", "Refresh");
    CtxPrint.Header = T("Buttons.Print", "Print");

    BtnCatPickImage.Content = T("CatWin.PickImage", "Choose Image...");
    BtnCatClearImage.Content = T("CatWin.ClearImage", "Remove Image");

    RefreshCardHeader();
    RefreshCategoryModeText();
}

private void OnLanguageChanged(object? sender, EventArgs e)
{
    ApplyDirection();
    ApplyFilter(loadSelection: false);
    RefreshLocalizedCardText();
}

private MatDirListItem? SelectedItem
    => (TvItems.SelectedItem as MatDirNode)?.Item;

private MatDirNode? SelectedNode
    => TvItems.SelectedItem as MatDirNode;

// Global Information Window provider (INFO_WINDOW_STUDY): a material
// node publishes its material; a group node publishes nothing (groups
// have no property sheet — the study's entity set has no group kind).
public InfoRef? CurrentInfoRef
    => SelectedItem is { ItemKind: MatDirListItem.Kind.Material } item
        ? new InfoRef(InfoKind.Material, Id: item.Id)
        : null;

public InfoContext? CurrentInfoContext => null;

private void LoadWarehouses()
{
    _warehouses.Clear();
    try
    {
        _warehouses.AddRange(MatRepo.LoadWarehouses());
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.LoadWarehouses");
        // The card can still be viewed; saving preserves the stored
        // warehouse while the combo has no items.
    }

    CmbCatWarehouse.ItemsSource = null;
    CmbCatWarehouse.ItemsSource = _warehouses;
}

private sealed record CategoryDraft(
    long? CategoryId,
    bool IsNew,
    bool IsEditing,
    string? ParentCode,
    string CardNo,
    string Code,
    string Name,
    string NameEn,
    string? Warehouse,
    string Specs,
    string Notes,
    string? ImagePath);

private CategoryDraft? CaptureCategoryDraft()
{
    if (!_categoryDirty)
        return null;
    return new CategoryDraft(
        _currentCategory?.Id,
        _isNewCategory,
        _isEditingCategory,
        _isNewCategory ? _newCategoryParentCode : _currentCategory?.ParentCode,
        TxtCatCardNo.Text ?? "",
        TxtCatCode.Text ?? "",
        TxtCatName.Text ?? "",
        TxtCatNameEn.Text ?? "",
        GetSelectedWarehouseValue(),
        TxtCatSpecs.Text ?? "",
        TxtCatNotes.Text ?? "",
        _pendingImagePath);
}

private void RestoreCategoryDraft(CategoryDraft draft)
{
    _currentCategory = draft.CategoryId.HasValue
        ? _groupRecords.FirstOrDefault(x => x.Id == draft.CategoryId.Value)
        : null;
    _currentMaterial = null;
    _isNewCategory = draft.IsNew;
    _isEditingCategory = draft.IsEditing;
    _newCategoryParentCode = draft.ParentCode;
    _pendingImagePath = draft.ImagePath;

    _suppressCategoryDirty = true;
    try
    {
        TxtCatCardNo.Text = draft.CardNo;
        TxtCatCode.Text = draft.Code;
        TxtCatName.Text = draft.Name;
        TxtCatNameEn.Text = draft.NameEn;
        TxtCatParent.Text = ParentDisplay(draft.ParentCode);
        SelectWarehouse(draft.Warehouse);
        TxtCatSpecs.Text = draft.Specs;
        TxtCatNotes.Text = draft.Notes;
        LoadCategoryImagePreview(draft.ImagePath);
    }
    finally
    {
        _suppressCategoryDirty = false;
    }

    _categoryDirty = true;
    CategoryPanel.Visibility = Visibility.Visible;
    MaterialPanel.Visibility = Visibility.Collapsed;
    TxtEmptyCard.Visibility = Visibility.Collapsed;
    RefreshCardHeader();
    RefreshCategoryModeText();
    SetCategoryFieldsEnabled(_isNewCategory || _isEditingCategory);
    UpdateActionState();

    if (draft.CategoryId.HasValue)
    {
        var node = FindNode(MatDirListItem.Kind.Group, draft.CategoryId.Value);
        if (node is not null)
            SelectNodeInternal(node, loadCard: false, promptDirty: false);
    }
}

private void Reload(long? selectGroupId = null, long? selectMaterialId = null)
{
    var draft = CaptureCategoryDraft();
    var previous = _loadedSelection;

    _all.Clear();
    _groupRecords = new();

    try
    {
        foreach (var m in MatRepo.LoadAll()
                     .OrderBy(x => x.Code, TreeHierarchy.CodeComparer).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id))
        {
            _all.Add(new MatDirListItem
            {
                ItemKind = MatDirListItem.Kind.Material,
                Id = m.Id,
                Code = m.Code,
                Name = m.Name,
                Category = m.Category,
                GroupCode = m.GroupCode,
                Status = m.Status,
                ItemType = m.ItemType,
                IsService = m.IsService,
                IsStocked = m.IsStocked,
                IsPurchased = m.IsPurchased,
                IsSold = m.IsSold,
                IsProduced = m.IsProduced,
                DefaultUnit = FirstNonEmpty(m.DefaultUnit, m.SalesUnit, m.Unit1),
                Barcode = FirstNonEmpty(m.Unit1Barcode, m.Unit2Barcode, m.Unit3Barcode, m.Unit4Barcode, m.Unit5Barcode),
                QtyOnHand = m.QtyOnHand
            });
        }

        _groupRecords = MatRepo.LoadGroups()
            .Where(x => !x.IsDeleted)
            .OrderBy(x => x.Code, TreeHierarchy.CodeComparer)
            .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(x => x.CardNo)
            .ToList();

        foreach (var g in _groupRecords)
        {
            _all.Add(new MatDirListItem
            {
                ItemKind = MatDirListItem.Kind.Group,
                Id = g.Id,
                Code = g.Code,
                Name = g.Name,
                NameEn = g.NameEn,
                Status = g.Status
            });
        }
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.Reload");
        MessageBox.Show(
            this,
            T("Inventory.MaterialTreeTexts.LoadFailed", "Could not load the material directory."),
            Title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    ApplyFilter(loadSelection: false);

    if (draft is not null)
    {
        RestoreCategoryDraft(draft);
        return;
    }

    MatDirNode? target = null;
    if (selectGroupId.HasValue)
        target = FindNode(MatDirListItem.Kind.Group, selectGroupId.Value);
    else if (selectMaterialId.HasValue)
        target = FindNode(MatDirListItem.Kind.Material, selectMaterialId.Value);
    else if (previous.HasValue)
        target = FindNode(previous.Value.Kind, previous.Value.Id);

    target ??= _roots.FirstOrDefault();
    if (target is not null)
        SelectNodeInternal(target, loadCard: true, promptDirty: false);
    else
        ShowEmptyCard();
}

private static string FirstNonEmpty(params string?[] values)
    => values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim() ?? "";

// ------------------------------------------------------------------
// Tree building (owner grid spec item 6). Groups nest by their
// parent_code; materials attach through materials.category; a
// material with no category sits at the root; a group may be
// empty. Search follows the material/category choice: a matching
// category keeps its children, a matching material keeps its
// ancestor categories.
// ------------------------------------------------------------------

private static bool Matches(MatDirListItem item, string q)
    => item.MatchesSearch(q);

private void ApplyFilter(bool loadSelection = true)
{
    var q = TxtSearch.Text?.Trim() ?? "";

    _suppressSelection = true;
    try
    {
        _roots.Clear();
        _view.Clear();

        var materialsById = _all
            .Where(x => x.ItemKind == MatDirListItem.Kind.Material)
            .ToDictionary(x => x.Id);
        var groupItemsById = _all
            .Where(x => x.ItemKind == MatDirListItem.Kind.Group)
            .ToDictionary(x => x.Id);

        // Group nodes keyed by code (parent linkage is by code).
        var groupNodes = new Dictionary<string, MatDirNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in _groupRecords.OrderBy(x => x.Code, TreeHierarchy.CodeComparer).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.CardNo))
        {
            if (groupItemsById.TryGetValue(g.Id, out var item))
                groupNodes[g.Code] = new MatDirNode(item);
        }

        // Nest valid sub-groups under their parents. Missing parents,
        // self-links and cycle-closing edges remain visible as root nodes.
        var nested = TreeHierarchy.GetNestedCodes(
            _groupRecords.Select(g => (g.Code, g.ParentCode)));
        foreach (var g in _groupRecords)
        {
            if (nested.Contains(g.Code)
                && !string.IsNullOrWhiteSpace(g.ParentCode)
                && groupNodes.TryGetValue(g.ParentCode!, out var parent)
                && groupNodes.TryGetValue(g.Code, out var child)
                && !ReferenceEquals(parent, child))
            {
                child.Parent = parent;
                parent.Children.Add(child);
            }
        }

        // Category is the directory parent selected on the material card;
        // GroupCode remains a fallback for older records.
        var categorizedMaterialIds = new HashSet<long>();
        foreach (var material in materialsById.Values.OrderBy(x => x.Code, TreeHierarchy.CodeComparer).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id))
        {
            var parentCode = ResolveCategoryCode(material.Category)
                ?? ResolveCategoryCode(material.GroupCode);
            if (string.IsNullOrWhiteSpace(parentCode)
                || !groupNodes.TryGetValue(parentCode, out var parent))
                continue;

            var node = new MatDirNode(material) { Parent = parent };
            parent.Children.Add(node);
            categorizedMaterialIds.Add(material.Id);
        }

        var topLevel = new List<MatDirNode>();
        foreach (var g in _groupRecords.OrderBy(x => x.Code, TreeHierarchy.CodeComparer).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.CardNo))
        {
            if (!nested.Contains(g.Code) && groupNodes.TryGetValue(g.Code, out var node))
                topLevel.Add(node);
        }
        foreach (var m in materialsById.Values
                     .Where(x => !categorizedMaterialIds.Contains(x.Id))
                     .OrderBy(x => x.Code, TreeHierarchy.CodeComparer).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id))
        {
            topLevel.Add(new MatDirNode(m));
        }

        foreach (var node in topLevel)
        {
            var kept = string.IsNullOrEmpty(q) ? node : Prune(node, q);
            if (kept is not null)
            {
                _roots.Add(kept);
                FlattenInto(kept, _view);
            }
        }
    }
    finally
    {
        _suppressSelection = false;
    }

    if (_categoryDirty)
    {
        var loaded = _loadedSelection.HasValue
            ? FindNode(_loadedSelection.Value.Kind, _loadedSelection.Value.Id)
            : null;
        if (loaded is not null)
            SelectNodeInternal(loaded, loadCard: false, promptDirty: false);
        return;
    }

    if (!loadSelection)
        return;

    var target = _loadedSelection.HasValue
        ? FindNode(_loadedSelection.Value.Kind, _loadedSelection.Value.Id)
        : null;
    target ??= _roots.FirstOrDefault();
    if (target is not null)
        SelectNodeInternal(target, loadCard: true, promptDirty: false);
    else if (!_pickerMode && !_directoryMode)
        ShowEmptyCard();
}

/// <summary>Returns the node to keep under a search filter (the
/// node itself, with pruned children), or null to drop it.</summary>
private MatDirNode? Prune(MatDirNode node, string q)
{
    var categorySearch = RbSearchCategory.IsChecked == true;

    if (!node.IsGroup)
        return !categorySearch && Matches(node.Item, q) ? node : null;

    if (categorySearch && Matches(node.Item, q))
    {
        node.IsExpanded = true;
        return node; // a matching category keeps all of its children
    }

    var keptChildren = new List<MatDirNode>();
    foreach (var child in node.Children)
    {
        var kept = Prune(child, q);
        if (kept is not null)
            keptChildren.Add(kept);
    }
    if (keptChildren.Count == 0)
        return null;

    node.Children.Clear();
    foreach (var child in keptChildren)
        node.Children.Add(child);
    node.IsExpanded = true;
    return node;
}

private static void FlattenInto(MatDirNode node, ObservableCollection<MatDirListItem> target)
{
    target.Add(node.Item);
    foreach (var child in node.Children)
        FlattenInto(child, target);
}

private MatDirNode? FindNode(MatDirListItem.Kind kind, long id)
{
    foreach (var root in _roots)
    {
        var found = FindNode(root, kind, id);
        if (found is not null)
            return found;
    }
    return null;
}

private static MatDirNode? FindNode(MatDirNode node, MatDirListItem.Kind kind, long id)
{
    if (node.Item.ItemKind == kind && node.Item.Id == id)
        return node;
    foreach (var child in node.Children)
    {
        var found = FindNode(child, kind, id);
        if (found is not null)
            return found;
    }
    return null;
}

public bool TrySelectNode(MatDirListItem.Kind kind, long id)
{
    var node = FindNode(kind, id);
    return node is not null && SelectNodeInternal(node, loadCard: true, promptDirty: true);
}

private bool IsLoadedNode(MatDirNode node)
    => _loadedSelection.HasValue
       && _loadedSelection.Value.Kind == node.Item.ItemKind
       && _loadedSelection.Value.Id == node.Item.Id;

private bool SelectNodeInternal(MatDirNode node, bool loadCard, bool promptDirty)
{
    if (promptDirty && _categoryDirty && !IsLoadedNode(node) && !PromptDiscardCategory())
    {
        ReselectLoadedNode();
        return false;
    }

    _suppressSelection = true;
    try
    {
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
            parent.IsExpanded = true;
        node.IsSelected = true;
    }
    finally
    {
        _suppressSelection = false;
    }

    if (loadCard)
        LoadNode(node);
    else
    {
        _loadedNode = node;
        _loadedSelection = (node.Item.ItemKind, node.Item.Id);
    }
    return true;
}

private void ReselectLoadedNode()
{
    _suppressSelection = true;
    try
    {
        if (SelectedNode is { } selected && !ReferenceEquals(selected, _loadedNode))
            selected.IsSelected = false;
        if (_loadedNode is not null)
        {
            for (var parent = _loadedNode.Parent; parent is not null; parent = parent.Parent)
                parent.IsExpanded = true;
            _loadedNode.IsSelected = true;
        }
    }
    finally
    {
        _suppressSelection = false;
    }
}

private void Tv_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
{
    if (_suppressSelection)
        return;
    if (e.NewValue is not MatDirNode node)
        return;

    if (_categoryDirty && !IsLoadedNode(node) && !PromptDiscardCategory())
    {
        ReselectLoadedNode();
        return;
    }

    LoadNode(node);
    PublishInfoSelection();
}

private void LoadNode(MatDirNode node)
{
    _loadedNode = node;
    _loadedSelection = (node.Item.ItemKind, node.Item.Id);

    if (_pickerMode || _directoryMode)
    {
        UpdateActionState();
        return;
    }

    if (node.IsGroup)
    {
        var record = _groupRecords.FirstOrDefault(x => x.Id == node.Item.Id);
        if (record is not null)
            ShowCategory(record);
        else
            ShowEmptyCard();
    }
    else
    {
        ShowMaterialSummary(node.Item);
    }
}

private void ShowEmptyCard()
{
    _currentCategory = null;
    _currentMaterial = null;
    _isNewCategory = false;
    _isEditingCategory = false;
    _categoryDirty = false;
    CategoryPanel.Visibility = Visibility.Collapsed;
    MaterialPanel.Visibility = Visibility.Collapsed;
    TxtEmptyCard.Visibility = Visibility.Visible;
    RefreshCardHeader();
    UpdateActionState();
}

private void RefreshCardHeader()
{
    if (TxtCardHeader is null)
        return;
    TxtCardHeader.Text = MaterialPanel.Visibility == Visibility.Visible
        ? T("Inventory.MaterialTreeTexts.MaterialSummary", "Material summary")
        : CategoryPanel.Visibility == Visibility.Visible
            ? T("Inventory.MaterialTreeTexts.CategoryCard", "Category card")
            : T("Inventory.MaterialTreeTexts.SelectNode", "Select a category or material.");
}

private void RefreshCategoryModeText()
{
    if (TxtCatMode is null)
        return;
    TxtCatMode.Text = _isNewCategory
        ? T("CatWin.ModeNew", "New")
        : _isEditingCategory
            ? T("Inventory.MaterialTreeTexts.ModeEdit", "Edit")
            : T("CatWin.ModeView", "View");
}

private void RefreshLocalizedCardText()
{
    RefreshCardHeader();
    RefreshCategoryModeText();
    if (CategoryPanel.Visibility == Visibility.Visible)
    {
        var parentCode = _isNewCategory ? _newCategoryParentCode : _currentCategory?.ParentCode;
        TxtCatParent.Text = ParentDisplay(parentCode);
    }
    if (_currentMaterial is not null && MaterialPanel.Visibility == Visibility.Visible)
        ShowMaterialSummary(_currentMaterial);
}

// ------------------------------------------------------------------
// Category card
// ------------------------------------------------------------------

private static string DisplayGroupName(MatRepo.MatGroupRec record)
{
    var lang = App.CurrentLanguageCode ?? "en";
    if (lang.StartsWith("ar", StringComparison.OrdinalIgnoreCase))
        return string.IsNullOrWhiteSpace(record.Name) ? record.NameEn : record.Name;
    return string.IsNullOrWhiteSpace(record.NameEn) ? record.Name : record.NameEn;
}

private string ParentDisplay(string? parentCode)
{
    if (string.IsNullOrWhiteSpace(parentCode))
        return T("CatWin.NoParent", "No parent");
    var parent = _groupRecords.FirstOrDefault(x =>
        string.Equals(x.Code, parentCode.Trim(), StringComparison.OrdinalIgnoreCase));
    return parent is null
        ? parentCode.Trim()
        : $"{parent.Code}  {DisplayGroupName(parent)}";
}

private void ShowCategory(MatRepo.MatGroupRec record)
{
    _currentCategory = record;
    _currentMaterial = null;
    _isNewCategory = false;
    _isEditingCategory = false;
    _newCategoryParentCode = null;
    _pendingImagePath = record.ImagePath;

    _suppressCategoryDirty = true;
    try
    {
        TxtCatCardNo.Text = record.CardNo.ToString(CultureInfo.InvariantCulture);
        TxtCatCode.Text = record.Code ?? "";
        TxtCatName.Text = record.Name ?? "";
        TxtCatNameEn.Text = record.NameEn ?? "";
        TxtCatParent.Text = ParentDisplay(record.ParentCode);
        SelectWarehouse(record.Warehouse);
        TxtCatSpecs.Text = record.GeneralSpecs ?? "";
        TxtCatNotes.Text = record.Notes ?? "";
        LoadCategoryImagePreview(record.ImagePath);
    }
    finally
    {
        _suppressCategoryDirty = false;
    }

    _categoryDirty = false;
    CategoryPanel.Visibility = Visibility.Visible;
    MaterialPanel.Visibility = Visibility.Collapsed;
    TxtEmptyCard.Visibility = Visibility.Collapsed;
    RefreshCardHeader();
    RefreshCategoryModeText();
    SetCategoryFieldsEnabled(false);
    UpdateActionState();
}

private void PrepareNewCategory(string? parentCode)
{
    _currentCategory = null;
    _currentMaterial = null;
    _loadedNode = null;
    _loadedSelection = null;
    _isNewCategory = true;
    _isEditingCategory = true;
    _newCategoryParentCode = string.IsNullOrWhiteSpace(parentCode) ? null : parentCode.Trim();
    _pendingImagePath = null;

    _suppressSelection = true;
    try
    {
        if (SelectedNode is { } selected)
            selected.IsSelected = false;
    }
    finally
    {
        _suppressSelection = false;
    }

    _suppressCategoryDirty = true;
    try
    {
        TxtCatCardNo.Text = NextCategoryCardNoPreview();
        TxtCatCode.Text = NextCategoryCode();
        TxtCatName.Text = "";
        TxtCatNameEn.Text = "";
        TxtCatParent.Text = ParentDisplay(_newCategoryParentCode);
        SelectDefaultWarehouse();
        TxtCatSpecs.Text = "";
        TxtCatNotes.Text = "";
        LoadCategoryImagePreview(null);
    }
    finally
    {
        _suppressCategoryDirty = false;
    }

    _categoryDirty = true;
    CategoryPanel.Visibility = Visibility.Visible;
    MaterialPanel.Visibility = Visibility.Collapsed;
    TxtEmptyCard.Visibility = Visibility.Collapsed;
    RefreshCardHeader();
    RefreshCategoryModeText();
    SetCategoryFieldsEnabled(true);
    UpdateActionState();
    TxtCatCode.Focus();
    TxtCatCode.SelectAll();
}

private static string NextCategoryCardNoPreview()
{
    try
    {
        return MatRepo.GetNextGroupCardNoPreview().ToString(CultureInfo.InvariantCulture);
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.NextCategoryCardNoPreview");
        return "";
    }
}

private static string NextCategoryCode()
{
    try
    {
        return MatRepo.NextGroupCode();
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.NextCategoryCode");
        return "";
    }
}

private void BeginEditCategory()
{
    if (_isNewCategory || _currentCategory is null)
        return;
    if (!RequirePermission(PermCat.Inventory.CategoryUpdate))
        return;
    _isEditingCategory = true;
    RefreshCategoryModeText();
    SetCategoryFieldsEnabled(true);
    UpdateActionState();
    TxtCatCode.Focus();
}

private void SetCategoryFieldsEnabled(bool enabled)
{
    TxtCatCode.IsEnabled = enabled;
    TxtCatName.IsEnabled = enabled;
    TxtCatNameEn.IsEnabled = enabled;
    CmbCatWarehouse.IsEnabled = enabled;
    TxtCatSpecs.IsEnabled = enabled;
    TxtCatNotes.IsEnabled = enabled;
    BtnCatPickImage.IsEnabled = enabled;
    BtnCatClearImage.IsEnabled = enabled;
}

private void CategoryField_Changed(object sender, TextChangedEventArgs e)
{
    if (_suppressCategoryDirty || (!_isNewCategory && !_isEditingCategory))
        return;
    _categoryDirty = true;
    UpdateActionState();
}

private void CategoryWarehouse_Changed(object sender, SelectionChangedEventArgs e)
{
    if (_suppressCategoryDirty || (!_isNewCategory && !_isEditingCategory))
        return;
    _categoryDirty = true;
    UpdateActionState();
}

private void SelectWarehouse(string? codeOrName)
{
    if (_warehouses.Count == 0)
    {
        CmbCatWarehouse.SelectedItem = null;
        return;
    }

    MatRepo.WarehouseRec? match = null;
    if (!string.IsNullOrWhiteSpace(codeOrName))
    {
        var needle = codeOrName.Trim();
        match = _warehouses.FirstOrDefault(w =>
            string.Equals(w.Code.ToString(CultureInfo.InvariantCulture), needle, StringComparison.OrdinalIgnoreCase)
            || string.Equals(w.CardNo.ToString(CultureInfo.InvariantCulture), needle, StringComparison.OrdinalIgnoreCase)
            || string.Equals(w.Name, needle, StringComparison.OrdinalIgnoreCase)
            || string.Equals(w.NameEn, needle, StringComparison.OrdinalIgnoreCase));
    }

    CmbCatWarehouse.SelectedItem = match
        ?? _warehouses.FirstOrDefault(w => w.IsDefault)
        ?? _warehouses[0];
}

private void SelectDefaultWarehouse()
{
    CmbCatWarehouse.SelectedItem = _warehouses.FirstOrDefault(w => w.IsDefault)
        ?? _warehouses.FirstOrDefault();
}

private string? GetSelectedWarehouseValue()
{
    if (CmbCatWarehouse.SelectedItem is MatRepo.WarehouseRec warehouse)
        return warehouse.Code.ToString(CultureInfo.InvariantCulture);
    return _warehouses.Count == 0 ? _currentCategory?.Warehouse : null;
}

private void PickCategoryImage_Click(object sender, RoutedEventArgs e)
{
    try
    {
        var dialog = new OpenFileDialog
        {
            Title = T("CatWin.PickImageTitle", "Choose Item Image"),
            Filter = T("CatWin.ImageFilter", "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*"),
            CheckFileExists = true
        };
        if (dialog.ShowDialog(this) != true)
            return;
        _pendingImagePath = dialog.FileName;
        LoadCategoryImagePreview(_pendingImagePath);
        _categoryDirty = true;
        UpdateActionState();
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.PickCategoryImage");
        MessageBox.Show(this, T("CatWin.ImageFailed", "Could not load the image."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}

private void ClearCategoryImage_Click(object sender, RoutedEventArgs e)
{
    _pendingImagePath = null;
    LoadCategoryImagePreview(null);
    _categoryDirty = true;
    UpdateActionState();
}

private void LoadCategoryImagePreview(string? path)
{
    try
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            ImgCatPreview.Source = null;
            return;
        }

        var bitmap = new BitmapImage();
        bitmap.BeginInit();
        bitmap.CacheOption = BitmapCacheOption.OnLoad;
        bitmap.UriSource = new Uri(path, UriKind.Absolute);
        bitmap.DecodePixelWidth = 160;
        bitmap.EndInit();
        bitmap.Freeze();
        ImgCatPreview.Source = bitmap;
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.LoadCategoryImagePreview");
        ImgCatPreview.Source = null;
    }
}

private bool ValidateCategoryInput()
{
    if (string.IsNullOrWhiteSpace(TxtCatCode.Text))
    {
        MessageBox.Show(this, T("CatWin.CodeRequired", "Item code is required."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        TxtCatCode.Focus();
        return false;
    }
    if (string.IsNullOrWhiteSpace(TxtCatName.Text))
    {
        MessageBox.Show(this, T("CatWin.NameRequired", "Item name is required."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        TxtCatName.Focus();
        return false;
    }

    var code = TxtCatCode.Text.Trim();
    var excludeId = _isNewCategory ? (long?)null : _currentCategory?.Id;
    if (_groupRecords.Any(x =>
            string.Equals(x.Code?.Trim(), code, StringComparison.OrdinalIgnoreCase)
            && (!excludeId.HasValue || x.Id != excludeId.Value)))
    {
        MessageBox.Show(this, T("CatWin.CodeDuplicate", "Item code already exists."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        TxtCatCode.Focus();
        return false;
    }
    return true;
}

private MatRepo.MatGroupRec BuildCategoryRecord()
{
    var source = _currentCategory;
    return new MatRepo.MatGroupRec
    {
        Id = source?.Id ?? 0,
        CardNo = source?.CardNo ?? 0,
        Code = TxtCatCode.Text.Trim(),
        Name = TxtCatName.Text.Trim(),
        NameEn = TxtCatNameEn.Text.Trim(),
        ParentCode = _isNewCategory ? _newCategoryParentCode : source?.ParentCode,
        Warehouse = GetSelectedWarehouseValue(),
        Notes = TxtCatNotes.Text.Trim(),
        IsSalesClass = source?.IsSalesClass ?? false,
        IsDeleted = false,
        Status = source?.Status ?? "Active",
        DisplayOrder = source?.DisplayOrder ?? 0,
        Description = source?.Description ?? "",
        LinkedCount = source?.LinkedCount ?? 0,
        CreatedBy = source?.CreatedBy,
        CreatedAt = source?.CreatedAt,
        UpdatedBy = source?.UpdatedBy,
        UpdatedAt = source?.UpdatedAt,
        GeneralSpecs = TxtCatSpecs.Text.Trim(),
        ImagePath = _pendingImagePath
    };
}

private void SaveCategory_Click(object sender, RoutedEventArgs e)
{
    if (!_isNewCategory && !_isEditingCategory)
        return;
    if (!RequirePermission(_isNewCategory ? PermCat.Inventory.CategoryCreate : PermCat.Inventory.CategoryUpdate))
        return;
    if (!ValidateCategoryInput())
        return;

    try
    {
        var saved = MatRepo.SaveGroup(BuildCategoryRecord(), _isNewCategory);
        _categoryDirty = false;
        Reload(selectGroupId: saved.Id);
        MessageBox.Show(this, T("CatWin.Saved", "Item saved successfully."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.SaveCategory");
        MessageBox.Show(this, T("CatWin.NotSaved", "Item was not saved."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}

private void DeleteCategory_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode || _directoryMode || _isNewCategory || _currentCategory is null)
        return;
    if (!RequirePermission(PermCat.Inventory.CategoryDelete))
        return;

    
        if (!DlgSvc.ConfirmDestructive(this, Tf("CatWin.DeleteConfirm", "Delete item {0} - {1}?", _currentCategory.Code, DisplayGroupName(_currentCategory)), T("CatWin.DeleteConfirmTitle", "Confirm Delete")))
        return;

    try
    {
        MatRepo.SoftDeleteGroup(_currentCategory.Id);
        _categoryDirty = false;
        Reload();
        MessageBox.Show(this, T("CatWin.Deleted", "Item deleted."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.DeleteCategory");
        MessageBox.Show(this, T("CatWin.NotDeleted", "Item was not deleted."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}

private bool PromptDiscardCategory()
{
    return DlgSvc.ConfirmDestructive(this, T("Inventory.MaterialTreeTexts.DiscardChanges", "Discard unsaved changes?"), Title);
}

private string? ParentCodeForNewCategory()
{
    var node = SelectedNode ?? _loadedNode;
    if (node is null)
        return _currentCategory?.Code;
    if (node.IsGroup)
        return node.Item.Code;
    if (node.Parent is { IsGroup: true } parent)
        return parent.Item.Code;
    return ResolveCategoryCode(node.Item.DirectoryParentCode);
}

private string? ResolveCategoryCode(string? category)
{
    if (string.IsNullOrWhiteSpace(category))
        return null;
    var value = category.Trim();
    var byCode = _groupRecords.FirstOrDefault(x => string.Equals(x.Code, value, StringComparison.OrdinalIgnoreCase));
    if (byCode is not null)
        return byCode.Code;
    if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        return _groupRecords.FirstOrDefault(x => x.Id == id)?.Code;
    return null;
}

private void NewCategory_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode || _directoryMode)
        return;
    if (!RequirePermission(PermCat.Inventory.CategoryCreate))
        return;
    if (_categoryDirty && !PromptDiscardCategory())
        return;
    PrepareNewCategory(ParentCodeForNewCategory());
}

// ------------------------------------------------------------------
// Material summary and card
// ------------------------------------------------------------------

private string ResolveCategoryDisplay(MatDirListItem item)
{
    var parentCode = item.DirectoryParentCode;
    if (string.IsNullOrWhiteSpace(parentCode))
        return "-";
    var code = ResolveCategoryCode(parentCode);
    var record = code is null
        ? null
        : _groupRecords.FirstOrDefault(x => string.Equals(x.Code, code, StringComparison.OrdinalIgnoreCase));
    return record is null ? parentCode : $"{record.Code}  {DisplayGroupName(record)}";
}

private void ShowMaterialSummary(MatDirListItem item)
{
    _currentMaterial = item;
    _currentCategory = null;
    _isNewCategory = false;
    _isEditingCategory = false;
    _categoryDirty = false;

    TxtMatCode.Text = item.Code;
    TxtMatName.Text = item.DisplayName;
    TxtMatCategory.Text = ResolveCategoryDisplay(item);
    TxtMatStatus.Text = item.StatusLabel;
    TxtMatType.Text = !string.IsNullOrWhiteSpace(item.ItemType)
        ? item.ItemType
        : item.IsService
            ? T("Inventory.MaterialTreeTexts.Service", "Service")
            : item.IsStocked
                ? T("Inventory.MaterialTreeTexts.Stocked", "Stocked")
                : T("Inventory.MaterialTreeTexts.NotStocked", "Not stocked");
    TxtMatUnit.Text = string.IsNullOrWhiteSpace(item.DefaultUnit) ? "-" : item.DefaultUnit;
    TxtMatBarcode.Text = string.IsNullOrWhiteSpace(item.Barcode) ? "-" : item.Barcode;
    TxtMatStock.Text = item.IsService || !item.IsStocked
        ? T("Inventory.MaterialTreeTexts.NotStocked", "Not stocked")
        : $"{item.QtyOnHand.ToString(CultureInfo.CurrentCulture)} {item.DefaultUnit}".Trim();

    var flags = new List<string>();
    if (item.IsService) flags.Add(T("Inventory.MaterialTreeTexts.Service", "Service"));
    if (item.IsStocked) flags.Add(T("Inventory.MaterialTreeTexts.Stocked", "Stocked"));
    if (item.IsPurchased) flags.Add(T("Inventory.MaterialTreeTexts.Purchasable", "Purchasable"));
    if (item.IsSold) flags.Add(T("Inventory.MaterialTreeTexts.Sellable", "Sellable"));
    if (item.IsProduced) flags.Add(T("Inventory.MaterialTreeTexts.Produced", "Produced"));
    TxtMatFlags.Text = flags.Count == 0 ? "-" : string.Join(" · ", flags);

    CategoryPanel.Visibility = Visibility.Collapsed;
    MaterialPanel.Visibility = Visibility.Visible;
    TxtEmptyCard.Visibility = Visibility.Collapsed;
    RefreshCardHeader();
    UpdateActionState();
}

private void NewMaterial_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode || _directoryMode)
        return;
    if (!RequirePermission(PermCat.Inventory.ItemCreate))
        return;

    var selected = SelectedNode ?? _loadedNode;
    var parentGroupCode = selected is null
        ? null
        : selected.IsGroup
            ? selected.Item.Code
            : selected.Parent is { IsGroup: true } parent
                ? parent.Item.Code
                : null;

    var window = new MatCard
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.SetNewGroup(parentGroupCode);
    window.Closed += (_, _) => Reload();
    window.Show();
}

private void OpenMaterialCard(MatDirListItem item)
{
    var window = new MatCard
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.Closed += (_, _) => Reload(selectMaterialId: item.Id);
    window.OpenMaterial(item.Id);
    window.Show();
}

private void DeleteMaterial_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode || _directoryMode)
        return;
    if (SelectedItem is not { ItemKind: MatDirListItem.Kind.Material } item)
        return;
    if (!RequirePermission(PermCat.Inventory.ItemDelete))
        return;

    if (!DlgSvc.ConfirmDestructive(this, T("MatCard.ConfirmDelete", "Delete or disable the material?") + "\n" + item.Code + " — " + item.DisplayName, Title))
    {
        return;
    }

    try
    {
        MatRepo.SoftDelete(item.Id);
        Reload();
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.DeleteMaterial");
        MessageBox.Show(this, T("Inventory.MaterialTreeTexts.DeleteMaterialFailed", "The material was not deleted."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}

// ------------------------------------------------------------------
// Actions and navigation
// ------------------------------------------------------------------

private bool RequirePermission(string permission)
{
    if (AppHost.Permissions.Has(permission))
        return true;
    AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "MatDirWin.RequirePermission");
    MessageBox.Show(this, T("Inventory.MaterialTreeTexts.PermissionDenied", "You do not have permission for this action."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
    return false;
}

private void UpdateActionState()
{
    WarnDirty = _categoryDirty;

    if (BtnNewCategory is null)
        return;

    var normal = !_pickerMode && !_directoryMode;
    var hasCategory = _currentCategory is not null && !_isNewCategory;
    var hasMaterial = _currentMaterial is not null;

    BtnNewCategory.IsEnabled = normal && AppHost.Permissions.Has(PermCat.Inventory.CategoryCreate);
    BtnEdit.IsEnabled = normal && (hasMaterial || hasCategory);
    BtnSaveCategory.IsEnabled = normal && (_isNewCategory || _isEditingCategory);
    BtnDeleteCategory.IsEnabled = normal && hasCategory && AppHost.Permissions.Has(PermCat.Inventory.CategoryDelete);
    BtnNewMaterial.IsEnabled = normal && AppHost.Permissions.Has(PermCat.Inventory.ItemCreate);
    BtnPrint.IsEnabled = _view.Count > 0;
}

private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
{
    ApplyFilter();
}

private void SearchKind_Checked(object sender, RoutedEventArgs e)
{
    if (TxtSearch is not null)
        ApplyFilter();
}

private void Search_Click(object sender, RoutedEventArgs e)
{
    ApplyFilter();
}

private void Refresh_Click(object sender, RoutedEventArgs e)
{
    if (_categoryDirty && !PromptDiscardCategory())
        return;
    _categoryDirty = false;
    LoadWarehouses();
    Reload();
}

private void ExpandAll_Click(object sender, RoutedEventArgs e)
{
    SetExpandedAll(true);
}

private void CollapseAll_Click(object sender, RoutedEventArgs e)
{
    SetExpandedAll(false);
}

private void SetExpandedAll(bool expanded)
{
    foreach (var root in _roots)
        SetExpandedRecursive(root, expanded);
}

private static void SetExpandedRecursive(MatDirNode node, bool expanded)
{
    node.IsExpanded = expanded;
    foreach (var child in node.Children)
        SetExpandedRecursive(child, expanded);
}

private void Open_Click(object sender, RoutedEventArgs e)
{
    OpenSelected();
}

private void Edit_Click(object sender, RoutedEventArgs e)
{
    if (SelectedItem is { ItemKind: MatDirListItem.Kind.Material } item)
        OpenMaterialCard(item);
    else
        BeginEditCategory();
}

private void Tv_DoubleClick(object sender, MouseButtonEventArgs e)
{
    OpenSelected();
}

private void Tv_KeyDown(object sender, KeyEventArgs e)
{
    if (e.Key == Key.Enter)
    {
        OpenSelected();
        e.Handled = true;
    }
    else if (e.Key == Key.Delete)
    {
        if (SelectedItem is { ItemKind: MatDirListItem.Kind.Group })
            DeleteCategory_Click(sender, e);
        else
            DeleteMaterial_Click(sender, e);
        e.Handled = true;
    }
    else if (e.Key == Key.Insert)
    {
        if (SelectedItem is { ItemKind: MatDirListItem.Kind.Group })
            NewCategory_Click(sender, e);
        else
            NewMaterial_Click(sender, e);
        e.Handled = true;
    }
    else if (e.Key == Key.F5)
    {
        Refresh_Click(sender, e);
        e.Handled = true;
    }
}

private void OpenSelected()
{
    if (SelectedItem is not { } item)
        return;

    if (_pickerMode && item.ItemKind == MatDirListItem.Kind.Material)
    {
        PickedItem = item;
        DialogResult = true;
        Close();
        return;
    }

    if (_directoryMode)
    {
        OpenOneWindowAtSelected(item);
        return;
    }

    if (item.ItemKind == MatDirListItem.Kind.Material)
        OpenMaterialCard(item);
    else
        BeginEditCategory();
}

private void OpenOneWindowAtSelected(MatDirListItem item)
{
    var existing = System.Windows.Application.Current.Windows
        .OfType<MatDirWin>()
        .FirstOrDefault(w => !ReferenceEquals(w, this) && w.IsVisible && w.ModeKey == "OneWindow");
    if (existing is not null)
    {
        if (existing.TrySelectNode(item.ItemKind, item.Id))
        {
            existing.Activate();
            Close();
        }
        else
        {
            existing.Activate();
        }
        return;
    }

    var window = new MatDirWin { Owner = Owner };
    window.TrySelectNode(item.ItemKind, item.Id);
    window.Show();
    window.Activate();
    Close();
}

private void Print_Click(object sender, RoutedEventArgs e)
{
  try
  {
    var dialog = new PrintDialog();
    if (dialog.ShowDialog() != true)
        return;

    var document = new FlowDocument
    {
        PagePadding = new Thickness(40),
        FlowDirection = FlowDirection,
        FontFamily = VisuId.ResolveFontFamily("ApplicationFontFamily", "Segoe UI"),
        FontSize = VisuId.ResolveFontSize(11)
    };
    document.Blocks.Add(new Paragraph(new Run(Title))
    {
        FontSize = VisuId.ResolveFontSize(18),
        FontWeight = FontWeights.Bold,
        TextAlignment = TextAlignment.Center
    });
    document.Blocks.Add(new Paragraph(new Run(
        DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)))
    {
        TextAlignment = TextAlignment.Right
    });

    foreach (var item in _view)
    {
        document.Blocks.Add(new Paragraph(new Run(
            $"{item.Code}    {item.DisplayName}    {item.StatusLabel}"))
        {
            Margin = new Thickness(0, 1, 0, 1),
            TextAlignment = TextAlignment.Left
        });
    }

    dialog.PrintDocument(
        ((IDocumentPaginatorSource)document).DocumentPaginator,
        Title);
  }
  catch (Exception ex)
  {
    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatDirWin.Print");
    MessageBox.Show(this, T("Inventory.MaterialTreeTexts.PrintFailed", "Printing failed."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
  }
}

private void Ctx_Opened(object sender, RoutedEventArgs e)
{
    var item = SelectedItem;
    var normal = !_pickerMode && !_directoryMode;

    CtxOpen.IsEnabled = item is not null;
    CtxNewCategory.IsEnabled = normal && AppHost.Permissions.Has(PermCat.Inventory.CategoryCreate);
    CtxNewMaterial.IsEnabled = normal && AppHost.Permissions.Has(PermCat.Inventory.ItemCreate);
    CtxEdit.IsEnabled = normal && item is not null;
    CtxSaveCategory.IsEnabled = normal && (_isNewCategory || _isEditingCategory);
    CtxDeleteCategory.IsEnabled = normal && item is { ItemKind: MatDirListItem.Kind.Group }
        && AppHost.Permissions.Has(PermCat.Inventory.CategoryDelete);
    CtxDeleteMaterial.IsEnabled = normal && item is { ItemKind: MatDirListItem.Kind.Material }
        && AppHost.Permissions.Has(PermCat.Inventory.ItemDelete);
    CtxCopyCode.IsEnabled = item is not null;
    CtxCopyName.IsEnabled = item is not null;
}

private void CopyCode_Click(object sender, RoutedEventArgs e)
{
    if (SelectedItem is { } item && !string.IsNullOrEmpty(item.Code))
        Clipboard.SetText(item.Code);
}

private void CopyName_Click(object sender, RoutedEventArgs e)
{
    if (SelectedItem is { } item)
        Clipboard.SetText(item.DisplayName ?? "");
}

protected override void OnClosed(EventArgs e)
{
    AppHost.Localization.LanguageChanged -= OnLanguageChanged;
    base.OnClosed(e);
}

protected override void ApplyLocalizedText()
{
    ApplyDirection();
    ApplyFilter(loadSelection: false);
    RefreshLocalizedCardText();
}

}
