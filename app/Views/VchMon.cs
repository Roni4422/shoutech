using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Voucher monitor (Man 2026-12-25): the last vouchers window and
/// a dangerous one, so it never appears except for the admin —
/// the ribbon group is hidden for non-admins, RibbonNav refuses
/// the route, and this window itself returns nothing for a
/// non-admin session. It does not edit vouchers by hand: it
/// monitors them AUTOMATICALLY and shows every error it finds —
/// voucher numbering (missing, duplicated, gaps, out of order),
/// unbalanced entries, exchange-rate deviation from the currency
/// bulletin and base-amount mismatch, bad accounts, zero/both-
/// side/negative lines, closed or mismatched fiscal periods,
/// future dates, old drafts, missing poster/description/source,
/// broken reversal links and suspected duplicates. Double-click
/// opens the source operation, where the fix belongs (a voucher
/// is corrected only from the window that created it, or by a
/// compensating reversal — never silently here). Report buttons
/// only: Preview / Print / Close. Researched Al-Ameen currency-
/// rate audit against the bulletin and ERPNext journal controls
/// (numbering continuity, debit=credit, rate review at source);
/// function taken, ShouTech shape. See
/// docs/VOUCHER_MONITOR_RESEARCH_2026-12-25.md.
/// </summary>
public sealed class VchMonWin : RptBase
{
    private static KeyValuePair<string, string> Choice(string value, string key) => new(value, key);

    // CA1861: constant separator array allocated once, not per call.
    private static readonly char[] SearchSeparators = { ' ', '\t' };

    protected override RptDef BuildDefinition() => new()
    {
        ReportKey = "Fin.VoucherMonitor",
        TitleTextKey = "Bonds.MonitorVouchers",
        Columns = new RptCol[]
        {
            new() { Key = "Severity", HeaderTextKey = "Reports.VchMon.Severity", Type = RptColType.Text, Width = 90 },
            new() { Key = "Check", HeaderTextKey = "Reports.VchMon.Check", Type = RptColType.Text, Width = 210 },
            new() { Key = "EntryDate", HeaderTextKey = "Reports.Col.Date", Type = RptColType.Date, Width = 100 },
            new() { Key = "DocNo", HeaderTextKey = "Reports.Col.DocNo", Type = RptColType.Text, Width = 140 },
            new() { Key = "SourceKind", HeaderTextKey = "Reports.Col.DocKind", Type = RptColType.Text, Width = 90 },
            new() { Key = "Account", HeaderTextKey = "Reports.Col.AccountName", Type = RptColType.Text, Width = 200 },
            new() { Key = "Debit", HeaderTextKey = "Reports.Col.Debit", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Credit", HeaderTextKey = "Reports.Col.Credit", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Diff", HeaderTextKey = "Reports.Jr.EntryDiff", Type = RptColType.Money, Width = 110, Format = "N2" },
            new() { Key = "Currency", HeaderTextKey = "Reports.Col.Currency", Type = RptColType.Text, Width = 80 },
            new() { Key = "Rate", HeaderTextKey = "Reports.Col.Rate", Type = RptColType.FractionalNumber, Width = 100, Format = "N6" },
            new() { Key = "BulletinRate", HeaderTextKey = "Reports.VchMon.BulletinRate", Type = RptColType.FractionalNumber, Width = 110, Format = "N6" },
            new() { Key = "DeviationPct", HeaderTextKey = "Reports.VchMon.DeviationPct", Type = RptColType.FractionalNumber, Width = 110, Format = "N2" },
            new() { Key = "Detail", HeaderTextKey = "Reports.VchMon.Detail", Type = RptColType.Text, Width = 340 },
            new() { Key = "Status", HeaderTextKey = "Reports.Col.Status", Type = RptColType.Text, Width = 100, VisibleByDefault = false },
            new() { Key = "CreatedBy", HeaderTextKey = "Reports.Col.CreatedBy", Type = RptColType.Text, Width = 120, VisibleByDefault = false },
        },
        Filters = new RptFlt[]
        {
            new() { Key = "From", LabelTextKey = "Reports.Filter.DateFrom", Kind = RptFltKind.DateFrom, DefaultValue = new DateTime(AppClock.Today.Year, 1, 1), TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "To", LabelTextKey = "Reports.Filter.DateTo", Kind = RptFltKind.DateTo, DefaultValue = AppClock.Today, TabTextKey = "Reports.CcRpt.Period" },
            new() { Key = "Severity", LabelTextKey = "Reports.VchMon.Severity", Kind = RptFltKind.Choice, TabTextKey = "Reports.VchMon.Checks",
                Choices = new[] { Choice("", "Reports.Filter.All"), Choice("Error", "Reports.VchMon.SevError"), Choice("Warning", "Reports.VchMon.SevWarning"), Choice("Info", "Reports.VchMon.SevInfo") } },
            new() { Key = "FxThreshold", LabelTextKey = "Reports.VchMon.FxThreshold", Kind = RptFltKind.Number, DefaultValue = "0.5", TabTextKey = "Reports.VchMon.Checks" },
            new() { Key = "Search", LabelTextKey = "Reports.Section.Search", Kind = RptFltKind.Text, TabTextKey = "Reports.Section.Search" },
        }
    };

    private static string Text(IReadOnlyDictionary<string, object?> r, string key)
        => Convert.ToString(r.GetValueOrDefault(key), CultureInfo.InvariantCulture) ?? string.Empty;

    protected override async Task<RptData> LoadDataAsync(RptFltValues filters, CancellationToken ct)
    {
        var def = BuildDefinition();
        if (!UsrSession.IsAdministrator)
        {
            return new RptData
            {
                Columns = def.Columns,
                Rows = Array.Empty<IReadOnlyDictionary<string, object?>>(),
                StatusNote = T("Reports.VchMon.AdminOnly")
            };
        }
        var from = filters.GetDateOr("From", new DateTime(AppClock.Today.Year, 1, 1));
        var to = filters.GetDateOr("To", AppClock.Today);
        var threshold = decimal.TryParse(filters.GetString("FxThreshold"),
            NumberStyles.Any, CultureInfo.InvariantCulture, out var th) ? th : 0.5m;
        var raw = await RptQuery.VoucherMonitorAsync(from, to, threshold, ct);
        var severity = filters.GetString("Severity") ?? string.Empty;
        var tokens = (filters.GetString("Search") ?? string.Empty)
            .Select(ch => ch is >= '٠' and <= '٩' ? (char)('0' + ch - '٠') : ch)
            .Aggregate(new System.Text.StringBuilder(), (sb, ch) => sb.Append(ch))
            .ToString()
            .Split(SearchSeparators, StringSplitOptions.RemoveEmptyEntries);

        var rows = new List<IReadOnlyDictionary<string, object?>>();
        var errors = 0;
        var warnings = 0;
        var infos = 0;
        foreach (var r in raw)
        {
            var sev = Text(r, "Severity");
            if (sev == "Error") errors++;
            else if (sev == "Warning") warnings++;
            else infos++;
            if (severity.Length > 0 && sev != severity)
                continue;
            var row = new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase)
            {
                ["Severity"] = T("Reports.VchMon.Sev" + sev),
                ["Check"] = T("Reports.VchMon.Chk" + Text(r, "Check")),
                ["Status"] = Text(r, "Status") switch
                {
                    "Draft" => T("Reports.DocStatusDraft"),
                    "Reversed" => T("Reports.Gl.Reversed"),
                    "Posted" => T("Reports.DocStatusPosted"),
                    var other => other
                },
            };
            if (tokens.Length > 0)
            {
                var hay = string.Join(" ", row.Values.Select(v =>
                    Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty));
                if (!tokens.All(t => hay.Contains(t, StringComparison.OrdinalIgnoreCase)))
                    continue;
            }
            rows.Add(row);
        }
        return new RptData
        {
            Columns = def.Columns,
            Rows = rows,
            StatusNote = rows.Count == 0 && raw.Count == 0
                ? T("Reports.VchMon.Clean")
                : Tf("Reports.VchMon.Summary", errors, warnings, infos)
        };
    }
}
