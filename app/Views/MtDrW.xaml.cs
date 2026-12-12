using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

public sealed class MatDirListItem
{
public enum Kind
{
Material,
Category
}


public Kind ItemKind { get; init; }

public long Id { get; init; }

public string? CategoryId { get; init; }

public string Code { get; init; } = "";

public string Name { get; init; } = "";

public string NameEn { get; init; } = "";

public string? Category { get; init; }

public string? GroupCode { get; init; }

// Only the product category controls directory ancestry.
public string? DirectoryParentCode =>
    string.IsNullOrWhiteSpace(Category) ? null : Category.Trim();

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
/// item 6): a category node carries child categories and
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

    public bool IsCategory => Item.ItemKind == MatDirListItem.Kind.Category;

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
/// Materials directory: search and the category/material tree only.
/// It contains no category card and no material summary; opening a
/// node opens the separate CatWin or MatCard window. Document grids
/// open the same directory as the material picker.
/// </summary>
public partial class MatDirWin : BaseWin, IInfoContextProvider, IWindowMode
{
    protected override string? ScheduleTintName => "Sand";

    public string ModeKey => _pickerMode ? "Picker" : "Directory";

    protected override string PrefKey => _pickerMode
        ? "MatDirWinPicker"
        : "MatDirWinDirectory";

private readonly ObservableCollection<MatDirListItem> _all = new();
private readonly ObservableCollection<MatDirListItem> _view = new();
private readonly ObservableCollection<MatDirNode> _roots = new();

// Category records are needed only to build the directory tree.
private List<MatRepo.ProductCategoryRec> _categoryRecords = new();
private MatDirNode? _loadedNode;
private (MatDirListItem.Kind Kind, long Id)? _loadedSelection;
private bool _suppressSelection;

// Picker mode (owner grid spec 2026-11-24 15:07 item 3): document
// grids whose typed material text matches nothing — or matches
// several materials — open THIS directory as the search window,
// pre-filtered with the typed text; double-click/Enter returns the
// chosen material. The directory is the search surface (the
// Al-Ameen pattern); no parallel lookup window exists.
private bool _pickerMode;


public MatDirListItem? PickedItem { get; private set; }

public static MatDirWin CreateDirectory() => new();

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
    RbSearchMaterial.IsChecked = true;
    RbSearchCategory.IsEnabled = false;
    Reload();
    if (!string.IsNullOrWhiteSpace(initialSearch))
        TxtSearch.Text = initialSearch;
    TxtSearch.Focus();
    TxtSearch.SelectAll();
}

public MatDirWin()
{
    InitializeComponent();
    VisuId.ApplyWindow(this);

    AppHost.Localization.LanguageChanged += OnLanguageChanged;
    Closed += (_, _) => AppHost.Localization.LanguageChanged -= OnLanguageChanged;

    ApplyDirection();

    TvItems.ItemsSource = _roots;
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


    CtxOpen.Header = T("Inventory.MaterialTreeTexts.OpenCard", "Open Card");
    CtxNewCategory.Header = T("Inventory.MaterialTreeTexts.NewCategory", "New category");
    CtxNewMaterial.Header = T("Inventory.MaterialTreeTexts.NewMaterial", "New material");
    CtxEdit.Header = T("Buttons.Edit", "Edit");
    CtxDeleteCategory.Header = T("Inventory.MaterialTreeTexts.DeleteCategory", "Delete category");
    CtxDeleteMaterial.Header = T("Inventory.MaterialTreeTexts.DeleteMaterial", "Delete material");
    CtxCopyCode.Header = T("Inventory.MaterialTreeTexts.CopyCode", "Copy Code");
    CtxCopyName.Header = T("Inventory.MaterialTreeTexts.CopyName", "Copy Name");
    CtxRefresh.Header = T("Buttons.Refresh", "Refresh");
    CtxPrint.Header = T("Buttons.Print", "Print");


}

private void OnLanguageChanged(object? sender, EventArgs e)
{
    ApplyDirection();
    ApplyFilter(loadSelection: false);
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

private void Reload(string? selectCategoryId = null, long? selectMaterialId = null)
{
    var previous = _loadedSelection;

    _all.Clear();
    _categoryRecords = new();

    try
    {
        foreach (var material in MatRepo.LoadAll()
                     .OrderBy(item => item.Code, TreeHierarchy.CodeComparer)
                     .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(item => item.Id))
        {
            _all.Add(new MatDirListItem
            {
                ItemKind = MatDirListItem.Kind.Material,
                Id = material.Id,
                Code = material.Code,
                Name = material.Name,
                Category = material.Category,
                GroupCode = material.GroupCode,
                Status = material.Status,
                ItemType = material.ItemType,
                IsService = material.IsService,
                IsStocked = material.IsStocked,
                IsPurchased = material.IsPurchased,
                IsSold = material.IsSold,
                IsProduced = material.IsProduced,
                DefaultUnit = FirstNonEmpty(material.DefaultUnit, material.SalesUnit, material.Unit1),
                Barcode = FirstNonEmpty(material.Unit1Barcode, material.Unit2Barcode, material.Unit3Barcode, material.Unit4Barcode, material.Unit5Barcode),
                QtyOnHand = material.QtyOnHand
            });
        }

        _categoryRecords = MatRepo.LoadProductCategories(includeInactive: true)
            .OrderBy(item => item.Code, TreeHierarchy.CodeComparer)
            .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        foreach (var category in _categoryRecords)
        {
            _all.Add(new MatDirListItem
            {
                ItemKind = MatDirListItem.Kind.Category,
                Id = StableCategoryKey(category.Id),
                CategoryId = category.Id,
                Code = category.Code,
                Name = category.Name,
                NameEn = category.NameEn,
                Status = category.IsActive ? "Active" : "Inactive"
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

    MatDirNode? target = null;
    if (!string.IsNullOrWhiteSpace(selectCategoryId))
        target = FindNode(MatDirListItem.Kind.Category, StableCategoryKey(selectCategoryId));
    else if (selectMaterialId.HasValue)
        target = FindNode(MatDirListItem.Kind.Material, selectMaterialId.Value);
    else if (previous.HasValue)
        target = FindNode(previous.Value.Kind, previous.Value.Id);

    target ??= _roots.FirstOrDefault();
    if (target is not null)
        SelectNodeInternal(target);
}

private static long StableCategoryKey(string categoryId)
{
    unchecked
    {
        ulong hash = 14695981039346656037UL;
        foreach (var character in categoryId)
        {
            hash ^= character;
            hash *= 1099511628211UL;
        }
        return (long)(hash & 0x7FFFFFFFFFFFFFFFUL);
    }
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
        var categoryItemsById = _all
            .Where(x => x.ItemKind == MatDirListItem.Kind.Category)
            .ToDictionary(x => x.CategoryId!, StringComparer.OrdinalIgnoreCase);

        // Category nodes come from product_categories; offer groups are not directory parents.
        var categoryNodes = new Dictionary<string, MatDirNode>(StringComparer.OrdinalIgnoreCase);
        foreach (var category in _categoryRecords)
        {
            if (categoryItemsById.TryGetValue(category.Id, out var item))
                categoryNodes[category.Code] = new MatDirNode(item);
        }

        var categoryById = _categoryRecords.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var parentCodeByCategory = _categoryRecords.ToDictionary(
            item => item.Code,
            item => !string.IsNullOrWhiteSpace(item.ParentCategoryId)
                && categoryById.TryGetValue(item.ParentCategoryId, out var parentCategory)
                    ? parentCategory.Code
                    : null,
            StringComparer.OrdinalIgnoreCase);
        var nested = TreeHierarchy.GetNestedCodes(
            _categoryRecords.Select(item => (item.Code, parentCodeByCategory[item.Code])));

        foreach (var category in _categoryRecords)
        {
            var parentCode = parentCodeByCategory[category.Code];
            if (nested.Contains(category.Code)
                && !string.IsNullOrWhiteSpace(parentCode)
                && categoryNodes.TryGetValue(parentCode, out var parent)
                && categoryNodes.TryGetValue(category.Code, out var child)
                && !ReferenceEquals(parent, child))
            {
                child.Parent = parent;
                parent.Children.Add(child);
            }
        }

        var categorizedMaterialIds = new HashSet<long>();
        foreach (var material in materialsById.Values
                     .OrderBy(item => item.Code, TreeHierarchy.CodeComparer)
                     .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                     .ThenBy(item => item.Id))
        {
            var parentCode = ResolveCategoryCode(material.Category);
            if (string.IsNullOrWhiteSpace(parentCode)
                || !categoryNodes.TryGetValue(parentCode, out var parent))
                continue;

            var node = new MatDirNode(material) { Parent = parent };
            parent.Children.Add(node);
            categorizedMaterialIds.Add(material.Id);
        }

        var topLevel = new List<MatDirNode>();
        foreach (var category in _categoryRecords
                     .OrderBy(item => item.Code, TreeHierarchy.CodeComparer)
                     .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            if (!nested.Contains(category.Code) && categoryNodes.TryGetValue(category.Code, out var node))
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

    if (!loadSelection)
        return;

    var target = _loadedSelection.HasValue
        ? FindNode(_loadedSelection.Value.Kind, _loadedSelection.Value.Id)
        : null;
    target ??= _roots.FirstOrDefault();
    if (target is not null)
        SelectNodeInternal(target);
}

/// <summary>Returns the node to keep under a search filter (the
/// node itself, with pruned children), or null to drop it.</summary>
private MatDirNode? Prune(MatDirNode node, string q)
{
    var categorySearch = RbSearchCategory.IsChecked == true;

    if (!node.IsCategory)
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
    return node is not null && SelectNodeInternal(node);
}

private bool SelectNodeInternal(MatDirNode node)
{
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

    _loadedNode = node;
    _loadedSelection = (node.Item.ItemKind, node.Item.Id);
    return true;
}

private void Tv_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
{
    if (_suppressSelection)
        return;
    if (e.NewValue is not MatDirNode node)
        return;

    _loadedNode = node;
    _loadedSelection = (node.Item.ItemKind, node.Item.Id);
    PublishInfoSelection();
}

private static string DisplayCategoryName(MatRepo.ProductCategoryRec record)
    => record.Name;

private void DeleteCategory_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode || SelectedItem is not { ItemKind: MatDirListItem.Kind.Category } item)
        return;
    var record = _categoryRecords.FirstOrDefault(x => string.Equals(x.Id, item.CategoryId, StringComparison.OrdinalIgnoreCase));
    if (record is null)
        return;
    if (!RequirePermission(PermCat.Inventory.CategoryDelete))
        return;

    
        if (!DlgSvc.ConfirmDestructive(this, Tf("CatWin.DeleteConfirm", "Delete category {0} - {1}?", record.Code, DisplayCategoryName(record)), T("CatWin.DeleteConfirmTitle", "Confirm Delete")))
        return;

    try
    {
        MatRepo.SoftDeleteProductCategory(record.Id);
        Reload();
        MessageBox.Show(this, T("CatWin.Deleted", "Item deleted."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.DeleteCategory");
        MessageBox.Show(this, T("CatWin.NotDeleted", "Item was not deleted."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}

private string? ParentCategoryIdForNewCategory()
{
    var node = SelectedNode ?? _loadedNode;
    if (node is null)
        return null;
    if (node.IsCategory)
        return node.Item.CategoryId;
    if (node.Parent is { IsCategory: true } parent)
        return parent.Item.CategoryId;
    var code = ResolveCategoryCode(node.Item.DirectoryParentCode);
    return _categoryRecords.FirstOrDefault(item =>
        string.Equals(item.Code, code, StringComparison.OrdinalIgnoreCase))?.Id;
}

private string? ResolveCategoryCode(string? category)
{
    if (string.IsNullOrWhiteSpace(category))
        return null;
    var value = category.Trim();
    var byCode = _categoryRecords.FirstOrDefault(item =>
        string.Equals(item.Code, value, StringComparison.OrdinalIgnoreCase));
    if (byCode is not null)
        return byCode.Code;
    return _categoryRecords.FirstOrDefault(item =>
        string.Equals(item.Id, value, StringComparison.OrdinalIgnoreCase))?.Code;
}

private void NewCategory_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode)
        return;
    if (!RequirePermission(PermCat.Inventory.CategoryCreate))
        return;

    var window = new CatWin
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.SetNewParentCategoryId(ParentCategoryIdForNewCategory());
    window.Closed += (_, _) => Reload();
    window.Show();
}

private void OpenCategoryCard(MatDirListItem item, bool beginEdit = false)
{
    var window = new CatWin
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.OpenCategory(item.CategoryId ?? string.Empty, beginEdit);
    window.Closed += (_, _) => Reload(selectCategoryId: item.CategoryId);
    window.Show();
}

private void NewMaterial_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode)
        return;
    if (!RequirePermission(PermCat.Inventory.ItemCreate))
        return;

    var selected = SelectedNode ?? _loadedNode;
    var parentCategoryCode = selected is null
        ? null
        : selected.IsCategory
            ? selected.Item.Code
            : selected.Parent is { IsCategory: true } parent
                ? parent.Item.Code
                : null;

    var window = new MatCard
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.SetNewCategory(parentCategoryCode);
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
    if (_pickerMode)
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
    if (_pickerMode)
        return;
    if (SelectedItem is { ItemKind: MatDirListItem.Kind.Material } item)
        OpenMaterialCard(item);
    else if (SelectedItem is { ItemKind: MatDirListItem.Kind.Category } category)
        OpenCategoryCard(category, beginEdit: true);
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
        if (SelectedItem is { ItemKind: MatDirListItem.Kind.Category })
            DeleteCategory_Click(sender, e);
        else
            DeleteMaterial_Click(sender, e);
        e.Handled = true;
    }
    else if (e.Key == Key.Insert)
    {
        if (SelectedItem is { ItemKind: MatDirListItem.Kind.Category })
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

    if (_pickerMode)
    {
        if (item.ItemKind == MatDirListItem.Kind.Material)
        {
            PickedItem = item;
            DialogResult = true;
            Close();
        }
        return;
    }

    if (item.ItemKind == MatDirListItem.Kind.Material)
        OpenMaterialCard(item);
    else
        OpenCategoryCard(item);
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
    var normal = !_pickerMode;

    CtxOpen.IsEnabled = item is not null;
    CtxNewCategory.IsEnabled = normal && AppHost.Permissions.Has(PermCat.Inventory.CategoryCreate);
    CtxNewMaterial.IsEnabled = normal && AppHost.Permissions.Has(PermCat.Inventory.ItemCreate);
    CtxEdit.IsEnabled = normal && item is not null;
    CtxDeleteCategory.IsEnabled = normal && item is { ItemKind: MatDirListItem.Kind.Category }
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
}

}
