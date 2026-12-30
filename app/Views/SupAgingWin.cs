using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views.Reports;

// ---- merged from cod/app/src/Views/Reports/CollectionRatesWin.cs ----
/// <summary>Per customer: invoiced vs collected from the party ledger, with collection percentage.</summary>
public sealed class CollectionRatesWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string v, string k) => new(v, k);

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.CollectionRates",
        TitleTextKey = "Reports.CollectionRates",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Invoiced", HeaderTextKey = "Reports.Col.Invoiced", Type = RptColType.Money, Width = 130 },
            new() { Key = "Collected", HeaderTextKey = "Reports.Col.Collected", Type = RptColType.Money, Width = 130 },
            new() { Key = "Balance", HeaderTextKey = "AcctAn.Outstanding", Type = RptColType.Money, Width = 120 },
            new() { Key = "CollectionPct", HeaderTextKey = "Reports.Col.CollectionPct", Type = RptColType.Percent, Width = 110 },
            new() { Key = "InvoiceCount", HeaderTextKey = "AcctAn.InvoiceCount", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "PaymentCount", HeaderTextKey = "AcctAn.PaymentCount", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "LastInvoiceDate", HeaderTextKey = "AcctAn.LastInvoice", Type = RptColType.Date, Width = 110 },
            new() { Key = "LastPaymentDate", HeaderTextKey = "AcctAn.LastPayment", Type = RptColType.Date, Width = 110 },
            new() { Key = "Phone", HeaderTextKey = "Reports.Col.Phone", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
            new() { Key = "SharePct", HeaderTextKey = "Reports.Col.SharePct", Type = RptColType.Percent, Width = 100, VisibleByDefault = false },
        },
        // Collection analysis (Man 2026-12-25): period, customer,
        // minimum invoiced, sort by weakest collection first.
        Filters = new RptFlt[]
        {
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "MinInvoiced", LabelTextKey = "AcctAn.MinInvoiced", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "Sort", LabelTextKey = "AcctAn.SortBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Code", "AcctAn.SortCode"), Choice("Weak", "AcctAn.SortCollectionAsc"), Choice("Balance", "AcctAn.SortBalanceDesc") } },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.CollectionRatesAsync(from, to, ct);
        var minInv = RptWinUtil.Dec(filters.GetString("MinInvoiced"));
        var kept = raw.Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Customer"), "PartyCode", "PartyName", "Phone") &&
            RptWinUtil.Dec(r.GetValueOrDefault("Invoiced")) >= minInv).ToList();
        var totalInv = kept.Sum(r => RptWinUtil.Dec(r.GetValueOrDefault("Invoiced")));
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(kept, def.Columns);
        foreach (var row in rows)
            if (row is Dictionary<string, object?> d)
                d["SharePct"] = totalInv == 0 ? 0m : RptWinUtil.Dec(d["Invoiced"]) / totalInv;
        rows = (filters.GetString("Sort") ?? "Code") switch
        {
            "Weak" => rows.OrderBy(x => RptWinUtil.Dec(x["CollectionPct"])).ToList(),
            "Balance" => rows.OrderByDescending(x => RptWinUtil.Dec(x["Balance"])).ToList(),
            _ => rows,
        };
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/CustAgingWin.cs ----
public sealed class CustAgingWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string v, string k) => new(v, k);
    private static bool On(RptFltValues f, string key, bool fb = false)
        => f.GetString(key) is { } v ? v == "1" : fb;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "AR.CustomerAging",
        TitleTextKey = "Reports.CustomerAging",
        Columns = new RptCol[]
        {
            new() { Key = "Code", HeaderTextKey = "Reports.Col.PartyCode", Width = 100 },
            new() { Key = "Name", HeaderTextKey = "Reports.Col.PartyName", Width = 220 },
            new() { Key = "B0", HeaderTextKey = "Reports.Col.Aging0_30", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "B30", HeaderTextKey = "Reports.Col.Aging31_60", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "B60", HeaderTextKey = "Reports.Col.Aging61_90", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "B90", HeaderTextKey = "Reports.Col.Aging90Plus", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "Overdue", HeaderTextKey = "Reports.Col.Overdue", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "OverduePct", HeaderTextKey = "AcctAn.OverduePct", Type = RptColType.Percent, Width = 100 },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "SharePct", HeaderTextKey = "Reports.Col.SharePct", Type = RptColType.Percent, Width = 100, VisibleByDefault = false },
        },
        // Receivables aging (Man 2026-12-25; ERPNext AR / Odoo Aged
        // Receivable): as-of date, customer, overdue-only, minimum
        // balance, sort by largest overdue for collection calls.
        Filters = new RptFlt[]
        {
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "AsOf", LabelTextKey = "Reports.Filter.AsOf", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "OverdueOnly", LabelTextKey = "AcctAn.OverdueOnly", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "MinBalance", LabelTextKey = "AcctAn.MinBalance", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "Sort", LabelTextKey = "AcctAn.SortBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Code", "AcctAn.SortCode"), Choice("Overdue", "AcctAn.SortOverdueDesc"), Choice("Balance", "AcctAn.SortBalanceDesc") } },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var asOf = filters.GetDateOr("AsOf", AppClock.Today);
        var raw = await RptQuery.PartyAgingAsync(customers: true, asOf, ct);
        var minBal = RptWinUtil.Dec(filters.GetString("MinBalance"));
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var r in raw)
        {
            if (!RptWinUtil.Matches(r, filters.GetString("Customer"), "Code", "Name")) continue;
            var b30 = Dec(r.GetValueOrDefault("Bucket31_60"));
            var b60 = Dec(r.GetValueOrDefault("Bucket61_90"));
            var b90 = Dec(r.GetValueOrDefault("Bucket90Plus"));
            var bal = Dec(r.GetValueOrDefault("Balance"));
            var overdue = b30 + b60 + b90;
            if (On(filters, "OverdueOnly") && overdue <= 0) continue;
            if (Math.Abs(bal) < minBal) continue;
            rows.Add(new Dictionary<string, object?>
            {
                ["Code"] = r.GetValueOrDefault("Code"),
                ["Name"] = r.GetValueOrDefault("Name"),
                ["B0"] = Dec(r.GetValueOrDefault("Bucket0_30")),
                ["B30"] = b30, ["B60"] = b60, ["B90"] = b90,
                ["Overdue"] = overdue,
                ["OverduePct"] = bal == 0 ? 0m : overdue / bal,
                ["Balance"] = bal,
                ["SharePct"] = 0m,
            });
        }
        var total = rows.Sum(x => Dec(x["Balance"]));
        foreach (var row in rows)
            if (row is Dictionary<string, object?> d)
                d["SharePct"] = total == 0 ? 0m : Dec(d["Balance"]) / total;
        rows = (filters.GetString("Sort") ?? "Code") switch
        {
            "Overdue" => rows.OrderByDescending(x => Dec(x["Overdue"])).ToList(),
            "Balance" => rows.OrderByDescending(x => Dec(x["Balance"])).ToList(),
            _ => rows,
        };
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["Name"] = T("Reports.Totals"),
                ["B0"] = rows.Sum(x => Dec(x["B0"])),
                ["B30"] = rows.Sum(x => Dec(x["B30"])),
                ["B60"] = rows.Sum(x => Dec(x["B60"])),
                ["B90"] = rows.Sum(x => Dec(x["B90"])),
                ["Overdue"] = rows.Sum(x => Dec(x["Overdue"])),
                ["Balance"] = total,
            }
        };
    }

    private static decimal Dec(object? v) => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/CustBalWin.cs ----
public sealed class CustBalWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string v, string k) => new(v, k);
    private static bool On(RptFltValues f, string key, bool fb = false)
        => f.GetString(key) is { } v ? v == "1" : fb;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "AR.CustomerBalances",
        TitleTextKey = "Reports.CustomerBalances",
        Columns = new RptCol[]
        {
            new() { Key = "Code", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "Name", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 260 },
            new() { Key = "Phone", HeaderTextKey = "Reports.Col.Phone", Type = RptColType.Text, Width = 120 },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 130, Format = "N2" },
        },
        // Customer balances (reports audit 2026-12-25: no own
        // filters): customer, minimum balance, zero balances,
        // sort by largest balance for collection work.
        Filters = new RptFlt[]
        {
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "MinBalance", LabelTextKey = "AcctAn.MinBalance", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "ShowZero", LabelTextKey = "Reports.CcRpt.ShowZero", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "Sort", LabelTextKey = "AcctAn.SortBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Code", "AcctAn.SortCode"), Choice("Balance", "AcctAn.SortBalanceDesc") } },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var lang = App.CurrentLanguageCode ?? "ar";
        var raw = await RptQuery.CustomerBalancesAsync(ct);
        var minBal = RptWinUtil.Dec(filters.GetString("MinBalance"));
        raw = raw.Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Customer"), "Code", "Name", "NameEn", "Phone")
            && Math.Abs(RptWinUtil.Dec(r.GetValueOrDefault("Balance"))) >= minBal
            && (On(filters, "ShowZero", true)
                || RptWinUtil.Dec(r.GetValueOrDefault("Balance")) != 0m)).ToList();
        var rows = raw.Select(r =>
        {
            var name = lang.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToString(r.GetValueOrDefault("Name"), CultureInfo.InvariantCulture)
                : Convert.ToString(r.GetValueOrDefault("NameEn"), CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(name))
                name = Convert.ToString(r.GetValueOrDefault("Name"), CultureInfo.InvariantCulture);
            return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["Code"] = r.GetValueOrDefault("Code"),
                ["Name"] = name,
                ["Phone"] = r.GetValueOrDefault("Phone"),
                ["Balance"] = ToDec(r.GetValueOrDefault("Balance")),
            };
        }).ToList();
        if (filters.GetString("Sort") == "Balance")
            rows = rows.OrderByDescending(x => ToDec(x["Balance"])).ToList();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["Name"] = T("Reports.Totals"),
                ["Balance"] = rows.Sum(x => ToDec(x["Balance"])),
            }
        };
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/CustStmtWin.cs ----
/// <summary>
/// Account statement (Man 2026-12-25): ALL movements of a customer,
/// supplier, employee or any chart account — cash and deferred
/// alike. That is its distinction from the general ledger, which
/// shows the deferred/financial movements that create or settle a
/// balance. Rich filters in the top section, side by side like the
/// warehouse reports: party type + party/account search, period,
/// currency, branch/cost-center text, amount range, and movement
/// checkboxes (cash, deferred, sales, purchases, returns, payments,
/// withdrawals, settled, opening, aging summary). Opening balance
/// is exact from every movement before the period; the running
/// balance follows the shown rows. Double-click opens the source
/// document through the central report mechanism.
/// </summary>
public sealed class CustStmtWin : RptBase
{
    /// <summary>Optional pre-filter (a party code) applied ahead of the
    /// filter bar's Search value.</summary>
    public string? InitialSearch { get; set; }

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "AR.CustomerStatement",
        TitleTextKey = "Reports.CustomerStatement",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 95 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 180 },
            new() { Key = "EntryDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 95 },
            new() { Key = "DocumentNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 110 },
            new() { Key = "DocumentKind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 75 },
            new() { Key = "PayKind", HeaderTextKey = "Reports.Stmt.PaymentMethod", Type = RptColType.Text, Width = 95 },
            new() { Key = "Note", HeaderTextKey = "Reports.Col.Description", Type = RptColType.Text, Width = 180 },
            new() { Key = "CurrencyCode", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 75 },
            new() { Key = "DebitBase", HeaderTextKey = "Reports.Col.DebitBase", Type = RptColType.Money, Width = 105, Format = "N2" },
            new() { Key = "CreditBase", HeaderTextKey = "Reports.Col.CreditBase", Type = RptColType.Money, Width = 105, Format = "N2" },
            new() { Key = "PaidBase", HeaderTextKey = "Reports.Stmt.Paid", Type = RptColType.Money, Width = 95, Format = "N2" },
            new() { Key = "OpenBase", HeaderTextKey = "Reports.Stmt.Open", Type = RptColType.Money, Width = 95, Format = "N2" },
            new() { Key = "DueDate", HeaderTextKey = "Reports.Col.DueDate", Type = RptColType.Date, Width = 95 },
            new() { Key = "RunningBalanceBase", HeaderTextKey = "Reports.Col.RunningBalance", Type = RptColType.Money, Width = 125, Format = "N2" },
            new() { Key = "Branch", HeaderTextKey = "Reports.Col.Branch", Type = RptColType.Text, Width = 90, VisibleByDefault = false },
            new() { Key = "CostCenter", HeaderTextKey = "Reports.Col.CostCenter", Type = RptColType.Text, Width = 90, VisibleByDefault = false },
        },
        Filters = new RptFlt[]
        {
            new()
            {
                Key = "PartyType", LabelTextKey = "Reports.Stmt.PartyType", Kind = RptFltKind.Choice,
                Choices = new[]
                {
                    new KeyValuePair<string, string>("C", "Reports.Stmt.Customer"),
                    new KeyValuePair<string, string>("S", "Reports.Stmt.Supplier"),
                    new KeyValuePair<string, string>("E", "Reports.Stmt.Employee"),
                    new KeyValuePair<string, string>("A", "Reports.Stmt.Account"),
                },
                DefaultValue = "C"
            },
            new() { Key = "Search", LabelTextKey = "Reports.Filter.Search", Kind = RptFltKind.Text },
            new() { Key = "Currency", LabelTextKey = "Reports.Col.Currency", Kind = RptFltKind.Currency },
            new() { Key = "Branch", LabelTextKey = "Reports.Col.Branch", Kind = RptFltKind.Text },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Col.CostCenter", Kind = RptFltKind.CostCenter },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "AmountFrom", LabelTextKey = "Reports.Gl.AmountFrom", Kind = RptFltKind.Number },
            new() { Key = "AmountTo", LabelTextKey = "Reports.Gl.AmountTo", Kind = RptFltKind.Number },
            new() { Key = "Cash", LabelTextKey = "Reports.Stmt.CashMovements", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "Deferred", LabelTextKey = "Reports.Stmt.DeferredMovements", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "Sales", LabelTextKey = "Reports.Stmt.Sales", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "Purchases", LabelTextKey = "Reports.Stmt.Purchases", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "Returns", LabelTextKey = "Reports.Stmt.Returns", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "Payments", LabelTextKey = "Reports.Stmt.Payments", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "Withdrawals", LabelTextKey = "Reports.Stmt.Withdrawals", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "ShowSettled", LabelTextKey = "Reports.Stmt.ShowSettled", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "ShowOpening", LabelTextKey = "Reports.Stmt.ShowOpening", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "Aging", LabelTextKey = "Reports.Stmt.AgingSummary", Kind = RptFltKind.Check, DefaultValue = false },
        }
    };

    private static bool On(RptFltValues f, string key, bool fallback = true)
        => f.GetString(key) is { } v ? v == "1" : fallback;

    private static string Family(string kind) => kind switch
    {
        "SAL" or "POS" => "Sales",
        "PUR" => "Purchases",
        "SRT" or "PRT" or "RCR" => "Returns",
        "RCV" or "PAY" or "REC" => "Payments",
        "WDR" or "DRAW" => "Withdrawals",
        _ => "Payments"
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        if (from.Date > to.Date)
            throw new ArgumentException("The start date must not be after the end date.");
        var partyType = filters.GetString("PartyType");
        if (string.IsNullOrWhiteSpace(partyType)) partyType = "C";
        var search = string.IsNullOrWhiteSpace(InitialSearch) ? filters.GetString("Search") : InitialSearch;
        var raw = await RptQuery.AccountStatementAllAsync(
            from, to, partyType, search, filters.GetString("Currency"), ct);

        var branch = filters.GetString("Branch");
        var center = filters.GetString("CostCenter");
        var amtFrom = decimal.TryParse(filters.GetString("AmountFrom"), NumberStyles.Any, CultureInfo.InvariantCulture, out var af) ? af : (decimal?)null;
        var amtTo = decimal.TryParse(filters.GetString("AmountTo"), NumberStyles.Any, CultureInfo.InvariantCulture, out var at) ? at : (decimal?)null;
        bool Shown(IReadOnlyDictionary<string, object?> r)
        {
            var deferred = RptWinUtil.Dec(r.GetValueOrDefault("IsDeferred")) != 0m;
            if (deferred && !On(filters, "Deferred")) return false;
            if (!deferred && !On(filters, "Cash")) return false;
            if (!On(filters, Family(Convert.ToString(r.GetValueOrDefault("DocumentKind"), CultureInfo.InvariantCulture) ?? string.Empty)))
                return false;
            if (!On(filters, "ShowSettled")
                && RptWinUtil.Dec(r.GetValueOrDefault("OpenBase")) == 0m
                && RptWinUtil.Dec(r.GetValueOrDefault("PaidBase")) > 0m) return false;
            if (!string.IsNullOrWhiteSpace(branch)
                && !string.Equals(Convert.ToString(r.GetValueOrDefault("Branch"), CultureInfo.InvariantCulture), branch, StringComparison.OrdinalIgnoreCase))
                return false;
            if (!string.IsNullOrWhiteSpace(center)
                && !string.Equals(Convert.ToString(r.GetValueOrDefault("CostCenter"), CultureInfo.InvariantCulture), center, StringComparison.OrdinalIgnoreCase))
                return false;
            var amount = Math.Max(RptWinUtil.Dec(r.GetValueOrDefault("DebitBase")),
                RptWinUtil.Dec(r.GetValueOrDefault("CreditBase")));
            if (amtFrom is { } lo && amount < lo) return false;
            if (amtTo is { } hi && amount > hi) return false;
            return true;
        }

        // Supplier orientation: balance is credit - debit (owed to
        // the supplier); everyone else debit - credit.
        var sign = partyType == "S" ? -1m : 1m;
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        var opening = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var creditLimit = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var r in raw)
        {
            var code = Convert.ToString(r.GetValueOrDefault("PartyCode"), CultureInfo.InvariantCulture) ?? string.Empty;
            creditLimit[code] = Math.Max(creditLimit.GetValueOrDefault(code),
                RptWinUtil.Dec(r.GetValueOrDefault("CreditLimit")));
            var date = RptWinUtil.ParseDate(r.GetValueOrDefault("EntryDate")) ?? from;
            if (date.Date < from.Date)
                opening[code] = opening.GetValueOrDefault(code)
                    + sign * (RptWinUtil.Dec(r.GetValueOrDefault("DebitBase"))
                        - RptWinUtil.Dec(r.GetValueOrDefault("CreditBase")));
        }
        var running = new Dictionary<string, decimal>(opening, StringComparer.Ordinal);
        if (On(filters, "ShowOpening"))
            foreach (var (code, value) in opening.Where(kv => kv.Value != 0m).OrderBy(kv => kv.Key, StringComparer.Ordinal))
                rows.Add(new Dictionary<string, object?>
                {
                    ["PartyCode"] = code, ["PartyName"] = string.Empty, ["EntryDate"] = from,
                    ["DocumentNo"] = string.Empty, ["DocumentKind"] = string.Empty,
                    ["PayKind"] = string.Empty, ["Note"] = T("Reports.OpeningBalance"),
                    ["CurrencyCode"] = string.Empty, ["DebitBase"] = 0m, ["CreditBase"] = 0m,
                    ["PaidBase"] = 0m, ["OpenBase"] = 0m, ["DueDate"] = null,
                    ["RunningBalanceBase"] = value, ["Branch"] = string.Empty, ["CostCenter"] = string.Empty,
                });
        foreach (var r in raw)
        {
            var date = RptWinUtil.ParseDate(r.GetValueOrDefault("EntryDate")) ?? from;
            if (date.Date < from.Date || date.Date > to.Date || !Shown(r)) continue;
            var code = Convert.ToString(r.GetValueOrDefault("PartyCode"), CultureInfo.InvariantCulture) ?? string.Empty;
            var debit = RptWinUtil.Dec(r.GetValueOrDefault("DebitBase"));
            var credit = RptWinUtil.Dec(r.GetValueOrDefault("CreditBase"));
            running[code] = running.GetValueOrDefault(code) + sign * (debit - credit);
            var deferred = RptWinUtil.Dec(r.GetValueOrDefault("IsDeferred")) != 0m;
            var method = Convert.ToString(r.GetValueOrDefault("PaymentMethod"), CultureInfo.InvariantCulture);
            rows.Add(new Dictionary<string, object?>
            {
                ["PartyCode"] = code,
                ["PartyName"] = r.GetValueOrDefault("PartyName"),
                ["EntryDate"] = r.GetValueOrDefault("EntryDate"),
                ["DocumentNo"] = r.GetValueOrDefault("DocumentNo"),
                ["DocumentKind"] = r.GetValueOrDefault("DocumentKind"),
                ["PayKind"] = !string.IsNullOrWhiteSpace(method) ? method
                    : T(deferred ? "Reports.Stmt.Deferred" : "Reports.Stmt.Cash"),
                ["Note"] = r.GetValueOrDefault("Note"),
                ["CurrencyCode"] = r.GetValueOrDefault("CurrencyCode"),
                ["DebitBase"] = debit, ["CreditBase"] = credit,
                ["PaidBase"] = RptWinUtil.Dec(r.GetValueOrDefault("PaidBase")),
                ["OpenBase"] = RptWinUtil.Dec(r.GetValueOrDefault("OpenBase")),
                ["DueDate"] = RptWinUtil.ParseDate(r.GetValueOrDefault("DueDate")),
                ["RunningBalanceBase"] = running[code],
                ["Branch"] = r.GetValueOrDefault("Branch"),
                ["CostCenter"] = r.GetValueOrDefault("CostCenter"),
            });
        }
        if (On(filters, "Aging", fallback: false))
        {
            // Due aging of the open amounts still shown, by due date
            // (entry date when no due date), as summary rows.
            var buckets = new decimal[4];
            foreach (var row in rows)
            {
                var open = RptWinUtil.Dec(row.GetValueOrDefault("OpenBase"));
                if (open <= 0m) continue;
                var due = RptWinUtil.ParseDate(row.GetValueOrDefault("DueDate"))
                    ?? RptWinUtil.ParseDate(row.GetValueOrDefault("EntryDate")) ?? to;
                var age = Math.Max(0, (to.Date - due.Date).Days);
                buckets[age <= 30 ? 0 : age <= 60 ? 1 : age <= 90 ? 2 : 3] += open;
            }
            var labels = new[] { "Reports.Col.Aging0_30", "Reports.Col.Aging31_60", "Reports.Col.Aging61_90", "Reports.Col.Aging90Plus" };
            for (var i = 0; i < 4; i++)
                rows.Add(new Dictionary<string, object?>
                {
                    ["PartyCode"] = string.Empty, ["PartyName"] = string.Empty, ["EntryDate"] = to,
                    ["DocumentNo"] = string.Empty, ["DocumentKind"] = string.Empty, ["PayKind"] = string.Empty,
                    ["Note"] = T("Reports.Stmt.AgingSummary") + " " + T(labels[i]),
                    ["CurrencyCode"] = string.Empty, ["DebitBase"] = 0m, ["CreditBase"] = 0m,
                    ["PaidBase"] = 0m, ["OpenBase"] = buckets[i], ["DueDate"] = null,
                    ["RunningBalanceBase"] = 0m, ["Branch"] = string.Empty, ["CostCenter"] = string.Empty,
                });
        }
        var totals = new Dictionary<string, object?>
        {
            ["Note"] = T("Reports.Totals"),
            ["DebitBase"] = rows.Sum(row => RptWinUtil.Dec(row.GetValueOrDefault("DebitBase"))),
            ["CreditBase"] = rows.Sum(row => RptWinUtil.Dec(row.GetValueOrDefault("CreditBase"))),
            ["OpenBase"] = rows.Sum(row => RptWinUtil.Dec(row.GetValueOrDefault("OpenBase"))),
            ["RunningBalanceBase"] = running.Values.Sum(),
        };
        var limit = creditLimit.Values.Sum();
        if (limit > 0m)
            totals["PaidBase"] = limit - running.Values.Sum();
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = rows.Count == 0 ? null : totals
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/CustomerDueWin.cs ----
/// <summary>
/// Customers with an outstanding balance, sorted by oldest ledger date, with
/// the age in days of the oldest open entry. Serves both ribbon keys
/// Customers.CustomerDue and Customers.SearchDues. The query runs on
/// party_ledger + the canonical parties master (migration 061).
/// </summary>
public sealed class CustomerDueWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string v, string k) => new(v, k);

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Customers.CustomerDue",
        TitleTextKey = "Reports.CustomerDue",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 240 },
            new() { Key = "Phone", HeaderTextKey = "Reports.Col.Phone", Type = RptColType.Text, Width = 120 },
            new() { Key = "Invoiced", HeaderTextKey = "Reports.Col.Invoiced", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Collected", HeaderTextKey = "Reports.Col.Collected", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "OldestDate", HeaderTextKey = "Reports.Col.OldestDue", Type = RptColType.Date, Width = 110 },
            new() { Key = "AgeDays", HeaderTextKey = "Reports.Col.AgeDays", Type = RptColType.WholeNumber, Width = 100 },
        },
        // Customer due (reports audit 2026-12-25: no own
        // filters): customer, minimum due, minimum age of the
        // oldest due amount, sort oldest/largest first.
        Filters = new RptFlt[]
        {
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "MinBalance", LabelTextKey = "AcctAn.MinBalance", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "MinAgeDays", LabelTextKey = "Reports.Col.AgeDays", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "Sort", LabelTextKey = "AcctAn.SortBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Oldest", "Reports.Col.OldestDue"), Choice("Balance", "AcctAn.SortBalanceDesc"), Choice("Code", "AcctAn.SortCode") } },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var raw = await RptQuery.CustomerDueAsync(ct);
        var minBal = RptWinUtil.Dec(filters.GetString("MinBalance"));
        var minAge = RptWinUtil.Dec(filters.GetString("MinAgeDays"));
        var def = BuildDefinition();
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var r in raw)
        {
            if (!RptWinUtil.Matches(r, filters.GetString("Customer"),
                    "PartyCode", "PartyName", "Phone"))
                continue;
            if (RptWinUtil.Dec(r.GetValueOrDefault("Balance")) < minBal)
                continue;
            var oldest = RptWinUtil.ParseDate(r.GetValueOrDefault("OldestDate"));
            var age = oldest is null ? 0 : Math.Max(0, (AppClock.Today - oldest.Value.Date).Days);
            if (age < minAge)
                continue;
            rows.Add(new Dictionary<string, object?>
            {
                ["PartyCode"] = r.GetValueOrDefault("PartyCode"),
                ["PartyName"] = r.GetValueOrDefault("PartyName"),
                ["Phone"] = r.GetValueOrDefault("Phone"),
                ["Invoiced"] = RptWinUtil.Dec(r.GetValueOrDefault("Invoiced")),
                ["Collected"] = RptWinUtil.Dec(r.GetValueOrDefault("Collected")),
                ["Balance"] = RptWinUtil.Dec(r.GetValueOrDefault("Balance")),
                ["OldestDate"] = r.GetValueOrDefault("OldestDate"),
                ["AgeDays"] = age,
            });
        }
        rows = (filters.GetString("Sort") ?? "Oldest") switch
        {
            "Balance" => rows.OrderByDescending(
                x => RptWinUtil.Dec(x["Balance"])).ToList(),
            "Code" => rows.OrderBy(
                x => Convert.ToString(x["PartyCode"], CultureInfo.InvariantCulture),
                StringComparer.Ordinal).ToList(),
            _ => rows,
        };
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName", "AgeDays")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/InvCustomersWin.cs ----
/// <summary>Items bought per customer, from posted sales lines.</summary>
public sealed class InvCustomersWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.Customers",
        TitleTextKey = "Reports.InventoryCustomers",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "Value", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 120 },
            new() { Key = "InvoiceCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var customer = filters.GetString("Customer");
        var raw = (await RptQuery.InventoryCustomersAsync(from, to, ct)).Where(r =>
            (string.IsNullOrWhiteSpace(customer) || string.Equals(
                r.GetValueOrDefault("PartyCode")?.ToString(), customer,
                StringComparison.OrdinalIgnoreCase)) &&
            RptWinUtil.Matches(r, filters.GetString("Item"), "ItemCode", "ItemName")).ToList();
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/InvoiceAgeWin.cs ----
/// <summary>
/// Invoice age schedule: open amounts of posted sales invoices bucketed by
/// age (0-30 / 31-60 / 61-90 / 90+ days from the invoice date) per customer.
/// Bucketing is done here from the real per-invoice open amounts so the
/// report works identically on SQLite and PostgreSQL.
/// </summary>
public sealed class InvoiceAgeWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.InvoiceAge",
        TitleTextKey = "Reports.InvoiceAge",
        Columns = new RptCol[]
        {
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 240 },
            new() { Key = "Bucket0_30", HeaderTextKey = "Reports.Col.Aging0_30", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Bucket31_60", HeaderTextKey = "Reports.Col.Aging31_60", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Bucket61_90", HeaderTextKey = "Reports.Col.Aging61_90", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Bucket90Plus", HeaderTextKey = "Reports.Col.Aging90Plus", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "InvoiceCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "AsOf", LabelTextKey = "Reports.Filter.AsOf", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
            new() { Key = "MinAge", LabelTextKey = "Reports.Filter.AgeThresholdDays", Kind = RptFltKind.Number },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var asOf = filters.GetDateOr("AsOf", AppClock.Today).Date;
        var customer = filters.GetString("Customer");
        var minAge = RptWinUtil.ParseInt(filters.GetString("MinAge"), 0);
        var raw = (await RptQuery.InvoiceAgeInvoicesAsync(ct)).Where(r =>
            string.IsNullOrWhiteSpace(customer) || string.Equals(
                r.GetValueOrDefault("PartyCode")?.ToString(), customer,
                StringComparison.OrdinalIgnoreCase)).ToList();
        var byParty = new Dictionary<string, Dictionary<string, object?>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var r in raw)
        {
            var code = Convert.ToString(r.GetValueOrDefault("PartyCode"), CultureInfo.InvariantCulture) ?? "";
            var name = Convert.ToString(r.GetValueOrDefault("PartyName"), CultureInfo.InvariantCulture) ?? "";
            var key = code + "|" + name;
            var docDate = RptWinUtil.ParseDate(r.GetValueOrDefault("DocDate")) ?? asOf;
            if (docDate.Date > asOf || (asOf - docDate.Date).Days < minAge)
                continue;
            if (!byParty.TryGetValue(key, out var row))
            {
                row = new Dictionary<string, object?>
                {
                    ["PartyCode"] = code, ["PartyName"] = name,
                    ["Bucket0_30"] = 0m, ["Bucket31_60"] = 0m, ["Bucket61_90"] = 0m, ["Bucket90Plus"] = 0m,
                    ["Total"] = 0m, ["InvoiceCount"] = 0
                };
                byParty[key] = row;
                order.Add(key);
            }
            var open = RptWinUtil.Dec(r.GetValueOrDefault("OpenAmount"));
            var date = RptWinUtil.ParseDate(r.GetValueOrDefault("DocDate")) ?? asOf;
            var age = Math.Max(0, (asOf - date.Date).Days);
            var bucket = age <= 30 ? "Bucket0_30" : age <= 60 ? "Bucket31_60" : age <= 90 ? "Bucket61_90" : "Bucket90Plus";
            row[bucket] = RptWinUtil.Dec(row[bucket]) + open;
            row["Total"] = RptWinUtil.Dec(row["Total"]) + open;
            row["InvoiceCount"] = (int)row["InvoiceCount"]! + 1;
        }
        var rows = order.Select(k => (IReadOnlyDictionary<string, object?>)byParty[k]).ToList();
        var def = BuildDefinition();
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/InvoiceProfitsWin.cs ----
/// <summary>Per posted sales invoice: revenue, cost at item average cost, profit and margin.</summary>
public sealed class InvoiceProfitsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Invoices.InvoiceProfits",
        TitleTextKey = "Reports.InvoiceProfits",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Revenue", HeaderTextKey = "Reports.Col.Revenue", Type = RptColType.Money, Width = 120 },
            new() { Key = "Cost", HeaderTextKey = "Reports.Col.Cost", Type = RptColType.Money, Width = 120 },
            new() { Key = "Profit", HeaderTextKey = "Reports.Col.Profit", Type = RptColType.Money, Width = 120 },
            new() { Key = "MarginPct", HeaderTextKey = "Reports.Col.MarginPct", Type = RptColType.Percent, Width = 90 }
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
        var raw = await RptQuery.InvoiceProfitsAsync(from, to, ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/ItemProfitWin.cs ----
public sealed class ItemProfitWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.ItemProfitability",
        TitleTextKey = "Reports.ItemProfitability",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Width = 220 },
            new() { Key = "QtySold", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "Revenue", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 90, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 110, Format = "N2" },
            // Step 6: the profitability columns this report's name
            // promises — cost from the valuation engine's movements.
            new() { Key = "Cost", HeaderTextKey = "Reports.Col.Cost", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Profit", HeaderTextKey = "Reports.Col.Profit", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "MarginPct", HeaderTextKey = "Reports.Col.MarginPct", Type = RptColType.Percent, Width = 90, Format = "P1" },
        },
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.ItemProfitabilityAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var rows = raw.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["ItemCode"] = r.GetValueOrDefault("ItemCode"),
            ["ItemName"] = r.GetValueOrDefault("ItemName"),
            ["QtySold"] = Dec(r.GetValueOrDefault("QtySold")),
            ["Revenue"] = Dec(r.GetValueOrDefault("Revenue")),
            ["Tax"] = Dec(r.GetValueOrDefault("Tax")),
            ["Total"] = Dec(r.GetValueOrDefault("Total")),
            ["Cost"] = Dec(r.GetValueOrDefault("Cost")),
            ["Profit"] = Dec(r.GetValueOrDefault("Profit")),
            ["MarginPct"] = Dec(r.GetValueOrDefault("MarginPct")),
        }).ToList();
        var totalRevenue = rows.Sum(x => Dec(x["Revenue"]));
        var totalProfit = rows.Sum(x => Dec(x["Profit"]));
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["ItemName"] = T("Reports.Totals"),
                ["QtySold"] = rows.Sum(x => Dec(x["QtySold"])),
                ["Revenue"] = totalRevenue,
                ["Tax"] = rows.Sum(x => Dec(x["Tax"])),
                ["Total"] = rows.Sum(x => Dec(x["Total"])),
                ["Cost"] = rows.Sum(x => Dec(x["Cost"])),
                ["Profit"] = totalProfit,
                ["MarginPct"] = totalRevenue == 0 ? 0m : totalProfit / totalRevenue,
            }
        };
    }

    private static decimal Dec(object? v) => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/OrderPaymentsWin.cs ----
/// <summary>Payments against sales/purchase orders: allocated amounts (payment_allocations) or the document paid_amount, with the remaining balance.</summary>
public sealed class OrderPaymentsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Orders.OrderPayments",
        TitleTextKey = "Reports.OrderPayments",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "Kind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 70 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 120 },
            new() { Key = "Paid", HeaderTextKey = "Reports.Col.Paid", Type = RptColType.Money, Width = 120 },
            new() { Key = "Remaining", HeaderTextKey = "Reports.Col.Remaining", Type = RptColType.Money, Width = 120 },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 90 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "Search", LabelTextKey = "Reports.Filter.Search", Kind = RptFltKind.Text }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.OrderPaymentsAsync(from, to, ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        var search = filters.GetString("Search")?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(row =>
                Convert.ToString(row.GetValueOrDefault("DocNo"), CultureInfo.InvariantCulture)?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
                Convert.ToString(row.GetValueOrDefault("PartyName"), CultureInfo.InvariantCulture)?.Contains(search, StringComparison.OrdinalIgnoreCase) == true).ToList();
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/PurListWin.cs ----
public sealed class PurListWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Purch.InvoiceList",
        TitleTextKey = "Reports.PurchaseInvoiceList",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "Kind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 70 },
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 90 },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 70 },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "Search", LabelTextKey = "Reports.Filter.Search", Kind = RptFltKind.Text },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.PurchaseInvoiceListAsync(from, to, filters.GetString("Status"), PurRptUtil.PurFltFrom(filters), ct);
        var rows = raw.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["DocDate"] = r.GetValueOrDefault("DocDate"),
            ["DocNo"] = r.GetValueOrDefault("DocNo"),
            ["Kind"] = r.GetValueOrDefault("Kind"),
            ["PartyCode"] = r.GetValueOrDefault("PartyCode"),
            ["PartyName"] = r.GetValueOrDefault("PartyName"),
            ["Subtotal"] = ToDec(r.GetValueOrDefault("Subtotal")),
            ["Tax"] = ToDec(r.GetValueOrDefault("Tax")),
            ["Total"] = ToDec(r.GetValueOrDefault("Total")),
            ["Status"] = r.GetValueOrDefault("Status"),
            ["Currency"] = r.GetValueOrDefault("Currency"),
        }).ToList();
        var search = filters.GetString("Search")?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(row =>
                Convert.ToString(row["DocNo"], CultureInfo.InvariantCulture)?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
                Convert.ToString(row["PartyCode"], CultureInfo.InvariantCulture)?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
                Convert.ToString(row["PartyName"], CultureInfo.InvariantCulture)?.Contains(search, StringComparison.OrdinalIgnoreCase) == true).ToList();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["PartyName"] = T("Reports.Totals"),
                ["Subtotal"] = rows.Sum(x => ToDec(x["Subtotal"])),
                ["Tax"] = rows.Sum(x => ToDec(x["Tax"])),
                ["Total"] = rows.Sum(x => ToDec(x["Total"])),
            }
        };
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/RepCollectionsWin.cs ----
/// <summary>Collections per sales rep: payment allocations settled against that rep's invoices (party_ledger carries no rep column).</summary>
public sealed class RepCollectionsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "SalesRep.SalesRepCollections",
        TitleTextKey = "Reports.SalesRepCollections",
        Columns = new RptCol[]
        {
            new() { Key = "Rep", HeaderTextKey = "Reports.Col.Rep", Type = RptColType.Text, Width = 200 },
            new() { Key = "AllocationCount", HeaderTextKey = "Reports.Col.Count", Type = RptColType.WholeNumber, Width = 110 },
            new() { Key = "CustomerCount", HeaderTextKey = "Reports.Col.CustomerCount", Type = RptColType.WholeNumber, Width = 110 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Collected", HeaderTextKey = "Reports.Col.Collected", Type = RptColType.Money, Width = 140 },
            new() { Key = "AvgAmount", HeaderTextKey = "Reports.Col.AvgAmount", Type = RptColType.Money, Width = 130, Format = "N2" },
            new() { Key = "SharePct", HeaderTextKey = "Reports.Col.SharePct", Type = RptColType.Percent, Width = 100, Format = "N2" },
            new() { Key = "LastDate", HeaderTextKey = "Reports.Col.LastDate", Type = RptColType.Date, Width = 110 }
        },
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.SalesRepCollectionsAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        var total = rows.Sum(r => RptWinUtil.Dec(r.GetValueOrDefault("Collected")));
        foreach (var row in rows)
            if (row is Dictionary<string, object?> mutable)
                mutable["SharePct"] = total != 0
                    ? RptWinUtil.Dec(row.GetValueOrDefault("Collected")) / Math.Abs(total) * 100m
                    : null;
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Rep", "AvgAmount")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/RepMovementWin.cs ----
/// <summary>Posted sales documents grouped by sales rep (sales_rep_name on the document header).</summary>
public sealed class RepMovementWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "SalesRep.SalesRepMovement",
        TitleTextKey = "Reports.SalesRepMovement",
        Columns = new RptCol[]
        {
            new() { Key = "Rep", HeaderTextKey = "Reports.Col.Rep", Type = RptColType.Text, Width = 200 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 120 },
            new() { Key = "Discount", HeaderTextKey = "Reports.Col.Discount", Type = RptColType.Money, Width = 110 },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 110 },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 130 }
        },
        Filters = SalRptUtil.DateAndSalesFilters()
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.SalesRepMovementAsync(from, to, SalRptUtil.SalFltFrom(filters), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "Rep")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/SalListWin.cs ----
public sealed class SalListWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Sales.InvoiceList",
        TitleTextKey = "Reports.SalesInvoiceList",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "Kind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 70 },
            new() { Key = "PartyCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 100 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Subtotal", HeaderTextKey = "Reports.Col.Subtotal", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Tax", HeaderTextKey = "Reports.Col.Tax", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 90 },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 70 },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new()
            {
                Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Choice,
                Choices = new[]
                {
                    new KeyValuePair<string, string>("", "Reports.Filter.All"),
                    new KeyValuePair<string, string>("Posted", "Reports.DocStatusPosted"),
                    new KeyValuePair<string, string>("Draft", "Reports.DocStatusDraft"),
                    new KeyValuePair<string, string>("Cancelled", "Reports.DocStatusCancelled"),
                }
            },
            new() { Key = "Customer", LabelTextKey = "Reports.Filter.Customer", Kind = RptFltKind.Customer },
            new() { Key = "Rep", LabelTextKey = "Reports.Filter.Rep", Kind = RptFltKind.Rep },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "Item", LabelTextKey = "Reports.Filter.Item", Kind = RptFltKind.Item },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Filter.CostCenter", Kind = RptFltKind.CostCenter },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.SalesInvoiceListAsync(from, to, filters.GetString("Status"), SalRptUtil.SalFltFrom(filters), ct);
        var rows = raw.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["DocDate"] = r.GetValueOrDefault("DocDate"),
            ["DocNo"] = r.GetValueOrDefault("DocNo"),
            ["Kind"] = r.GetValueOrDefault("Kind"),
            ["PartyCode"] = r.GetValueOrDefault("PartyCode"),
            ["PartyName"] = r.GetValueOrDefault("PartyName"),
            ["Subtotal"] = ToDec(r.GetValueOrDefault("Subtotal")),
            ["Tax"] = ToDec(r.GetValueOrDefault("Tax")),
            ["Total"] = ToDec(r.GetValueOrDefault("Total")),
            ["Status"] = r.GetValueOrDefault("Status"),
            ["Currency"] = r.GetValueOrDefault("Currency"),
        }).ToList();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["PartyName"] = T("Reports.Totals"),
                ["Subtotal"] = rows.Sum(x => ToDec(x["Subtotal"])),
                ["Tax"] = rows.Sum(x => ToDec(x["Tax"])),
                ["Total"] = rows.Sum(x => ToDec(x["Total"])),
            }
        };
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

/// <summary>
/// Supplier payable aging. Two bases share this window (and its
/// AP.SupplierAging report permission):
///  - Entry date (the historical view): supplier-level buckets from
///    party_ledger entry dates, now measured against a user-chosen
///    as-of date instead of always "today" (Y3).
///  - Due date (Y3): one row per OPEN purchase invoice, aged by its
///    due_date (migration 109; doc date fallback for older invoices)
///    into the same four buckets, base-currency amounts.
/// </summary>
public sealed class SupAgingWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "AP.SupplierAging",
        TitleTextKey = "Reports.SupplierAging",
        Columns = new RptCol[]
        {
            new() { Key = "Code", HeaderTextKey = "Reports.Col.PartyCode", Width = 100 },
            new() { Key = "Name", HeaderTextKey = "Reports.Col.PartyName", Width = 220 },
            new() { Key = "InvoiceNo", HeaderTextKey = "Reports.Col.InvoiceNo", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "InvoiceDate", HeaderTextKey = "Reports.Col.InvoiceDate", Type = RptColType.Date, Width = 95, VisibleByDefault = false },
            new() { Key = "DueDate", HeaderTextKey = "Reports.Col.DueDate", Type = RptColType.Date, Width = 95, VisibleByDefault = false },
            new() { Key = "DaysOverdue", HeaderTextKey = "Reports.Col.DaysOverdue", Type = RptColType.WholeNumber, Width = 95, VisibleByDefault = false },
            new() { Key = "OpenAmount", HeaderTextKey = "Reports.Col.OpenAmount", Type = RptColType.Money, Width = 110, Format = "N2", VisibleByDefault = false },
            new() { Key = "B0", HeaderTextKey = "Reports.Col.Aging0_30", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "B30", HeaderTextKey = "Reports.Col.Aging31_60", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "B60", HeaderTextKey = "Reports.Col.Aging61_90", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "B90", HeaderTextKey = "Reports.Col.Aging90Plus", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 110, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new()
            {
                Key = "Mode", LabelTextKey = "Reports.Filter.AgingBasis", Kind = RptFltKind.Choice,
                Choices = new[]
                {
                    new KeyValuePair<string, string>("EntryDate", "Reports.AgingByEntryDate"),
                    new KeyValuePair<string, string>("DueDate", "Reports.AgingByDueDate")
                },
                DefaultValue = "EntryDate"
            },
            new() { Key = "AsOf", LabelTextKey = "Reports.Filter.AsOf", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "Search", LabelTextKey = "Reports.Filter.Search", Kind = RptFltKind.Text }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var asOf = filters.GetDateOr("AsOf", AppClock.Today).Date;
        var byDueDate = string.Equals(filters.GetString("Mode"), "DueDate", StringComparison.OrdinalIgnoreCase);
        var rows = byDueDate
            ? await LoadDueDateRowsAsync(asOf, ct)
            : await LoadEntryDateRowsAsync(asOf, ct);

        var search = filters.GetString("Search")?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(row =>
                Contains(row, "Code", search) ||
                Contains(row, "Name", search) ||
                Contains(row, "InvoiceNo", search)).ToList();
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["Name"] = T("Reports.Totals"),
                ["OpenAmount"] = rows.Sum(x => Dec(x.GetValueOrDefault("OpenAmount"))),
                ["B0"] = rows.Sum(x => Dec(x.GetValueOrDefault("B0"))),
                ["B30"] = rows.Sum(x => Dec(x.GetValueOrDefault("B30"))),
                ["B60"] = rows.Sum(x => Dec(x.GetValueOrDefault("B60"))),
                ["B90"] = rows.Sum(x => Dec(x.GetValueOrDefault("B90"))),
                ["Balance"] = rows.Sum(x => Dec(x.GetValueOrDefault("Balance"))),
            }
        };
    }

    private static async Task<List<IReadOnlyDictionary<string, object?>>> LoadEntryDateRowsAsync(DateTime asOf, CancellationToken ct)
    {
        var raw = await RptQuery.PartyAgingAsync(customers: false, asOf, ct);
        return raw.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["Code"] = r.GetValueOrDefault("Code"),
            ["Name"] = r.GetValueOrDefault("Name"),
            ["B0"] = Dec(r.GetValueOrDefault("Bucket0_30")),
            ["B30"] = Dec(r.GetValueOrDefault("Bucket31_60")),
            ["B60"] = Dec(r.GetValueOrDefault("Bucket61_90")),
            ["B90"] = Dec(r.GetValueOrDefault("Bucket90Plus")),
            ["Balance"] = Dec(r.GetValueOrDefault("Balance")),
        }).ToList();
    }

    private static async Task<List<IReadOnlyDictionary<string, object?>>> LoadDueDateRowsAsync(DateTime asOf, CancellationToken ct)
    {
        var raw = await RptQuery.PayableDueDateAgingAsync(asOf, ct);
        return raw.Select(r =>
        {
            // Buckets carry the BASE open amount (the entry-date mode's
            // basis); OpenAmount keeps the document-currency figure.
            var openBase = Dec(r.GetValueOrDefault("OpenBaseAmount"));
            var bucket = Convert.ToString(r.GetValueOrDefault("Bucket"), CultureInfo.InvariantCulture);
            return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["Code"] = r.GetValueOrDefault("SupplierCode"),
                ["Name"] = r.GetValueOrDefault("SupplierName"),
                ["InvoiceNo"] = r.GetValueOrDefault("InvoiceNo"),
                ["InvoiceDate"] = r.GetValueOrDefault("InvoiceDate"),
                ["DueDate"] = r.GetValueOrDefault("DueDate"),
                ["DaysOverdue"] = Convert.ToInt64(r.GetValueOrDefault("DaysOverdue") ?? 0L, CultureInfo.InvariantCulture),
                ["OpenAmount"] = Dec(r.GetValueOrDefault("OpenAmount")),
                ["B0"] = bucket == "Bucket0_30" ? openBase : 0m,
                ["B30"] = bucket == "Bucket31_60" ? openBase : 0m,
                ["B60"] = bucket == "Bucket61_90" ? openBase : 0m,
                ["B90"] = bucket == "Bucket90Plus" ? openBase : 0m,
                ["Balance"] = openBase,
            };
        }).ToList();
    }

    private static bool Contains(IReadOnlyDictionary<string, object?> row, string key, string search)
        => Convert.ToString(row.GetValueOrDefault(key), CultureInfo.InvariantCulture)
            ?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;

    private static decimal Dec(object? v) => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/SupBalWin.cs ----
public sealed class SupBalWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "AP.SupplierBalances",
        TitleTextKey = "Reports.SupplierBalances",
        Columns = new RptCol[]
        {
            new() { Key = "Code", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "Name", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 260 },
            new() { Key = "Phone", HeaderTextKey = "Reports.Col.Phone", Type = RptColType.Text, Width = 120 },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 130, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Search", LabelTextKey = "Reports.Filter.Search", Kind = RptFltKind.Text }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var lang = App.CurrentLanguageCode ?? "ar";
        var raw = await RptQuery.SupplierBalancesAsync(ct);
        var rows = raw.Select(r =>
        {
            var name = lang.StartsWith("ar", StringComparison.OrdinalIgnoreCase)
                ? Convert.ToString(r.GetValueOrDefault("Name"), CultureInfo.InvariantCulture)
                : Convert.ToString(r.GetValueOrDefault("NameEn"), CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(name))
                name = Convert.ToString(r.GetValueOrDefault("Name"), CultureInfo.InvariantCulture);
            return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["Code"] = r.GetValueOrDefault("Code"),
                ["Name"] = name,
                ["Phone"] = r.GetValueOrDefault("Phone"),
                ["Balance"] = ToDec(r.GetValueOrDefault("Balance")),
            };
        }).ToList();
        var search = filters.GetString("Search")?.Trim();
        if (!string.IsNullOrWhiteSpace(search))
            rows = rows.Where(row =>
                Convert.ToString(row["Code"], CultureInfo.InvariantCulture)?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
                Convert.ToString(row["Name"], CultureInfo.InvariantCulture)?.Contains(search, StringComparison.OrdinalIgnoreCase) == true ||
                Convert.ToString(row["Phone"], CultureInfo.InvariantCulture)?.Contains(search, StringComparison.OrdinalIgnoreCase) == true).ToList();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["Name"] = T("Reports.Totals"),
                ["Balance"] = rows.Sum(x => ToDec(x["Balance"])),
            }
        };
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/SupStatementWin.cs ----
/// <summary>Supplier ledger statement with base-currency opening and running balances.</summary>
public sealed class SupStatementWin : RptBase
{
    private string? _initialSearch;
    private bool _initialSearchPending;

    /// <summary>Optional pre-filter (a party code) for the FIRST load
    /// (W1: CstCard's Statement button / purchases-by-supplier drill).
    /// It must not override the user's own Search text forever.</summary>
    public string? InitialSearch
    {
        get => _initialSearch;
        set { _initialSearch = value; _initialSearchPending = !string.IsNullOrWhiteSpace(value); }
    }

    /// <summary>Re-target an already-open statement window (the
    /// WindowActivator dedupe would otherwise discard the drill).</summary>
    public async Task ApplyInitialSearchAsync(string? code)
    {
        InitialSearch = code;
        await RefreshReportAsync();
    }

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "AP.SupplierStatement",
        TitleTextKey = "Reports.SupplierStatement",
        Columns = new RptCol[]
        {
            new() { Key = "SupplierCode", HeaderTextKey = "Reports.Col.PartyCode", Type = RptColType.Text, Width = 95 },
            new() { Key = "SupplierName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 180 },
            new() { Key = "EntryDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 95 },
            new() { Key = "DocumentNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 110 },
            new() { Key = "DocumentKind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 75 },
            new() { Key = "Note", HeaderTextKey = "Reports.Col.Description", Type = RptColType.Text, Width = 180 },
            new() { Key = "CurrencyCode", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 75 },
            new() { Key = "DebitBase", HeaderTextKey = "Reports.Col.DebitBase", Type = RptColType.Money, Width = 105, Format = "N2" },
            new() { Key = "CreditBase", HeaderTextKey = "Reports.Col.CreditBase", Type = RptColType.Money, Width = 105, Format = "N2" },
            new() { Key = "OpeningBalanceBase", HeaderTextKey = "Reports.Col.OpeningBalance", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "RunningBalanceBase", HeaderTextKey = "Reports.Col.RunningBalance", Type = RptColType.Money, Width = 125, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "Search", LabelTextKey = "Reports.Filter.Search", Kind = RptFltKind.Text },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        if (from.Date > to.Date)
            throw new ArgumentException("The start date must not be after the end date.");

        var search = _initialSearchPending ? InitialSearch : filters.GetString("Search");
        _initialSearchPending = false;
        var raw = await RptQuery.SupplierStatementAsync(from, to, search, ct);
        var rows = RptWinUtil.Map(raw, BuildDefinition().Columns);
        var openingBySupplier = rows
            .GroupBy(row => Convert.ToString(row.GetValueOrDefault("SupplierCode"), CultureInfo.InvariantCulture) ?? string.Empty)
            .ToDictionary(group => group.Key, group => RptWinUtil.Dec(group.First().GetValueOrDefault("OpeningBalanceBase")), StringComparer.Ordinal);
        var totals = new Dictionary<string, object?>
        {
            ["Note"] = T("Reports.Totals"),
            ["DebitBase"] = rows.Sum(row => RptWinUtil.Dec(row.GetValueOrDefault("DebitBase"))),
            ["CreditBase"] = rows.Sum(row => RptWinUtil.Dec(row.GetValueOrDefault("CreditBase"))),
        };
        if (openingBySupplier.Count > 0)
            totals["OpeningBalanceBase"] = openingBySupplier.Values.Sum();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = rows.Count == 0 ? null : totals
        };
    }
}
