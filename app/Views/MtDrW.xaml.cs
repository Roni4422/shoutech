using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

public sealed class MatDirListItem
{
public enum Kind
{
Item,
Group
}


public Kind ItemKind { get; init; }

public long Id { get; init; }

public string Code { get; init; } = "";

public string Name { get; init; } = "";

public string NameEn { get; init; } = "";

public string? Class { get; init; }

// Owner rule 2026-12-10/17: a item appears under the CLASS
// chosen on its item card. The itemsGroup field is a
// different entity and never places it in the class tree.
public string? DirectoryParentCode =>
    !string.IsNullOrWhiteSpace(Class) ? Class.Trim() : null;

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
        // one exists. Items carry one stored name, so they fall
        // back to it without inventing a translation.
        var lang = App.CurrentLanguageCode ?? "en";
        if (lang.StartsWith("ar", StringComparison.OrdinalIgnoreCase))
            return LangDirSv.WesternDigits(string.IsNullOrWhiteSpace(Name) ? NameEn : Name);
        return LangDirSv.WesternDigits(string.IsNullOrWhiteSpace(NameEn) ? Name : NameEn);
    }
}

// Service items are marked in the directory (owner neighbour
// rule): sellable/purchasable but never stock, so the tree says so
// beside the status instead of presenting them as stocked goods.
public string StatusLabel
{
    get
    {
        var status = string.Equals(Status, "Inactive", StringComparison.OrdinalIgnoreCase)
            ? Loc.Get("MatCard.StatusInactive", "Inactive")
            : Loc.Get("MatCard.StatusActive", "Active");
        return IsService
            ? Loc.Get("Inventory.ItemTreeTexts.Service", "Service") + " \u00B7 " + status
            : status;
    }
}

public bool MatchesSearch(string? query) =>
    LookupSearch.MatchScore($"{Code} {Name} {NameEn}", query, Code) > 0;


}

/// <summary>
/// One node of the item directory tree (owner grid spec
/// item 6): a group (class) node carries child groups and
/// items; a item node is a leaf. IsExpanded binds two-way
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
/// Items directory (دليل المواد): search and the class/item
/// tree only. Owner 2026-12-18: opens tall so most items show;
/// the bottom bar carries ONLY Close - all work is right-mouse, and
/// item card / edit / delete all open MatCard (class
/// equivalents open ClsWin). It contains no class card and no
/// item summary. Document grids open the same directory as the
/// item picker.
/// </summary>
public partial class MatDirWin : BaseWin, IInfoContextProvider, IWindowMode
{
    protected override string? ScheduleTintName => "Sand";

    public string ModeKey => _pickerMode ? "Picker" : "Directory";

    // Geometry key bumped 2026-12-18 so the new tall opening size
    // is not overridden by the old short saved geometry; after this
    // first open the user's own size wins again as usual.
    protected override string PrefKey => _pickerMode
        ? "MatDirWinPickerTall"
        : "MatDirWinDirectoryTall";

    // Tall first open (owner 2026-12-18): exempt from the 50%
    // work-area cap; BaseWin still trims to the work area itself.
    protected override bool WorkAreaCapExempt => true;

    // Bottom bar is Close only; the central six-button pass must
    // not re-add operation buttons here.
    protected override bool CloseOnlyActionBar => true;

private readonly ObservableCollection<MatDirListItem> _all = new();
private readonly ObservableCollection<MatDirListItem> _view = new();
private readonly ObservableCollection<MatDirNode> _roots = new();

// Class records are needed only to build the directory tree.
private List<MatRepo.MatGroupRec> _groupRecords = new();
private MatDirNode? _loadedNode;
private (MatDirListItem.Kind Kind, long Id)? _loadedSelection;
private bool _suppressSelection;

// Picker mode (owner grid spec 2026-11-24 15:07 item 3): document
// grids whose typed item text matches nothing — or matches
// several items — open THIS directory as the search window,
// pre-filtered with the typed text; double-click/Enter returns the
// chosen item. The directory is the search surface (the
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
    RbSearchItem.IsChecked = true;
    RbSearchClass.IsEnabled = false;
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

    Title = T("Inventory.ItemTree", "Item Directory");
    BtnClose.Content = T("Buttons.Close", "Close");
    RbSearchItem.Content = T("Inventory.ItemTreeTexts.SearchItem", "Item");
    RbSearchClass.Content = T("Inventory.ItemTreeTexts.SearchClass", "Class");
    BtnExpandAll.Content = T("Inventory.ItemTreeTexts.ExpandAll", "Expand all");
    BtnExpandAll.ToolTip = T("Inventory.ItemTreeTexts.TipExpandAll", "Expand all classes");
    BtnCollapseAll.Content = T("Inventory.ItemTreeTexts.CollapseAll", "Collapse all");
    BtnCollapseAll.ToolTip = T("Inventory.ItemTreeTexts.TipCollapseAll", "Collapse all classes");


    // Menu wording follows the selected node kind (item card /
    // edit item / delete item vs class card / edit class /
    // delete class); Ctx_Opened refreshes it on every open.
    RefreshContextHeaders();
    CtxNewItem.Header = T("Inventory.ItemTreeTexts.NewItem", "New item");
    CtxDuplicate.Header = T("Inventory.ItemTreeTexts.DuplicateItem", "Duplicate item");
    CtxRenumber.Header = T("Inventory.ItemTreeTexts.RenumberPerClass", "Renumber per class");
    CtxMovement.Header = T("Inventory.ItemTreeTexts.Movement", "Item movement");
    CtxStockByWarehouse.Header = T("Inventory.ItemTreeTexts.StockByWarehouse", "Stock by warehouse");
    CtxPrintBarcode.Header = T("Inventory.ItemTreeTexts.PrintBarcode", "Print barcode / label");
    CtxInformation.Header = T("Inventory.ItemTreeTexts.Information", "Information");
    CtxNewClass.Header = T("Inventory.ItemTreeTexts.NewClass", "New class");
    CtxCopyCode.Header = T("Inventory.ItemTreeTexts.CopyCode", "Copy Code");
    CtxCopyName.Header = T("Inventory.ItemTreeTexts.CopyName", "Copy Name");
    CtxCopyBarcode.Header = T("Inventory.ItemTreeTexts.CopyBarcode", "Copy Barcode");
    CtxExpandAll.Header = T("Inventory.ItemTreeTexts.ExpandAll", "Expand all");
    CtxCollapseAll.Header = T("Inventory.ItemTreeTexts.CollapseAll", "Collapse all");
    CtxRefresh.Header = T("Buttons.Refresh", "Refresh");
    CtxPrint.Header = T("Buttons.Print", "Print");
    CtxExport.Header = T("Inventory.ItemTreeTexts.ExportDirectory", "Export directory");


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

// Global Information Window provider (INFO_WINDOW_STUDY): a item
// node publishes its item; a group node publishes nothing (groups
// have no property sheet — the study's entity set has no group kind).
public InfoRef? CurrentInfoRef
    => SelectedItem is { ItemKind: MatDirListItem.Kind.Item } item
        ? new InfoRef(InfoKind.Item, Id: item.Id)
        : null;

public InfoContext? CurrentInfoContext => null;

private void Reload(long? selectGroupId = null, long? selectItemId = null)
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
                ItemKind = MatDirListItem.Kind.Item,
                Id = m.Id,
                Code = m.Code,
                Name = m.Name,
                Class = m.Class,
                Status = m.Status,
                ItemType = m.ItemType,
                IsService = m.IsService,
                IsStocked = m.IsStocked,
                IsPurchased = m.IsPurchased,
                IsSold = m.IsSold,
                IsProduced = m.IsProduced,
                DefaultUnit = FirstNonEmpty(m.DefaultUnit, m.SalesUnit, m.Unit1),
                Barcode = MatRepo.FirstUnitBarcode(m),
                QtyOnHand = m.QtyOnHand
            });
        }

        _groupRecords = MatRepo.LoadClasses()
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
            T("Inventory.ItemTreeTexts.LoadFailed", "Could not load the item directory."),
            Title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }

    ApplyFilter(loadSelection: false);

    MatDirNode? target = null;
    if (selectGroupId.HasValue)
        target = FindNode(MatDirListItem.Kind.Group, selectGroupId.Value);
    else if (selectItemId.HasValue)
        target = FindNode(MatDirListItem.Kind.Item, selectItemId.Value);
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
// parent_code; items attach through items.class_code; a
// item with no class sits at the root; a group may be
// empty. Search follows the item/class choice: a matching
// class keeps its children, a matching item keeps its
// ancestor classes.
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

        var itemsById = _all
            .Where(x => x.ItemKind == MatDirListItem.Kind.Item)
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

        // Class is the directory parent selected on the item card;
        // itemsGroup never places a item in the class tree.
        var classifiedItemIds = new HashSet<long>();
        foreach (var item in itemsById.Values.OrderBy(x => x.Code, TreeHierarchy.CodeComparer).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id))
        {
            var parentCode = ResolveClassCode(item.Class);
            if (string.IsNullOrWhiteSpace(parentCode)
                || !groupNodes.TryGetValue(parentCode, out var parent))
                continue;

            var node = new MatDirNode(item) { Parent = parent };
            parent.Children.Add(node);
            classifiedItemIds.Add(item.Id);
        }

        var topLevel = new List<MatDirNode>();
        foreach (var g in _groupRecords.OrderBy(x => x.Code, TreeHierarchy.CodeComparer).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.CardNo))
        {
            if (!nested.Contains(g.Code) && groupNodes.TryGetValue(g.Code, out var node))
                topLevel.Add(node);
        }
        foreach (var m in itemsById.Values
                     .Where(x => !classifiedItemIds.Contains(x.Id))
                     .OrderBy(x => x.Code, TreeHierarchy.CodeComparer).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Id))
        {
            topLevel.Add(new MatDirNode(m));
        }

        // Directory ordering (owner 2026-12-18): by class, then code,
        // then name - classes first within a parent, items under
        // their class in code/name order, at every level.
        foreach (var node in topLevel)
            SortChildren(node);
        topLevel.Sort(CompareNodes);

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
    var classSearch = RbSearchClass.IsChecked == true;
    foreach (var root in _roots)
    {
        var found = FindFirstMatch(root, classSearch);
        if (found is not null)
            return found;
    }
    return null;
}

private MatDirNode? FindFirstMatch(MatDirNode node, bool classSearch)
{
    var q = TxtSearch.Text?.Trim() ?? "";
    if (node.IsGroup == classSearch && Matches(node.Item, q))
        return node;
    foreach (var child in node.Children)
    {
        var found = FindFirstMatch(child, classSearch);
        if (found is not null)
            return found;
    }
    return null;
}

/// <summary>Returns the node to keep under a search filter (the
/// node itself, with pruned children), or null to drop it.</summary>
private MatDirNode? Prune(MatDirNode node, string q)
{
    var classSearch = RbSearchClass.IsChecked == true;

    if (!node.IsGroup)
        return !classSearch && Matches(node.Item, q) ? node : null;

    if (classSearch && Matches(node.Item, q))
    {
        node.IsExpanded = true;
        return node; // a matching class keeps all of its children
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

/// <summary>Directory order: classes before items, then code
/// (natural code order), then name, then id. Pure seam for tests.</summary>
internal static int CompareNodes(MatDirNode a, MatDirNode b)
{
    if (a.IsGroup != b.IsGroup)
        return a.IsGroup ? -1 : 1;
    var byCode = TreeHierarchy.CodeComparer.Compare(a.Item.Code, b.Item.Code);
    if (byCode != 0)
        return byCode;
    var byName = StringComparer.CurrentCultureIgnoreCase.Compare(
        a.Item.Name, b.Item.Name);
    return byName != 0 ? byName : a.Item.Id.CompareTo(b.Item.Id);
}

private static void SortChildren(MatDirNode node)
{
    var sorted = node.Children.OrderBy(c => c, Comparer<MatDirNode>.Create(CompareNodes)).ToList();
    node.Children.Clear();
    foreach (var child in sorted)
    {
        node.Children.Add(child);
        SortChildren(child);
    }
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

private void DeleteClass_Click(object sender, RoutedEventArgs e)
{
    // Class delete happens only in the Class Card, like item
    // delete in MatCard (owner 2026-12-18 neighbour consistency).
    if (_pickerMode || SelectedItem is not { ItemKind: MatDirListItem.Kind.Group } item)
        return;
    if (!RequirePermission(PermCat.Inventory.ClassDelete))
        return;
    OpenClassCard(item, focusDelete: true);
}

private string? ParentCodeForNewClass()
{
    var node = SelectedNode ?? _loadedNode;
    if (node is null)
        return null;
    if (node.IsGroup)
        return node.Item.Code;
    if (node.Parent is { IsGroup: true } parent)
        return parent.Item.Code;
    return ResolveClassCode(node.Item.DirectoryParentCode);
}

private string? ResolveClassCode(string? value)
{
    if (string.IsNullOrWhiteSpace(value))
        return null;
    value = value.Trim();
    var byCode = _groupRecords.FirstOrDefault(x => string.Equals(x.Code?.Trim(), value, StringComparison.OrdinalIgnoreCase));
    if (byCode is not null)
        return byCode.Code;
    // Legacy rows may carry the class NAME in items.class_code
    // (older imports stored the sheet's Class text verbatim);
    // resolve it to that class so the item sits under its folder
    // instead of flattening to the root.
    var byName = _groupRecords.FirstOrDefault(x =>
        string.Equals(x.Name?.Trim(), value, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(x.NameEn?.Trim(), value, StringComparison.OrdinalIgnoreCase));
    if (byName is not null)
        return byName.Code;
    if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
        return _groupRecords.FirstOrDefault(x => x.Id == id)?.Code;
    return null;
}

private void NewClass_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode)
        return;
    if (!RequirePermission(PermCat.Inventory.ClassCreate))
        return;

    var window = new ClsWin
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.SetNewParentCode(ParentCodeForNewClass());
    window.Closed += (_, _) => Reload();
    window.Show();
}

private void OpenClassCard(MatDirListItem item, bool beginEdit = false, bool focusDelete = false)
{
    var window = new ClsWin
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.OpenClass(item.Id, beginEdit);
    if (focusDelete)
        window.FocusDeleteButton();
    window.Closed += (_, _) => Reload(selectGroupId: item.Id);
    window.Show();
}

private void NewItem_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode)
        return;
    if (!RequirePermission(PermCat.Inventory.ItemCreate))
        return;

    var selected = SelectedNode ?? _loadedNode;
    // The new item belongs to the selected parent CLASS (its
    // number previews under that class). The items group is a
    // different entity and is never preset from the class tree.
    var parentClassCode = selected is null
        ? null
        : selected.IsGroup
            ? selected.Item.Code
            : selected.Parent is { IsGroup: true } parent
                ? parent.Item.Code
                : ResolveClassCode(selected.Item.Class);

    var window = new MatCard
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.SetNewClass(parentClassCode);
    window.Closed += (_, _) => Reload();
    window.Show();
}

private enum CardMode { View, Edit, Delete, Duplicate, Renumber }

private void OpenItemCard(MatDirListItem item, CardMode mode = CardMode.View)
{
    var window = new MatCard
    {
        Owner = this,
        WindowStartupLocation = WindowStartupLocation.CenterOwner
    };
    window.Closed += (_, _) => Reload(selectItemId: item.Id);
    switch (mode)
    {
        case CardMode.Edit: window.OpenItemForEdit(item.Id); break;
        case CardMode.Delete: window.OpenItemForDelete(item.Id); break;
        case CardMode.Duplicate: window.OpenAsCopy(item.Id); break;
        case CardMode.Renumber:
            window.OpenItemForEdit(item.Id);
            // Ask once the card is on screen, not before it shows.
            window.Loaded += (_, _) => window.RequestRenumberPerClass();
            break;
        default: window.OpenItem(item.Id); break;
    }
    window.Show();
}

private void DeleteItem_Click(object sender, RoutedEventArgs e)
{
    // Delete item opens MatCard (Delete button focused);
    // deletion itself happens only there (owner 2026-12-18).
    if (_pickerMode)
        return;
    if (SelectedItem is not { ItemKind: MatDirListItem.Kind.Item } item)
        return;
    if (!RequirePermission(PermCat.Inventory.ItemDelete))
        return;
    OpenItemCard(item, CardMode.Delete);
}

// ------------------------------------------------------------------
// Actions and navigation
// ------------------------------------------------------------------

private bool RequirePermission(string permission)
{
    if (AppHost.Permissions.Has(permission))
        return true;
    AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "MatDirWin.RequirePermission");
    MessageBox.Show(this, T("Inventory.ItemTreeTexts.PermissionDenied", "You do not have permission for this action."), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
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

private void Close_Click(object sender, RoutedEventArgs e) => Close();

// Enter in the item search field must search/open (owner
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
    if (SelectedItem is { ItemKind: MatDirListItem.Kind.Item } item)
    {
        if (RequirePermission(PermCat.Inventory.ItemUpdate))
            OpenItemCard(item, CardMode.Edit);
    }
    else if (SelectedItem is { ItemKind: MatDirListItem.Kind.Group } clsItem)
        OpenClassCard(clsItem, beginEdit: true);
}

private void Duplicate_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode
        || SelectedItem is not { ItemKind: MatDirListItem.Kind.Item } item)
        return;
    if (RequirePermission(PermCat.Inventory.ItemCreate))
        OpenItemCard(item, CardMode.Duplicate);
}

private void Renumber_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode
        || SelectedItem is not { ItemKind: MatDirListItem.Kind.Item } item)
        return;
    if (RequirePermission(PermCat.Inventory.ItemUpdate))
        OpenItemCard(item, CardMode.Renumber);
}

// Item movement for this item (never for a service
// item's stock: it has no stock movements to show, and the
// report itself stays the one movement surface).
private void Movement_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode
        || SelectedItem is not { ItemKind: MatDirListItem.Kind.Item } item)
        return;
    new Reports.MatMoveWin(item.Code) { Owner = this }.Show();
}

private void StockByWarehouse_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode
        || SelectedItem is not { ItemKind: MatDirListItem.Kind.Item } item)
        return;
    new Reports.StkBalWin(item.Code) { Owner = this }.Show();
}

private void PrintBarcode_Click(object sender, RoutedEventArgs e)
{
    if (_pickerMode
        || SelectedItem is not { ItemKind: MatDirListItem.Kind.Item } item)
        return;
    var window = new BarWin { Owner = this };
    window.PresetItem(item.Id);
    window.Show();
}

private void Information_Click(object sender, RoutedEventArgs e)
{
    if (SelectedItem is { ItemKind: MatDirListItem.Kind.Item } item)
        InfoWin.ShowFor(new InfoRef(InfoKind.Item, Id: item.Id), null, this);
}

private void CopyBarcode_Click(object sender, RoutedEventArgs e)
{
    if (SelectedItem is { } item && !string.IsNullOrEmpty(item.Barcode))
        Clipboard.SetText(item.Barcode);
}

// Export the visible directory (search filter applied) as CSV.
// Exported files are exclusively English (owner 2026-12-17):
// English headers/kind values, data values as entered; columns
// empty in every exported row are omitted (Code/Name kept). A
// service/non-stock item exports no stock quantity.
private void Export_Click(object sender, RoutedEventArgs e)
{
    try
    {
        var dialog = new SaveFileDialog
        {
            Title = T("Inventory.ItemTreeTexts.ExportDirectory", "Export directory"),
            Filter = "CSV (.csv)|*.csv",
            DefaultExt = ".csv",
            AddExtension = true,
            FileName = "ItemsDirectory.csv"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        var rows = _view.Select(item => new[]
        {
            item.Code,
            item.Name,
            item.ItemKind == MatDirListItem.Kind.Group
                ? "Class"
                : item.IsService ? "Service item" : "Item",
            item.ItemKind == MatDirListItem.Kind.Item
                ? ResolveClassCode(item.Class) ?? item.Class ?? ""
                : "",
            item.Status,
            item.DefaultUnit,
            item.Barcode,
            item.ItemKind == MatDirListItem.Kind.Item
                && item.IsStocked && !item.IsService
                ? item.QtyOnHand.ToString(CultureInfo.InvariantCulture)
                : ""
        }).ToList();
        var headers = new[]
            { "Code", "Name", "Kind", "Class", "Status", "Unit", "Barcode", "Stock" };
        var keep = Enumerable.Range(0, headers.Length)
            .Where(i => i < 2 || rows.Any(r => !string.IsNullOrWhiteSpace(r[i])))
            .ToList();
        static string Csv(string value) =>
            "\"" + (value ?? "").Replace("\"", "\"\"") + "\"";
        var lines = new List<string>
            { string.Join(",", keep.Select(i => Csv(headers[i]))) };
        lines.AddRange(rows.Select(r =>
            string.Join(",", keep.Select(i => Csv(r[i])))));
        System.IO.File.WriteAllLines(dialog.FileName, lines,
            new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }
    catch (Exception ex)
    {
        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatDirWin.Export");
        MessageBox.Show(this,
            T("Inventory.ItemTreeTexts.ExportFailed", "The directory could not be exported."),
            Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }
}

// Right-mouse must act on the node under the mouse, not on the
// previously selected node (WPF TreeView does not select on
// right-click by itself).
private void Tv_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
{
    var node = e.OriginalSource as DependencyObject;
    while (node is not null and not TreeViewItem)
        node = VisualTreeHelper.GetParent(node);
    if (node is TreeViewItem item)
    {
        item.IsSelected = true;
        item.Focus();
    }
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
            DeleteClass_Click(sender, e);
        else
            DeleteItem_Click(sender, e);
        e.Handled = true;
    }
    else if (e.Key == Key.Insert)
    {
        if (SelectedItem is { ItemKind: MatDirListItem.Kind.Group })
            NewClass_Click(sender, e);
        else
            NewItem_Click(sender, e);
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
        if (item.ItemKind == MatDirListItem.Kind.Item)
        {
            PickedItem = item;
            DialogResult = true;
            Close();
        }
        return;
    }

    if (item.ItemKind == MatDirListItem.Kind.Item)
        OpenItemCard(item);
    else
        OpenClassCard(item);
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
    MessageBox.Show(this, T("Inventory.ItemTreeTexts.PrintFailed", "Printing failed."), Title, MessageBoxButton.OK, MessageBoxImage.Error);
  }
}

private void RefreshContextHeaders()
{
    var isClass = SelectedItem is { ItemKind: MatDirListItem.Kind.Group };
    CtxOpen.Header = isClass
        ? T("Inventory.ItemTreeTexts.ClassCard", "Class Card")
        : T("Inventory.ItemTreeTexts.ItemCard", "Item Card");
    CtxEdit.Header = isClass
        ? T("Inventory.ItemTreeTexts.EditClass", "Edit class")
        : T("Inventory.ItemTreeTexts.EditItem", "Edit item");
    CtxDeleteClass.Header = T("Inventory.ItemTreeTexts.DeleteClass", "Delete class");
    CtxDeleteItem.Header = T("Inventory.ItemTreeTexts.DeleteItem", "Delete item");
    // One delete entry per node kind, never both.
    CtxDeleteClass.Visibility = isClass ? Visibility.Visible : Visibility.Collapsed;
    CtxDeleteItem.Visibility = isClass ? Visibility.Collapsed : Visibility.Visible;
}

private void Ctx_Opened(object sender, RoutedEventArgs e)
{
    var item = SelectedItem;
    var normal = !_pickerMode;
    var isItem = item is { ItemKind: MatDirListItem.Kind.Item };
    var isClass = item is { ItemKind: MatDirListItem.Kind.Group };
    RefreshContextHeaders();

    CtxOpen.IsEnabled = item is not null;
    CtxEdit.IsEnabled = normal && item is not null
        && (!isItem || AppHost.Permissions.Has(PermCat.Inventory.ItemUpdate));
    CtxDeleteItem.IsEnabled = normal && isItem
        && AppHost.Permissions.Has(PermCat.Inventory.ItemDelete);
    CtxDeleteClass.IsEnabled = normal && isClass
        && AppHost.Permissions.Has(PermCat.Inventory.ClassDelete);
    CtxNewItem.IsEnabled = normal
        && AppHost.Permissions.Has(PermCat.Inventory.ItemCreate);
    CtxDuplicate.IsEnabled = normal && isItem
        && AppHost.Permissions.Has(PermCat.Inventory.ItemCreate);
    CtxRenumber.IsEnabled = normal && isItem
        && AppHost.Permissions.Has(PermCat.Inventory.ItemUpdate);
    // Stock surfaces stay closed for service items: they are
    // never stock, so movement/balance would only mislead.
    var stocked = isItem && item is { IsService: false, IsStocked: true };
    CtxMovement.IsEnabled = normal && stocked;
    CtxStockByWarehouse.IsEnabled = normal && stocked;
    CtxPrintBarcode.IsEnabled = normal && isItem;
    CtxInformation.IsEnabled = isItem;
    CtxNewClass.IsEnabled = normal
        && AppHost.Permissions.Has(PermCat.Inventory.ClassCreate);
    CtxCopyCode.IsEnabled = item is not null;
    CtxCopyName.IsEnabled = item is not null;
    CtxCopyBarcode.IsEnabled = isItem
        && !string.IsNullOrEmpty(item!.Barcode);
    CtxExport.IsEnabled = normal;
    CtxPrint.IsEnabled = normal;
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
