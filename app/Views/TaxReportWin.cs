using System;
using System.Collections;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Tax transaction register and period summary. The report uses source
/// document dates and keeps currencies separate to avoid invalid totals.
/// </summary>
public sealed class TaxReportWin : BaseWin
{
    protected override bool IsReportWindow => true;
    protected override string? ScheduleTintName => "Vervain";
    private readonly DatePicker _from = new() { SelectedDate = new DateTime(AppClock.Today.Year, AppClock.Today.Month, 1) };
    private readonly DatePicker _to = new() { SelectedDate = AppClock.Today };
    private readonly DataGrid _grid = new() { AutoGenerateColumns = true, IsReadOnly = true, CanUserAddRows = false };
    private readonly DataGrid _registerGrid = new() { AutoGenerateColumns = true, IsReadOnly = true, CanUserAddRows = false };
    private readonly DataGrid _withholdingGrid = new() { AutoGenerateColumns = true, IsReadOnly = true, CanUserAddRows = false };
    private readonly TabControl _tabs = new();
    private readonly TabItem _summaryTab = new();
    private readonly TabItem _registerTab = new();
    private readonly TabItem _withholdingTab = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _totals = new();
    private readonly Button _refresh = new();
    private readonly Button _close = new();

    public TaxReportWin()
    {
        Title = T("TaxReport.Title");
        Width = 1100;
        Height = 680;
        // Screen-fit cap (verify_screenfit.py): <= 684x384. The tabbed
        // grids fill the remaining space and scroll internally; filters,
        // totals and the Close bar stay docked, always visible.
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("TaxReport.Title");
        _summaryTab.Header = T("TaxReport.SummaryTab");
        _registerTab.Header = T("TaxReport.RegisterTab");
        _withholdingTab.Header = T("TaxReport.WithholdingTab");
        if (Content is DependencyObject root)
            ApplyLocalizedNode(root);
        foreach (var column in _grid.Columns)
            if (!string.IsNullOrWhiteSpace(column.SortMemberPath))
                column.Header = T("TaxReport.Column." + column.SortMemberPath);
        foreach (var column in _registerGrid.Columns)
            if (!string.IsNullOrWhiteSpace(column.SortMemberPath))
                column.Header = T("TaxReport.RegisterColumn." + column.SortMemberPath);
        foreach (var column in _withholdingGrid.Columns)
            if (!string.IsNullOrWhiteSpace(column.SortMemberPath))
                column.Header = T("TaxReport.WithholdingColumn." + column.SortMemberPath);
        if (IsLoaded)
            RefreshReport();
    }

    private static void ApplyLocalizedNode(DependencyObject node)
    {
        if (node is TextBlock text && text.Tag is string textKey)
            text.Text = T(textKey);
        else if (node is Button button && button.Tag is string buttonKey)
            button.Content = T(buttonKey);

        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject dependency)
                ApplyLocalizedNode(dependency);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxReportView))
        {
            DlgSvc.Warning(this, T("TaxReport.PermissionDenied"), Title);
            Close();
            return;
        }
        RefreshReport();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        var filters = CreateFormGrid(2);
        filters.Margin = new Thickness(0, 0, 0, 8);
        _from.MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort;
        _to.MinWidth = ShouTech.App.Services.VisuId.FieldWidthShort;
        AddFormField(filters, 0, 0, "TaxReport.From", _from);
        AddFormField(filters, 0, 1, "TaxReport.To", _to);
        _refresh.Content = T("Common.Refresh");
        _refresh.Tag = "Common.Refresh";
        _refresh.MinWidth = 88;
        _refresh.Margin = new Thickness(0, 0, 8, 0);
        _refresh.Click += (_, _) => RefreshReport();
        // Enter in either date field runs the report (owner search rule).
        foreach (var picker in new[] { _from, _to })
            picker.PreviewKeyDown += (_, e) =>
            {
                if (e.Key is Key.Enter or Key.Return)
                {
                    e.Handled = true;
                    RefreshReport();
                }
            };
        var filterHost = new ScrollViewer
        {
            Content = filters,
            MaxHeight = 82,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        DockPanel.SetDock(filterHost, Dock.Top);
        root.Children.Add(filterHost);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 0, 0, 6);
        DockPanel.SetDock(_status, Dock.Top);
        root.Children.Add(_status);

        _totals.TextWrapping = TextWrapping.Wrap;
        _totals.Margin = new Thickness(0, 8, 0, 6);
        DockPanel.SetDock(_totals, Dock.Bottom);
        root.Children.Add(_totals);

        _close.Content = T("Common.Close");
        _close.Tag = "Common.Close";
        _close.MinWidth = 88;
        _close.Click += (_, _) => Close();
        // Basic actions together at the BOTTOM (layout rule), not
        // Refresh at the top and a full-width Close alone below.
        var actionBar = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 4, 0, 0)
        };
        FlowAlign.End(actionBar);
        actionBar.Children.Add(_refresh);
        actionBar.Children.Add(_close);
        DockPanel.SetDock(actionBar, Dock.Bottom);
        root.Children.Add(actionBar);

        _grid.AutoGeneratingColumn += (_, e) =>
            e.Column.Header = T("TaxReport.Column." + e.PropertyName);
        _registerGrid.AutoGeneratingColumn += (_, e) =>
            e.Column.Header = T("TaxReport.RegisterColumn." + e.PropertyName);
        _withholdingGrid.AutoGeneratingColumn += (_, e) =>
            e.Column.Header = T("TaxReport.WithholdingColumn." + e.PropertyName);

        _summaryTab.Header = T("TaxReport.SummaryTab");
        _summaryTab.Content = _grid;
        _registerTab.Header = T("TaxReport.RegisterTab");
        _registerTab.Content = _registerGrid;
        _withholdingTab.Header = T("TaxReport.WithholdingTab");
        _withholdingTab.Content = _withholdingGrid;
        _tabs.Items.Add(_summaryTab);
        _tabs.Items.Add(_registerTab);
        _tabs.Items.Add(_withholdingTab);
        root.Children.Add(_tabs);
        Content = root;
    }

    private void RefreshReport()
    {
        try
        {
            if (_from.SelectedDate is not DateTime from || _to.SelectedDate is not DateTime to)
                throw new InvalidOperationException(T("TaxReport.DateRequired"));
            var rows = TaxReportingSvc.LoadPeriod(from, to);
            _grid.ItemsSource = rows;
            _registerGrid.ItemsSource = TaxReportingSvc.LoadRegister(from, to);
            _withholdingGrid.ItemsSource = TaxReportingSvc.LoadWithholding(from, to);
            var settings = TaxSvc.LoadSettings();
            _status.Text = Tf("TaxReport.PeriodStatus", settings?.CountryCode ?? string.Empty,
                from.ToString("d", CultureInfo.CurrentCulture),
                to.ToString("d", CultureInfo.CurrentCulture),
                rows.Sum(x => x.TransactionCount),
                rows.Sum(x => x.DocumentCount));

            var currencyTotals = rows.GroupBy(x => x.CurrencyCode).Select(group =>
            {
                var output = group.Where(x => x.Direction == "OUTPUT").Sum(x => x.TaxAmount);
                var input = group.Where(x => x.Direction == "INPUT" && x.IsRecoverable).Sum(x => x.TaxAmount);
                var nonRecoverable = group.Where(x => x.Direction == "INPUT" && !x.IsRecoverable).Sum(x => x.TaxAmount);
                return Tf("TaxReport.CurrencyTotals",
                    group.Key, output, input, nonRecoverable, output - input);
            });
            _totals.Text = string.Join(Environment.NewLine, currencyTotals);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "TaxReportWin.RefreshReport");
            _status.Text = ex.Message;
            _grid.ItemsSource = Array.Empty<TaxReportingSvc.TaxPeriodRow>();
            _registerGrid.ItemsSource = Array.Empty<TaxReportingSvc.TaxRegisterRow>();
            _withholdingGrid.ItemsSource = Array.Empty<TaxReportingSvc.WithholdingRow>();
            _totals.Text = string.Empty;
        }
    }
}
