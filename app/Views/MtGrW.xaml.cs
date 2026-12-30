#nullable enable

using System;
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
    private readonly ObservableCollection<GroupItemRow> _rows = new();
    private readonly ObservableCollection<GroupOption> _groups = new();
    private bool _isNewGroup;
    private System.Collections.Generic.Dictionary<long, MatGroupRepo.ItemChoice> _choicesById = new();
    // True until the first load finishes: XAML field handlers
    // (ChkActive Checked, text changes) fire during
    // InitializeComponent, before TxtStatus exists, and
    // MarkFieldsDirty dereferenced it — NullReference in the
    // constructor, error window instead of Items Groups
    // (owner log 2026-12-25, UI-7004 MarkFieldsDirty).
    private bool _loading = true;
    private long? _preferredGroupId;
    private bool _saving;
    private bool _isDirty;
    private long? _loadedGroupId;

    public MatGroupWin()
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);
        GridItems.ItemsSource = _rows;
        GridGroups.ItemsSource = _groups;
        // Numbering is the first data column at the reading-start
        // side (right in Arabic), never the WPF row-header strip:
        // in RTL that strip stays at the far side with mirrored,
        // reversed digits (Man 2026-12-26 screenshot).
        ShouTech.App.Interaction.DataGridTableBehavior.SetShowRowNumbers(GridGroups, false);
        ShouTech.App.Interaction.DataGridTableBehavior.SetShowRowNumbers(GridItems, false);
        _rows.CollectionChanged += (_, _) => RenumberRows();
        _groups.CollectionChanged += (_, _) => RenumberGroups();
        // Entry table: one trailing blank line whose ItemName cell
        // is the item search; typing part of a name adds the item.
        ShouTech.App.Interaction.DataGridTableBehavior.EnableTrailingBlankRow(
            GridItems, CreateRow,
            row => row is GroupItemRow r && r.ItemId is null
                   && string.IsNullOrWhiteSpace(r.ItemName));
        Loaded += OnWindowLoaded;
    }

    protected override void ApplyLocalizedText()
    {
        Title = L("Title", "Items groups");
        GrpGroups.Header = L("SectionGroups", "Items groups");
        GrpItems.Header = L("SectionItems", "Items linked to this group");
        LblCode.Text = L("Code", "Code");
        LblGroup.Text = L("GroupName", "Group name");
        LblNameEn.Text = L("EnglishName", "English name");
        LblParent.Text = L("ParentGroup", "Parent group");
        LblWarehouse.Text = L("DefaultWarehouse", "Default warehouse");
        LblActive.Text = L("Active", "Active");
        LblNotes.Text = L("Notes", "Notes");
        BtnOffers.Content = L("Offers", "Offers");
        BtnNew.Content = L("New", "New");
        BtnDelete.Content = L("Delete", "Delete");
        BtnRefresh.Content = L("Refresh", "Refresh");
        BtnSave.Content = L("Save", "Save");
        BtnClose.Content = L("Close", "Close");
        GridGroups.Columns[0].Header = "#";
        GridGroups.Columns[1].Header = L("Code", "Code");
        GridGroups.Columns[2].Header = L("Group", "Items group");
        GridGroups.Columns[3].Header = L("Items", "Items");
        GridItems.Columns[0].Header = "#";
        GridItems.Columns[1].Header = L("Item", "Item");
        GridItems.Columns[2].Header = L("Code", "Code");
        GridItems.Columns[3].Header = L("Status", "Status");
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
            var groups = MatGroupRepo.LoadWindowGroups()
                .Select(group => new GroupOption
                {
                    Id = group.Id,
                    Code = group.Code,
                    DisplayName = ResolveGroupName(group),
                    Name = group.Name,
                    NameEn = group.NameEn,
                    ParentCode = group.ParentCode,
                    Warehouse = group.Warehouse,
                    Notes = group.Notes,
                    IsActive = string.Equals(group.Status, "Active", StringComparison.OrdinalIgnoreCase),
                    MemberCount = memberCounts.GetValueOrDefault(group.Id)
                })
                .OrderBy(group => group.Code, StringComparer.Ordinal)
                .ToList();

            _groups.Clear();
            foreach (var group in groups) _groups.Add(group);
            var selected = groups.FirstOrDefault(group => group.Id == preferredGroupId)
                ?? groups.FirstOrDefault();
            GridGroups.SelectedItem = selected;
            _isNewGroup = false;
            LoadGroupFields(selected);

            if (selected is null)
            {
                _rows.Clear();
                _loadedGroupId = null;
                _isDirty = false;
                TxtStatus.Text = L("NoGroups", "No items groups yet. Choose New, enter a name such as Today offer, select items, then Save.");
                UpdateSelectionCount();
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.xaml.ReloadGroups");
            ReportError("MGR-001", "Loading items groups failed.", ex);
            // Opening must never be blocked by a modal error
            // (owner 2026-12-25: error window, groups window
            // never opened): the window stays open and usable,
            // the failure shows in the status line, Refresh
            // retries after the cause is fixed.
            TxtStatus.Text = L("LoadFailed", "Items groups could not be loaded.");
        }
        finally
        {
            _loading = false;
        }

        if (GridGroups.SelectedItem is GroupOption option)
            LoadGroupItems(option.Id);
    }

    private static string ResolveGroupName(MatGroupRepo.WindowGroup group)
    {
        var language = App.CurrentLanguageCode ?? "en";
        var name = language.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
            ? group.Name
            : group.NameEn;
        if (string.IsNullOrWhiteSpace(name))
            name = group.Name;
        return string.IsNullOrWhiteSpace(name) ? group.Code : name;
    }

    // Members only (Man 2026-12-26): the table never loads every
    // item as a checkbox list. A new group starts empty; the user
    // adds each item by typing part of its name in the ItemName
    // search column, and clearing a name removes the membership.
    private void LoadGroupItems(long groupId)
    {
        if (_loading)
            return;

        _loading = true;
        try
        {
            _choicesById = MatGroupRepo.LoadItemChoices()
                .ToDictionary(item => item.Id);
            var assigned = groupId > 0
                ? MatGroupRepo.LoadMemberIds(groupId)
                : new System.Collections.Generic.HashSet<long>();
            _rows.Clear();
            foreach (var item in assigned
                         .Select(id => _choicesById.GetValueOrDefault(id))
                         .Where(item => item is not null)
                         .OrderBy(item => item!.Code, StringComparer.Ordinal))
            {
                var row = CreateRow();
                row.ItemId = item!.Id;
                row.ItemCode = item.Code;
                row.ItemName = item.Name;
                row.Status = item.Status;
                _rows.Add(row);
            }
            // One trailing blank search line, nothing else on New.
            _rows.Add(CreateRow());
            RenumberRows();
            _loadedGroupId = groupId > 0 ? groupId : null;
            _isDirty = false;
            TxtStatus.Text = L("Loaded", "Type part of an item name in the Item column to add it. Changes are not saved until you select Save membership.");
            UpdateSelectionCount();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.xaml.LoadGroupItems");
            ReportError("MGR-002", "Loading group membership failed.", ex);
            TxtStatus.Text = L("LoadFailed", "Items group membership could not be loaded.");
        }
        finally
        {
            _loading = false;
        }
    }

    private GroupItemRow CreateRow()
    {
        var row = new GroupItemRow();
        row.PropertyChanged += (_, args) => OnRowChanged(row, args.PropertyName);
        return row;
    }

    private void OnRowChanged(GroupItemRow row, string? property)
    {
        if (_loading || property is not (nameof(GroupItemRow.ItemId)
                or nameof(GroupItemRow.ItemName)))
            return;
        if (property == nameof(GroupItemRow.ItemId) && row.ItemId is long id)
        {
            // The same item twice in one group is one membership.
            if (_rows.Any(other => !ReferenceEquals(other, row)
                                   && other.ItemId == id))
            {
                _loading = true;
                row.ItemId = null;
                row.ItemCode = string.Empty;
                row.ItemName = string.Empty;
                row.Status = string.Empty;
                _loading = false;
                TxtStatus.Text = L("DuplicateItem", "This item is already in the group.");
                return;
            }
            if (_choicesById.TryGetValue(id, out var choice))
                row.Status = choice.Status;
        }
        _isDirty = true;
        TxtStatus.Text = L("Unsaved", "You have unsaved membership changes.");
        UpdateSelectionCount();
    }

    private void RenumberRows()
    {
        for (var i = 0; i < _rows.Count; i++)
            _rows[i].Number = i + 1;
    }

    private void RenumberGroups()
    {
        for (var i = 0; i < _groups.Count; i++)
            _groups[i].Number = i + 1;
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
        LoadGroupFields(group);
        LoadGroupItems(group.Id);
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
        LoadGroupFields(null);
        TxtGroupName.Clear();
        LoadGroupItems(0);
        TxtStatus.Text = L("NewHint", "Enter the group name, select its items, then Save.");
        TxtGroupName.Focus();
    }

    // Delete the selected ITEMS GROUP (owner 2026-12-17: items
    // groups and classes are distinct entities). This button used
    // to open ClsWin — the CLASS card — from the items-groups
    // window, and no path deleted an items group at all (the
    // centrally injected Delete only reported "unavailable").
    // SoftDeleteGroup's kind-scoped guard refuses while children,
    // items or membership rows still point at the group.
    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (GridGroups.SelectedItem is not GroupOption group || _isNewGroup)
        {
            ShowWarn(L("SelectGroup", "Select an items group first."));
            return;
        }
        if (!DlgSvc.ConfirmDestructive(this,
                string.Format(System.Globalization.CultureInfo.CurrentCulture,
                    CompositeFormat.Parse(L("DeleteConfirm", "Delete items group {0} - {1}?")),
                    group.Code, group.DisplayName),
                Title))
            return;
        try
        {
            MatRepo.SoftDeleteGroup(group.Id);
            _isDirty = false;
            ReloadGroups();
            TxtStatus.Text = L("Deleted", "Items group deleted.");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.BtnDelete_Click");
            ReportError("MGR-004", "Deleting items group failed.", ex);
            ShowError(L("DeleteFailed", "The items group was not deleted."), ex);
        }
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        if (_isDirty && !ConfirmDiscard())
            return;

        ReloadGroups((GridGroups.SelectedItem as GroupOption)?.Id);
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_saving)
            return;
        var group = GridGroups.SelectedItem as GroupOption;
        var groupName = LangDirSv.WesternDigits((TxtGroupName.Text ?? string.Empty).Trim());
        if (string.IsNullOrWhiteSpace(groupName)
            && string.IsNullOrWhiteSpace(TxtGroupNameEn.Text))
        {
            ShowWarn(L("EnterName", "Enter the group name first."));
            TxtGroupName.Focus();
            return;
        }

        GridItems.CommitEdit(DataGridEditingUnit.Cell, true);
        GridItems.CommitEdit(DataGridEditingUnit.Row, true);

        _saving = true;
        BtnSave.IsEnabled = false;
        try
        {
            long groupId;
            if (_isNewGroup || group is null)
            {
                var existing = MatRepo.LoadItemsGroups();
                var codes = existing.Select(item => item.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var next = existing.Select(item => long.TryParse(item.Code, out var value) ? value : 0).DefaultIfEmpty(0).Max() + 1;
                while (codes.Contains(next.ToString(System.Globalization.CultureInfo.InvariantCulture))) next++;
                var created = MatRepo.SaveGroup(new MatRepo.MatGroupRec
                {
                    Kind = "itemsGroup",
                    Code = next.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Name = PrimaryName(groupName),
                    NameEn = SecondaryName(groupName),
                    ParentCode = SelectedParentCode(),
                    Warehouse = SelectedWarehouseValue(),
                    Notes = TxtNotes.Text?.Trim() ?? string.Empty,
                    Status = ChkActive.IsChecked == true ? "Active" : "Inactive",
                    IsDeleted = false
                }, true);
                groupId = created.Id;
            }
            else
            {
                groupId = group.Id;
                var record = MatRepo.LoadItemsGroups().FirstOrDefault(item => item.Id == groupId);
                if (record is not null)
                {
                    // Only the fields column is rewritten; specs, image
                    // and sales-class flag owned by ClsWin are preserved
                    // on the loaded record.
                    record.Name = PrimaryName(groupName);
                    record.NameEn = SecondaryName(groupName);
                    record.ParentCode = SelectedParentCode();
                    record.Warehouse = SelectedWarehouseValue();
                    record.Notes = TxtNotes.Text?.Trim() ?? string.Empty;
                    record.Status = ChkActive.IsChecked == true ? "Active" : "Inactive";
                    MatRepo.SaveGroup(record, false);
                }
            }
            MatGroupRepo.SaveMembers(groupId, _rows.Where(row => row.ItemId is > 0).Select(row => row.ItemId!.Value));
            _isNewGroup = false;
            ReloadGroups(groupId);
            _isDirty = false;
            TxtStatus.Text = L("Saved", "Items group membership saved.");
            UpdateSelectionCount();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.xaml.BtnSave_Click");
            ReportError("MGR-003", "Saving group membership failed.", ex);
            ShowError(L("SaveFailed", "Items group membership could not be saved."));
        }
        finally
        {
            _saving = false;
            BtnSave.IsEnabled = true;
        }
    }


    // ---- Fields column (reading-start column) ------------------------
    // Every field here persists to item_groups and has a real
    // consumer: code/name identify the group everywhere; parent nests
    // it in the directory tree; default warehouse feeds invoice line
    // defaults (MatGroupRepo.DefaultWarehouseCodeFor); Active gates
    // MatCard assignment and group-offer resolution; notes are shown
    // on the group card. Accounts/tax/price-list defaults are NOT
    // shown: no schema or consumer exists for them yet, and a
    // decorative field would silently do nothing.
    private static bool IsArabic =>
        (App.CurrentLanguageCode ?? "en").StartsWith("ar", StringComparison.OrdinalIgnoreCase);

    // Name is the local (Arabic) name and EnglishName its Latin twin,
    // in every UI language; filling only one mirrors it to the other
    // so the group is never nameless in the other language.
    private string PrimaryName(string edited)
    {
        var en = TxtGroupNameEn.Text?.Trim() ?? string.Empty;
        return string.IsNullOrWhiteSpace(edited) ? en : edited;
    }
    private string SecondaryName(string edited)
    {
        var en = TxtGroupNameEn.Text?.Trim() ?? string.Empty;
        return string.IsNullOrWhiteSpace(en) ? edited : en;
    }

    private void LoadGroupFields(GroupOption? group)
    {
        _loading = true;
        try
        {
            TxtGroupCode.Text = group?.Code ?? string.Empty;
            TxtGroupName.Text = group?.Name ?? string.Empty;
            TxtGroupNameEn.Text = group?.NameEn ?? string.Empty;
            TxtNotes.Text = group?.Notes ?? string.Empty;
            ChkActive.IsChecked = group?.IsActive ?? true;
            FillParentOptions(group);
            FillWarehouseOptions(group?.Warehouse);
            BtnOffers.IsEnabled = group is not null;
        }
        finally { _loading = false; }
    }

    private void FillParentOptions(GroupOption? current)
    {
        var options = new System.Collections.Generic.List<ParentOption>
        {
            new(null, L("NoParent", "(no parent)"))
        };
        // Exclude self and descendants: a cycle would break the tree.
        var excluded = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (current is not null)
        {
            excluded.Add(current.Code);
            var grew = true;
            while (grew)
            {
                grew = false;
                foreach (var g in _groups)
                    if (g.ParentCode is not null && excluded.Contains(g.ParentCode) && excluded.Add(g.Code))
                        grew = true;
            }
        }
        foreach (var g in _groups)
            if (!excluded.Contains(g.Code))
                options.Add(new ParentOption(g.Code, g.Code + " - " + g.DisplayName));
        CmbParent.ItemsSource = options;
        CmbParent.SelectedValue = current?.ParentCode;
        if (CmbParent.SelectedItem is null)
            CmbParent.SelectedIndex = 0;
    }

    private void FillWarehouseOptions(string? stored)
    {
        var options = new System.Collections.Generic.List<WarehouseOption>
        {
            new(null, L("NoDefaultWarehouse", "(document warehouse)"))
        };
        try
        {
            foreach (var w in MatRepo.LoadWarehouses())
            {
                if (w.IsDeleted) continue;
                var name = IsArabic
                    ? (string.IsNullOrWhiteSpace(w.Name) ? w.NameEn : w.Name)
                    : (string.IsNullOrWhiteSpace(w.NameEn) ? w.Name : w.NameEn);
                var code = w.Code.ToString(System.Globalization.CultureInfo.InvariantCulture);
                options.Add(new WarehouseOption(code,
                    string.IsNullOrWhiteSpace(name) ? code : code + " - " + name));
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.FillWarehouseOptions");
        }
        CmbWarehouse.ItemsSource = options;
        // Stored value is the numeric warehouse code (legacy rows may
        // hold a name; match either, like ClsWin).
        var match = options.FirstOrDefault(o => o.Value is not null
            && (string.Equals(o.Value, stored?.Trim(), StringComparison.OrdinalIgnoreCase)
                || o.Display.EndsWith(" - " + (stored?.Trim() ?? ""), StringComparison.OrdinalIgnoreCase)));
        CmbWarehouse.SelectedItem = match ?? options[0];
    }

    private string? SelectedParentCode() => (CmbParent.SelectedItem as ParentOption)?.Code;
    private string? SelectedWarehouseValue() => (CmbWarehouse.SelectedItem as WarehouseOption)?.Value;

    private void MarkFieldsDirty()
    {
        if (_loading || TxtStatus is null) return;
        _isDirty = true;
        TxtStatus.Text = L("Unsaved", "You have unsaved membership changes.");
    }

    private void Field_TextChanged(object sender, TextChangedEventArgs e) => MarkFieldsDirty();
    private void Field_SelectionChanged(object sender, SelectionChangedEventArgs e) => MarkFieldsDirty();
    private void Field_CheckedChanged(object sender, RoutedEventArgs e) => MarkFieldsDirty();

    // Code is search-only (number rule): typing a code and Enter
    // fetches that group and highlights its row; it never edits.
    private void TxtGroupCode_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key != System.Windows.Input.Key.Enter)
            return;
        e.Handled = true;
        var needle = LangDirSv.WesternDigits((TxtGroupCode.Text ?? string.Empty).Trim());
        var match = _groups.FirstOrDefault(g =>
            string.Equals(g.Code, needle, StringComparison.OrdinalIgnoreCase))
            ?? _groups.FirstOrDefault(g =>
                g.DisplayName.Contains(needle, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return;
        GridGroups.SelectedItem = match;
        GridGroups.ScrollIntoView(match);
        GridGroups.Focus();
    }

    private void BtnOffers_Click(object sender, RoutedEventArgs e)
    {
        if (GridGroups.SelectedItem is not GroupOption group || _isNewGroup)
        {
            ShowWarn(L("SaveBeforeOffers", "Save the items group before defining its offers."));
            return;
        }
        if (!AppHost.Permissions.Has(PermCat.Sales.PromotionManage))
        {
            ShowWarn(T("GroupPromotions.PermissionDenied"));
            return;
        }
        try
        {
            ShouTech.App.Services.WindowActivator.ShowModeless(new GroupOfferWin(group.Id, group.DisplayName), this);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "MatGroupWin.BtnOffers_Click");
            ShowError(L("LoadFailed", "Items groups could not be loaded."));
        }
    }

    private sealed record ParentOption(string? Code, string Display)
    {
        public override string ToString() => Display;
    }
    private sealed record WarehouseOption(string? Value, string Display)
    {
        public override string ToString() => Display;
    }

    private void UpdateSelectionCount()
    {
        if (TxtSelectionCount is null)
            return;

        var assigned = _rows.Count(row => row.ItemId is > 0);
        var format = CompositeFormat.Parse(L("Count", "{0} items in the group"));
        TxtSelectionCount.Text = string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            format,
            assigned);
    }

    private bool ConfirmDiscard()
        => DlgSvc.ConfirmDestructive(this, L("ConfirmDiscard", "Discard unsaved items group membership changes?"), Title);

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
        => AppHost.Logging?.LogError("ItemGroups", $"[{code}] {message}", exception);

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private sealed class GroupOption : INotifyPropertyChanged
    {
        private int _number;
        public int Number
        {
            get => _number;
            set { if (_number != value) { _number = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Number))); } }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public long Id { get; init; }
        public string Code { get; init; } = string.Empty;
        public string DisplayName { get; init; } = string.Empty;
        public string Name { get; init; } = string.Empty;
        public string NameEn { get; init; } = string.Empty;
        public string? ParentCode { get; init; }
        public string? Warehouse { get; init; }
        public string Notes { get; init; } = string.Empty;
        public bool IsActive { get; init; } = true;
        public int MemberCount { get; init; }
    }

    private sealed class GroupItemRow : INotifyPropertyChanged
    {
        private int _number;
        private long? _itemId;
        private string _itemCode = string.Empty;
        private string _itemName = string.Empty;
        private string _status = string.Empty;

        public int Number
        {
            get => _number;
            set => Set(ref _number, value, nameof(Number));
        }
        // ItemId/ItemCode/ItemName are the central item-search
        // fill targets: typing part of a name in ItemName searches
        // and fills all three (LookupSuggest RowFill).
        public long? ItemId
        {
            get => _itemId;
            set => Set(ref _itemId, value, nameof(ItemId));
        }
        public string ItemCode
        {
            get => _itemCode;
            set => Set(ref _itemCode, value, nameof(ItemCode));
        }
        public string ItemName
        {
            get => _itemName;
            set => Set(ref _itemName, value, nameof(ItemName));
        }
        public string Status
        {
            get => _status;
            set => Set(ref _status, value, nameof(Status));
        }

        private void Set<T>(ref T field, T value, string name)
        {
            if (System.Collections.Generic.EqualityComparer<T>.Default.Equals(field, value))
                return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }
}
