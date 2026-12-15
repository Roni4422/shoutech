using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Company-scoped fiscal period control. Period close and reopen are routed
/// through OperationsService so the same database guards and audit trail
/// protect UI and non-UI posting paths.
/// </summary>
public sealed class FiscalPeriodCloseWin : BaseWin
{
    protected override string? ScheduleTintName => "Tuff";

    private readonly OperationsService? _service;
    private readonly List<FiscalYearRow> _years = new();
    private readonly List<FiscalPeriodRow> _periods = new();
    private readonly List<PeriodUnpostedItemRow> _unposted = new();
    private readonly List<(DataGridColumn Column, string Key)> _periodHeaders = new();
    private readonly List<(DataGridColumn Column, string Key)> _unpostedHeaders = new();

    private readonly ComboBox _yearBox = new();
    private readonly DataGrid _periodGrid = new();
    private readonly DataGrid _unpostedGrid = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _yearLabel = new();
    private readonly TextBlock _unpostedTitle = new();
    private readonly Button _closePeriod = new();
    private readonly Button _reopenPeriod = new();
    private readonly Button _refresh = new();
    private readonly Button _close = new();
    private bool _loading;

    public FiscalPeriodCloseWin()
    {
        _service = AppHost.Operations;
        Width = 660;
        Height = 360;
        MinWidth = 640;
        MinHeight = 360;
        BuildUi();
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_status));

        F2Ui.StyleButton(_closePeriod, "PeriodClose.ClosePeriod");
        F2Ui.StyleButton(_reopenPeriod, "PeriodClose.ReopenPeriod");
        F2Ui.StyleButton(_refresh, "Common.Refresh");
        F2Ui.StyleButton(_close, "Common.Close");
        _closePeriod.Click += async (_, _) => await CloseSelectedPeriodAsync();
        _reopenPeriod.Click += async (_, _) => await ReopenSelectedPeriodAsync();
        _refresh.Click += async (_, _) => await RefreshAsync();
        _close.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_closePeriod, _reopenPeriod, _refresh, _close));

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.35, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var yearPanel = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        _yearLabel.VerticalAlignment = VerticalAlignment.Center;
        _yearLabel.Margin = new Thickness(0, 0, 8, 0);
        _yearLabel.Text = T("PeriodClose.FiscalYear");
        yearPanel.Children.Add(_yearLabel);
        _yearBox.MinWidth = 160;
        _yearBox.DisplayMemberPath = nameof(FiscalYearRow.FiscalYear);
        _yearBox.SelectionChanged += async (_, _) =>
        {
            if (!_loading)
                await LoadPeriodsAsync();
        };
        yearPanel.Children.Add(_yearBox);
        content.Children.Add(yearPanel);

        F2Ui.ConfigureGrid(_periodGrid);
        _periodGrid.Columns.Add(F2Ui.TextCol(_periodHeaders, "PeriodClose.ColNumber", nameof(FiscalPeriodRow.PeriodNumber), 40, center: true));
        _periodGrid.Columns.Add(F2Ui.TextCol(_periodHeaders, "PeriodClose.ColName", nameof(FiscalPeriodRow.PeriodName), 70));
        _periodGrid.Columns.Add(F2Ui.TextCol(_periodHeaders, "PeriodClose.ColStart", nameof(FiscalPeriodRow.StartDate), 80, center: true));
        _periodGrid.Columns.Add(F2Ui.TextCol(_periodHeaders, "PeriodClose.ColEnd", nameof(FiscalPeriodRow.EndDate), 80, center: true));
        _periodGrid.Columns.Add(F2Ui.TextCol(_periodHeaders, "PeriodClose.ColStatus", nameof(FiscalPeriodRow.Status), 65, center: true));
        _periodGrid.Columns.Add(F2Ui.TextCol(_periodHeaders, "PeriodClose.ColClosedBy", nameof(FiscalPeriodRow.ClosedBy), 80));
        _periodGrid.Columns.Add(F2Ui.TextCol(_periodHeaders, "PeriodClose.ColClosedAt", nameof(FiscalPeriodRow.ClosedAt), 100, center: true));
        _periodGrid.SelectionChanged += async (_, _) =>
        {
            if (!_loading)
                await LoadUnpostedAsync();
        };
        Grid.SetRow(_periodGrid, 1);
        content.Children.Add(_periodGrid);

        _unpostedTitle.Margin = new Thickness(0, 8, 0, 4);
        _unpostedTitle.FontWeight = FontWeights.SemiBold;
        _unpostedTitle.Text = T("PeriodClose.UnpostedTitle");
        Grid.SetRow(_unpostedTitle, 2);
        content.Children.Add(_unpostedTitle);

        F2Ui.ConfigureGrid(_unpostedGrid);
        _unpostedGrid.Columns.Add(F2Ui.TextCol(_unpostedHeaders, "PeriodClose.ColKind", nameof(PeriodUnpostedItemRow.Kind), 65));
        _unpostedGrid.Columns.Add(F2Ui.TextCol(_unpostedHeaders, "PeriodClose.ColDocKind", nameof(PeriodUnpostedItemRow.DocKind), 50));
        _unpostedGrid.Columns.Add(F2Ui.TextCol(_unpostedHeaders, "PeriodClose.ColDocNo", nameof(PeriodUnpostedItemRow.DocNo), 100));
        _unpostedGrid.Columns.Add(F2Ui.TextCol(_unpostedHeaders, "PeriodClose.ColDocDate", nameof(PeriodUnpostedItemRow.DocDate), 75, center: true));
        _unpostedGrid.Columns.Add(F2Ui.TextCol(_unpostedHeaders, "PeriodClose.ColDescription", nameof(PeriodUnpostedItemRow.Description), 150));
        _unpostedGrid.Columns.Add(F2Ui.TextCol(_unpostedHeaders, "PeriodClose.ColAmount", nameof(PeriodUnpostedItemRow.Amount), 80, center: true));
        Grid.SetRow(_unpostedGrid, 3);
        content.Children.Add(_unpostedGrid);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("PeriodClose.Title");
        _yearLabel.Text = T("PeriodClose.FiscalYear");
        _unpostedTitle.Text = T("PeriodClose.UnpostedTitle");
        F2Ui.ApplyTexts(
            new List<(TextBlock Label, string Key)>(),
            _periodHeaders,
            new[] { _closePeriod, _reopenPeriod, _refresh, _close },
            T);
        F2Ui.ApplyTexts(
            new List<(TextBlock Label, string Key)>(),
            _unpostedHeaders,
            Array.Empty<Button>(),
            T);
        UpdateActionState();
    }

    private async Task RefreshAsync()
    {
        if (_service is null)
        {
            _status.Text = T("PeriodClose.ServiceUnavailable");
            return;
        }

        try
        {
            var selectedId = (_yearBox.SelectedItem as FiscalYearRow)?.Id;
            _loading = true;
            _years.Clear();
            _years.AddRange(await _service.GetFiscalYearsAsync(CurrentCompanyCode));
            _yearBox.ItemsSource = null;
            _yearBox.ItemsSource = _years;
            _yearBox.SelectedItem = _years.FirstOrDefault(x => x.Id == selectedId) ?? _years.LastOrDefault();
            _loading = false;
            await LoadPeriodsAsync();
        }
        catch (Exception ex)
        {
            _loading = false;
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task LoadPeriodsAsync()
    {
        if (_service is null || _yearBox.SelectedItem is not FiscalYearRow year)
            return;
        try
        {
            var selectedId = (_periodGrid.SelectedItem as FiscalPeriodRow)?.Id;
            _loading = true;
            _periods.Clear();
            _periods.AddRange(await _service.GetFiscalPeriodsAsync(CurrentCompanyCode, year.Id));
            _periodGrid.ItemsSource = null;
            _periodGrid.ItemsSource = _periods;
            _periodGrid.SelectedItem = _periods.FirstOrDefault(x => x.Id == selectedId) ?? _periods.FirstOrDefault();
            _loading = false;
            await LoadUnpostedAsync();
        }
        catch (Exception ex)
        {
            _loading = false;
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task LoadUnpostedAsync()
    {
        if (_service is null || _periodGrid.SelectedItem is not FiscalPeriodRow period)
        {
            _unposted.Clear();
            _unpostedGrid.ItemsSource = null;
            UpdateActionState();
            return;
        }

        try
        {
            _unposted.Clear();
            _unposted.AddRange(await _service.GetPeriodUnpostedItemsAsync(CurrentCompanyCode, period.Id));
            _unpostedGrid.ItemsSource = null;
            _unpostedGrid.ItemsSource = _unposted;
            _status.Text = FormatText("PeriodClose.StatusLine", _periods.Count, _unposted.Count);
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
        }
        UpdateActionState();
    }

    private async Task CloseSelectedPeriodAsync()
    {
        if (_service is null)
            return;
        if (_periodGrid.SelectedItem is not FiscalPeriodRow period)
        {
            MessageBox.Show(this, T("PeriodClose.SelectPeriod"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!AppHost.Permissions.Require(PermCat.System.PeriodClose, docKind: "PERIOD", docNo: period.PeriodName))
        {
            MessageBox.Show(this, T("PeriodClose.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (period.Status != "OPEN")
        {
            MessageBox.Show(this, T("PeriodClose.NotOpen"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!DlgSvc.ConfirmDestructive(this, FormatText("PeriodClose.ConfirmClose", period.PeriodName), Title))
            return;

        try
        {
            await _service.ClosePeriodAsync(CurrentCompanyCode, period.Id, CurrentUserId);
            MessageBox.Show(this, T("PeriodClose.ClosedOk"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await LoadPeriodsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            await LoadUnpostedAsync();
        }
    }

    private async Task ReopenSelectedPeriodAsync()
    {
        if (_service is null)
            return;
        if (_periodGrid.SelectedItem is not FiscalPeriodRow period)
        {
            MessageBox.Show(this, T("PeriodClose.SelectPeriod"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!AppHost.Permissions.Require(PermCat.System.PeriodReopen, docKind: "PERIOD", docNo: period.PeriodName))
        {
            MessageBox.Show(this, T("PeriodClose.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (period.Status != "CLOSED")
        {
            MessageBox.Show(this, T("PeriodClose.NotClosed"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var prompt = new PeriodReasonDialog("PeriodClose.ReopenReason") { Owner = this };
        if (prompt.ShowDialog() != true || string.IsNullOrWhiteSpace(prompt.Reason))
            return;
        if (!DlgSvc.ConfirmDestructive(this, FormatText("PeriodClose.ConfirmReopen", period.PeriodName), Title))
            return;

        try
        {
            await _service.ReopenPeriodAsync(CurrentCompanyCode, period.Id, CurrentUserId, prompt.Reason);
            MessageBox.Show(this, T("PeriodClose.ReopenedOk"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            await LoadPeriodsAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string FormatText(string key, params object?[] args) =>
        string.Format(CultureInfo.CurrentCulture, CompositeFormat.Parse(T(key)), args);

    private void UpdateActionState()
    {
        var period = _periodGrid.SelectedItem as FiscalPeriodRow;
        _closePeriod.IsEnabled = period?.Status == "OPEN" && AppHost.Permissions.Has(PermCat.System.PeriodClose);
        _reopenPeriod.IsEnabled = period?.Status == "CLOSED" && AppHost.Permissions.Has(PermCat.System.PeriodReopen);
    }

    private sealed class PeriodReasonDialog : BaseWin
    {
        private readonly TextBox _reason = new();
        private readonly Button _accept = new();
        private readonly Button _cancel = new();
        private string? _promptKey;
        public string Reason => _reason.Text.Trim();

        protected override void ApplyLocalizedText()
        {
            if (!string.IsNullOrWhiteSpace(_promptKey))
                Title = T(_promptKey);
            if (_accept is not null)
                _accept.Content = T("Common.Save");
            if (_cancel is not null)
                _cancel.Content = T("Common.Cancel");
        }

        public PeriodReasonDialog(string promptKey)
        {
            _promptKey = promptKey;
            Width = 440;
            Height = 190;
            MinWidth = 360;
            MinHeight = 170;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;

            var root = new DockPanel { Margin = new Thickness(12) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            _accept.MinWidth = 90;
            _accept.Margin = new Thickness(4);
            _cancel.MinWidth = 90;
            _cancel.Margin = new Thickness(4);
            _accept.Click += (_, _) =>
            {
                if (string.IsNullOrWhiteSpace(Reason))
                {
                    MessageBox.Show(this, T("PeriodClose.ReopenReason"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                DialogResult = true;
            };
            _cancel.Click += (_, _) => DialogResult = false;
            buttons.Children.Add(_accept);
            buttons.Children.Add(_cancel);
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);
            _reason.Height = 30;
            _reason.Margin = new Thickness(0, 8, 0, 8);
            root.Children.Add(_reason);
            Content = root;
            ApplyLocalizedText();
        }
    }
}
