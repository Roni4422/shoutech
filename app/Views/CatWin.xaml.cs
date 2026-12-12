#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

public partial class CatWin : BaseWin
{
    private readonly List<MatRepo.ProductCategoryRec> _items = new();
    private readonly Dictionary<string, TreeViewItem> _treeItems = new(StringComparer.OrdinalIgnoreCase);
    private MatRepo.ProductCategoryRec? _current;
    private string? _pendingOpenId;
    private string? _pendingParentId;
    private bool _pendingBeginEdit;
    private bool _isNew;
    private bool _isEditing;
    private bool _isDirty;
    private bool _loading;

    public CatWin()
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);
        AttachSerialSearch(TxtGoto, FetchCategoryByCodeAsync, CurrentCategoryCode);
        Loaded += OnLoaded;
        ApplyContentDirection();
        ApplyLocalizedText();
    }

    public bool OpenCategory(string categoryId, bool beginEdit = false)
    {
        if (string.IsNullOrWhiteSpace(categoryId))
            return false;
        if (IsLoaded && !ConfirmDiscardChanges())
            return false;
        _isDirty = false;
        _pendingOpenId = categoryId.Trim();
        _pendingBeginEdit = beginEdit;
        if (!IsLoaded)
            return true;
        Reload(_pendingOpenId);
        return _current?.Id == _pendingOpenId;
    }

    public void SetNewParentCategoryId(string? parentCategoryId)
    {
        if (IsLoaded && !ConfirmDiscardChanges())
            return;
        _pendingParentId = string.IsNullOrWhiteSpace(parentCategoryId) ? null : parentCategoryId.Trim();
        _pendingOpenId = null;
        if (IsLoaded)
            PrepareNew();
    }

    private static string L(string key, string fallback)
        => Loc.Get("CatWin." + key, fallback);

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        Reload(_pendingOpenId);
        if (!string.IsNullOrWhiteSpace(_pendingOpenId))
        {
            SelectCategory(_pendingOpenId, _pendingBeginEdit);
            _pendingOpenId = null;
            return;
        }
        if (_pendingParentId is not null)
        {
            PrepareNew();
            return;
        }
        if (_items.Count > 0)
            SelectCategory(_items[0].Id, false);
        else
            PrepareNew();
    }

    private void ApplyContentDirection()
    {
        // Keep the directory in the logical trailing column and the card
        // in the leading column. The inherited window FlowDirection mirrors
        // their physical sides: RTL puts the directory left; LTR puts it right.
        Grid.SetColumn(DirectoryPane, 1);
        Grid.SetColumn(CardPane, 0);
        Workspace.ColumnDefinitions[0].Width = new GridLength(7, GridUnitType.Star);
        Workspace.ColumnDefinitions[1].Width = new GridLength(3, GridUnitType.Star);
    }

    private void Reload(string? selectId = null)
    {
        _loading = true;
        try
        {
            _items.Clear();
            _items.AddRange(MatRepo.LoadProductCategories(includeInactive: true));
            BuildTree();
            TxtDirectoryStatus.Text = $"{L("Categories", "Categories")}: {_items.Count}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.Reload");
            TxtStatus.Text = L("LoadFailed", "Categories could not be loaded.") + " " + ex.Message;
        }
        finally
        {
            _loading = false;
        }

        if (!string.IsNullOrWhiteSpace(selectId))
            SelectCategory(selectId, false);
    }

    private void BuildTree()
    {
        TreeCategories.Items.Clear();
        _treeItems.Clear();
        var byId = _items.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        var nodes = _items.ToDictionary(
            item => item.Id,
            item => new TreeViewItem
            {
                Header = $"{item.Code} - {item.Name}",
                Tag = item,
                IsExpanded = true
            },
            StringComparer.OrdinalIgnoreCase);
        var parentCodeByCategory = _items.ToDictionary(
            item => item.Code,
            item => !string.IsNullOrWhiteSpace(item.ParentCategoryId)
                && byId.TryGetValue(item.ParentCategoryId, out var parent)
                    ? parent.Code
                    : null,
            StringComparer.OrdinalIgnoreCase);
        var nested = TreeHierarchy.GetNestedCodes(
            _items.Select(item => (item.Code, parentCodeByCategory[item.Code])));
        var attached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in _items)
        {
            if (!nested.Contains(item.Code)
                || string.IsNullOrWhiteSpace(item.ParentCategoryId)
                || !nodes.TryGetValue(item.ParentCategoryId, out var parent)
                || !nodes.TryGetValue(item.Id, out var child)
                || ReferenceEquals(parent, child))
                continue;
            parent.Items.Add(child);
            attached.Add(item.Id);
        }

        foreach (var item in _items)
        {
            if (!nodes.TryGetValue(item.Id, out var node))
                continue;
            _treeItems[item.Id] = node;
            if (!attached.Contains(item.Id))
                TreeCategories.Items.Add(node);
        }
    }

    private void SelectCategory(string id, bool beginEdit)
    {
        if (!_treeItems.TryGetValue(id, out var node))
        {
            TxtStatus.Text = L("NotFound", "The selected category could not be found.");
            return;
        }
        if (_isDirty && !ConfirmDiscardChanges())
            return;
        _loading = true;
        node.IsSelected = true;
        node.BringIntoView();
        _loading = false;
        if (node.Tag is MatRepo.ProductCategoryRec record)
        {
            ShowRecord(record);
            if (beginEdit)
                SetEditMode(true);
        }
    }

    private string CurrentCategoryCode()
        => _current?.Code ?? string.Empty;

    private Task<bool> FetchCategoryByCodeAsync(string code)
    {
        var record = _items.FirstOrDefault(item =>
            string.Equals(item.Code, code?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (record is null)
            return Task.FromResult(false);
        SelectCategory(record.Id, false);
        return Task.FromResult(_current?.Id == record.Id);
    }

    private void TreeCategories_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (_loading || e.NewValue is not TreeViewItem { Tag: MatRepo.ProductCategoryRec record })
            return;
        if (_isDirty && !ConfirmDiscardChanges())
        {
            RestoreCurrentTreeSelection();
            return;
        }
        ShowRecord(record);
    }

    private void ShowRecord(MatRepo.ProductCategoryRec record)
    {
        _loading = true;
        _isDirty = false;
        _current = record;
        _isNew = false;
        TxtGoto.Text = record.Code;
        TxtSerialNo.Text = (_items.FindIndex(item => string.Equals(item.Id, record.Id, StringComparison.OrdinalIgnoreCase)) + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        TxtCode.Text = record.Code;
        TxtName.Text = record.Name;
        ChkActive.IsChecked = record.IsActive;
        LoadParentOptions(record.Id, record.ParentCategoryId);
        _loading = false;
        SetEditMode(false);
        TxtStatus.Text = record.IsActive
            ? L("ActiveCategory", "Active category")
            : L("InactiveCategory", "Inactive category");
        UpdateSerialNavigationState();
    }

    private void LoadParentOptions(string? excludeId, string? selectedId)
    {
        var options = _items
            .Where(item => (item.IsActive || string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase))
                && !string.Equals(item.Id, excludeId, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Code, TreeHierarchy.CodeComparer)
            .ToList();
        CmbParent.ItemsSource = options;
        CmbParent.SelectedValue = selectedId;
    }

    private void PrepareNew()
    {
        _loading = true;
        _isDirty = false;
        _current = null;
        _isNew = true;
        TxtGoto.Clear();
        TxtSerialNo.Text = (_items.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        TxtCode.Clear();
        TxtName.Clear();
        ChkActive.IsChecked = true;
        LoadParentOptions(null, _pendingParentId);
        _pendingParentId = null;
        _loading = false;
        SetEditMode(true);
        TxtStatus.Text = L("NewHint", "Enter the category code and name, then save.");
        UpdateSerialNavigationState();
        TxtCode.Focus();
    }

    private void SetEditMode(bool editing)
    {
        _isEditing = editing;
        TxtCode.IsReadOnly = !editing;
        TxtName.IsReadOnly = !editing;
        CmbParent.IsEnabled = editing;
        ChkActive.IsEnabled = editing;
        BtnSave.IsEnabled = editing;
        BtnEdit.IsEnabled = !editing && _current is not null
            && AppHost.Permissions.Has(PermCat.Inventory.CategoryCreate);
        BtnDelete.IsEnabled = !editing && _current is not null
            && AppHost.Permissions.Has(PermCat.Inventory.CategoryDelete);
        BtnNew.IsEnabled = AppHost.Permissions.Has(PermCat.Inventory.CategoryCreate);
    }

    private void BtnNew_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardChanges())
            return;
        if (!AppHost.Permissions.Has(PermCat.Inventory.CategoryCreate))
        {
            MessageBox.Show(this, L("PermissionDenied", "You do not have permission to manage categories."), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        PrepareNew();
    }

    private void BtnEdit_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null || !AppHost.Permissions.Has(PermCat.Inventory.CategoryCreate))
            return;
        SetEditMode(true);
        TxtName.Focus();
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (!_isEditing)
            return;
        if (!AppHost.Permissions.Has(PermCat.Inventory.CategoryCreate))
        {
            MessageBox.Show(this, L("PermissionDenied", "You do not have permission to manage categories."), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (string.IsNullOrWhiteSpace(TxtCode.Text) || string.IsNullOrWhiteSpace(TxtName.Text))
        {
            TxtStatus.Text = L("Required", "Category code and name are required.");
            return;
        }

        try
        {
            var record = new MatRepo.ProductCategoryRec
            {
                Id = _current?.Id ?? string.Empty,
                Code = TxtCode.Text.Trim(),
                Name = TxtName.Text.Trim(),
                ParentCategoryId = CmbParent.SelectedItem is MatRepo.ProductCategoryRec parent ? parent.Id : null,
                IsActive = ChkActive.IsChecked == true
            };
            var saved = MatRepo.SaveProductCategory(record, _isNew);
            _isDirty = false;
            Reload(saved.Id);
            TxtStatus.Text = L("Saved", "Category saved.");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.Save");
            TxtStatus.Text = L("SaveFailed", "Category could not be saved.") + " " + ex.Message;
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null || !AppHost.Permissions.Has(PermCat.Inventory.CategoryDelete))
            return;
        if (!ConfirmDiscardChanges())
            return;
        if (!DlgSvc.ConfirmDestructive(this,
                L("DeleteConfirm", "Delete this category?") + " " + _current.Code + " - " + _current.Name,
                Title))
            return;
        try
        {
            var deletedId = _current.Id;
            MatRepo.SoftDeleteProductCategory(deletedId);
            _isDirty = false;
            Reload();
            if (_items.Count > 0)
                SelectCategory(_items[0].Id, false);
            else
                PrepareNew();
            TxtStatus.Text = L("Deleted", "Category moved to the recycle bin.");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.Delete");
            TxtStatus.Text = L("DeleteFailed", "Category could not be deleted.") + " " + ex.Message;
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private int CurrentIndex()
        => _current is null ? -1 : _items.FindIndex(item =>
            string.Equals(item.Id, _current.Id, StringComparison.OrdinalIgnoreCase));

    private void UpdateSerialNavigationState()
    {
        var index = CurrentIndex();
        BtnFirst.IsEnabled = BtnPrevious.IsEnabled = index > 0;
        BtnNext.IsEnabled = BtnLast.IsEnabled = index >= 0 && index < _items.Count - 1;
    }

    private void NavigateToIndex(int index)
    {
        if (_items.Count == 0 || index < 0 || index >= _items.Count)
            return;
        if (_isDirty && !ConfirmDiscardChanges())
            return;
        SelectCategory(_items[index].Id, false);
    }

    private void BtnFirst_Click(object sender, RoutedEventArgs e) => NavigateToIndex(0);
    private void BtnPrevious_Click(object sender, RoutedEventArgs e) => NavigateToIndex(CurrentIndex() - 1);
    private void BtnNext_Click(object sender, RoutedEventArgs e) => NavigateToIndex(CurrentIndex() + 1);
    private void BtnLast_Click(object sender, RoutedEventArgs e) => NavigateToIndex(_items.Count - 1);

    private void BtnExpandAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _treeItems.Values)
            item.IsExpanded = true;
    }

    private void BtnCollapseAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var item in _treeItems.Values)
            item.IsExpanded = false;
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        var query = TxtSearch.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query))
            return;
        var match = _items.FirstOrDefault(item =>
            item.Code.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase));
        if (match is not null)
            SelectCategory(match.Id, false);
    }

    private void EditorChanged(object sender, RoutedEventArgs e)
    {
        if (_loading || !_isEditing)
            return;
        _isDirty = true;
        TxtStatus.Text = L("UnsavedChanges", "Unsaved category changes.");
    }

    private bool ConfirmDiscardChanges()
        => !_isDirty || MessageBox.Show(
            this,
            L("DiscardConfirm", "Discard unsaved category changes?"),
            Title,
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning) == MessageBoxResult.Yes;

    private void RestoreCurrentTreeSelection()
    {
        if (_current is null || !_treeItems.TryGetValue(_current.Id, out var node))
            return;
        _loading = true;
        node.IsSelected = true;
        node.BringIntoView();
        _loading = false;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        if (ConfirmDiscardChanges())
            Close();
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("Title", "Category Card");
        LblDirectory.Text = L("DirectoryTitle", "Category Directory");
        LblCardTitle.Text = L("DetailsTitle", "Category Details");
        LblCode.Text = L("Code", "Category Code");
        LblName.Text = L("Name", "Category Name");
        LblParent.Text = L("Parent", "Parent Category");
        LblActive.Text = L("Status", "Status");
        TxtGoto.ToolTip = L("SerialSearchHint", "Enter a category code to navigate.");
        AutomationProperties.SetName(TxtGoto, L("SearchByCategoryCode", "Find category by code"));
        AutomationProperties.SetName(TxtSerialNo, L("SerialNumber", "Category serial number"));
        BtnFirst.ToolTip = L("First", "First category");
        BtnPrevious.ToolTip = L("Previous", "Previous category");
        BtnNext.ToolTip = L("Next", "Next category");
        BtnLast.ToolTip = L("Last", "Last category");
        UpdateSerialNavigationState();
        TxtHint.Text = L("Hint", "Categories organize materials hierarchically. Offer groups are managed separately.");
        ChkActive.Content = L("Active", "Active");
        BtnNew.Content = L("New", "New");
        BtnEdit.Content = L("Edit", "Edit");
        BtnSave.Content = L("Save", "Save");
        BtnDelete.Content = L("Delete", "Delete");
        BtnClose.Content = L("Close", "Close");
        ApplyContentDirection();
    }
}