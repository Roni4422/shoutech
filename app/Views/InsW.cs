using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Data;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Installments window, two explicit modes (Man 2026-12-30):
/// Independent tracking calculates and saves a schedule with due
/// alerts only — no invoice/voucher link, no posting; marking a row
/// is a tracking mark, never an accounting settlement. Advanced
/// binds one active plan to a posted source invoice (opened from the
/// invoice Installments button, which queries that invoice) and
/// settles only through the receipt/payment voucher cycle: pressing
/// a row opens the voucher prefilled, and a voucher allocated to the
/// invoice reflects back automatically. The manual down payment is
/// kept in both modes and may be zero (fully credit invoice).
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
    private readonly ComboBox _mode = new();
    private readonly TextBox _sourceInfo = new() { IsReadOnly = true };
    private readonly CheckBox _downCovered = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly ComboBox _partyType = new();
    private readonly TextBox _partyName = new();
    private readonly TextBox _party = new();
    private readonly TextBox _accountCode = new();
    private readonly TextBox _currency = new();
    private readonly ComboBox _frequency = new();
    private readonly ComboBox _alertDays = new();
    private readonly TextBox _docRef = new();
    private readonly TextBox _total = new();
    private readonly TextBox _downPayment = new();
    private readonly TextBox _count = new();
    private readonly DatePicker _startDate = new();
    private readonly TextBox _notes = new();
    private readonly TextBox _collectAmount = new();
    private readonly TextBox _collectAccount = new();
    private readonly DatePicker _collectDate = new();
    private readonly TextBlock _plansHeader = new();
    private readonly TextBlock _scheduleHeader = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _searchButton = new();
    private readonly Button _newButton = new();
    private readonly Button _createButton = new();
    private readonly Button _deleteButton = new();
    private readonly Button _collectButton = new();
    private readonly Button _reverseButton = new();
    private readonly Button _cancelButton = new();
    private readonly Button _closeButton = new();

    private string? _selectedPlanId;
    private string? _selectedScheduleId;
    private readonly string? _sourceDocTable;
    private readonly long? _sourceDocId;
    private InstallmentSourceDocument? _source;
    // Duplicate-collect guard (issue 37): one idempotency key per
    // collect fingerprint (schedule+amount+date+account). A double
    // click or a retry after a lost response reuses the key and the
    // repository returns the original collection instead of posting
    // twice; changing any input mints a fresh key.
    private string? _collectKey;
    private string? _collectFingerprint;
    private bool _collecting;

    public InstallmentsWin() : this(null, null) { }

    /// <summary>Opened from an invoice's Installments button: the
    /// window queries that exact invoice (stable identity) and
    /// offers the advanced mode bound to it, beside independent
    /// tracking. Merely opening creates nothing (Man 2026-12-30).</summary>
    public InstallmentsWin(string? sourceDocTable, long? sourceDocId)
    {
        _sourceDocTable = sourceDocTable;
        _sourceDocId = sourceDocId;
        _service = AppHost.Definitions;
        Width = 1180;
        Height = 760;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
        Activated += async (_, _) =>
        {
            if (_selectedPlanId is not null)
            {
                await RefreshAsync();
                await LoadScheduleAsync();
            }
        };
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Vouchers.InstallmentView) && !AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage))
        {
            MessageBox.Show(this, T("Installments.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        var canManage = AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage);
        _createButton.IsEnabled = canManage;
        _deleteButton.IsEnabled = canManage;
        _collectButton.IsEnabled = canManage;
        _reverseButton.IsEnabled = canManage;
        await RefreshAsync();
        if (_sourceDocTable is not null && _sourceDocId is > 0 && _service is not null)
        {
            try
            {
                _source = await _service.GetInstallmentSourceAsync(
                    CurrentCompanyCode, _sourceDocTable, _sourceDocId.Value);
                if (_source is null)
                {
                    _statusBar.Text = T("Installments.SourceNotFound");
                }
                else
                {
                    _sourceInfo.Text =
                        $"{_source.DocKind} {_source.DocNo} · {_source.PartyName} · "
                        + $"{T("Installments.Remaining")}: {_source.RemainingAmount:N2} {_source.CurrencyCode}"
                        + (_source.DueDate is { } due ? $" · {T("Installments.DueDate")}: {due:yyyy-MM-dd}" : string.Empty)
                        + $" · {_source.Status}";
                    if (_source.ActivePlanId is not null)
                    {
                        var existing = _plans.FirstOrDefault(p => p.Id == _source.ActivePlanId);
                        if (existing is not null)
                        {
                            _grid.SelectedItem = existing;
                            await OnPlanSelectedAsync();
                        }
                    }
                    else if (string.Equals(_source.Status, "Posted", StringComparison.OrdinalIgnoreCase)
                             && _source.RemainingAmount > 0)
                    {
                        // Prefill advanced defaults: whole remaining
                        // amount, zero down payment unless the user
                        // enters a manual one.
                        _mode.SelectedItem = InstallmentModes.Advanced;
                        _partyType.SelectedItem = _source.PartyType;
                        _partyName.Text = _source.PartyName;
                        _party.Text = _source.PartyCode;
                        _currency.Text = _source.CurrencyCode;
                        _docRef.Text = _source.DocNo;
                        _total.Text = _source.RemainingAmount.ToString("0.##", CultureInfo.InvariantCulture);
                        _downPayment.Text = "0";
                        _downCovered.IsChecked = false;
                        if (_source.DueDate is { } firstDue)
                            _startDate.SelectedDate = firstDue.ToDateTime(TimeOnly.MinValue);
                    }
                    else
                    {
                        _statusBar.Text = _source.RemainingAmount <= 0
                            ? T("Installments.SourceFullyPaid")
                            : T("Installments.SourceNotPosted");
                    }
                }
            }
            catch (Exception ex)
            {
                ReportWindowError(ex, MessageBoxImage.Error);
            }
        }
        UpdateModeUi();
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

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_newButton, "Common.New");
        StyleButton(_createButton, "Common.Edit");
        StyleButton(_deleteButton, "Common.Delete");
        StyleButton(_cancelButton, "Common.Cancel");
        StyleButton(_closeButton, "Common.Close");
        StyleButton(_collectButton, "Installments.CollectOrPay");
        StyleButton(_reverseButton, "Installments.ReverseCollection");
        _newButton.Click += (_, _) => ClearEditor();
        _createButton.Click += async (_, _) => await CreateAsync();
        _deleteButton.Click += async (_, _) => await DeleteAsync();
        _collectButton.Click += async (_, _) => await CollectAsync();
        _reverseButton.Click += async (_, _) => await ReverseCollectionAsync();
        _cancelButton.Click += (_, _) => ClearEditor();
        _closeButton.Click += (_, _) => Close();
        foreach (var b in new[] { _newButton, _createButton, _deleteButton, _cancelButton, _closeButton, _collectButton, _reverseButton })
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
        _searchButton.Click += async (_, _) => await SearchAsync();
        // Enter in the search fields searches (owner rule), it is
        // never dead and never needs the side button.
        _filterParty.PreviewKeyDown += OnSearchEnter;
        _filterStatus.PreviewKeyDown += OnSearchEnter;
        var searchBar = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_searchButton, Dock.Right);
        searchBar.Children.Add(_searchButton);
        searchBar.Children.Add(searchForm);
        DockPanel.SetDock(searchBar, Dock.Top);
        root.Children.Add(searchBar);

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.6, GridUnitType.Star), MinHeight = 120 });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });

        var listPanel = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        _plansHeader.FontWeight = FontWeights.SemiBold;
        _plansHeader.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(_plansHeader, Dock.Top);
        listPanel.Children.Add(_plansHeader);
        ConfigureGrid(_grid);
        _grid.Columns.Add(TextCol("Installments.Mode", nameof(InstallmentPlan.Mode), 105));
        _grid.Columns.Add(TextCol("Installments.SourceInvoice", nameof(InstallmentPlan.SourceDisplay), 110));
        _grid.Columns.Add(TextCol("Installments.PartyName", nameof(InstallmentPlan.DisplayName), 150));
        _grid.Columns.Add(TextCol("Installments.PartyType", nameof(InstallmentPlan.PartyType), 90));
        _grid.Columns.Add(TextCol("Installments.PartyCode", nameof(InstallmentPlan.PartyCode), 110));
        _grid.Columns.Add(TextCol("Installments.DocRef", nameof(InstallmentPlan.DocRef), 110));
        _grid.Columns.Add(TextCol("Installments.Total", nameof(InstallmentPlan.TotalAmount), 110, numeric: true));
        _grid.Columns.Add(TextCol("Installments.DownPayment", nameof(InstallmentPlan.DownPayment), 110, numeric: true));
        _grid.Columns.Add(TextCol("Installments.Count", nameof(InstallmentPlan.InstallmentCount), 70, center: true));
        _grid.Columns.Add(TextCol("Installments.StartDate", nameof(InstallmentPlan.StartDate), 95, center: true));
        _grid.Columns.Add(TextCol("Installments.Status", nameof(InstallmentPlan.Status), 90));
        _grid.Columns.Add(TextCol("Installments.Remaining", nameof(InstallmentPlan.Remaining), 110, numeric: true));
        _grid.SelectionChanged += async (_, _) => await OnPlanSelectedAsync();
        listPanel.Children.Add(_grid);
        Grid.SetRow(listPanel, 0);
        Grid.SetColumn(listPanel, 0);
        content.Children.Add(listPanel);

        // Editor = a one-pair form grid: side labels, aligned edges
        // down the whole editor (Phenix rule).
        var editor = CreateFormGrid(1);
        // Man 2026-12-25: the account whose amount is installmented
        // comes first, by name: type (customer / supplier /
        // employee advance / account), then the account name field
        // searches itself on Enter and fills the code.
        _partyType.ItemsSource = InstallmentPartyTypes.All;
        _partyType.SelectedItem = InstallmentPartyTypes.Customer;
        _frequency.ItemsSource = InstallmentFrequencies.All;
        _frequency.SelectedItem = InstallmentFrequencies.Monthly;
        _alertDays.IsEditable = true;
        _alertDays.ItemsSource = new[] { "0", "1", "2", "7" };
        _alertDays.Text = "1";
        _mode.ItemsSource = InstallmentModes.All;
        _mode.SelectedItem = InstallmentModes.Independent;
        _mode.SelectionChanged += (_, _) => UpdateModeUi();
        AddFormField(_labels, editor, 0, 0, "Installments.Mode", _mode);
        AddFormField(_labels, editor, 1, 0, "Installments.SourceInvoice", _sourceInfo);
        AddFormField(_labels, editor, 2, 0, "Installments.PartyType", _partyType);
        AddFormField(_labels, editor, 3, 0, "Installments.PartyName", _partyName);
        AddFormField(_labels, editor, 4, 0, "Installments.PartyCode", _party);
        AddFormField(_labels, editor, 5, 0, "Installments.AccountCode", _accountCode);
        AddFormField(_labels, editor, 6, 0, "Installments.DocRef", _docRef);
        AddFormField(_labels, editor, 7, 0, "Installments.Total", _total);
        AddFormField(_labels, editor, 8, 0, "Installments.DownPayment", _downPayment);
        AddFormField(_labels, editor, 9, 0, "Installments.DownPaymentAlreadyPaid", _downCovered);
        AddFormField(_labels, editor, 10, 0, "Installments.Count", _count);
        AddFormField(_labels, editor, 11, 0, "Installments.Frequency", _frequency);
        AddFormField(_labels, editor, 12, 0, "Installments.StartDate", _startDate);
        AddFormField(_labels, editor, 13, 0, "Installments.Currency", _currency);
        AddFormField(_labels, editor, 14, 0, "Installments.AlertDaysBefore", _alertDays);
        AddFormField(_labels, editor, 15, 0, "Installments.Notes", _notes);
        _partyName.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Return)
            {
                e.Handled = true;
                await ResolvePartyNameAsync();
            }
        };
        _startDate.SelectedDate = AppClock.Today;
        var editorScroll = new ScrollViewer { Content = editor, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetRow(editorScroll, 0);
        Grid.SetColumn(editorScroll, 1);
        content.Children.Add(editorScroll);

        _scheduleHeader.FontWeight = FontWeights.SemiBold;
        _scheduleHeader.Margin = new Thickness(0, 10, 0, 6);
        Grid.SetRow(_scheduleHeader, 1);
        Grid.SetColumnSpan(_scheduleHeader, 2);
        content.Children.Add(_scheduleHeader);

        var schedulePanel = new Grid();
        schedulePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        schedulePanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(330) });
        ConfigureGrid(_scheduleGrid);
        _scheduleGrid.Columns.Add(TextCol("Installments.Seq", nameof(InstallmentScheduleRow.Seq), 60, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.DueDate", nameof(InstallmentScheduleRow.DueDate), 100, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.Amount", nameof(InstallmentScheduleRow.Amount), 110, numeric: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.PaidAmount", nameof(InstallmentScheduleRow.PaidAmount), 110, numeric: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.PaidDate", nameof(InstallmentScheduleRow.PaidDate), 100, center: true));
        _scheduleGrid.Columns.Add(TextCol("Installments.Status", nameof(InstallmentScheduleRow.DisplayStatus), 90));
        _scheduleGrid.Columns.Add(TextCol("Installments.Remaining", nameof(InstallmentScheduleRow.Remaining), 110, numeric: true));
        _scheduleGrid.SelectionChanged += (_, _) => OnScheduleSelected();
        _scheduleGrid.MouseDoubleClick += async (_, _) => await CollectAsync();
        var scheduleHost = new DockPanel { Margin = new Thickness(0, 0, 12, 0) };
        scheduleHost.Children.Add(_scheduleGrid);
        Grid.SetColumn(scheduleHost, 0);
        schedulePanel.Children.Add(scheduleHost);
        var collectEditor = CreateFormGrid(1);
        AddFormField(_labels, collectEditor, 0, 0, "Installments.CollectAmount", _collectAmount);
        AddFormField(_labels, collectEditor, 1, 0, "Installments.PaidDate", _collectDate);
        AddFormField(_labels, collectEditor, 2, 0, "Installments.CashAccount", _collectAccount);
        // Default to the company cash account; the user may type any
        // postable cash/bank account code instead.
        _collectAccount.Text = AccRepo.MatchAccount(AccRepo.ResolveCashAccount()).Account?.Code ?? string.Empty;
        _collectDate.SelectedDate = AppClock.Today;
        Grid.SetColumn(collectEditor, 1);
        schedulePanel.Children.Add(collectEditor);
        Grid.SetRow(schedulePanel, 2);
        Grid.SetColumnSpan(schedulePanel, 2);
        content.Children.Add(schedulePanel);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    private InstallmentPlan? SelectedPlan()
        => _plans.FirstOrDefault(p => p.Id == _selectedPlanId);

    private bool EditorIsAdvanced()
        => InstallmentModes.IsAdvanced(_mode.SelectedItem as string);

    /// <summary>Mode honesty in the UI: independent tracking hides
    /// the cash account and labels its mark as tracking; advanced
    /// locks party/currency to the source invoice and its collect
    /// action opens the receipt/payment voucher.</summary>
    private void UpdateModeUi()
    {
        var advanced = EditorIsAdvanced() || SelectedPlan()?.IsAdvanced == true;
        _collectAccount.IsEnabled = false;
        _collectButton.Tag = advanced
            ? "Installments.OpenVoucher"
            : "Installments.MarkTracked";
        _collectButton.Content = T(_collectButton.Tag as string ?? "Installments.MarkTracked");
        var lockParty = advanced && _source is not null;
        _partyName.IsReadOnly = lockParty;
        _party.IsReadOnly = lockParty;
        _currency.IsReadOnly = lockParty;
        _docRef.IsReadOnly = lockParty;
        _downCovered.IsEnabled = advanced;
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
        foreach (var b in new[] { _searchButton, _newButton, _createButton, _deleteButton, _cancelButton, _closeButton, _collectButton, _reverseButton })
            if (b.Tag is string key)
                b.Content = T(key);
        UpdateStatusBar();
    }

    private void OnSearchEnter(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Return))
            return;
        if (sender is ComboBox combo && combo.IsDropDownOpen)
            return;
        e.Handled = true;
        _ = SearchAsync();
    }

    /// <summary>Search, then move to/highlight the first matching
    /// plan row (selected-row color) so the result is visible.</summary>
    private async Task SearchAsync()
    {
        await RefreshAsync();
        if (_grid.Items.Count == 0)
            return;
        var first = _grid.Items[0];
        _grid.SelectedItem = first;
        _grid.ScrollIntoView(first);
        if (_grid.Columns.Count > 0)
            _grid.CurrentCell = new DataGridCellInfo(first, _grid.Columns[0]);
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
            UpdateStatusBar();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task OnPlanSelectedAsync()
    {
        if (_grid.SelectedItem is not InstallmentPlan plan)
            return;
        _selectedPlanId = plan.Id;
        _createButton.Tag = "Common.Save";
        _createButton.Content = T("Common.Save");
        _mode.SelectedItem = plan.Mode;
        _sourceInfo.Text = plan.IsAdvanced
            ? $"{plan.SourceDocKind} {plan.SourceDocNo} · {plan.CurrencyCode}"
            : T("Installments.IndependentHint");
        _downCovered.IsChecked = plan.DownPaymentCovered;
        _partyType.SelectedItem = plan.PartyType;
        _partyName.Text = plan.PartyName ?? string.Empty;
        _party.Text = plan.PartyCode;
        _accountCode.Text = plan.AccountCode ?? string.Empty;
        _currency.Text = plan.CurrencyCode ?? string.Empty;
        _frequency.SelectedItem = plan.Frequency;
        _alertDays.Text = plan.AlertDaysBefore.ToString(CultureInfo.InvariantCulture);
        _docRef.Text = plan.DocRef ?? string.Empty;
        _total.Text = plan.TotalAmount.ToString("0.##", CultureInfo.CurrentCulture);
        _downPayment.Text = plan.DownPayment.ToString("0.##", CultureInfo.CurrentCulture);
        _count.Text = plan.InstallmentCount.ToString(CultureInfo.InvariantCulture);
        _startDate.SelectedDate = plan.StartDate.ToDateTime(TimeOnly.MinValue);
        _notes.Text = plan.Notes ?? string.Empty;
        UpdateModeUi();
        await LoadScheduleAsync();
    }

    private async Task LoadScheduleAsync()
    {
        _schedule.Clear();
        _scheduleGrid.ItemsSource = null;
        _selectedScheduleId = null;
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
    }

    private void OnScheduleSelected()
    {
        if (_scheduleGrid.SelectedItem is not InstallmentScheduleRow row)
            return;
        _selectedScheduleId = row.Id;
        _collectAmount.Text = row.Remaining.ToString("0.##", CultureInfo.CurrentCulture);
    }

    /// <summary>Account-name self-search: typing part of the name
    /// and Enter resolves the account (multi-part, any order) and
    /// fills code, name and GL account.</summary>
    private async Task ResolvePartyNameAsync()
    {
        if (_service is null || string.IsNullOrWhiteSpace(_partyName.Text))
            return;
        var type = _partyType.SelectedItem as string ?? InstallmentPartyTypes.Customer;
        var matches = await _service.SearchInstallmentPartiesAsync(CurrentCompanyCode, type, _partyName.Text.Trim());
        if (matches.Count == 0)
        {
            MessageBox.Show(this, T("Installments.PartyNotFound"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var match = matches[0];
        _party.Text = match.PartyCode;
        _partyName.Text = match.PartyName;
        if (!string.IsNullOrWhiteSpace(match.AccountCode))
            _accountCode.Text = match.AccountCode;
        _total.Focus();
    }

    private async Task CreateAsync()
    {
        try
        {
            if (_service is null)
                throw new InvalidOperationException(T("Installments.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage))
                throw new InvalidOperationException(T("Installments.PermissionDenied"));
            if (string.IsNullOrWhiteSpace(_party.Text) && !string.IsNullOrWhiteSpace(_partyName.Text))
                await ResolvePartyNameAsync();
            var selected = SelectedPlan();
            var advanced = EditorIsAdvanced();
            if (advanced && _source is null && selected?.IsAdvanced != true)
                throw new InvalidOperationException(T("Installments.SourceRequired"));
            var plan = new InstallmentPlan
            {
                Mode = advanced ? InstallmentModes.Advanced : InstallmentModes.Independent,
                SourceDocTable = advanced ? (selected?.SourceDocTable ?? _source?.DocTable) : null,
                SourceDocKind = advanced ? (selected?.SourceDocKind ?? _source?.DocKind) : null,
                SourceDocId = advanced ? (selected?.SourceDocId ?? _source?.DocId) : null,
                SourceDocNo = advanced ? (selected?.SourceDocNo ?? _source?.DocNo) : null,
                DownPaymentCovered = advanced && _downCovered.IsChecked == true,
                PartyType = _partyType.SelectedItem as string ?? InstallmentPartyTypes.Customer,
                PartyName = NullIfBlank(_partyName.Text),
                PartyCode = _party.Text.Trim(),
                AccountCode = NullIfBlank(_accountCode.Text),
                CurrencyCode = NullIfBlank(_currency.Text)?.ToUpperInvariant(),
                Frequency = _frequency.SelectedItem as string ?? InstallmentFrequencies.Monthly,
                AlertDaysBefore = ParseInt(_alertDays.Text),
                DocRef = NullIfBlank(_docRef.Text),
                TotalAmount = ParseDecimal(_total.Text, "Installments.Total"),
                DownPayment = ParseDecimal(_downPayment.Text, "Installments.DownPayment"),
                InstallmentCount = ParseInt(_count.Text),
                StartDate = _startDate.SelectedDate.HasValue
                    ? DateOnly.FromDateTime(_startDate.SelectedDate.Value)
                    : DateOnly.FromDateTime(AppClock.Today),
                Notes = NullIfBlank(_notes.Text),
                Status = InstallmentStatuses.Active
            };
            if (_selectedPlanId is not null)
            {
                // Edit/Save on the selected plan: never a duplicate.
                // The repository refuses once collections exist.
                plan.Id = _selectedPlanId;
                await _service.UpdateInstallmentAsync(CurrentCompanyCode, plan, CurrentUserId);
            }
            else
            {
                _selectedPlanId = await _service.CreateInstallmentAsync(CurrentCompanyCode, plan, CurrentUserId);
                _createButton.Tag = "Common.Save";
                _createButton.Content = T("Common.Save");
            }
            MessageBox.Show(this, T("Installments.Created"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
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

    private async Task CollectAsync()
    {
        try
        {
            if (_service is null || _selectedScheduleId is null)
                return;
            var plan = SelectedPlan();
            var row = _schedule.FirstOrDefault(r => r.Id == _selectedScheduleId);
            if (plan?.IsAdvanced == true && row is not null)
            {
                OpenVoucherForRow(plan, row);
                return;
            }
            if (!AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage))
                throw new InvalidOperationException(T("Installments.PermissionDenied"));
            AppHost.Entitlements?.EnsureCanWrite();
            var amount = ParseDecimal(_collectAmount.Text, "Installments.CollectAmount");
            var paidDate = _collectDate.SelectedDate.HasValue
                ? DateOnly.FromDateTime(_collectDate.SelectedDate.Value)
                : DateOnly.FromDateTime(AppClock.Today);
            var accountText = _collectAccount.Text.Trim();
            var cashAccount = AccRepo.MatchAccount(accountText).Account?.Code ?? accountText;
            if (_collecting)
                return;
            var fingerprint = $"{_selectedScheduleId}|{amount}|{paidDate:yyyy-MM-dd}|{cashAccount}";
            if (!string.Equals(fingerprint, _collectFingerprint, StringComparison.Ordinal))
            {
                _collectFingerprint = fingerprint;
                _collectKey = Guid.NewGuid().ToString("D");
            }
            _collecting = true;
            InstallmentCollectionResult result;
            try
            {
                result = await _service.CollectInstallmentAsync(CurrentCompanyCode, _selectedScheduleId, amount, paidDate, cashAccount, CurrentUserId, _collectKey);
            }
            finally
            {
                _collecting = false;
            }
            // Posted (or an idempotent replay): the next collect is a
            // new payment and must mint a fresh key.
            _collectKey = null;
            _collectFingerprint = null;
            var updated = result.Row;
            MessageBox.Show(this, $"{T("Installments.TrackedMarked")} · {updated.PaidAmount:0.##} / {updated.Amount:0.##} · {updated.Status}", Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
            await LoadScheduleAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    /// <summary>Advanced row press: opens the receipt voucher
    /// (customer) or payment voucher (supplier) prefilled with the
    /// row remaining amount, editable down for a partial payment.
    /// Posting it reflects back here automatically.</summary>
    private void OpenVoucherForRow(InstallmentPlan plan, InstallmentScheduleRow row)
    {
        if (AppHost.Journal is null || AppHost.JournalStore is null)
            throw new InvalidOperationException(T("Installments.ServiceUnavailable"));
        if (row.Remaining <= 0)
            return;
        var amount = ParseDecimal(_collectAmount.Text, "Installments.CollectAmount");
        if (amount <= 0 || amount > row.Remaining + plan.DownPaymentRemaining)
            amount = row.Remaining;
        var kind = plan.SourceDocTable == "PURCHASE" ? CshKind.Payment : CshKind.Receipt;
        var voucher = new CshWin(kind, AppHost.Journal, AppHost.JournalStore)
        {
            Owner = Owner
        };
        voucher.PrefillInstallment(
            plan.PartyCode, plan.DisplayName, amount,
            row.Remaining + plan.DownPaymentRemaining,
            plan.CurrencyCode ?? string.Empty,
            plan.SourceDocTable!, plan.SourceDocKind ?? string.Empty,
            plan.SourceDocId!.Value, plan.SourceDocNo ?? string.Empty,
            plan.Id, row.Id, plan.AccountCode,
            $"{T("Installments.Title")} {row.Seq} · {plan.SourceDocKind} {plan.SourceDocNo}");
        voucher.Show();
    }

    private async Task ReverseCollectionAsync()
    {
        try
        {
            if (_service is null || _selectedPlanId is null || _selectedScheduleId is null)
                return;
            if (!AppHost.Permissions.Has(PermCat.Vouchers.InstallmentManage))
                throw new InvalidOperationException(T("Installments.PermissionDenied"));
            AppHost.Entitlements?.EnsureCanWrite();
            var collections = await _service.ListInstallmentCollectionsAsync(CurrentCompanyCode, _selectedPlanId);
            var latest = collections.FirstOrDefault(c =>
                c.ScheduleId == _selectedScheduleId && c.Status == "Posted");
            if (latest is null)
                return;
            if (!DlgSvc.ConfirmDestructive(this, T("Installments.ConfirmReverseCollection"), Title))
                return;
            await _service.ReverseInstallmentCollectionAsync(
                CurrentCompanyCode, latest.Id,
                DateOnly.FromDateTime(AppClock.Today),
                "Reversed from Installments window", CurrentUserId);
            MessageBox.Show(this, T("Installments.CollectionReversed"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await RefreshAsync();
            await LoadScheduleAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void ClearEditor()
    {
        _selectedPlanId = null;
        _createButton.Tag = "Common.Edit";
        _createButton.Content = T("Common.Edit");
        _selectedScheduleId = null;
        _grid.SelectedItem = null;
        _mode.SelectedItem = _source is not null && _source.ActivePlanId is null
            ? InstallmentModes.Advanced
            : InstallmentModes.Independent;
        _downCovered.IsChecked = false;
        _partyType.SelectedItem = InstallmentPartyTypes.Customer;
        _partyName.Clear();
        _party.Clear();
        _accountCode.Clear();
        _currency.Clear();
        _frequency.SelectedItem = InstallmentFrequencies.Monthly;
        _alertDays.Text = "1";
        _docRef.Clear();
        _total.Clear();
        _downPayment.Clear();
        _count.Clear();
        _startDate.SelectedDate = AppClock.Today;
        _notes.Clear();
        _schedule.Clear();
        _scheduleGrid.ItemsSource = null;
        UpdateModeUi();
        UpdateStatusBar();
    }

    private void UpdateStatusBar()
    {
        var remaining = _plans.Sum(p => p.Remaining);
        _statusBar.Text = $"{_plans.Count} · {T("Installments.Remaining")}: {remaining:N2} · {_schedule.Count} {T("Installments.Schedule")}";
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
}
