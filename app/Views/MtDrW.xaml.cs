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
private List<MatRepo.MatGroupRec> _groupRecords = new();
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
    BtnOpen.Content = T("Inventory.MaterialTreeTexts.OpenCard", "Open");
    BtnRefresh.Content = T("Buttons.Refresh", "Refresh");
    BtnClose.Content = T("Common.Close", "Close");
    RbSearchMaterial.Content = T("Inventory.MaterialTreeTexts.SearchMaterial", "Material");
    RbSearchCategory.Content = T("Inventory.MaterialTreeTexts.SearchCategory", "Category");

    BtnOpen.Content = T("Buttons.Open", "Open");
    BtnEdit.Content = T("Buttons.Edit", "Edit");
    BtnRefresh.Content = T("Buttons.Refresh", "Refresh");
    BtnClose.Content = T("Buttons.Close", "Close");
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

private void Reload(long? selectGroupId = null, long? selectMaterialId = null)
{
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

    MatDirNode? target = null;
    if (selectGroupId.HasValue)
        target = FindNode(MatDirListItem.Kind.Group, selectGroupId.Value);
    else if (selectMaterialId.HasValue)
        target = FindNode(MatDirListItem.Kind.Material, selectMaterialId.Value);
    else if (previous.HasValue)
        target = FindNode(previous.Value.Kind, previous.Value.Id);

    target ??= _roots.FirstOrDefault();
    if (target is not null)
        SelectNodeInternal(target);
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

    if (!loadSelection)
        return;

    // Searching moves to the first matching row and highlights it
    // (owner rule 2026-12-16); without a query the loaded record
    // (or the first root) stays selected as before.
    MatDirNode? target = null;
    if (!string.IsNullOrEmpty(q))
        target = FindFirstMatch();
    if (target is null && _loadedSelection.HasValue)
        target = FindNode(_loadedSelection.Value.Kind, _loadedSelection.Value.Id);
    target ??= _roots.FirstOrDefault();
    if (target is not null)
        SelectNodeInternal(target);
}

private MatDirNode? FindFirstMatch()
{
    var categorySearch = RbSearchCategory.IsChecked == true;
    foreach (var root in _roots)
    {
        var found = FindFirstMatch(root, categorySearch);
        if (found is not null)
            return found;
    }
    return null;
}

private MatDirNode? FindFirstMatch(MatDirNode node, bool categorySearch)
{
    var q = TxtSearch.Text?.Trim() ?? "";
    if (node.IsGroup == categorySearch && Matches(node.Item, q))
        return node;
    foreach (var child in node.Children)
    {
        var found = FindFirstMatch(child, categorySearch);
        if (found is not null)
            return found;
    }
    return null;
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
    // Scroll the highlighted row into view once its container
    // exists (containers are generated after layout).
    Dispatcher.BeginInvoke(new Action(() =>
    {
        if (FindTreeViewItem(TvItems, node) is { } item)
            item.BringIntoView();
    }), System.Windows.Threading.DispatcherPriority.Background);
    return true;
}

private static TreeViewItem? FindTreeViewItem(ItemsControl parent, MatDirNode node)
{
    if (parent.ItemContainerGenerator.ContainerFromItem(node) is TreeViewItem direct)
        return direct;
    foreach (var child in parent.Items)
    {
        if (parent.ItemContainerGenerator.ContainerFromItem(child) is TreeViewItem container
            && FindTreeViewItem(container, node) is { } found)
            return found;
    }
    return null;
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

private static string DisplayGroupName(MatRepo.MatGroupRec record)
{
    var lang = App.CurrentLanguageCode ?? "en";
    if (lang.StartsWith("ar", StringComparison.OrdinalIgnoreCase))
        return string.IsNullOrWhiteSpace(record.Name) ? record.NameEn : record.Name;
    return string.IsNullOrWhiteSpace(record.NameEn) ? record.Name : record.NameEn;
}

private void DeleteCategory_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode || SelectedItem is not { ItemKind: MatDirListItem.Kind.Group } item)
        return;
    var record = _groupRecords.FirstOrDefault(x => x.Id == item.Id);
    if (record is null)
        return;
    if (!RequirePermission(PermCat.Inventory.CategoryDelete))
        return;

    
        if (!DlgSvc.ConfirmDestructive(this, Tf("CatWin.DeleteConfirm", "Delete item {0} - {1}?", record.Code, DisplayGroupName(record)), T("CatWin.DeleteConfirmTitle", "Confirm Delete")))
        return;

    try
    {
        MatRepo.SoftDeleteGroup(record.Id);
        Reload();
        MessageBox.Show(this, T("CatWin.Deleted", "Item deleted."), Title, MessageBoxButton.OK, MessageBoxImage.Information);
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "MatDirWin.DeleteCategory");
        MessageBox.Show(this, T("CatWin.NotDeleted", "Item was not deleted."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}

private string? ParentCodeForNewCategory()
{
    var node = SelectedNode ?? _loadedNode;
    if (node is null)
        return null;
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
    if (_pickerMode)
        return;
    if (!RequirePermission(PermCat.Inventory.CategoryCreate))
        return;

    var window = new CatWin
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.SetNewParentCode(ParentCodeForNewCategory());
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
    window.OpenCategory(item.Id, beginEdit);
    window.Closed += (_, _) => Reload(selectGroupId: item.Id);
    window.Show();
}

private void NewMaterial_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode)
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
    SelectFirstMatch();
}

private void Close_Click(object sender, RoutedEventArgs e) => Close();

// Enter in the material search field must search/open (owner
// directive 2026-12-16): search, select + highlight the first
// matching node and move focus to the tree, where Enter opens it.
private void TxtSearch_PreviewKeyDown(object sender, KeyEventArgs e)
{
    if (e.Key != Key.Enter)
        return;
    e.Handled = true;
    ApplyFilter();
    if (SelectFirstMatch())
        TvItems.Focus();
}

private bool SelectFirstMatch()
{
    var q = TxtSearch.Text?.Trim() ?? "";
    MatDirNode? node = null;
    var stack = new Stack<MatDirNode>(_roots.Reverse());
    while (stack.Count > 0 && node is null)
    {
        var current = stack.Pop();
        if (q.Length == 0 || Matches(current.Item, q))
            node = current;
        else
            foreach (var child in current.Children.Reverse())
                stack.Push(child);
    }
    if (node is null)
        return false;
    for (var parent = node.Parent; parent is not null; parent = parent.Parent)
        parent.IsExpanded = true;
    return SelectNodeInternal(node);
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
    else if (SelectedItem is { ItemKind: MatDirListItem.Kind.Group } category)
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
}

}
