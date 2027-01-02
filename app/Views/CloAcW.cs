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
using ShouTech.App.Configuration;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views.Reports;

// ---- merged from cod/app/src/Views/Reports/AccBalWin.cs ----
/// <summary>
/// Account Balance report (Man 2026-12-25 rebuild): blank account
/// shows the balances of all accounts in the chart of accounts, a
/// named account shows its balance, and a parent account shows
/// its rolled-up balance plus every subordinate account under it.
/// First window fields: account name/code, from date to date
/// (default start of the period to today) and rich filters in
/// side-by-side sections like the other account reports.
/// </summary>
public sealed class AccBalWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string value, string key) => new(value, key);

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Fin.AccountBalance",
        TitleTextKey = "Reports.AccountBalance",
        Columns = new RptCol[]
        {
            new() { Key = "Code", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "Name", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 280 },
            new() { Key = "AccountType", HeaderTextKey = "Reports.CcRpt.AccountType", Type = RptColType.Text, Width = 110 },
            new() { Key = "ParentCode", HeaderTextKey = "Reports.Col.ParentAccount", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "AccountLevel", HeaderTextKey = "Reports.Col.Level", Type = RptColType.WholeNumber, Width = 70, VisibleByDefault = false },
            new() { Key = "Opening", HeaderTextKey = "Reports.Col.OpeningBalance", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Movement", HeaderTextKey = "Reports.Col.Movement", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.ClosingBalance", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "DebitBalance", HeaderTextKey = "Reports.Col.DebitBalance", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
            new() { Key = "CreditBalance", HeaderTextKey = "Reports.Col.CreditBalance", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
            new() { Key = "OwnBalance", HeaderTextKey = "Reports.Col.OwnBalance", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
            new() { Key = "LastMovement", HeaderTextKey = "Reports.Col.LastMovement", Type = RptColType.Date, Width = 110, VisibleByDefault = false },
            new() { Key = "EntryCount", HeaderTextKey = "Reports.Col.EntryCount", Type = RptColType.WholeNumber, Width = 90, VisibleByDefault = false },
            new() { Key = "IsPostable", HeaderTextKey = "Reports.Col.Postable", Type = RptColType.WholeNumber, Width = 90, VisibleByDefault = false },
            new() { Key = "IsActive", HeaderTextKey = "Reports.Col.Active", Type = RptColType.WholeNumber, Width = 80, VisibleByDefault = false },
        },
        Filters = new RptFlt[]
        {
            // Scope: blank account = every account in the chart.
            new() { Key = "Account", LabelTextKey = "Reports.AccBal.Account", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "IncludeChildren", LabelTextKey = "Reports.Gl.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "RollUpParents", LabelTextKey = "Reports.AccBal.RollUp", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "AccountType", LabelTextKey = "Reports.CcRpt.AccountType", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Scope",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("ASSET", "Reports.CcRpt.TypeAsset"), Choice("LIABILITY", "Reports.CcRpt.TypeLiability"), Choice("EQUITY", "Reports.CcRpt.TypeEquity"), Choice("REVENUE", "Reports.CcRpt.TypeRevenue"), Choice("EXPENSE", "Reports.CcRpt.TypeExpense") } },
            new() { Key = "Level", LabelTextKey = "Reports.Col.Level", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "OnlyActive", LabelTextKey = "Reports.AccBal.OnlyActive", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "PostableOnly", LabelTextKey = "Reports.AccBal.PostableOnly", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Supplier", LabelTextKey = "Reports.Filter.Supplier", Kind = RptFltKind.Supplier, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenterChildren", LabelTextKey = "Reports.CcRpt.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency, TabTextKey = "Reports.CcRpt.Scope" },
            // Period: from the start of the period to today by
            // default (Man 2026-12-25), from/to stacked by RptBase.
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Period",
                Choices = new[] { Choice("Posted", "Reports.DocStatusPosted"), Choice("Draft", "Reports.DocStatusDraft"), Choice("Reversed", "Reports.Gl.Reversed"), Choice("All", "Reports.Filter.All") } },
            // Values
            new() { Key = "Side", LabelTextKey = "Reports.AccBal.Side", Kind = RptFltKind.Choice, TabTextKey = "Reports.Section.Values",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("Debit", "Reports.Col.DebitBalance"), Choice("Credit", "Reports.Col.CreditBalance"), Choice("Zero", "Reports.AccBal.ZeroBalance") } },
            new() { Key = "MinAbsBalance", LabelTextKey = "Reports.CcRpt.MinAmount", Kind = RptFltKind.Number, TabTextKey = "Reports.Section.Values" },
            new() { Key = "ShowZero", LabelTextKey = "Reports.CcRpt.ShowZero", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Values" },
            // Display
            new() { Key = "SortBy", LabelTextKey = "Reports.AccBal.SortBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Code", "Reports.AccBal.SortCode"), Choice("Balance", "Reports.AccBal.SortBalance"), Choice("Name", "Reports.AccBal.SortName") } },
        }
    };

    private static bool Check(RptFltValues f, string key, bool fallback)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    private static decimal? Num(RptFltValues f, string key)
        => decimal.TryParse(f.GetString(key), NumberStyles.Any,
               CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string Text(IReadOnlyDictionary<string, object?> r, string key)
        => Convert.ToString(r.GetValueOrDefault(key),
               CultureInfo.InvariantCulture) ?? string.Empty;

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        // Account balances are trial-balance data (issue 39).
        if (DeniedIfNoPermission(
                PermCat.Accounting.TrialBalanceView,
                "Reports.PermissionDenied") is { } denied)
            return denied;
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var flt = new AccBalFlt(
            Account: filters.GetString("Account"),
            IncludeChildren: Check(filters, "IncludeChildren", true),
            RollUpParents: Check(filters, "RollUpParents", true),
            AccountType: filters.GetString("AccountType"),
            Level: Num(filters, "Level") is { } level ? (int)level : null,
            OnlyActive: Check(filters, "OnlyActive", false),
            PostableOnly: Check(filters, "PostableOnly", false),
            Customer: filters.GetString("Customer"),
            Supplier: filters.GetString("Supplier"),
            CostCenter: filters.GetString("CostCenter"),
            CostCenterChildren: Check(filters, "CostCenterChildren", true),
            Currency: filters.GetString("Currency"),
            Status: filters.GetString("Status") ?? "Posted",
            Side: filters.GetString("Side") ?? string.Empty,
            MinAbsBalance: Num(filters, "MinAbsBalance"),
            ShowZero: Check(filters, "ShowZero", true),
            SortBy: filters.GetString("SortBy") ?? "Code");
        var raw = await RptQuery.AccountBalancesAsync(from, to, flt, ct);
        var arabic = string.Equals(App.CurrentLanguageCode, "ar",
            StringComparison.OrdinalIgnoreCase);
        var minLevel = raw.Count == 0
            ? 1
            : raw.Min(r => (int)ToDec(r.GetValueOrDefault("AccountLevel")));
        var rows = raw.Select(r =>
        {
            var row = new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase);
            var name = !arabic && Text(r, "NameEn").Length > 0
                ? Text(r, "NameEn")
                : Text(r, "Name");
            // Tree indent: children sit under their parent.
            var depth = Math.Max(0,
                (int)ToDec(r.GetValueOrDefault("AccountLevel")) - minLevel);
            row["Name"] = new string(' ', depth * 3) + name;
            row["AccountType"] = Text(r, "AccountType") switch
            {
                "ASSET" => T("Reports.CcRpt.TypeAsset"),
                "LIABILITY" => T("Reports.CcRpt.TypeLiability"),
                "EQUITY" => T("Reports.CcRpt.TypeEquity"),
                "REVENUE" => T("Reports.CcRpt.TypeRevenue"),
                "EXPENSE" => T("Reports.CcRpt.TypeExpense"),
                var other => other
            };
            if (DateTime.TryParse(Text(r, "LastMovement"),
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var last))
                row["LastMovement"] = last;
            else
                row["LastMovement"] = null;
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();

        // Totals sum root rows only: a parent row already carries
        // its children, so summing every row would double count.
        var roots = rows
            .Where(r => ToDec(r.GetValueOrDefault("IsRoot")) == 1m)
            .ToList();
        var totals = new Dictionary<string, object?>
        {
            ["Code"] = string.Empty,
            ["Name"] = T("Reports.Totals"),
            ["Opening"] = roots.Sum(r => ToDec(r.GetValueOrDefault("Opening"))),
            ["Debit"] = roots.Sum(r => ToDec(r.GetValueOrDefault("Debit"))),
            ["Credit"] = roots.Sum(r => ToDec(r.GetValueOrDefault("Credit"))),
            ["Movement"] = roots.Sum(r => ToDec(r.GetValueOrDefault("Movement"))),
            ["Balance"] = roots.Sum(r => ToDec(r.GetValueOrDefault("Balance"))),
            // Leaf-split totals (Tot*): summing rolled parents'
            // net balances would net a credit child inside a
            // debit parent and break the trial-balance tie.
            ["DebitBalance"] = roots.Sum(r => ToDec(r.GetValueOrDefault("TotDebitBalance"))),
            ["CreditBalance"] = roots.Sum(r => ToDec(r.GetValueOrDefault("TotCreditBalance"))),
        };
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = totals
        };
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/AccCompareWin.cs ----
/// <summary>Two-period comparison of debit/credit/balance per account.</summary>
public sealed class AccCompareWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string v, string k) => new(v, k);
    private static bool On(RptFltValues f, string key, bool fb = false)
        => f.GetString(key) is { } v ? v == "1" : fb;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.AccountComparison",
        TitleTextKey = "Reports.AccountComparison",
        Columns = new RptCol[]
        {
            new() { Key = "AccountCode", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 220 },
            new() { Key = "AccountType", HeaderTextKey = "Reports.CcRpt.AccountType", Type = RptColType.Text, Width = 110 },
            new() { Key = "Debit1", HeaderTextKey = "Reports.Col.DebitP1", Type = RptColType.Money, Width = 110 },
            new() { Key = "Credit1", HeaderTextKey = "Reports.Col.CreditP1", Type = RptColType.Money, Width = 110 },
            new() { Key = "Balance1", HeaderTextKey = "Reports.Col.BalanceP1", Type = RptColType.Money, Width = 110 },
            new() { Key = "Debit2", HeaderTextKey = "Reports.Col.DebitP2", Type = RptColType.Money, Width = 110 },
            new() { Key = "Credit2", HeaderTextKey = "Reports.Col.CreditP2", Type = RptColType.Money, Width = 110 },
            new() { Key = "Balance2", HeaderTextKey = "Reports.Col.BalanceP2", Type = RptColType.Money, Width = 110 },
            new() { Key = "Diff", HeaderTextKey = "Reports.Col.Difference", Type = RptColType.Money, Width = 110 },
            new() { Key = "ChangePct", HeaderTextKey = "Reports.Col.ChangePct", Type = RptColType.Percent, Width = 100 },
            new() { Key = "ParentCode", HeaderTextKey = "Reports.Col.ParentAccount", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
        },
        // Two-period account comparison (Man 2026-12-25): both
        // periods stacked, account/type scope, changed-only and
        // minimum-difference, largest change first.
        Filters = new RptFlt[]
        {
            new() { Key = "Account", LabelTextKey = "Reports.Filter.AccountCode", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Type", LabelTextKey = "Reports.CcRpt.AccountType", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Scope",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("ASSET", "Reports.CcRpt.TypeAsset"),
                    Choice("LIABILITY", "Reports.CcRpt.TypeLiability"), Choice("EQUITY", "Reports.CcRpt.TypeEquity"),
                    Choice("REVENUE", "Reports.CcRpt.TypeRevenue"), Choice("EXPENSE", "Reports.CcRpt.TypeExpense") } },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "From2", LabelTextKey = "Reports.Filter.P2From", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year - 1, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To2", LabelTextKey = "Reports.Filter.P2To", Kind = RptFltKind.DateTo, DefaultValue = new DateTime(AppClock.Today.Year - 1, 12, 31), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "ChangedOnly", LabelTextKey = "AcctAn.ChangedOnly", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "MinDiff", LabelTextKey = "AcctAn.MinDiff", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "Sort", LabelTextKey = "AcctAn.SortBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Code", "AcctAn.SortCode"), Choice("Diff", "AcctAn.SortDiffDesc") } },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var from2 = filters.GetDateOr("From2", new DateTime(AppClock.Today.Year - 1, 1, 1));
        var to2 = filters.GetDateOr("To2", new DateTime(AppClock.Today.Year - 1, 12, 31));
        var raw = await RptQuery.AccountComparisonAsync(from, to, from2, to2, ct);
        var type = filters.GetString("Type") ?? "";
        var minDiff = RptWinUtil.Dec(filters.GetString("MinDiff"));
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var r in raw)
        {
            if (!RptWinUtil.Matches(r, filters.GetString("Account"), "AccountCode", "AccountName", "ParentCode")) continue;
            if (type.Length > 0 && Convert.ToString(r.GetValueOrDefault("AccountType"), CultureInfo.InvariantCulture) != type) continue;
            var b1 = RptWinUtil.Dec(r.GetValueOrDefault("Balance1"));
            var b2 = RptWinUtil.Dec(r.GetValueOrDefault("Balance2"));
            // Difference is period 1 minus period 2 (current minus
            // comparison), so growth reads positive.
            var diff = b1 - b2;
            if (On(filters, "ChangedOnly") && Math.Abs(diff) <= 0.0001m) continue;
            if (Math.Abs(diff) < minDiff) continue;
            rows.Add(new Dictionary<string, object?>
            {
                ["AccountCode"] = r.GetValueOrDefault("AccountCode"),
                ["AccountName"] = r.GetValueOrDefault("AccountName"),
                ["AccountType"] = r.GetValueOrDefault("AccountType"),
                ["Debit1"] = RptWinUtil.Dec(r.GetValueOrDefault("Debit1")),
                ["Credit1"] = RptWinUtil.Dec(r.GetValueOrDefault("Credit1")),
                ["Balance1"] = b1,
                ["Debit2"] = RptWinUtil.Dec(r.GetValueOrDefault("Debit2")),
                ["Credit2"] = RptWinUtil.Dec(r.GetValueOrDefault("Credit2")),
                ["Balance2"] = b2,
                ["Diff"] = diff,
                ["ChangePct"] = b2 == 0 ? 0m : diff / Math.Abs(b2),
                ["ParentCode"] = r.GetValueOrDefault("ParentCode"),
            });
        }
        if ((filters.GetString("Sort") ?? "Code") == "Diff")
            rows = rows.OrderByDescending(x => Math.Abs(RptWinUtil.Dec(x["Diff"]))).ToList();
        var def = BuildDefinition();
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "AccountName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/AccMoveChartWin.cs ----
/// <summary>
/// Account movement CHART (Man 2026-12-25): a graph, not a table,
/// like the item movement chart. It opens DIRECTLY — no preceding
/// options window and no report behind it — with its rich filters
/// integrated in the top section side by side (scope / period /
/// sources / series): account search by code or name with child
/// accounts gathered, account type, counter account, customer /
/// supplier party account, cost center with children, currency,
/// from/to stacked, year, period split day/week/month/quarter/
/// year, entry status, source-family checkboxes, chart type,
/// zero periods and zero-start, and many small series checkboxes
/// (debit, credit, net movement, running balance, cumulative
/// debit/credit, sales, sales returns, purchases, purchase
/// returns, vouchers, cheques, manual/other, entry count, average
/// entry). Checked series draw as grouped bars or lines above the
/// period table; opening + net = closing, reconciling to the
/// general ledger; options persist per user; print/export ride
/// the central report family. Researched: Al-Ameen account
/// movement, ERPNext General Ledger, Odoo journal-item graph —
/// function taken, ShouTech shape.
/// </summary>
public sealed class AccMoveChartWin : RptBase
{
    private readonly Canvas _chart = new() { ClipToBounds = true };
    private IReadOnlyList<IReadOnlyDictionary<string, object?>> _rows =
        Array.Empty<IReadOnlyDictionary<string, object?>>();
    private IReadOnlyList<(string Key, string LabelKey, Brush Brush)> _series =
        Array.Empty<(string, string, Brush)>();
    private bool _line;
    private static readonly string[] LineSuffix = { "LINE" };

    // Series catalogue: key = row column + filter key suffix.
    private static readonly (string Key, string LabelKey, string Hex, bool Default)[] Catalogue =
    {
        ("Debit", "Reports.Col.Debit", "#1565C0", true),
        ("Credit", "Reports.Col.Credit", "#C62828", true),
        ("Net", "Reports.AccChart.NetMovement", "#2E7D32", true),
        ("Balance", "Reports.Col.RunningBalance", "#37474F", true),
        ("CumDebit", "Reports.AccChart.CumDebit", "#42A5F5", false),
        ("CumCredit", "Reports.AccChart.CumCredit", "#EF5350", false),
        ("Sales", "Reports.Gl.SrcSales", "#558B2F", false),
        ("SalesReturns", "Reports.AccChart.SalesReturns", "#66BB6A", false),
        ("Purchases", "Reports.Gl.SrcPurchases", "#283593", false),
        ("PurchaseReturns", "Reports.AccChart.PurchaseReturns", "#5C6BC0", false),
        ("Vouchers", "Reports.AccChart.Vouchers", "#00838F", false),
        ("Cheques", "Reports.AccChart.Cheques", "#AD1457", false),
        ("Manual", "Reports.AccChart.Manual", "#6A1B9A", false),
        ("EntryCount", "Reports.Col.EntryCount", "#EF6C00", false),
        ("AvgEntry", "Reports.AccChart.AvgEntry", "#8E24AA", false),
    };

    private static HashSet<string> SavedSeries()
    {
        var saved = UsrPref.Load().AccMoveChartOptions;
        if (string.IsNullOrWhiteSpace(saved))
            return Catalogue.Where(c => c.Default).Select(c => c.Key)
                .ToHashSet(StringComparer.Ordinal);
        return saved.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Trim())
            .ToHashSet(StringComparer.Ordinal);
    }

    private static KeyValuePair<string, string> Choice(string value, string key) => new(value, key);

    private static bool Check(RptFltValues f, string key, bool fallback)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    protected override FrameworkElement? BuildChartPanel()
    {
        var host = new Border
        {
            Margin = new Thickness(0, 6, 0, 0),
            CornerRadius = new CornerRadius(6),
            BorderThickness = new Thickness(1),
            Child = _chart
        };
        host.SetResourceReference(Border.BackgroundProperty, "SurfaceBrush");
        host.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        _chart.SizeChanged += (_, _) => DrawChart();
        return host;
    }

    protected override void OnDataLoaded(RptData data)
    {
        _rows = data.Rows;
        DrawChart();
    }

    protected override RptDef BuildDefinition()
    {
        var saved = SavedSeries();
        var filters = new List<RptFlt>
        {
            // Scope
            new() { Key = "Account", LabelTextKey = "Reports.Filter.AccountCode", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "IncludeChildren", LabelTextKey = "Reports.Gl.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "AccountType", LabelTextKey = "Reports.CcRpt.AccountType", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Scope",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("ASSET", "Reports.CcRpt.TypeAsset"), Choice("LIABILITY", "Reports.CcRpt.TypeLiability"), Choice("EQUITY", "Reports.CcRpt.TypeEquity"), Choice("REVENUE", "Reports.CcRpt.TypeRevenue"), Choice("EXPENSE", "Reports.CcRpt.TypeExpense") } },
            new() { Key = "CounterAccount", LabelTextKey = "Reports.Col.CounterAccount", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Supplier", LabelTextKey = "Reports.Filter.Supplier", Kind = RptFltKind.Supplier, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenterChildren", LabelTextKey = "Reports.CcRpt.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency, TabTextKey = "Reports.CcRpt.Scope" },
            // Period (from/to stacked by RptBase)
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Year", LabelTextKey = "Reports.Filter.Year", Kind = RptFltKind.Text, DefaultValue = AppClock.Today.Year.ToString(CultureInfo.InvariantCulture), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Bucket", LabelTextKey = "Reports.AccChart.Bucket", Kind = RptFltKind.Choice, DefaultValue = "Month", TabTextKey = "Reports.CcRpt.Period",
                Choices = new[] { Choice("Day", "Reports.AccChart.Day"), Choice("Week", "Reports.AccChart.Week"), Choice("Month", "Reports.Col.Month"), Choice("Quarter", "Reports.AccChart.Quarter"), Choice("Year", "Reports.Filter.Year") } },
            new() { Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Choice, DefaultValue = "Posted", TabTextKey = "Reports.CcRpt.Period",
                Choices = new[] { Choice("Posted", "Reports.DocStatusPosted"), Choice("Draft", "Reports.DocStatusDraft"), Choice("Reversed", "Reports.Gl.Reversed"), Choice("All", "Reports.Filter.All") } },
            // Sources and chart shape
            new() { Key = "SrcSales", LabelTextKey = "Reports.Gl.SrcSales", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcPurchases", LabelTextKey = "Reports.Gl.SrcPurchases", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcVouchers", LabelTextKey = "Reports.Gl.SrcVouchers", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcCheques", LabelTextKey = "Reports.Gl.SrcCheques", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcManual", LabelTextKey = "Reports.Gl.SrcManual", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "ChartType", LabelTextKey = "Reports.Chart.Type", Kind = RptFltKind.Choice, TabTextKey = "Reports.Section.Sources",
                DefaultValue = UsrPref.Load().AccMoveChartOptions
                    .Contains("LINE", StringComparison.Ordinal) ? "LINE" : "BAR",
                Choices = new[] { Choice("BAR", "Analysis.BarChart"), Choice("LINE", "Analysis.LineChart") } },
            new() { Key = "ShowZeroPeriods", LabelTextKey = "Reports.AccChart.ShowZeroPeriods", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "ZeroStart", LabelTextKey = "Reports.Gl.ZeroStart", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.Section.Sources" },
        };
        // Many small check boxes: one per data series.
        foreach (var (key, labelKey, _, _) in Catalogue)
            filters.Add(new RptFlt
            {
                Key = "S" + key, LabelTextKey = labelKey,
                Kind = RptFltKind.Check, DefaultValue = saved.Contains(key),
                TabTextKey = "Reports.AccChart.Series"
            });
        return new RptDef
        {
            ReportKey = "Acc.AccountMovementChart",
            TitleTextKey = "Reports.AccountMovementChart",
            Columns = new RptCol[]
            {
                new() { Key = "Account", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 200 },
                new() { Key = "Period", HeaderTextKey = "Reports.Col.Period", Type = RptColType.Text, Width = 100 },
                new() { Key = "Opening", HeaderTextKey = "Reports.Col.OpeningBalance", Type = RptColType.Money, Width = 120, Format = "N2" },
                new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120, Format = "N2" },
                new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120, Format = "N2" },
                new() { Key = "Net", HeaderTextKey = "Reports.AccChart.NetMovement", Type = RptColType.Money, Width = 120, Format = "N2" },
                new() { Key = "Balance", HeaderTextKey = "Reports.Col.RunningBalance", Type = RptColType.Money, Width = 130, Format = "N2" },
                new() { Key = "CumDebit", HeaderTextKey = "Reports.AccChart.CumDebit", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
                new() { Key = "CumCredit", HeaderTextKey = "Reports.AccChart.CumCredit", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
                new() { Key = "Sales", HeaderTextKey = "Reports.Gl.SrcSales", Type = RptColType.Money, Width = 110, Format = "N2", VisibleByDefault = false },
                new() { Key = "SalesReturns", HeaderTextKey = "Reports.AccChart.SalesReturns", Type = RptColType.Money, Width = 110, Format = "N2", VisibleByDefault = false },
                new() { Key = "Purchases", HeaderTextKey = "Reports.Gl.SrcPurchases", Type = RptColType.Money, Width = 110, Format = "N2", VisibleByDefault = false },
                new() { Key = "PurchaseReturns", HeaderTextKey = "Reports.AccChart.PurchaseReturns", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
                new() { Key = "Vouchers", HeaderTextKey = "Reports.AccChart.Vouchers", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
                new() { Key = "Cheques", HeaderTextKey = "Reports.AccChart.Cheques", Type = RptColType.Money, Width = 100, Format = "N2", VisibleByDefault = false },
                new() { Key = "Manual", HeaderTextKey = "Reports.AccChart.Manual", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
                new() { Key = "EntryCount", HeaderTextKey = "Reports.Col.EntryCount", Type = RptColType.WholeNumber, Width = 90, VisibleByDefault = false },
                new() { Key = "AvgEntry", HeaderTextKey = "Reports.AccChart.AvgEntry", Type = RptColType.Money, Width = 110, Format = "N2", VisibleByDefault = false },
            },
            Filters = filters
        };
    }

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1)).Date;
        var to = filters.GetDateOr("To", AppClock.Today).Date;
        // A typed year with untouched dates means that whole year.
        var year = RptWinUtil.ParseInt(filters.GetString("Year"), 0);
        if (year is >= 2000 and <= 2100 && from.Year == AppClock.Today.Year
            && to == AppClock.Today && year != AppClock.Today.Year)
        {
            from = new DateTime(year, 1, 1);
            to = new DateTime(year, 12, 31);
        }
        if (to < from) (from, to) = (to, from);
        _line = string.Equals(filters.GetString("ChartType"), "LINE",
            StringComparison.Ordinal);
        var checkedSeries = Catalogue
            .Where(c => filters.GetString("S" + c.Key) != "0")
            .ToList();
        _series = checkedSeries
            .Select(c => (c.Key, c.LabelKey,
                (Brush)new SolidColorBrush(
                    (Color)ColorConverter.ConvertFromString(c.Hex))))
            .ToList();
        // Persist the options for the next opening.
        var prefs = UsrPref.Load();
        prefs.AccMoveChartOptions = string.Join(",",
            checkedSeries.Select(c => c.Key)
                .Concat(_line ? LineSuffix : Array.Empty<string>()));
        prefs.Save();

        var flt = new GlFlt(
            Account: filters.GetString("Account"),
            IncludeChildren: Check(filters, "IncludeChildren", true),
            AccountType: filters.GetString("AccountType"),
            CounterAccount: filters.GetString("CounterAccount"),
            Customer: filters.GetString("Customer"),
            Supplier: filters.GetString("Supplier"),
            CostCenter: filters.GetString("CostCenter"),
            CostCenterChildren: Check(filters, "CostCenterChildren", true),
            Currency: filters.GetString("Currency"),
            Status: filters.GetString("Status") ?? "Posted",
            SrcSales: Check(filters, "SrcSales", true),
            SrcPurchases: Check(filters, "SrcPurchases", true),
            SrcVouchers: Check(filters, "SrcVouchers", true),
            SrcCheques: Check(filters, "SrcCheques", true),
            SrcManual: Check(filters, "SrcManual", true),
            ZeroStart: Check(filters, "ZeroStart", false),
            Limit: 0);
        var raw = await RptQuery.AccountMovementChartAsync(from, to, flt, ct);
        var bucket = filters.GetString("Bucket") ?? "Month";
        var rows = BucketRows(raw, from, to, bucket,
            Check(filters, "ShowZeroPeriods", true), flt.ZeroStart,
            out var accountLabel, out var opening, out var closing);
        var def = BuildDefinition();
        var totals = RptWinUtil.SumTotals(rows, def.Columns,
            T("Reports.Totals"), "Period",
            "Opening", "Balance", "CumDebit", "CumCredit", "AvgEntry");
        if (totals is not null)
        {
            totals["Opening"] = opening;
            totals["Balance"] = closing;
        }
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = totals,
            StatusNote = Tf("Reports.AccChart.Note", accountLabel,
                opening.ToString("N2", CultureInfo.InvariantCulture),
                closing.ToString("N2", CultureInfo.InvariantCulture))
        };
    }

    private static List<IReadOnlyDictionary<string, object?>> BucketRows(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> raw,
        DateTime from, DateTime to, string bucket, bool showZero,
        bool zeroStart, out string accountLabel, out decimal opening,
        out decimal closing)
    {
        var arabic = string.Equals(App.CurrentLanguageCode, "ar",
            StringComparison.OrdinalIgnoreCase);
        string Text(IReadOnlyDictionary<string, object?> r, string key)
            => Convert.ToString(r.GetValueOrDefault(key),
                CultureInfo.InvariantCulture) ?? string.Empty;
        var accounts = raw
            .Select(r => (Code: Text(r, "AccountCode"),
                Name: arabic || Text(r, "AccountNameEn").Length == 0
                    ? Text(r, "AccountName") : Text(r, "AccountNameEn")))
            .Where(a => a.Code.Length > 0)
            .Distinct()
            .OrderBy(a => a.Code, StringComparer.Ordinal)
            .ToList();
        accountLabel = accounts.Count == 0
            ? T("Reports.AccChart.AllAccounts")
            : accounts.Count <= 3
                ? string.Join(", ", accounts.Select(a => $"{a.Code} {a.Name}".Trim()))
                : $"{accounts[0].Code} {accounts[0].Name} +{accounts.Count - 1}";

        opening = zeroStart ? 0m : raw
            .Where(r => Text(r, "Family") == "OPENING")
            .Sum(r => RptWinUtil.Dec(r.GetValueOrDefault("Debit"))
                      - RptWinUtil.Dec(r.GetValueOrDefault("Credit")));

        static DateTime BucketStart(DateTime date, string kind) => kind switch
        {
            "Day" => date.Date,
            // Weeks start Monday (ISO), like the benchmarks.
            "Week" => date.Date.AddDays(-(((int)date.DayOfWeek + 6) % 7)),
            "Quarter" => new DateTime(date.Year, ((date.Month - 1) / 3) * 3 + 1, 1),
            "Year" => new DateTime(date.Year, 1, 1),
            _ => new DateTime(date.Year, date.Month, 1)
        };
        static DateTime NextBucket(DateTime start, string kind) => kind switch
        {
            "Day" => start.AddDays(1),
            "Week" => start.AddDays(7),
            "Quarter" => start.AddMonths(3),
            "Year" => start.AddYears(1),
            _ => start.AddMonths(1)
        };
        static string BucketLabel(DateTime start, string kind) => kind switch
        {
            "Day" or "Week" => start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "Quarter" => start.ToString("yyyy", CultureInfo.InvariantCulture)
                         + "-Q" + ((start.Month - 1) / 3 + 1).ToString(CultureInfo.InvariantCulture),
            "Year" => start.ToString("yyyy", CultureInfo.InvariantCulture),
            _ => start.ToString("yyyy-MM", CultureInfo.InvariantCulture)
        };

        var moves = raw
            .Where(r => Text(r, "Family") != "OPENING")
            .Select(r => (
                Date: DateTime.TryParseExact(Text(r, "EntryDate"), "yyyy-MM-dd",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
                    ? d : from,
                Family: Text(r, "Family"),
                Debit: RptWinUtil.Dec(r.GetValueOrDefault("Debit")),
                Credit: RptWinUtil.Dec(r.GetValueOrDefault("Credit")),
                Entries: RptWinUtil.Dec(r.GetValueOrDefault("EntryCount"))))
            .ToList();

        var starts = new List<DateTime>();
        if (showZero)
        {
            for (var start = BucketStart(from, bucket); start <= to;
                 start = NextBucket(start, bucket))
                starts.Add(start);
        }
        else
        {
            starts = moves.Select(m => BucketStart(m.Date, bucket))
                .Distinct().OrderBy(d => d).ToList();
        }

        var rows = new List<IReadOnlyDictionary<string, object?>>();
        var balance = opening;
        decimal cumDebit = 0m, cumCredit = 0m;
        foreach (var start in starts)
        {
            var end = NextBucket(start, bucket);
            var inBucket = moves
                .Where(m => m.Date >= start && m.Date < end
                            && m.Date >= from && m.Date <= to)
                .ToList();
            var debit = inBucket.Sum(m => m.Debit);
            var credit = inBucket.Sum(m => m.Credit);
            var entries = inBucket.Sum(m => m.Entries);
            decimal FamilyNet(string family) => inBucket
                .Where(m => m.Family == family)
                .Sum(m => m.Debit - m.Credit);
            var rowOpening = balance;
            balance += debit - credit;
            cumDebit += debit;
            cumCredit += credit;
            rows.Add(new Dictionary<string, object?>
            {
                ["Account"] = accountLabel,
                ["Period"] = BucketLabel(start, bucket),
                ["Opening"] = rowOpening,
                ["Debit"] = debit,
                ["Credit"] = credit,
                ["Net"] = debit - credit,
                ["Balance"] = balance,
                ["CumDebit"] = cumDebit,
                ["CumCredit"] = cumCredit,
                ["Sales"] = FamilyNet("Sales"),
                ["SalesReturns"] = FamilyNet("SalesReturns"),
                ["Purchases"] = FamilyNet("Purchases"),
                ["PurchaseReturns"] = FamilyNet("PurchaseReturns"),
                ["Vouchers"] = FamilyNet("Vouchers"),
                ["Cheques"] = FamilyNet("Cheques"),
                ["Manual"] = FamilyNet("Manual"),
                ["EntryCount"] = entries,
                ["AvgEntry"] = entries > 0 ? (debit + credit) / entries : 0m,
            });
        }
        closing = balance;
        return rows;
    }

    private void DrawChart()
    {
        _chart.Children.Clear();
        var width = _chart.ActualWidth;
        var height = _chart.ActualHeight;
        if (width < 80 || height < 60)
            return;
        if (_rows.Count == 0 || _series.Count == 0)
        {
            var message = new TextBlock
            {
                Text = _rows.Count == 0
                    ? T("Messages.NoData")
                    : T("Reports.Chart.SelectSeries"),
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
                TextAlignment = TextAlignment.Center,
                MaxWidth = Math.Max(120, width - 32),
                Foreground = VisuId.ResolveBrushResource("TextBrush", "#263238")
            };
            Canvas.SetLeft(message, 16);
            Canvas.SetTop(message, Math.Max(24, height / 2 - 12));
            _chart.Children.Add(message);
            return;
        }

        const double padLeft = 64, padRight = 12, padBottom = 24;
        var legendAvailable = Math.Max(80, width - padLeft - padRight);
        var legendContentWidth = _series.Sum(s => 22 + T(s.LabelKey).Length * 7);
        var legendRows = Math.Max(1, (int)Math.Ceiling(legendContentWidth / legendAvailable));
        var padTop = 8 + legendRows * 18;
        var plotW = width - padLeft - padRight;
        var plotH = height - padTop - padBottom;
        decimal Value(IReadOnlyDictionary<string, object?> row, string key)
            => RptWinUtil.Dec(row.GetValueOrDefault(key));
        var values = _rows.SelectMany(r => _series.Select(s => Value(r, s.Key))).ToList();
        var max = Math.Max(0m, values.DefaultIfEmpty(0m).Max());
        var min = Math.Min(0m, values.DefaultIfEmpty(0m).Min());
        if (max == min) max = min + 1m;
        double Y(decimal v) => padTop + plotH
            - (double)((v - min) / (max - min)) * plotH;
        var axisBrush = VisuId.ResolveBrushResource("BorderBrush", "#B0BEC5");
        var textBrush = VisuId.ResolveBrushResource("TextBrush", "#263238");
        var zero = new Line
        {
            X1 = padLeft, X2 = padLeft + plotW,
            Y1 = Y(0m), Y2 = Y(0m),
            Stroke = axisBrush, StrokeThickness = 1
        };
        _chart.Children.Add(zero);

        void Label(string text, double x, double y, Brush brush,
            double size = 11, double maxWidth = double.PositiveInfinity)
        {
            var block = new TextBlock
            {
                Text = text,
                Foreground = brush,
                FontSize = VisuId.ResolveFontSize(size),
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxWidth = maxWidth
            };
            Canvas.SetLeft(block, x);
            Canvas.SetTop(block, y);
            _chart.Children.Add(block);
        }

        Label(max.ToString("N0", CultureInfo.InvariantCulture), 4, padTop - 6, textBrush);
        Label(min.ToString("N0", CultureInfo.InvariantCulture), 4, padTop + plotH - 8, textBrush);

        var legendX = padLeft;
        var legendY = 6d;
        foreach (var (_, labelKey, brush) in _series)
        {
            var label = T(labelKey);
            var labelWidth = 22 + label.Length * 7;
            if (legendX + labelWidth > width - 12 && legendX > padLeft)
            {
                legendX = padLeft;
                legendY += 18;
            }
            var swatch = new Rectangle { Width = 10, Height = 10, Fill = brush };
            Canvas.SetLeft(swatch, legendX);
            Canvas.SetTop(swatch, legendY);
            _chart.Children.Add(swatch);
            Label(label, legendX + 13, legendY - 2, textBrush);
            legendX += labelWidth;
        }

        var slotW = plotW / Math.Max(1, _rows.Count);
        var labelStep = Math.Max(1, (int)Math.Ceiling(68 / Math.Max(1, slotW)));
        for (var i = 0; i < _rows.Count; i += labelStep)
        {
            var period = Convert.ToString(_rows[i].GetValueOrDefault("Period"),
                CultureInfo.InvariantCulture) ?? string.Empty;
            Label(period, padLeft + slotW * i + 2,
                padTop + plotH + 4, textBrush, 11, Math.Max(28, slotW));
        }

        string PointTip(IReadOnlyDictionary<string, object?> row,
            (string Key, string LabelKey, Brush Brush) series)
        {
            var account = Convert.ToString(row.GetValueOrDefault("Account"),
                CultureInfo.CurrentCulture) ?? string.Empty;
            var period = Convert.ToString(row.GetValueOrDefault("Period"),
                CultureInfo.InvariantCulture) ?? string.Empty;
            var value = Value(row, series.Key).ToString("N2",
                CultureInfo.CurrentCulture);
            return $"{account} · {period} · {T(series.LabelKey)}: {value}";
        }

        if (_line)
        {
            foreach (var series in _series)
            {
                var points = _rows.Select((row, i) =>
                    new Point(padLeft + slotW * (i + 0.5), Y(Value(row, series.Key))))
                    .ToList();
                _chart.Children.Add(new Polyline
                {
                    Stroke = series.Brush,
                    StrokeThickness = 2,
                    Points = new PointCollection(points)
                });
                for (var i = 0; i < points.Count; i++)
                {
                    var dot = new Ellipse
                    {
                        Width = 8,
                        Height = 8,
                        Fill = series.Brush,
                        ToolTip = PointTip(_rows[i], series)
                    };
                    Canvas.SetLeft(dot, points[i].X - 4);
                    Canvas.SetTop(dot, points[i].Y - 4);
                    _chart.Children.Add(dot);
                }
            }
        }
        else
        {
            var barW = Math.Max(2, slotW * 0.8 / _series.Count);
            for (var i = 0; i < _rows.Count; i++)
                for (var j = 0; j < _series.Count; j++)
                {
                    var value = Value(_rows[i], _series[j].Key);
                    var top = Y(Math.Max(value, 0m));
                    var bottom = Y(Math.Min(value, 0m));
                    var bar = new Rectangle
                    {
                        Width = barW,
                        Height = Math.Max(1, bottom - top),
                        Fill = _series[j].Brush,
                        ToolTip = PointTip(_rows[i], _series[j])
                    };
                    Canvas.SetLeft(bar, padLeft + slotW * i + slotW * 0.1 + barW * j);
                    Canvas.SetTop(bar, top);
                    _chart.Children.Add(bar);
                }
        }
    }
}

// ---- merged from cod/app/src/Views/Reports/AccStmtWin.cs ----
/// <summary>
/// General ledger / account statement (Man 2026-12-25 rebuild):
/// the most important accounting report, opened directly with its
/// rich filters in the top section side by side like the warehouse
/// reports — scope (account with children/level, counter account,
/// customer/supplier, cost center with children, currency), period
/// and status, source families, values, display/grouping and
/// opening-balance checkboxes (Al-Ameen ledger + ERPNext General
/// Ledger + Odoo journal items, ShouTech shape). Rows carry the
/// counter account, party, cost center, original currency beside
/// base amounts, source document and audit fields; double-click
/// opens the source operation. Running balance is per account from
/// its opening balance; grouping by account/entry/month/cost
/// center aggregates the same lines.
/// </summary>
public sealed class AccStmtWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string value, string key) => new(value, key);

    private readonly string? _presetAccount;
    private readonly DateTime? _presetFrom;
    private readonly DateTime? _presetTo;
    private readonly string? _presetCostCenter;
    private readonly string? _presetCurrency;
    private readonly string? _presetStatus;

    public AccStmtWin() { }

    /// <summary>Drill-through preset (trial balance / final
    /// statement double-click): the ledger opens on the clicked
    /// account and period UNDER THE SAME cost-center, currency
    /// and entry-status scope, so its closing balance ties to
    /// the row that was clicked instead of the whole-company
    /// ledger.</summary>
    public AccStmtWin(string accountCode, DateTime from, DateTime to,
        string? costCenter = null, string? currency = null,
        string? status = null)
    {
        _presetAccount = accountCode;
        _presetFrom = from;
        _presetTo = to;
        _presetCostCenter = costCenter;
        _presetCurrency = currency;
        _presetStatus = status;
    }

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Fin.AccountStatement",
        TitleTextKey = "Reports.AccountStatement",
        Columns = new RptCol[]
        {
            new() { Key = "EntryDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "AccountCode", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 220 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 140 },
            new() { Key = "Description", HeaderTextKey = "Reports.Col.Description", Type = RptColType.Text, Width = 280 },
            new() { Key = "CounterAccount", HeaderTextKey = "Reports.Col.CounterAccount", Type = RptColType.Text, Width = 130 },
            new() { Key = "CostCenter", HeaderTextKey = "Reports.Col.CostCenter", Type = RptColType.Text, Width = 110 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.RunningBalance", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Opening", HeaderTextKey = "Reports.Col.OpeningBalance", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 180, VisibleByDefault = false },
            new() { Key = "SourceKind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 90, VisibleByDefault = false },
            new() { Key = "SourceDocNo", HeaderTextKey = "Reports.Col.OriginalDocNo", Type = RptColType.Text, Width = 130, VisibleByDefault = false },
            new() { Key = "Reference", HeaderTextKey = "Reports.Col.Reference", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "Note", HeaderTextKey = "Reports.Col.Note", Type = RptColType.Text, Width = 200, VisibleByDefault = false },
            new() { Key = "InvoiceRef", HeaderTextKey = "Reports.Col.InvoiceRef", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "CostCenterName", HeaderTextKey = "Reports.Col.CenterName", Type = RptColType.Text, Width = 160, VisibleByDefault = false },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 80, VisibleByDefault = false },
            new() { Key = "Rate", HeaderTextKey = "Reports.Col.Rate", Type = RptColType.FractionalNumber, Width = 90, Format = "N4", VisibleByDefault = false },
            new() { Key = "OrigDebit", HeaderTextKey = "Reports.Col.OrigDebit", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
            new() { Key = "OrigCredit", HeaderTextKey = "Reports.Col.OrigCredit", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
            new() { Key = "AccountType", HeaderTextKey = "Reports.CcRpt.AccountType", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "ParentCode", HeaderTextKey = "Reports.Col.ParentAccount", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "AccountLevel", HeaderTextKey = "Reports.Col.Level", Type = RptColType.WholeNumber, Width = 70, VisibleByDefault = false },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 100, VisibleByDefault = false },
            new() { Key = "AuditMark", HeaderTextKey = "Reports.Col.AuditMark", Type = RptColType.Text, Width = 90, VisibleByDefault = false },
            new() { Key = "CreatedBy", HeaderTextKey = "Reports.Col.CreatedBy", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "PostedBy", HeaderTextKey = "Reports.Col.PostedBy", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
        },
        Filters = new RptFlt[]
        {
            // Scope
            new() { Key = "Account", LabelTextKey = "Reports.Filter.AccountCode", Kind = RptFltKind.Text, DefaultValue = _presetAccount, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "IncludeChildren", LabelTextKey = "Reports.Gl.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "AccountType", LabelTextKey = "Reports.CcRpt.AccountType", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Scope",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("ASSET", "Reports.CcRpt.TypeAsset"), Choice("LIABILITY", "Reports.CcRpt.TypeLiability"), Choice("EQUITY", "Reports.CcRpt.TypeEquity"), Choice("REVENUE", "Reports.CcRpt.TypeRevenue"), Choice("EXPENSE", "Reports.CcRpt.TypeExpense") } },
            new() { Key = "Level", LabelTextKey = "Reports.Col.Level", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CounterAccount", LabelTextKey = "Reports.Col.CounterAccount", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Supplier", LabelTextKey = "Reports.Filter.Supplier", Kind = RptFltKind.Supplier, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter, DefaultValue = _presetCostCenter, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenterChildren", LabelTextKey = "Reports.CcRpt.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency, DefaultValue = _presetCurrency, TabTextKey = "Reports.CcRpt.Scope" },
            // Man 2026-12-25: no separate exchange-rate-differences
            // window — the ledger itself shows the recorded currency
            // differences (FX gain/loss accounts), account optional.
            new() { Key = "FxOnly", LabelTextKey = "Reports.Filter.CurrencyDifferencesOnly", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Scope" },
            // Period and status (from/to stacked by RptBase)
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = _presetFrom ?? new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = _presetTo ?? AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Choice, DefaultValue = _presetStatus, TabTextKey = "Reports.CcRpt.Period",
                Choices = new[] { Choice("Posted", "Reports.DocStatusPosted"), Choice("Draft", "Reports.DocStatusDraft"), Choice("Reversed", "Reports.Gl.Reversed"), Choice("All", "Reports.Filter.All") } },
            new() { Key = "CreatedBy", LabelTextKey = "Reports.Col.CreatedBy", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Period" },
            // Sources
            new() { Key = "DocNo", LabelTextKey = "Reports.Col.DocNo", Kind = RptFltKind.Text, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcSales", LabelTextKey = "Reports.Gl.SrcSales", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcPurchases", LabelTextKey = "Reports.Gl.SrcPurchases", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcVouchers", LabelTextKey = "Reports.Gl.SrcVouchers", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcCheques", LabelTextKey = "Reports.Gl.SrcCheques", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcManual", LabelTextKey = "Reports.Gl.SrcManual", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            // Values (from/to stacked by RptBase)
            new() { Key = "AmountFrom", LabelTextKey = "Reports.Gl.AmountFrom", Kind = RptFltKind.Number, TabTextKey = "Reports.Section.Values" },
            new() { Key = "AmountTo", LabelTextKey = "Reports.Gl.AmountTo", Kind = RptFltKind.Number, TabTextKey = "Reports.Section.Values" },
            new() { Key = "Side", LabelTextKey = "Reports.Gl.Side", Kind = RptFltKind.Choice, TabTextKey = "Reports.Section.Values",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("Debit", "Reports.Col.Debit"), Choice("Credit", "Reports.Col.Credit") } },
            // Display and grouping
            new() { Key = "GroupBy", LabelTextKey = "Reports.CcRpt.GroupBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Detail", "Reports.Gl.ByDetail"), Choice("Account", "Reports.CcRpt.ByAccount"), Choice("Entry", "Reports.Gl.ByEntry"), Choice("Month", "Reports.Gl.ByMonth"), Choice("CostCenter", "Reports.CcRpt.ByCenter") } },
            new() { Key = "ShowOpening", LabelTextKey = "Reports.Gl.ShowOpening", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "ZeroStart", LabelTextKey = "Reports.Gl.ZeroStart", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "CombineSameEntry", LabelTextKey = "Reports.Gl.CombineSameEntry", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "ShowZeroLines", LabelTextKey = "Reports.Gl.ShowZeroLines", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "Limit", LabelTextKey = "Reports.Filter.Limit", Kind = RptFltKind.Number, DefaultValue = "5000", TabTextKey = "Reports.CcRpt.Display" },
        }
    };

    private static bool Check(RptFltValues f, string key, bool fallback)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    private static decimal? Num(RptFltValues f, string key)
        => decimal.TryParse(f.GetString(key), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string Text(IReadOnlyDictionary<string, object?> r, string key)
        => Convert.ToString(r.GetValueOrDefault(key), CultureInfo.InvariantCulture) ?? string.Empty;

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        // General ledger / account statement gate (issue 39).
        if (DeniedIfNoPermission(
                PermCat.Accounting.LedgerView,
                "Reports.PermissionDenied") is { } denied)
            return denied;
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var limit = (int)(Num(filters, "Limit") ?? 5000m);
        var flt = new GlFlt(
            Account: filters.GetString("Account"),
            IncludeChildren: Check(filters, "IncludeChildren", true),
            AccountType: filters.GetString("AccountType"),
            Level: Num(filters, "Level") is { } level ? (int)level : null,
            CounterAccount: filters.GetString("CounterAccount"),
            Customer: filters.GetString("Customer"),
            Supplier: filters.GetString("Supplier"),
            CostCenter: filters.GetString("CostCenter"),
            CostCenterChildren: Check(filters, "CostCenterChildren", true),
            Currency: filters.GetString("Currency"),
            DocNo: filters.GetString("DocNo"),
            Status: filters.GetString("Status") ?? "Posted",
            Side: filters.GetString("Side") ?? string.Empty,
            AmountFrom: Num(filters, "AmountFrom"),
            AmountTo: Num(filters, "AmountTo"),
            CreatedBy: filters.GetString("CreatedBy"),
            SrcSales: Check(filters, "SrcSales", true),
            SrcPurchases: Check(filters, "SrcPurchases", true),
            SrcVouchers: Check(filters, "SrcVouchers", true),
            SrcCheques: Check(filters, "SrcCheques", true),
            SrcManual: Check(filters, "SrcManual", true),
            ShowOpening: Check(filters, "ShowOpening", true),
            ZeroStart: Check(filters, "ZeroStart", false),
            CombineSameEntry: Check(filters, "CombineSameEntry", false),
            ShowZeroLines: Check(filters, "ShowZeroLines", false),
            FxOnly: Check(filters, "FxOnly", false),
            GroupBy: filters.GetString("GroupBy") ?? "Detail",
            Limit: limit);
        var raw = await RptQuery.GeneralLedgerAsync(from, to, flt, ct);
        var truncated = limit > 0 && raw.Count > limit;
        var lines = (truncated ? raw.Take(limit) : raw).ToList();
        var arabic = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);

        Dictionary<string, object?> Map(IReadOnlyDictionary<string, object?> r)
        {
            var row = new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase);
            if (!arabic && !string.IsNullOrWhiteSpace(Text(r, "AccountNameEn")))
                row["AccountName"] = Text(r, "AccountNameEn");
            row["Status"] = Text(r, "Status") switch
            {
                "Draft" => T("Reports.DocStatusDraft"),
                "Reversed" => T("Reports.Gl.Reversed"),
                "Posted" => T("Reports.DocStatusPosted"),
                var other => other
            };
            // Double-click opens the source operation (DocOpen):
            // source kind/id when the entry came from a document,
            // otherwise the journal voucher itself.
            var kind = Text(r, "SourceKind");
            if (kind == "OPENING" || Text(r, "EntryId").Length == 0)
            {
                // Opening pseudo-row: no source document exists.
                row["_DocKind"] = string.Empty;
                row["_DocNo"] = string.Empty;
                row["DocNo"] = string.Empty;
            }
            else
            {
                row["_DocKind"] = kind.Length > 0 ? kind : "JV";
                row["_DocNo"] = Text(r, "SourceDocNo").Length > 0 ? Text(r, "SourceDocNo") : Text(r, "DocNo");
                // The journal number rides along so DocOpen can
                // fall back to the voucher itself when the source
                // document cannot be opened directly.
                row["_JournalNo"] = Text(r, "DocNo");
                if (long.TryParse(Text(r, "SourceDocId"), out var docId))
                    row["_DocId"] = docId;
            }
            return row;
        }

        var mapped = lines.Select(Map).ToList();
        if (flt.CombineSameEntry)
            mapped = CombineSameEntry(mapped);
        var rows = flt.GroupBy switch
        {
            "Account" => GroupRows(mapped, r => Text(r, "AccountCode"), flt, from),
            "Entry" => GroupRows(mapped, r => Text(r, "EntryId"), flt, from),
            "Month" => GroupRows(mapped, MonthKey, flt, from),
            "CostCenter" => GroupRows(mapped, r => Text(r, "CostCenter"), flt, from),
            _ => DetailRows(mapped, flt, from)
        };
        var totals = new Dictionary<string, object?>
        {
            ["Description"] = T("Reports.Totals"),
            ["Debit"] = rows.Sum(r => ToDec(r.GetValueOrDefault("Debit"))),
            ["Credit"] = rows.Sum(r => ToDec(r.GetValueOrDefault("Credit"))),
            // Detail/Account: closing balance per account. Entry/
            // Month/CostCenter rows carry movement balances, so
            // their total is the summed movement — grouping by
            // the (blank/shared) account code took only the last
            // group's balance.
            ["Balance"] = flt.GroupBy is "Entry" or "Month" or "CostCenter"
                ? rows.Sum(r => ToDec(r.GetValueOrDefault("Balance")))
                : rows
                    .GroupBy(r => Text(r, "AccountCode"), StringComparer.Ordinal)
                    .Sum(g => ToDec(g.Last().GetValueOrDefault("Balance"))),
        };
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = totals,
            StatusNote = truncated ? Tf("Reports.TruncatedNote", limit) : null
        };
    }

    private static string MonthKey(IReadOnlyDictionary<string, object?> r)
        => r.GetValueOrDefault("EntryDate") is DateTime d
            ? d.ToString("yyyy-MM", CultureInfo.InvariantCulture)
            : Text(r, "EntryDate")[..Math.Min(7, Text(r, "EntryDate").Length)];

    /// <summary>Al-Ameen option: repeated lines of one account in
    /// the same entry collapse into one line with summed amounts.</summary>
    private static List<Dictionary<string, object?>> CombineSameEntry(
        List<Dictionary<string, object?>> rows)
    {
        var result = new List<Dictionary<string, object?>>();
        foreach (var group in rows.GroupBy(
                     r => (Text(r, "EntryId"), Text(r, "AccountCode"))))
        {
            var first = group.First();
            if (group.Count() == 1 || Text(first, "EntryId").Length == 0)
            {
                result.AddRange(group);
                continue;
            }
            var combined = new Dictionary<string, object?>(first, StringComparer.OrdinalIgnoreCase);
            foreach (var key in new[] { "Debit", "Credit", "OrigDebit", "OrigCredit" })
                combined[key] = group.Sum(r => ToDec(r.GetValueOrDefault(key)));
            combined["CounterAccount"] = string.Join(", ", group
                .Select(r => Text(r, "CounterAccount"))
                .Where(v => v.Length > 0).Distinct(StringComparer.Ordinal));
            result.Add(combined);
        }
        return result;
    }

    private static List<IReadOnlyDictionary<string, object?>> DetailRows(
        List<Dictionary<string, object?>> mapped, GlFlt flt, DateTime from)
    {
        // Opening balance is only meaningful unfiltered by line
        // criteria (amount/document/counter/side/source family):
        // with such a filter the running balance is the filtered
        // cumulative movement from zero, exactly as the query's
        // opening-row suppression intends.
        var lineFiltered = flt.AmountFrom is not null || flt.AmountTo is not null
            || !string.IsNullOrWhiteSpace(flt.DocNo)
            || !string.IsNullOrWhiteSpace(flt.SourceKind)
            || !string.IsNullOrWhiteSpace(flt.CreatedBy)
            || !string.IsNullOrWhiteSpace(flt.CounterAccount)
            || !string.IsNullOrWhiteSpace(flt.Side)
            || !flt.SrcSales || !flt.SrcPurchases || !flt.SrcVouchers
            || !flt.SrcCheques || !flt.SrcManual;
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        var running = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var opened = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in mapped)
        {
            var account = Text(row, "AccountCode");
            var opening = flt.ZeroStart || lineFiltered
                ? 0m : ToDec(row.GetValueOrDefault("Opening"));
            if (opened.Add(account))
            {
                running[account] = opening;
                // Opening row when the query did not already emit
                // one (line filters suppress the pseudo-row) but
                // the user asked to see the previous balance.
                if (flt.ShowOpening && !flt.ZeroStart && !lineFiltered
                    && opening != 0m && Text(row, "EntryId").Length > 0)
                    rows.Add(OpeningRow(row, from, opening));
            }
            if (Text(row, "EntryId").Length == 0)
            {
                // Opening pseudo-row from the query.
                row["EntryDate"] = from;
                row["Description"] = T("Reports.OpeningBalance");
                row["Balance"] = opening;
                rows.Add(row);
                continue;
            }
            running[account] += ToDec(row.GetValueOrDefault("Debit"))
                                - ToDec(row.GetValueOrDefault("Credit"));
            row["Balance"] = running[account];
            rows.Add(row);
        }
        return rows;
    }

    private static Dictionary<string, object?> OpeningRow(
        Dictionary<string, object?> sample, DateTime from, decimal opening)
        => new(StringComparer.OrdinalIgnoreCase)
        {
            ["EntryDate"] = from,
            ["AccountCode"] = sample.GetValueOrDefault("AccountCode"),
            ["AccountName"] = sample.GetValueOrDefault("AccountName"),
            ["DocNo"] = string.Empty,
            ["Description"] = T("Reports.OpeningBalance"),
            ["Debit"] = 0m,
            ["Credit"] = 0m,
            ["Opening"] = opening,
            ["Balance"] = opening,
        };

    private static List<IReadOnlyDictionary<string, object?>> GroupRows(
        List<Dictionary<string, object?>> mapped,
        Func<IReadOnlyDictionary<string, object?>, string> keyOf,
        GlFlt flt, DateTime from)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var group in mapped.GroupBy(keyOf))
        {
            var first = group.First();
            var lines = group.Where(r => Text(r, "EntryId").Length > 0).ToList();
            var opening = flt.ZeroStart
                || flt.GroupBy is "Entry" or "Month" or "CostCenter"
                ? 0m
                : group.GroupBy(r => Text(r, "AccountCode"), StringComparer.Ordinal)
                    .Sum(g => ToDec(g.First().GetValueOrDefault("Opening")));
            var debit = lines.Sum(r => ToDec(r.GetValueOrDefault("Debit")));
            var credit = lines.Sum(r => ToDec(r.GetValueOrDefault("Credit")));
            var row = new Dictionary<string, object?>(first, StringComparer.OrdinalIgnoreCase)
            {
                ["Debit"] = debit,
                ["Credit"] = credit,
                ["OrigDebit"] = lines.Sum(r => ToDec(r.GetValueOrDefault("OrigDebit"))),
                ["OrigCredit"] = lines.Sum(r => ToDec(r.GetValueOrDefault("OrigCredit"))),
                ["Opening"] = opening,
                ["Balance"] = opening + debit - credit,
                ["Description"] = flt.GroupBy switch
                {
                    "Month" => group.Key,
                    "CostCenter" => Text(first, "CostCenterName"),
                    "Entry" => Text(first, "Description"),
                    _ => Text(first, "AccountName")
                }
            };
            if (flt.GroupBy == "Month")
            {
                row["AccountCode"] = string.Empty;
                row["AccountName"] = group.Key;
                row["EntryDate"] = from;
            }
            rows.Add(row);
        }
        return rows;
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

/// <summary>
/// Final statements (Man 2026-12-25): Operations, Trading,
/// Profit &amp; Loss / Income Statement and Balance Sheet /
/// Financial Position are very important reports. Their start
/// window is the same for all of them — from/to dates (default
/// start of period to today), account display level 1-4, branch,
/// cost center with children, currency, entry status,
/// previous-period comparison, zero rows and list/T shape, in
/// side-by-side sections (period / scope / display) — and the
/// same fields stay in the report top section. Each statement
/// shows its linked accounts (account_type + account_role +
/// system_role only, never code/name guesses), rolled up to the chosen
/// tree level without ever adding a parent together with its
/// children in a total, with comparison/change columns and
/// double-click drill to the account ledger. Researched:
/// Al-Ameen closing accounts (level, period, T/list), ERPNext
/// P&amp;L/Balance Sheet (periodicity, comparison, accumulated
/// values, provisional profit, dimensions, zero rows) and Odoo
/// financial reports (top filters, comparison, hierarchy,
/// drill-down) — function taken, ShouTech shape. Buttons are
/// the report family only: Preview / Print / Close visible.
/// </summary>
public abstract class FinalStmtWin : RptBase
{
    private readonly string _mode;
    protected FinalStmtWin(string mode) => _mode = mode;
    protected string FinalMode => _mode;

    // Structured statement: section/subtotal rows must not be flat-summed.
    protected override bool AllowComputedTotals => false;
    // Man: the final reports carry their fields in the start window.
    protected override bool ShowOptionsOnOpen => true;

    private static KeyValuePair<string, string> Choice(string value, string key) => new(value, key);

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = _mode switch
        {
            "Operations" => "Acc.Operations",
            "Trading" => "Acc.Trading",
            "BalanceSheet" => "Fin.BalanceSheet",
            _ => "Fin.IncomeStatement"
        },
        TitleTextKey = _mode switch
        {
            "Operations" => "Reports.OperationsAccount",
            "Trading" => "Reports.TradingAccount",
            "BalanceSheet" => "Reports.BalanceSheet",
            _ => "Reports.IncomeStatement"
        },
        Columns = new RptCol[]
        {
            new() { Key = "Section", HeaderTextKey = "Reports.Col.Section", Type = RptColType.Text, Width = 190 },
            new() { Key = "Side", HeaderTextKey = "Reports.Final.Side", Type = RptColType.Text, Width = 90 },
            new() { Key = "Code", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "Name", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 300 },
            new() { Key = "AccountLevel", HeaderTextKey = "Reports.Col.Level", Type = RptColType.WholeNumber, Width = 70, VisibleByDefault = false },
            new() { Key = "Amount", HeaderTextKey = "Reports.Col.Amount", Type = RptColType.Money, Width = 150, Format = "N2" },
            new() { Key = "CompareAmount", HeaderTextKey = "Reports.Final.CompareAmount", Type = RptColType.Money, Width = 150, Format = "N2" },
            new() { Key = "Change", HeaderTextKey = "Reports.Col.Difference", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "ChangePct", HeaderTextKey = "Reports.Col.ChangePct", Type = RptColType.Percent, Width = 100, Format = "N2" },
            new() { Key = "SharePct", HeaderTextKey = "Reports.Col.SharePct", Type = RptColType.Percent, Width = 100, Format = "N2" },
            new() { Key = "AccountRole", HeaderTextKey = "Reports.Final.AccountRole", Type = RptColType.Text, Width = 150, VisibleByDefault = false },
            new() { Key = "ParentCode", HeaderTextKey = "Reports.Col.ParentAccount", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
        },
        Filters = new RptFlt[]
        {
            // Period: from/to stacked by RptBase, default start
            // of the period to today (Man 2026-12-25).
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Choice, DefaultValue = "Posted", TabTextKey = "Reports.CcRpt.Period",
                Choices = new[] { Choice("Posted", "Reports.DocStatusPosted"), Choice("Draft", "Reports.DocStatusDraft"), Choice("Reversed", "Reports.Gl.Reversed"), Choice("All", "Reports.Filter.All") } },
            new() { Key = "ComparePrevious", LabelTextKey = "Reports.Final.ComparePrevious", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Period" },
            // Scope
            new() { Key = "Branch", LabelTextKey = "Reports.Final.Branch", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenterChildren", LabelTextKey = "Reports.CcRpt.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency, TabTextKey = "Reports.CcRpt.Scope" },
            // Display: account level 1-4 and list/T shape.
            new() { Key = "Level", LabelTextKey = "Reports.Final.AccountLevel", Kind = RptFltKind.Choice, DefaultValue = "4", TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("1", "Reports.Final.Level1"), Choice("2", "Reports.Final.Level2"), Choice("3", "Reports.Final.Level3"), Choice("4", "Reports.Final.Level4") } },
            new() { Key = "Shape", LabelTextKey = "Reports.Final.Shape", Kind = RptFltKind.Choice, DefaultValue = "List", TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("List", "Reports.Final.ShapeList"), Choice("T", "Reports.Final.ShapeT") } },
            new() { Key = "ShowZero", LabelTextKey = "Reports.CcRpt.ShowZero", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Display" },
        }
    };

    private sealed record FinAcc(
        string Code, string Name, string NameEn, string Type, string Parent,
        int Level, string Role, string SystemRole, decimal Opening, decimal Debit, decimal Credit,
        decimal Closing, decimal PrevOpening, decimal PrevDebit, decimal PrevCredit,
        decimal PrevClosing, decimal Cum, decimal PrevCum)
    {
        public decimal Move => Debit - Credit;
        public decimal PrevMove => PrevDebit - PrevCredit;
    }

    private sealed record Sec(
        string LabelKey, string Side, List<FinAcc> Accounts,
        Func<FinAcc, decimal> Amount, Func<FinAcc, decimal> Prev,
        decimal? TotalOverride = null, decimal? PrevTotalOverride = null);

    private static bool Check(RptFltValues f, string key, bool fallback)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    private static string Text(IReadOnlyDictionary<string, object?> r, string key)
        => Convert.ToString(r.GetValueOrDefault(key), CultureInfo.InvariantCulture) ?? string.Empty;

    private static decimal Dec(IReadOnlyDictionary<string, object?> r, string key)
        => r.GetValueOrDefault(key) is { } v
            ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : 0m;

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        // Final statements gate (issue 39): balance sheet, income
        // statement, trading and operations accounts.
        if (DeniedIfNoPermission(
                PermCat.Accounting.FinancialStatementsView,
                "Reports.Final.PermissionDenied") is { } denied)
            return denied;
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var level = int.TryParse(filters.GetString("Level"), out var lv)
            ? Math.Clamp(lv, 1, 4) : 4;
        var compare = Check(filters, "ComparePrevious", true);
        var showZero = Check(filters, "ShowZero", false);
        var shapeT = string.Equals(filters.GetString("Shape"), "T",
            StringComparison.OrdinalIgnoreCase);
        var branch = filters.GetString("Branch");
        var flt = new FinalFlt(
            Level: level,
            Branch: branch,
            CostCenter: filters.GetString("CostCenter"),
            CostCenterChildren: Check(filters, "CostCenterChildren", true),
            Currency: filters.GetString("Currency"),
            Status: filters.GetString("Status") ?? "Posted",
            ComparePrevious: compare,
            ShowZero: showZero,
            Shape: shapeT ? "T" : "List");
        var raw = await RptQuery.FinalAccountsAsync(from, to, flt, ct);
        var arabic = string.Equals(App.CurrentLanguageCode, "ar",
            StringComparison.OrdinalIgnoreCase);
        var accs = raw.Select(r => new FinAcc(
            Text(r, "Code"), Text(r, "Name"), Text(r, "NameEn"),
            Text(r, "AccountType").ToUpperInvariant(), Text(r, "ParentCode"),
            (int)Dec(r, "AccountLevel"), Text(r, "AccountRole").ToUpperInvariant(),
            Text(r, "SystemRole").ToUpperInvariant(),
            Dec(r, "Opening"), Dec(r, "Debit"), Dec(r, "Credit"),
            Dec(r, "Closing"), Dec(r, "PrevOpening"), Dec(r, "PrevDebit"),
            Dec(r, "PrevCredit"), Dec(r, "PrevClosing"),
            Dec(r, "CumBalance"), Dec(r, "PrevCumBalance"))).ToList();
        var byCode = accs.GroupBy(a => a.Code, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        string DisplayName(FinAcc a)
            => !arabic && a.NameEn.Length > 0 ? a.NameEn : a.Name;
        bool Role(FinAcc a, params string[] roles) => roles.Contains(a.Role);
        List<FinAcc> Ancestors(FinAcc a)
        {
            var list = new List<FinAcc>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var current = a;
            while (current.Parent.Length > 0 && seen.Add(current.Code)
                   && byCode.TryGetValue(current.Parent, out var parent))
            {
                list.Add(parent);
                current = parent;
            }
            return list;
        }
        string InheritedSystemRole(FinAcc a)
        {
            if (a.SystemRole.Length > 0)
                return a.SystemRole;
            foreach (var ancestor in Ancestors(a))
                if (ancestor.SystemRole.Length > 0)
                    return ancestor.SystemRole;
            return string.Empty;
        }

        // ---- linked-account classification (issue 39) ----
        // Stable data only: account_type + account_role +
        // system_role (own or inherited). The previous code/name
        // fallbacks (408 = direct labor, "factory" in the name,
        // ancestor code 11/23, ...) are removed: a renumbered or
        // renamed chart silently changed statement sections.
        // Accounts without a role fall into the residual section
        // of their type, so totals always tie to the GL.
        bool IsRawWip(FinAcc a) => Role(a, "RAW_INVENTORY",
            "WORK_IN_PROGRESS", "INVENTORY");
        bool IsFinished(FinAcc a) => Role(a, "FINISHED_GOODS",
            "INVENTORY");
        bool IsPurchases(FinAcc a) => Role(a, FinClass.PurchaseRoles);
        // Returns/discounts already carry the opposite sign.
        decimal PurchasesAmount(FinAcc a) => a.Move;
        bool IsDirectLabor(FinAcc a) => a.Type == "EXPENSE"
            && Role(a, FinClass.DirectLaborRoles);
        bool IsIndustrial(FinAcc a) => a.Type == "EXPENSE"
            && !IsDirectLabor(a) && Role(a, FinClass.IndustrialRoles);
        bool IsCogs(FinAcc a) => a.Type == "EXPENSE"
            && Role(a, FinClass.CogsRoles);
        bool HasSalesRoles() => accs.Any(a => Role(a, FinClass.SalesRoles));
        bool IsSales(FinAcc a) => a.Type == "REVENUE"
            && (HasSalesRoles()
                ? Role(a, FinClass.SalesRoles)
                : !Role(a, FinClass.OtherIncomeRoles));
        bool IsFinanceTax(FinAcc a) => a.Type == "EXPENSE"
            && Role(a, FinClass.FinanceTaxRoles);
        bool IsFixed(FinAcc a) => a.Type == "ASSET"
            && (Role(a, FinClass.FixedRoles)
                || InheritedSystemRole(a)
                    == "SYSTEM_CLASS_NON_CURRENT_ASSET");
        bool IsCurrentLiability(FinAcc a) => a.Type == "LIABILITY"
            && !Role(a, FinClass.NonCurrentLiabilityRoles)
            && InheritedSystemRole(a)
                != "SYSTEM_CLASS_NON_CURRENT_LIABILITY";

        var rawWip = accs.Where(IsRawWip).ToList();
        var finished = accs.Where(IsFinished).ToList();
        var purchases = accs.Where(IsPurchases).ToList();
        var directLabor = accs.Where(IsDirectLabor).ToList();
        var industrial = accs.Where(IsIndustrial).ToList();
        var cogs = accs.Where(IsCogs).ToList();
        var sales = accs.Where(IsSales).ToList();
        var otherIncome = accs.Where(a => a.Type == "REVENUE" && !IsSales(a)).ToList();
        var financeTax = accs.Where(IsFinanceTax).ToList();
        // Residual direct-labor / industrial movement belongs in
        // the P&L operating section (capitalization credits
        // already reduced it); excluding it dropped
        // uncapitalized production cost from net profit. Same
        // rule as FinClass.Aggregate so analysis ties to the P&L.
        var operatingExpenses = accs.Where(a => a.Type == "EXPENSE"
            && !IsCogs(a) && !IsPurchases(a)
            && !IsFinanceTax(a)).ToList();

        // Purchases inputs: the purchases accounts in a periodic
        // chart, otherwise the inventory additions (debits) of the
        // perpetual chart — never both, or materials double count.
        var purchasesNet = purchases.Sum(PurchasesAmount);
        var purchasesPrevNet = purchases.Sum(a => a.PrevMove);
        var usePurchasesAccounts = purchasesNet != 0m || purchasesPrevNet != 0m;
        var inventoryInputs = accs.Where(a => Role(a, "INVENTORY")).ToList();
        decimal InputsAmount() => usePurchasesAccounts
            ? purchasesNet : inventoryInputs.Sum(a => a.Debit);
        decimal InputsPrevAmount() => usePurchasesAccounts
            ? purchasesPrevNet : inventoryInputs.Sum(a => a.PrevDebit);

        var openingRawWip = rawWip.Sum(a => a.Opening);
        var closingRawWip = rawWip.Sum(a => a.Closing);
        var prevOpeningRawWip = rawWip.Sum(a => a.PrevOpening);
        var prevClosingRawWip = rawWip.Sum(a => a.PrevClosing);
        var productionCost = openingRawWip + InputsAmount()
            + directLabor.Sum(a => a.Move) + industrial.Sum(a => a.Move)
            - closingRawWip;
        var prevProductionCost = prevOpeningRawWip + InputsPrevAmount()
            + directLabor.Sum(a => a.PrevMove) + industrial.Sum(a => a.PrevMove)
            - prevClosingRawWip;

        var openingFinished = finished.Sum(a => a.Opening);
        var closingFinished = finished.Sum(a => a.Closing);
        var prevOpeningFinished = finished.Sum(a => a.PrevOpening);
        var prevClosingFinished = finished.Sum(a => a.PrevClosing);
        var traditionalCost = openingFinished + InputsAmount()
            - closingFinished;
        var prevTraditionalCost = prevOpeningFinished + InputsPrevAmount()
            - prevClosingFinished;
        var cogsNet = cogs.Sum(a => a.Move);
        var prevCogsNet = cogs.Sum(a => a.PrevMove);
        var costOfSales = cogsNet != 0m ? cogsNet : traditionalCost;
        var prevCostOfSales = prevCogsNet != 0m ? prevCogsNet : prevTraditionalCost;
        var netSales = sales.Sum(a => -a.Move);
        var prevNetSales = sales.Sum(a => -a.PrevMove);
        var grossProfit = netSales - costOfSales;
        var prevGrossProfit = prevNetSales - prevCostOfSales;
        var otherNet = otherIncome.Sum(a => -a.Move);
        var prevOtherNet = otherIncome.Sum(a => -a.PrevMove);
        var operatingNet = operatingExpenses.Sum(a => a.Move);
        var prevOperatingNet = operatingExpenses.Sum(a => a.PrevMove);
        var financeTaxNet = financeTax.Sum(a => a.Move);
        var prevFinanceTaxNet = financeTax.Sum(a => a.PrevMove);
        var netProfit = grossProfit + otherNet - operatingNet - financeTaxNet;
        var prevNetProfit = prevGrossProfit + prevOtherNet
            - prevOperatingNet - prevFinanceTaxNet;

        var sections = new List<Sec>();
        var summary = new List<(string LabelKey, string Side, decimal Amount, decimal Prev)>();
        switch (_mode)
        {
            case "Operations":
                sections.Add(new("Reports.Final.OpeningRawWip", "Debit", rawWip,
                    a => a.Opening, a => a.PrevOpening));
                sections.Add(usePurchasesAccounts
                    ? new("Reports.Final.Purchases", "Debit", purchases,
                        PurchasesAmount, a => a.PrevMove)
                    : new("Reports.Final.Purchases", "Debit", inventoryInputs,
                        a => a.Debit, a => a.PrevDebit));
                sections.Add(new("Reports.Final.DirectLabor", "Debit", directLabor,
                    a => a.Move, a => a.PrevMove));
                sections.Add(new("Reports.Final.IndustrialExpenses", "Debit", industrial,
                    a => a.Move, a => a.PrevMove));
                sections.Add(new("Reports.Final.ClosingRawWip", "Credit", rawWip,
                    a => a.Closing, a => a.PrevClosing));
                summary.Add(("Reports.Final.ProductionCost", "Credit",
                    productionCost, prevProductionCost));
                break;
            case "Trading":
                if (cogsNet == 0m && prevCogsNet == 0m)
                {
                    // Periodic chart: gross profit is the balancing
                    // figure of opening + purchases - closing
                    // against net sales.
                    sections.Add(new("Reports.Final.OpeningInventory", "Debit", finished,
                        a => a.Opening, a => a.PrevOpening));
                    sections.Add(usePurchasesAccounts
                        ? new("Reports.Final.PurchasesProduction", "Debit", purchases,
                            PurchasesAmount, a => a.PrevMove)
                        : new("Reports.Final.PurchasesProduction", "Debit", inventoryInputs,
                            a => a.Debit, a => a.PrevDebit));
                    sections.Add(new("Reports.Final.ClosingInventory", "Credit", finished,
                        a => a.Closing, a => a.PrevClosing));
                }
                else
                {
                    // Perpetual chart: cost already sits in the
                    // COGS accounts; opening/purchases/closing
                    // would present the same cost a second time.
                    sections.Add(new("Reports.Final.CostOfSales", "Debit", cogs,
                        a => a.Move, a => a.PrevMove));
                }
                sections.Add(new("Reports.Final.NetSales", "Credit", sales,
                    a => -a.Move, a => -a.PrevMove));
                summary.Add(("Reports.Final.GrossProfit", "Debit",
                    grossProfit, prevGrossProfit));
                break;
            case "BalanceSheet":
            {
                var fixedAssets = accs.Where(IsFixed).ToList();
                var currentAssets = accs.Where(a => a.Type == "ASSET" && !IsFixed(a)).ToList();
                var currentLiabilities = accs.Where(IsCurrentLiability).ToList();
                var nonCurrentLiabilities = accs.Where(a => a.Type == "LIABILITY"
                    && !IsCurrentLiability(a)).ToList();
                var equity = accs.Where(a => a.Type == "EQUITY").ToList();
                // Unclosed profit to the report date belongs in
                // equity, or assets can never equal liabilities +
                // equity before closing (provisional profit).
                var profitCum = -accs.Where(a => a.Type is "REVENUE" or "EXPENSE")
                    .Sum(a => a.Cum);
                var prevProfitCum = -accs.Where(a => a.Type is "REVENUE" or "EXPENSE")
                    .Sum(a => a.PrevCum);
                var totalAssets = fixedAssets.Sum(a => a.Closing)
                    + currentAssets.Sum(a => a.Closing);
                var prevTotalAssets = fixedAssets.Sum(a => a.PrevClosing)
                    + currentAssets.Sum(a => a.PrevClosing);
                var totalLiabilities = -currentLiabilities.Sum(a => a.Closing)
                    - nonCurrentLiabilities.Sum(a => a.Closing);
                var prevTotalLiabilities = -currentLiabilities.Sum(a => a.PrevClosing)
                    - nonCurrentLiabilities.Sum(a => a.PrevClosing);
                var totalEquity = -equity.Sum(a => a.Closing) + profitCum;
                var prevTotalEquity = -equity.Sum(a => a.PrevClosing) + prevProfitCum;
                sections.Add(new("Reports.Final.FixedAssets", "Debit", fixedAssets,
                    a => a.Closing, a => a.PrevClosing));
                sections.Add(new("Reports.Final.CurrentAssets", "Debit", currentAssets,
                    a => a.Closing, a => a.PrevClosing));
                sections.Add(new("Reports.Final.CurrentLiabilities", "Credit",
                    currentLiabilities, a => -a.Closing, a => -a.PrevClosing));
                sections.Add(new("Reports.Final.NonCurrentLiabilities", "Credit",
                    nonCurrentLiabilities, a => -a.Closing, a => -a.PrevClosing));
                sections.Add(new("Reports.Final.Equity", "Credit", equity,
                    a => -a.Closing, a => -a.PrevClosing));
                summary.Add(("Reports.Col.TotalAssets", "Debit",
                    totalAssets, prevTotalAssets));
                summary.Add(("Reports.Col.TotalLiabilities", "Credit",
                    totalLiabilities, prevTotalLiabilities));
                summary.Add(("Reports.Col.TotalEquity", "Credit",
                    totalEquity, prevTotalEquity));
                summary.Add(("Reports.Col.PeriodProfit", "Credit",
                    profitCum, prevProfitCum));
                summary.Add(("Reports.Col.BalanceCheck", "Debit",
                    totalAssets - totalLiabilities - totalEquity,
                    prevTotalAssets - prevTotalLiabilities - prevTotalEquity));
                break;
            }
            default: // IncomeStatement / Profit & Loss
                sections.Add(new("Reports.Final.Revenue", "Credit", sales,
                    a => -a.Move, a => -a.PrevMove));
                sections.Add(new("Reports.Final.CostOfSales", "Debit", cogs,
                    a => a.Move, a => a.PrevMove,
                    cogsNet == 0m ? costOfSales : null,
                    prevCogsNet == 0m ? prevCostOfSales : null));
                sections.Add(new("Reports.Final.OtherIncome", "Credit", otherIncome,
                    a => -a.Move, a => -a.PrevMove));
                sections.Add(new("Reports.Final.OperatingExpenses", "Debit",
                    operatingExpenses, a => a.Move, a => a.PrevMove));
                sections.Add(new("Reports.Final.FinanceTax", "Debit", financeTax,
                    a => a.Move, a => a.PrevMove));
                summary.Add(("Reports.Final.GrossProfit", "Credit",
                    grossProfit, prevGrossProfit));
                summary.Add(("Reports.Col.NetProfit", "Credit",
                    netProfit, prevNetProfit));
                break;
        }

        FinAcc RollupTarget(FinAcc a)
        {
            var current = a;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (current.Level > level && current.Parent.Length > 0
                   && seen.Add(current.Code)
                   && byCode.TryGetValue(current.Parent, out var parent))
                current = parent;
            return current;
        }

        var shareBase = _mode switch
        {
            "BalanceSheet" => summary.FirstOrDefault(
                x => x.LabelKey == "Reports.Col.TotalAssets").Amount,
            "Operations" => productionCost,
            _ => netSales
        };
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        void AddRow(string sectionKey, string side, string code, string name,
            int accountLevel, decimal amount, decimal prev, string role, string parent)
        {
            var change = amount - prev;
            rows.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Section"] = T(sectionKey),
                ["Side"] = shapeT ? T("Reports.Final.Side" + side) : string.Empty,
                ["Code"] = code,
                ["Name"] = name,
                ["AccountLevel"] = accountLevel,
                ["Amount"] = amount,
                ["CompareAmount"] = compare ? prev : null,
                ["Change"] = compare ? change : null,
                ["ChangePct"] = compare && prev != 0m
                    ? change / Math.Abs(prev) * 100m : null,
                ["SharePct"] = shareBase != 0m
                    ? amount / Math.Abs(shareBase) * 100m : null,
                ["AccountRole"] = role,
                ["ParentCode"] = parent,
            });
        }

        foreach (var sec in sections)
        {
            var groups = sec.Accounts
                .GroupBy(a => RollupTarget(a).Code, StringComparer.Ordinal)
                .Select(g =>
                {
                    var target = byCode[g.Key];
                    return (Target: target,
                        Amount: g.Sum(sec.Amount),
                        Prev: g.Sum(sec.Prev),
                        Role: g.Select(a => a.Role).Distinct(StringComparer.Ordinal)
                            .Count() == 1 ? g.First().Role : string.Empty);
                })
                .Where(g => showZero || g.Amount != 0m || g.Prev != 0m)
                .OrderBy(g => g.Target.Code, StringComparer.Ordinal)
                .ToList();
            if (groups.Count == 0 && !showZero && sec.TotalOverride is null)
                continue;
            foreach (var g in groups)
                AddRow(sec.LabelKey, sec.Side, g.Target.Code,
                    new string(' ', Math.Max(0, g.Target.Level - 1) * 3)
                        + DisplayName(g.Target),
                    g.Target.Level, g.Amount, g.Prev, g.Role, g.Target.Parent);
            AddRow(sec.LabelKey, sec.Side, string.Empty, T("Reports.Col.Total"),
                0, sec.TotalOverride ?? sec.Accounts.Sum(sec.Amount),
                sec.PrevTotalOverride ?? sec.Accounts.Sum(sec.Prev),
                string.Empty, string.Empty);
        }
        foreach (var item in summary)
            AddRow("Reports.Final.Summary", item.Side, string.Empty,
                T(item.LabelKey), 0, item.Amount, item.Prev,
                string.Empty, string.Empty);

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = null,
            StatusNote = string.IsNullOrWhiteSpace(branch)
                ? null : T("Reports.Final.BranchNote")
        };
    }

    /// <summary>Double-click: the ledger of the clicked account
    /// for the statement period (aggregated row, no single
    /// source document).</summary>
    protected override void OnRowDrill(IReadOnlyDictionary<string, object?> row)
    {
        var code = Text(row, "Code");
        if (code.Length == 0)
            return;
        var filters = CurrentFilters();
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        new AccStmtWin(code, from, to,
            filters.GetString("CostCenter"),
            filters.GetString("Currency"),
            filters.GetString("Status")).Show();
    }
}

/// <summary>Balance Sheet / Financial Position (final statement).</summary>
public sealed class BalSheetWin : FinalStmtWin
{
    public BalSheetWin() : base("BalanceSheet") { }
}

// ---- merged from cod/app/src/Views/Reports/BankBalancesWin.cs ----
/// <summary>
/// Bank balances: posted GL balances of bank accounts. Primary source is the
/// banks table (migration 031) joined through gl_account_code; while that
/// table is absent or empty the report falls back to bank-named GL accounts
/// — the same accounts, read directly — so it always shows real balances.
/// </summary>
public sealed class BankBalancesWin : RptBase
{
    private static bool On(RptFltValues f, string key, bool fb = false)
        => f.GetString(key) is { } v ? v == "1" : fb;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Banks.BankBalances",
        TitleTextKey = "Reports.BankBalances",
        Columns = new RptCol[]
        {
            new() { Key = "AccountCode", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 120 },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 280 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 140, Format = "N2" },
        },
        // Bank balances (reports audit 2026-12-25: no own
        // filters): bank account, minimum balance, zero rows.
        Filters = new RptFlt[]
        {
            new() { Key = "Account", LabelTextKey = "Reports.Filter.AccountCode", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "MinBalance", LabelTextKey = "AcctAn.MinBalance", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "ShowZero", LabelTextKey = "Reports.CcRpt.ShowZero", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Content" },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var raw = await RptQuery.BankBalancesFromBanksAsync(ct);
        if (raw.Count == 0)
            raw = await RptQuery.BankAccountsGlAsync(ct);
        var minBal = RptWinUtil.Dec(filters.GetString("MinBalance"));
        raw = raw.Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Account"), "AccountCode", "AccountName")
            && Math.Abs(RptWinUtil.Dec(r.GetValueOrDefault("Balance"))) >= minBal
            && (On(filters, "ShowZero", true)
                || RptWinUtil.Dec(r.GetValueOrDefault("Balance")) != 0m)).ToList();
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "AccountName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/BankEstimateWin.cs ----
/// <summary>
/// Bank estimate: current bank GL balances plus cheques falling due within
/// the next N days, projected per bank. Cheques (migration 033) carry no GL
/// account link, so due cheques are shown as one honest aggregate row for
/// all banks instead of being invented per bank.
/// </summary>
public sealed class BankEstimateWin : RptBase
{
    protected override bool AllowComputedTotals => false;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Banks.BankEstimate",
        TitleTextKey = "Reports.BankEstimate",
        Columns = new RptCol[]
        {
            new() { Key = "Item", HeaderTextKey = "Reports.Col.Item", Type = RptColType.Text, Width = 320 },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "ChequesIn", HeaderTextKey = "Reports.Col.ChequesIn", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "ChequesOut", HeaderTextKey = "Reports.Col.ChequesOut", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Projected", HeaderTextKey = "Reports.Col.Projected", Type = RptColType.Money, Width = 150, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Days", LabelTextKey = "Reports.Filter.Days", Kind = RptFltKind.Text, DefaultValue = "30" },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var days = RptWinUtil.ParseInt(filters.GetString("Days"), 30);
        var banks = await RptQuery.BankBalancesFromBanksAsync(ct);
        if (banks.Count == 0)
            banks = await RptQuery.BankAccountsGlAsync(ct);
        var cheques = await RptQuery.ChequesDueSummaryAsync(days, ct);
        decimal chqIn = 0, chqOut = 0;
        foreach (var c in cheques)
        {
            var dir = Convert.ToString(c.GetValueOrDefault("Direction"), CultureInfo.InvariantCulture);
            if (string.Equals(dir, "IN", StringComparison.OrdinalIgnoreCase)) chqIn = RptWinUtil.Dec(c.GetValueOrDefault("Amount"));
            else if (string.Equals(dir, "OUT", StringComparison.OrdinalIgnoreCase)) chqOut = RptWinUtil.Dec(c.GetValueOrDefault("Amount"));
        }

        var rows = new List<IReadOnlyDictionary<string, object?>>();
        decimal totalBalance = 0;
        foreach (var b in banks)
        {
            var bal = RptWinUtil.Dec(b.GetValueOrDefault("Balance"));
            totalBalance += bal;
            var code = Convert.ToString(b.GetValueOrDefault("AccountCode"), CultureInfo.InvariantCulture) ?? "";
            var name = Convert.ToString(b.GetValueOrDefault("AccountName"), CultureInfo.InvariantCulture) ?? "";
            rows.Add(new Dictionary<string, object?>
            {
                ["Item"] = string.IsNullOrWhiteSpace(name) ? code : $"{code} - {name}",
                ["Balance"] = bal, ["ChequesIn"] = 0m, ["ChequesOut"] = 0m, ["Projected"] = bal,
            });
        }
        rows.Add(new Dictionary<string, object?>
        {
            ["Item"] = T("Reports.AllBanksCheques"),
            ["Balance"] = 0m, ["ChequesIn"] = chqIn, ["ChequesOut"] = chqOut, ["Projected"] = chqIn - chqOut,
        });
        var def = BuildDefinition();
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["Item"] = T("Reports.Totals"),
                ["Balance"] = totalBalance,
                ["ChequesIn"] = chqIn,
                ["ChequesOut"] = chqOut,
                ["Projected"] = totalBalance + chqIn - chqOut,
            }
        };
    }
}

// ---- Branch account movement + branch cards (Man 2026-12-25) ----
/// <summary>Branch account movement: branch cards (branches table),
/// the GL accounts linked to each branch, posted GL debit/credit/
/// balance per linked account, and posted sales/purchase/return
/// document totals carrying the branch. Branch names on documents
/// with no card yet show as unregistered. Extra action opens the
/// branch cards editor so cards/accounts are maintained here.</summary>
public sealed class BranchAccMoveWin : RptBase
{
    protected override IReadOnlyList<ReportAction> BuildExtraActions() => new[]
    {
        new ReportAction("Reports.Branch.Cards", () =>
        {
            ShouTech.App.Services.WindowActivator.ShowModeless(new BranchCardWin(), this,
                () => _ = RefreshReportAsync());
            return Task.CompletedTask;
        })
    };

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.BranchAccountMovement",
        TitleTextKey = "Reports.BranchAccountMovement",
        Columns = new RptCol[]
        {
            new() { Key = "BranchCode", HeaderTextKey = "Reports.Branch.Code", Type = RptColType.Text, Width = 110 },
            new() { Key = "Branch", HeaderTextKey = "Reports.Col.Branch", Type = RptColType.Text, Width = 190 },
            new() { Key = "CardStateText", HeaderTextKey = "Reports.Branch.CardState", Type = RptColType.Text, Width = 120 },
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "CostCenter", HeaderTextKey = "Reports.Col.CostCenter", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "AccountRoleText", HeaderTextKey = "Reports.Branch.Role", Type = RptColType.Text, Width = 140 },
            new() { Key = "AccountCode", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120 },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120 },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 120 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "Sales", HeaderTextKey = "Reports.Branch.Sales", Type = RptColType.Money, Width = 120 },
            new() { Key = "Purchases", HeaderTextKey = "Reports.Branch.Purchases", Type = RptColType.Money, Width = 120 },
            new() { Key = "Returns", HeaderTextKey = "Reports.Col.Returns", Type = RptColType.Money, Width = 110 },
            new() { Key = "LastMovement", HeaderTextKey = "Reports.Col.LastMovement", Type = RptColType.Date, Width = 110 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Branch", LabelTextKey = "Reports.Col.Branch", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Account", LabelTextKey = "Reports.Col.AccountCode", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "IncludeUnregistered", LabelTextKey = "Reports.Branch.IncludeUnregistered", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "OnlyActive", LabelTextKey = "Reports.CcRpt.OnlyActive", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "ShowZero", LabelTextKey = "Reports.CcRpt.ShowZero", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Display" }
        }
    };

    private static bool Check(RptFltValues f, string key, bool fallback)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var flt = new BranchFlt(filters.GetString("Branch"), filters.GetString("Account"),
            Check(filters, "IncludeUnregistered", true), Check(filters, "OnlyActive", true),
            Check(filters, "ShowZero", true));
        var raw = await RptQuery.BranchMovementAsync(from, to, flt, ct);
        var def = BuildDefinition();
        var rows = raw.Select(r =>
        {
            var row = new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase);
            row["CardStateText"] = T(Convert.ToString(r.GetValueOrDefault("CardState"), CultureInfo.InvariantCulture) == "Card"
                ? "Reports.Branch.Registered" : "Reports.Branch.Unregistered");
            var role = Convert.ToString(r.GetValueOrDefault("AccountRole"), CultureInfo.InvariantCulture) ?? "None";
            row["AccountRoleText"] = role switch
            {
                "Current" => T("Reports.Branch.CurrentAccount"),
                "Cash" => T("Reports.Branch.CashAccount"),
                "Bank" => T("Reports.Branch.BankAccount"),
                "Receivable" => T("Reports.Branch.ReceivableAccount"),
                "Payable" => T("Reports.Branch.PayableAccount"),
                "Revenue" => T("Reports.Branch.RevenueAccount"),
                "Expense" => T("Reports.Branch.ExpenseAccount"),
                _ => T("Reports.Branch.Unregistered")
            };
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Branch")
        };
    }
}

/// <summary>Branch cards: where the branch cards live. Code, names,
/// main flag, warehouse, cost center and the linked GL accounts
/// (current/cash/bank/receivable/payable/revenue/expense), persisted
/// in branches (migration 209). Buttons New/Edit/Delete/Cancel/Close
/// with Save while editing; no More, no Preview/Print on a card.</summary>
public sealed class BranchCardWin : BaseWin
{
    private readonly ListBox _list = new() { MinWidth = 220 };
    private readonly Dictionary<string, TextBox> _f = new(StringComparer.Ordinal);
    private readonly CheckBox _main = new();
    private readonly CheckBox _active = new() { IsChecked = true };
    private readonly Button _new = new(), _edit = new(), _delete = new(), _cancel = new(), _close = new();
    private List<BranchCard> _cards = new();
    private string _id = string.Empty;
    private bool _editing;

    public BranchCardWin()
    {
        Title = T("Reports.Branch.Cards");
        Width = 980; Height = 560; MinWidth = 660; MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        Loaded += async (_, _) => await ReloadAsync();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Reports.Branch.Cards");
        _main.Content = T("Reports.Branch.IsMain");
        _active.Content = T("Reports.Branch.Active");
        _edit.Content = T(_editing ? "Common.Save" : "Common.Edit");
    }

    private static void StyleButton(Button btn, string key)
    {
        btn.Content = T(key);
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.Tag = key;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    private TextBox Field(string key)
    {
        var t = new TextBox();
        _f[key] = t;
        return t;
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        var bar = new WrapPanel();
        FlowAlign.End(bar);
        StyleButton(_new, "Common.New");
        StyleButton(_edit, "Common.Edit");
        StyleButton(_delete, "Common.Delete");
        StyleButton(_cancel, "Common.Cancel");
        StyleButton(_close, "Common.Close");
        foreach (var b in new[] { _new, _edit, _delete, _cancel, _close }) bar.Children.Add(b);
        var barBorder = new Border { Child = bar, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(0, 8, 0, 0), Margin = new Thickness(0, 8, 0, 0) };
        DockPanel.SetDock(barBorder, Dock.Bottom);
        root.Children.Add(barBorder);

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(_list, 0);
        split.Children.Add(_list);

        var form = CreateFormGrid(3);
        form.Margin = new Thickness(16, 0, 0, 0);
        AddFormField(form, 0, 0, "Reports.Branch.Code", Field("Code"));
        AddFormField(form, 0, 1, "Reports.Branch.NameAr", Field("NameAr"));
        AddFormField(form, 0, 2, "Reports.Branch.NameEn", Field("NameEn"));
        AddFormField(form, 1, 0, "Reports.Col.Warehouse", Field("Warehouse"));
        AddFormField(form, 1, 1, "Reports.Col.CostCenter", Field("CostCenter"));
        AddFormField(form, 1, 2, "Reports.Branch.City", Field("City"));
        AddFormField(form, 2, 0, "Reports.Branch.CurrentAccount", Field("Current"));
        AddFormField(form, 2, 1, "Reports.Branch.CashAccount", Field("Cash"));
        AddFormField(form, 2, 2, "Reports.Branch.BankAccount", Field("Bank"));
        AddFormField(form, 3, 0, "Reports.Branch.ReceivableAccount", Field("Receivable"));
        AddFormField(form, 3, 1, "Reports.Branch.PayableAccount", Field("Payable"));
        AddFormField(form, 3, 2, "Reports.Branch.RevenueAccount", Field("Revenue"));
        AddFormField(form, 4, 0, "Reports.Branch.ExpenseAccount", Field("Expense"));
        AddFormField(form, 4, 1, "Reports.Branch.Country", Field("Country"));
        AddFormField(form, 4, 2, "Reports.Branch.Phone", Field("Phone"));
        _main.Content = T("Reports.Branch.IsMain");
        _active.Content = T("Reports.Branch.Active");
        AddFormElement(form, 5, 0, _main);
        AddFormElement(form, 5, 1, _active);
        Grid.SetColumn(form, 1);
        split.Children.Add(form);
        root.Children.Add(split);
        Content = root;

        _list.SelectionChanged += (_, _) =>
        {
            if (_list.SelectedIndex >= 0 && _list.SelectedIndex < _cards.Count)
                Show(_cards[_list.SelectedIndex]);
        };
        _new.Click += (_, _) => { _id = string.Empty; Clear(); SetEditing(true); _f["Code"].Focus(); };
        _edit.Click += async (_, _) =>
        {
            if (!_editing) { SetEditing(true); return; }
            await SaveAsync();
        };
        _delete.Click += async (_, _) => await DeleteAsync();
        _cancel.Click += async (_, _) => { SetEditing(false); await ReloadAsync(); };
        _close.Click += (_, _) => Close();
        SetEditing(false);
    }

    private void SetEditing(bool editing)
    {
        _editing = editing;
        foreach (var t in _f.Values) t.IsReadOnly = !editing;
        _main.IsEnabled = editing;
        _active.IsEnabled = editing;
        _edit.Content = T(editing ? "Common.Save" : "Common.Edit");
    }

    private void Clear()
    {
        foreach (var t in _f.Values) t.Text = string.Empty;
        _main.IsChecked = false;
        _active.IsChecked = true;
    }

    private void Show(BranchCard c)
    {
        _id = c.Id;
        _f["Code"].Text = c.Code;
        _f["NameAr"].Text = c.NameAr ?? string.Empty;
        _f["NameEn"].Text = c.NameEn ?? string.Empty;
        _f["Warehouse"].Text = c.WarehouseCode ?? string.Empty;
        _f["CostCenter"].Text = c.CostCenterCode ?? string.Empty;
        _f["City"].Text = c.City ?? string.Empty;
        _f["Current"].Text = c.CurrentAccount ?? string.Empty;
        _f["Cash"].Text = c.CashAccount ?? string.Empty;
        _f["Bank"].Text = c.BankAccount ?? string.Empty;
        _f["Receivable"].Text = c.ReceivableAccount ?? string.Empty;
        _f["Payable"].Text = c.PayableAccount ?? string.Empty;
        _f["Revenue"].Text = c.RevenueAccount ?? string.Empty;
        _f["Expense"].Text = c.ExpenseAccount ?? string.Empty;
        _f["Country"].Text = c.Country ?? string.Empty;
        _f["Phone"].Text = c.Phone ?? string.Empty;
        _main.IsChecked = c.IsMain;
        _active.IsChecked = c.IsActive;
        SetEditing(false);
    }

    private string? V(string key)
        => string.IsNullOrWhiteSpace(_f[key].Text) ? null : _f[key].Text.Trim();

    private async Task ReloadAsync()
    {
        try
        {
            _cards = (await RptQuery.BranchCardsAsync(CancellationToken.None)).ToList();
            _list.Items.Clear();
            foreach (var c in _cards)
                _list.Items.Add($"{c.Code} - {c.NameAr ?? c.NameEn ?? c.Code}");
            if (_cards.Count > 0) _list.SelectedIndex = 0;
            else { _id = string.Empty; Clear(); }
        }
        catch (Exception ex) { ReportWindowError(ex); }
    }

    private async Task SaveAsync()
    {
        try
        {
            var card = new BranchCard(_id, _f["Code"].Text.Trim(), V("NameAr"), V("NameEn"),
                _main.IsChecked == true, V("Warehouse"), V("CostCenter"), V("Current"), V("Cash"),
                V("Bank"), V("Receivable"), V("Payable"), V("Revenue"), V("Expense"),
                V("City"), V("Country"), V("Phone"), _active.IsChecked == true, null);
            await RptQuery.SaveBranchCardAsync(card, CurrentUserId, CancellationToken.None);
            DlgSvc.Info(this, T("Reports.Branch.Saved"), Title);
            SetEditing(false);
            await ReloadAsync();
        }
        catch (Exception ex) { ReportWindowError(ex); }
    }

    private async Task DeleteAsync()
    {
        try
        {
            if (string.IsNullOrWhiteSpace(_id))
            {
                DlgSvc.Info(this, T("Reports.Branch.Select"), Title);
                return;
            }
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title)) return;
            await RptQuery.DeleteBranchCardAsync(_id, CurrentUserId, CancellationToken.None);
            DlgSvc.Info(this, T("Reports.Branch.Deleted"), Title);
            await ReloadAsync();
        }
        catch (Exception ex) { ReportWindowError(ex); }
    }
}

// ---- merged from cod/app/src/Views/Reports/BudgetVarWin.cs ----
/// <summary>
/// Budget variance report (Phase B 055, design section 3's
/// BudgetVarWin): budget vs actual vs remaining vs % consumed per
/// account x dimension, with the accumulated-monthly pair alongside —
/// the ERPNext Budget Variance Report pattern. Actuals come from
/// BudgetRepository (the BudgetGuard's own computation over posted
/// journal lines and cost splits), so the report and the posting guard
/// always agree.
/// </summary>
public sealed class BudgetVarWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.BudgetVariance",
        TitleTextKey = "Reports.BudgetVariance",
        Columns = new RptCol[]
        {
            new() { Key = "Budget", HeaderTextKey = "Budget.Col.Budget", Type = RptColType.Text, Width = 170 },
            new() { Key = "FiscalYear", HeaderTextKey = "Budget.FiscalYear", Type = RptColType.Text, Width = 80 },
            new() { Key = "Account", HeaderTextKey = "Budget.Col.Account", Type = RptColType.Text, Width = 200 },
            new() { Key = "Dimension", HeaderTextKey = "Budget.Col.Dimension", Type = RptColType.Text, Width = 120 },
            new() { Key = "AnnualBudget", HeaderTextKey = "Budget.Col.AnnualBudget", Type = RptColType.Money, Width = 120 },
            new() { Key = "AnnualActual", HeaderTextKey = "Budget.Col.AnnualActual", Type = RptColType.Money, Width = 120 },
            new() { Key = "Remaining", HeaderTextKey = "Budget.Col.Remaining", Type = RptColType.Money, Width = 120 },
            new() { Key = "Percent", HeaderTextKey = "Budget.Col.Percent", Type = RptColType.FractionalNumber, Width = 90, Format = "N2" },
            new() { Key = "MonthlyBudget", HeaderTextKey = "Budget.Col.MonthlyBudget", Type = RptColType.Money, Width = 120 },
            new() { Key = "MonthlyActual", HeaderTextKey = "Budget.Col.MonthlyActual", Type = RptColType.Money, Width = 120 }
        },
        // Budget variance (reports audit 2026-12-25: no own
        // filters): budget, fiscal year, account, minimum
        // percent consumed (over-budget lines first concern).
        Filters = new RptFlt[]
        {
            new() { Key = "Budget", LabelTextKey = "Budget.Col.Budget", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "FiscalYear", LabelTextKey = "Budget.FiscalYear", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Account", LabelTextKey = "Budget.Col.Account", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "MinPercent", LabelTextKey = "Budget.Col.Percent", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var raw = await RptQuery.BudgetVarianceAsync(ct);
        var minPct = RptWinUtil.Dec(filters.GetString("MinPercent"));
        raw = raw.Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Budget"), "Budget")
            && RptWinUtil.Matches(r, filters.GetString("FiscalYear"), "FiscalYear")
            && RptWinUtil.Matches(r, filters.GetString("Account"), "Account", "Dimension")
            && RptWinUtil.Dec(r.GetValueOrDefault("Percent")) >= minPct).ToList();
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Budget")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/CashFlowWin.cs ----
/// <summary>
/// Cash flow statement. Method (indirect approximation, also documented on
/// RptQuery.CashFlowSectionsAsync): posted journal lines touching cash/bank
/// accounts are classified Operating / Investing / Financing by the account
/// type of each entry's first non-cash counterpart line; the schedule adds
/// the net change and the opening/closing cash positions from the same GL.
/// Structured statement: no flat totals.
/// </summary>
public sealed class CashFlowWin : RptBase
{
    protected override bool AllowComputedTotals => false;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.CashFlowStatement",
        TitleTextKey = "Reports.CashFlowStatement",
        Columns = new RptCol[]
        {
            new() { Key = "Section", HeaderTextKey = "Reports.Col.Section", Type = RptColType.Text, Width = 170 },
            new() { Key = "Item", HeaderTextKey = "Reports.Col.Item", Type = RptColType.Text, Width = 300 },
            new() { Key = "Amount", HeaderTextKey = "Reports.Col.Amount", Type = RptColType.Money, Width = 150, Format = "N2" },
            new() { Key = "PrevAmount", HeaderTextKey = "Reports.Col.PrevAmount", Type = RptColType.Money, Width = 150, Format = "N2" },
            new() { Key = "Change", HeaderTextKey = "Reports.Col.Change", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "ChangePct", HeaderTextKey = "Reports.Col.ChangePct", Type = RptColType.Percent, Width = 100, Format = "N2" },
            new() { Key = "SharePct", HeaderTextKey = "Reports.Col.SharePct", Type = RptColType.Percent, Width = 100, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "ComparePrevious", LabelTextKey = "Reports.Filter.ComparePrevious", Kind = RptFltKind.Check, DefaultValue = true },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        if (DeniedIfNoPermission(
                PermCat.Accounting.FinancialStatementsView,
                "Reports.Final.PermissionDenied") is { } denied)
            return denied;
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var compare = filters.GetString("ComparePrevious") != "0";
        var sections = await RptQuery.CashFlowSectionsAsync(from, to, ct);
        var prevBySection = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var prevNet = 0m;
        var prevOpening = 0m;
        if (compare)
        {
            var days = Math.Max(1, (to.Date - from.Date).Days + 1);
            var prevTo = from.Date.AddDays(-1);
            var prevFrom = prevTo.AddDays(-(days - 1));
            foreach (var prev in await RptQuery.CashFlowSectionsAsync(
                         prevFrom, prevTo, ct))
            {
                var prevName = Convert.ToString(prev.GetValueOrDefault("Section"), CultureInfo.InvariantCulture) ?? "";
                prevBySection[prevName] = RptWinUtil.Dec(prev.GetValueOrDefault("Amount"));
                prevNet += prevBySection[prevName];
            }
            var prevOpeningRaw = await RptQuery.CashPositionAsync(
                prevFrom.AddDays(-1), ct);
            prevOpening = prevOpeningRaw.Count > 0
                ? RptWinUtil.Dec(prevOpeningRaw[0].GetValueOrDefault("Balance")) : 0m;
        }
        var openingRaw = await RptQuery.CashPositionAsync(from.AddDays(-1), ct);
        var closingRaw = await RptQuery.CashPositionAsync(to, ct);
        var opening = openingRaw.Count > 0 ? RptWinUtil.Dec(openingRaw[0].GetValueOrDefault("Balance")) : 0m;
        var closing = closingRaw.Count > 0 ? RptWinUtil.Dec(closingRaw[0].GetValueOrDefault("Balance")) : 0m;

        decimal net = sections.Sum(s => RptWinUtil.Dec(s.GetValueOrDefault("Amount")));
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        void Add(string section, string item, decimal amount, decimal prev)
            => rows.Add(new Dictionary<string, object?>
            {
                ["Section"] = section, ["Item"] = item, ["Amount"] = amount,
                ["PrevAmount"] = compare ? prev : null,
                ["Change"] = compare ? amount - prev : null,
                ["ChangePct"] = compare && prev != 0 ? (amount - prev) / Math.Abs(prev) * 100m : null,
                ["SharePct"] = net != 0 ? amount / Math.Abs(net) * 100m : null
            });
        foreach (var s in sections)
        {
            var name = Convert.ToString(s.GetValueOrDefault("Section"), CultureInfo.InvariantCulture) ?? "";
            var amount = RptWinUtil.Dec(s.GetValueOrDefault("Amount"));
            Add(T("Reports.Section." + name), T("Reports.Col.Total"), amount,
                prevBySection.GetValueOrDefault(name));
        }
        Add("", T("Reports.NetChange"), net, prevNet);
        Add("", T("Reports.BeginningBalance"), opening, prevOpening);
        Add("", T("Reports.EndingBalance"), closing, opening);
        // Reconciliation: section net must equal the cash
        // position movement; a nonzero check is reported, never
        // hidden (unbalanced entries / deleted cash accounts).
        Add("", T("Reports.Col.BalanceCheck"),
            net - (closing - opening),
            prevNet - (opening - prevOpening));
        return new RptData { Columns = BuildDefinition().Columns, Rows = rows, Totals = null };
    }
}

/// <summary>
/// Closing accounts (Operations / Trading final statements).
/// One window class serves both ribbon keys; the mode comes
/// from the optional constructor argument (default Trading).
/// </summary>
public sealed class ClosingAccountsWin : FinalStmtWin, IWindowMode
{
    private readonly string _mode;
    public string Mode => _mode;
    public string ModeKey => _mode;
    public ClosingAccountsWin() : this("Trading") { }
    public ClosingAccountsWin(string mode)
        : base(string.Equals(mode, "Operations", StringComparison.OrdinalIgnoreCase)
            ? "Operations" : "Trading")
        => _mode = FinalMode;
}

// ---- merged from cod/app/src/Views/Reports/CostCenterRptWin.cs ----
/// <summary>Cost centers by purpose (Man 2026-12-25): the first
/// options window carries rich sections side by side like the
/// warehouse reports — scope (center incl. children, account,
/// account type, active only), period (from/to stacked), content
/// (revenue / expenses / other accounts, unassigned, minimum
/// amount) and display (grouping, sorting, zero rows, top N).
/// Rows show revenue, expenses, net result, margin, expense
/// share and allocation % per center (optionally per account or
/// per month), not only debit/credit.</summary>
public sealed class CostCenterRptWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string value, string key) => new(value, key);

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.CostCenterReport",
        TitleTextKey = "Reports.CostCenterReport",
        Columns = new RptCol[]
        {
            new() { Key = "CostCenter", HeaderTextKey = "Reports.Col.CostCenter", Type = RptColType.Text, Width = 110 },
            new() { Key = "CenterName", HeaderTextKey = "Reports.Col.CenterName", Type = RptColType.Text, Width = 200 },
            new() { Key = "ParentCenter", HeaderTextKey = "Reports.Col.ParentCenter", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "Level", HeaderTextKey = "Reports.Col.Level", Type = RptColType.WholeNumber, Width = 70, VisibleByDefault = false },
            new() { Key = "Period", HeaderTextKey = "Reports.Col.Period", Type = RptColType.Text, Width = 90, VisibleByDefault = false },
            new() { Key = "AccountCode", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 220, VisibleByDefault = false },
            new() { Key = "Revenue", HeaderTextKey = "Reports.Col.Revenue", Type = RptColType.Money, Width = 130 },
            new() { Key = "Expenses", HeaderTextKey = "Reports.Col.TotalExpenses", Type = RptColType.Money, Width = 130 },
            new() { Key = "NetProfit", HeaderTextKey = "Reports.Col.NetProfit", Type = RptColType.Money, Width = 130 },
            new() { Key = "MarginPct", HeaderTextKey = "Reports.Col.MarginPct", Type = RptColType.Percent, Width = 100 },
            new() { Key = "SharePct", HeaderTextKey = "Reports.Col.SharePct", Type = RptColType.Percent, Width = 100 },
            new() { Key = "AllocationPct", HeaderTextKey = "Reports.Col.AllocationPct", Type = RptColType.Percent, Width = 110, VisibleByDefault = false },
            new() { Key = "ExpenseAccount", HeaderTextKey = "CostCenter.ExpenseAccount", Type = RptColType.Text, Width = 150, VisibleByDefault = false },
            new() { Key = "RevenueAccount", HeaderTextKey = "CostCenter.RevenueAccount", Type = RptColType.Text, Width = 150, VisibleByDefault = false },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120, VisibleByDefault = false },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120, VisibleByDefault = false },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 120 },
            new() { Key = "EntryCount", HeaderTextKey = "Reports.Col.LineCount", Type = RptColType.WholeNumber, Width = 90, VisibleByDefault = false },
            new() { Key = "LineCount", HeaderTextKey = "Reports.Col.Count", Type = RptColType.WholeNumber, Width = 90 }
        },
        Filters = new RptFlt[]
        {
            // Scope section
            new() { Key = "Center", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "AccountCode", LabelTextKey = "Reports.Filter.AccountCode", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "AccountType", LabelTextKey = "Reports.CcRpt.AccountType", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Scope",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("REVENUE", "Reports.CcRpt.TypeRevenue"), Choice("EXPENSE", "Reports.CcRpt.TypeExpense"), Choice("ASSET", "Reports.CcRpt.TypeAsset"), Choice("LIABILITY", "Reports.CcRpt.TypeLiability"), Choice("EQUITY", "Reports.CcRpt.TypeEquity") } },
            new() { Key = "IncludeChildren", LabelTextKey = "Reports.CcRpt.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "OnlyActive", LabelTextKey = "Reports.CcRpt.OnlyActive", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            // Period section (from/to stacked by RptBase)
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            // Content section: which account families feed the report
            new() { Key = "ShowRevenue", LabelTextKey = "Reports.Col.Revenue", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "ShowExpenses", LabelTextKey = "Reports.Col.TotalExpenses", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "ShowOther", LabelTextKey = "Reports.CcRpt.OtherAccounts", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "IncludeUnassigned", LabelTextKey = "Reports.CcRpt.IncludeUnassigned", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "MinAmount", LabelTextKey = "Reports.CcRpt.MinAmount", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            // Display section
            new() { Key = "GroupBy", LabelTextKey = "Reports.CcRpt.GroupBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Center", "Reports.CcRpt.ByCenter"), Choice("CenterAccount", "Reports.CcRpt.ByCenterAccount"), Choice("Account", "Reports.CcRpt.ByAccount"), Choice("Period", "Reports.CcRpt.ByPeriod") } },
            new() { Key = "SortBy", LabelTextKey = "Reports.Filter.Ranking", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Code", "Reports.CcRpt.SortCode"), Choice("Expenses", "Reports.Col.TotalExpenses"), Choice("Revenue", "Reports.Col.Revenue"), Choice("Profit", "Reports.Col.NetProfit") } },
            new() { Key = "ShowZero", LabelTextKey = "Reports.CcRpt.ShowZero", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "Top", LabelTextKey = "Reports.Filter.Top", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Display" }
        }
    };

    private static bool Check(RptFltValues f, string key, bool fallback)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    private static decimal Num(RptFltValues f, string key)
        => decimal.TryParse(f.GetString(key), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : 0m;

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var flt = new CcRptFlt(
            Center: filters.GetString("Center"),
            IncludeChildren: Check(filters, "IncludeChildren", true),
            AccountCode: filters.GetString("AccountCode"),
            AccountType: filters.GetString("AccountType"),
            OnlyActive: Check(filters, "OnlyActive", true),
            ShowRevenue: Check(filters, "ShowRevenue", true),
            ShowExpenses: Check(filters, "ShowExpenses", true),
            ShowOther: Check(filters, "ShowOther", true),
            IncludeUnassigned: Check(filters, "IncludeUnassigned", false),
            MinAmount: Num(filters, "MinAmount"),
            GroupBy: filters.GetString("GroupBy") ?? "Center",
            SortBy: filters.GetString("SortBy") ?? "Code",
            ShowZero: Check(filters, "ShowZero", false),
            Top: (int)Num(filters, "Top"));
        var raw = await RptQuery.CostCenterReportAsync(from, to, flt, ct);
        var def = BuildDefinition();
        var arabic = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);
        var rows = raw.Select(r =>
        {
            var row = new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase);
            var ar = Convert.ToString(r.GetValueOrDefault("CenterNameAr"), CultureInfo.InvariantCulture);
            var en = Convert.ToString(r.GetValueOrDefault("CenterNameEn"), CultureInfo.InvariantCulture);
            row["CenterName"] = arabic && !string.IsNullOrWhiteSpace(ar) ? ar : en;
            if (!arabic && !string.IsNullOrWhiteSpace(Convert.ToString(r.GetValueOrDefault("AccountNameEn"), CultureInfo.InvariantCulture)))
                row["AccountName"] = r.GetValueOrDefault("AccountNameEn");
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "CostCenter",
                "MarginPct", "SharePct", "AllocationPct", "Level")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/CostCenterTrialWin.cs ----
/// <summary>Trial balance per cost center and account.</summary>
public sealed class CostCenterTrialWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.CostCenterBalance",
        TitleTextKey = "Reports.CostCenterBalance",
        Columns = new RptCol[]
        {
            new() { Key = "CostCenter", HeaderTextKey = "Reports.Col.CostCenter", Type = RptColType.Text, Width = 150 },
            new() { Key = "AccountCode", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 240 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120 },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120 },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 120 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.CostCenterTrialAsync(from, to, ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "AccountName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/EndOfPeriodWin.cs ----
/// <summary>Stock balances as of a date: movements summed up to the chosen date, valued at movement cost.</summary>
public sealed class EndOfPeriodWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.EndOfPeriod",
        TitleTextKey = "Reports.EndOfPeriod",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 70 },
            new() { Key = "QtyIn", HeaderTextKey = "Reports.Col.QtyIn", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "QtyOut", HeaderTextKey = "Reports.Col.QtyOut", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "AvgCost", HeaderTextKey = "Reports.Col.AvgCost", Type = RptColType.Money, Width = 100, Format = "N4" },
            new() { Key = "Value", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 120 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "AsOf", LabelTextKey = "Reports.Filter.AsOf", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var asOf = filters.GetDateOr("AsOf", AppClock.Today);
        var raw = await RptQuery.EndOfPeriodAsync(asOf, ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName", "AvgCost")
        };
    }
}

/// <summary>Income Statement / Profit &amp; Loss (final statement).</summary>
public sealed class IncStmtWin : FinalStmtWin
{
    public IncStmtWin() : base("IncomeStatement") { }
}

// ---- merged from cod/app/src/Views/Reports/JrnListWin.cs ----
/// <summary>
/// General journal (Man 2026-12-25): the chronological register of
/// every voucher in the database and every movement that affects
/// the accounts — deferred and non-deferred alike. Rich filters in
/// the top section, side-by-side sections like the warehouse and
/// ledger reports; double-click opens the source operation.
/// </summary>
public sealed class JrnListWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string value, string key) => new(value, key);

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Fin.JournalList",
        TitleTextKey = "Reports.JournalList",
        Columns = new RptCol[]
        {
            new() { Key = "EntryDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 140 },
            new() { Key = "SourceKind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 90 },
            new() { Key = "SourceDocNo", HeaderTextKey = "Reports.Col.OriginalDocNo", Type = RptColType.Text, Width = 130 },
            new() { Key = "AccountCode", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Description", HeaderTextKey = "Reports.Col.Description", Type = RptColType.Text, Width = 280 },
            new() { Key = "CounterAccount", HeaderTextKey = "Reports.Col.CounterAccount", Type = RptColType.Text, Width = 130 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 180 },
            new() { Key = "CostCenter", HeaderTextKey = "Reports.Col.CostCenter", Type = RptColType.Text, Width = 110 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "EntryDiff", HeaderTextKey = "Reports.Jr.EntryDiff", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 100 },
            new() { Key = "LineNo", HeaderTextKey = "Reports.Jr.LineNo", Type = RptColType.WholeNumber, Width = 70, VisibleByDefault = false },
            new() { Key = "LineCount", HeaderTextKey = "Reports.Jr.LineCount", Type = RptColType.WholeNumber, Width = 80, VisibleByDefault = false },
            new() { Key = "EntryDebit", HeaderTextKey = "Reports.Jr.EntryDebit", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
            new() { Key = "EntryCredit", HeaderTextKey = "Reports.Jr.EntryCredit", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
            new() { Key = "Reference", HeaderTextKey = "Reports.Col.Reference", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "Note", HeaderTextKey = "Reports.Col.Note", Type = RptColType.Text, Width = 200, VisibleByDefault = false },
            new() { Key = "InvoiceRef", HeaderTextKey = "Reports.Col.InvoiceRef", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "CostCenterName", HeaderTextKey = "Reports.Col.CenterName", Type = RptColType.Text, Width = 160, VisibleByDefault = false },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 80, VisibleByDefault = false },
            new() { Key = "Rate", HeaderTextKey = "Reports.Col.Rate", Type = RptColType.FractionalNumber, Width = 90, Format = "N4", VisibleByDefault = false },
            new() { Key = "OrigDebit", HeaderTextKey = "Reports.Col.OrigDebit", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
            new() { Key = "OrigCredit", HeaderTextKey = "Reports.Col.OrigCredit", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
            new() { Key = "AccountType", HeaderTextKey = "Reports.CcRpt.AccountType", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "AuditMark", HeaderTextKey = "Reports.Col.AuditMark", Type = RptColType.Text, Width = 90, VisibleByDefault = false },
            new() { Key = "CreatedBy", HeaderTextKey = "Reports.Col.CreatedBy", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "PostedBy", HeaderTextKey = "Reports.Col.PostedBy", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
        },
        Filters = new RptFlt[]
        {
            // Scope
            new() { Key = "Account", LabelTextKey = "Reports.Filter.AccountCode", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "IncludeChildren", LabelTextKey = "Reports.Gl.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "AccountType", LabelTextKey = "Reports.CcRpt.AccountType", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Scope",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("ASSET", "Reports.CcRpt.TypeAsset"), Choice("LIABILITY", "Reports.CcRpt.TypeLiability"), Choice("EQUITY", "Reports.CcRpt.TypeEquity"), Choice("REVENUE", "Reports.CcRpt.TypeRevenue"), Choice("EXPENSE", "Reports.CcRpt.TypeExpense") } },
            new() { Key = "CounterAccount", LabelTextKey = "Reports.Col.CounterAccount", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Supplier", LabelTextKey = "Reports.Filter.Supplier", Kind = RptFltKind.Supplier, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenterChildren", LabelTextKey = "Reports.CcRpt.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency, TabTextKey = "Reports.CcRpt.Scope" },
            // Period and status (from/to stacked by RptBase). Default
            // All: every voucher in the database shows, draft included.
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Period",
                Choices = new[] { Choice("All", "Reports.Filter.All"), Choice("Posted", "Reports.DocStatusPosted"), Choice("Draft", "Reports.DocStatusDraft"), Choice("Reversed", "Reports.Gl.Reversed") } },
            new() { Key = "CreatedBy", LabelTextKey = "Reports.Col.CreatedBy", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Period" },
            // Sources: every family on by default — deferred and
            // non-deferred movements alike.
            new() { Key = "DocNo", LabelTextKey = "Reports.Col.DocNo", Kind = RptFltKind.Text, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcSales", LabelTextKey = "Reports.Gl.SrcSales", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcPurchases", LabelTextKey = "Reports.Gl.SrcPurchases", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcVouchers", LabelTextKey = "Reports.Gl.SrcVouchers", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcCheques", LabelTextKey = "Reports.Gl.SrcCheques", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            new() { Key = "SrcManual", LabelTextKey = "Reports.Gl.SrcManual", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.Section.Sources" },
            // Values and search
            new() { Key = "AmountFrom", LabelTextKey = "Reports.Gl.AmountFrom", Kind = RptFltKind.Number, TabTextKey = "Reports.Section.Values" },
            new() { Key = "AmountTo", LabelTextKey = "Reports.Gl.AmountTo", Kind = RptFltKind.Number, TabTextKey = "Reports.Section.Values" },
            new() { Key = "Side", LabelTextKey = "Reports.Gl.Side", Kind = RptFltKind.Choice, TabTextKey = "Reports.Section.Values",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("Debit", "Reports.Col.Debit"), Choice("Credit", "Reports.Col.Credit") } },
            new() { Key = "Search", LabelTextKey = "Reports.Section.Search", Kind = RptFltKind.Text, TabTextKey = "Reports.Section.Search" },
            // Display and grouping
            new() { Key = "GroupBy", LabelTextKey = "Reports.CcRpt.GroupBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Detail", "Reports.Gl.ByDetail"), Choice("Entry", "Reports.Gl.ByEntry"), Choice("Day", "Reports.Jr.ByDay"), Choice("Source", "Reports.Jr.BySource"), Choice("Month", "Reports.Gl.ByMonth") } },
            new() { Key = "NewestFirst", LabelTextKey = "Reports.Jr.NewestFirst", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "UnbalancedOnly", LabelTextKey = "Reports.Jr.UnbalancedOnly", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "ShowZeroLines", LabelTextKey = "Reports.Gl.ShowZeroLines", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "Limit", LabelTextKey = "Reports.Filter.Limit", Kind = RptFltKind.Number, DefaultValue = "5000", TabTextKey = "Reports.CcRpt.Display" },
        }
    };

    private static bool Check(RptFltValues f, string key, bool fallback)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    private static decimal? Num(RptFltValues f, string key)
        => decimal.TryParse(f.GetString(key), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string Text(IReadOnlyDictionary<string, object?> r, string key)
        => Convert.ToString(r.GetValueOrDefault(key), CultureInfo.InvariantCulture) ?? string.Empty;

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var limit = (int)(Num(filters, "Limit") ?? 5000m);
        var flt = new JrFlt(
            Account: filters.GetString("Account"),
            IncludeChildren: Check(filters, "IncludeChildren", true),
            AccountType: filters.GetString("AccountType"),
            CounterAccount: filters.GetString("CounterAccount"),
            Customer: filters.GetString("Customer"),
            Supplier: filters.GetString("Supplier"),
            CostCenter: filters.GetString("CostCenter"),
            CostCenterChildren: Check(filters, "CostCenterChildren", true),
            Currency: filters.GetString("Currency"),
            DocNo: filters.GetString("DocNo"),
            Search: filters.GetString("Search"),
            Status: filters.GetString("Status") ?? "All",
            Side: filters.GetString("Side") ?? string.Empty,
            AmountFrom: Num(filters, "AmountFrom"),
            AmountTo: Num(filters, "AmountTo"),
            CreatedBy: filters.GetString("CreatedBy"),
            SrcSales: Check(filters, "SrcSales", true),
            SrcPurchases: Check(filters, "SrcPurchases", true),
            SrcVouchers: Check(filters, "SrcVouchers", true),
            SrcCheques: Check(filters, "SrcCheques", true),
            SrcManual: Check(filters, "SrcManual", true),
            ShowZeroLines: Check(filters, "ShowZeroLines", false),
            UnbalancedOnly: Check(filters, "UnbalancedOnly", false),
            GroupBy: filters.GetString("GroupBy") ?? "Detail",
            NewestFirst: Check(filters, "NewestFirst", false),
            Limit: limit);
        var raw = await RptQuery.GeneralJournalAsync(from, to, flt, ct);
        var truncated = limit > 0 && raw.Count > limit;
        var lines = (truncated ? raw.Take(limit) : raw).ToList();
        var arabic = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);

        Dictionary<string, object?> Map(IReadOnlyDictionary<string, object?> r)
        {
            var row = new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase);
            if (!arabic && !string.IsNullOrWhiteSpace(Text(r, "AccountNameEn")))
                row["AccountName"] = Text(r, "AccountNameEn");
            row["Status"] = Text(r, "Status") switch
            {
                "Draft" => T("Reports.DocStatusDraft"),
                "Reversed" => T("Reports.Gl.Reversed"),
                "Posted" => T("Reports.DocStatusPosted"),
                var other => other
            };
            // Double-click opens the source operation (DocOpen):
            // source kind/id when the entry came from a document,
            // otherwise the journal voucher itself.
            var kind = Text(r, "SourceKind");
            row["_DocKind"] = kind.Length > 0 ? kind : "JV";
            row["_DocNo"] = Text(r, "SourceDocNo").Length > 0 ? Text(r, "SourceDocNo") : Text(r, "DocNo");
            row["_JournalNo"] = Text(r, "DocNo");
            if (long.TryParse(Text(r, "SourceDocId"), out var docId))
                row["_DocId"] = docId;
            return row;
        }

        var mapped = lines.Select(Map).ToList();
        var rows = flt.GroupBy switch
        {
            "Entry" => GroupRows(mapped, r => Text(r, "EntryId")),
            "Day" => GroupRows(mapped, r => DateKey(r, "yyyy-MM-dd")),
            "Source" => GroupRows(mapped, r => Text(r, "SourceKind")),
            "Month" => GroupRows(mapped, r => DateKey(r, "yyyy-MM")),
            _ => mapped.Cast<IReadOnlyDictionary<string, object?>>().ToList()
        };
        var totals = new Dictionary<string, object?>
        {
            ["Description"] = T("Reports.Totals"),
            ["Debit"] = rows.Sum(r => ToDec(r.GetValueOrDefault("Debit"))),
            ["Credit"] = rows.Sum(r => ToDec(r.GetValueOrDefault("Credit"))),
            ["EntryDiff"] = rows.Sum(r => ToDec(r.GetValueOrDefault("Debit")))
                            - rows.Sum(r => ToDec(r.GetValueOrDefault("Credit"))),
        };
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = totals,
            StatusNote = truncated ? Tf("Reports.TruncatedNote", limit) : null
        };
    }

    private static string DateKey(IReadOnlyDictionary<string, object?> r, string format)
        => r.GetValueOrDefault("EntryDate") is DateTime d
            ? d.ToString(format, CultureInfo.InvariantCulture)
            : Text(r, "EntryDate")[..Math.Min(format.Length, Text(r, "EntryDate").Length)];

    private static List<IReadOnlyDictionary<string, object?>> GroupRows(
        List<Dictionary<string, object?>> mapped,
        Func<IReadOnlyDictionary<string, object?>, string> keyOf)
    {
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var group in mapped.GroupBy(keyOf))
        {
            var first = group.First();
            var debit = group.Sum(r => ToDec(r.GetValueOrDefault("Debit")));
            var credit = group.Sum(r => ToDec(r.GetValueOrDefault("Credit")));
            var row = new Dictionary<string, object?>(first, StringComparer.OrdinalIgnoreCase)
            {
                ["Debit"] = debit,
                ["Credit"] = credit,
                ["OrigDebit"] = group.Sum(r => ToDec(r.GetValueOrDefault("OrigDebit"))),
                ["OrigCredit"] = group.Sum(r => ToDec(r.GetValueOrDefault("OrigCredit"))),
                ["EntryDebit"] = debit,
                ["EntryCredit"] = credit,
                ["EntryDiff"] = debit - credit,
                ["LineCount"] = group.Count(),
            };
            rows.Add(row);
        }
        return rows;
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/TrialBalanceWin.cs ----
/// <summary>
/// Trial balance (Man 2026-12-25 rebuild): a very important
/// report listing EVERY account of the chart, columns after the
/// account exactly Debit, Credit, Debit balance, Credit
/// balance. NO start/options window — it opens directly with
/// rich integrated top filters in sections side by side like
/// the other account reports (Al-Ameen trial balance + ERPNext
/// trial balance + Odoo trial balance, ShouTech shape; see
/// docs/TRIAL_BALANCE_RESEARCH_2026-12-25.md). Opening split,
/// type/level/parent and movement audit fields ride as hidden
/// columns. Main accounts roll up their children; totals sum
/// last-level accounts only, so total debit balances must equal
/// total credit balances when the books balance — the status
/// line says so, or names the difference. Double-click opens
/// the ledger of the clicked account for the same period.
/// </summary>
public sealed class TrialBalanceWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string value, string key) => new(value, key);

    // Man 2026-12-25: no start window for the trial balance.
    protected override bool ShowOptionsOnOpen => false;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Fin.TrialBalance",
        TitleTextKey = "Reports.TrialBalance",
        Columns = new RptCol[]
        {
            new() { Key = "Code", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "Name", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 280 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "DebitBalance", HeaderTextKey = "Reports.Col.DebitBalance", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "CreditBalance", HeaderTextKey = "Reports.Col.CreditBalance", Type = RptColType.Money, Width = 140, Format = "N2" },
            new() { Key = "OpeningDebit", HeaderTextKey = "Reports.Col.OpeningDebit", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
            new() { Key = "OpeningCredit", HeaderTextKey = "Reports.Col.OpeningCredit", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
            new() { Key = "Opening", HeaderTextKey = "Reports.Col.OpeningBalance", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 130, Format = "N2", VisibleByDefault = false },
            new() { Key = "BalanceCheck", HeaderTextKey = "Reports.Col.BalanceCheck", Type = RptColType.Money, Width = 140, Format = "N2", VisibleByDefault = false },
            new() { Key = "AccountType", HeaderTextKey = "Reports.CcRpt.AccountType", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "ParentCode", HeaderTextKey = "Reports.Col.ParentAccount", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "AccountLevel", HeaderTextKey = "Reports.Col.Level", Type = RptColType.WholeNumber, Width = 70, VisibleByDefault = false },
            new() { Key = "LineCount", HeaderTextKey = "Reports.Col.LineCount", Type = RptColType.WholeNumber, Width = 90, VisibleByDefault = false },
            new() { Key = "LastMovement", HeaderTextKey = "Reports.Col.LastMovement", Type = RptColType.Date, Width = 110, VisibleByDefault = false },
        },
        Filters = new RptFlt[]
        {
            // Scope
            new() { Key = "Account", LabelTextKey = "Reports.Filter.AccountCode", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "IncludeChildren", LabelTextKey = "Reports.Gl.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "AccountType", LabelTextKey = "Reports.CcRpt.AccountType", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Scope",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("ASSET", "Reports.CcRpt.TypeAsset"), Choice("LIABILITY", "Reports.CcRpt.TypeLiability"), Choice("EQUITY", "Reports.CcRpt.TypeEquity"), Choice("REVENUE", "Reports.CcRpt.TypeRevenue"), Choice("EXPENSE", "Reports.CcRpt.TypeExpense") } },
            new() { Key = "Level", LabelTextKey = "Reports.Col.Level", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Supplier", LabelTextKey = "Reports.Filter.Supplier", Kind = RptFltKind.Supplier, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "CostCenterChildren", LabelTextKey = "Reports.CcRpt.IncludeChildren", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "ActiveOnly", LabelTextKey = "Reports.Tb.ActiveOnly", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Scope" },
            // Period and status (from/to stacked by RptBase)
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Period",
                Choices = new[] { Choice("Posted", "Reports.DocStatusPosted"), Choice("Draft", "Reports.DocStatusDraft"), Choice("Reversed", "Reports.Gl.Reversed"), Choice("All", "Reports.Filter.All") } },
            // Search
            new() { Key = "Search", LabelTextKey = "Reports.Filter.SearchText", Kind = RptFltKind.Text, TabTextKey = "Reports.Section.Search" },
            // Display (Al-Ameen main/sub, balanced/empty accounts)
            new() { Key = "ShowMain", LabelTextKey = "Reports.Tb.ShowMain", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "ShowSub", LabelTextKey = "Reports.Tb.ShowSub", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "ShowEmpty", LabelTextKey = "Reports.Tb.ShowEmpty", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "ShowBalanced", LabelTextKey = "Reports.Tb.ShowBalanced", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "Side", LabelTextKey = "Reports.Gl.Side", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("Debit", "Reports.Col.DebitBalance"), Choice("Credit", "Reports.Col.CreditBalance") } },
            new() { Key = "MinBalance", LabelTextKey = "Reports.Tb.MinBalance", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Display" },
            new() { Key = "SortBy", LabelTextKey = "Reports.Tb.SortBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Code", "Reports.Tb.SortCode"), Choice("DebitBalance", "Reports.Col.DebitBalance"), Choice("CreditBalance", "Reports.Col.CreditBalance"), Choice("Name", "Reports.Col.AccountName") } },
        }
    };

    private static bool Check(RptFltValues f, string key, bool fallback)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    private static decimal? Num(RptFltValues f, string key)
        => decimal.TryParse(f.GetString(key), NumberStyles.Any, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static string Text(IReadOnlyDictionary<string, object?> r, string key)
        => Convert.ToString(r.GetValueOrDefault(key), CultureInfo.InvariantCulture) ?? string.Empty;

    /// <summary>Western digits only (Man rule): typed Arabic-Indic
    /// digits in the account/search fields still find the account.</summary>
    private static string? Western(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return value;
        var chars = value.Trim().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] >= '٠' && chars[i] <= '٩')
                chars[i] = (char)('0' + chars[i] - '٠');
            else if (chars[i] >= '۰' && chars[i] <= '۹')
                chars[i] = (char)('0' + chars[i] - '۰');
        }
        return new string(chars);
    }

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        if (DeniedIfNoPermission(
                PermCat.Accounting.TrialBalanceView,
                "Reports.PermissionDenied") is { } denied)
            return denied;
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var flt = new TbFlt(
            Account: Western(filters.GetString("Account")),
            IncludeChildren: Check(filters, "IncludeChildren", true),
            AccountType: filters.GetString("AccountType"),
            Level: Num(filters, "Level") is { } level ? (int)level : null,
            Customer: filters.GetString("Customer"),
            Supplier: filters.GetString("Supplier"),
            CostCenter: filters.GetString("CostCenter"),
            CostCenterChildren: Check(filters, "CostCenterChildren", true),
            Currency: filters.GetString("Currency"),
            ActiveOnly: Check(filters, "ActiveOnly", false),
            Status: filters.GetString("Status") ?? "Posted",
            Search: Western(filters.GetString("Search")));
        var raw = await RptQuery.TrialBalanceAsync(from, to, flt, ct);
        var arabic = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);

        // One mutable row per account with its OWN figures first;
        // main accounts then roll up their children (deepest level
        // first), so a parent shows the total of its sub-accounts
        // exactly like Al-Ameen Main Accounts / ERPNext groups.
        var rows = raw.Select(r => new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["Code"] = Text(r, "Code"),
            ["Name"] = !arabic && Text(r, "NameEn").Length > 0 ? Text(r, "NameEn") : Text(r, "Name"),
            ["OpeningDebit"] = ToDec(r.GetValueOrDefault("OpeningDebit")),
            ["OpeningCredit"] = ToDec(r.GetValueOrDefault("OpeningCredit")),
            ["Debit"] = ToDec(r.GetValueOrDefault("Debit")),
            ["Credit"] = ToDec(r.GetValueOrDefault("Credit")),
            ["AccountType"] = Text(r, "AccountType"),
            ["ParentCode"] = Text(r, "ParentCode"),
            ["AccountLevel"] = (int)ToDec(r.GetValueOrDefault("AccountLevel")),
            ["HasChildren"] = ToDec(r.GetValueOrDefault("HasChildren")) != 0m,
            ["IsActive"] = ToDec(r.GetValueOrDefault("IsActive")) != 0m,
            ["CustomerMatch"] = ToDec(r.GetValueOrDefault("CustomerMatch")) != 0m,
            ["SupplierMatch"] = ToDec(r.GetValueOrDefault("SupplierMatch")) != 0m,
            ["LineCount"] = (int)ToDec(r.GetValueOrDefault("LineCount")),
            ["LastMovement"] = r.GetValueOrDefault("LastMovement"),
            ["OwnOpening"] = ToDec(r.GetValueOrDefault("OpeningDebit"))
                             - ToDec(r.GetValueOrDefault("OpeningCredit")),
            ["OwnDebit"] = ToDec(r.GetValueOrDefault("Debit")),
            ["OwnCredit"] = ToDec(r.GetValueOrDefault("Credit")),
        }).ToList();
        var byCode = rows.ToDictionary(r => Text(r, "Code"), StringComparer.Ordinal);
        foreach (var row in rows.OrderByDescending(r => (int)r["AccountLevel"]!))
        {
            var parentCode = Text(row, "ParentCode");
            if (parentCode.Length == 0 || !byCode.TryGetValue(parentCode, out var parent))
                continue;
            foreach (var key in new[] { "OpeningDebit", "OpeningCredit", "Debit", "Credit" })
                parent[key] = ToDec(parent[key]) + ToDec(row[key]);
            parent["LineCount"] = (int)parent["LineCount"]! + (int)row["LineCount"]!;
            if (row["LastMovement"] is { } last &&
                (parent["LastMovement"] is not { } parentLast ||
                 string.CompareOrdinal(Convert.ToString(last, CultureInfo.InvariantCulture),
                     Convert.ToString(parentLast, CultureInfo.InvariantCulture)) > 0))
                parent["LastMovement"] = last;
        }
        foreach (var row in rows)
        {
            var opening = ToDec(row["OpeningDebit"]) - ToDec(row["OpeningCredit"]);
            var balance = opening + ToDec(row["Debit"]) - ToDec(row["Credit"]);
            row["Opening"] = opening;
            row["Balance"] = balance;
            row["DebitBalance"] = balance > 0m ? balance : 0m;
            row["CreditBalance"] = balance < 0m ? -balance : 0m;
            row["BalanceCheck"] = ToDec(row["DebitBalance"]) - ToDec(row["CreditBalance"]);
        }

        // Display selection AFTER roll-up (the query returns the
        // whole chart): account (exact code first, else code/name
        // search, children from the real parent chain), type,
        // level, active, party account and search select rows
        // without stripping the children a main account carries.
        var childrenOf = rows.Where(r => Text(r, "ParentCode").Length > 0)
            .GroupBy(r => Text(r, "ParentCode"), StringComparer.Ordinal)
            .ToDictionary(g => g.Key,
                g => g.Select(r => Text(r, "Code")).ToList(),
                StringComparer.Ordinal);
        IEnumerable<string> SubtreeCodes(string code)
        {
            var stack = new Stack<string>();
            stack.Push(code);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (!seen.Add(current))
                    continue;
                yield return current;
                if (childrenOf.TryGetValue(current, out var kids))
                    foreach (var kid in kids)
                        stack.Push(kid);
            }
        }
        bool MatchesText(Dictionary<string, object?> r, string term)
            => Text(r, "Code").Contains(term, StringComparison.OrdinalIgnoreCase)
               || Text(r, "Name").Contains(term, StringComparison.OrdinalIgnoreCase);
        var accountTerm = flt.Account?.Trim() ?? string.Empty;
        var exact = rows.FirstOrDefault(r => string.Equals(
            Text(r, "Code"), accountTerm, StringComparison.OrdinalIgnoreCase));
        var accountSelected = new HashSet<string>(StringComparer.Ordinal);
        if (accountTerm.Length == 0)
        {
            foreach (var r in rows)
                accountSelected.Add(Text(r, "Code"));
        }
        else
        {
            var seeds = exact is not null
                ? new[] { exact }
                : rows.Where(r => MatchesText(r, accountTerm)).ToArray();
            foreach (var seed in seeds)
            {
                accountSelected.Add(Text(seed, "Code"));
                if (flt.IncludeChildren)
                    foreach (var code in SubtreeCodes(Text(seed, "Code")))
                        accountSelected.Add(code);
            }
        }
        var searchTerm = flt.Search?.Trim() ?? string.Empty;
        var selected = rows.Where(r =>
            accountSelected.Contains(Text(r, "Code"))
            && (string.IsNullOrWhiteSpace(flt.AccountType)
                || string.Equals(Text(r, "AccountType"), flt.AccountType.Trim(),
                    StringComparison.OrdinalIgnoreCase))
            && (flt.Level is not { } lvl || (int)r["AccountLevel"]! == lvl)
            && (!flt.ActiveOnly || (bool)r["IsActive"]!)
            && (string.IsNullOrWhiteSpace(flt.Customer) || (bool)r["CustomerMatch"]!)
            && (string.IsNullOrWhiteSpace(flt.Supplier) || (bool)r["SupplierMatch"]!)
            && (searchTerm.Length == 0 || MatchesText(r, searchTerm)))
            .ToList();
        var selectedCodes = selected.Select(r => Text(r, "Code"))
            .ToHashSet(StringComparer.Ordinal);
        bool HasSelectedAncestor(Dictionary<string, object?> r)
        {
            var parent = Text(r, "ParentCode");
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (parent.Length > 0 && seen.Add(parent))
            {
                if (selectedCodes.Contains(parent))
                    return true;
                parent = byCode.TryGetValue(parent, out var par)
                    ? Text(par, "ParentCode") : string.Empty;
            }
            return false;
        }
        // Totals: movement sums the topmost selected rows (rolled,
        // so a parent is never added with its children, and a
        // level/party selection still carries full subtree
        // movement); debit/credit BALANCE totals split each
        // account's own balance under those topmost rows, tying
        // to the leaf split. Hiding main/sub/empty/balanced rows
        // never changes the totals.
        var topmost = selected.Where(r => !HasSelectedAncestor(r)).ToList();
        var covered = topmost
            .SelectMany(r => SubtreeCodes(Text(r, "Code")))
            .ToHashSet(StringComparer.Ordinal);
        var ownBalances = rows
            .Where(r => covered.Contains(Text(r, "Code")))
            .Select(r => ToDec(r["OwnOpening"]) + ToDec(r["OwnDebit"])
                         - ToDec(r["OwnCredit"]))
            .ToList();
        var totals = new Dictionary<string, object?>
        {
            ["Code"] = "",
            ["Name"] = T("Reports.Totals"),
            ["OpeningDebit"] = topmost.Sum(r => ToDec(r["OpeningDebit"])),
            ["OpeningCredit"] = topmost.Sum(r => ToDec(r["OpeningCredit"])),
            ["Opening"] = topmost.Sum(r => ToDec(r["Opening"])),
            ["Debit"] = topmost.Sum(r => ToDec(r["Debit"])),
            ["Credit"] = topmost.Sum(r => ToDec(r["Credit"])),
            ["DebitBalance"] = ownBalances.Where(b => b > 0m).Sum(),
            ["CreditBalance"] = -ownBalances.Where(b => b < 0m).Sum(),
            ["Balance"] = topmost.Sum(r => ToDec(r["Balance"])),
        };
        totals["BalanceCheck"] = ToDec(totals["DebitBalance"]) - ToDec(totals["CreditBalance"]);

        var showMain = Check(filters, "ShowMain", true);
        var showSub = Check(filters, "ShowSub", true);
        var showEmpty = Check(filters, "ShowEmpty", true);
        var showBalanced = Check(filters, "ShowBalanced", true);
        var side = filters.GetString("Side") ?? string.Empty;
        var minBalance = Num(filters, "MinBalance") ?? 0m;
        var visible = selected.Where(r =>
        {
            var isMain = (bool)r["HasChildren"]!;
            if (isMain && !showMain) return false;
            if (!isMain && !showSub) return false;
            var empty = ToDec(r["Opening"]) == 0m && ToDec(r["Debit"]) == 0m && ToDec(r["Credit"]) == 0m;
            if (empty && !showEmpty) return false;
            var balanced = !empty && ToDec(r["Balance"]) == 0m;
            if (balanced && !showBalanced) return false;
            if (side == "Debit" && ToDec(r["DebitBalance"]) <= 0m) return false;
            if (side == "Credit" && ToDec(r["CreditBalance"]) <= 0m) return false;
            if (minBalance > 0m && Math.Abs(ToDec(r["Balance"])) < minBalance) return false;
            return true;
        }).ToList();
        visible = (filters.GetString("SortBy") ?? "Code") switch
        {
            "DebitBalance" => visible.OrderByDescending(r => ToDec(r["DebitBalance"]))
                .ThenBy(r => Text(r, "Code"), StringComparer.Ordinal).ToList(),
            "CreditBalance" => visible.OrderByDescending(r => ToDec(r["CreditBalance"]))
                .ThenBy(r => Text(r, "Code"), StringComparer.Ordinal).ToList(),
            "Name" => visible.OrderBy(r => Text(r, "Name"), StringComparer.OrdinalIgnoreCase)
                .ThenBy(r => Text(r, "Code"), StringComparer.Ordinal).ToList(),
            _ => visible.OrderBy(r => Text(r, "Code"), StringComparer.Ordinal).ToList()
        };

        var check = ToDec(totals["BalanceCheck"]);
        var note = Math.Abs(check) <= 0.005m
            ? T("Reports.Tb.Balanced")
            : Tf("Reports.Tb.Unbalanced", check.ToString("N2", CultureInfo.InvariantCulture));
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = visible.Cast<IReadOnlyDictionary<string, object?>>().ToList(),
            Totals = totals,
            StatusNote = note
        };
    }

    /// <summary>Double-click: the ledger of the clicked account
    /// for the trial-balance period (aggregated row, no single
    /// source document).</summary>
    protected override void OnRowDrill(IReadOnlyDictionary<string, object?> row)
    {
        var code = Text(row, "Code");
        if (code.Length == 0)
            return;
        var filters = CurrentFilters();
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        new AccStmtWin(code, from, to,
            filters.GetString("CostCenter"),
            filters.GetString("Currency"),
            filters.GetString("Status")).Show();
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

/// <summary>Currency balance: posted GL totals grouped by entry currency.</summary>
public sealed class CurrencyBalWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Fin.CurrencyBalances",
        TitleTextKey = "Reports.CurrencyBalances",
        Columns = new RptCol[]
        {
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 100 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "BaseDebit", HeaderTextKey = "Reports.Col.BaseDebit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "BaseCredit", HeaderTextKey = "Reports.Col.BaseCredit", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "BaseBalance", HeaderTextKey = "Reports.Col.BaseBalance", Type = RptColType.Money, Width = 130, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.CurrencyBalancesAsync(from, to, ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Currency") };
    }
}
