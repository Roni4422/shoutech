using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Group master manager for party groups (Customers.CustomerGroups) and
/// sales-rep groups (SalesRep.SalesRepGroups). Both group tables are served
/// by MasterCardService (migration 031); this window is the list + editor
/// surface: New / Save / Delete (soft, guarded in the service) over real
/// rows — groups feed the CstCard / RepCard group lookups.
/// </summary>
public sealed class GroupManagerWin : BaseWin, IWindowMode
{
    protected override string? ScheduleTintName => "Topaz";
    public enum GroupKind
    {
        Party,
        SalesRep
    }

    private readonly GroupKind _kind;

    /// <summary>The group kind this window manages (Step 11 router
    /// identity: Party groups vs SalesRep groups).</summary>
    public GroupKind Kind => _kind;
    public string ModeKey => _kind.ToString();

    private readonly DataGrid _grid = new();
    private readonly ObservableCollection<GroupRow> _rows = new();
    private readonly TextBox _txtCode = new();
    private readonly TextBox _txtNameEn = new();
    private readonly TextBox _txtNameAr = new();
    private readonly CheckBox _chkActive = new() { IsChecked = true };
    private readonly ComboBox _cmbPartyKind = new();
    private readonly ComboBox _cmbParent = new();
    private string _loadedPartyKind = PartyKinds.Customer;
    private Guid? _loadedParentId;
    private readonly Button _btnNew = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnClose = new();
    private readonly TextBlock _lblStatus = new();
    private Guid? _editingId;

    public GroupManagerWin(GroupKind kind)
    {
        _kind = kind;
        Width = 760;
        Height = 500;
        MinWidth = 640;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        ApplyLocalizedText();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(10) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnClose, "Common.Close");
        _btnNew.Click += (_, _) => ClearEditor();
        _btnSave.Click += async (_, _) => await SaveAsync();
        _btnDelete.Click += async (_, _) => await DeleteAsync();
        _btnClose.Click += (_, _) => Close();
        AttachEnterAction(_txtCode, () =>
        {
            var row = _rows.FirstOrDefault(r => string.Equals(
                r.Code, _txtCode.Text.Trim(), StringComparison.OrdinalIgnoreCase));
            if (row is not null)
                SelectGridRow(_grid, row);
        });
        foreach (var b in new[] { _btnNew, _btnSave, _btnDelete, _btnClose })
            toolbar.Children.Add(b);

        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);

        var footer = new Border
        {
            Margin = new Thickness(0, 8, 0, 0),
            Padding = new Thickness(8, 6, 8, 6),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        footer.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        footer.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        footer.Child = _lblStatus;
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        root.Children.Add(actionBar);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Editor = one shared column grid (3 pairs + the Active field),
        // side labels, edges aligned (Phenix rule).
        var editor = CreateFormGrid(4);
        editor.Margin = new Thickness(0, 0, 0, 8);
        AddFormField(editor, 0, 0, "MasterCards.Code", _txtCode);
        AddFormField(editor, 0, 1, "MasterCards.NameEn", _txtNameEn);
        AddFormField(editor, 0, 2, "MasterCards.NameAr", _txtNameAr);
        AddFormField(editor, 0, 3, "MasterCards.Active", _chkActive);
        if (_kind == GroupKind.Party)
        {
            // Party groups carry a Kind (customer/supplier) and an
            // optional parent group; without these fields every save
            // rewrote Kind=Customer and cleared the parent.
            _cmbPartyKind.Items.Add(T("CustCard.Customer"));
            _cmbPartyKind.Items.Add(T("CustCard.Supplier"));
            _cmbPartyKind.SelectedIndex = 0;
            AddFormField(editor, 1, 0, "MasterCards.Kind", _cmbPartyKind);
            AddFormField(editor, 1, 1, "MasterCards.ParentGroup", _cmbParent);
            _cmbPartyKind.SelectionChanged += (_, _) => RefreshParentOptions();
        }
        Grid.SetRow(editor, 0);
        body.Children.Add(editor);

        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.IsReadOnly = true;
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");
        _grid.ItemsSource = _rows;
        _grid.Columns.Add(TextCol(nameof(GroupRow.Code), 130));
        _grid.Columns.Add(TextCol(nameof(GroupRow.NameEn), 240));
        _grid.Columns.Add(TextCol(nameof(GroupRow.NameAr), 240));
        _grid.Columns.Add(TextCol(nameof(GroupRow.ActiveText), 80));
        _grid.SelectionChanged += (_, _) =>
        {
            if (_grid.SelectedItem is GroupRow row)
            {
                _editingId = row.Id;
                _txtCode.Text = row.Code;
                _txtNameEn.Text = row.NameEn;
                _txtNameAr.Text = row.NameAr;
                _chkActive.IsChecked = row.IsActive;
                _loadedPartyKind = row.PartyKind;
                _loadedParentId = row.ParentId;
                _cmbPartyKind.SelectedIndex = row.PartyKind == PartyKinds.Supplier ? 1 : 0;
                RefreshParentOptions();
            }
        };
        Grid.SetRow(_grid, 1);
        body.Children.Add(_grid);

        root.Children.Add(body);
        Content = root;
    }

    private async Task RefreshAsync()
    {
        _rows.Clear();
        if (AppHost.MasterCards is null)
        {
            _lblStatus.Text = T("MasterCards.ServiceUnavailable");
            return;
        }
        try
        {
            if (_kind == GroupKind.Party)
            {
                foreach (var group in await AppHost.MasterCards.GetPartyGroupsAsync(CurrentCompanyCode))
                    _rows.Add(new GroupRow { Id = group.Id, PartyKind = group.Kind, ParentId = group.ParentId, Code = group.Code, NameEn = group.NameEn, NameAr = group.NameAr ?? "", IsActive = group.IsActive });
            }
            else
            {
                foreach (var group in await AppHost.MasterCards.GetSalesRepGroupsAsync(CurrentCompanyCode))
                    _rows.Add(new GroupRow { Id = group.Id, Code = group.Code, NameEn = group.NameEn, NameAr = group.NameAr ?? "", IsActive = group.IsActive });
            }
            var keep = _rows.FirstOrDefault(r => r.Id == _editingId);
            if (keep is not null)
                SelectGridRow(_grid, keep);
            else
                SelectFirstGridRow(_grid);
            _lblStatus.Text = $"{T("DocSearch.Results")}: {_rows.Count}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "GroupManagerWin.Refresh");
            _lblStatus.Text = ex.Message;
        }
    }

    private void RefreshParentOptions()
    {
        if (_kind != GroupKind.Party)
            return;
        var kind = _cmbPartyKind.SelectedIndex == 1 ? PartyKinds.Supplier : PartyKinds.Customer;
        _cmbParent.Items.Clear();
        _cmbParent.Items.Add(T("MasterCards.NoParent"));
        foreach (var row in _rows)
        {
            if (row.PartyKind != kind || (_editingId.HasValue && row.Id == _editingId.Value))
                continue;
            _cmbParent.Items.Add(row);
        }
        _cmbParent.SelectedIndex = 0;
        if (_loadedParentId.HasValue)
        {
            foreach (var item in _cmbParent.Items)
            {
                if (item is GroupRow candidate && candidate.Id == _loadedParentId.Value)
                {
                    _cmbParent.SelectedItem = candidate;
                    break;
                }
            }
        }
    }

    private void ClearEditor()
    {
        _editingId = null;
        _txtCode.Text = string.Empty;
        _txtNameEn.Text = string.Empty;
        _txtNameAr.Text = string.Empty;
        _chkActive.IsChecked = true;
        _loadedPartyKind = PartyKinds.Customer;
        _loadedParentId = null;
        _cmbPartyKind.SelectedIndex = 0;
        RefreshParentOptions();
        _grid.SelectedItem = null;
    }

    private async Task SaveAsync()
    {
        if (AppHost.MasterCards is null) return;
        var permission = _kind == GroupKind.Party ? PermCat.Customers.Update : PermCat.Representatives.Update;
        if (!AppHost.Permissions.Has(permission))
        {
            MessageBox.Show(this, T("MasterCards.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try
        {
            if (_kind == GroupKind.Party)
            {
                var group = new PartyGroup
                {
                    Id = _editingId ?? Guid.NewGuid(),
                    Kind = _cmbPartyKind.SelectedIndex == 1 ? PartyKinds.Supplier : PartyKinds.Customer,
                    ParentId = _cmbParent.SelectedItem is GroupRow parent ? parent.Id : null,
                    Code = _txtCode.Text.Trim(),
                    NameEn = _txtNameEn.Text.Trim(),
                    NameAr = string.IsNullOrWhiteSpace(_txtNameAr.Text) ? null : _txtNameAr.Text.Trim(),
                    IsActive = _chkActive.IsChecked == true
                };
                _editingId = await AppHost.MasterCards.SavePartyGroupAsync(CurrentCompanyCode, group, CurrentUserId);
            }
            else
            {
                var group = new SalesRepGroup
                {
                    Id = _editingId ?? Guid.NewGuid(),
                    Code = _txtCode.Text.Trim(),
                    NameEn = _txtNameEn.Text.Trim(),
                    NameAr = string.IsNullOrWhiteSpace(_txtNameAr.Text) ? null : _txtNameAr.Text.Trim(),
                    IsActive = _chkActive.IsChecked == true
                };
                _editingId = await AppHost.MasterCards.SaveSalesRepGroupAsync(CurrentCompanyCode, group, CurrentUserId);
            }
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private async Task DeleteAsync()
    {
        if (AppHost.MasterCards is null)
        {
            MessageBox.Show(this, T("MasterCards.ServiceUnavailable"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (_editingId is null)
        {
            MessageBox.Show(this, T("Common.SelectRecord"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var permission = _kind == GroupKind.Party ? PermCat.Customers.Delete : PermCat.Representatives.Delete;
        if (!AppHost.Permissions.Has(permission))
        {
            MessageBox.Show(this, T("MasterCards.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        
        if (!DlgSvc.ConfirmDestructive(this, T("MasterCards.ConfirmDelete"), Title)) return;
        try
        {
            if (_kind == GroupKind.Party)
                await AppHost.MasterCards.DeletePartyGroupAsync(CurrentCompanyCode, _editingId.Value, CurrentUserId);
            else
                await AppHost.MasterCards.DeleteSalesRepGroupAsync(CurrentCompanyCode, _editingId.Value, CurrentUserId);
            ClearEditor();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = T(_kind == GroupKind.Party ? "MasterCards.PartyGroupsTitle" : "MasterCards.RepGroupsTitle");
        if (_grid.Columns.Count >= 4)
        {
            _grid.Columns[0].Header = T("MasterCards.Code");
            _grid.Columns[1].Header = T("MasterCards.NameEn");
            _grid.Columns[2].Header = T("MasterCards.NameAr");
            _grid.Columns[3].Header = T("MasterCards.Active");
        }
        // Parent combo rows render through GroupRow.ToString, which
        // follows the UI language: rebuild so a live switch repaints.
        if (_kind == GroupKind.Party && _rows.Count > 0)
            RefreshParentOptions();
        RefreshLocalizedContent(Content as DependencyObject);
    }

    private static void RefreshLocalizedContent(DependencyObject? parent)
    {
        if (parent == null) return;
        if (parent is Button button && button.Tag is string bKey)
            button.Content = T(bKey);
        if (parent is TextBlock tb && tb.Tag is string tKey)
            tb.Text = T(tKey);
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            RefreshLocalizedContent(System.Windows.Media.VisualTreeHelper.GetChild(parent, i));
    }


    private static void StyleButton(Button btn, string key)
    {
        btn.Content = T(key);
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.Tag = key;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    private static DataGridTextColumn TextCol(string path, double width)
        => new()
        {
            Binding = new Binding(path) { Mode = BindingMode.OneWay },
            Width = width,
            IsReadOnly = true
        };

    private sealed class GroupRow
    {
        public Guid Id { get; set; }
        public string Code { get; set; } = "";
        public string NameEn { get; set; } = "";
        public string NameAr { get; set; } = "";
        public bool IsActive { get; set; }
        public string PartyKind { get; set; } = PartyKinds.Customer;
        public Guid? ParentId { get; set; }
        public string ActiveText => IsActive ? "Yes" : "No";

        // Parent-combo display: code + name in the UI language
        // (Arabic prefers NameAr, others NameEn, each falling back
        // to the other) — never always Arabic.
        public override string ToString()
        {
            var arabic = (App.CurrentLanguageCode ?? "en")
                .StartsWith("ar", StringComparison.OrdinalIgnoreCase);
            var name = arabic
                ? (string.IsNullOrWhiteSpace(NameAr) ? NameEn : NameAr)
                : (string.IsNullOrWhiteSpace(NameEn) ? NameAr : NameEn);
            if (string.IsNullOrWhiteSpace(name))
                return Code;
            return string.IsNullOrWhiteSpace(Code)
                || string.Equals(name.Trim(), Code.Trim(), StringComparison.OrdinalIgnoreCase)
                ? name.Trim()
                : Code + " - " + name.Trim();
        }
    }
}
