using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Financial analysis (issue 39): ratios computed live and
/// deterministically from the SAME FinalAccountsAsync data and
/// FinClass formula-to-account mapping as the final statements, so
/// every input ties to the balance sheet / P&amp;L under the same
/// scope filters (branch, cost center, currency, entry status).
/// Classification is account_type + account_role + system_role
/// only — the previous code-prefix rule (1 assets, 2 liabilities,
/// 3 equity, 4 COGS, 5 revenue, 6 expenses) and name guesses
/// ("cash"/"bank"/"stock" in the English name) put shipped-chart
/// revenue (3xx) in equity and rent (501) in revenue. A ratio
/// whose mapped source accounts do not exist shows n/a with the
/// missing classification named, never a guessed number
/// (Al-Ameen/Phenix mapped accounts; ERPNext/Odoo ratios from
/// mapped report rows; Dynamics financial reporting dimensions).
/// Read-only report: Preview / Print / Close (+ Refresh re-query),
/// export of exactly the shown rows from the grid menu.
/// Permission-gated on open, refresh, preview, print and export.
/// </summary>
public sealed class FinancialAnalysisWin : BaseWin
{
    protected override bool IsReportWindow => true;
    protected override string? ScheduleTintName => "Plum";
    public sealed class RatioRow
    {
        public string Category { get; set; } = string.Empty;
        public string Ratio { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public string PrevValue { get; set; } = string.Empty;
        public string Change { get; set; } = string.Empty;
        public string Inputs { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public decimal? Numeric { get; set; }
        public decimal? PreviousNumeric { get; set; }
        public bool IsPercent { get; set; }
    }

    private readonly List<RatioRow> _rows = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DatePicker _from = new();
    private readonly DatePicker _to = new();
    private readonly TextBox _branch = new();
    private readonly TextBox _costCenter = new();
    private readonly TextBox _currency = new();
    private readonly ComboBox _status = new();
    private readonly DataGrid _grid = new();
    private readonly TextBlock _note = new();
    private readonly TextBlock _statusBar = new();
    private readonly TextBlock _sourcesTitle = new();
    private readonly List<(Button Button, string Key)> _sourceButtons = new();
    private readonly CheckBox _comparePrev = new();
    private readonly Button _previewButton = new();
    private readonly Button _printButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();
    private readonly Canvas[] _chartCanvases = new Canvas[4];
    private readonly TextBlock[] _chartTitles = new TextBlock[4];
    private static readonly string[] ChartCategories =
    {
        "AcctAn.Liquidity", "AcctAn.Solvency",
        "AcctAn.Profitability", "AcctAn.Efficiency"
    };
    private static readonly string[][] ChartRatioKeys =
    {
        new[] { "FinAnalysis.CurrentRatio", "AcctAn.QuickRatio", "AcctAn.CashRatio" },
        new[] { "FinAnalysis.DebtEquity", "AcctAn.DebtRatio" },
        new[] { "FinAnalysis.GrossMargin", "FinAnalysis.NetMargin", "AcctAn.Roa", "AcctAn.Roe" },
        new[] { "FinAnalysis.ReceivablesDays", "AcctAn.PayablesDays", "FinAnalysis.InventoryDays" }
    };

    private static bool Allowed => AppHost.Permissions.Has(
        PermCat.Accounting.FinancialAnalysisView);

    public FinancialAnalysisWin()
    {
        Width = 1180;
        Height = 640;
        MinWidth = 660; // screen-fit cap 684x384
        MinHeight = 380;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!Allowed)
        {
            DlgSvc.Warning(this, T("FinAnalysis.PermissionDenied"), Title);
            Close();
            return;
        }
        _from.SelectedDate = new DateTime(AppClock.Today.Year, 1, 1);
        _to.SelectedDate = AppClock.Today;
        await RefreshAsync();
    }

    protected override async void OnLanguageChanged()
    {
        ApplyLocalizedText();
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        // Report buttons only: Preview / Print / Close (Man
        // 2026-12-25); Refresh stays as the re-query action.
        F2Ui.StyleButton(_previewButton, "Common.Preview");
        F2Ui.StyleButton(_printButton, "Common.Print");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _previewButton.Click += (_, _) =>
        {
            if (Allowed) XptServ.Preview(this, BuildExportModel());
        };
        _printButton.Click += (_, _) =>
        {
            if (Allowed) XptServ.Print(this, BuildExportModel());
        };
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_previewButton, _printButton,
            _refreshButton, _closeButton));

        var content = new DockPanel();
        // One flat report filter surface with three equal field pairs.
        // Period fields lead the reading order; no nested panels or cards.
        var filter = F2Ui.CreateFormGrid(3);
        filter.Margin = new Thickness(0, 0, 0, 4);
        F2Ui.AddField(_labels, filter, 0, 0, "FinAnalysis.From", _from);
        F2Ui.AddField(_labels, filter, 0, 1, "FinAnalysis.To", _to);
        _comparePrev.IsChecked = true;
        _comparePrev.Checked += async (_, _) => await RefreshAsync();
        _comparePrev.Unchecked += async (_, _) => await RefreshAsync();
        F2Ui.AddField(_labels, filter, 0, 2, "AcctAn.ComparePrev",
            _comparePrev);
        F2Ui.AddField(_labels, filter, 1, 0, "Reports.Final.Branch",
            _branch);
        F2Ui.AddField(_labels, filter, 1, 1, "Reports.Filter.CostCenter",
            _costCenter);
        F2Ui.AddField(_labels, filter, 1, 2, "Reports.Filter.Currency",
            _currency);
        foreach (var value in new[] { "Posted", "Draft", "Reversed", "All" })
            _status.Items.Add(new ComboBoxItem { Tag = value });
        _status.SelectedIndex = 0;
        F2Ui.AddField(_labels, filter, 2, 0, "Reports.Filter.Status",
            _status);
        var filterHost = new ScrollViewer
        {
            Content = filter,
            MaxHeight = 82,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent
        };
        DockPanel.SetDock(filterHost, Dock.Top);
        content.Children.Add(filterHost);
        foreach (var box in new[] { _branch, _costCenter, _currency })
            F2Ui.OnEnter(box, () => _ = RefreshAsync());

        _note.TextWrapping = TextWrapping.Wrap;
        _note.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_note, Dock.Top);
        content.Children.Add(_note);

        var dashboard = BuildFinancialDashboard();
        DockPanel.SetDock(dashboard, Dock.Top);
        content.Children.Add(dashboard);

        F2Ui.ConfigureGrid(_grid);
        _grid.IsReadOnly = true;
        _grid.Columns.Add(F2Ui.TextCol(_headers, "AcctAn.Group",
            nameof(RatioRow.Category), 130));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Ratio",
            nameof(RatioRow.Ratio), 210));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Value",
            nameof(RatioRow.Value), 120, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "AcctAn.PrevValue",
            nameof(RatioRow.PrevValue), 130, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "AcctAn.Change",
            nameof(RatioRow.Change), 110, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Inputs",
            nameof(RatioRow.Inputs), 560));
        // Filtered export: exactly the shown (scoped) rows.
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        var excel = new MenuItem();
        excel.Click += (_, _) =>
        {
            if (Allowed) XptServ.ExportExcel(this, BuildExportModel());
        };
        var csv = new MenuItem();
        var qayd = new MenuItem();
        qayd.Click += async (_, _) => await ExportQaydAsync();
        csv.Click += (_, _) =>
        {
            if (Allowed) XptServ.ExportCsv(this, BuildExportModel());
        };
        menu.Items.Add(excel);
        menu.Items.Add(csv);
        menu.Items.Add(qayd);
        menu.Opened += (_, _) =>
        {
            excel.Header = T("Export.Excel");
            csv.Header = T("Export.Csv");
            qayd.Header = T("FinAnalysis.QaydExport");
        };
        _grid.ContextMenu = menu;
        content.Children.Add(_grid);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("FinAnalysis.Title");
        _note.Text = T("FinAnalysis.DeterministicNote");
        F2Ui.ApplyTexts(_labels, _headers,
            new[] { _previewButton, _printButton, _refreshButton,
                    _closeButton }, T);
        _sourcesTitle.Text = T("FinAnalysis.Sources");
        foreach (var source in _sourceButtons)
            source.Button.Content = T(source.Key);
        for (var i = 0; i < _chartTitles.Length; i++)
            if (_chartTitles[i] is not null)
                _chartTitles[i].Text = T(ChartCategories[i]);
        DrawFinancialCharts();
        var keys = new[]
        {
            "Reports.DocStatusPosted", "Reports.DocStatusDraft",
            "Reports.Gl.Reversed", "Reports.Filter.All"
        };
        for (var i = 0; i < _status.Items.Count && i < keys.Length; i++)
            ((ComboBoxItem)_status.Items[i]).Content = T(keys[i]);
    }

    private string StatusValue()
        => (_status.SelectedItem as ComboBoxItem)?.Tag as string ?? "Posted";

    private async Task RefreshAsync()
    {
        if (!Allowed)
            return;
        try
        {
            var from = _from.SelectedDate
                ?? new DateTime(AppClock.Today.Year, 1, 1);
            var to = _to.SelectedDate ?? AppClock.Today;
            // Inverted period is rejected, never silently swapped
            // (issue 39, same contract as the trial balance).
            if (to.Date < from.Date)
                throw new InvalidOperationException(
                    T("FinAnalysis.PeriodInverted"));
            using var cts = new CancellationTokenSource(
                TimeSpan.FromSeconds(60));
            var flt = new FinalFlt(
                Branch: F2Ui.NullIfBlank(_branch.Text),
                CostCenter: F2Ui.NullIfBlank(_costCenter.Text),
                CostCenterChildren: true,
                Currency: F2Ui.NullIfBlank(_currency.Text),
                Status: StatusValue(),
                ComparePrevious: _comparePrev.IsChecked == true);
            var raw = await RptQuery.FinalAccountsAsync(from, to, flt,
                cts.Token);
            var days = Math.Max(1, (to.Date - from.Date).Days + 1);
            var rows = Compute(FinClass.Aggregate(raw), days);
            if (_comparePrev.IsChecked == true)
            {
                var prev = Compute(FinClass.Aggregate(raw, previous: true),
                    days);
                for (var i = 0; i < rows.Count && i < prev.Count; i++)
                {
                    rows[i].PrevValue = prev[i].Value;
                    rows[i].PreviousNumeric = prev[i].Numeric;
                    rows[i].Change = rows[i].Numeric is { } cur
                        && prev[i].Numeric is { } old
                        ? (cur - old >= 0 ? "+" : "") + (rows[i].IsPercent
                            ? Percent(cur - old) : F2Ui.Fmt(cur - old))
                        : "n/a";
                }
            }
            _rows.Clear();
            _rows.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _rows;
            DrawFinancialCharts();
            _statusBar.Text = $"{from:yyyy-MM-dd} - {to:yyyy-MM-dd}"
                + ScopeText();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private async Task ExportQaydAsync()
    {
        if (!Allowed) return;
        try
        {
            var from = _from.SelectedDate ?? new DateTime(AppClock.Today.Year, 1, 1);
            var to = _to.SelectedDate ?? AppClock.Today;
            if (to.Date < from.Date) (from, to) = (to, from);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var result = await RptQuery.QaydExportAsync(from, to, cts.Token);
            if (result.Issues.Count > 0)
            {
                DlgSvc.Warning(this, string.Join("\n", result.Issues),
                    T("FinAnalysis.QaydExport"));
                return;
            }
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "XBRL (*.xbrl)|*.xbrl|XML (*.xml)|*.xml",
                FileName = $"qayd-{to:yyyy}.xbrl"
            };
            if (dialog.ShowDialog(this) == true)
                await System.IO.File.WriteAllTextAsync(dialog.FileName, result.Xml);
        }
        catch (Exception ex) { ReportWindowError(ex); }
    }

    private string ScopeText()
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(_branch.Text))
            parts.Add($"{T("Reports.Final.Branch")}: {_branch.Text.Trim()}");
        if (!string.IsNullOrWhiteSpace(_costCenter.Text))
            parts.Add($"{T("Reports.Filter.CostCenter")}: "
                + _costCenter.Text.Trim());
        if (!string.IsNullOrWhiteSpace(_currency.Text))
            parts.Add($"{T("Reports.Filter.Currency")}: "
                + _currency.Text.Trim());
        parts.Add($"{T("Reports.Filter.Status")}: {StatusValue()}");
        return " | " + string.Join(" | ", parts);
    }

    private XptServ.ExportModel BuildExportModel() => new()
    {
        ReportKey = "Acc.FinancialAnalysis",
        Title = T("FinAnalysis.Title"),
        CompanyName = CurrentCompanyDisplay,
        GeneratedBy = CurrentUserDisplay,
        FilterSummary = _statusBar.Text,
        Columns = new RptCol[]
        {
            new() { Key = "Category", HeaderTextKey = "AcctAn.Group", Width = 130 },
            new() { Key = "Ratio", HeaderTextKey = "FinAnalysis.Ratio", Width = 210 },
            new() { Key = "Value", HeaderTextKey = "FinAnalysis.Value", Width = 120 },
            new() { Key = "PrevValue", HeaderTextKey = "AcctAn.PrevValue", Width = 130 },
            new() { Key = "Change", HeaderTextKey = "AcctAn.Change", Width = 110 },
            new() { Key = "Inputs", HeaderTextKey = "FinAnalysis.Inputs", Width = 560 },
        },
        Rows = _rows.Select(r => (IReadOnlyDictionary<string, object?>)
            new Dictionary<string, object?>
            {
                ["Category"] = r.Category, ["Ratio"] = r.Ratio,
                ["Value"] = r.Value, ["PrevValue"] = r.PrevValue,
                ["Change"] = r.Change, ["Inputs"] = r.Inputs,
            }).ToList(),
        Rtl = FlowDirection == FlowDirection.RightToLeft,
        Translate = T,
    };

    /// <summary>Ratios grouped liquidity / solvency / profitability /
    /// efficiency, each with its mapped inputs shown. Balance-sheet
    /// inputs are closing balances at To (previous column: closing
    /// at the previous period end); flow inputs are the period
    /// movement. Equity includes unclosed earnings, matching the
    /// balance sheet.</summary>
    private static List<RatioRow> Compute(FinAgg a, int periodDays)
    {
        RatioRow Row(string cat, string ratio, decimal? value, bool pct,
            string inputs) => new()
            {
                Category = T(cat), Key = ratio, Ratio = T(ratio), Numeric = value,
                IsPercent = pct,
                Value = value is null ? "n/a"
                    : pct ? Percent(value.Value) : F2Ui.Fmt(value.Value),
                Inputs = inputs,
            };
        static decimal? Div(decimal x, decimal y) => y == 0 ? null : x / y;
        string Missing(string role) =>
            $"{T("FinAnalysis.MissingClassification")}: {role}";
        var currentRatio = a.CurrentAssets is { } ca
            && a.CurrentLiabilities is { } cl ? Div(ca, cl) : null;

        return new List<RatioRow>
        {
            Row("AcctAn.Liquidity", "FinAnalysis.CurrentRatio",
                currentRatio, false,
                a.CurrentAssets is { } ca2 && a.CurrentLiabilities is { } cl2
                    ? $"{T("FinAnalysis.CurrentAssets")} = {F2Ui.Fmt(ca2)}; "
                      + $"{T("FinAnalysis.CurrentLiabilities")} = {F2Ui.Fmt(cl2)}"
                    : T("FinAnalysis.NoCurrentSplit")),
            Row("AcctAn.Liquidity", "AcctAn.QuickRatio",
                a.HasCash && a.HasReceivables
                    && a.CurrentLiabilities is { } ql
                    ? Div(a.Cash + a.Receivables, ql) : null, false,
                !a.HasCash ? Missing("CASH/BANK")
                    : !a.HasReceivables ? Missing("RECEIVABLE")
                    : a.CurrentLiabilities is null
                        ? T("FinAnalysis.NoCurrentSplit")
                        : $"{T("AcctAn.Cash")} = {F2Ui.Fmt(a.Cash)}; "
                          + $"{T("FinAnalysis.Receivables")} = {F2Ui.Fmt(a.Receivables)}; "
                          + $"{T("FinAnalysis.CurrentLiabilities")} = {F2Ui.Fmt(a.CurrentLiabilities.Value)}"),
            Row("AcctAn.Liquidity", "AcctAn.CashRatio",
                a.HasCash && a.CurrentLiabilities is { } kl
                    ? Div(a.Cash, kl) : null, false,
                !a.HasCash ? Missing("CASH/BANK")
                    : a.CurrentLiabilities is null
                        ? T("FinAnalysis.NoCurrentSplit")
                        : $"{T("AcctAn.Cash")} = {F2Ui.Fmt(a.Cash)}; "
                          + $"{T("FinAnalysis.CurrentLiabilities")} = {F2Ui.Fmt(a.CurrentLiabilities.Value)}"),
            Row("AcctAn.Liquidity", "AcctAn.WorkingCapital",
                a.CurrentAssets is { } wa && a.CurrentLiabilities is { } wl
                    ? wa - wl : null, false,
                a.CurrentAssets is { } wa2
                    && a.CurrentLiabilities is { } wl2
                    ? $"{T("FinAnalysis.CurrentAssets")} = {F2Ui.Fmt(wa2)}; "
                      + $"{T("FinAnalysis.CurrentLiabilities")} = {F2Ui.Fmt(wl2)}"
                    : T("FinAnalysis.NoCurrentSplit")),
            Row("AcctAn.Solvency", "FinAnalysis.DebtEquity",
                Div(a.Liabilities, a.Equity), false,
                $"{T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(a.Liabilities)}; "
                + $"{T("FinAnalysis.Equity")} = {F2Ui.Fmt(a.Equity)}"),
            Row("AcctAn.Solvency", "AcctAn.DebtRatio",
                Div(a.Liabilities, a.Assets), true,
                $"{T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(a.Liabilities)}; "
                + $"{T("FinAnalysis.Assets")} = {F2Ui.Fmt(a.Assets)}"),
            Row("AcctAn.Solvency", "FinAnalysis.BalanceCheck",
                a.BalanceCheck, false,
                $"{T("FinAnalysis.Assets")} = {F2Ui.Fmt(a.Assets)}; "
                + $"{T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(a.Liabilities)}; "
                + $"{T("FinAnalysis.Equity")} = {F2Ui.Fmt(a.Equity)}"),
            Row("AcctAn.Profitability", "FinAnalysis.GrossMargin",
                Div(a.GrossProfit, a.Sales), true,
                $"{T("FinAnalysis.Sales")} = {F2Ui.Fmt(a.Sales)}; "
                + $"{T("FinAnalysis.Cogs")} = {F2Ui.Fmt(a.CostOfSales)}"),
            Row("AcctAn.Profitability", "FinAnalysis.NetMargin",
                Div(a.NetIncome, a.Revenue), true,
                $"{T("FinAnalysis.NetIncome")} = {F2Ui.Fmt(a.NetIncome)}; "
                + $"{T("FinAnalysis.Revenue")} = {F2Ui.Fmt(a.Revenue)}; "
                + $"{T("FinAnalysis.OtherExpenses")} = {F2Ui.Fmt(a.OperatingExpenses + a.FinanceTax)}"),
            Row("AcctAn.Profitability", "AcctAn.Roa",
                Div(a.NetIncome, a.AvgAssets), true,
                $"{T("FinAnalysis.NetIncome")} = {F2Ui.Fmt(a.NetIncome)}; "
                + $"{T("FinAnalysis.AvgAssets")} = {F2Ui.Fmt(a.AvgAssets)}"),
            Row("AcctAn.Profitability", "AcctAn.Roe",
                Div(a.NetIncome, a.AvgEquity), true,
                $"{T("FinAnalysis.NetIncome")} = {F2Ui.Fmt(a.NetIncome)}; "
                + $"{T("FinAnalysis.AvgEquity")} = {F2Ui.Fmt(a.AvgEquity)}"),
            Row("AcctAn.Efficiency", "FinAnalysis.ReceivablesDays",
                a.HasReceivables && a.Sales != 0
                    ? a.AvgReceivables / a.Sales * periodDays : null, false,
                !a.HasReceivables ? Missing("RECEIVABLE")
                    : $"{T("FinAnalysis.Receivables")} = {F2Ui.Fmt(a.Receivables)}; "
                      + $"{T("FinAnalysis.Sales")} = {F2Ui.Fmt(a.Sales)}; "
                      + $"{T("FinAnalysis.PeriodDays")} = {periodDays}"),
            Row("AcctAn.Efficiency", "AcctAn.ReceivablesTurnover",
                a.HasReceivables ? Div(a.Sales, a.AvgReceivables) : null,
                false,
                !a.HasReceivables ? Missing("RECEIVABLE")
                    : $"{T("FinAnalysis.Sales")} = {F2Ui.Fmt(a.Sales)}; "
                      + $"{T("FinAnalysis.Receivables")} = {F2Ui.Fmt(a.Receivables)}"),
            Row("AcctAn.Efficiency", "AcctAn.PayablesDays",
                a.HasPayables && a.CostOfSales != 0
                    ? a.AvgPayables / a.CostOfSales * periodDays : null, false,
                !a.HasPayables ? Missing("PAYABLE")
                    : $"{T("AcctAn.Payables")} = {F2Ui.Fmt(a.Payables)}; "
                      + $"{T("FinAnalysis.Cogs")} = {F2Ui.Fmt(a.CostOfSales)}; "
                      + $"{T("FinAnalysis.PeriodDays")} = {periodDays}"),
            Row("AcctAn.Efficiency", "FinAnalysis.InventoryTurnover",
                a.HasInventory ? Div(a.CostOfSales, a.AvgInventory) : null,
                false,
                !a.HasInventory ? Missing("INVENTORY")
                    : $"{T("FinAnalysis.Cogs")} = {F2Ui.Fmt(a.CostOfSales)}; "
                      + $"{T("FinAnalysis.Inventory")} = {F2Ui.Fmt(a.Inventory)}"),
            Row("AcctAn.Efficiency", "FinAnalysis.InventoryDays",
                a.HasInventory && a.AvgInventory > 0 && a.CostOfSales != 0
                    ? a.AvgInventory / a.CostOfSales * periodDays : null,
                false,
                !a.HasInventory ? Missing("INVENTORY")
                    : $"{T("FinAnalysis.Inventory")} = {F2Ui.Fmt(a.Inventory)}; "
                      + $"{T("FinAnalysis.Cogs")} = {F2Ui.Fmt(a.CostOfSales)}; "
                      + $"{T("FinAnalysis.PeriodDays")} = {periodDays}"),
        };
    }

    private Grid BuildFinancialDashboard()
    {
        var host = new Grid
        {
            Height = 246,
            Margin = new Thickness(0, 0, 0, 8)
        };
        host.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(1, GridUnitType.Star) });
        host.ColumnDefinitions.Add(new ColumnDefinition
            { Width = new GridLength(210) });

        var charts = BuildFinancialCharts();
        var sources = BuildSourcePanel();
        var rtl = FlowDirection == FlowDirection.RightToLeft;
        Grid.SetColumn(charts, rtl ? 1 : 0);
        Grid.SetColumn(sources, rtl ? 0 : 1);
        host.Children.Add(charts);
        host.Children.Add(sources);
        return host;
    }

    private Border BuildSourcePanel()
    {
        var panel = new Border
        {
            Margin = new Thickness(3),
            Padding = new Thickness(7),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5)
        };
        panel.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        var stack = new StackPanel();
        _sourcesTitle.Text = T("FinAnalysis.Sources");
        _sourcesTitle.FontSize = 11;
        _sourcesTitle.FontWeight = FontWeights.SemiBold;
        _sourcesTitle.Margin = new Thickness(0, 0, 0, 4);
        _sourcesTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        stack.Children.Add(_sourcesTitle);

        void AddSource(string labelKey, string actionKey, bool report)
        {
            var button = new Button
            {
                MinHeight = 24,
                Margin = new Thickness(0, 1, 0, 1),
                Padding = new Thickness(5, 1, 5, 1)
            };
            F2Ui.StyleButton(button, labelKey);
            button.Height = 22;
            button.MinHeight = 22;
            button.MaxHeight = 22;
            button.Margin = new Thickness(0, 1, 0, 1);
            button.Padding = new Thickness(4, 0, 4, 0);
            button.Click += (_, _) =>
            {
                if (!Allowed)
                    return;
                if (report)
                    RptNav.TryHandle(actionKey, this);
                else
                    RibbonNav.TryHandle(actionKey, this);
            };
            _sourceButtons.Add((button, labelKey));
            stack.Children.Add(button);
        }

        AddSource("FinAnalysis.SourceSalesInvoices", "Invoices.SalesInvoiceList", true);
        AddSource("FinAnalysis.SourcePurchaseInvoices", "Invoices.PurchaseInvoiceList", true);
        AddSource("FinAnalysis.SourceCustomers", "Customers.CustomerBalance", true);
        AddSource("FinAnalysis.SourceSuppliers", "Suppliers.SupplierBalance", true);
        AddSource("FinAnalysis.SourceCash", "Bonds.CashJournal", false);
        AddSource("FinAnalysis.SourceBanks", "Banks.BankBalances", false);
        AddSource("FinAnalysis.SourceExpenses", "Accounts.IncomeStatement", true);
        AddSource("FinAnalysis.SourceAccountMovement", "Accounts.AccountMovementChart", false);

        panel.Child = stack;
        return panel;
    }

    private Grid BuildFinancialCharts()
    {
        var host = new Grid { Height = 246, Margin = new Thickness(0, 0, 0, 8) };
        host.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        host.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var currentBrush = System.Windows.Application.Current?.TryFindResource("AccentBrush") as Brush
            ?? Brushes.SteelBlue;
        var previousBrush = System.Windows.Application.Current?.TryFindResource("TextTertiaryBrush") as Brush
            ?? Brushes.Gray;
        var legend = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 4, 3)
        };
        legend.Children.Add(new Rectangle
        {
            Width = 9, Height = 9, Fill = currentBrush,
            Margin = new Thickness(4, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center
        });
        var currentLabel = new TextBlock
        {
            Text = T("FinAnalysis.CurrentPeriod"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        currentLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        legend.Children.Add(currentLabel);
        legend.Children.Add(new Rectangle
        {
            Width = 9, Height = 9, Fill = previousBrush,
            Margin = new Thickness(12, 0, 4, 0), VerticalAlignment = VerticalAlignment.Center
        });
        var previousLabel = new TextBlock
        {
            Text = T("AcctAn.PrevValue"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center
        };
        previousLabel.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        legend.Children.Add(previousLabel);
        Grid.SetRow(legend, 0);
        host.Children.Add(legend);

        var panels = new Grid();
        panels.RowDefinitions.Add(new RowDefinition());
        panels.RowDefinitions.Add(new RowDefinition());
        panels.ColumnDefinitions.Add(new ColumnDefinition());
        panels.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetRow(panels, 1);
        host.Children.Add(panels);

        for (var i = 0; i < 4; i++)
        {
            var index = i;
            var panel = new Border
            {
                Margin = new Thickness(3),
                Padding = new Thickness(7),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(5)
            };
            panel.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
            panel.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
            var body = new Grid();
            body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var title = new TextBlock
            {
                Text = T(ChartCategories[index]),
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 3)
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            _chartTitles[index] = title;
            body.Children.Add(title);
            var canvas = new Canvas { ClipToBounds = true, MinHeight = 72 };
            Grid.SetRow(canvas, 1);
            body.Children.Add(canvas);
            _chartCanvases[index] = canvas;
            canvas.SizeChanged += (_, _) => DrawFinancialChart(index);
            panel.Child = body;
            Grid.SetRow(panel, index / 2);
            Grid.SetColumn(panel, index % 2);
            panels.Children.Add(panel);
        }
        return host;
    }

    private void DrawFinancialCharts()
    {
        for (var i = 0; i < _chartCanvases.Length; i++)
            DrawFinancialChart(i);
    }

    private void DrawFinancialChart(int index)
    {
        if (index < 0 || index >= _chartCanvases.Length)
            return;
        var canvas = _chartCanvases[index];
        if (canvas is null || canvas.ActualWidth < 100 || canvas.ActualHeight < 40)
            return;
        canvas.Children.Clear();

        var keys = ChartRatioKeys[index];
        var rows = _rows.Where(row => keys.Contains(row.Key, StringComparer.Ordinal)
                && row.Numeric.HasValue)
            .ToList();
        if (rows.Count == 0)
        {
            var empty = new TextBlock
            {
                Text = T("Messages.NoData"),
                FontSize = 11,
                TextAlignment = TextAlignment.Center,
                Width = canvas.ActualWidth
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Canvas.SetTop(empty, Math.Max(4, canvas.ActualHeight / 2 - 8));
            canvas.Children.Add(empty);
            return;
        }

        var showPrevious = _comparePrev.IsChecked == true
            && rows.Any(row => row.PreviousNumeric.HasValue);
        var values = rows.SelectMany(row => showPrevious
                ? new[] { row.Numeric!.Value, row.PreviousNumeric ?? row.Numeric.Value }
                : new[] { row.Numeric!.Value })
            .ToList();
        var min = Math.Min(0m, values.Min());
        var max = Math.Max(0m, values.Max());
        if (max == min)
            max = min + 1m;

        const double labelWidth = 112;
        const double rightPadding = 8;
        var plotLeft = labelWidth;
        var plotWidth = Math.Max(20, canvas.ActualWidth - plotLeft - rightPadding);
        var baseline = plotLeft + (double)((0m - min) / (max - min)) * plotWidth;
        var currentBrush = System.Windows.Application.Current?.TryFindResource("AccentBrush") as Brush
            ?? Brushes.SteelBlue;
        var previousBrush = System.Windows.Application.Current?.TryFindResource("TextTertiaryBrush") as Brush
            ?? Brushes.Gray;
        var slot = Math.Max(17, (canvas.ActualHeight - 2) / rows.Count);

        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var y = 2 + i * slot;
            var label = new TextBlock
            {
                Text = row.Ratio,
                FontSize = 11,
                MaxWidth = labelWidth - 8,
                TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = row.Inputs
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            Canvas.SetLeft(label, 2);
            Canvas.SetTop(label, y + 2);
            canvas.Children.Add(label);

            void AddBar(decimal value, Brush brush, double top, string seriesName)
            {
                var end = plotLeft + (double)((value - min) / (max - min)) * plotWidth;
                var bar = new Rectangle
                {
                    Width = Math.Max(1, Math.Abs(end - baseline)),
                    Height = 5,
                    Fill = brush,
                    ToolTip = $"{row.Ratio} · {seriesName}: "
                        + (row.IsPercent ? Percent(value) : F2Ui.Fmt(value))
                        + Environment.NewLine + row.Inputs
                };
                Canvas.SetLeft(bar, Math.Min(baseline, end));
                Canvas.SetTop(bar, top);
                canvas.Children.Add(bar);
            }

            AddBar(row.Numeric!.Value, currentBrush, y + 2,
                T("FinAnalysis.CurrentPeriod"));
            if (showPrevious && row.PreviousNumeric is { } previous)
                AddBar(previous, previousBrush, y + 10, T("AcctAn.PrevValue"));
        }
    }

    private static string Percent(decimal value)
        => (value * 100m).ToString("N2", CultureInfo.CurrentCulture) + " %";
}
