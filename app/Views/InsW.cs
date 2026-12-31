using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ShouTech.App.Interaction;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Installments window with independent manual tracking and invoice-linked collection.
/// Independent payments are informational only; invoice-linked collections use posted
/// customer receipt vouchers and the accounting allocation workflow.
/// </summary>
public sealed class InstallmentsWin : BaseWin
{
    protected override string? ScheduleTintName => "Quartz";
    private readonly DefinitionService? _service;
    private readonly List<InstallmentPlan> _plans = new();
    private readonly List<InstallmentScheduleRow> _schedule = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DataGrid _grid = new();
    private readonly DataGrid _scheduleGrid = new();
    private readonly TextBox _filterParty = new();
    private readonly ComboBox _filterStatus = new();
    private readonly TextBox _planSerial = new();
    private readonly TextBox _party = new();
    private readonly TextBox _docRef = new();
    private readonly TextBox _currency = new();
    private readonly TextBox _total = new();
    private readonly TextBox _downPayment = new();
    private readonly TextBox _count = new();
    private readonly DatePicker _startDate = new();
    private readonly TextBox _notes = new();
    private readonly System.Windows.Controls.Primitives.ToggleButton _modeToggle = new();
    private readonly TextBlock _modeLabel = new();
    private readonly TextBox _sourceInvoiceNumber = new();
    private readonly Button _selectInvoiceButton = new();
    private readonly StackPanel _sourceInvoicePanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    private readonly DatePicker _manualPaymentDate = new();
    private readonly TextBox _manualPaymentReference = new();
    private readonly TextBox _manualPaymentNotes = new();
    private readonly Button _manualPaymentHistoryButton = new();
    private readonly TextBox _collectAmount = new();
    private readonly TextBox _refundAmount = new();
    private readonly TextBlock _plansHeader = new();
    private readonly TextBlock _scheduleHeader = new();
    private readonly TextBlock _statusBar = new();
    private readonly Border _dueAlert = new();
    private readonly TextBlock _dueAlertText = new();
    private readonly Button _searchButton = new();
    private readonly Button _newButton = new();
    private readonly Button _createButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _collectButton = new();
    private readonly Button _refundButton = new();
    private readonly Button _cancelRefundButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private string? _selectedPlanId;
    private string? _selectedScheduleId;
    private bool _refreshingDueAlert;
    private bool _hasAccess;
    private bool _canManage;
    private bool _manualPaymentInProgress;
    private bool _sourceInvoiceLocked;
    private string? _sourceDocTable;
    private long? _sourceDocId;
    private string? _sourceDocKind;
    private string? _sourceDocNo;

    public InstallmentsWin()
    {
        _service = AppHost.Definitions;
        Width = 1180;
        Height = 760;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    public void PrepareFromInvoice(ShouTech.App.Reporting.Invoices.InvDoc document)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (document.Status != ShouTech.App.Reporting.Invoices.InvDocStatus.Posted
            || document.DocId <= 0
            || document.Kind is not (ShouTech.App.Reporting.Invoices.InvDocKind.SalesInvoice
                or ShouTech.App.Reporting.Invoices.InvDocKind.PosSale)
            || document.PartyId is not > 0
            || string.IsNullOrWhiteSpace(document.PartyCode))
            throw new InvalidOperationException("A posted customer sales invoice is required to prepare an installment plan.");

        _sourceInvoiceLocked = true;
        _modeToggle.IsChecked = true;
        _sourceDocTable = "SALES";
        _sourceDocId = document.DocId;
        _sourceDocKind = document.KindCode;
        if (document.RemainingAmount <= 0.005m)
            throw new InvalidOperationException(T("Installments.InvoiceNoBalance"));
        _sourceDocNo = document.DocNo;
        _sourceInvoiceNumber.Text = document.DocNo;
        _party.Text = document.PartyCode;
        _docRef.Text = document.DocNo;
        _currency.Text = document.CurrencyCode;
        _total.Text = Math.Max(0m, document.RemainingAmount).ToString("0.####", CultureInfo.CurrentCulture);
        _downPayment.Text = "0";
        _filterParty.Text = document.PartyCode;
        _createButton.IsEnabled = _canManage;
        _newButton.IsEnabled = false;
        SetPlanEditorEnabled(_canManage && _sourceDocId is > 0);
        UpdateModeVisuals();
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Vouchers.InstallmentView) && !AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage))
        {
            MessageBox.Show(this, T("Installments.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        _hasAccess = true;
        _canManage = AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage);
        var openedFromInvoice = _sourceDocId is > 0
            && string.Equals(_sourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase);
        _modeToggle.IsChecked = openedFromInvoice;
        _modeToggle.IsEnabled = _canManage && !openedFromInvoice;
        SetPlanEditorEnabled(_canManage);
        _createButton.IsEnabled = _canManage;
        _newButton.IsEnabled = _canManage && !openedFromInvoice;
        UpdateModeVisuals();
        _deleteButton.IsEnabled = _canManage;
        _collectButton.IsEnabled = false;
        _refundButton.IsEnabled = false;
        _cancelRefundButton.IsEnabled = false;
        await RefreshAsync();
        if (_sourceDocId is long sourceId)
        {
            var existing = _plans.FirstOrDefault(item =>
                (string.Equals(item.SourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
                    && item.SourceDocId == sourceId)
                || (item.SourceDocId is null
                    && string.Equals(item.PartyCode, _party.Text, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(item.DocRef, _docRef.Text, StringComparison.OrdinalIgnoreCase)));
            if (existing is not null)
                _grid.SelectedItem = existing;
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var serialBar = CreateRecordNumberBar(
            _planSerial,
            offset => _ = NavigatePlansAsync(offset),
            FetchTypedPlanNumberAsync,
            CurrentPlanSerialNumber);
        DockPanel.SetDock(serialBar, Dock.Top);
        root.Children.Add(serialBar);

        var statusBorder = new Border
        {
            Child = _statusBar,
            Padding = new Thickness(2, 5, 2, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        statusBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        root.Children.Add(statusBorder);

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_newButton, "Common.New");
        StyleButton(_createButton, "Installments.CreatePlan");
        StyleButton(_deleteButton, "Common.Delete");
        StyleButton(_collectButton, "Installments.Collect");
        StyleButton(_manualPaymentHistoryButton, "Installments.ViewHistory");
        StyleButton(_refundButton, "Installments.Refund");
        StyleButton(_cancelRefundButton, "Installments.CancelRefund");
        StyleButton(_refreshButton, "Common.Refresh");
        StyleButton(_closeButton, "Common.Close");
        _newButton.Click += (_, _) => ClearEditor();
        _createButton.Click += async (_, _) => await CreateAsync();
        _modeToggle.Checked += (_, _) => UpdateModeVisuals();
        _modeToggle.Unchecked += (_, _) => UpdateModeVisuals();
        _selectInvoiceButton.Click += async (_, _) => await SelectInvoiceByNumberAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _manualPaymentHistoryButton.Click += async (_, _) => await ShowManualPaymentHistoryAsync();
        _collectButton.Click += async (_, _) => await CollectSelectedAsync();
        _refundButton.Click += async (_, _) => await OpenRefundAsync();
        _cancelRefundButton.Click += async (_, _) => await OpenRefundCancellationAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _newButton, _createButton, _deleteButton, _collectButton, _refundButton, _cancelRefundButton, _refreshButton, _closeButton })
            bar.Children.Add(b);
        var barBorder = new Border
        {
            Child = bar,
            Padding = new Thickness(4),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        barBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(barBorder, Dock.Bottom);
        root.Children.Add(barBorder);

        // Search bar (search mode for the SearchInstallment ribbon entry):
        // a 2-pair form grid + the search button docked beside its row.
        var searchForm = CreateFormGrid(2);
        AddFormField(_labels, searchForm, 0, 0, "Installments.PartyCode", _filterParty);
        AddFormField(_labels, searchForm, 0, 1, "Installments.Status", _filterStatus);
        _filterStatus.ItemsSource = new[] { string.Empty }.Concat(InstallmentStatuses.All).ToList();
        _filterStatus.SelectedIndex = 0;
        StyleButton(_searchButton, "Installments.Search");
        _searchButton.Margin = new Thickness(8, 0, 0, 0);
        _searchButton.VerticalAlignment = VerticalAlignment.Top;
        _searchButton.Click += async (_, _) => await RefreshAsync();
        var searchBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_searchButton, Dock.Right);
        searchBar.Children.Add(_searchButton);
        searchBar.Children.Add(searchForm);
        DockPanel.SetDock(searchBar, Dock.Top);
        root.Children.Add(searchBar);

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });

        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        _plansHeader.FontWeight = FontWeights.SemiBold;
        _plansHeader.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(_plansHeader, Dock.Top);
        listPanel.Children.Add(_plansHeader);
        ConfigureGrid(_grid);
        _grid.Columns.Add(TextCol("Installments.PartyCode", nameof(InstallmentPlan.PartyCode), 110));
        _grid.Columns.Add(TextCol("Installments.DocRef", nameof(InstallmentPlan.DocRef), 110));
        var modeColumn = new DataGridTextColumn
        {
            Header = T("Installments.Mode"),
            Binding = new Binding(nameof(InstallmentPlan.Mode)) { Converter = new InstallmentModeConverter(T) },
            Width = new DataGridLength(110)
        };
        _headers.Add((modeColumn, "Installments.Mode"));
        _grid.Columns.Add(modeColumn);
        _grid.Columns.Add(TextCol("Installments.Currency", nameof(InstallmentPlan.CurrencyCode), 70, center: true));
        _grid.Columns.Add(TextCol("Installments.Total", nameof(InstallmentPlan.TotalAmount), 110, numeric: true));
        _grid.Columns.Add(TextCol("Installments.DownPayment", nameof(InstallmentPlan.DownPayment), 110, numeric: true));
        _grid.Columns.Add(TextCol("Installments.Count", nameof(InstallmentPlan.InstallmentCount), 70, center: true));
        _grid.Columns.Add(TextCol("Installments.StartDate", nameof(InstallmentPlan.StartDate), 95, center: true));
        _grid.Columns.Add(TextCol("Installments.Status", nameof(InstallmentPlan.Status), 90));
        _grid.Columns.Add(TextCol("Installments.Remaining", nameof(InstallmentPlan.Remaining), 110, numeric: true));
        GridEngine.ApplyFillColumns(_grid, _grid.Columns[1]);
        _grid.SelectionChanged += async (_, _) => await OnPlanSelectedAsync();
        listPanel.Children.Add(_grid);
        Grid.SetRow(listPanel, 0);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        // Editor = a one-pair form grid: side labels, aligned edges
        // down the whole editor (Phenix rule).
        var editor = CreateFormGrid(1);
        var modePanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _modeToggle.Margin = new Thickness(0, 0, 8, 0);
        _modeToggle.Content = null;
        _modeToggle.ToolTip = T("Installments.ModeHelp");
        _modeToggle.SetResourceReference(FrameworkElement.StyleProperty, "InstallmentModeSwitchStyle");
        _modeLabel.VerticalAlignment = VerticalAlignment.Center;
        _modeLabel.TextWrapping = TextWrapping.Wrap;
        modePanel.Children.Add(_modeToggle);
        modePanel.Children.Add(_modeLabel);
        AddFormField(_labels, editor, 0, 0, "Installments.Mode", modePanel);
        AddFormField(_labels, editor, 1, 0, "Installments.CustomerOrName", _party);
        _sourceInvoiceNumber.MinWidth = 120;
        _sourceInvoiceNumber.Height = 28;
        StyleButton(_selectInvoiceButton, "Installments.SelectInvoice");
        _selectInvoiceButton.Margin = new Thickness(8, 0, 0, 0);
        _sourceInvoicePanel.Children.Add(_sourceInvoiceNumber);
        _sourceInvoicePanel.Children.Add(_selectInvoiceButton);
        AddFormField(_labels, editor, 2, 0, "Installments.InvoiceNumber", _sourceInvoicePanel);
        AddFormField(_labels, editor, 3, 0, "Installments.DocRef", _docRef);
        AddFormField(_labels, editor, 4, 0, "Installments.Currency", _currency);
        AddFormField(_labels, editor, 5, 0, "Installments.Total", _total);
        AddFormField(_labels, editor, 6, 0, "Installments.DownPayment", _downPayment);
        _downPayment.IsReadOnly = true;
        _downPayment.Text = "0";
        _downPayment.ToolTip = "Manual down-payment reductions are disabled until a posted receipt or existing settlement can be verified against the source debt.";
        AddFormField(_labels, editor, 7, 0, "Installments.Count", _count);
        AddFormField(_labels, editor, 8, 0, "Installments.StartDate", _startDate);
        AddFormField(_labels, editor, 9, 0, "Installments.Notes", _notes);
        _currency.MaxLength = 3;
        _currency.ToolTip = T("Installments.CurrencyHelp");
        _startDate.SelectedDate = DateTime.Today;
        var editorScroll = new ScrollViewer { Content = editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(editorScroll, 0);
        Grid.SetColumn(editorScroll, 1);
        content.Children.Add(editorScroll);

        _scheduleHeader.FontWeight = FontWeights.SemiBold;
        _scheduleHeader.Margin = new Thickness(0, 10, 0, 6);
        Grid.SetRow(_scheduleHeader, 1);
        Grid.SetColumnSpan(_scheduleHeader, 2);
        content.Children.Add(_scheduleHeader);

        _dueAlertText.FontSize = 11;
        _dueAlertText.TextWrapping = TextWrapping.Wrap;
        _dueAlertText.Margin = new Thickness(2);
        _dueAlertText.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _dueAlert.Child = _dueAlertText;
        _dueAlert.Padding = new Thickness(8, 5, 8, 5);
        _dueAlert.Margin = new Thickness(0, 0, 0, 6);
        _dueAlert.BorderThickness = new Thickness(1);
        _dueAlert.CornerRadius = new CornerRadius(3);
        _dueAlert.Visibility = Visibility.Collapsed;
        _dueAlert.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        _dueAlert.SetResourceReference(Border.BorderBrushProperty, "WarningBrush");
        Grid.SetRow(_dueAlert, 2);
        Grid.SetColumnSpan(_dueAlert, 2);
        content.Children.Add(_dueAlert);

        var schedulePanel = new Grid();
        schedulePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        schedulePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        ConfigureGrid(_scheduleGrid);
        var paidFactory = new FrameworkElementFactory(typeof(CheckBox));
        paidFactory.SetBinding(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty,
            new Binding(nameof(InstallmentScheduleRow.PaidCheckState)) { Mode = BindingMode.OneWay });
        paidFactory.SetValue(CheckBox.IsThreeStateProperty, true);
        paidFactory.SetValue(FrameworkElement.ToolTipProperty, T("Installments.PaidCheckboxHelp"));
        paidFactory.SetBinding(UIElement.IsEnabledProperty,
            new Binding(nameof(InstallmentScheduleRow.CanCollect)) { Mode = BindingMode.OneWay });
        paidFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        paidFactory.AddHandler(System.Windows.Controls.Primitives.ButtonBase.ClickEvent,
            new RoutedEventHandler(OnSchedulePaidClicked));
        var paidColumn = new DataGridTemplateColumn
        {
            Header = T("Installments.Paid"),
            CellTemplate = new DataTemplate { VisualTree = paidFactory },
            Width = new DataGridLength(58),
            IsReadOnly = true
        };
        _headers.Add((paidColumn, "Installments.Paid"));
        _scheduleGrid.Columns.Add(paidColumn);
        _scheduleGrid.Columns.Add(TextCol("Installments.Seq", nameof(InstallmentScheduleRow.Seq), 60, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.DueDate", nameof(InstallmentScheduleRow.DueDate), 100, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.Amount", nameof(InstallmentScheduleRow.Amount), 110, numeric: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.PaidAmount", nameof(InstallmentScheduleRow.PaidAmount), 110, numeric: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.PaidDate", nameof(InstallmentScheduleRow.PaidDate), 100, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.Status", nameof(InstallmentScheduleRow.Status), 90));
        _scheduleGrid.Columns.Add(TextCol("Installments.Remaining", nameof(InstallmentScheduleRow.Remaining), 110, numeric: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.ReceiptNo", nameof(InstallmentScheduleRow.ReceiptNo), 125, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.ManualPaymentReference", nameof(InstallmentScheduleRow.ManualPaymentReference), 125, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.RefundableReceiptNo", nameof(InstallmentScheduleRow.RefundableReceiptNo), 145, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.RefundVoucherNo", nameof(InstallmentScheduleRow.RefundVoucherNo), 145, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.RefundVoucherAmount", nameof(InstallmentScheduleRow.RefundVoucherAmount), 110, center: true));
        GridEngine.ApplyFillColumns(_scheduleGrid, _scheduleGrid.Columns[8], _scheduleGrid.Columns[9], _scheduleGrid.Columns[10]);
        ApplyPaidScheduleHighlight();
        _scheduleGrid.SelectionChanged += (_, _) => OnScheduleSelected();
        _scheduleGrid.MouseDoubleClick += async (_, _) =>
        {
            if (_scheduleGrid.SelectedItem is InstallmentScheduleRow selected && selected.Remaining > 0.005m)
                await CollectSelectedAsync();
        };
        var scheduleHost = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        scheduleHost.Children.Add(_scheduleGrid);
        Grid.SetColumn(scheduleHost, 0);
        schedulePanel.Children.Add(scheduleHost);
        var collectEditor = CreateFormGrid(1);
        AddFormField(_labels, collectEditor, 0, 0, "Installments.CollectAmount", _collectAmount);
        AddFormField(_labels, collectEditor, 1, 0, "Installments.PaymentDate", _manualPaymentDate);
        AddFormField(_labels, collectEditor, 2, 0, "Installments.PaymentReference", _manualPaymentReference);
        AddFormField(_labels, collectEditor, 3, 0, "Installments.PaymentNotes", _manualPaymentNotes);
        AddFormField(_labels, collectEditor, 4, 0, "Installments.RefundAmount", _refundAmount);
        AddFormField(_labels, collectEditor, 5, 0, "Installments.PaymentHistory", _manualPaymentHistoryButton);
        _manualPaymentDate.SelectedDate = DateTime.Today;
        _manualPaymentReference.MaxLength = 160;
        _manualPaymentNotes.MaxLength = 2000;
        _manualPaymentDate.IsEnabled = false;
        _manualPaymentReference.IsEnabled = false;
        _manualPaymentNotes.IsEnabled = false;
        Grid.SetColumn(collectEditor, 1);
        schedulePanel.Children.Add(collectEditor);
        Grid.SetRow(schedulePanel, 3);
        Grid.SetColumnSpan(schedulePanel, 2);
        content.Children.Add(schedulePanel);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Installments.Title");
        _plansHeader.Text = T("Installments.Title");
        _scheduleHeader.Text = T("Installments.Schedule");
        foreach (var (label, key) in _labels)
            label.Text = T(key);
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[] { _searchButton, _newButton, _createButton, _deleteButton, _collectButton, _manualPaymentHistoryButton, _refundButton, _cancelRefundButton, _refreshButton, _closeButton, _selectInvoiceButton })
            if (b.Tag is string key)
                b.Content = T(key);
        UpdateModeVisuals();
        _grid.Items.Refresh();
        _scheduleGrid.Items.Refresh();
        if (_scheduleGrid.SelectedItem is InstallmentScheduleRow)
            OnScheduleSelected();
        UpdateStatusBar();
        if (_hasAccess)
            _ = RefreshDueAlertAsync();
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null)
            {
                _statusBar.Text = T("Installments.ServiceUnavailable");
                return;
            }
            var status = _filterStatus.SelectedItem as string;
            var rows = await _service.ListInstallmentsAsync(
                CurrentCompanyCode,
                string.IsNullOrWhiteSpace(_filterParty.Text) ? null : _filterParty.Text.Trim(),
                string.IsNullOrWhiteSpace(status) ? null : status);
            _plans.Clear();
            _plans.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _plans;
            UpdatePlanSerial();
            UpdateStatusBar();
            await RefreshDueAlertAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private string CurrentPlanSerialNumber()
    {
        if (!string.IsNullOrWhiteSpace(_selectedPlanId))
        {
            var index = _plans.FindIndex(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
            if (index >= 0) return (index + 1).ToString(CultureInfo.InvariantCulture);
        }
        return (_plans.Count + 1).ToString(CultureInfo.InvariantCulture);
    }

    private void UpdatePlanSerial() => _planSerial.Text = CurrentPlanSerialNumber();

    private Task<bool> FetchTypedPlanNumberAsync(string typed)
    {
        var value = typed.Trim();
        InstallmentPlan? plan = null;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var serial))
        {
            if (serial > 0 && serial <= _plans.Count)
                plan = _plans[serial - 1];
        }
        else
        {
            plan = _plans.FirstOrDefault(item =>
                string.Equals(item.DocRef, value, StringComparison.OrdinalIgnoreCase)
                || string.Equals(item.PartyCode, value, StringComparison.OrdinalIgnoreCase));
        }
        if (plan is null) return Task.FromResult(false);
        SelectPlan(plan);
        return Task.FromResult(string.Equals(_selectedPlanId, plan.Id, StringComparison.Ordinal));
    }

    private Task NavigatePlansAsync(int offset)
    {
        if (_plans.Count == 0) return Task.CompletedTask;
        var currentIndex = !string.IsNullOrWhiteSpace(_selectedPlanId)
            ? _plans.FindIndex(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal))
            : _plans.Count;
        var target = ResolveSerialNavigationTarget(currentIndex, _plans.Count, offset);
        if (target >= 0 && target < _plans.Count)
            SelectPlan(_plans[target]);
        else
            UpdatePlanSerial();
        return Task.CompletedTask;
    }

    private void SelectPlan(InstallmentPlan plan)
    {
        var alreadySelected = string.Equals(_selectedPlanId, plan.Id, StringComparison.Ordinal);
        _grid.SelectedItem = plan;
        _grid.ScrollIntoView(plan);
        if (alreadySelected)
            _ = OnPlanSelectedAsync();
    }

    private async Task OnPlanSelectedAsync()
    {
        if (_grid.SelectedItem is not InstallmentPlan plan)
            return;
        _selectedPlanId = plan.Id;
        _sourceDocTable = plan.SourceDocTable;
        _sourceDocId = plan.SourceDocId;
        _sourceDocKind = plan.SourceDocKind;
        _sourceDocNo = plan.SourceDocNo;
        _sourceInvoiceNumber.Text = plan.SourceDocNo ?? string.Empty;
        _sourceInvoiceLocked = plan.SourceDocId is > 0;
        _modeToggle.IsChecked = string.Equals(plan.Mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase);
        _modeToggle.IsEnabled = false;
        UpdateModeVisuals();
        if (string.Equals(plan.Mode, InstallmentModes.LegacyUnlinked, StringComparison.OrdinalIgnoreCase))
            _modeLabel.Text = T("Installments.ModeLegacy");
        _createButton.IsEnabled = false;
        var hasSource = string.Equals(plan.SourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
            && plan.SourceDocId is > 0;
        _collectButton.IsEnabled = _canManage
            && string.Equals(plan.Status, InstallmentStatuses.Active, StringComparison.OrdinalIgnoreCase)
            && (string.Equals(plan.Mode, InstallmentModes.Independent, StringComparison.OrdinalIgnoreCase)
                || (AppHost.Permissions.Has(PermCat.Vouchers.Create)
                    && string.Equals(plan.Mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase)
                    && hasSource));
        _refundButton.IsEnabled = _canManage && AppHost.Permissions.Has(PermCat.Vouchers.Create)
            && hasSource && string.Equals(plan.Mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase);
        _cancelRefundButton.IsEnabled = false;
        SetPlanEditorEnabled(false);
        UpdatePlanSerial();
        _party.Text = plan.PartyCode;
        _docRef.Text = plan.DocRef ?? string.Empty;
        _currency.Text = plan.CurrencyCode;
        _total.Text = plan.TotalAmount.ToString("0.##", CultureInfo.CurrentCulture);
        _downPayment.Text = plan.DownPayment.ToString("0.##", CultureInfo.CurrentCulture);
        _count.Text = plan.InstallmentCount.ToString(CultureInfo.InvariantCulture);
        _startDate.SelectedDate = plan.StartDate.ToDateTime(TimeOnly.MinValue);
        _notes.Text = plan.Notes ?? string.Empty;
        await LoadScheduleAsync();
    }

    private async Task LoadScheduleAsync()
    {
        _schedule.Clear();
        _scheduleGrid.ItemsSource = null;
        _selectedScheduleId = null;
        _collectButton.IsEnabled = false;
        if (_service is null || _selectedPlanId is null)
            return;
        try
        {
            var rows = await _service.ListScheduleAsync(CurrentCompanyCode, _selectedPlanId);
            _schedule.AddRange(rows);
            _scheduleGrid.ItemsSource = _schedule;
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
        UpdateStatusBar();
        await RefreshDueAlertAsync();
    }

    private async Task RefreshDueAlertAsync()
    {
        if (_service is null || !_hasAccess || _refreshingDueAlert)
            return;

        _refreshingDueAlert = true;
        try
        {
            var today = DateOnly.FromDateTime(DateTime.Today);
            var tomorrow = today.AddDays(1);
            var overdueRows = await _service.ListUpcomingInstallmentsAsync(
                CurrentCompanyCode, DateOnly.MinValue, today.AddDays(-1));
            var dueTodayRows = await _service.ListUpcomingInstallmentsAsync(CurrentCompanyCode, today, today);
            var dueTomorrowRows = await _service.ListUpcomingInstallmentsAsync(CurrentCompanyCode, tomorrow, tomorrow);
            var dueToday = dueTodayRows.Count;
            var dueTomorrow = dueTomorrowRows.Count;
            var overdue = overdueRows.Count;

            if (dueToday + dueTomorrow + overdue == 0)
            {
                _dueAlert.Visibility = Visibility.Collapsed;
                _dueAlertText.Text = string.Empty;
                _dueAlert.ToolTip = null;
                return;
            }

            _dueAlertText.Text =
                T("Installments.Overdue") + ": " + overdue.ToString(CultureInfo.CurrentCulture)
                + "    " + T("Installments.DueToday") + ": " + dueToday.ToString(CultureInfo.CurrentCulture)
                + "    " + T("Installments.DueTomorrow") + ": " + dueTomorrow.ToString(CultureInfo.CurrentCulture);

            var rows = overdueRows.Take(3).Concat(dueTodayRows.Take(3)).Concat(dueTomorrowRows.Take(2));
            var details = rows.Select(row =>
                T("Installments.PartyCode") + ": " + row.PartyCode
                + " | " + T("Installments.DocRef") + ": " + (row.DocRef ?? "-")
                + " | " + T("Installments.DueDate") + ": " + row.DueDate.ToString("d", CultureInfo.CurrentCulture)
                + " | " + T("Installments.Remaining") + ": " + F2Ui.Fmt(row.Remaining));
            _dueAlert.ToolTip = string.Join(Environment.NewLine, details);
            _dueAlert.Visibility = Visibility.Visible;
        }
        catch (Exception ex)
        {
            _dueAlert.Visibility = Visibility.Collapsed;
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
        finally
        {
            _refreshingDueAlert = false;
        }
    }

    private void OnScheduleSelected()
    {
        if (_scheduleGrid.SelectedItem is not InstallmentScheduleRow row)
            return;
        _selectedScheduleId = row.Id;
        var selectedPlan = _plans.FirstOrDefault(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
        var independent = selectedPlan is not null
            && string.Equals(selectedPlan.Mode, InstallmentModes.Independent, StringComparison.OrdinalIgnoreCase);
        var linked = selectedPlan is not null
            && string.Equals(selectedPlan.Mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase);
        _collectButton.IsEnabled = _canManage && row.Remaining > 0.005m
            && (independent || (linked && AppHost.Permissions.Has(PermCat.Vouchers.Create)));
        _collectAmount.Text = row.Remaining.ToString("0.####", CultureInfo.CurrentCulture);
        _refundAmount.Text = row.RefundableReceiptAmount.ToString("0.####", CultureInfo.CurrentCulture);
        if (!_manualPaymentDate.SelectedDate.HasValue)
            _manualPaymentDate.SelectedDate = DateTime.Today;
        _manualPaymentDate.IsEnabled = _canManage && independent && row.Remaining > 0.005m;
        _manualPaymentReference.IsEnabled = _canManage && independent && row.Remaining > 0.005m;
        _manualPaymentNotes.IsEnabled = _canManage && independent && row.Remaining > 0.005m;
        _manualPaymentHistoryButton.IsEnabled = _hasAccess && independent;
        _refundAmount.IsEnabled = _canManage && linked && AppHost.Permissions.Has(PermCat.Vouchers.Create);
        _cancelRefundButton.IsEnabled = _canManage
            && AppHost.Permissions.Has(PermCat.Vouchers.Create)
            && _sourceDocId is > 0
            && !string.IsNullOrWhiteSpace(row.RefundVoucherNo)
            && row.RefundVoucherAmount > 0.005m;
    }

    private void OnSchedulePaidClicked(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox checkBox || checkBox.DataContext is not InstallmentScheduleRow row)
            return;
        e.Handled = true;
        BindingOperations.GetBindingExpression(
            checkBox,
            System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty)?.UpdateTarget();
        if (row.Remaining <= 0.005m)
            return;
        _scheduleGrid.SelectedItem = row;
        _selectedScheduleId = row.Id;
        _collectAmount.Text = row.Remaining.ToString("0.##", CultureInfo.CurrentCulture);
        _ = CollectSelectedAsync();
    }

    private async Task SelectInvoiceByNumberAsync()
    {
        try
        {
            if (!_canManage || _selectedPlanId is not null || _sourceInvoiceLocked)
                return;
            if (_modeToggle.IsChecked != true)
                throw new InvalidOperationException(T("Installments.ModeHelp"));
            var number = _sourceInvoiceNumber.Text.Trim();
            if (number.Length == 0)
                throw new InvalidOperationException(T("Installments.InvoiceNumberRequired"));

            var document = await Task.Run(() =>
                InvRepo.LoadByNumber(number, InvDocKind.SalesInvoice)
                ?? InvRepo.LoadByNumber(number, InvDocKind.PosSale));
            if (document is null)
                throw new InvalidOperationException(T("Installments.InvoiceNotFound"));

            PrepareFromInvoice(document);
            var existing = _plans.FirstOrDefault(item =>
                (string.Equals(item.SourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
                    && item.SourceDocId == document.DocId)
                || (string.Equals(item.Mode, InstallmentModes.LegacyUnlinked, StringComparison.OrdinalIgnoreCase)
                    && item.SourceDocId is null
                    && string.Equals(item.PartyCode, document.PartyCode, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(item.DocRef, document.DocNo, StringComparison.OrdinalIgnoreCase)));
            if (existing is not null)
            {
                _grid.SelectedItem = existing;
                MessageBox.Show(this, T("Installments.InvoicePlanExists"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            UpdateModeVisuals();
            _createButton.IsEnabled = _canManage;
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private async Task CreateAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Installments.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage))
                throw new InvalidOperationException(T("Installments.PermissionDenied"));
            var mode = _modeToggle.IsChecked == true
                ? InstallmentModes.InvoiceLinked
                : InstallmentModes.Independent;
            if (string.Equals(mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase)
                && (_sourceDocId is not long sourceDocId || sourceDocId <= 0
                    || !string.Equals(_sourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(T("Installments.InvoiceRequired"));
            var plan = new InstallmentPlan
            {
                PartyCode = _party.Text.Trim(),
                DocRef = NullIfBlank(_docRef.Text),
                CurrencyCode = _currency.Text.Trim().ToUpperInvariant(),
                Mode = mode,
                TotalAmount = ParseDecimal(_total.Text, "Installments.Total"),
                DownPayment = ParseDecimal(_downPayment.Text, "Installments.DownPayment"),
                InstallmentCount = ParseInt(_count.Text),
                StartDate = _startDate.SelectedDate.HasValue
                    ? DateOnly.FromDateTime(_startDate.SelectedDate.Value)
                    : DateOnly.FromDateTime(DateTime.Today),
                Notes = NullIfBlank(_notes.Text),
                Status = InstallmentStatuses.Active,
                SourceDocTable = mode == InstallmentModes.InvoiceLinked ? _sourceDocTable : null,
                SourceDocId = mode == InstallmentModes.InvoiceLinked ? _sourceDocId : null,
                SourceDocKind = mode == InstallmentModes.InvoiceLinked ? _sourceDocKind : null,
                SourceDocNo = mode == InstallmentModes.InvoiceLinked ? _sourceDocNo : null
            };
            var id = await _service.CreateInstallmentAsync(CurrentCompanyCode, plan, CurrentUserId);
            _selectedPlanId = id;
            MessageBox.Show(this, T("Installments.Created"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
            var createdPlan = _plans.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.Ordinal));
            if (createdPlan is not null)
                _grid.SelectedItem = createdPlan;
            else
                await LoadScheduleAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (_service is null || _selectedPlanId is null)
                return;
            if (!AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage))
                throw new InvalidOperationException(T("Installments.PermissionDenied"));
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title))
                return;
            await _service.DeleteInstallmentAsync(CurrentCompanyCode, _selectedPlanId, CurrentUserId);
            _selectedPlanId = null;
            ClearEditor();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void UpdateModeVisuals()
    {
        var linked = _modeToggle.IsChecked == true;
        var selected = _plans.FirstOrDefault(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
        var legacy = selected is not null
            && string.Equals(selected.Mode, InstallmentModes.LegacyUnlinked, StringComparison.OrdinalIgnoreCase);
        _modeLabel.Text = legacy
            ? T("Installments.ModeLegacy")
            : linked ? T("Installments.ModeInvoiceLinked") : T("Installments.ModeIndependent");
        _modeLabel.ToolTip = T("Installments.ModeHelp");
        System.Windows.Automation.AutomationProperties.SetName(_modeToggle, T("Installments.Mode"));
        System.Windows.Automation.AutomationProperties.SetHelpText(_modeToggle, T("Installments.ModeHelp"));
        var independentPlan = selected is not null
            && string.Equals(selected.Mode, InstallmentModes.Independent, StringComparison.OrdinalIgnoreCase);
        var linkedPlan = selected is not null
            && string.Equals(selected.Mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase);
        SetFieldVisibility("Installments.InvoiceNumber", _sourceInvoicePanel, linked);
        SetFieldVisibility("Installments.DocRef", _docRef, !linked);
        _sourceInvoiceNumber.IsReadOnly = _sourceInvoiceLocked || _selectedPlanId is not null;
        _sourceInvoiceNumber.IsEnabled = linked && _canManage && _selectedPlanId is null && !_sourceInvoiceLocked;
        _selectInvoiceButton.IsEnabled = linked && _canManage && _selectedPlanId is null && !_sourceInvoiceLocked;
        SetFieldVisibility("Installments.PaymentDate", _manualPaymentDate, independentPlan);
        SetFieldVisibility("Installments.PaymentReference", _manualPaymentReference, independentPlan);
        SetFieldVisibility("Installments.PaymentNotes", _manualPaymentNotes, independentPlan);
        SetFieldVisibility("Installments.PaymentHistory", _manualPaymentHistoryButton, independentPlan);
        SetFieldVisibility("Installments.RefundAmount", _refundAmount, linkedPlan);
        _manualPaymentDate.IsEnabled = false;
        _manualPaymentReference.IsEnabled = false;
        _manualPaymentNotes.IsEnabled = false;
        _manualPaymentHistoryButton.IsEnabled = false;
        _refundAmount.IsEnabled = false;
        if (_collectButton.Tag is string collectKey)
            _collectButton.Content = linked ? T(collectKey) : T("Installments.RecordManualPayment");
        SetPlanEditorEnabled(_canManage && _selectedPlanId is null);
        if (_selectedPlanId is null)
            _createButton.IsEnabled = _canManage && (!linked || _sourceDocId is > 0);
    }

    private async Task CollectSelectedAsync()
    {
        try
        {
            var plan = _plans.FirstOrDefault(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
            if (plan is null || _scheduleGrid.SelectedItem is not InstallmentScheduleRow)
                return;
            if (string.Equals(plan.Mode, InstallmentModes.Independent, StringComparison.OrdinalIgnoreCase))
            {
                await RecordManualPaymentAsync();
                return;
            }
            if (!string.Equals(plan.Mode, InstallmentModes.InvoiceLinked, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(plan.SourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
                || plan.SourceDocId is not > 0)
                throw new InvalidOperationException(T("Installments.LegacyReadOnly"));
            await OpenReceiptAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private void SetFieldVisibility(string key, UIElement field, bool visible)
    {
        var visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        field.Visibility = visibility;
        foreach (var item in _labels.Where(item => string.Equals(item.Key, key, StringComparison.Ordinal)))
            item.Label.Visibility = visibility;
    }

    private async Task RecordManualPaymentAsync()
    {
        if (_manualPaymentInProgress)
            return;
        _manualPaymentInProgress = true;
        _collectButton.IsEnabled = false;
        try
        {
            if (_service is null || _selectedScheduleId is null)
                return;
            if (!AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage))
                throw new InvalidOperationException(T("Installments.PermissionDenied"));
            var amount = ParseDecimal(_collectAmount.Text, "Installments.CollectAmount");
            var paidDate = _manualPaymentDate.SelectedDate.HasValue
                ? DateOnly.FromDateTime(_manualPaymentDate.SelectedDate.Value)
                : DateOnly.FromDateTime(DateTime.Today);
            await _service.RecordManualInstallmentPaymentAsync(
                CurrentCompanyCode, _selectedScheduleId, amount, paidDate,
                NullIfBlank(_manualPaymentReference.Text), NullIfBlank(_manualPaymentNotes.Text), CurrentUserId);
            await RefreshAsync();
            var refreshedPlan = _plans.FirstOrDefault(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
            if (refreshedPlan is not null)
                _grid.SelectedItem = refreshedPlan;
            _manualPaymentReference.Clear();
            _manualPaymentNotes.Clear();
            _manualPaymentDate.SelectedDate = DateTime.Today;
            _collectAmount.Clear();
            MessageBox.Show(this, T("Installments.ManualPaymentSaved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
        finally
        {
            _manualPaymentInProgress = false;
            if (_scheduleGrid.SelectedItem is InstallmentScheduleRow)
                OnScheduleSelected();
        }
    }

    private async Task ShowManualPaymentHistoryAsync()
    {
        try
        {
            if (_service is null || _selectedPlanId is null
                || _scheduleGrid.SelectedItem is not InstallmentScheduleRow selectedRow)
                return;
            var plan = _plans.FirstOrDefault(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
            if (plan is null || !string.Equals(plan.Mode, InstallmentModes.Independent, StringComparison.OrdinalIgnoreCase))
                return;

            var allPayments = await _service.ListManualInstallmentPaymentsAsync(CurrentCompanyCode, _selectedPlanId);
            var payments = allPayments
                .Where(payment => string.Equals(payment.ScheduleId, selectedRow.Id, StringComparison.Ordinal))
                .ToArray();
            if (payments.Length == 0)
            {
                MessageBox.Show(this, T("Installments.NoManualPayments"), Title,
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            var dialog = new ManualPaymentHistoryWin(this, payments, plan.CurrencyCode);
            dialog.ShowDialog();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task OpenReceiptAsync()
    {
        try
        {
            if (_selectedScheduleId is null || _scheduleGrid.SelectedItem is not InstallmentScheduleRow row)
                return;
            if (!AppHost.Permissions.Has(PermCat.Vouchers.Create))
                throw new InvalidOperationException(T("CashVoucher.PermissionDenied"));
            var plan = _plans.FirstOrDefault(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
            if (plan is null)
                throw new InvalidOperationException("Select an installment plan before opening its receipt voucher.");
            if (!string.Equals(plan.SourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
                || plan.SourceDocId is not > 0)
                throw new InvalidOperationException("This legacy installment plan is not linked to a verified invoice and cannot receive new collections.");
            var amount = string.IsNullOrWhiteSpace(_collectAmount.Text)
                ? row.Remaining
                : ParseDecimal(_collectAmount.Text, "Installments.CollectAmount");
            if (amount <= 0m || amount > row.Remaining)
                throw new InvalidOperationException("The receipt amount must be positive and cannot exceed the installment remaining amount.");

            var receipt = AppHost.ResolveCompanyService<CshWin>(CshKind.Receipt);
            receipt.Owner = this;
            receipt.Closed += async (_, _) => await LoadScheduleAsync();
            await receipt.PrepareInstallmentReceiptAsync(
                plan.PartyCode,
                amount,
                row.Seq,
                string.IsNullOrWhiteSpace(plan.DocRef) ? $"INSTALLMENT-{row.Seq}" : $"{plan.DocRef}-INST-{row.Seq}",
                plan.CurrencyCode,
                row.Id);
            receipt.Show();
            receipt.Activate();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task OpenRefundAsync()
    {
        try
        {
            if (_selectedScheduleId is null || _scheduleGrid.SelectedItem is not InstallmentScheduleRow row)
                return;
            if (!AppHost.Permissions.Has(PermCat.Vouchers.Create))
                throw new InvalidOperationException(T("CashVoucher.PermissionDenied"));
            var plan = _plans.FirstOrDefault(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
            if (plan is null)
                throw new InvalidOperationException("Select an installment plan before preparing a refund.");
            if (!string.Equals(plan.SourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
                || plan.SourceDocId is not > 0)
                throw new InvalidOperationException("This legacy installment plan is not linked to a verified invoice and cannot issue new refunds.");
            if (row.RefundableReceiptAmount <= 0.005m || string.IsNullOrWhiteSpace(row.RefundableReceiptNo))
                throw new InvalidOperationException("The selected installment has no refundable posted receipt.");
            var amount = string.IsNullOrWhiteSpace(_refundAmount.Text)
                ? Math.Min(row.PaidAmount, row.RefundableReceiptAmount)
                : ParseDecimal(_refundAmount.Text, "Installments.RefundAmount");
            if (amount <= 0m || amount > row.PaidAmount + 0.005m || amount > row.RefundableReceiptAmount + 0.005m)
                throw new InvalidOperationException("The refund amount cannot exceed the installment's net paid amount or the unrefunded amount of the selected receipt.");

            var payment = AppHost.ResolveCompanyService<CshWin>(CshKind.Payment);
            payment.Owner = this;
            payment.Closed += async (_, _) => await LoadScheduleAsync();
            await payment.PrepareInstallmentRefundAsync(
                plan.PartyCode,
                amount,
                row.Seq,
                string.IsNullOrWhiteSpace(plan.DocRef) ? $"INSTALLMENT-{row.Seq}" : $"{plan.DocRef}-INST-{row.Seq}",
                plan.CurrencyCode,
                row.Id,
                row.RefundableReceiptNo);
            payment.Show();
            payment.Activate();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task OpenRefundCancellationAsync()
    {
        try
        {
            if (_selectedScheduleId is null || _scheduleGrid.SelectedItem is not InstallmentScheduleRow row)
                return;
            if (!AppHost.Permissions.Has(PermCat.Vouchers.Create))
                throw new InvalidOperationException(T("CashVoucher.PermissionDenied"));
            var plan = _plans.FirstOrDefault(item => string.Equals(item.Id, _selectedPlanId, StringComparison.Ordinal));
            if (plan is null
                || !string.Equals(plan.SourceDocTable, "SALES", StringComparison.OrdinalIgnoreCase)
                || plan.SourceDocId is not > 0)
                throw new InvalidOperationException("A verified invoice-linked installment plan is required to cancel a refund.");
            if (string.IsNullOrWhiteSpace(row.RefundVoucherNo) || row.RefundVoucherAmount <= 0.005m)
                throw new InvalidOperationException("The selected installment has no active posted refund voucher to cancel.");

            var receipt = AppHost.ResolveCompanyService<CshWin>(CshKind.Receipt);
            receipt.Owner = this;
            receipt.Closed += async (_, _) => await LoadScheduleAsync();
            await receipt.PrepareInstallmentRefundCancellationAsync(
                plan.PartyCode,
                row.RefundVoucherAmount,
                row.Seq,
                plan.CurrencyCode,
                row.Id,
                row.RefundVoucherNo);
            receipt.Show();
            receipt.Activate();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void ClearEditor()
    {
        _selectedPlanId = null;
        _selectedScheduleId = null;
        _sourceInvoiceLocked = false;
        _sourceDocTable = null;
        _sourceDocId = null;
        _sourceDocKind = null;
        _sourceDocNo = null;
        _sourceInvoiceNumber.Clear();
        _createButton.IsEnabled = _canManage;
        _newButton.IsEnabled = _canManage;
        _modeToggle.IsChecked = false;
        _modeToggle.IsEnabled = _canManage;
        UpdateModeVisuals();
        _collectButton.IsEnabled = false;
        _refundButton.IsEnabled = false;
        _cancelRefundButton.IsEnabled = false;
        SetPlanEditorEnabled(_canManage);
        _grid.SelectedItem = null;
        _party.Clear();
        _docRef.Clear();
        _currency.Clear();
        _total.Clear();
        _downPayment.Text = "0";
        _count.Clear();
        _startDate.SelectedDate = DateTime.Today;
        _notes.Clear();
        _collectAmount.Clear();
        _manualPaymentDate.SelectedDate = DateTime.Today;
        _manualPaymentReference.Clear();
        _manualPaymentNotes.Clear();
        _manualPaymentDate.IsEnabled = false;
        _manualPaymentReference.IsEnabled = false;
        _manualPaymentNotes.IsEnabled = false;
        _refundAmount.IsEnabled = false;
        _refundAmount.Clear();
        _schedule.Clear();
        _scheduleGrid.ItemsSource = null;
        UpdatePlanSerial();
        UpdateStatusBar();
    }

    private void SetPlanEditorEnabled(bool enabled)
    {
        var sourceLocked = _sourceInvoiceLocked && _sourceDocId is > 0;
        var invoiceMode = _modeToggle.IsChecked == true;
        _modeToggle.IsEnabled = enabled && _selectedPlanId is null && !sourceLocked;
        _party.IsEnabled = enabled && !sourceLocked && !invoiceMode;
        _docRef.IsEnabled = enabled && !sourceLocked && !invoiceMode;
        _currency.IsEnabled = enabled && !sourceLocked && !invoiceMode;
        _total.IsEnabled = enabled && !sourceLocked && !invoiceMode;
        _count.IsEnabled = enabled;
        _startDate.IsEnabled = enabled;
        _notes.IsEnabled = enabled;
        _downPayment.IsEnabled = false;
        _downPayment.IsReadOnly = true;
    }

    private void UpdateStatusBar()
    {
        var remaining = _plans.Sum(p => p.Remaining);
        _statusBar.Text = $"{_plans.Count} · {T("Installments.Remaining")}: {remaining:N2} · {_schedule.Count} {T("Installments.Schedule")}";
    }

    private void ApplyPaidScheduleHighlight()
    {
        var style = new Style(typeof(DataGridRow));
        var paid = new DataTrigger
        {
            Binding = new Binding(nameof(InstallmentScheduleRow.Status)),
            Value = ScheduleStatuses.Paid
        };
        paid.Setters.Add(new Setter(
            Control.BackgroundProperty,
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(220, 245, 224))));
        paid.Setters.Add(new Setter(
            Control.ForegroundProperty,
            new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(24, 78, 39))));
        style.Triggers.Add(paid);
        _scheduleGrid.RowStyle = style;
    }

    private static void ConfigureGrid(DataGrid grid) => F2Ui.ConfigureGrid(grid);

    private DataGridTextColumn TextCol(string key, string path, double width, bool numeric = false, bool center = false)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path),
            Width = new DataGridLength(width)
        };
        if (numeric || center)
            column.ElementStyle = CenterAlignStyle;
        _headers.Add((column, key));
        return column;
    }

    private static readonly Style CenterAlignStyle = new(typeof(TextBlock))
    {
        Setters = { new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center) }
    };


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

    private static decimal ParseDecimal(string text, string fieldKey)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0m;
        if (decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var v) ||
            decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out v))
            return v;
        throw new InvalidOperationException($"Invalid number: {fieldKey}.");
    }

    private static int ParseInt(string text)
    {
        if (int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.CurrentCulture, out var v) ||
            int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
            return v;
        throw new InvalidOperationException("Installment count must be a whole number.");
    }
    private sealed class ManualPaymentHistoryWin : BaseWin
    {
        private readonly DataGrid _historyGrid = new();
        private readonly DataGridTextColumn _dateColumn = new();
        private readonly DataGridTextColumn _amountColumn = new();
        private readonly DataGridTextColumn _referenceColumn = new();
        private readonly DataGridTextColumn _notesColumn = new();
        private readonly Button _closeButton = new();
        private readonly string _currencyCode;

        protected override bool PersistGeometry => false;

        public ManualPaymentHistoryWin(
            Window owner,
            IReadOnlyList<InstallmentManualPayment> payments,
            string currencyCode)
        {
            _currencyCode = currencyCode?.Trim().ToUpperInvariant() ?? string.Empty;
            Owner = owner;
            Title = T("Installments.PaymentHistory");
            Width = 820;
            Height = 420;
            MinWidth = 620;
            MinHeight = 320;
            ResizeMode = ResizeMode.CanResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            _historyGrid.AutoGenerateColumns = false;
            _historyGrid.IsReadOnly = true;
            _historyGrid.CanUserAddRows = false;
            _historyGrid.CanUserDeleteRows = false;
            _historyGrid.SelectionMode = DataGridSelectionMode.Single;
            _historyGrid.HeadersVisibility = DataGridHeadersVisibility.Column;
            _historyGrid.GridLinesVisibility = DataGridGridLinesVisibility.Horizontal;
            _historyGrid.Columns.Add(_dateColumn);
            _historyGrid.Columns.Add(_amountColumn);
            _historyGrid.Columns.Add(_referenceColumn);
            _historyGrid.Columns.Add(_notesColumn);
            ConfigureColumns();
            _historyGrid.ItemsSource = payments;
            GridEngine.ApplyStandard(_historyGrid);
            GridEngine.ApplyFillColumns(_historyGrid, _notesColumn);

            _closeButton.Content = T("Common.Close");
            _closeButton.MinWidth = 100;
            _closeButton.Height = 32;
            _closeButton.Margin = new Thickness(4, 8, 0, 0);
            _closeButton.SetResourceReference(FrameworkElement.StyleProperty, "SecondaryButtonStyle");
            _closeButton.Click += (_, _) => Close();

            var footer = new StackPanel
            {
                Orientation = Orientation.Horizontal
            };
            FlowAlign.End(footer);
            footer.Children.Add(_closeButton);

            var root = new DockPanel { Margin = new Thickness(12) };
            DockPanel.SetDock(footer, Dock.Bottom);
            root.Children.Add(footer);
            root.Children.Add(_historyGrid);
            Content = root;

            ApplyLocalizedText();
        }

        protected override void ApplyLocalizedText()
        {
            Title = T("Installments.PaymentHistory");
            _dateColumn.Header = T("Installments.PaymentDate");
            _amountColumn.Header = string.IsNullOrWhiteSpace(_currencyCode)
                ? T("Installments.Amount")
                : $"{T("Installments.Amount")} ({_currencyCode})";
            _referenceColumn.Header = T("Installments.PaymentReference");
            _notesColumn.Header = T("Installments.PaymentNotes");
            _closeButton.Content = T("Common.Close");
        }

        private void ConfigureColumns()
        {
            _dateColumn.Binding = new Binding(nameof(InstallmentManualPayment.PaidDate))
            {
                StringFormat = "d"
            };
            _dateColumn.Width = new DataGridLength(125);
            _amountColumn.Binding = new Binding(nameof(InstallmentManualPayment.Amount))
            {
                Converter = new CompanyMoneyConverter()
            };
            _amountColumn.Width = new DataGridLength(135);
            _referenceColumn.Binding = new Binding(nameof(InstallmentManualPayment.ReferenceNo));
            _referenceColumn.Width = new DataGridLength(180);
            _notesColumn.Binding = new Binding(nameof(InstallmentManualPayment.Notes));
            _notesColumn.Width = new DataGridLength(1, DataGridLengthUnitType.Star);
        }
    }

    private sealed class InstallmentModeConverter : IValueConverter
    {
        private readonly Func<string, string> _translate;

        public InstallmentModeConverter(Func<string, string> translate)
            => _translate = translate;

        public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        {
            var key = value?.ToString() switch
            {
                InstallmentModes.Independent => "Installments.ModeIndependent",
                InstallmentModes.InvoiceLinked => "Installments.ModeInvoiceLinked",
                InstallmentModes.LegacyUnlinked => "Installments.ModeLegacy",
                _ => null
            };
            return key is null ? value?.ToString() ?? string.Empty : _translate(key);
        }

        public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
