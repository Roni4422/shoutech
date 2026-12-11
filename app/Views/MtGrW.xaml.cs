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
    protected override string[] EssentialActionKeys => new[] { "MatGroupWin.New", "MatGroupWin.Save", "MatGroupWin.Refresh", "MatGroupWin.Promotions", "MatGroupWin.Close" };
    private readonly ObservableCollection<GroupMaterialRow> _rows = new();
    private readonly ObservableCollection<GroupOption> _groups = new();
    private bool _isNewGroup;
    private ICollectionView? _view;
    private bool _loading;
    private long? _preferredGroupId;
    private bool _saving;
    private bool _isDirty;
    private long? _loadedGroupId;

    public MatGroupWin()
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);
        GridMaterials.ItemsSource = _rows;
        GridGroups.ItemsSource = _groups;
        _view = CollectionViewSource.GetDefaultView(_rows);
        _view.Filter = FilterRow;
        Loaded += OnWindowLoaded;
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("Title", "Material Groups");
        LblGroup.Text = L("GroupName", "Group name");
        LblSearch.Text = L("Search", "Search");
        BtnSelectVisible.Content = L("SelectVisible", "Select visible");
        BtnClearVisible.Content = L("ClearVisible", "Clear visible");
        BtnNew.Content = L("New", "New");
        BtnManageGroups.Content = L("ManageGroups", "Manage group cards");
        BtnPromotions.Content = L("Promotions", "Promotions & conditions");
        BtnPromotions.ToolTip = L("PromotionsHint", "Define the rules applied when this group is used in sales invoices or POS.");
        UpdatePromotionButtonState();
        BtnRefresh.Content = L("Refresh", "Refresh");
        BtnSave.Content = L("Save", "Save");
        BtnClose.Content = L("Close", "Close");
        GridGroups.Columns[0].Header = L("Code", "Code");
        GridGroups.Columns[1].Header = L("Group", "Material group");
        GridGroups.Columns[2].Header = L("ParentGroup", "Parent group");
        GridGroups.Columns[3].Header = L("Materials", "Materials");
        GridMaterials.Columns[0].Header = L("Assigned", "Assigned");
        GridMaterials.Columns[1].Header = L("Code", "Code");
        GridMaterials.Columns[2].Header = L("Material", "Material");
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
            var groups = MatRepo.LoadGroups()
                .Where(group => !group.IsDeleted)
                .Select(group => new GroupOption
                {
                    Id = group.Id,
                    Code = group.Code,
                    Name = ResolveGroupName(group),
                    ParentCode = group.ParentCode,
                    MemberCount = memberCounts.GetValueOrDefault(group.Id)
                })
                .ToList();

            var groupNamesByCode = groups
                .GroupBy(group => group.Code, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
                group.ParentName = !string.IsNullOrWhiteSpace(group.ParentCode)
                    && groupNamesByCode.TryGetValue(group.ParentCode.Trim(), out var parentName)
                        ? parentName
                        : string.Empty;

            // Present material groups in parent/child order, matching the
            // hierarchical catalogs used by ERPNext and Al Ameen. Orphaned
            // and cyclic legacy nodes are retained at the root, never hidden.
            var childrenByParent = groups
                .GroupBy(group => group.ParentCode?.Trim() ?? string.Empty, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.OrderBy(item => item.Code, StringComparer.Ordinal).ToList(), StringComparer.OrdinalIgnoreCase);
            var orderedGroups = new List<GroupOption>();
            var visited = new HashSet<long>();
            void AppendChildren(string parentCode, int depth)
            {
                if (!childrenByParent.TryGetValue(parentCode, out var children))
                    return;
                foreach (var child in children)
                {
                    if (!visited.Add(child.Id))
                        continue;
                    child.Depth = depth;
                    child.DisplayName = string.Concat(Enumerable.Repeat("\u00A0\u00A0", depth)) + child.Name;
                    orderedGroups.Add(child);
                    AppendChildren(child.Code, depth + 1);
                }
            }

            AppendChildren(string.Empty, 0);
            foreach (var orphan in groups.OrderBy(group => group.Code, StringComparer.Ordinal))
            {
                if (!visited.Add(orphan.Id))
                    continue;
                orphan.Depth = 0;
                orphan.DisplayName = orphan.Name;
                orderedGroups.Add(orphan);
                AppendChildren(orphan.Code, 1);
            }

            _groups.Clear();
            foreach (var group in orderedGroups) _groups.Add(group);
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
                TxtStatus.Text = L("NoGroups", "No material groups yet. Choose New, enter a name such as Today offer, select materials, then Save.");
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
            LoadGroupMaterials(option.Id);
        UpdatePromotionButtonState();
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
            var assigned = groupId > 0 ? MatGroupRepo.LoadMemberIds(groupId) : new System.Collections.Generic.HashSet<long>();
            var materials = MatRepo.LoadAll();
            _rows.Clear();

            foreach (var material in materials.OrderBy(item => item.Code, StringComparer.Ordinal))
            {
                var displayName = material.Name;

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
;
    }

    private void GridGroups_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || GridGroups.SelectedItem is not GroupOption group)
            return;
        if (_isDirty && !_isNewGroup && !ConfirmDiscard())
        {
            _loading = true;
            GridGroups.SelectedItem = _groups.FirstOrDefault(item => item.Id == _loadedGroupId);
            _loading = false;
            return;
        }
        _isNewGroup = false;
        TxtGroupName.Text = group.Name;
        LoadGroupMaterials(group.Id);
        UpdatePromotionButtonState();
    }

    private void BtnNew_Click(object sender, RoutedEventArgs e)
    {
        if (_isDirty && !ConfirmDiscard())
            return;
        _loading = true;
        GridGroups.SelectedItem = null;
        _loading = false;
        _isNewGroup = true;
        _loadedGroupId = null;
        TxtGroupName.Clear();
        TxtSearch.Clear();
        LoadGroupMaterials(0);
        TxtStatus.Text = L("NewHint", "Enter the group name, select its materials, then Save.");
        TxtGroupName.Focus();
        UpdatePromotionButtonState();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _view?.Refresh();
        UpdateSelectionCount();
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

    private void BtnManageGroups_Click(object sender, RoutedEventArgs e)
    {
        if (_isDirty && !ConfirmDiscard())
            return;

        var window = new CatWin
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.ShowDialog();
        ReloadGroups((GridGroups.SelectedItem as GroupOption)?.Id);
    }

    private void BtnPromotions_Click(object sender, RoutedEventArgs e)
    {
        if (GridGroups.SelectedItem is not GroupOption group || group.Id <= 0)
            return;
        if (_isDirty)
        {
            ShowWarn(L("SaveMembershipBeforePromotions", "Save the group membership changes before defining promotions."));
            return;
        }
        if (!AppHost.Permissions.Require(PermCat.Sales.PromotionManage, "SALES"))
        {
            ShowWarn(L("PromotionPermission", "You do not have permission to manage sales promotions."));
            UpdatePromotionButtonState();
            return;
        }

        var window = new GroupOfferWin(group.Id, group.Name)
        {
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        window.ShowDialog();
    }

    private void UpdatePromotionButtonState()
    {
        if (BtnPromotions is null)
            return;
        BtnPromotions.IsEnabled = !_isNewGroup
            && GridGroups.SelectedItem is GroupOption selected
            && selected.Id > 0
            && AppHost.Permissions.Has(PermCat.Sales.PromotionManage);
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_isDirty && !ConfirmDiscard())
            return;

        TxtSearch.Clear();
        ReloadGroups((GridGroups.SelectedItem as GroupOption)?.Id);
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_saving)
            return;
        var group = GridGroups.SelectedItem as GroupOption;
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
            TxtStatus.Text = L("Saved", "Material group membership saved.");
            UpdateSelectionCount();
        }
        catch (Exception ex)
        {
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
        => DlgSvc.ConfirmDestructive(this, L("ConfirmDiscard", "Discard unsaved material group membership changes?"), Title);

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_isDirty && !ConfirmDiscard())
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
        public string? ParentCode { get; init; }
        public string ParentName { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public int Depth { get; set; }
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
