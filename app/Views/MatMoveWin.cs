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

// ---- Currency rates bulletin (Man 2026-12-25) ----
/// <summary>
/// Currency rates bulletin: follows every currency from the database over
/// a from/to period, compares the company (local) currency with USD, EUR
/// and the currencies of the countries neighbouring the company country,
/// shows each dated rate change, the period average (the former average
/// currency rates window, merged here and removed from the ribbon), and
/// how each currency was actually calculated in posted vouchers.
/// Rate reads "1 unit of the currency = Rate units of base currency";
/// InverseRate reads "1 unit of base = InverseRate units of the currency".
/// </summary>
public sealed class CurBulWin : RptBase
{
    // Neighbouring-country currencies by company country code, so the
    // bulletin always compares the local currency with its region even
    // before those currencies are defined (blank rate = not defined yet).
    private static readonly Dictionary<string, string[]> Neighbours = new(StringComparer.OrdinalIgnoreCase)
    {
        ["KW"] = new[] { "SAR", "IQD" },
        ["SA"] = new[] { "KWD", "QAR", "AED", "OMR", "JOD", "IQD", "YER" },
        ["AE"] = new[] { "SAR", "OMR", "QAR" },
        ["QA"] = new[] { "SAR", "AED", "BHD" },
        ["BH"] = new[] { "SAR", "QAR" },
        ["OM"] = new[] { "AED", "SAR", "YER" },
        ["IQ"] = new[] { "KWD", "SAR", "JOD", "SYP", "TRY", "IRR" },
        ["JO"] = new[] { "SAR", "IQD", "SYP", "ILS", "EGP" },
        ["EG"] = new[] { "LYD", "SDG", "ILS" },
        ["LB"] = new[] { "SYP", "ILS" },
        ["SY"] = new[] { "JOD", "IQD", "TRY", "LBP" },
        ["YE"] = new[] { "SAR", "OMR" },
        ["LY"] = new[] { "EGP", "TND", "DZD" },
        ["TN"] = new[] { "LYD", "DZD" },
        ["DZ"] = new[] { "TND", "MAD" },
        ["MA"] = new[] { "DZD" },
        ["SD"] = new[] { "EGP", "LYD" },
        ["PS"] = new[] { "JOD", "EGP", "ILS" },
        ["TR"] = new[] { "SYP", "IQD", "IRR" },
    };

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.CurrencyBulletin",
        TitleTextKey = "Accounts.CurrencyRates",
        Columns = new RptCol[]
        {
            new() { Key = "Group", HeaderTextKey = "Reports.Col.CurrencyGroup", Type = RptColType.Text, Width = 110 },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 80 },
            new() { Key = "Name", HeaderTextKey = "Reports.Col.Name", Type = RptColType.Text, Width = 170 },
            new() { Key = "BaseCurrency", HeaderTextKey = "Reports.Col.BaseCurrency", Type = RptColType.Text, Width = 90 },
            new() { Key = "RateDate", HeaderTextKey = "Reports.Col.RateDate", Type = RptColType.Date, Width = 100 },
            new() { Key = "Rate", HeaderTextKey = "Reports.Col.Rate", Type = RptColType.FractionalNumber, Width = 110, Format = "N6" },
            new() { Key = "InverseRate", HeaderTextKey = "Reports.Col.InverseRate", Type = RptColType.FractionalNumber, Width = 110, Format = "N6" },
            new() { Key = "PrevDate", HeaderTextKey = "Reports.Col.PrevRateDate", Type = RptColType.Date, Width = 100, VisibleByDefault = false },
            new() { Key = "PrevRate", HeaderTextKey = "Reports.Col.PrevRate", Type = RptColType.FractionalNumber, Width = 100, Format = "N6", VisibleByDefault = false },
            new() { Key = "ChangePct", HeaderTextKey = "Reports.Col.ChangePct", Type = RptColType.Percent, Width = 90, Format = "N2" },
            new() { Key = "PeriodMinRate", HeaderTextKey = "Reports.Col.MinRate", Type = RptColType.FractionalNumber, Width = 100, Format = "N6" },
            new() { Key = "PeriodMaxRate", HeaderTextKey = "Reports.Col.MaxRate", Type = RptColType.FractionalNumber, Width = 100, Format = "N6" },
            new() { Key = "AvgRate", HeaderTextKey = "Reports.Col.AvgRate", Type = RptColType.FractionalNumber, Width = 110, Format = "N6" },
            new() { Key = "RateChanges", HeaderTextKey = "Reports.Col.RateChanges", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "DocCount", HeaderTextKey = "Reports.Col.DocCount", Type = RptColType.WholeNumber, Width = 90 },
            new() { Key = "VoucherAvgRate", HeaderTextKey = "Reports.Col.VoucherAvgRate", Type = RptColType.FractionalNumber, Width = 110, Format = "N6" },
            new() { Key = "WeightedRate", HeaderTextKey = "Reports.Col.WeightedRate", Type = RptColType.FractionalNumber, Width = 110, Format = "N6" },
            new() { Key = "ForeignDebit", HeaderTextKey = "Reports.Col.ForeignDebit", Type = RptColType.Money, Width = 120 },
            new() { Key = "BaseDebit", HeaderTextKey = "Reports.Col.BaseDebit", Type = RptColType.Money, Width = 120 },
            new() { Key = "LastVoucherDate", HeaderTextKey = "Reports.Col.LastVoucherDate", Type = RptColType.Date, Width = 110 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "Currency", LabelTextKey = "Reports.Filter.Currency", Kind = RptFltKind.Currency },
            new()
            {
                Key = "Mode", LabelTextKey = "Reports.Filter.ViewMode", Kind = RptFltKind.Choice,
                DefaultValue = "bulletin",
                Choices = new[]
                {
                    new KeyValuePair<string, string>("bulletin", "Reports.Filter.Bulletin"),
                    new KeyValuePair<string, string>("history", "Reports.Filter.RateHistory")
                }
            },
            new()
            {
                Key = "Scope", LabelTextKey = "Reports.Filter.CurrencyScope", Kind = RptFltKind.Choice,
                DefaultValue = "all",
                Choices = new[]
                {
                    new KeyValuePair<string, string>("all", "Reports.Filter.All"),
                    new KeyValuePair<string, string>("local", "Reports.Filter.LocalCurrency"),
                    new KeyValuePair<string, string>("global", "Reports.Filter.GlobalCurrencies"),
                    new KeyValuePair<string, string>("neighbour", "Reports.Filter.NeighbourCurrencies"),
                    new KeyValuePair<string, string>("used", "Reports.Filter.UsedInVouchers")
                }
            }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        if (to < from) (from, to) = (to, from);
        var mode = filters.GetString("Mode") ?? "bulletin";
        var scope = filters.GetString("Scope") ?? "all";
        var raw = await RptQuery.CurrencyBulletinAsync(from, to, filters.GetString("Currency"), mode, ct);
        var def = BuildDefinition();

        var baseCode = raw.Select(r => Text(r, "BaseCurrency")).FirstOrDefault(v => v.Length > 0) ?? string.Empty;
        var country = raw.Select(r => Text(r, "Country")).FirstOrDefault(v => v.Length > 0) ?? string.Empty;
        var neighbours = Neighbours.TryGetValue(country.Trim(), out var list)
            ? new HashSet<string>(list, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var rows = new List<Dictionary<string, object?>>();
        foreach (var r in raw)
        {
            var code = Text(r, "Currency");
            var group = GroupOf(code, baseCode, neighbours);
            if (!ScopeMatches(scope, group, r)) continue;
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var col in def.Columns)
                row[col.Key] = r.TryGetValue(col.Key, out var v) ? v : null;
            row["Group"] = T("Reports.Filter." + group switch
            {
                "local" => "LocalCurrency",
                "global" => "GlobalCurrencies",
                "neighbour" => "NeighbourCurrencies",
                _ => "OtherCurrencies"
            });
            var nameAr = Text(r, "NameAr");
            var nameEn = Text(r, "NameEn");
            row["Name"] = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                ? (nameAr.Length > 0 ? nameAr : nameEn)
                : (nameEn.Length > 0 ? nameEn : nameAr);
            if (string.Equals(code, baseCode, StringComparison.OrdinalIgnoreCase) && row["Rate"] is null)
            {
                // The local currency against itself is always 1.
                row["Rate"] = 1m;
                row["InverseRate"] = 1m;
            }
            rows.Add(row);
        }

        // Neighbouring currencies not defined yet still appear in the
        // bulletin (blank rate) so the comparison gap is visible, never
        // silently missing. History mode lists real changes only.
        if (!string.Equals(mode, "history", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrWhiteSpace(filters.GetString("Currency")))
        {
            var present = new HashSet<string>(rows.Select(r => Text(r, "Currency")), StringComparer.OrdinalIgnoreCase);
            foreach (var code in neighbours.Where(c => !present.Contains(c)
                         && !string.Equals(c, baseCode, StringComparison.OrdinalIgnoreCase)))
            {
                if (!ScopeMatches(scope, "neighbour", null)) continue;
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                foreach (var col in def.Columns) row[col.Key] = null;
                row["Group"] = T("Reports.Filter.NeighbourCurrencies");
                row["Currency"] = code;
                row["Name"] = code;
                row["BaseCurrency"] = baseCode;
                row["RateChanges"] = 0;
                row["DocCount"] = 0;
                rows.Add(row);
            }
        }

        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"),
                "Group", "Currency", "Name", "BaseCurrency", "Rate", "InverseRate",
                "PrevRate", "ChangePct", "PeriodMinRate", "PeriodMaxRate", "AvgRate",
                "VoucherAvgRate", "WeightedRate")
        };
    }

    private static string GroupOf(string code, string baseCode, HashSet<string> neighbours)
        => string.Equals(code, baseCode, StringComparison.OrdinalIgnoreCase) ? "local"
            : code is "USD" or "EUR" ? "global"
            : neighbours.Contains(code) ? "neighbour"
            : "other";

    private static bool ScopeMatches(string scope, string group, IReadOnlyDictionary<string, object?>? row)
        => scope switch
        {
            "local" or "global" or "neighbour" => string.Equals(scope, group, StringComparison.OrdinalIgnoreCase),
            "used" => row is not null && Convert.ToInt64(row.TryGetValue("DocCount", out var v) ? v ?? 0 : 0,
                CultureInfo.InvariantCulture) > 0,
            _ => true
        };

    private static string Text(IReadOnlyDictionary<string, object?> row, string key)
        => row.TryGetValue(key, out var v) ? Convert.ToString(v, CultureInfo.InvariantCulture)?.Trim() ?? string.Empty
            : string.Empty;
}

// ---- merged from cod/app/src/Views/Reports/BatchBalWin.cs ----
/// <summary>
/// Stock by batch x warehouse (Phase B 054, design section 2's
/// BatchBalWin): every stock_batch_balances row with its batch master
/// data (supplier batch number, manufacturing and expiry dates, batch
/// status) — the batch-wise balance history the sweep found absent.
/// </summary>
public sealed class BatchBalWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.BatchBalances",
        TitleTextKey = "Reports.BatchBalances",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 70 },
            new() { Key = "BatchNo", HeaderTextKey = "Reports.Col.BatchNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "SupplierBatchNo", HeaderTextKey = "Reports.Col.SupplierBatchNo", Type = RptColType.Text, Width = 130 },
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110 },
            new() { Key = "MfgDate", HeaderTextKey = "Reports.Col.MfgDate", Type = RptColType.Date, Width = 100 },
            new() { Key = "ExpiryDate", HeaderTextKey = "Reports.Col.ExpiryDate", Type = RptColType.Date, Width = 100 },
            new() { Key = "BatchStatus", HeaderTextKey = "Reports.Col.BatchStatus", Type = RptColType.Text, Width = 90 },
            new() { Key = "OnHand", HeaderTextKey = "Reports.Col.OnHand", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Text },
            new() { Key = "Batch", LabelTextKey = "Reports.Col.BatchNo", Kind = RptFltKind.Text },
            new() { Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Text },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var raw = (await RptQuery.BatchBalancesAsync(ct)).Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Item"), "ItemCode", "ItemName") &&
            RptWinUtil.Matches(r, filters.GetString("Warehouse"), "Warehouse") &&
            RptWinUtil.Matches(r, filters.GetString("Batch"), "BatchNo", "SupplierBatchNo") &&
            RptWinUtil.Matches(r, filters.GetString("Status"), "BatchStatus")).ToList();
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/BranchMatWin.cs ----
/// <summary>Current stock balances grouped by branch (warehouse).</summary>
public sealed class BranchMatWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.BranchItems",
        TitleTextKey = "Reports.BranchItems",
        Columns = new RptCol[]
        {
            new() { Key = "Branch", HeaderTextKey = "Reports.Col.Branch", Type = RptColType.Text, Width = 200 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "AvgCost", HeaderTextKey = "Reports.Col.AvgCost", Type = RptColType.Money, Width = 100, Format = "N4" },
            new() { Key = "Value", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 120 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Branch", LabelTextKey = "Reports.Col.Branch", Kind = RptFltKind.Text },
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var raw = (await RptQuery.BranchItemsAsync(ct)).Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Branch"), "Branch") &&
            RptWinUtil.Matches(r, filters.GetString("Item"), "ItemCode", "ItemName")).ToList();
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

// ---- merged from cod/app/src/Views/Reports/DormantWin.cs ----
/// <summary>Accounts with a nonzero balance but no posted journal movement within the chosen number of days.</summary>
public sealed class DormantWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string v, string k) => new(v, k);
    private static bool On(RptFltValues f, string key, bool fb = false)
        => f.GetString(key) is { } v ? v == "1" : fb;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Acc.DormantAccounts",
        TitleTextKey = "Reports.DormantAccounts",
        Columns = new RptCol[]
        {
            new() { Key = "AccountCode", HeaderTextKey = "Reports.Col.AccountCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "AccountName", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 240 },
            new() { Key = "AccountType", HeaderTextKey = "Reports.CcRpt.AccountType", Type = RptColType.Text, Width = 110 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 120 },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 120 },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.Money, Width = 120 },
            new() { Key = "LastMoveDate", HeaderTextKey = "Reports.Col.LastMovement", Type = RptColType.Date, Width = 110 },
            new() { Key = "DaysDormant", HeaderTextKey = "AcctAn.DaysDormant", Type = RptColType.WholeNumber, Width = 110 },
            new() { Key = "ParentCode", HeaderTextKey = "Reports.Col.ParentAccount", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "MoveCount", HeaderTextKey = "Reports.Col.MoveCount", Type = RptColType.WholeNumber, Width = 100, VisibleByDefault = false },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 100, VisibleByDefault = false },
        },
        // Al-Ameen Inactive Accounts conditions (Man 2026-12-25,
        // Accounts Analysis): account with children, no-movement
        // period, balanced/empty checkboxes; plus type, side,
        // minimum balance and sort (ERPNext/Odoo shape).
        Filters = new RptFlt[]
        {
            new() { Key = "Account", LabelTextKey = "Reports.Filter.AccountCode", Kind = RptFltKind.Text, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Type", LabelTextKey = "Reports.CcRpt.AccountType", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Scope",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("ASSET", "Reports.CcRpt.TypeAsset"),
                    Choice("LIABILITY", "Reports.CcRpt.TypeLiability"), Choice("EQUITY", "Reports.CcRpt.TypeEquity"),
                    Choice("REVENUE", "Reports.CcRpt.TypeRevenue"), Choice("EXPENSE", "Reports.CcRpt.TypeExpense") } },
            new() { Key = "ActiveOnly", LabelTextKey = "AcctAn.ActiveOnly", Kind = RptFltKind.Check, DefaultValue = true, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "PostableOnly", LabelTextKey = "AcctAn.PostableOnly", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Scope" },
            new() { Key = "Days", LabelTextKey = "Reports.Filter.Days", Kind = RptFltKind.Number, DefaultValue = "90", TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Balanced", LabelTextKey = "AcctAn.BalancedAccounts", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "Empty", LabelTextKey = "AcctAn.EmptyAccounts", Kind = RptFltKind.Check, DefaultValue = false, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "Side", LabelTextKey = "AcctAn.BalanceSide", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Content",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("D", "AcctAn.DebitSide"), Choice("C", "AcctAn.CreditSide") } },
            new() { Key = "MinBalance", LabelTextKey = "AcctAn.MinBalance", Kind = RptFltKind.Number, TabTextKey = "Reports.CcRpt.Content" },
            new() { Key = "Sort", LabelTextKey = "AcctAn.SortBy", Kind = RptFltKind.Choice, TabTextKey = "Reports.CcRpt.Display",
                Choices = new[] { Choice("Code", "AcctAn.SortCode"), Choice("Balance", "AcctAn.SortBalanceDesc"), Choice("Oldest", "AcctAn.SortOldest") } },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var days = Math.Max(0, RptWinUtil.ParseInt(filters.GetString("Days"), 90));
        var raw = await RptQuery.DormantAccountsAsync(days, ct);
        var type = filters.GetString("Type") ?? "";
        var side = filters.GetString("Side") ?? "";
        var minBal = RptWinUtil.Dec(filters.GetString("MinBalance"));
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var r in raw)
        {
            var bal = RptWinUtil.Dec(r.GetValueOrDefault("Balance"));
            var moves = (int)RptWinUtil.Dec(r.GetValueOrDefault("MoveCount"));
            var active = Convert.ToString(r.GetValueOrDefault("IsActive"), CultureInfo.InvariantCulture) is "1" or "true";
            var postable = Convert.ToString(r.GetValueOrDefault("IsPostable"), CultureInfo.InvariantCulture) is "1" or "true";
            if (!RptWinUtil.Matches(r, filters.GetString("Account"), "AccountCode", "AccountName", "ParentCode")) continue;
            if (type.Length > 0 && Convert.ToString(r.GetValueOrDefault("AccountType"), CultureInfo.InvariantCulture) != type) continue;
            if (On(filters, "ActiveOnly", true) && !active) continue;
            if (On(filters, "PostableOnly") && !postable) continue;
            if (moves == 0 && !On(filters, "Empty")) continue;
            if (moves > 0 && Math.Abs(bal) <= 0.0001m && !On(filters, "Balanced")) continue;
            if (side == "D" && bal <= 0) continue;
            if (side == "C" && bal >= 0) continue;
            if (Math.Abs(bal) < minBal) continue;
            var last = RptWinUtil.ParseDate(r.GetValueOrDefault("LastMoveDate"));
            rows.Add(new Dictionary<string, object?>
            {
                ["AccountCode"] = r.GetValueOrDefault("AccountCode"),
                ["AccountName"] = r.GetValueOrDefault("AccountName"),
                ["AccountType"] = r.GetValueOrDefault("AccountType"),
                ["Debit"] = RptWinUtil.Dec(r.GetValueOrDefault("Debit")),
                ["Credit"] = RptWinUtil.Dec(r.GetValueOrDefault("Credit")),
                ["Balance"] = bal,
                ["LastMoveDate"] = last,
                ["DaysDormant"] = last is null ? 0 : Math.Max(0, (AppClock.Today - last.Value.Date).Days),
                ["ParentCode"] = r.GetValueOrDefault("ParentCode"),
                ["MoveCount"] = moves,
                ["Status"] = T(active ? "AccCard.StatusActive" : "MatCard.StatusInactive"),
            });
        }
        rows = (filters.GetString("Sort") ?? "Code") switch
        {
            "Balance" => rows.OrderByDescending(x => Math.Abs(RptWinUtil.Dec(x["Balance"]))).ToList(),
            "Oldest" => rows.OrderByDescending(x => RptWinUtil.Dec(x["DaysDormant"])).ToList(),
            _ => rows.OrderBy(x => Convert.ToString(x["AccountCode"], CultureInfo.InvariantCulture), StringComparer.Ordinal).ToList(),
        };
        var def = BuildDefinition();
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "AccountName", "DaysDormant", "MoveCount")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/ExpiredWin.cs ----
/// <summary>
/// Expired / near-expiry items BY BATCH (Phase B 054 rebuild).
/// Every row is a real batch from stock_batches with stock on hand in
/// stock_batch_balances: its recorded expiry_date has passed, or falls
/// within the item's alert_before_expiry_days. The pre-054 version
/// inferred an expiry from the last movement date + shelf life because
/// no batch expiry existed anywhere; that inference is retired — this
/// window never fabricates a date. The data rule lives in
/// RptQuery.ExpiredItemsAsync and is mirrored by
/// BatchSerialService.GetExpiredBatches (the headless-provable copy).
/// </summary>
public sealed class ExpiredWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.ExpiredItems",
        TitleTextKey = "Reports.ExpiredItems",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 70 },
            new() { Key = "BatchNo", HeaderTextKey = "Reports.Col.BatchNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110 },
            new() { Key = "ExpiryDate", HeaderTextKey = "Reports.Col.ExpiryDate", Type = RptColType.Date, Width = 110 },
            new() { Key = "DaysRemaining", HeaderTextKey = "Reports.Col.DaysRemaining", Type = RptColType.WholeNumber, Width = 110 },
            new() { Key = "OnHand", HeaderTextKey = "Reports.Col.OnHand", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "Note", HeaderTextKey = "Reports.Col.Note", Type = RptColType.Text, Width = 200 },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Text },
            new() { Key = "Batch", LabelTextKey = "Reports.Col.BatchNo", Kind = RptFltKind.Text },
            new() { Key = "MaxDays", LabelTextKey = "Reports.Col.DaysRemaining", Kind = RptFltKind.Number },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var maxDays = filters.GetString("MaxDays");
        var raw = (await RptQuery.ExpiredItemsAsync(ct)).Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Item"), "ItemCode", "ItemName") &&
            RptWinUtil.Matches(r, filters.GetString("Warehouse"), "Warehouse") &&
            RptWinUtil.Matches(r, filters.GetString("Batch"), "BatchNo") &&
            (string.IsNullOrWhiteSpace(maxDays) ||
             RptWinUtil.Dec(r.GetValueOrDefault("DaysRemaining")) <=
                 RptWinUtil.ParseInt(maxDays, int.MaxValue))).ToList();
        var def = BuildDefinition();
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var r in raw)
        {
            var isExpired = (int)RptWinUtil.Dec(r.GetValueOrDefault("IsExpired")) != 0;
            rows.Add(new Dictionary<string, object?>
            {
                ["ItemCode"] = r.GetValueOrDefault("ItemCode"),
                ["ItemName"] = r.GetValueOrDefault("ItemName"),
                ["Unit"] = r.GetValueOrDefault("Unit"),
                ["BatchNo"] = r.GetValueOrDefault("BatchNo"),
                ["Warehouse"] = r.GetValueOrDefault("Warehouse"),
                ["ExpiryDate"] = r.GetValueOrDefault("ExpiryDate"),
                ["DaysRemaining"] = (int)RptWinUtil.Dec(r.GetValueOrDefault("DaysRemaining")),
                ["OnHand"] = RptWinUtil.Dec(r.GetValueOrDefault("OnHand")),
                ["Note"] = T(isExpired ? "Reports.ExpiryNoteExpired" : "Reports.ExpiryNoteNearExpiry"),
            });
        }
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/MatCompareWin.cs ----
/// <summary>
/// Item comparison (Man 2026-12-25): the FIRST window (report
/// options) chooses the items to compare — two or more, each in
/// its own self-searching field — plus period, warehouse and the
/// stagnation threshold. The old window compared two periods for
/// every item with unrelated date fields and no item choice at
/// all. Rows are the chosen items (first pick = base); columns
/// compare sale, purchase, returns, movement, stock, profit,
/// turnover, days cover and stagnation. Double-click a row opens
/// that item's movement.
/// </summary>
public sealed class MatCompareWin : RptBase
{
    private static RptCol Col(string key, string header, RptColType type,
        double width, string? format = null, bool visible = true) => new()
    {
        Key = key, HeaderTextKey = header, Type = type, Width = width,
        Format = format, VisibleByDefault = visible
    };

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.ItemComparison",
        TitleTextKey = "Reports.ItemComparison",
        Columns = new RptCol[]
        {
            Col("ItemCode", "Reports.Col.ItemCode", RptColType.Text, 110),
            Col("ItemName", "Reports.Col.ItemName", RptColType.Text, 220),
            Col("Unit", "Reports.Col.Unit", RptColType.Text, 70),
            Col("ClassCode", "Reports.Col.Class", RptColType.Text, 100, visible: false),
            Col("ItemsGroup", "Reports.Col.ItemsGroup", RptColType.Text, 110, visible: false),
            Col("OnHand", "Reports.Col.OnHand", RptColType.FractionalNumber, 100, "N3"),
            Col("StockValue", "Reports.Col.StockValue", RptColType.Money, 120),
            Col("AvgCost", "Reports.Col.AvgCost", RptColType.Money, 100, "N4", visible: false),
            Col("SalePrice", "Reports.Col.SalePrice", RptColType.Money, 100, visible: false),
            Col("QtySold", "Reports.Col.QtySold", RptColType.FractionalNumber, 100, "N3"),
            Col("Revenue", "Reports.Col.Revenue", RptColType.Money, 120),
            Col("AvgSalePrice", "Reports.Col.AvgSalePrice", RptColType.Money, 110, "N4"),
            Col("SalesShare", "Reports.Col.SalesShare", RptColType.Percent, 90),
            Col("SalesDiffPct", "Reports.Col.SalesDiffPct", RptColType.Percent, 110),
            Col("QtySalesReturn", "Reports.Col.QtySalesReturn", RptColType.FractionalNumber, 110, "N3"),
            Col("SalesReturnValue", "Reports.Col.SalesReturnValue", RptColType.Money, 120, visible: false),
            Col("SaleDocs", "Reports.Col.SaleDocs", RptColType.WholeNumber, 100, visible: false),
            Col("QtyPurchased", "Reports.Col.QtyPurchased", RptColType.FractionalNumber, 110, "N3"),
            Col("PurchaseAmount", "Reports.Col.PurchaseAmount", RptColType.Money, 120),
            Col("AvgPurchasePrice", "Reports.Col.AvgPurchasePrice", RptColType.Money, 120, "N4"),
            Col("QtyPurchaseReturn", "Reports.Col.QtyPurchaseReturn", RptColType.FractionalNumber, 120, "N3"),
            Col("PurchaseReturnValue", "Reports.Col.PurchaseReturnValue", RptColType.Money, 130, visible: false),
            Col("PurchaseDocs", "Reports.Col.PurchaseDocs", RptColType.WholeNumber, 110, visible: false),
            Col("Profit", "Reports.Col.Profit", RptColType.Money, 120),
            Col("MarginPct", "Reports.Col.MarginPct", RptColType.Percent, 90),
            Col("MoveCount", "Reports.Col.MoveCount", RptColType.WholeNumber, 100),
            Col("QtyIn", "Reports.Col.QtyIn", RptColType.FractionalNumber, 90, "N3"),
            Col("QtyOut", "Reports.Col.QtyOut", RptColType.FractionalNumber, 90, "N3"),
            Col("StockInQty", "Reports.Col.StockInQty", RptColType.FractionalNumber, 100, "N3", visible: false),
            Col("StockOutQty", "Reports.Col.StockOutQty", RptColType.FractionalNumber, 100, "N3", visible: false),
            Col("TransferQty", "Reports.Col.TransferQty", RptColType.FractionalNumber, 100, "N3", visible: false),
            Col("AdjustQty", "Reports.Col.AdjustQty", RptColType.FractionalNumber, 100, "N3", visible: false),
            Col("Turnover", "Reports.Col.Turnover", RptColType.FractionalNumber, 90, "N2"),
            Col("DaysCover", "Reports.Col.DaysCover", RptColType.FractionalNumber, 90, "N0"),
            Col("LastSaleDate", "Reports.Col.LastSaleDate", RptColType.Date, 110),
            Col("DaysSinceSale", "Reports.Col.DaysSinceSale", RptColType.WholeNumber, 110),
            Col("LastPurchaseDate", "Reports.Col.LastPurchaseDate", RptColType.Date, 120, visible: false),
            Col("LastMoveDate", "Reports.Col.LastMovement", RptColType.Date, 110),
            Col("DaysSinceOut", "Reports.Col.DaysSinceOut", RptColType.WholeNumber, 110, visible: false),
            Col("Stagnation", "Reports.Col.Stagnation", RptColType.Text, 120),
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item1", LabelTextKey = "Reports.Compare.Item1", Kind = RptFltKind.Item, TabTextKey = "Reports.Compare.Items" },
            new() { Key = "Item2", LabelTextKey = "Reports.Compare.Item2", Kind = RptFltKind.Item, TabTextKey = "Reports.Compare.Items" },
            new() { Key = "Item3", LabelTextKey = "Reports.Compare.Item3", Kind = RptFltKind.Item, TabTextKey = "Reports.Compare.Items" },
            new() { Key = "Item4", LabelTextKey = "Reports.Compare.Item4", Kind = RptFltKind.Item, TabTextKey = "Reports.Compare.Items" },
            new() { Key = "Item5", LabelTextKey = "Reports.Compare.Item5", Kind = RptFltKind.Item, TabTextKey = "Reports.Compare.Items" },
            new() { Key = "Item6", LabelTextKey = "Reports.Compare.Item6", Kind = RptFltKind.Item, TabTextKey = "Reports.Compare.Items" },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.Compare.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.Compare.Period" },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse, TabTextKey = "Reports.Compare.Period" },
            new() { Key = "StaleDays", LabelTextKey = "Reports.Filter.StaleDays", Kind = RptFltKind.Number, DefaultValue = "90", TabTextKey = "Reports.Compare.Period" },
        }
    };

    protected override void OnRowDrill(IReadOnlyDictionary<string, object?> row)
    {
        // Report rows are fixed display; double-click opens the
        // operation behind the row — here the item's movement.
        var code = row.GetValueOrDefault("ItemCode")?.ToString();
        if (!string.IsNullOrWhiteSpace(code))
            new MatMoveWin(code).Show();
    }

    private static async Task<string?> ResolveCodeAsync(string? value, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var text = value.Trim();
        var dash = text.IndexOf(" - ", StringComparison.Ordinal);
        if (dash > 0)
            return text[..dash].Trim();
        // Typed text without picking: multi-part search, exact code
        // first; a unique/best match resolves, never a dead field.
        var found = await RptQuery.ItemSearchAsync(text, null, null, ct);
        var exact = found.FirstOrDefault(r => string.Equals(
            r.GetValueOrDefault("Code")?.ToString(), text, StringComparison.OrdinalIgnoreCase));
        return (exact ?? (found.Count > 0 ? found[0] : null))?.GetValueOrDefault("Code")?.ToString() ?? text;
    }

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var def = BuildDefinition();
        var codes = new List<string>();
        for (var i = 1; i <= 6; i++)
        {
            var code = await ResolveCodeAsync(filters.GetString("Item" + i), ct);
            if (!string.IsNullOrWhiteSpace(code) &&
                !codes.Contains(code, StringComparer.OrdinalIgnoreCase))
                codes.Add(code);
        }
        if (codes.Count < 2)
            return new RptData
            {
                Columns = def.Columns,
                Rows = Array.Empty<IReadOnlyDictionary<string, object?>>(),
                StatusNote = T("Reports.Compare.NeedTwo")
            };
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        if (to < from)
            (from, to) = (to, from);
        var staleDays = Math.Max(1, RptWinUtil.ParseInt(filters.GetString("StaleDays"), 90));
        var raw = await RptQuery.ItemCompareSelectedAsync(
            codes, from, to, filters.GetString("Warehouse"), ct);
        var periodDays = Math.Max(1, (to.Date - from.Date).Days + 1);
        var totalRevenue = raw.Sum(r => RptWinUtil.Dec(r.GetValueOrDefault("Revenue")));
        var baseRevenue = raw.Count > 0
            ? RptWinUtil.Dec(raw[0].GetValueOrDefault("Revenue")) : 0m;
        var rows = raw.Select(r =>
        {
            decimal D(string key) => RptWinUtil.Dec(r.GetValueOrDefault(key));
            DateTime? Dt(string key) => DateTime.TryParse(
                r.GetValueOrDefault(key)?.ToString(), CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var d) ? d.Date : null;
            var qtySold = D("QtySold") - D("QtySalesReturn");
            var revenue = D("Revenue");
            var qtyPurchased = D("QtyPurchased") - D("QtyPurchaseReturn");
            var purchase = D("PurchaseAmount");
            var profit = revenue - D("SalesCost");
            var onHand = D("OnHand");
            var lastSale = Dt("LastSaleDate");
            var lastOut = Dt("LastOutDate");
            var daysSinceSale = lastSale is null
                ? (object?)null : Math.Max(0, (to.Date - lastSale.Value).Days);
            var stagnation = qtySold <= 0
                ? T("Reports.Compare.NoSale")
                : daysSinceSale is int idle && idle >= staleDays
                    ? T("Reports.Compare.Stagnant")
                    : daysSinceSale is int slow && slow >= staleDays / 2
                        ? T("Reports.Compare.Slow")
                        : T("Reports.Compare.Active");
            return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["ItemCode"] = r.GetValueOrDefault("ItemCode"),
                ["ItemName"] = r.GetValueOrDefault("ItemName"),
                ["Unit"] = r.GetValueOrDefault("Unit"),
                ["ClassCode"] = r.GetValueOrDefault("ClassCode"),
                ["ItemsGroup"] = r.GetValueOrDefault("ItemsGroup"),
                ["OnHand"] = onHand,
                ["StockValue"] = D("StockValue"),
                ["AvgCost"] = D("AvgCost"),
                ["SalePrice"] = D("SalePrice"),
                ["QtySold"] = qtySold,
                ["Revenue"] = revenue,
                ["AvgSalePrice"] = qtySold == 0 ? 0m : revenue / qtySold,
                ["SalesShare"] = totalRevenue == 0 ? 0m : revenue / totalRevenue,
                ["SalesDiffPct"] = baseRevenue == 0 ? 0m : (revenue - baseRevenue) / Math.Abs(baseRevenue),
                ["QtySalesReturn"] = D("QtySalesReturn"),
                ["SalesReturnValue"] = D("SalesReturnValue"),
                ["SaleDocs"] = D("SaleDocs"),
                ["QtyPurchased"] = qtyPurchased,
                ["PurchaseAmount"] = purchase,
                ["AvgPurchasePrice"] = qtyPurchased == 0 ? 0m : purchase / qtyPurchased,
                ["QtyPurchaseReturn"] = D("QtyPurchaseReturn"),
                ["PurchaseReturnValue"] = D("PurchaseReturnValue"),
                ["PurchaseDocs"] = D("PurchaseDocs"),
                ["Profit"] = profit,
                ["MarginPct"] = revenue == 0 ? 0m : profit / revenue,
                ["MoveCount"] = D("MoveCount"),
                ["QtyIn"] = D("QtyIn"),
                ["QtyOut"] = D("QtyOut"),
                ["StockInQty"] = D("StockInQty"),
                ["StockOutQty"] = D("StockOutQty"),
                ["TransferQty"] = D("TransferQty"),
                ["AdjustQty"] = D("AdjustQty"),
                ["Turnover"] = onHand <= 0 ? 0m : qtySold / onHand,
                ["DaysCover"] = qtySold <= 0 ? 0m : onHand * periodDays / qtySold,
                ["LastSaleDate"] = lastSale,
                ["DaysSinceSale"] = daysSinceSale,
                ["LastPurchaseDate"] = Dt("LastPurchaseDate"),
                ["LastMoveDate"] = Dt("LastMoveDate"),
                ["DaysSinceOut"] = lastOut is null
                    ? null : Math.Max(0, (to.Date - lastOut.Value).Days),
                ["Stagnation"] = stagnation,
            };
        }).ToList();
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"),
                "ItemName", "Unit", "ClassCode", "ItemsGroup", "AvgCost", "SalePrice",
                "AvgSalePrice", "SalesShare", "SalesDiffPct", "AvgPurchasePrice",
                "MarginPct", "Turnover", "DaysCover", "DaysSinceSale", "DaysSinceOut",
                "Stagnation")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/MatListWin.cs ----
/// <summary>
/// Item search / item list (owner redesign 2026-12-18).
/// Exactly three top search fields — item, class (صنف),
/// warehouse — each searching itself (no magnifier button, no
/// items-group field or column here — Man 2026-12-18: not
/// essential in most windows; the class column stands). The window opens with every field
/// and the table EMPTY; rows load only when the user requests
/// a item, a class (its items), or a warehouse (all
/// its items), and Refresh re-queries that request only.
/// The old window loaded every item (~140 columns) plus
/// the analysis pivot on open and froze; the query is now the
/// narrow, SQL-filtered, cancellable
/// RptQuery.ItemSearchAsync, run off the UI thread, with
/// the grid virtualized by RptBase. One table, no analysis
/// tab. Buttons follow the report family (Preview/Print/Close
/// + Columns/More, Refresh at the top) from RptBase/BaseWin.
/// </summary>
public sealed class MatListWin : RptBase
{
    // Summing unit prices across items is meaningless.
    protected override bool AllowComputedTotals => false;
    protected override bool HideAnalysisTab => true;
    protected override bool LoadOnOpen => false;
    // Enter searches the table itself; the picker window (which
    // loads every item synchronously) is not used here.
    protected override bool ItemFilterPicker => false;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.ItemList",
        TitleTextKey = "Inventory.ItemList",
        Columns = new RptCol[]
        {
            new() { Key = "Code", HeaderTextKey = "MatCard.Code", Type = RptColType.Text, Width = 110 },
            new() { Key = "Name", HeaderTextKey = "MatCard.Name", Type = RptColType.Text, Width = 260 },
            new() { Key = "ClassName", HeaderTextKey = "Reports.Col.Class", Type = RptColType.Text, Width = 130 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 80 },
            new() { Key = "Barcode", HeaderTextKey = "MatCard.Barcode", Type = RptColType.Text, Width = 150 },
            new() { Key = "Price", HeaderTextKey = "MatCard.Sale", Type = RptColType.Money, Width = 110, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Class", LabelTextKey = "Inventory.ClassFilter", Kind = RptFltKind.Text },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Text },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        // Off the UI thread end to end (schema checks included);
        // an all-empty request returns no rows without querying,
        // so Refresh before any request stays empty too.
        var rows = await Task.Run(() => RptQuery.ItemSearchAsync(
            filters.GetString("Item"),
            filters.GetString("Class"),
            filters.GetString("Warehouse"),
            ct), ct);
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["Name"] = T("Reports.Totals"),
            }
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/MatMoveChartWin.cs ----
/// <summary>
/// Item movement CHART (owner 2026-12-25): a graph, not a table.
/// Item search (multi-part, self-searching field), from/to dates
/// stacked, warehouse and unit, and many small check boxes for the
/// item's data series — sale, purchase, sale+purchase together,
/// returns, stock in/out, transfers, adjustments, offers, sales
/// and purchase orders, stock balance, average price and value.
/// Checked series draw as grouped bars or lines above the monthly
/// data table; options persist per user; print/export ride the
/// central report family. Researched against Al-Ameen item
/// movement conditions and Odoo's graph+table forecast pattern.
/// </summary>
public sealed class MatMoveChartWin : RptBase
{
    private readonly Canvas _chart = new() { ClipToBounds = true };
    private IReadOnlyList<IReadOnlyDictionary<string, object?>> _rows =
        Array.Empty<IReadOnlyDictionary<string, object?>>();
    private IReadOnlyList<(string Key, string LabelKey, Brush Brush)> _series =
        Array.Empty<(string, string, Brush)>();
    private bool _line;
    private IReadOnlyList<KeyValuePair<string, string>>? _unitChoices;
    private static readonly string[] LineSuffix = { "LINE" };

    // Series catalogue: key = row column + filter key suffix.
    private static readonly (string Key, string LabelKey, string Hex, bool Default)[] Catalogue =
    {
        ("Sales", "Inventory.MoveType.Sale", "#2E7D32", true),
        ("Purchases", "Inventory.MoveType.Purchase", "#1565C0", true),
        ("SalesReturns", "Inventory.MoveType.SalesReturn", "#66BB6A", false),
        ("PurchaseReturns", "Inventory.MoveType.PurchaseReturn", "#42A5F5", false),
        ("StockIn", "Inventory.MoveType.StockIn", "#00838F", false),
        ("StockOut", "Inventory.MoveType.StockOut", "#AD1457", false),
        ("Transfers", "Inventory.MoveType.Transfer", "#6A1B9A", false),
        ("Adjustments", "Inventory.MoveType.Adjustment", "#EF6C00", false),
        ("Offers", "Reports.Chart.Offers", "#F9A825", false),
        ("SalesOrders", "Reports.Chart.SalesOrders", "#558B2F", false),
        ("PurchaseOrders", "Reports.Chart.PurchaseOrders", "#283593", false),
        ("Balance", "Reports.Col.Balance", "#37474F", true),
        ("AvgPrice", "Reports.Col.AvgPrice", "#8E24AA", false),
        ("Value", "Reports.Col.Value", "#C62828", false),
    };

    private static HashSet<string> SavedSeries()
    {
        var saved = UsrPref.Load().MatMoveChartOptions;
        if (string.IsNullOrWhiteSpace(saved))
            return Catalogue.Where(c => c.Default).Select(c => c.Key)
                .ToHashSet(StringComparer.Ordinal);
        return saved.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Trim())
            .ToHashSet(StringComparer.Ordinal);
    }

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

    protected override async Task PrepareFiltersAsync(CancellationToken ct)
    {
        await Task.Run(() =>
        {
            _unitChoices = new[]
                { new KeyValuePair<string, string>("", T("Reports.Filter.All")) }
                .Concat(MatRepo.LoadUnitNameSuggestions()
                    .Select(unit => new KeyValuePair<string, string>(unit, unit)))
                .ToList();
        }, ct);
    }

    protected override IReadOnlyList<KeyValuePair<string, string>> LoadUnitChoices()
        => _unitChoices ?? base.LoadUnitChoices();

    protected override RptDef BuildDefinition()
    {
        var saved = SavedSeries();
        var filters = new List<RptFlt>
        {
            // Row 1: item search, warehouse, chart type.
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new()
            {
                Key = "ChartType", LabelTextKey = "Reports.Chart.Type",
                Kind = RptFltKind.Choice,
                DefaultValue = UsrPref.Load().MatMoveChartOptions
                    .Contains("LINE", StringComparison.Ordinal) ? "LINE" : "BAR",
                Choices = new[]
                {
                    new KeyValuePair<string, string>("BAR", "Analysis.BarChart"),
                    new KeyValuePair<string, string>("LINE", "Analysis.LineChart")
                }
            },
            // From/to stacked under each other (owner rule), unit beside.
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "Unit", LabelTextKey = "Reports.Col.Unit", Kind = RptFltKind.Unit },
            new() { Key = "Year", LabelTextKey = "Reports.Filter.Year", Kind = RptFltKind.Text, DefaultValue = AppClock.Today.Year.ToString(CultureInfo.InvariantCulture) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
        };
        // Many small check boxes: one per data series.
        foreach (var (key, labelKey, _, _) in Catalogue)
            filters.Add(new RptFlt
            {
                Key = "S" + key, LabelTextKey = labelKey,
                Kind = RptFltKind.Check, DefaultValue = saved.Contains(key)
            });
        return new RptDef
        {
            ReportKey = "Inv.ItemMovementChart",
            TitleTextKey = "Reports.ItemMovementChart",
            Columns = new RptCol[]
            {
                new() { Key = "Month", HeaderTextKey = "Reports.Col.Month", Type = RptColType.Text, Width = 90 },
                new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
                new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 200 },
                new() { Key = "Sales", HeaderTextKey = "Inventory.MoveType.Sale", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
                new() { Key = "Purchases", HeaderTextKey = "Inventory.MoveType.Purchase", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
                new() { Key = "SalesReturns", HeaderTextKey = "Inventory.MoveType.SalesReturn", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
                new() { Key = "PurchaseReturns", HeaderTextKey = "Inventory.MoveType.PurchaseReturn", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
                new() { Key = "StockIn", HeaderTextKey = "Inventory.MoveType.StockIn", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
                new() { Key = "StockOut", HeaderTextKey = "Inventory.MoveType.StockOut", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
                new() { Key = "Transfers", HeaderTextKey = "Inventory.MoveType.Transfer", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
                new() { Key = "Adjustments", HeaderTextKey = "Inventory.MoveType.Adjustment", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
                new() { Key = "Offers", HeaderTextKey = "Reports.Chart.Offers", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
                new() { Key = "SalesOrders", HeaderTextKey = "Reports.Chart.SalesOrders", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
                new() { Key = "PurchaseOrders", HeaderTextKey = "Reports.Chart.PurchaseOrders", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
                new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
                new() { Key = "AvgPrice", HeaderTextKey = "Reports.Col.AvgPrice", Type = RptColType.Money, Width = 100, Format = "N4" },
                new() { Key = "Value", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 110, Format = "N2" },
                new() { Key = "MoveCount", HeaderTextKey = "Reports.Col.MoveCount", Type = RptColType.WholeNumber, Width = 100 }
            },
            Filters = filters
        };
    }

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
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
        prefs.MatMoveChartOptions = string.Join(",",
            checkedSeries.Select(c => c.Key)
                .Concat(_line ? LineSuffix : Array.Empty<string>()));
        prefs.Save();

        var raw = await RptQuery.ItemMovementChartAsync(
            filters.GetString("Item"), filters.GetString("Warehouse"),
            from, to, ct);
        // Unit conversion by the item's equivalent (المعادل):
        // quantities divide, average price multiplies, value stands.
        var unit = filters.GetString("Unit");
        var equivalent = 1m;
        if (!string.IsNullOrWhiteSpace(unit)
            && !string.IsNullOrWhiteSpace(filters.GetString("Item")))
        {
            var found = MatRepo.SearchLookup(filters.GetString("Item")!.Trim(), 1)
                .FirstOrDefault();
            var item = found is null ? null
                : MatRepo.LoadById(found.Id, includeChildren: false);
            var match = item is null ? null : MatRepo.UnitsOf(item)
                .FirstOrDefault(u => string.Equals(
                    u.UnitName, unit.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is { Factor: > 0 })
                equivalent = match.Factor.Value;
        }
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        if (equivalent != 1m)
            foreach (var row in rows)
            {
                if (row is not Dictionary<string, object?> mutable) continue;
                foreach (var key in Catalogue.Select(c => c.Key)
                             .Where(k => k is not ("AvgPrice" or "Value")))
                    mutable[key] = RptWinUtil.Dec(mutable.GetValueOrDefault(key)) / equivalent;
                mutable["AvgPrice"] =
                    RptWinUtil.Dec(mutable.GetValueOrDefault("AvgPrice")) * equivalent;
            }
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"),
                "ItemName", "Balance", "AvgPrice")
        };
    }

    private void DrawChart()
    {
        _chart.Children.Clear();
        var width = _chart.ActualWidth;
        var height = _chart.ActualHeight;
        if (width < 80 || height < 60 || _rows.Count == 0 || _series.Count == 0)
            return;
        const double padLeft = 56, padRight = 12, padTop = 26, padBottom = 22;
        var plotW = width - padLeft - padRight;
        var plotH = height - padTop - padBottom;
        decimal Value(IReadOnlyDictionary<string, object?> row, string key)
            => RptWinUtil.Dec(row.GetValueOrDefault(key));
        var max = _rows.SelectMany(r => _series.Select(s => Value(r, s.Key)))
            .DefaultIfEmpty(0m).Max();
        var min = Math.Min(0m, _rows
            .SelectMany(r => _series.Select(s => Value(r, s.Key)))
            .DefaultIfEmpty(0m).Min());
        if (max == min) max = min + 1;
        double Y(decimal v) => padTop + plotH
            - (double)((v - min) / (max - min)) * plotH;
        var axisBrush = VisuId.ResolveBrushResource("BorderBrush", "#B0BEC5");
        var textBrush = VisuId.ResolveBrushResource("TextBrush", "#263238");
        // Zero line + max/min labels (Western digits always).
        var zero = new Line
        {
            X1 = padLeft, X2 = padLeft + plotW, Y1 = Y(0), Y2 = Y(0),
            Stroke = axisBrush, StrokeThickness = 1
        };
        _chart.Children.Add(zero);
        void Label(string text, double x, double y, Brush brush, double size = 10)
        {
            var block = new TextBlock
            {
                Text = text, Foreground = brush,
                FontSize = VisuId.ResolveFontSize(size)
            };
            Canvas.SetLeft(block, x);
            Canvas.SetTop(block, y);
            _chart.Children.Add(block);
        }
        Label(max.ToString("N0", CultureInfo.InvariantCulture), 4, padTop - 6, textBrush);
        Label(min.ToString("N0", CultureInfo.InvariantCulture), 4, padTop + plotH - 8, textBrush);
        // Legend across the top.
        var legendX = padLeft;
        foreach (var (_, labelKey, brush) in _series)
        {
            var swatch = new Rectangle { Width = 10, Height = 10, Fill = brush };
            Canvas.SetLeft(swatch, legendX);
            Canvas.SetTop(swatch, 6);
            _chart.Children.Add(swatch);
            var label = T(labelKey);
            Label(label, legendX + 13, 4, textBrush);
            legendX += 20 + label.Length * 7;
            if (legendX > width - 80) break;
        }
        var slotW = plotW / Math.Max(1, _rows.Count);
        for (var i = 0; i < _rows.Count; i++)
        {
            var month = Convert.ToString(_rows[i].GetValueOrDefault("Month"),
                CultureInfo.InvariantCulture) ?? string.Empty;
            Label(month.Length >= 7 ? month[5..] : month,
                padLeft + slotW * i + 2, padTop + plotH + 4, textBrush, 9);
        }
        if (_line)
        {
            foreach (var (key, _, brush) in _series)
            {
                var line = new Polyline
                {
                    Stroke = brush, StrokeThickness = 2,
                    Points = new PointCollection(_rows.Select((row, i) =>
                        new Point(padLeft + slotW * (i + 0.5), Y(Value(row, key)))))
                };
                _chart.Children.Add(line);
            }
        }
        else
        {
            var barW = Math.Max(2, slotW * 0.8 / _series.Count);
            for (var i = 0; i < _rows.Count; i++)
                for (var j = 0; j < _series.Count; j++)
                {
                    var v = Value(_rows[i], _series[j].Key);
                    var top = Y(Math.Max(v, 0m));
                    var bottom = Y(Math.Min(v, 0m));
                    var bar = new Rectangle
                    {
                        Width = barW, Height = Math.Max(1, bottom - top),
                        Fill = _series[j].Brush
                    };
                    Canvas.SetLeft(bar, padLeft + slotW * i + slotW * 0.1 + barW * j);
                    Canvas.SetTop(bar, top);
                    _chart.Children.Add(bar);
                }
        }
    }
}

/// <summary>
/// Pure filter semantics for Item Movement (owner 2026-12-18),
/// kept UI-free so guard tests prove them: operation families map
/// to movement-type codes, EVERY family starts checked (default =
/// everything), and the three filter tabs' date ranges intersect.
/// </summary>
public static class MatMoveFlt
{
    /// <summary>Operation family key -> movement_type / doc_kind codes.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Families =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Sales"] = new[] { "SAL", "POS" },
            ["Purchases"] = new[] { "PUR" },
            ["SalesReturns"] = new[] { "SRT" },
            ["PurchaseReturns"] = new[] { "PRT" },
            ["StockIn"] = new[] { "ENT", "OPN" },
            ["StockOut"] = new[] { "EXT" },
            ["Transfers"] = new[] { "TRANSFER_IN", "TRANSFER_OUT", "TRN" },
            ["Adjustments"] = new[] { "ADJ", "COUNT_CLOSE", "CNT" },
        };

    /// <summary>All movement-type codes when every family is checked.</summary>
    public static IReadOnlyCollection<string> AllTypes =>
        Families.Values.SelectMany(codes => codes).ToArray();

    /// <summary>
    /// Checked families -> type codes for the query. Null (query
    /// default = ALL) when every family is checked; an empty set
    /// when none is checked, which the query turns into no rows.
    /// A missing key counts as checked, so a filter the window did
    /// not render can never silently narrow the default.
    /// </summary>
    public static IReadOnlyCollection<string>? TypesFor(
        Func<string, bool?> isChecked)
    {
        var selected = Families
            .Where(family => isChecked(family.Key) != false)
            .ToList();
        if (selected.Count == Families.Count)
            return null;
        return selected.SelectMany(family => family.Value).ToArray();
    }

    /// <summary>Intersects tab date ranges: latest from, earliest
    /// to; null bounds do not restrict. Falls back to the supplied
    /// default range when no tab bound is set.</summary>
    public static (DateTime From, DateTime To) IntersectDates(
        IEnumerable<(DateTime? From, DateTime? To)> ranges,
        DateTime defaultFrom, DateTime defaultTo)
    {
        var from = defaultFrom;
        var to = defaultTo;
        var anyFrom = false;
        var anyTo = false;
        foreach (var (rangeFrom, rangeTo) in ranges)
        {
            if (rangeFrom is { } f && (!anyFrom || f > from)) { from = f; anyFrom = true; }
            if (rangeTo is { } t && (!anyTo || t < to)) { to = t; anyTo = true; }
        }
        return (from, to);
    }
}


/// <summary>
/// Central right-mouse entry registry for Item Movement
/// (owner 2026-12-18: requestable ANYWHERE a item appears via
/// right-mouse). BaseWin's central context menu and the central
/// grid menu both resolve through here — no per-window wiring.
/// Resolution order: the window's published item selection
/// (IInfoContextProvider / InfoContextHub), then the clicked grid
/// row's ItemCode / ItemId. No item = no menu item
/// (never a dead entry).
/// </summary>
public static class MatMoveEntry
{
    public static string? ResolveCode(InfoRef? reference, object? row = null)
    {
        if (reference is { Kind: InfoKind.Item } &&
            !string.IsNullOrWhiteSpace(reference.Code))
            return reference.Code.Trim();
        if (reference is { Kind: InfoKind.Item, Id: long id })
            return MatRepo.LoadById(id, includeChildren: false)?.Code;
        return RowItemCode(row);
    }

    public static string? RowItemCode(object? row)
    {
        if (row is null)
            return null;
        if (row is IReadOnlyDictionary<string, object?> dict)
        {
            if (dict.TryGetValue("ItemCode", out var code) &&
                code?.ToString() is { Length: > 0 } text)
                return text.Trim();
            if (dict.TryGetValue("ItemId", out var idValue) &&
                idValue is not null &&
                long.TryParse(idValue.ToString(), out var dictId))
                return MatRepo.LoadById(dictId, includeChildren: false)?.Code;
            return null;
        }
        var type = row.GetType();
        if (type.GetProperty("ItemCode")?.GetValue(row)?.ToString()
                is { Length: > 0 } propCode)
            return propCode.Trim();
        if (type.GetProperty("ItemId")?.GetValue(row) is { } idObj &&
            long.TryParse(idObj.ToString(), out var propId) && propId > 0)
            return MatRepo.LoadById(propId, includeChildren: false)?.Code;
        return null;
    }

    public static void Open(System.Windows.Window? owner, string itemCode)
    {
        var window = new MatMoveWin(itemCode);
        if (owner is not null)
            window.Owner = owner;
        window.Show();
    }
}

/// <summary>
/// Item Movement (حركة مادة, owner 2026-12-18): ALL movements
/// on a item, requestable anywhere a item appears via the
/// central right-mouse menu (preset item), Phenix-style small
/// filter tabs above the fields — each tab with several filters /
/// search fields and date from-to — operation families checked by
/// default (everything), big table, double-click opens the source
/// document, Preview/Print with design dropdown and Refresh from
/// RptBase. Opens at FULL window size (بكامل النافذة, like the
/// warehouse stock-count window); minimum stays cap-safe.
/// </summary>
public sealed class MatMoveWin : RptBase
{
    private const string TabOperation = "Reports.MatMove.Tab.Operation";
    private const string TabDocument = "Reports.MatMove.Tab.Document";
    private const string TabItem = "Reports.MatMove.Tab.Item";

    private readonly string? _presetItem;
    private readonly DateTime? _presetFrom;
    private readonly DateTime? _presetTo;

    // Geometry key bumped 2026-12-18 so the full-size opening is
    // not overridden by the old small saved geometry.
    protected override string PrefKey => "MatMoveWinFull";

    // Full bounds of the main window (owner 2026-12-18): exempt
    // from the 50% first-open cap; BaseWin still trims to the
    // work area, and MinWidth/MinHeight stay cap-safe.
    protected override bool WorkAreaCapExempt => true;

    public MatMoveWin(
        string? presetItem = null,
        DateTime? presetFrom = null,
        DateTime? presetTo = null)
    {
        _presetItem = presetItem;
        _presetFrom = presetFrom;
        _presetTo = presetTo;
        var area = System.Windows.SystemParameters.WorkArea;
        Width = area.Width;
        Height = area.Height;
    }

    private static RptFlt Check(string family, string labelKey) => new()
    {
        Key = "Op" + family,
        LabelTextKey = labelKey,
        Kind = RptFltKind.Check,
        DefaultValue = true,
        TabTextKey = TabOperation
    };

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.ItemMoves",
        TitleTextKey = "Reports.ItemMoves",
        Columns = new RptCol[]
        {
            new() { Key = "MoveDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "MoveType", HeaderTextKey = "Reports.Col.MoveType", Type = RptColType.Text, Width = 110 },
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 130 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 80 },
            new() { Key = "QtyIn", HeaderTextKey = "Reports.Col.QtyIn", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "QtyOut", HeaderTextKey = "Reports.Col.QtyOut", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "UnitPrice", HeaderTextKey = "Reports.Col.UnitPrice", Type = RptColType.Money, Width = 100, Format = "N4" },
            new() { Key = "UnitCost", HeaderTextKey = "Reports.Col.AvgCost", Type = RptColType.Money, Width = 90, Format = "N4" },
            new() { Key = "MoveValue", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 160 },
            new() { Key = "CostCenter", HeaderTextKey = "Reports.Col.CostCenter", Type = RptColType.Text, Width = 110 },
            new() { Key = "UserName", HeaderTextKey = "Reports.Col.User", Type = RptColType.Text, Width = 110 },
            new() { Key = "Note", HeaderTextKey = "Reports.Col.Note", Type = RptColType.Text, Width = 220 },
        },
        Filters = new RptFlt[]
        {
            // Tab 1 — operation: item search, dates, and the
            // operation families, ALL checked by default.
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item, DefaultValue = _presetItem, TabTextKey = TabOperation },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = _presetFrom ?? new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = TabOperation },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = _presetTo ?? AppClock.Today, TabTextKey = TabOperation },
            Check("Sales", "Inventory.MoveType.Sale"),
            Check("Purchases", "Inventory.MoveType.Purchase"),
            Check("SalesReturns", "Inventory.MoveType.SalesReturn"),
            Check("PurchaseReturns", "Inventory.MoveType.PurchaseReturn"),
            Check("StockIn", "Inventory.MoveType.StockIn"),
            Check("StockOut", "Inventory.MoveType.StockOut"),
            Check("Transfers", "Inventory.MoveType.Transfer"),
            Check("Adjustments", "Inventory.MoveType.Adjustment"),
            // Tab 2 — document: search fields + its own date from-to.
            new() { Key = "Document", LabelTextKey = "Reports.Col.DocNo", Kind = RptFltKind.Text, TabTextKey = TabDocument },
            new() { Key = "Party", LabelTextKey = "Reports.Col.PartyName", Kind = RptFltKind.Text, TabTextKey = TabDocument },
            new() { Key = "CostCenter", LabelTextKey = "Reports.Col.CostCenter", Kind = RptFltKind.CostCenter, TabTextKey = TabDocument },
            new() { Key = "User", LabelTextKey = "Reports.Col.User", Kind = RptFltKind.Text, TabTextKey = TabDocument },
            new() { Key = "DocFrom", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, TabTextKey = TabDocument },
            new() { Key = "DocTo", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, TabTextKey = TabDocument },
            // Tab 3 — item: class (صنف) + warehouse + dates.
            // No Items-group field (owner 2026-12-18: not essential).
            new() { Key = "Class", LabelTextKey = "Reports.MatMove.Filter.Class", Kind = RptFltKind.ItemClass, TabTextKey = TabItem },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse, TabTextKey = TabItem },
            new() { Key = "MatFrom", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, TabTextKey = TabItem },
            new() { Key = "MatTo", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, TabTextKey = TabItem },
        }
    };

    protected override IReadOnlyList<KeyValuePair<string, string>> LoadWarehouseChoices()
        => RptQuery.WarehouseChoices();

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var (from, to) = MatMoveFlt.IntersectDates(
            new[]
            {
                (filters.GetDate("From"), filters.GetDate("To")),
                (filters.GetDate("DocFrom"), filters.GetDate("DocTo")),
                (filters.GetDate("MatFrom"), filters.GetDate("MatTo")),
            },
            new DateTime(AppClock.Today.Year, 1, 1), AppClock.Today);
        var types = MatMoveFlt.TypesFor(family =>
            filters.GetString("Op" + family) switch
            {
                "1" => true,
                "0" => false,
                _ => null
            });
        var raw = await RptQuery.ItemMovesAsync(new RptQuery.MatMoveQuery(
            filters.GetString("Item"),
            filters.GetString("Warehouse"),
            types,
            filters.GetString("Document"),
            from, to,
            ClassCode: filters.GetString("Class"),
            CostCenter: filters.GetString("CostCenter"),
            User: filters.GetString("User"),
            Party: filters.GetString("Party")), ct);
        var isArabic = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);
        var rows = raw.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["MoveDate"] = r.GetValueOrDefault("MoveDate"),
            ["MoveType"] = FormatMoveType(r.GetValueOrDefault("MoveType")?.ToString()),
            ["MoveTypeCode"] = r.GetValueOrDefault("MoveType"),
            ["DocNo"] = r.GetValueOrDefault("DocNo"),
            ["DocId"] = r.GetValueOrDefault("DocId"),
            ["Warehouse"] = FormatWarehouse(
                r.GetValueOrDefault("Warehouse")?.ToString(),
                isArabic
                    ? r.GetValueOrDefault("WarehouseName")?.ToString()
                    : r.GetValueOrDefault("WarehouseNameEn")?.ToString()),
            ["ItemCode"] = r.GetValueOrDefault("ItemCode"),
            ["ItemName"] = r.GetValueOrDefault("ItemName"),
            ["Unit"] = r.GetValueOrDefault("Unit"),
            ["QtyIn"] = ToDec(r.GetValueOrDefault("QtyIn")),
            ["QtyOut"] = ToDec(r.GetValueOrDefault("QtyOut")),
            ["UnitPrice"] = ToDec(r.GetValueOrDefault("UnitPrice")),
            ["UnitCost"] = ToDec(r.GetValueOrDefault("UnitCost")),
            ["MoveValue"] = ToDec(r.GetValueOrDefault("MoveValue")),
            // Service / non-stock rows carry no balance (NULL from
            // the query) and must stay blank, never zero-invented.
            ["Balance"] = r.GetValueOrDefault("Balance") is null
                ? null
                : ToDec(r.GetValueOrDefault("Balance")),
            ["PartyName"] = r.GetValueOrDefault("PartyName"),
            ["CostCenter"] = r.GetValueOrDefault("CostCenter"),
            ["UserName"] = r.GetValueOrDefault("UserName"),
            ["Note"] = r.GetValueOrDefault("Note"),
        }).ToList();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["ItemName"] = T("Reports.Totals"),
                ["QtyIn"] = rows.Sum(x => ToDec(x["QtyIn"])),
                ["QtyOut"] = rows.Sum(x => ToDec(x["QtyOut"])),
                ["MoveValue"] = rows.Sum(x => ToDec(x["MoveValue"])),
            }
        };
    }

    /// <summary>Click (double-click / Enter) a movement row opens
    /// its source document. POS documents open through the POS
    /// sales window path guard: InvoiceWin refuses PosSale, so a
    /// POS row opens as its sales document kind is not editable
    /// here and the drill is a no-op rather than a dead crash.</summary>
    protected override void OnRowDrill(IReadOnlyDictionary<string, object?> row)
    {
        if (row.GetValueOrDefault("DocId") is null)
            return;
        var docId = Convert.ToInt64(row["DocId"], CultureInfo.InvariantCulture);
        var kind = row.GetValueOrDefault("MoveTypeCode")?.ToString() switch
        {
            "SAL" => ShouTech.App.Reporting.Invoices.InvDocKind.SalesInvoice,
            "SRT" => ShouTech.App.Reporting.Invoices.InvDocKind.SalesReturn,
            "PUR" => ShouTech.App.Reporting.Invoices.InvDocKind.PurchaseInvoice,
            "PRT" => ShouTech.App.Reporting.Invoices.InvDocKind.PurchaseReturn,
            "ENT" => ShouTech.App.Reporting.Invoices.InvDocKind.StockIn,
            "EXT" => ShouTech.App.Reporting.Invoices.InvDocKind.StockOut,
            "OPN" => ShouTech.App.Reporting.Invoices.InvDocKind.OpeningStock,
            "TRN" or "TRANSFER_IN" or "TRANSFER_OUT" =>
                ShouTech.App.Reporting.Invoices.InvDocKind.StockTransfer,
            "CNT" or "COUNT_CLOSE" => ShouTech.App.Reporting.Invoices.InvDocKind.InventoryCount,
            _ => (ShouTech.App.Reporting.Invoices.InvDocKind?)null
        };
        if (kind is null)
            return;
        new InvoiceWin(docId, kind.Value) { Owner = this }.Show();
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);

    private static string FormatMoveType(string? code)
    {
        var key = code switch
        {
            "PUR" => "Inventory.MoveType.Purchase",
            "SAL" => "Inventory.MoveType.Sale",
            "PRT" => "Inventory.MoveType.PurchaseReturn",
            "SRT" => "Inventory.MoveType.SalesReturn",
            "POS" => "Inventory.MoveType.PointOfSale",
            "ENT" => "Inventory.MoveType.StockIn",
            "EXT" => "Inventory.MoveType.StockOut",
            "OPN" => "Inventory.MoveType.OpeningStock",
            "TRN" => "Inventory.MoveType.Transfer",
            "ADJ" => "Inventory.MoveType.Adjustment",
            "COUNT_CLOSE" or "CNT" => "Inventory.MoveType.StockCount",
            "TRANSFER_IN" => "Inventory.MoveType.TransferIn",
            "TRANSFER_OUT" => "Inventory.MoveType.TransferOut",
            _ => null
        };

        return key == null ? code ?? string.Empty : T(key);
    }

    private static string FormatWarehouse(string? code, string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return code ?? string.Empty;
        return string.IsNullOrWhiteSpace(code) ? name : $"{code} - {name}";
    }
}

/// <summary>
/// Item GROUP movement report (R3 — the dedicated window behind
/// Inventory.ItemGroupMovementReport, replacing the router's
/// approximation to the per-item movement report): period stock
/// movement aggregated per items group, with an Ungrouped bucket
/// for items in no group. A item in several groups
/// contributes to each (membership semantics, see
/// RptQuery.GroupMovesAsync).
/// </summary>
public sealed class GroupMoveWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.GroupMoves",
        TitleTextKey = "Reports.GroupMoves",
        Columns = new RptCol[]
        {
            new() { Key = "GroupCode", HeaderTextKey = "Reports.Col.GroupCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "GroupName", HeaderTextKey = "Reports.Col.GroupName", Type = RptColType.Text, Width = 220 },
            new() { Key = "ItemCount", HeaderTextKey = "Reports.Col.ItemCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "QtyIn", HeaderTextKey = "Reports.Col.QtyIn", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "QtyOut", HeaderTextKey = "Reports.Col.QtyOut", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "NetQty", HeaderTextKey = "Reports.Col.NetQty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "ValueIn", HeaderTextKey = "Reports.Col.ValueIn", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "ValueOut", HeaderTextKey = "Reports.Col.ValueOut", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "NetValue", HeaderTextKey = "Reports.Col.NetValue", Type = RptColType.Money, Width = 110, Format = "N2" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Group", LabelTextKey = "Reports.Filter.ItemGroup", Kind = RptFltKind.ItemGroup },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
        }
    };

    protected override IReadOnlyList<KeyValuePair<string, string>> LoadWarehouseChoices()
        => RptQuery.WarehouseChoices();

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var warehouse = filters.GetString("Warehouse");
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var group = filters.GetString("Group");
        var raw = (await RptQuery.GroupMovesAsync(warehouse, from, to, ct))
            .Where(r => string.IsNullOrWhiteSpace(group) ||
                string.Equals(r.GetValueOrDefault("GroupCode")?.ToString(), group,
                    StringComparison.OrdinalIgnoreCase)).ToList();
        var isArabic = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);
        var rows = raw.Select(r =>
        {
            var qtyIn = ToDec(r.GetValueOrDefault("QtyIn"));
            var qtyOut = ToDec(r.GetValueOrDefault("QtyOut"));
            var valueIn = ToDec(r.GetValueOrDefault("ValueIn"));
            var valueOut = ToDec(r.GetValueOrDefault("ValueOut"));
            var code = r.GetValueOrDefault("GroupCode")?.ToString() ?? string.Empty;
            return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
            {
                ["GroupCode"] = code,
                ["GroupName"] = code.Length == 0
                    ? T("Reports.Ungrouped")
                    : isArabic
                        ? r.GetValueOrDefault("GroupName")
                        : string.IsNullOrWhiteSpace(r.GetValueOrDefault("GroupNameEn")?.ToString())
                            ? r.GetValueOrDefault("GroupName")
                            : r.GetValueOrDefault("GroupNameEn"),
                ["ItemCount"] = ToDec(r.GetValueOrDefault("ItemCount")),
                ["QtyIn"] = qtyIn,
                ["QtyOut"] = qtyOut,
                ["NetQty"] = qtyIn - qtyOut,
                ["ValueIn"] = valueIn,
                ["ValueOut"] = valueOut,
                ["NetValue"] = valueIn - valueOut,
            };
        }).ToList();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["GroupName"] = T("Reports.Totals"),
                ["QtyIn"] = rows.Sum(x => ToDec(x["QtyIn"])),
                ["QtyOut"] = rows.Sum(x => ToDec(x["QtyOut"])),
                ["NetQty"] = rows.Sum(x => ToDec(x["NetQty"])),
                ["ValueIn"] = rows.Sum(x => ToDec(x["ValueIn"])),
                ["ValueOut"] = rows.Sum(x => ToDec(x["ValueOut"])),
                ["NetValue"] = rows.Sum(x => ToDec(x["NetValue"])),
            }
        };
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/MatStatsWin.cs ----
/// <summary>Per-item statistics: qty sold/purchased, revenue, cost at average cost, and margin.</summary>
public sealed class MatStatsWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.ItemStatistics",
        TitleTextKey = "Reports.ItemStatistics",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
            new() { Key = "ClassCode", HeaderTextKey = "Reports.Col.Class", Type = RptColType.Text, Width = 100, VisibleByDefault = false },
            new() { Key = "QtySold", HeaderTextKey = "Reports.Col.QtySold", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "Revenue", HeaderTextKey = "Reports.Col.Revenue", Type = RptColType.Money, Width = 120 },
            new() { Key = "QtyPurchased", HeaderTextKey = "Reports.Col.QtyPurchased", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "PurchaseAmount", HeaderTextKey = "Reports.Col.PurchaseAmount", Type = RptColType.Money, Width = 120 },
            new() { Key = "Cost", HeaderTextKey = "Reports.Col.Cost", Type = RptColType.Money, Width = 120 },
            new() { Key = "Margin", HeaderTextKey = "Reports.Col.Margin", Type = RptColType.Money, Width = 120 },
            new() { Key = "MarginPct", HeaderTextKey = "Reports.Col.MarginPct", Type = RptColType.Percent, Width = 90 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Class", LabelTextKey = "Inventory.ClassFilter", Kind = RptFltKind.ItemClass },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var cls = filters.GetString("Class");
        var raw = (await RptQuery.ItemStatisticsAsync(from, to, ct)).Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Item"), "ItemCode", "ItemName") &&
            (string.IsNullOrWhiteSpace(cls) || string.Equals(
                r.GetValueOrDefault("ClassCode")?.ToString(), cls,
                StringComparison.OrdinalIgnoreCase))).ToList();
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/MostActiveWin.cs ----
/// <summary>Most active items by movement quantity/value in the period (top N).</summary>
public sealed class MostActiveWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.MostActiveItems",
        TitleTextKey = "Reports.MostActiveItems",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
            new() { Key = "MoveCount", HeaderTextKey = "Reports.Col.MoveCount", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "QtyIn", HeaderTextKey = "Reports.Col.QtyIn", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "QtyOut", HeaderTextKey = "Reports.Col.QtyOut", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "TotalQty", HeaderTextKey = "Reports.Col.TotalQty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "Value", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 120 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "Class", LabelTextKey = "Inventory.ClassFilter", Kind = RptFltKind.ItemClass },
            new() { Key = "Rank", LabelTextKey = "Reports.Col.TotalQty", Kind = RptFltKind.Choice,
                Choices = new[]
                {
                    new KeyValuePair<string, string>("qty", "Reports.Col.TotalQty"),
                    new KeyValuePair<string, string>("value", "Reports.Col.Value"),
                    new KeyValuePair<string, string>("count", "Reports.Col.MoveCount"),
                } },
            new() { Key = "Limit", LabelTextKey = "Reports.Filter.Limit", Kind = RptFltKind.Number, DefaultValue = "50" }
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var limit = RptWinUtil.ParseInt(filters.GetString("Limit"), 50);
        var raw = await RptQuery.MostActiveItemsAsync(limit, from, to,
            filters.GetString("Warehouse"), filters.GetString("Class"),
            filters.GetString("Rank"), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/NegativeStockWin.cs ----
/// <summary>Items/warehouses whose movement balance is negative.</summary>
public sealed class NegativeStockWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.NegativeOutput",
        TitleTextKey = "Reports.NegativeOutput",
        Columns = new RptCol[]
        {
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
            new() { Key = "Balance", HeaderTextKey = "Reports.Col.Balance", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "AvgCost", HeaderTextKey = "Reports.Col.AvgCost", Type = RptColType.Money, Width = 100, Format = "N4" },
            new() { Key = "Value", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 120 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Text },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var raw = (await RptQuery.NegativeStockAsync(ct)).Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Item"), "ItemCode", "ItemName") &&
            RptWinUtil.Matches(r, filters.GetString("Warehouse"), "Warehouse")).ToList();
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

// ---- merged from cod/app/src/Views/Reports/PackingListWin.cs ----
/// <summary>Packing list per posted sales/delivery document: qty with net/gross weights from item cards.</summary>
public sealed class PackingListWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Invoices.PackingList",
        TitleTextKey = "Reports.PackingList",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 70 },
            new() { Key = "WeightNet", HeaderTextKey = "Reports.Col.WeightNet", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "WeightGross", HeaderTextKey = "Reports.Col.WeightGross", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" }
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
        var raw = await RptQuery.PackingListAsync(from, to, ct);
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

// ---- merged from cod/app/src/Views/Reports/PriceHistoryWin.cs ----
/// <summary>Price history per item from posted sales and purchase document lines.</summary>
public sealed class PriceHistoryWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.ItemPriceHistory",
        TitleTextKey = "Reports.ItemPriceHistory",
        Columns = new RptCol[]
        {
            new() { Key = "DocDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "Kind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 70 },
            new() { Key = "PartyName", HeaderTextKey = "Reports.Col.PartyName", Type = RptColType.Text, Width = 200 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "UnitPrice", HeaderTextKey = "Reports.Col.UnitPrice", Type = RptColType.Money, Width = 100, Format = "N4" },
            new() { Key = "Total", HeaderTextKey = "Reports.Col.Total", Type = RptColType.Money, Width = 120 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Party", LabelTextKey = "Reports.Col.PartyName", Kind = RptFltKind.Text },
            new() { Key = "Kind", LabelTextKey = "Reports.Col.DocKind", Kind = RptFltKind.Text },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var mat = filters.GetString("Item");
        var raw = (await RptQuery.PriceHistoryAsync(mat, from, to, ct)).Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Party"), "PartyName") &&
            RptWinUtil.Matches(r, filters.GetString("Kind"), "Kind")).ToList();
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "PartyName", "UnitPrice")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/ServiceMatWin.cs ----
/// <summary>Service items (is_service) with their movement totals and sales revenue.</summary>
public sealed class ServiceMatWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.ServiceItems",
        TitleTextKey = "Reports.ServiceItems",
        Columns = new RptCol[]
        {
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 240 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 70 },
            new() { Key = "QtySold", HeaderTextKey = "Reports.Col.QtySold", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "Revenue", HeaderTextKey = "Reports.Col.Revenue", Type = RptColType.Money, Width = 130 },
            new() { Key = "SaleDocs", HeaderTextKey = "Reports.Col.SaleDocs", Type = RptColType.WholeNumber, Width = 100 },
            new() { Key = "LastSaleDate", HeaderTextKey = "Reports.Col.LastSaleDate", Type = RptColType.Date, Width = 110 },
            new() { Key = "QtyPurchased", HeaderTextKey = "Reports.Col.QtyPurchased", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "PurchaseAmount", HeaderTextKey = "Reports.Col.PurchaseAmount", Type = RptColType.Money, Width = 130 },
            new() { Key = "PurchaseDocs", HeaderTextKey = "Reports.Col.PurchaseDocs", Type = RptColType.WholeNumber, Width = 110 },
            new() { Key = "LastPurchaseDate", HeaderTextKey = "Reports.Col.LastPurchaseDate", Type = RptColType.Date, Width = 120 },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.ServiceItemsAsync(from, to, filters.GetString("Item"), ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/ShortListWin.cs ----
/// <summary>
/// Phase 7B - "Shortage list" (Inventory > Movements).
/// Lists every warehouse/item line whose on-hand quantity has fallen
/// to or below its minimum (reorder) level, together with the shortfall
/// quantity and the replenishment value at average cost.
/// </summary>
public sealed class ShortListWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.ShortageList",
        TitleTextKey = "Inventory.ShortageList",
        Columns = new RptCol[]
        {
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 120 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 120 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 240 },
            new() { Key = "ClassName", HeaderTextKey = "Reports.Col.Class", Type = RptColType.Text, Width = 130 },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 80 },
            new() { Key = "OnHand", HeaderTextKey = "Reports.Col.OnHand", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "MinQty", HeaderTextKey = "Reports.Col.MinQty", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "Needed", HeaderTextKey = "Inventory.ShortageNeeded", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "QtyIn", HeaderTextKey = "Reports.Col.QtyIn", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "QtyOut", HeaderTextKey = "Reports.Col.QtyOut", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "AvgCost", HeaderTextKey = "Reports.Col.AvgCost", Type = RptColType.Money, Width = 100, Format = "N4" },
            new() { Key = "NeededValue", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 120, Format = "N2" },
        },
        // Man 2026-12-26: simple report — item (blank = every
        // item below its minimum), CLASS (صنف — not items
        // group) and warehouse beside small from/to dates
        // beside the seven movement sources. Nothing else.
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Class", LabelTextKey = "Inventory.ClassFilter", Kind = RptFltKind.ItemClass },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new() { Key = "SrcSales", LabelTextKey = "Inventory.MoveType.Sale", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "SrcPurchases", LabelTextKey = "Inventory.MoveType.Purchase", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "SrcSalesReturn", LabelTextKey = "Inventory.MoveType.SalesReturn", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "SrcPurchaseReturn", LabelTextKey = "Inventory.MoveType.PurchaseReturn", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "SrcStockIn", LabelTextKey = "Inventory.MoveType.StockIn", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "SrcStockOut", LabelTextKey = "Inventory.MoveType.StockOut", Kind = RptFltKind.Check, DefaultValue = true },
            new() { Key = "SrcOpening", LabelTextKey = "Inventory.MoveType.OpeningStock", Kind = RptFltKind.Check, DefaultValue = true },
        }
    };

    protected override IReadOnlyList<KeyValuePair<string, string>> LoadWarehouseChoices()
        => RptQuery.WarehouseChoices();

    // One table, no tabs (owner 2026-12-18).
    protected override bool HideAnalysisTab => true;

    // Simple top section, no coloured cards, no rich common
    // filters (Man 2026-12-26).
    protected override bool PlainSimpleFilters => true;

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var wh = filters.GetString("Warehouse");
        var item = filters.GetString("Item");
        var classCode = filters.GetString("Class");
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);

        // The seven sources beside the dates: which movement
        // families count in the period in/out columns. On-hand
        // itself always counts every movement, so unchecking a
        // source never invents a false shortage.
        var sources = new List<string>();
        void Source(string key, params string[] codes)
        {
            if (filters.GetString(key) != "0")
                sources.AddRange(codes);
        }
        Source("SrcSales", "SAL", "POS");
        Source("SrcPurchases", "PUR");
        Source("SrcSalesReturn", "SRT");
        Source("SrcPurchaseReturn", "PRT");
        Source("SrcStockIn", "ENT");
        Source("SrcStockOut", "EXT");
        Source("SrcOpening", "OPN");

        // Shortages come from the dedicated query: available quantity
        // only (reserved stock is not available), including items
        // with a minimum but no balance row. Blank item = every
        // item at/below its minimum.
        var raw = await RptQuery.ShortagesAsync(
            wh, item, classCode, ct, from, to, sources);

        // Needed quantity comes from the one replenishment evaluator
        // (effective level, max target, EOQ, lot/multiple rounding),
        // the same rule planning uses — never a local min-minus-hand.
        var rows = raw
            .Select(r =>
            {
                var onHand = ToDec(r.GetValueOrDefault("AvailableQty"));
                var levels = new ItemLevels(
                    ToDec(r.GetValueOrDefault("MinQty")),
                    ToDec(r.GetValueOrDefault("MaxQty")),
                    ToDec(r.GetValueOrDefault("ReorderPoint")),
                    ToDec(r.GetValueOrDefault("SafetyStock")),
                    ToDec(r.GetValueOrDefault("EconomicOrderQty")),
                    ToDec(r.GetValueOrDefault("LotSize")),
                    ToDec(r.GetValueOrDefault("OrderMultiple")));
                var result = ReplenishEval.Evaluate(levels, onHand);
                var avgCost = ToDec(r.GetValueOrDefault("AvgCost"));
                return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
                {
                    ["Warehouse"] = r.GetValueOrDefault("Warehouse"),
                    ["ItemCode"] = r.GetValueOrDefault("ItemCode"),
                    ["ItemName"] = r.GetValueOrDefault("ItemName"),
                    ["ClassName"] = r.GetValueOrDefault("ClassName"),
                    ["QtyIn"] = ToDec(r.GetValueOrDefault("QtyIn")),
                    ["QtyOut"] = ToDec(r.GetValueOrDefault("QtyOut")),
                    ["Unit"] = r.GetValueOrDefault("Unit"),
                    ["OnHand"] = onHand,
                    ["MinQty"] = result.EffectiveLevel,
                    ["Needed"] = result.NeededQty,
                    ["AvgCost"] = avgCost,
                    ["NeededValue"] = result.NeededQty * avgCost,
                };
            })
            .OrderBy(x => x["ItemCode"])
            .ToList();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["ItemName"] = T("Reports.Totals"),
                ["Needed"] = rows.Sum(x => ToDec(x["Needed"])),
                ["NeededValue"] = rows.Sum(x => ToDec(x["NeededValue"])),
            }
        };
    }

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

// ---- merged from cod/app/src/Views/Reports/StagnantWin.cs ----
/// <summary>Stock on hand with no outbound movement within the chosen number of days.</summary>
public sealed class StagnantWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.StagnantItems",
        TitleTextKey = "Reports.StagnantItems",
        Columns = new RptCol[]
        {
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
            new() { Key = "OnHand", HeaderTextKey = "Reports.Col.OnHand", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "AvgCost", HeaderTextKey = "Reports.Col.AvgCost", Type = RptColType.Money, Width = 100, Format = "N4" },
            new() { Key = "Value", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 120 },
            new() { Key = "ClassCode", HeaderTextKey = "Reports.Col.Class", Type = RptColType.Text, Width = 100, VisibleByDefault = false },
            new() { Key = "LastOutDate", HeaderTextKey = "Reports.Col.LastMovement", Type = RptColType.Date, Width = 110 },
            new() { Key = "DaysIdle", HeaderTextKey = "Reports.Col.DaysIdle", Type = RptColType.WholeNumber, Width = 100 }
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Days", LabelTextKey = "Reports.Filter.StaleDays", Kind = RptFltKind.Number, DefaultValue = "90" },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "Class", LabelTextKey = "Inventory.ClassFilter", Kind = RptFltKind.ItemClass },
            new() { Key = "MinValue", LabelTextKey = "Reports.Col.Value", Kind = RptFltKind.Number },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var days = RptWinUtil.ParseInt(filters.GetString("Days"), 90);
        var minValue = decimal.TryParse(filters.GetString("MinValue"),
            NumberStyles.Number, CultureInfo.InvariantCulture, out var mv) ? mv : 0m;
        var raw = await RptQuery.StagnantItemsAsync(days,
            filters.GetString("Warehouse"), filters.GetString("Class"), minValue, ct);
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        foreach (var row in rows)
        {
            var last = RptWinUtil.ParseDate(row.GetValueOrDefault("LastOutDate"));
            if (row is Dictionary<string, object?> writable)
                writable["DaysIdle"] = last is null
                    ? null : Math.Max(0, (AppClock.Today - last.Value.Date).Days);
        }
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName", "AvgCost")
        };
    }
}

// ---- merged from cod/app/src/Views/Reports/StkAdjRptWin.cs ----
public sealed class StkAdjRptWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.StockMovements",
        TitleTextKey = "Reports.StockAdjustment",
        Columns = new RptCol[]
        {
            new() { Key = "MoveDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Width = 110 },
            new() { Key = "MoveType", HeaderTextKey = "Reports.Col.MoveType", Width = 80 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Width = 120 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Width = 200 },
            new() { Key = "QtyIn", HeaderTextKey = "Reports.Col.QtyIn", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "QtyOut", HeaderTextKey = "Reports.Col.QtyOut", Type = RptColType.FractionalNumber, Width = 90, Format = "N3" },
            new() { Key = "UnitCost", HeaderTextKey = "Reports.Col.AvgCost", Type = RptColType.Money, Width = 90, Format = "N4" },
            new() { Key = "MoveValue", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Note", HeaderTextKey = "Reports.Col.Note", Width = 240 },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "Document", LabelTextKey = "Reports.Col.DocNo", Kind = RptFltKind.Text },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
        }
    };

    protected override IReadOnlyList<KeyValuePair<string, string>> LoadWarehouseChoices()
        => RptQuery.WarehouseChoices();

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var item = filters.GetString("Item");
        var warehouse = filters.GetString("Warehouse");
        var document = filters.GetString("Document");
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = await RptQuery.StockAdjustmentsAsync(item, warehouse, document, from, to, ct);
        var rows = raw.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["MoveDate"] = r.GetValueOrDefault("MoveDate"),
            ["Warehouse"] = FormatWarehouse(r),
            ["MoveType"] = r.GetValueOrDefault("MoveType"),
            ["DocNo"] = r.GetValueOrDefault("DocNo"),
            ["ItemCode"] = r.GetValueOrDefault("ItemCode"),
            ["ItemName"] = r.GetValueOrDefault("ItemName"),
            ["QtyIn"] = Dec(r.GetValueOrDefault("QtyIn")),
            ["QtyOut"] = Dec(r.GetValueOrDefault("QtyOut")),
            ["UnitCost"] = Dec(r.GetValueOrDefault("UnitCost")),
            ["MoveValue"] = (Dec(r.GetValueOrDefault("QtyIn")) - Dec(r.GetValueOrDefault("QtyOut")))
                * Dec(r.GetValueOrDefault("UnitCost")),
            ["Note"] = r.GetValueOrDefault("Note"),
        }).ToList();
        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            Totals = new Dictionary<string, object?>
            {
                ["ItemName"] = T("Reports.Totals"),
                ["QtyIn"] = rows.Sum(x => Dec(x["QtyIn"])),
                ["QtyOut"] = rows.Sum(x => Dec(x["QtyOut"])),
                ["MoveValue"] = rows.Sum(x => Dec(x["MoveValue"])),
            }
        };
    }

    private static decimal Dec(object? v) => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);

    private static string FormatWarehouse(IReadOnlyDictionary<string, object?> row)
    {
        var code = Convert.ToString(row.GetValueOrDefault("Warehouse"), CultureInfo.InvariantCulture) ?? "";
        var nameAr = Convert.ToString(row.GetValueOrDefault("WarehouseName"), CultureInfo.InvariantCulture) ?? "";
        var nameEn = Convert.ToString(row.GetValueOrDefault("WarehouseNameEn"), CultureInfo.InvariantCulture) ?? "";
        var name = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(nameEn)
            ? nameAr
            : nameEn;
        return string.IsNullOrWhiteSpace(name) ? code : $"{code} — {name}";
    }
}

// ---- merged from cod/app/src/Views/Reports/StkBalWin.cs ----
/// <summary>
/// Warehouse Inventory (جرد المستودعات, owner 2026-12-18): the
/// very important stock window. Rich top filters (item,
/// warehouse, class صنف and items group as distinct entities,
/// unit with equivalent conversion, stock status, sales-period
/// dates, most-sold/stagnant ranking + Top N, quantity and price
/// ranges), header click sort + header filter popup, a big table
/// with many addable columns (column chooser, saved per user),
/// researched right-mouse commands, and clicking a item opens
/// its Item Movement (حركة مادة). Opens filling the full
/// bounds of the main window; loads off the UI thread, cancellable
/// and paged, so it never freezes. Service/non-stock items
/// never appear as stock rows. Comparison:
/// docs/WAREHOUSE_INVENTORY_2026-12-18.md.
/// </summary>
public sealed class StkBalWin : RptBase
{
    private readonly string? _presetItem;
    private int _pageSize = 1000;
    private IReadOnlyList<KeyValuePair<string, string>>? _warehouseChoices;
    private IReadOnlyList<KeyValuePair<string, string>>? _classChoices;
    private IReadOnlyList<KeyValuePair<string, string>>? _unitChoices;
    private static readonly string[] LineSuffix = { "LINE" };

    public StkBalWin(string? presetItem = null)
        => _presetItem = presetItem;

    // Full bounds of the main window on every open (owner
    // 2026-12-18: «كامل حدود النافذة الرئيسية»).
    protected override bool OpenFullOwnerBounds => true;
    protected override bool HeaderFiltersEnabled => true;
    protected override bool LoadOffUiThread => true;
    // One big table is the window; no Analysis tab burying it.
    protected override bool HideAnalysisTab => true;

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.StockBalances",
        TitleTextKey = "Inventory.WarehouseInventory",
        Columns = new RptCol[]
        {
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 120 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 120, AllowHide = false },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 240, AllowHide = false },
            new() { Key = "Class", HeaderTextKey = "Reports.Col.Class", Type = RptColType.Text, Width = 130 },
            new() { Key = "ItemsGroup", HeaderTextKey = "Inventory.ItemGroupFilter", Type = RptColType.Text, Width = 130, VisibleByDefault = false },
            new() { Key = "Unit", HeaderTextKey = "Reports.Col.Unit", Type = RptColType.Text, Width = 80 },
            new() { Key = "Equivalent", HeaderTextKey = "Reports.Col.Equivalent", Type = RptColType.FractionalNumber, Width = 90, Format = "N4", VisibleByDefault = false },
            new() { Key = "UnitsCount", HeaderTextKey = "Reports.Col.UnitsCount", Type = RptColType.WholeNumber, Width = 80, VisibleByDefault = false },
            new() { Key = "OnHand", HeaderTextKey = "Reports.Col.OnHand", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "Reserved", HeaderTextKey = "Reports.Col.Reserved", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Available", Type = RptColType.FractionalNumber, Width = 110, Format = "N3" },
            new() { Key = "MinQty", HeaderTextKey = "Reports.Col.MinQty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "ReorderQty", HeaderTextKey = "Reports.Col.ReorderQty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3", VisibleByDefault = false },
            new() { Key = "MaxQty", HeaderTextKey = "Reports.Col.MaxQty", Type = RptColType.FractionalNumber, Width = 100, Format = "N3", VisibleByDefault = false },
            new() { Key = "AvgCost", HeaderTextKey = "Reports.Col.AvgCost", Type = RptColType.Money, Width = 100, Format = "N4" },
            new() { Key = "Value", HeaderTextKey = "Reports.Col.Value", Type = RptColType.Money, Width = 120, Format = "N2" },
            new() { Key = "SalePrice", HeaderTextKey = "Reports.Col.SalePrice", Type = RptColType.Money, Width = 100, Format = "N2" },
            new() { Key = "SaleValue", HeaderTextKey = "Reports.Col.SaleValue", Type = RptColType.Money, Width = 120, Format = "N2", VisibleByDefault = false },
            new() { Key = "QtySold", HeaderTextKey = "Reports.Col.QtySold", Type = RptColType.FractionalNumber, Width = 100, Format = "N3" },
            new() { Key = "SoldValue", HeaderTextKey = "Reports.Col.SoldValue", Type = RptColType.Money, Width = 110, Format = "N2", VisibleByDefault = false },
            new() { Key = "LastSale", HeaderTextKey = "Reports.Col.LastSaleDate", Type = RptColType.Date, Width = 100, VisibleByDefault = false },
            new() { Key = "LastMovement", HeaderTextKey = "Reports.Col.LastMovement", Type = RptColType.Date, Width = 100, VisibleByDefault = false },
            new() { Key = "DaysCover", HeaderTextKey = "Reports.Col.DaysCover", Type = RptColType.FractionalNumber, Width = 90, Format = "N1", VisibleByDefault = false },
            new() { Key = "Abc", HeaderTextKey = "Reports.Col.AbcClass", Type = RptColType.Text, Width = 70, VisibleByDefault = false },
            new() { Key = "Barcode", HeaderTextKey = "Reports.Col.Barcode", Type = RptColType.Text, Width = 140, VisibleByDefault = false },
            new() { Key = "Brand", HeaderTextKey = "Reports.Col.Brand", Type = RptColType.Text, Width = 110, VisibleByDefault = false },
            new() { Key = "ShelfBin", HeaderTextKey = "Reports.Col.ShelfBin", Type = RptColType.Text, Width = 100, VisibleByDefault = false },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item, DefaultValue = _presetItem },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Warehouse },
            new() { Key = "Class", LabelTextKey = "Inventory.ClassFilter", Kind = RptFltKind.ItemClass },
            // No Items-group top filter (Man 2026-12-18 10:14: the
            // field is not essential in most windows, and research
            // does not prove it essential here — class is the
            // stock classification). Items group remains only as
            // an optional hidden column in the chooser.
            new() { Key = "Unit", LabelTextKey = "Reports.Col.Unit", Kind = RptFltKind.Unit },
            new()
            {
                Key = "State",
                LabelTextKey = "Inventory.StockStatusFilter",
                Kind = RptFltKind.Choice,
                Choices = new[]
                {
                    new KeyValuePair<string, string>("", "Reports.Filter.All"),
                    new KeyValuePair<string, string>("IN_STOCK", "Inventory.StockStatus.InStock"),
                    new KeyValuePair<string, string>("OUT_OF_STOCK", "Inventory.StockStatus.OutOfStock"),
                    new KeyValuePair<string, string>("REORDER", "Inventory.StockStatus.Reorder"),
                    new KeyValuePair<string, string>("NEGATIVE", "Inventory.StockStatus.Negative")
                }
            },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
            new()
            {
                Key = "Ranking",
                LabelTextKey = "Reports.Filter.Ranking",
                Kind = RptFltKind.Choice,
                Choices = new[]
                {
                    new KeyValuePair<string, string>("", "Reports.Filter.All"),
                    new KeyValuePair<string, string>("MOST_QTY", "Reports.RankingChoice.MostSoldQty"),
                    new KeyValuePair<string, string>("MOST_VALUE", "Reports.RankingChoice.MostSoldValue"),
                    new KeyValuePair<string, string>("LEAST_QTY", "Reports.RankingChoice.LeastSold"),
                    new KeyValuePair<string, string>("STAGNANT", "Reports.RankingChoice.Stagnant")
                }
            },
            new() { Key = "Top", LabelTextKey = "Reports.Filter.Top", Kind = RptFltKind.Number },
            new() { Key = "QtyFrom", LabelTextKey = "Reports.Filter.QtyFrom", Kind = RptFltKind.Number },
            new() { Key = "QtyTo", LabelTextKey = "Reports.Filter.QtyTo", Kind = RptFltKind.Number },
            new()
            {
                Key = "PriceBasis",
                LabelTextKey = "Reports.Filter.PriceBasis",
                Kind = RptFltKind.Choice,
                Choices = new[]
                {
                    new KeyValuePair<string, string>("SALE", "Reports.Col.SalePrice"),
                    new KeyValuePair<string, string>("COST", "Reports.Col.AvgCost"),
                    new KeyValuePair<string, string>("VALUE", "Reports.Col.Value")
                }
            },
            new() { Key = "PriceFrom", LabelTextKey = "Reports.Filter.PriceFrom", Kind = RptFltKind.Number },
            new() { Key = "PriceTo", LabelTextKey = "Reports.Filter.PriceTo", Kind = RptFltKind.Number },
            new()
            {
                Key = "PageSize",
                LabelTextKey = "Reports.Filter.PageSize",
                Kind = RptFltKind.Choice,
                DefaultValue = "1000",
                Choices = new[]
                {
                    new KeyValuePair<string, string>("500", "500"),
                    new KeyValuePair<string, string>("1000", "1000"),
                    new KeyValuePair<string, string>("2500", "2500"),
                    new KeyValuePair<string, string>("5000", "5000"),
                    new KeyValuePair<string, string>("0", "Reports.Filter.All")
                }
            }
        }
    };

    // Choice lists load off the UI thread (PrepareFiltersAsync) and
    // are cached for the filter-bar rebuild; the loaders below only
    // read the cache, so rebuilding filters never blocks on the DB.
    protected override async Task PrepareFiltersAsync(CancellationToken ct)
    {
        await Task.Run(() =>
        {
            _warehouseChoices = RptQuery.WarehouseChoices();
            _classChoices = RptQuery.ClassChoices();
            _unitChoices = new[] { new KeyValuePair<string, string>("", T("Reports.Filter.All")) }
                .Concat(MatRepo.LoadUnitNameSuggestions()
                    .Select(unit => new KeyValuePair<string, string>(unit, unit)))
                .ToList();
        }, ct);
    }

    protected override IReadOnlyList<KeyValuePair<string, string>> LoadWarehouseChoices()
        => _warehouseChoices ?? RptQuery.WarehouseChoices();

    protected override IReadOnlyList<KeyValuePair<string, string>> LoadClassChoices()
        => _classChoices ?? RptQuery.ClassChoices();

    protected override IReadOnlyList<KeyValuePair<string, string>> LoadUnitChoices()
        => _unitChoices ?? base.LoadUnitChoices();

    protected override IReadOnlyList<ReportAction> BuildExtraActions() => new[]
    {
        new ReportAction("Reports.ShowMore", async () =>
        {
            _pageSize = _pageSize <= 0 ? 1000 : _pageSize * 2;
            await RefreshReportAsync();
        }),
        new ReportAction("Reports.ClearFilters", async () =>
        {
            _pageSize = 1000;
            await ResetReportFiltersAsync();
        })
    };

    // Clicking a item (code or name) opens its movement
    // window for the chosen period; double-click/Enter anywhere
    // on the row does the same.
    protected override void OnCellClick(
        IReadOnlyDictionary<string, object?> row, string columnKey)
    {
        if (columnKey is "ItemCode" or "ItemName")
            OpenMovement(row);
    }

    protected override void OnRowDrill(IReadOnlyDictionary<string, object?> row)
        => OpenMovement(row);

    private void OpenMovement(IReadOnlyDictionary<string, object?> row)
    {
        var code = row.GetValueOrDefault("ItemCode")?.ToString();
        if (string.IsNullOrWhiteSpace(code))
            return;
        var filters = CurrentFilters();
        new MatMoveWin(
            code,
            filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1)),
            filters.GetDateOr("To", AppClock.Today))
        { Owner = this }.Show();
    }

    // Researched right-mouse commands (Dynamics transactions jump,
    // Al-Ameen row menu, Phenix rich menu): movement, card,
    // filter-by this warehouse/class, columns. The central grid
    // menu (search/copy/select/fit) stays above them.
    protected override IReadOnlyList<ReportAction> BuildRowContextActions(
        IReadOnlyDictionary<string, object?> row) => new[]
    {
        new ReportAction("Inventory.ItemMovement", () =>
        {
            OpenMovement(row);
            return Task.CompletedTask;
        }),
        new ReportAction("Inventory.ItemCard", () =>
        {
            if (row.GetValueOrDefault("ItemId") is { } id &&
                long.TryParse(Convert.ToString(id, CultureInfo.InvariantCulture),
                    out var itemId))
            {
                var card = new MatCard { Owner = this };
                card.OpenItem(itemId);
                card.Show();
            }
            return Task.CompletedTask;
        }),
        new ReportAction("Reports.Context.OnlyWarehouse", () =>
            SetFilterAndRefreshAsync(
                "Warehouse", row.GetValueOrDefault("WarehouseId")?.ToString())),
        new ReportAction("Reports.Context.OnlyClass", () =>
            SetFilterAndRefreshAsync(
                "Class", row.GetValueOrDefault("ClassCode")?.ToString())),
        new ReportAction("Common.Columns", () =>
        {
            OpenColumnChooser();
            return Task.CompletedTask;
        })
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        if (to < from)
            (from, to) = (to, from);
        var pageSize = ParseInt(filters.GetString("PageSize"), 1000);
        var limit = pageSize <= 0 ? 0 : Math.Max(pageSize, _pageSize);
        var page = await RptQuery.WarehouseInventoryAsync(new WhInvFlt(
            Item: filters.GetString("Item"),
            Warehouse: filters.GetString("Warehouse"),
            Class: filters.GetString("Class"),
            ItemsGroup: null, // no items-group filter (Man 2026-12-18 10:14)
            Unit: filters.GetString("Unit"),
            State: filters.GetString("State"),
            Ranking: filters.GetString("Ranking"),
            Top: ParseInt(filters.GetString("Top"), 0),
            QtyFrom: ParseDec(filters.GetString("QtyFrom")),
            QtyTo: ParseDec(filters.GetString("QtyTo")),
            PriceBasis: filters.GetString("PriceBasis"),
            PriceFrom: ParseDec(filters.GetString("PriceFrom")),
            PriceTo: ParseDec(filters.GetString("PriceTo")),
            Limit: limit), from, to, ct);

        var isArabic = string.Equals(
            App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase);
        string Display(
            IReadOnlyDictionary<string, object?> r,
            string codeKey, string nameKey, string nameEnKey)
        {
            var code = r.GetValueOrDefault(codeKey)?.ToString() ?? string.Empty;
            var name = (isArabic
                ? r.GetValueOrDefault(nameKey)
                : r.GetValueOrDefault(nameEnKey))?.ToString();
            if (string.IsNullOrWhiteSpace(name))
                name = r.GetValueOrDefault(nameKey)?.ToString();
            return string.IsNullOrWhiteSpace(name) || name == code
                ? code
                : $"{code} — {name}";
        }

        var rows = page.Rows.Select(r =>
        {
            var row = new Dictionary<string, object?>(r, StringComparer.Ordinal)
            {
                ["Warehouse"] = Display(r, "Warehouse", "WarehouseName", "WarehouseNameEn"),
                ["Class"] = Display(r, "ClassCode", "ClassName", "ClassNameEn"),
                ["ItemsGroup"] = Display(r, "GroupCode", "GroupName", "GroupNameEn"),
                ["Status"] = T(r.GetValueOrDefault("Status")?.ToString() switch
                {
                    "OUT_OF_STOCK" => "Inventory.StockStatus.OutOfStock",
                    "REORDER" => "Inventory.StockStatus.Reorder",
                    "NEGATIVE" => "Inventory.StockStatus.Negative",
                    _ => "Inventory.StockStatus.InStock"
                })
            };
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();

        return new RptData
        {
            Columns = BuildDefinition().Columns,
            Rows = rows,
            StatusNote = page.Truncated
                ? Tf("Reports.TruncatedNote", rows.Count)
                : null,
            Totals = new Dictionary<string, object?>
            {
                ["ItemName"] = T("Reports.Totals"),
                ["OnHand"] = rows.Sum(x => ToDec(x["OnHand"])),
                ["Reserved"] = rows.Sum(x => ToDec(x["Reserved"])),
                ["Qty"] = rows.Sum(x => ToDec(x["Qty"])),
                ["Value"] = rows.Sum(x => ToDec(x["Value"])),
                ["SaleValue"] = rows.Sum(x => ToDec(x["SaleValue"])),
                ["QtySold"] = rows.Sum(x => ToDec(x["QtySold"])),
                ["SoldValue"] = rows.Sum(x => ToDec(x["SoldValue"])),
            }
        };
    }

    private static int ParseInt(string? value, int fallback)
        => int.TryParse(value?.Trim(), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var parsed) && parsed >= 0
            ? parsed : fallback;

    private static decimal? ParseDec(string? value)
        => decimal.TryParse(value?.Trim(), NumberStyles.Number,
            CultureInfo.InvariantCulture, out var parsed)
            ? parsed : null;

    private static decimal ToDec(object? v)
        => v is null ? 0m : Convert.ToDecimal(v, CultureInfo.InvariantCulture);
}

/// <summary>Serial-number movement trace (Al-Ameen serial reports group).</summary>
public sealed class SerialMoveWin : RptBase
{
    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Inv.SerialMovement",
        TitleTextKey = "Reports.SerialMovement",
        Columns = new RptCol[]
        {
            new() { Key = "MoveDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "SerialNo", HeaderTextKey = "Reports.Col.SerialNo", Type = RptColType.Text, Width = 160 },
            new() { Key = "ItemCode", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
            new() { Key = "ItemName", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 200 },
            new() { Key = "MoveType", HeaderTextKey = "Reports.Col.MoveType", Type = RptColType.Text, Width = 90 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 120 },
            new() { Key = "Warehouse", HeaderTextKey = "Reports.Col.Warehouse", Type = RptColType.Text, Width = 110 },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 100 },
            new() { Key = "Qty", HeaderTextKey = "Reports.Col.Qty", Type = RptColType.FractionalNumber, Width = 80, Format = "N3" },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "Item", LabelTextKey = "Inventory.ItemFilter", Kind = RptFltKind.Item },
            new() { Key = "Serial", LabelTextKey = "Reports.Col.SerialNo", Kind = RptFltKind.Text },
            new() { Key = "Warehouse", LabelTextKey = "Reports.Filter.Warehouse", Kind = RptFltKind.Text },
            new() { Key = "Status", LabelTextKey = "Reports.Filter.Status", Kind = RptFltKind.Text },
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1) },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today },
        }
    };

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var raw = (await RptQuery.SerialMovesAsync(from, to, ct)).Where(r =>
            RptWinUtil.Matches(r, filters.GetString("Item"), "ItemCode", "ItemName") &&
            RptWinUtil.Matches(r, filters.GetString("Serial"), "SerialNo") &&
            RptWinUtil.Matches(r, filters.GetString("Warehouse"), "Warehouse") &&
            RptWinUtil.Matches(r, filters.GetString("Status"), "Status")).ToList();
        var def = BuildDefinition();
        var rows = RptWinUtil.Map(raw, def.Columns);
        return new RptData { Columns = def.Columns, Rows = rows, Totals = RptWinUtil.SumTotals(rows, def.Columns, T("Reports.Totals"), "ItemName") };
    }
}
