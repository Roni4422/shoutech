#nullable enable

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Controls;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views;

public partial class ItemsGroupWin : BaseWin
{
    protected override string? ScheduleTintName => "Honey";
    protected override string[] EssentialActionKeys => new[] { "ItemsGroupWin.New", "ItemsGroupWin.Save", "ItemsGroupWin.Refresh", "ItemsGroupWin.Close" };
    private readonly ObservableCollection<GroupMaterialRow> _rows = new();
    private readonly ObservableCollection<GroupOption> _groups = new();
    private bool _isNewGroup;
    private ICollectionView? _view;
    private readonly List<GroupMaterialOption> _materialOptions = new();
    private readonly Dictionary<long, GroupMaterialOption> _materialOptionsById = new();
    private bool _loading;
    private readonly TextBox _serial = new();
    private StackPanel? _serialBar;
    private long? _preferredGroupId;
    private bool _saving;
    private bool _isDirty;
    private bool _updatingMaterialRow;
    private long? _loadedGroupId;

    public ItemsGroupWin()
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);
        _serialBar = CreateRecordNumberBar(
            _serial,
            offset => _ = NavigateGroupsAsync(offset),
            FetchTypedGroupNumberAsync,
            CurrentSerialNumber);
        if (Content is Grid rootGrid)
        {
            rootGrid.RowDefinitions.Insert(0, new RowDefinition { Height = GridLength.Auto });
            foreach (UIElement child in rootGrid.Children)
                Grid.SetRow(child, Grid.GetRow(child) + 1);
            Grid.SetRow(_serialBar, 0);
            rootGrid.Children.Add(_serialBar);
        }
        // Both tables use the shared Excel-like row-header and cell interaction contract.
        GridEngine.ApplyStandard(GridGroups, showRowNumbers: true);
        GridEngine.ApplyStandard(GridMaterials, showRowNumbers: true);
        GridMaterials.ItemsSource = _rows;
        GridGroups.ItemsSource = _groups;
        TxtGroupName.TextChanged += (_, _) => { if (!_loading) _isDirty = true; };
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = FilterRow;
        _rows.CollectionChanged += Rows_CollectionChanged;
        Loaded += OnWindowLoaded;
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("Title", "Material Groups");
        LblGroup.Text = L("GroupName", "Group name");
        LblSearch.Text = L("Search", "Search");
        BtnNew.Content = L("New", "New");
        BtnRefresh.Content = L("Refresh", "Refresh");
        BtnSave.Content = L("Save", "Save");
        BtnClose.Content = L("Close", "Close");
        GridGroups.Columns[0].Header = L("Code", "Code");
        GridGroups.Columns[1].Header = L("Group", "Material group");
        GridGroups.Columns[2].Header = L("Materials", "Materials");
        GridMaterials.Columns[0].Header = L("Name", "Name");
        GridMaterials.Columns[1].Header = L("Code", "Code");
        GridMaterials.Columns[2].Header = L("Assigned", "Assigned");
        GridMaterials.Columns[3].Header = L("Status", "Status");
        UpdateSelectionCount();
        if (_serialBar?.Children.OfType<TextBlock>().FirstOrDefault() is TextBlock serialLabel)
            serialLabel.Text = T("RecordNavigation.Number");
    }

    private static string L(string key, string fallback)
        => Loc.Get("ItemsGroupWin." + key, fallback);

    private void ApplyGroupEditPermissions()
    {
        var creating = _isNewGroup || GridGroups.SelectedItem is null;
        var canCreate = AppHost.Permissions.Has(PermCat.Inventory.ItemCreate);
        var canUpdate = AppHost.Permissions.Has(PermCat.Inventory.ItemUpdate);
        var canEdit = creating ? canCreate : canUpdate;

        BtnNew.IsEnabled = canCreate;
        BtnSave.IsEnabled = canEdit;
        TxtGroupName.IsReadOnly = !canEdit;
        GridMaterials.IsReadOnly = !canEdit;
        GridMaterials.CanUserAddRows = canEdit;
        GridMaterials.CanUserDeleteRows = canEdit;
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnWindowLoaded;
        if (!AppHost.Permissions.Require(PermCat.Inventory.ItemView, "INVENTORY"))
        {
            Close();
            return;
        }
        ReloadGroups(_preferredGroupId);
        ApplyGroupEditPermissions();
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
            var memberCounts = ItemsGroupRepo.LoadMembership()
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
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ItemsGroupWin.xaml.ReloadGroups");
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
        ApplyGroupEditPermissions();
        UpdateSerial();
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
            var materials = MatRepo.LoadAll();
            var language = App.CurrentLanguageCode ?? "en";
            _materialOptions.Clear();
            _materialOptionsById.Clear();

            foreach (var material in materials.OrderBy(item => item.Code, StringComparer.Ordinal))
            {
                var displayName = language.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
                    ? material.Name
                    : material.Name;
                if (string.IsNullOrWhiteSpace(displayName))
                    displayName = material.Name;
                if (string.IsNullOrWhiteSpace(displayName))
                    displayName = material.Name;

                var option = new GroupMaterialOption
                {
                    Id = material.Id,
                    Code = material.Code,
                    DisplayName = displayName ?? string.Empty,
                    Status = material.Status
                };
                _materialOptions.Add(option);
                _materialOptionsById[option.Id] = option;
            }

            GridMaterials.Tag = _materialOptions;
            var assigned = groupId > 0
                ? ItemsGroupRepo.LoadMemberIds(groupId)
                : new HashSet<long>();
            _rows.Clear();

            foreach (var option in _materialOptions.Where(item => assigned.Contains(item.Id)))
            {
                _rows.Add(new GroupMaterialRow
                {
                    MaterialId = option.Id,
                    DisplayName = option.DisplayName,
                    Code = option.Code,
                    Status = option.Status
                });
            }

            _view?.Refresh();
            _loadedGroupId = groupId;
            _isDirty = false;
            TxtStatus.Text = L("Loaded", "Linked materials loaded. Add or remove rows, then select Save.");
            UpdateSelectionCount();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ItemsGroupWin.xaml.LoadGroupMaterials");
            ReportError("MGR-002", "Loading group membership failed.", ex);
            ShowError(L("LoadFailed", "Group materials could not be loaded."));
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
        if (row.MaterialId is null)
            return true;

        var query = TxtSearch?.Text?.Trim();
        if (string.IsNullOrWhiteSpace(query))
            return true;

        return row.Code.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || row.Status.Contains(query, StringComparison.OrdinalIgnoreCase);
    }

    private string CurrentSerialNumber()
    {
        if (_loadedGroupId.HasValue)
        {
            var index = _groups.ToList().FindIndex(item => item.Id == _loadedGroupId.Value);
            if (index >= 0) return (index + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return (_groups.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private void UpdateSerial() => _serial.Text = CurrentSerialNumber();

    private Task<bool> FetchTypedGroupNumberAsync(string typed)
    {
        var value = typed.Trim();
        GroupOption? match = null;
        if (int.TryParse(value, out var serial))
        {
            if (serial > 0 && serial <= _groups.Count)
                match = _groups[serial - 1];
        }
        else
        {
            match = _groups.FirstOrDefault(item =>
                string.Equals(item.Code, value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.Name, value, StringComparison.CurrentCultureIgnoreCase));
        }
        if (match is null) return Task.FromResult(false);
        SelectGroupOption(match);
        return Task.FromResult(_loadedGroupId == match.Id);
    }

    private Task NavigateGroupsAsync(int offset)
    {
        if (_groups.Count == 0) return Task.CompletedTask;
        var currentIndex = _loadedGroupId.HasValue
            ? _groups.ToList().FindIndex(item => item.Id == _loadedGroupId.Value)
            : _groups.Count;
        var target = ResolveSerialNavigationTarget(currentIndex, _groups.Count, offset);
        if (target >= 0 && target < _groups.Count)
            SelectGroupOption(_groups[target]);
        else
            UpdateSerial();
        return Task.CompletedTask;
    }

    private void SelectGroupOption(GroupOption group)
    {
        var alreadySelected = (GridGroups.SelectedItem as GroupOption)?.Id == group.Id;
        GridGroups.SelectedItem = group;
        GridGroups.ScrollIntoView(group);
        if (alreadySelected)
        {
            _loadedGroupId = group.Id;
            LoadGroupMaterials(group.Id);
            UpdateSerial();
        }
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
        UpdateSerial();
        ApplyGroupEditPermissions();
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
        UpdateSerial();
        TxtGroupName.Clear();
        TxtSearch.Clear();
        LoadGroupMaterials(0);
        ApplyGroupEditPermissions();
        TxtStatus.Text = L("NewHint", "Enter the group name, select its materials, then Save.");
        TxtGroupName.Focus();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _view?.Refresh();
        UpdateSelectionCount();
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if ((_isDirty || _isNewGroup) && !ConfirmDiscard())
            return;

        TxtSearch.Clear();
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

        if (!GridMaterials.CommitEdit(DataGridEditingUnit.Cell, true)
            || !GridMaterials.CommitEdit(DataGridEditingUnit.Row, true))
        {
            ShowWarn(L("CommitMaterial", "Finish the material selection before saving."));
            return;
        }

        var linkedRows = _rows.Where(row => row.MaterialId is > 0).ToList();
        if (linkedRows.Count != _rows.Count)
        {
            ShowWarn(L("SelectMaterial", "Choose a material for every row before saving."));
            return;
        }
        var materialIds = linkedRows.Select(row => row.MaterialId!.Value).ToList();
        if (materialIds.Distinct().Count() != materialIds.Count)
        {
            ShowWarn(L("DuplicateMaterial", "A material can appear only once in a group."));
            return;
        }

        _saving = true;
        BtnSave.IsEnabled = false;
        long? createdGroupId = null;
        var membershipsSaved = false;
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
            ItemsGroupRepo.SaveMembers(groupId, materialIds);
            membershipsSaved = true;
            _isNewGroup = false;
            ReloadGroups(groupId);
            ApplyGroupEditPermissions();
            _isDirty = false;
            TxtStatus.Text = L("Saved", "Material group and membership saved.");
            UpdateSelectionCount();
        }
        catch (Exception ex)
        {
            if (createdGroupId is > 0 && !membershipsSaved)
            {
                // Group creation and membership persistence use separate repositories.
                // Compensate if the second operation fails so a failed save cannot
                // leave an empty group that looks successfully created.
                try
                {
                    MatRepo.SoftDeleteGroup(createdGroupId.Value);
                }
                catch (Exception cleanupException)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.InventoryOperationFailed,
                        cleanupException,
                        "ItemsGroupWin.xaml.BtnSave_Click.CompensateGroupCreate");
                }

                _isNewGroup = false;
                ReloadGroups(_preferredGroupId);
            }
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ItemsGroupWin.xaml.BtnSave_Click");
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

        var linked = _rows.Count(row => row.MaterialId is > 0);
        var format = CompositeFormat.Parse(L("Count", "{0} linked materials"));
        TxtSelectionCount.Text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            format,
            linked);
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
        => AppHost.Logging?.LogError("ItemsGroup", $"[{code}] {message}", exception);

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class GroupOption
    {
        public long Id { get; init; }
        public string Code { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public int MemberCount { get; init; }
    }

    private void Rows_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems is not null)
        {
            foreach (GroupMaterialRow row in e.NewItems)
                row.PropertyChanged += GroupMaterialRow_PropertyChanged;
        }

        if (!_loading)
        {
            _isDirty = true;
            TxtStatus.Text = L("Unsaved", "You have unsaved membership changes.");
        }
        _view?.Refresh();
        UpdateSelectionCount();
    }

    private void GroupMaterialRow_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not GroupMaterialRow row)
            return;

        if (_updatingMaterialRow)
            return;

        if (e.PropertyName == nameof(GroupMaterialRow.MaterialId))
        {
            _updatingMaterialRow = true;
            try
            {
                if (row.MaterialId is long id && _materialOptionsById.TryGetValue(id, out var option))
                {
                    row.DisplayName = option.DisplayName;
                    row.Code = option.Code;
                    row.Status = option.Status;
                }
                else
                {
                    row.DisplayName = string.Empty;
                    row.Code = string.Empty;
                    row.Status = string.Empty;
                }
            }
            finally
            {
                _updatingMaterialRow = false;
            }
        }

        if (!_loading)
        {
            _isDirty = true;
            TxtStatus.Text = L("Unsaved", "You have unsaved membership changes.");
        }
        _view?.Refresh();
        UpdateSelectionCount();
    }

    private sealed class GroupMaterialOption
    {
        public long Id { get; init; }
        public string Code { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string Status { get; init; } = string.Empty;
    }

    private sealed class GroupMaterialRow : INotifyPropertyChanged
    {
        private long? _materialId;
        private string _code = string.Empty;
        private string _displayName = string.Empty;
        private string _status = string.Empty;

        public long? MaterialId
        {
            get => _materialId;
            set
            {
                if (_materialId == value)
                    return;
                _materialId = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MaterialId)));
            }
        }

        public string Code
        {
            get => _code;
            set
            {
                if (_code == value) return;
                _code = value ?? string.Empty;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Code)));
            }
        }

        public string DisplayName
        {
            get => _displayName;
            set
            {
                if (_displayName == value) return;
                _displayName = value ?? string.Empty;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
            }
        }

        public string Status
        {
            get => _status;
            set
            {
                if (_status == value) return;
                _status = value ?? string.Empty;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
