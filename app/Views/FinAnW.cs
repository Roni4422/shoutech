using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using ShouTech.App.Services;
using ShouTech.App.Views.Reports;

namespace ShouTech.App.Views;

/// <summary>
/// Financial analysis window: ratios are
/// computed live and deterministically from the same RptQuery data the
/// standard reports use — trial balance and income statement classified
/// by account types and inherited system roles from the chart of accounts.
/// Inventory turnover uses the period opening/closing average. Receivables
/// days are withheld until historical average balances and credit-sales-only
/// totals can be queried. Current ratios require explicit
/// current-asset and current-liability roles. Every ratio row shows its inputs, so
/// no number is a black box. This is deterministic analysis, labeled as
/// such — it is not a machine-learning model.
/// </summary>
public sealed class FinancialAnalysisWin : BaseWin
{
    protected override string? ScheduleTintName => "Plum";
    public sealed class RatioRow
    {
        public string Ratio { get; set; } = string.Empty;
        public string Value { get; set; } = string.Empty;
        public string Inputs { get; set; } = string.Empty;
    }

    public sealed class CashFlowSummaryRow
    {
        public string Section { get; set; } = string.Empty;
        public decimal Amount { get; set; }
    }

    public sealed class AgingSummaryRow
    {
        public string Bucket { get; set; } = string.Empty;
        public decimal Receivables { get; set; }
        public decimal Payables { get; set; }
    }

    private readonly List<RatioRow> _rows = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DatePicker _from = new();
    private readonly DatePicker _to = new();
    private readonly DataGrid _grid = new();
    private readonly DataGrid _cashFlowGrid = new();
    private readonly DataGrid _agingGrid = new();
    private readonly WrapPanel _kpiPanel = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
    private readonly List<(TextBlock Value, string Key)> _metricValues = new();
    private readonly Canvas _trendCanvas = new() { Height = 156, MinWidth = 420, ClipToBounds = true, Background = Brushes.Transparent, FlowDirection = FlowDirection.LeftToRight };
    private readonly Canvas _cashFlowCanvas = new() { MinWidth = 260, ClipToBounds = true, Background = Brushes.Transparent, FlowDirection = FlowDirection.LeftToRight };
    private readonly Canvas _agingCanvas = new() { MinWidth = 260, ClipToBounds = true, Background = Brushes.Transparent, FlowDirection = FlowDirection.LeftToRight };
    private readonly TextBlock _trendTitle = new();
    private readonly TextBlock _cashFlowTitle = new();
    private readonly TextBlock _agingTitle = new();
    private IReadOnlyList<IReadOnlyDictionary<string, object?>> _trendRows = Array.Empty<IReadOnlyDictionary<string, object?>>();
    private readonly TextBlock _note = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();
    private bool _refreshing;

    public FinancialAnalysisWin()
    {
        Width = 1180;
        Height = 820;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.FinancialAnalysisView))
        {
            MessageBox.Show(this, T("FinAnalysis.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        _from.SelectedDate = new DateTime(DateTime.Today.Year, 1, 1);
        _to.SelectedDate = DateTime.Today;
        await RefreshAsync();
    }

    protected override async void OnLanguageChanged() => await RefreshAsync();

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_refreshButton, _closeButton));

        var content = new Grid();
        content.RowDefinitions.Add(new RowDefinition
        {
            Height = new GridLength(1, GridUnitType.Star),
            MinHeight = 50
        });
        content.RowDefinitions.Add(new RowDefinition
        {
            Height = new GridLength(2, GridUnitType.Star),
            MinHeight = 120
        });
        content.RowDefinitions.Add(new RowDefinition
        {
            Height = new GridLength(2, GridUnitType.Star),
            MinHeight = 70
        });
        var headerContent = new StackPanel();
        var filter = F2Ui.CreateFormGrid(2);
        filter.Margin = new Thickness(0, 0, 0, 8);
        F2Ui.AddField(_labels, filter, 0, 0, "FinAnalysis.From", _from);
        F2Ui.AddField(_labels, filter, 0, 1, "FinAnalysis.To", _to);
        DockPanel.SetDock(filter, Dock.Top);
        headerContent.Children.Add(filter);

        _note.TextWrapping = TextWrapping.Wrap;
        _note.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_note, Dock.Top);
        headerContent.Children.Add(_note);

        AddMetricCard("FinAnalysis.Revenue");
        AddMetricCard("FinAnalysis.GrossProfit");
        AddMetricCard("FinAnalysis.NetIncome");
        AddMetricCard("FinAnalysis.Receivables");
        AddMetricCard("FinAnalysis.Payables");
        AddMetricCard("FinAnalysis.CashFlowNet");
        DockPanel.SetDock(_kpiPanel, Dock.Top);
        headerContent.Children.Add(_kpiPanel);

        _trendTitle.FontSize = 11;
        _trendTitle.FontWeight = FontWeights.SemiBold;
        _trendTitle.ToolTip = CreateChartToolTip(T("FinAnalysis.SalesTrend"));
        _trendTitle.Margin = new Thickness(0, 0, 0, 4);
        _trendTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        var trendPanel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        trendPanel.Children.Add(_trendTitle);
        var trendFrame = new Border
        {
            Padding = new Thickness(8, 6, 8, 2),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = _trendCanvas
        };
        trendFrame.SetResourceReference(Border.BackgroundProperty, "ShellContentBackgroundBrush");
        trendFrame.SetResourceReference(Border.BorderBrushProperty, "ShellContentBorderBrush");
        trendPanel.Children.Add(trendFrame);
        _trendCanvas.SizeChanged += (_, _) => DrawSalesTrend();
        _cashFlowCanvas.SizeChanged += (_, _) => DrawCashFlowChart();
        _agingCanvas.SizeChanged += (_, _) => DrawAgingChart();
        DockPanel.SetDock(trendPanel, Dock.Top);
        headerContent.Children.Add(trendPanel);
        var headerScroll = new ScrollViewer
        {
            Content = headerContent,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(headerScroll, 0);
        content.Children.Add(headerScroll);

        F2Ui.ConfigureGrid(_grid);
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Ratio", nameof(RatioRow.Ratio), 210));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Value", nameof(RatioRow.Value), 120, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Inputs", nameof(RatioRow.Inputs), 640));
        _grid.MinHeight = 70;

        var analysisTables = new Grid { MinHeight = 130, Margin = new Thickness(0, 0, 0, 8) };
        analysisTables.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        analysisTables.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        F2Ui.ConfigureGrid(_cashFlowGrid);
        _cashFlowGrid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Section", nameof(CashFlowSummaryRow.Section), 180));
        _cashFlowGrid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Amount", nameof(CashFlowSummaryRow.Amount), 130, numeric: true));
        F2Ui.ConfigureGrid(_agingGrid);
        _agingGrid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.AgingBucket", nameof(AgingSummaryRow.Bucket), 100));
        _agingGrid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Receivables", nameof(AgingSummaryRow.Receivables), 100, numeric: true));
        _agingGrid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Payables", nameof(AgingSummaryRow.Payables), 100, numeric: true));
        _cashFlowGrid.MinHeight = 55;
        _agingGrid.MinHeight = 55;
        _cashFlowTitle.FontSize = 11;
        _cashFlowTitle.FontWeight = FontWeights.SemiBold;
        _cashFlowTitle.ToolTip = CreateChartToolTip(T("FinAnalysis.CashFlowAnalysis"));
        _cashFlowTitle.Margin = new Thickness(0, 0, 0, 2);
        _cashFlowTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _labels.Add((_cashFlowTitle, "FinAnalysis.CashFlowAnalysis"));
        _agingTitle.FontSize = 11;
        _agingTitle.FontWeight = FontWeights.SemiBold;
        _agingTitle.ToolTip = CreateChartToolTip(T("FinAnalysis.AgingComparison"));
        _agingTitle.Margin = new Thickness(0, 0, 0, 2);
        _agingTitle.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _labels.Add((_agingTitle, "FinAnalysis.AgingComparison"));
        var cashFlowPanel = new Grid { Margin = new Thickness(0, 0, 6, 0) };
        cashFlowPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        cashFlowPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        cashFlowPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 55 });
        Grid.SetRow(_cashFlowTitle, 0);
        Grid.SetRow(_cashFlowCanvas, 1);
        Grid.SetRow(_cashFlowGrid, 2);
        cashFlowPanel.Children.Add(_cashFlowTitle);
        cashFlowPanel.Children.Add(_cashFlowCanvas);
        cashFlowPanel.Children.Add(_cashFlowGrid);

        var agingPanel = new Grid { Margin = new Thickness(6, 0, 0, 0) };
        agingPanel.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        agingPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        agingPanel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 55 });
        Grid.SetRow(_agingTitle, 0);
        Grid.SetRow(_agingCanvas, 1);
        Grid.SetRow(_agingGrid, 2);
        agingPanel.Children.Add(_agingTitle);
        agingPanel.Children.Add(_agingCanvas);
        agingPanel.Children.Add(_agingGrid);

        Grid.SetColumn(agingPanel, 1);
        analysisTables.Children.Add(cashFlowPanel);
        analysisTables.Children.Add(agingPanel);
        Grid.SetRow(analysisTables, 1);
        content.Children.Add(analysisTables);
        Grid.SetRow(_grid, 2);
        content.Children.Add(_grid);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("FinAnalysis.Title");
        _note.Text = T("FinAnalysis.DeterministicNote") + " " + T("FinAnalysis.ReceivablesMetricUnavailable");
        _trendTitle.Text = T("FinAnalysis.SalesTrend");
        F2Ui.ApplyTexts(_labels, _headers, new[] { _refreshButton, _closeButton }, T);
    }

    private void AddMetricCard(string key)
    {
        var label = new TextBlock
        {
            FontSize = 11,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        _labels.Add((label, key));

        var value = new TextBlock
        {
            Text = "—",
            FontSize = 20,
            FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        value.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        _metricValues.Add((value, key));

        var cardContent = new StackPanel();
        cardContent.Children.Add(label);
        cardContent.Children.Add(value);
        var card = new Border
        {
            Width = 178,
            MinHeight = 62,
            Margin = new Thickness(0, 0, 8, 6),
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = new CornerRadius(5),
            BorderThickness = new Thickness(1),
            Child = cardContent
        };
        card.SetResourceReference(Border.BackgroundProperty, "ShellContentBackgroundBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "ShellContentBorderBrush");
        _kpiPanel.Children.Add(card);
    }

    private void SetMetric(string key, decimal value)
    {
        foreach (var metric in _metricValues)
            if (string.Equals(metric.Key, key, StringComparison.Ordinal))
                metric.Value.Text = F2Ui.Fmt(value);
    }

    private async Task RefreshAsync()
    {
        if (_refreshing)
            return;

        _refreshing = true;
        _refreshButton.IsEnabled = false;
        try
        {
            var from = _from.SelectedDate ?? new DateTime(DateTime.Today.Year, 1, 1);
            var to = _to.SelectedDate ?? DateTime.Today;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));

            var trial = await RptQuery.TrialBalanceAsync(from, to, cts.Token);
            var income = await RptQuery.IncomeStatementAsync(from, to, cts.Token);
            var balanceSheet = await RptQuery.BalanceSheetAsync(to, cts.Token);
            var statementTotals = RptQuery.CalculateIncomeStatementTotals(income);
            var hasCompleteProfitLossClassification =
                RptQuery.HasCompleteProfitAndLossClassification(statementTotals);
            var hasCompleteExpenseClassification =
                RptQuery.HasCompleteExpenseClassification(statementTotals);
            _note.Text = T("FinAnalysis.DeterministicNote") + " " + T("FinAnalysis.ReceivablesMetricUnavailable")
                + (hasCompleteProfitLossClassification ? string.Empty : " " + T("FinAnalysis.UnmappedProfitLossWarning"))
                + (hasCompleteExpenseClassification ? string.Empty : " " + T("FinAnalysis.UnmappedExpenseWarning"));
            _trendRows = await RptQuery.SalesByPeriodAsync(from, to, "Month", null, cts.Token);
            DrawSalesTrend();
            var receivablesRows = await RptQuery.PartyAgingAsync(true, to, cts.Token);
            var payablesRows = await RptQuery.PartyAgingAsync(false, to, cts.Token);
            var cashFlowRows = await RptQuery.CashFlowSectionsAsync(from, to, cts.Token);

            decimal SumField(IEnumerable<IReadOnlyDictionary<string, object?>> rows, string key)
                => rows.Sum(row => Dec(row, key));
            var receivables = SumField(receivablesRows, "Balance");
            var payables = SumField(payablesRows, "Balance");
            var cashFlowNet = SumField(cashFlowRows, "Amount");
            SetMetric("FinAnalysis.Revenue", statementTotals.Revenue);
            SetMetric("FinAnalysis.GrossProfit", statementTotals.GrossProfit);
            SetMetric("FinAnalysis.NetIncome", statementTotals.ProfitForPeriod);
            SetMetric("FinAnalysis.Receivables", receivables);
            SetMetric("FinAnalysis.Payables", payables);
            SetMetric("FinAnalysis.CashFlowNet", cashFlowNet);

            _cashFlowGrid.ItemsSource = cashFlowRows
                .GroupBy(row => Convert.ToString(row.GetValueOrDefault("Section"), CultureInfo.InvariantCulture) ?? string.Empty)
                .Select(group => new CashFlowSummaryRow
                {
                    Section = CashFlowSectionName(group.Key),
                    Amount = group.Sum(row => Dec(row, "Amount"))
                })
                .OrderBy(row => row.Section)
                .ToList();
            _agingGrid.ItemsSource = new[]
            {
                new AgingSummaryRow { Bucket = T("FinAnalysis.Aging0To30"), Receivables = SumField(receivablesRows, "Bucket0_30"), Payables = SumField(payablesRows, "Bucket0_30") },
                new AgingSummaryRow { Bucket = T("FinAnalysis.Aging31To60"), Receivables = SumField(receivablesRows, "Bucket31_60"), Payables = SumField(payablesRows, "Bucket31_60") },
                new AgingSummaryRow { Bucket = T("FinAnalysis.Aging61To90"), Receivables = SumField(receivablesRows, "Bucket61_90"), Payables = SumField(payablesRows, "Bucket61_90") },
                new AgingSummaryRow { Bucket = T("FinAnalysis.Aging90Plus"), Receivables = SumField(receivablesRows, "Bucket90Plus"), Payables = SumField(payablesRows, "Bucket90Plus") }
            };
            DrawCashFlowChart();
            DrawAgingChart();

            string AccountType(IReadOnlyDictionary<string, object?> row)
                => Convert.ToString(row.GetValueOrDefault("Type"), CultureInfo.InvariantCulture) ?? string.Empty;
            string SystemRole(IReadOnlyDictionary<string, object?> row)
                => Convert.ToString(row.GetValueOrDefault("SystemRole"), CultureInfo.InvariantCulture) ?? string.Empty;
            decimal SumTrialRole(string role) => trial
                .Where(r => string.Equals(SystemRole(r), role, StringComparison.Ordinal))
                .Sum(r => Dec(r, "Balance"));
            decimal SumBalanceSheetType(string type) => balanceSheet
                .Where(r => string.Equals(AccountType(r), type, StringComparison.OrdinalIgnoreCase))
                .Sum(r => Dec(r, "Amount"));

            // Include the Balance Sheet's current-earnings row in equity.
            // Trial Balance account-type totals alone omit unclosed P&L.
            var liabilities = SumBalanceSheetType("LIABILITY");
            var equity = SumBalanceSheetType("EQUITY");
            var revenue = statementTotals.Revenue;
            var cogs = statementTotals.CostOfSales;
            var otherExpenses = statementTotals.OperatingExpenses
                + statementTotals.InvestingExpenses
                + statementTotals.FinancingExpenses
                + statementTotals.IncomeTaxExpense;
            var inventoryOpening = trial
                .Where(r => string.Equals(SystemRole(r), "SYSTEM_CLASS_INVENTORY", StringComparison.Ordinal))
                .Sum(r => Dec(r, "Opening"));
            var inventoryClosing = SumTrialRole("SYSTEM_CLASS_INVENTORY");
            var averageInventory = (Math.Abs(inventoryOpening) + Math.Abs(inventoryClosing)) / 2m;
            var currentAssets = SumTrialRole("SYSTEM_CLASS_CURRENT_ASSETS") + SumTrialRole("SYSTEM_CLASS_CASH_EQUIVALENTS") + SumTrialRole("SYSTEM_CLASS_INVENTORY");
            var currentLiabilities = SumTrialRole("SYSTEM_CLASS_CURRENT_LIABILITIES");
            var hasCurrentAssets = trial.Any(r => SystemRole(r) is
                "SYSTEM_CLASS_CURRENT_ASSETS" or "SYSTEM_CLASS_CASH_EQUIVALENTS" or "SYSTEM_CLASS_INVENTORY");
            var hasCurrentLiabilities = trial.Any(r => SystemRole(r) == "SYSTEM_CLASS_CURRENT_LIABILITIES");
            var netIncome = statementTotals.ProfitForPeriod;

            _rows.Clear();
            _rows.Add(new RatioRow
            {
                Ratio = T("FinAnalysis.CurrentRatio"),
                Value = !hasCurrentAssets || !hasCurrentLiabilities || currentLiabilities == 0
                    ? "n/a" : F2Ui.Fmt(currentAssets / Math.Abs(currentLiabilities)),
                Inputs = $"{T("FinAnalysis.CurrentAssets")} = {F2Ui.Fmt(currentAssets)}; {T("FinAnalysis.CurrentLiabilities")} = {F2Ui.Fmt(currentLiabilities)}; {(hasCurrentAssets && hasCurrentLiabilities ? string.Empty : T("FinAnalysis.NoCurrentSplit"))}"
            });
            _rows.Add(new RatioRow
            {
                Ratio = T("FinAnalysis.DebtEquity"),
                Value = liabilities < 0m || equity <= 0m ? "n/a" : F2Ui.Fmt(liabilities / equity),
                Inputs = $"{T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(liabilities)}; {T("FinAnalysis.Equity")} (3*) = {F2Ui.Fmt(equity)}"
            });
            _rows.Add(new RatioRow
            {
                Ratio = T("FinAnalysis.GrossMargin"),
                Value = !hasCompleteProfitLossClassification || revenue == 0 ? "n/a" : Percent(statementTotals.GrossProfit / revenue),
                Inputs = $"{T("FinAnalysis.Revenue")} (5*) = {F2Ui.Fmt(revenue)}; {T("FinAnalysis.Cogs")} (4*) = {F2Ui.Fmt(cogs)}; {T("FinAnalysis.UnmappedRevenue")} = {F2Ui.Fmt(statementTotals.UnmappedRevenue)}; {T("FinAnalysis.UnmappedExpenses")} = {F2Ui.Fmt(statementTotals.UnmappedExpenses)}"
            });
            _rows.Add(new RatioRow
            {
                Ratio = T("FinAnalysis.NetMargin"),
                Value = !hasCompleteProfitLossClassification || revenue == 0 ? "n/a" : Percent(netIncome / revenue),
                Inputs = $"{T("FinAnalysis.NetIncome")} = {F2Ui.Fmt(netIncome)}; {T("FinAnalysis.Revenue")} = {F2Ui.Fmt(revenue)}; {T("FinAnalysis.OtherExpenses")} (6*) = {F2Ui.Fmt(otherExpenses)}; {T("FinAnalysis.UnmappedRevenue")} = {F2Ui.Fmt(statementTotals.UnmappedRevenue)}; {T("FinAnalysis.UnmappedExpenses")} = {F2Ui.Fmt(statementTotals.UnmappedExpenses)}"
            });
            _rows.Add(new RatioRow
            {
                Ratio = T("FinAnalysis.InventoryTurnover"),
                Value = !hasCompleteExpenseClassification || averageInventory == 0 ? "n/a" : F2Ui.Fmt(cogs / averageInventory),
                Inputs = $"{T("FinAnalysis.Cogs")} = {F2Ui.Fmt(cogs)}; {T("FinAnalysis.Inventory")} (average opening/closing) = {F2Ui.Fmt(averageInventory)}"
            });

            _grid.ItemsSource = null;
            _grid.ItemsSource = _rows;
            _statusBar.Text = $"{from:yyyy-MM-dd} - {to:yyyy-MM-dd}";
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
        finally
        {
            _refreshing = false;
            _refreshButton.IsEnabled = true;
        }
    }


    private static ToolTip CreateChartToolTip(params string[] lines)
    {
        var panel = new StackPanel { Margin = new Thickness(2) };
        foreach (var line in lines.Where(line => !string.IsNullOrWhiteSpace(line)))
        {
            var text = new TextBlock
            {
                Text = line,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 320,
                Margin = new Thickness(0, 1, 0, 1)
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            panel.Children.Add(text);
        }

        var border = new Border
        {
            Padding = new Thickness(8, 6, 8, 6),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Child = panel
        };
        border.SetResourceReference(Border.BackgroundProperty, "ShellContentBackgroundBrush");
        border.SetResourceReference(Border.BorderBrushProperty, "ShellContentBorderBrush");
        return new ToolTip { Content = border, FontSize = 11, Padding = new Thickness(2) };
    }

    private void DrawCashFlowChart()
    {
        _cashFlowCanvas.Children.Clear();
        var rows = (_cashFlowGrid.ItemsSource as IEnumerable<CashFlowSummaryRow>)?.ToArray()
            ?? Array.Empty<CashFlowSummaryRow>();
        var width = _cashFlowCanvas.ActualWidth;
        if (width < 80)
            return;
        _cashFlowCanvas.ToolTip = CreateChartToolTip(T("FinAnalysis.CashFlowHoverHint"));
        if (rows.Length == 0 || rows.All(row => row.Amount == 0m))
        {
            DrawEmptyChart(_cashFlowCanvas);
            return;
        }

        var maxAbs = Math.Max(1m, rows.Max(row => Math.Abs(row.Amount)));
        var slot = width / rows.Length;
        var barWidth = Math.Max(8, Math.Min(34, slot * 0.5));
        const double top = 8;
        const double bottom = 126;
        const double labelTop = 132;
        var zeroY = top + (bottom - top) / 2;
        var scale = (bottom - top) / 2 - 3;
        var baseline = new Line { X1 = 0, X2 = width, Y1 = zeroY, Y2 = zeroY, StrokeThickness = 1, Opacity = 0.55 };
        baseline.SetResourceReference(Shape.StrokeProperty, "TextTertiaryBrush");
        _cashFlowCanvas.Children.Add(baseline);

        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var height = Math.Max(1d, (double)(Math.Abs(row.Amount) / maxAbs) * scale);
            var bar = new Rectangle
            {
                Width = barWidth,
                Height = height,
                RadiusX = 2,
                RadiusY = 2,
                ToolTip = CreateChartToolTip(
                    row.Section,
                    $"{T("FinAnalysis.Amount")}: {F2Ui.Fmt(row.Amount)}",
                    row.Amount < 0m ? T("FinAnalysis.NegativeCashFlowHint") : T("FinAnalysis.PositiveCashFlowHint"),
                    T("FinAnalysis.CashFlowHoverHint")),
                Cursor = Cursors.Hand
            };
            bar.MouseLeftButtonUp += (_, _) => OpenCashFlowStatement();
            bar.SetResourceReference(Shape.FillProperty, row.Amount < 0m ? "ErrorBrush" : "PrimaryBrush");
            Canvas.SetLeft(bar, i * slot + (slot - barWidth) / 2);
            Canvas.SetTop(bar, row.Amount < 0m ? zeroY : zeroY - height);
            _cashFlowCanvas.Children.Add(bar);

            var label = new TextBlock
            {
                Text = row.Section,
                Width = slot,
                FontSize = 11,
                ToolTip = CreateChartToolTip(row.Section, T("FinAnalysis.CashFlowHoverHint")),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            Canvas.SetLeft(label, i * slot);
            Canvas.SetTop(label, labelTop);
            _cashFlowCanvas.Children.Add(label);
        }
    }

    private void DrawAgingChart()
    {
        _agingCanvas.Children.Clear();
        var rows = (_agingGrid.ItemsSource as IEnumerable<AgingSummaryRow>)?.ToArray()
            ?? Array.Empty<AgingSummaryRow>();
        var width = _agingCanvas.ActualWidth;
        if (width < 80)
            return;
        _agingCanvas.ToolTip = CreateChartToolTip(T("FinAnalysis.AgingHoverHint"));
        if (rows.Length == 0 || rows.All(row => row.Receivables == 0m && row.Payables == 0m))
        {
            DrawEmptyChart(_agingCanvas);
            return;
        }

        var maxAbs = Math.Max(1m, rows.Max(row => Math.Max(Math.Abs(row.Receivables), Math.Abs(row.Payables))));
        var slot = width / rows.Length;
        var barWidth = Math.Max(4, Math.Min(18, slot * 0.25));
        const double top = 8;
        const double bottom = 126;
        const double labelTop = 132;
        var zeroY = top + (bottom - top) / 2;
        var scale = (bottom - top) / 2 - 3;
        var baseline = new Line { X1 = 0, X2 = width, Y1 = zeroY, Y2 = zeroY, StrokeThickness = 1, Opacity = 0.55 };
        baseline.SetResourceReference(Shape.StrokeProperty, "TextTertiaryBrush");
        _agingCanvas.Children.Add(baseline);

        for (var i = 0; i < rows.Length; i++)
        {
            var row = rows[i];
            var x = i * slot + slot / 2;
            if (row.Receivables != 0m)
            {
                var arHeight = Math.Max(1d, (double)(Math.Abs(row.Receivables) / maxAbs) * scale);
                var ar = new Rectangle
                {
                    Width = barWidth,
                    Height = arHeight,
                    RadiusX = 2,
                    RadiusY = 2,
                    Cursor = Cursors.Hand,
                    ToolTip = CreateChartToolTip(
                        row.Bucket,
                        $"{T("FinAnalysis.Receivables")}: {F2Ui.Fmt(row.Receivables)}",
                        T("FinAnalysis.AgingHoverHint"))
                };
                ar.MouseLeftButtonUp += (_, _) => OpenAgingReport(customers: true);
                ar.SetResourceReference(Shape.FillProperty, "PrimaryBrush");
                Canvas.SetLeft(ar, x - barWidth - 1);
                Canvas.SetTop(ar, row.Receivables < 0m ? zeroY : zeroY - arHeight);
                _agingCanvas.Children.Add(ar);
            }

            if (row.Payables != 0m)
            {
                var apHeight = Math.Max(1d, (double)(Math.Abs(row.Payables) / maxAbs) * scale);
                var ap = new Rectangle
                {
                    Width = barWidth,
                    Height = apHeight,
                    RadiusX = 2,
                    RadiusY = 2,
                    Cursor = Cursors.Hand,
                    ToolTip = CreateChartToolTip(
                        row.Bucket,
                        $"{T("FinAnalysis.Payables")}: {F2Ui.Fmt(row.Payables)}",
                        T("FinAnalysis.AgingHoverHint"))
                };
                ap.MouseLeftButtonUp += (_, _) => OpenAgingReport(customers: false);
                ap.SetResourceReference(Shape.FillProperty, "TextSecondaryBrush");
                Canvas.SetLeft(ap, x + 1);
                Canvas.SetTop(ap, row.Payables < 0m ? zeroY : zeroY - apHeight);
                _agingCanvas.Children.Add(ap);
            }

            var label = new TextBlock
            {
                Text = row.Bucket,
                Width = slot,
                FontSize = 11,
                ToolTip = CreateChartToolTip(
                    row.Bucket,
                    $"{T("FinAnalysis.Receivables")}: {F2Ui.Fmt(row.Receivables)}",
                    $"{T("FinAnalysis.Payables")}: {F2Ui.Fmt(row.Payables)}",
                    T("FinAnalysis.AgingHoverHint")),
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            Canvas.SetLeft(label, i * slot);
            Canvas.SetTop(label, labelTop);
            _agingCanvas.Children.Add(label);
        }
    }

    private void OpenCashFlowStatement()
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.FinancialAnalysisView))
            return;
        new CashFlowWin { Owner = this }.Show();
    }

    private void OpenAgingReport(bool customers)
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.FinancialAnalysisView))
            return;

        var report = customers ? (Window)new CustAgingWin() : new SupAgingWin();
        report.Owner = this;
        report.Show();
    }

    private static void DrawEmptyChart(Canvas canvas)
    {
        var label = new TextBlock
        {
            Text = T("FinAnalysis.NoChartData"),
            Width = Math.Max(80, canvas.ActualWidth),
            TextAlignment = TextAlignment.Center,
            FontSize = 11
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
        Canvas.SetLeft(label, 0);
        Canvas.SetTop(label, Math.Max(4, canvas.ActualHeight / 2 - 8));
        canvas.Children.Add(label);
    }

    private static string CashFlowSectionName(string code)
    {
        var key = code.ToUpperInvariant() switch
        {
            "OPERATING" => "FinAnalysis.CashFlowOperating",
            "INVESTING" => "FinAnalysis.CashFlowInvesting",
            "FINANCING" => "FinAnalysis.CashFlowFinancing",
            _ => string.Empty
        };
        return string.IsNullOrEmpty(key) ? code : T(key);
    }

    private void DrawSalesTrend()
    {
        _trendCanvas.Children.Clear();
        var width = _trendCanvas.ActualWidth;
        if (width < 80)
            return;
        _trendCanvas.ToolTip = CreateChartToolTip(T("FinAnalysis.SalesHoverHint"));
        if (_trendRows.Count == 0)
        {
            DrawEmptyChart(_trendCanvas);
            return;
        }

        var values = _trendRows.Select(row => new
        {
            Period = Convert.ToString(row.GetValueOrDefault("Period"), CultureInfo.InvariantCulture) ?? string.Empty,
            Net = Dec(row, "Net")
        }).ToArray();
        if (values.Length == 0)
            return;

        const double top = 8;
        const double bottom = 126;
        const double labelTop = 132;
        var maxAbs = Math.Max(1m, values.Max(item => Math.Abs(item.Net)));
        var slot = width / values.Length;
        var barWidth = Math.Max(3, Math.Min(28, slot * 0.58));
        var zeroY = top + (bottom - top) / 2;
        var scaleHeight = (bottom - top) / 2 - 4;

        var zeroLine = new System.Windows.Shapes.Line
        {
            X1 = 0, X2 = width, Y1 = zeroY, Y2 = zeroY,
            StrokeThickness = 1,
            Opacity = 0.55
        };
        zeroLine.SetResourceReference(Shape.StrokeProperty, "TextTertiaryBrush");
        _trendCanvas.Children.Add(zeroLine);

        for (var i = 0; i < values.Length; i++)
        {
            var item = values[i];
            var magnitude = (double)(Math.Abs(item.Net) / maxAbs) * scaleHeight;
            var height = Math.Max(1, magnitude);
            var x = i * slot + (slot - barWidth) / 2;
            var y = item.Net >= 0 ? zeroY - height : zeroY;
            var bar = new Rectangle
            {
                Width = barWidth,
                Height = height,
                RadiusX = 1,
                RadiusY = 1,
                ToolTip = CreateChartToolTip(
                    item.Period,
                    $"{T("FinAnalysis.NetSalesValue")}: {F2Ui.Fmt(item.Net)}",
                    item.Net < 0m ? T("FinAnalysis.NegativeSalesHint") : T("FinAnalysis.PositiveSalesHint"),
                    T("FinAnalysis.SalesHoverHint"))
            };
            bar.SetResourceReference(Shape.FillProperty,
                item.Net >= 0 ? "PrimaryBrush" : "ErrorBrush");
            Canvas.SetLeft(bar, x);
            Canvas.SetTop(bar, y);
            _trendCanvas.Children.Add(bar);

            var label = new TextBlock
            {
                Text = item.Period.Length >= 7 ? item.Period.Substring(5, 2) : item.Period,
                FontSize = 11,
                ToolTip = CreateChartToolTip(
                    item.Period,
                    $"{T("FinAnalysis.NetSalesValue")}: {F2Ui.Fmt(item.Net)}",
                    T("FinAnalysis.SalesHoverHint")),
                Width = slot,
                TextAlignment = TextAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextTertiaryBrush");
            Canvas.SetLeft(label, i * slot);
            Canvas.SetTop(label, labelTop);
            _trendCanvas.Children.Add(label);
        }
    }

    private static decimal Dec(IReadOnlyDictionary<string, object?> row, string key)
        => row.GetValueOrDefault(key) is { } v ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : 0m;

    private static string Percent(decimal value)
        => (value * 100m).ToString("N2", CultureInfo.CurrentCulture) + " %";
}
