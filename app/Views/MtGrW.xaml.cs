#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Controls;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

public partial class MatGroupWin : BaseWin
{
    protected override string? ScheduleTintName => "Honey";
    protected override string[] EssentialActionKeys => new[] { "MatGroupWin.New", "MatGroupWin.Save", "MatGroupWin.Refresh", "MatGroupWin.Close" };
    private readonly ObservableCollection<GroupMaterialRow> _rows = new();
    private readonly ObservableCollection<GroupOption> _groups = new();
    private bool _isNewGroup;
    private ICollectionView? _view;
    private readonly ListCollectionView _materialLookupView;
    private TextBox? _materialLookupTextBox;
    private string _materialLookupQuery = string.Empty;
    private bool _suppressMaterialLookup;
    private bool _loading;
    private long? _preferredGroupId;
    private bool _saving;
    private bool _isDirty;
    private long? _loadedGroupId;

    public MatGroupWin()
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);
        // Both tables use the shared Excel-like row-header and cell interaction contract.
        GridEngine.ApplyStandard(GridGroups, showRowNumbers: true);
        GridEngine.ApplyStandard(GridMaterials, showRowNumbers: true);
        GridMaterials.ItemsSource = _rows;
        GridGroups.ItemsSource = _groups;
        _materialLookupView = new ListCollectionView(_rows);
        _materialLookupView.Filter = FilterMaterialLookup;
        CmbMaterialNameLookup.ItemsSource = _materialLookupView;
        TxtGroupName.TextChanged += (_, _) => { if (!_loading) _isDirty = true; };
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = FilterRow;
        Loaded += OnWindowLoaded;
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("Title", "Material Groups");
        LblGroup.Text = L("GroupName", "Group name");
        LblSearch.Text = L("Search", "Search");
        CmbMaterialNameLookup.ToolTip = L("MaterialLookup", "Find material by name");
        BtnSelectVisible.Content = L("SelectVisible", "Select visible");
        BtnClearVisible.Content = L("ClearVisible", "Clear visible");
        BtnNew.Content = L("New", "New");
        BtnRefresh.Content = L("Refresh", "Refresh");
        BtnSave.Content = L("Save", "Save");
        BtnClose.Content = L("Close", "Close");
        GridGroups.Columns[0].Header = L("Code", "Code");
        GridGroups.Columns[1].Header = L("Group", "Material group");
        GridGroups.Columns[2].Header = L("Materials", "Materials");
        GridMaterials.Columns[0].Header = L("Material", "Material");
        GridMaterials.Columns[1].Header = L("Code", "Code");
        GridMaterials.Columns[2].Header = L("Assigned", "Assigned");
        GridMaterials.Columns[3].Header = L("Status", "Status");
        UpdateSelectionCount();
    }

    private static string L(string key, string fallback)
        => Loc.Get("MatGroupWin." + key, fallback);

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;
        ReloadGroups(_preferredGroupId);
    }

    /// <summary>Focuses the window on a specific group (used by MatDirWin's
    /// Open — previously the selection was discarded and the first group
    /// was always shown). Safe to call before Show: the preference is
    /// applied by the Loaded handler.</summary>
    public void SelectGroup(long groupId)
    {
        _preferredGroupId = groupId;
        if (IsLoaded)
            ReloadGroups(groupId);
    }

    private void ReloadGroups(long? preferredGroupId = null)
    {
        _loading = true;
        try
        {
            var memberCounts = MatGroupRepo.LoadMembership()
                .GroupBy(item => item.GroupId)
                .ToDictionary(item => item.Key, item => item.Count());
            var orderedGroups = MatRepo.LoadGroups()
                .Where(group => !group.IsDeleted)
                .Select(group => new GroupOption
                {
                    Id = group.Id,
                    Code = group.Code,
                    Name = ResolveGroupName(group),
                    DisplayName = ResolveGroupName(group),
                    MemberCount = memberCounts.GetValueOrDefault(group.Id)
                })
                .OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(group => group.Code, StringComparer.Ordinal)
                .ToList();

            _groups.Clear();
            foreach (var group in orderedGroups)
                _groups.Add(group);
            var selected = orderedGroups.FirstOrDefault(group => group.Id == preferredGroupId)
                ?? orderedGroups.FirstOrDefault();
            GridGroups.SelectedItem = selected;
            _isNewGroup = false;
            TxtGroupName.Text = selected?.Name ?? string.Empty;

            if (selected is null)
            {
                _rows.Clear();
                _loadedGroupId = null;
                _isDirty = false;
                TxtStatus.Text = L("NoGroups", "No material groups yet. Choose New, enter a name, select materials, then Save.");
                UpdateSelectionCount();
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.xaml.ReloadGroups");
            ReportError("MGR-001", "Loading material groups failed.", ex);
            ShowError(L("LoadFailed", "Material groups could not be loaded."));
        }
        finally
        {
            _loading = false;
        }

        if (GridGroups.SelectedItem is GroupOption option)
        {
            _loading = true;
            TxtGroupName.Text = option.Name;
            _loading = false;
            LoadGroupMaterials(option.Id);
        }
    }

    private static string ResolveGroupName(MatRepo.MatGroupRec group)
    {
        var language = App.CurrentLanguageCode ?? "en";
        var name = language.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
            ? group.Name
            : group.NameEn;
        if (string.IsNullOrWhiteSpace(name))
            name = group.Name;
        return string.IsNullOrWhiteSpace(name) ? group.Code : name;
    }

    private void LoadGroupMaterials(long groupId)
    {
        if (_loading)
            return;

        _loading = true;
        try
        {
            ResetMaterialLookup();
            var assigned = groupId > 0 ? MatGroupRepo.LoadMemberIds(groupId) : new System.Collections.Generic.HashSet<long>();
            var materials = MatRepo.LoadAll();
            var language = App.CurrentLanguageCode ?? "en";
            _rows.Clear();

            foreach (var material in materials.OrderBy(item => item.Code, StringComparer.Ordinal))
            {
                var displayName = language.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
                    ? material.Name
                    : material.NameEn;
                if (string.IsNullOrWhiteSpace(displayName))
                    displayName = material.Name;
                if (string.IsNullOrWhiteSpace(displayName))
                    displayName = material.NameEn;

                var row = new GroupMaterialRow
                {
                    Id = material.Id,
                    Code = material.Code,
                    DisplayName = displayName,
                    Status = material.Status,
                    IsAssigned = assigned.Contains(material.Id)
                };
                row.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(GroupMaterialRow.IsAssigned) && !_loading)
                    {
                        _isDirty = true;
                        TxtStatus.Text = L("Unsaved", "You have unsaved membership changes.");
                        UpdateSelectionCount();
                    }
                };
                _rows.Add(row);
            }

            _materialLookupView.Refresh();
            _view?.Refresh();
            _loadedGroupId = groupId;
            _isDirty = false;
            TxtStatus.Text = L("Loaded", "Material list loaded. Changes are not saved until you select Save membership.");
            UpdateSelectionCount();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.xaml.LoadGroupMaterials");
            ReportError("MGR-002", "Loading group membership failed.", ex);
            ShowError(L("LoadFailed", "Material group membership could not be loaded."));
        }
        finally
        {
            _loading = false;
        }
    }

    private bool FilterRow(object value)
    {
        if (value is not GroupMaterialRow row)
            return false;

        var query = TxtSearch?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query))
            return true;

        return row.Code.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Status.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void GridGroups_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || GridGroups.SelectedItem is not GroupOption group)
            return;
        if ((_isDirty || _isNewGroup) && !ConfirmDiscard())
        {
            _loading = true;
            GridGroups.SelectedItem = _groups.FirstOrDefault(item => item.Id == _loadedGroupId);
            _loading = false;
            return;
        }
        _isNewGroup = false;
        _loading = true;
        TxtGroupName.Text = group.Name;
        _loading = false;
        LoadGroupMaterials(group.Id);
    }

    private void BtnNew_Click(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Require(PermCat.Inventory.ItemCreate, "INVENTORY"))
            return;
        if ((_isDirty || _isNewGroup) && !ConfirmDiscard())
            return;
        _loading = true;
        GridGroups.SelectedItem = null;
        _loading = false;
        _isNewGroup = true;
        _loadedGroupId = null;
        TxtGroupName.Clear();
        TxtSearch.Clear();
        ResetMaterialLookup();
        LoadGroupMaterials(0);
        TxtStatus.Text = L("NewHint", "Enter the group name, select its materials, then Save.");
        TxtGroupName.Focus();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _view?.Refresh();
        UpdateSelectionCount();
    }

    private void CmbMaterialNameLookup_Loaded(object sender, RoutedEventArgs e)
    {
        CmbMaterialNameLookup.ApplyTemplate();
        if (CmbMaterialNameLookup.Template.FindName("PART_EditableTextBox", CmbMaterialNameLookup) is not TextBox textBox)
            return;

        if (_materialLookupTextBox is not null)
            _materialLookupTextBox.TextChanged -= CmbMaterialNameLookup_TextChanged;

        _materialLookupTextBox = textBox;
        _materialLookupTextBox.TextChanged += CmbMaterialNameLookup_TextChanged;
    }

    private void CmbMaterialNameLookup_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressMaterialLookup || _loading)
            return;

        _materialLookupQuery = _materialLookupTextBox?.Text?.Trim() ?? string.Empty;
        _materialLookupView.Refresh();
        CmbMaterialNameLookup.IsDropDownOpen =
            _materialLookupQuery.Length > 0 && _materialLookupView.Cast<object>().Any();
    }

    private bool FilterMaterialLookup(object value)
    {
        if (value is not GroupMaterialRow row)
            return false;

        var query = _materialLookupQuery.Trim();
        return query.Length == 0
            || row.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || row.Code.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private void ResetMaterialLookup()
    {
        _suppressMaterialLookup = true;
        try
        {
            CmbMaterialNameLookup.SelectedItem = null;
            CmbMaterialNameLookup.Text = string.Empty;
            _materialLookupQuery = string.Empty;
            _materialLookupView.Refresh();
        }
        finally
        {
            _suppressMaterialLookup = false;
        }
    }

    private void CmbMaterialNameLookup_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressMaterialLookup || CmbMaterialNameLookup.SelectedItem is not GroupMaterialRow row)
            return;

        _suppressMaterialLookup = true;
        try
        {
            TxtSearch.Text = row.DisplayName;
            GridMaterials.SelectedItem = row;
            GridMaterials.ScrollIntoView(row);
            CmbMaterialNameLookup.SelectedItem = null;
            CmbMaterialNameLookup.Text = string.Empty;
            _materialLookupQuery = string.Empty;
            _materialLookupView.Refresh();
        }
        finally
        {
            _suppressMaterialLookup = false;
        }
    }

    private void BtnSelectVisible_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows.Where(FilterRow))
            row.IsAssigned = true;
        UpdateSelectionCount();
    }

    private void BtnClearVisible_Click(object sender, RoutedEventArgs e)
    {
        foreach (var row in _rows.Where(FilterRow))
            row.IsAssigned = false;
        UpdateSelectionCount();
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if ((_isDirty || _isNewGroup) && !ConfirmDiscard())
            return;

        TxtSearch.Clear();
        ResetMaterialLookup();
        ReloadGroups((GridGroups.SelectedItem as GroupOption)?.Id);
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_saving)
            return;
        var group = GridGroups.SelectedItem as GroupOption;
        var permission = _isNewGroup || group is null
            ? PermCat.Inventory.ItemCreate
            : PermCat.Inventory.ItemUpdate;
        if (!AppHost.Permissions.Require(permission, "INVENTORY"))
            return;
        var groupName = LangDirSv.WesternDigits((TxtGroupName.Text ?? string.Empty).Trim());
        if (string.IsNullOrWhiteSpace(groupName))
        {
            ShowWarn(L("EnterName", "Enter the group name first."));
            TxtGroupName.Focus();
            return;
        }

        GridMaterials.CommitEdit(DataGridEditingUnit.Cell, true);
        GridMaterials.CommitEdit(DataGridEditingUnit.Row, true);

        _saving = true;
        BtnSave.IsEnabled = false;
        long? createdGroupId = null;
        try
        {
            long groupId;
            if (_isNewGroup || group is null)
            {
                var existing = MatRepo.LoadGroups();
                var codes = existing.Select(item => item.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var next = existing.Select(item => long.TryParse(item.Code, out var value) ? value : 0).DefaultIfEmpty(0).Max() + 1;
                while (codes.Contains(next.ToString(System.Globalization.CultureInfo.InvariantCulture))) next++;
                var created = MatRepo.SaveGroup(new MatRepo.MatGroupRec
                {
                    Code = next.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Name = groupName, NameEn = groupName, Status = "Active", IsDeleted = false
                }, true);
                groupId = created.Id;
                createdGroupId = groupId;
            }
            else
            {
                groupId = group.Id;
                if (!string.Equals(group.Name, groupName, StringComparison.Ordinal))
                {
                    var record = MatRepo.LoadGroups().FirstOrDefault(item => item.Id == groupId);
                    if (record is not null)
                    {
                        if ((App.CurrentLanguageCode ?? "en").StartsWith("ar", StringComparison.OrdinalIgnoreCase))
                            record.Name = groupName;
                        else
                            record.NameEn = groupName;
                        MatRepo.SaveGroup(record, false);
                    }
                }
            }
            MatGroupRepo.SaveMembers(groupId, _rows.Where(row => row.IsAssigned).Select(row => row.Id));
            _isNewGroup = false;
            ReloadGroups(groupId);
            _isDirty = false;
            TxtStatus.Text = L("Saved", "Material group and membership saved.");
            UpdateSelectionCount();
        }
        catch (Exception ex)
        {
            if (createdGroupId is > 0)
            {
                _isNewGroup = false;
                ReloadGroups(createdGroupId);
            }
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.xaml.BtnSave_Click");
            ReportError("MGR-003", "Saving group membership failed.", ex);
            ShowError(L("SaveFailed", "Material group membership could not be saved."));
        }
        finally
        {
            _saving = false;
            BtnSave.IsEnabled = true;
        }
    }


    private void UpdateSelectionCount()
    {
        if (TxtSelectionCount is null)
            return;

        var total = _rows.Count;
        var assigned = _rows.Count(row => row.IsAssigned);
        var format = CompositeFormat.Parse(L("Count", "{0} assigned / {1} materials"));
        TxtSelectionCount.Text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            format,
            assigned,
            total);
    }

    private bool ConfirmDiscard()
        => DlgSvc.ConfirmDestructive(this, L("ConfirmDiscard", "Discard unsaved material group changes?"), Title);

    protected override void OnClosing(CancelEventArgs e)
    {
        if ((_isDirty || _isNewGroup) && !ConfirmDiscard())
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    private static void ReportError(string code, string message, Exception exception)
        => AppHost.Logging?.LogError("MaterialGroups", $"[{code}] {message}", exception);

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class GroupOption
    {
        public long Id { get; init; }
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public int MemberCount { get; init; }
    }

    private sealed class GroupMaterialRow : INotifyPropertyChanged
    {
        private bool _isAssigned;

        public long Id { get; init; }
        public string Code { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;

        public bool IsAssigned
        {
            get => _isAssigned;
            set
            {
                if (_isAssigned == value)
                    return;
                _isAssigned = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsAssigned)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
