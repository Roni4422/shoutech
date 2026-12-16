using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// CRM service requests (stage 8, migration 153): the after-sales
/// register for customer/supplier parties, with kind, priority, due
/// date, optional warranty/contract links and resolution. Saving keeps
/// one linked follow-up activity in step, so the CRM activities
/// worklist carries the same due date and completion. The status line
/// is the service summary report (open / overdue / urgent / resolved).
/// </summary>
public sealed class CrmSvcWin : BaseWin
{
    protected override string? ScheduleTintName => "Zephyr";

    private readonly CrmService? _service;
    private readonly List<CrmServiceRequest> _rows = new();
    private readonly List<CrmPartyOption> _parties = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly TextBlock _header = new();
    private readonly TextBlock _statusBar = new();
    private readonly CheckBox _openOnly = new();
    private readonly TextBox _requestNo = new();
    private readonly ComboBox _party = new();
    private readonly TextBox _subject = new();
    private readonly TextBox _description = new();
    private readonly ComboBox _kind = new();
    private readonly ComboBox _priority = new();
    private readonly ComboBox _status = new();
    private readonly TextBox _contactName = new();
    private readonly TextBox _contactPhone = new();
    private readonly TextBox _assignedTo = new();
    private readonly DatePicker _opened = new();
    private readonly DatePicker _due = new();
    private readonly DatePicker _resolved = new();
    private readonly TextBox _resolution = new();
    private readonly TextBox _warrantyId = new();
    private readonly TextBox _contractId = new();
    private readonly Button _newButton = new();
    private readonly Button _saveButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();
    private Guid? _selectedId;

    public CrmSvcWin()
    {
        _service = AppHost.Crm;
        Width = 1120; Height = 660; MinWidth = 640; MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Crm.ServiceView))
        {
            MessageBox.Show(this, T("Crm.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        var statusBorder = new Border
        {
            Child = _statusBar,
            Padding = new Thickness(2, 5, 2, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        statusBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        root.Children.Add(statusBorder);

        var bar = new WrapPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_newButton, "Common.New");
        StyleButton(_saveButton, "Common.Save");
        StyleButton(_deleteButton, "Common.Delete");
        StyleButton(_refreshButton, "Common.Refresh");
        StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        _requestNo.PreviewKeyDown += (_, e) =>
        {
            if (e.Key is not (System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return)) return;
            if (_selectedId is not Guid current) return;
            e.Handled = true;
            var typed = _requestNo.Text.Trim();
            var match = _rows.FirstOrDefault(r =>
                string.Equals(r.RequestNo, typed, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                _requestNo.Text = _rows.FirstOrDefault(r => r.Id == current)?.RequestNo ?? typed;
                _statusBar.Text = T("RecordNavigation.NotFound");
                return;
            }
            _grid.SelectedItem = match;
            _grid.ScrollIntoView(match);
        };
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _refreshButton, _closeButton })
            bar.Children.Add(b);
        var barBorder = new Border
        {
            Child = bar,
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        barBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(barBorder, Dock.Bottom);
        root.Children.Add(barBorder);

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 320 });

        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        var listHeader = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
        _header.FontWeight = FontWeights.SemiBold;
        listHeader.Children.Add(_header);
        _openOnly.Margin = new Thickness(16, 0, 0, 0);
        _openOnly.IsChecked = true;
        _openOnly.Checked += async (_, _) => await RefreshAsync();
        _openOnly.Unchecked += async (_, _) => await RefreshAsync();
        listHeader.Children.Add(_openOnly);
        DockPanel.SetDock(listHeader, Dock.Top);
        listPanel.Children.Add(listHeader);
        F2Ui.ConfigureGrid(_grid);
        _grid.Columns.Add(TextCol("Crm.ServiceNo", nameof(CrmServiceRequest.RequestNo), 110));
        _grid.Columns.Add(TextCol("Crm.Col.Party", nameof(CrmServiceRequest.PartyName), 150));
        _grid.Columns.Add(TextCol("Crm.Col.Subject", nameof(CrmServiceRequest.Subject), 200));
        _grid.Columns.Add(TextCol("Crm.ServiceKind", nameof(CrmServiceRequest.Kind), 90));
        _grid.Columns.Add(TextCol("Crm.ServicePriority", nameof(CrmServiceRequest.Priority), 80));
        _grid.Columns.Add(TextCol("Crm.Col.Status", nameof(CrmServiceRequest.Status), 110));
        _grid.Columns.Add(TextCol("Crm.ServiceDue", nameof(CrmServiceRequest.DueDate), 90));
        _grid.Columns.Add(TextCol("Crm.Col.AssignedTo", nameof(CrmServiceRequest.AssignedTo), 100));
        _grid.SelectionChanged += (_, _) => OnSelected();
        listPanel.Children.Add(_grid);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        var form = CreateFormGrid(1);
        AddFormField(_labels, form, 0, 0, "Crm.ServiceNo", _requestNo);
        AddFormField(_labels, form, 1, 0, "Crm.Col.Party", _party);
        AddFormField(_labels, form, 2, 0, "Crm.Col.Subject", _subject);
        AddFormField(_labels, form, 3, 0, "Crm.ServiceDescription", _description);
        AddFormField(_labels, form, 4, 0, "Crm.ServiceKind", _kind);
        AddFormField(_labels, form, 5, 0, "Crm.ServicePriority", _priority);
        AddFormField(_labels, form, 6, 0, "Crm.Col.Status", _status);
        AddFormField(_labels, form, 7, 0, "Crm.ServiceContact", _contactName);
        AddFormField(_labels, form, 8, 0, "Crm.Phone", _contactPhone);
        AddFormField(_labels, form, 9, 0, "Crm.Col.AssignedTo", _assignedTo);
        AddFormField(_labels, form, 10, 0, "Crm.ServiceOpened", _opened);
        AddFormField(_labels, form, 11, 0, "Crm.ServiceDue", _due);
        AddFormField(_labels, form, 12, 0, "Crm.ServiceResolved", _resolved);
        AddFormField(_labels, form, 13, 0, "Crm.ServiceResolution", _resolution);
        AddFormField(_labels, form, 14, 0, "Crm.ServiceWarrantyId", _warrantyId);
        AddFormField(_labels, form, 15, 0, "Crm.ServiceContractId", _contractId);
        _party.DisplayMemberPath = nameof(CrmPartyOption.Name);
        _kind.ItemsSource = CrmServiceKinds.All;
        _kind.SelectedItem = CrmServiceKinds.Support;
        _priority.ItemsSource = CrmServicePriorities.All;
        _priority.SelectedItem = CrmServicePriorities.Normal;
        _status.ItemsSource = CrmServiceStatuses.All;
        _status.SelectedItem = CrmServiceStatuses.Open;
        _opened.SelectedDate = DateTime.Today;
        _due.SelectedDate = DateTime.Today.AddDays(3);
        _description.TextWrapping = TextWrapping.Wrap;
        _description.MinHeight = 44;
        _resolution.TextWrapping = TextWrapping.Wrap;
        _resolution.MinHeight = 44;
        var formScroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(formScroll, 1);
        content.Children.Add(formScroll);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Crm.ServiceTitle");
        _header.Text = T("Crm.ServiceTitle");
        _openOnly.Content = T("Crm.OpenOnly");
        foreach (var (label, key) in _labels) label.Text = T(key);
        foreach (var (column, key) in _headers) column.Header = T(key);
        foreach (var b in new[] { _newButton, _saveButton, _deleteButton, _refreshButton, _closeButton })
            if (b.Tag is string key) b.Content = T(key);
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null) { _statusBar.Text = T("Crm.ServiceUnavailable"); return; }
            var parties = await _service.GetAllPartyOptionsAsync(CurrentCompanyCode);
            _parties.Clear(); _parties.AddRange(parties);
            _party.ItemsSource = null; _party.ItemsSource = _parties;
            var rows = await _service.GetServiceRequestsAsync(CurrentCompanyCode, _openOnly.IsChecked == true);
            _rows.Clear(); _rows.AddRange(rows);
            _grid.ItemsSource = null; _grid.ItemsSource = _rows;
            var today = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var summary = await _service.GetServiceSummaryAsync(CurrentCompanyCode, today);
            _statusBar.Text = Tf("Crm.ServiceStatus", summary.Total, summary.Open,
                summary.Overdue, summary.UrgentOpen, summary.Resolved);
        }
        catch (Exception ex) { Report(ex, "CrmSvcWin.RefreshAsync"); }
    }

    private void OnSelected()
    {
        if (_grid.SelectedItem is not CrmServiceRequest row) return;
        _selectedId = row.Id;
        _requestNo.Text = row.RequestNo;
        _party.SelectedItem = _parties.FirstOrDefault(p => p.Id == row.PartyId);
        _subject.Text = row.Subject;
        _description.Text = row.Description ?? string.Empty;
        _kind.SelectedItem = row.Kind;
        _priority.SelectedItem = row.Priority;
        _status.SelectedItem = row.Status;
        _contactName.Text = row.ContactName ?? string.Empty;
        _contactPhone.Text = row.ContactPhone ?? string.Empty;
        _assignedTo.Text = row.AssignedTo ?? string.Empty;
        _opened.SelectedDate = ParseDate(row.OpenedDate);
        _due.SelectedDate = ParseDate(row.DueDate);
        _resolved.SelectedDate = ParseDate(row.ResolvedDate);
        _resolution.Text = row.ResolutionNotes ?? string.Empty;
        _warrantyId.Text = row.WarrantyId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
        _contractId.Text = row.ContractId ?? string.Empty;
    }

    private void ClearEditor()
    {
        _selectedId = null;
        _grid.SelectedItem = null;
        _requestNo.Text = string.Empty;
        _party.SelectedItem = null;
        _subject.Text = string.Empty;
        _description.Text = string.Empty;
        _kind.SelectedItem = CrmServiceKinds.Support;
        _priority.SelectedItem = CrmServicePriorities.Normal;
        _status.SelectedItem = CrmServiceStatuses.Open;
        _contactName.Text = string.Empty;
        _contactPhone.Text = string.Empty;
        _assignedTo.Text = string.Empty;
        _opened.SelectedDate = DateTime.Today;
        _due.SelectedDate = DateTime.Today.AddDays(3);
        _resolved.SelectedDate = null;
        _resolution.Text = string.Empty;
        _warrantyId.Text = string.Empty;
        _contractId.Text = string.Empty;
    }

    private async Task SaveAsync()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Crm.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Crm.ServiceEdit))
                throw new InvalidOperationException(T("Crm.PermissionDenied"));
            if (_party.SelectedItem is not CrmPartyOption party)
                throw new InvalidOperationException(T("Crm.SelectParty"));
            var request = (_selectedId is Guid id ? _rows.FirstOrDefault(r => r.Id == id) : null)
                ?? new CrmServiceRequest();
            if (_selectedId is null) request.RequestNo = _requestNo.Text.Trim(); // existing no.: search-only
            request.PartyId = party.Id;
            request.Subject = _subject.Text.Trim();
            request.Description = NullIfBlank(_description.Text);
            request.Kind = _kind.SelectedItem as string ?? CrmServiceKinds.Support;
            request.Priority = _priority.SelectedItem as string ?? CrmServicePriorities.Normal;
            request.Status = _status.SelectedItem as string ?? CrmServiceStatuses.Open;
            request.ContactName = NullIfBlank(_contactName.Text);
            request.ContactPhone = NullIfBlank(_contactPhone.Text);
            request.AssignedTo = NullIfBlank(_assignedTo.Text);
            request.OpenedDate = FormatDate(_opened);
            request.DueDate = FormatDate(_due);
            request.ResolvedDate = _resolved.SelectedDate is null ? null : FormatDate(_resolved);
            request.ResolutionNotes = NullIfBlank(_resolution.Text);
            request.WarrantyId = long.TryParse(_warrantyId.Text.Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var warrantyId) ? warrantyId : null;
            request.ContractId = NullIfBlank(_contractId.Text);
            await _service.SaveServiceRequestAsync(CurrentCompanyCode, request, CurrentUserId);
            _selectedId = request.Id;
            _requestNo.Text = request.RequestNo;
            _statusBar.Text = T("Crm.ServiceSaved");
            await RefreshAsync();
            _grid.SelectedItem = _rows.FirstOrDefault(r => r.Id == request.Id);
            if (_grid.SelectedItem is not null) _grid.ScrollIntoView(_grid.SelectedItem);
        }
        catch (Exception ex) { Report(ex, "CrmSvcWin.SaveAsync"); }
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (_service is null || _selectedId is not Guid id)
                throw new InvalidOperationException(T("Crm.SelectService"));
            if (!AppHost.Permissions.Has(PermCat.Crm.ServiceEdit))
                throw new InvalidOperationException(T("Crm.PermissionDenied"));
            await _service.DeleteServiceRequestAsync(CurrentCompanyCode, id, CurrentUserId);
            ClearEditor();
            await RefreshAsync();
        }
        catch (Exception ex) { Report(ex, "CrmSvcWin.DeleteAsync"); }
    }

    private void Report(Exception ex, string where)
    {
        AppHost.Errors.Report(ex is AppError appError ? appError.Code : ErrorCodes.WindowOperationFailed, ex, where);
        MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private DataGridTextColumn TextCol(string key, string path, double width)
    {
        var column = new DataGridTextColumn { Binding = new Binding(path), Width = new DataGridLength(width) };
        _headers.Add((column, key));
        return column;
    }

    private static void StyleButton(Button button, string key)
    {
        button.Tag = key;
        button.MinWidth = VisuId.ButtonMinWidth;
        button.MinHeight = VisuId.ControlHeight;
        button.Margin = new Thickness(8, 0, 0, 0);
        button.Padding = new Thickness(14, 0, 14, 0);
    }

    private static string? NullIfBlank(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string FormatDate(DatePicker picker)
        => picker.SelectedDate is DateTime date
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : string.Empty;

    private static DateTime? ParseDate(string? value)
        => DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null;
}
