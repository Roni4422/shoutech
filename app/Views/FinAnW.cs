using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Financial analysis window: ratios are
/// computed live and deterministically from the same RptQuery data the
/// standard reports use — trial balance (accounts table balances),
/// income statement (journal lines by account-code prefix: 1 assets,
/// 2 liabilities, 3 equity, 4 cost of sales, 5 revenue, 6 expenses) and
/// customer balances (receivables). Every ratio row shows its inputs, so
/// no number is a black box. This is deterministic analysis, labeled as
/// such — it is not a machine-learning model.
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
        public decimal? Numeric { get; set; }
        public bool IsPercent { get; set; }
    }

    private readonly List<RatioRow> _rows = new();
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly DatePicker _from = new();
    private readonly DatePicker _to = new();
    private readonly DataGrid _grid = new();
    private readonly TextBlock _note = new();
    private readonly TextBlock _statusBar = new();
    private readonly CheckBox _comparePrev = new();
    private readonly Button _previewButton = new();
    private readonly Button _printButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    public FinancialAnalysisWin()
    {
        Width = 1060;
        Height = 620;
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
        _from.SelectedDate = new DateTime(AppClock.Today.Year, 1, 1);
        _to.SelectedDate = AppClock.Today;
        await RefreshAsync();
    }

    protected override async void OnLanguageChanged() => await RefreshAsync();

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
        _previewButton.Click += (_, _) => XptServ.Preview(this, BuildExportModel());
        _printButton.Click += (_, _) => XptServ.Print(this, BuildExportModel());
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_previewButton, _printButton, _refreshButton, _closeButton));

        var content = new DockPanel();
        var filter = F2Ui.CreateFormGrid(3);
        filter.Margin = new Thickness(0, 0, 0, 8);
        F2Ui.AddField(_labels, filter, 0, 0, "FinAnalysis.From", _from);
        F2Ui.AddField(_labels, filter, 0, 1, "FinAnalysis.To", _to);
        _comparePrev.IsChecked = true;
        _comparePrev.Checked += async (_, _) => await RefreshAsync();
        _comparePrev.Unchecked += async (_, _) => await RefreshAsync();
        F2Ui.AddField(_labels, filter, 0, 2, "AcctAn.ComparePrev", _comparePrev);
        DockPanel.SetDock(filter, Dock.Top);
        content.Children.Add(filter);

        _note.TextWrapping = TextWrapping.Wrap;
        _note.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_note, Dock.Top);
        content.Children.Add(_note);

        F2Ui.ConfigureGrid(_grid);
        _grid.Columns.Add(F2Ui.TextCol(_headers, "AcctAn.Group", nameof(RatioRow.Category), 130));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Ratio", nameof(RatioRow.Ratio), 210));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Value", nameof(RatioRow.Value), 120, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "AcctAn.PrevValue", nameof(RatioRow.PrevValue), 130, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "AcctAn.Change", nameof(RatioRow.Change), 110, numeric: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "FinAnalysis.Inputs", nameof(RatioRow.Inputs), 520));
        content.Children.Add(_grid);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("FinAnalysis.Title");
        _note.Text = T("FinAnalysis.DeterministicNote");
        F2Ui.ApplyTexts(_labels, _headers, new[] { _previewButton, _printButton, _refreshButton, _closeButton }, T);
    }

    private async Task RefreshAsync()
    {
        try
        {
            var from = _from.SelectedDate ?? new DateTime(AppClock.Today.Year, 1, 1);
            var to = _to.SelectedDate ?? AppClock.Today;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var rows = await ComputeAsync(from, to, cts.Token);
            if (_comparePrev.IsChecked == true)
            {
                var days = Math.Max(1, (to.Date - from.Date).Days + 1);
                var prev = await ComputeAsync(from.AddDays(-days), from.AddDays(-1), cts.Token);
                for (var i = 0; i < rows.Count && i < prev.Count; i++)
                {
                    rows[i].PrevValue = prev[i].Value;
                    rows[i].Change = rows[i].Numeric is { } cur && prev[i].Numeric is { } old
                        ? (cur - old >= 0 ? "+" : "") + (rows[i].IsPercent
                            ? Percent(cur - old) : F2Ui.Fmt(cur - old))
                        : "n/a";
                }
            }
            _rows.Clear();
            _rows.AddRange(rows);
            _grid.ItemsSource = null;
            _grid.ItemsSource = _rows;
            _statusBar.Text = $"{from:yyyy-MM-dd} - {to:yyyy-MM-dd}";
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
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
            new() { Key = "Inputs", HeaderTextKey = "FinAnalysis.Inputs", Width = 520 },
        },
        Rows = _rows.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["Category"] = r.Category, ["Ratio"] = r.Ratio, ["Value"] = r.Value,
            ["PrevValue"] = r.PrevValue, ["Change"] = r.Change, ["Inputs"] = r.Inputs,
        }).ToList(),
        Rtl = FlowDirection == FlowDirection.RightToLeft,
        Translate = T,
    };

    /// <summary>Ratios grouped liquidity / solvency / profitability /
    /// efficiency (Odoo Executive Summary + standard ratio set, Man
    /// 2026-12-25), each with its inputs shown.</summary>
    private static async Task<List<RatioRow>> ComputeAsync(DateTime from, DateTime to, CancellationToken ct)
    {
        var trial = await RptQuery.TrialBalanceAsync(from, to, ct);
        var income = await RptQuery.IncomeStatementAsync(from, to, ct);
        var customers = await RptQuery.CustomerBalancesAsync(ct);
        var suppliers = await RptQuery.SupplierBalancesAsync(ct);

        decimal SumTrial(char prefix) => trial
            .Where(r => Code(r).StartsWith(prefix)).Sum(r => Dec(r, "Balance"));
        decimal SumIncome(char prefix) => income
            .Where(r => Code(r).StartsWith(prefix)).Sum(r => Dec(r, "Amount"));

        var assets = SumTrial('1');
        var liabilities = Math.Abs(SumTrial('2'));
        var equity = Math.Abs(SumTrial('3'));
        var revenue = SumIncome('5');
        var cogs = SumIncome('4');
        var otherExpenses = SumIncome('6');
        var receivables = customers.Sum(r => Math.Max(0m, Dec(r, "Balance")));
        var payables = suppliers.Sum(r => Math.Max(0m, Dec(r, "Balance")));
        var inventory = trial
            .Where(r => Code(r).StartsWith("13", StringComparison.Ordinal) ||
                        NameEn(r).Contains("invent", StringComparison.OrdinalIgnoreCase) ||
                        NameEn(r).Contains("stock", StringComparison.OrdinalIgnoreCase))
            .Sum(r => Dec(r, "Balance"));
        var cash = trial
            .Where(r => Code(r).StartsWith("11", StringComparison.Ordinal) ||
                        NameEn(r).Contains("cash", StringComparison.OrdinalIgnoreCase) ||
                        NameEn(r).Contains("bank", StringComparison.OrdinalIgnoreCase))
            .Sum(r => Dec(r, "Balance"));
        var periodDays = Math.Max(1, (to.Date - from.Date).Days + 1);
        var netIncome = revenue - cogs - otherExpenses;

        RatioRow Row(string cat, string ratio, decimal? value, bool pct, string inputs) => new()
        {
            Category = T(cat), Ratio = T(ratio), Numeric = value, IsPercent = pct,
            Value = value is null ? "n/a" : pct ? Percent(value.Value) : F2Ui.Fmt(value.Value),
            Inputs = inputs,
        };
        decimal? Div(decimal a, decimal b) => b == 0 ? null : a / b;

        return new List<RatioRow>
        {
            Row("AcctAn.Liquidity", "FinAnalysis.CurrentRatio", Div(assets, liabilities), false,
                $"{T("FinAnalysis.Assets")} (1*) = {F2Ui.Fmt(assets)}; {T("FinAnalysis.Liabilities")} (2*) = {F2Ui.Fmt(liabilities)}; {T("FinAnalysis.NoCurrentSplit")}"),
            Row("AcctAn.Liquidity", "AcctAn.QuickRatio", Div(cash + receivables, liabilities), false,
                $"{T("AcctAn.Cash")} = {F2Ui.Fmt(cash)}; {T("FinAnalysis.Receivables")} = {F2Ui.Fmt(receivables)}; {T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(liabilities)}"),
            Row("AcctAn.Liquidity", "AcctAn.CashRatio", Div(cash, liabilities), false,
                $"{T("AcctAn.Cash")} = {F2Ui.Fmt(cash)}; {T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(liabilities)}"),
            Row("AcctAn.Liquidity", "AcctAn.WorkingCapital", assets - liabilities, false,
                $"{T("FinAnalysis.Assets")} = {F2Ui.Fmt(assets)}; {T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(liabilities)}"),
            Row("AcctAn.Solvency", "FinAnalysis.DebtEquity", Div(liabilities, equity), false,
                $"{T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(liabilities)}; {T("FinAnalysis.Equity")} (3*) = {F2Ui.Fmt(equity)}"),
            Row("AcctAn.Solvency", "AcctAn.DebtRatio", Div(liabilities, assets), true,
                $"{T("FinAnalysis.Liabilities")} = {F2Ui.Fmt(liabilities)}; {T("FinAnalysis.Assets")} = {F2Ui.Fmt(assets)}"),
            Row("AcctAn.Profitability", "FinAnalysis.GrossMargin", Div(revenue - cogs, revenue), true,
                $"{T("FinAnalysis.Revenue")} (5*) = {F2Ui.Fmt(revenue)}; {T("FinAnalysis.Cogs")} (4*) = {F2Ui.Fmt(cogs)}"),
            Row("AcctAn.Profitability", "FinAnalysis.NetMargin", Div(netIncome, revenue), true,
                $"{T("FinAnalysis.NetIncome")} = {F2Ui.Fmt(netIncome)}; {T("FinAnalysis.Revenue")} = {F2Ui.Fmt(revenue)}; {T("FinAnalysis.OtherExpenses")} (6*) = {F2Ui.Fmt(otherExpenses)}"),
            Row("AcctAn.Profitability", "AcctAn.Roa", Div(netIncome, assets), true,
                $"{T("FinAnalysis.NetIncome")} = {F2Ui.Fmt(netIncome)}; {T("FinAnalysis.Assets")} = {F2Ui.Fmt(assets)}"),
            Row("AcctAn.Profitability", "AcctAn.Roe", Div(netIncome, equity), true,
                $"{T("FinAnalysis.NetIncome")} = {F2Ui.Fmt(netIncome)}; {T("FinAnalysis.Equity")} = {F2Ui.Fmt(equity)}"),
            Row("AcctAn.Efficiency", "FinAnalysis.ReceivablesDays",
                revenue == 0 ? null : receivables / revenue * periodDays, false,
                $"{T("FinAnalysis.Receivables")} = {F2Ui.Fmt(receivables)}; {T("FinAnalysis.Revenue")} = {F2Ui.Fmt(revenue)}; {T("FinAnalysis.PeriodDays")} = {periodDays}"),
            Row("AcctAn.Efficiency", "AcctAn.ReceivablesTurnover", Div(revenue, receivables), false,
                $"{T("FinAnalysis.Revenue")} = {F2Ui.Fmt(revenue)}; {T("FinAnalysis.Receivables")} = {F2Ui.Fmt(receivables)}"),
            Row("AcctAn.Efficiency", "AcctAn.PayablesDays",
                cogs == 0 ? null : payables / cogs * periodDays, false,
                $"{T("AcctAn.Payables")} = {F2Ui.Fmt(payables)}; {T("FinAnalysis.Cogs")} = {F2Ui.Fmt(cogs)}; {T("FinAnalysis.PeriodDays")} = {periodDays}"),
            Row("AcctAn.Efficiency", "FinAnalysis.InventoryTurnover", Div(cogs, inventory), false,
                $"{T("FinAnalysis.Cogs")} = {F2Ui.Fmt(cogs)}; {T("FinAnalysis.Inventory")} = {F2Ui.Fmt(inventory)}"),
        };
    }

    private static string Code(IReadOnlyDictionary<string, object?> row)
        => Convert.ToString(row.GetValueOrDefault("Code"), CultureInfo.InvariantCulture) ?? string.Empty;

    private static string NameEn(IReadOnlyDictionary<string, object?> row)
        => Convert.ToString(row.GetValueOrDefault("NameEn"), CultureInfo.InvariantCulture) ?? string.Empty;

    private static decimal Dec(IReadOnlyDictionary<string, object?> row, string key)
        => row.GetValueOrDefault(key) is { } v ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : 0m;

    private static string Percent(decimal value)
        => (value * 100m).ToString("N2", CultureInfo.CurrentCulture) + " %";
}
