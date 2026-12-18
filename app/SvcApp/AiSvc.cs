using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Infrastructure;

namespace ShouTech.App.Services;

/// <summary>
/// Free, fast, local AI assistant (docs/AI_ASSISTANT_2026-12-09.md).
/// Deterministic intent parsing (ar/en/fr/tr keywords) + indexed
/// report queries over the CURRENT company only. No paid API, no
/// network, no fake model: answers are computed from real posted
/// data through the same Rpt queries the reports use, and every
/// change is a PROPOSAL that needs explicit user approval before
/// anything is recorded. Proposal/validation/decision are written
/// to ai_assistant_audit (migration 156) with the question hash and
/// source reference, never the raw question text alone.
/// An optional local model may later rephrase, but is never
/// required and never decides numbers or postings.
/// </summary>
public static class AiSvc
{
    public enum Intent
    {
        Unknown, Cash, Receivables, Payables, Sales, Purchases,
        LowStock, Overdue, TopCustomers, Dashboard,
        Categorize, Reconcile, DraftInvoice, DraftBill
    }

    public sealed record Proposal(string Kind, string Title, string Details, string SourceRef);

    public sealed record Answer(
        Intent Intent, IReadOnlyList<string> Lines, string SourceRef,
        Proposal? Proposal, IReadOnlyList<(string Label, decimal Value)> Chart);

    private static string T(string key, string fallback)
    {
        var value = AppHost.Localization.GetString(key);
        return string.IsNullOrWhiteSpace(value) || value == key ? fallback : value;
    }

    private static string Tf(string key, string fallback, params object[] args)
        => string.Format(CultureInfo.CurrentCulture, T(key, fallback), args);

    private static readonly string[] Langs = { "ar", "en", "fr", "tr" };

    private static readonly (Intent Intent, string[] Keys)[] Rules =
    {
        (Intent.Categorize, new[] { "categor", "classify", "catégor", "sınıflandır" }),
        (Intent.Reconcile, new[] { "reconcil", "rapproch", "mutabakat" }),
        // Bill before invoice: "create purchase invoice" and the Arabic
        // purchase-invoice phrase contain the generic invoice words.
        (Intent.DraftBill, new[] { "bill from", "create bill", "purchase invoice", "supplier bill", "facture d'achat", "alış faturası" }),
        (Intent.DraftInvoice, new[] { "invoice for", "create invoice", "sales invoice", "facture pour", "fatura oluştur" }),
        (Intent.Overdue, new[] { "overdue", "late payment", "en retard", "gecikmiş" }),
        (Intent.TopCustomers, new[] { "top customer", "best customer", "meilleurs clients", "en iyi müşteri" }),
        (Intent.LowStock, new[] { "low stock", "shortage", "rupture", "düşük stok" }),
        (Intent.Receivables, new[] { "receivable", "owed to", "créances", "alacak" }),
        (Intent.Payables, new[] { "payable", "we owe", "dettes", "borç" }),
        (Intent.Cash, new[] { "cash", "trésorerie", "nakit", "kasa" }),
        (Intent.Sales, new[] { "sales", "ventes", "satış" }),
        (Intent.Purchases, new[] { "purchases", "achats", "alış" }),
        (Intent.Dashboard, new[] { "dashboard", "summary", "analyze", "analysis", "tableau de bord", "özet", "analiz" }),
    };

    public static Intent Parse(string question)
    {
        var q = LookupSearch.Normalize(question ?? string.Empty);
        foreach (var (intent, keys) in Rules)
        {
            // Arabic (and localized) keywords live in the Lang catalogs
            // (Ai.Keywords.<Intent>, pipe-separated), never in source.
            var localized = Langs
                .SelectMany(lang => AppHost.Localization
                    .GetString($"Ai.Keywords.{intent}", lang, string.Empty)
                    .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            if (keys.Concat(localized).Any(k =>
                    q.Contains(LookupSearch.Normalize(k), StringComparison.Ordinal)))
                return intent;
        }
        return Intent.Unknown;
    }

    /// <summary>
    /// Extracts the money amount from a request. Handles Western and
    /// Arabic-Indic digits, thousands grouping in either convention
    /// (1,250.50 / 1.250,50 / 1 250,50), and prefers a number next to
    /// an amount cue or currency over an unrelated code or year.
    /// Dates and percentages are not amounts.
    /// </summary>
    public static decimal? ParseAmount(string question)
    {
        var text = NormalizeDigits(question ?? string.Empty);
        var candidates = new List<(decimal Value, int Score, int Index)>();
        var dateSpans = Regex.Matches(text,
                @"\d{4}[-/]\d{1,2}[-/]\d{1,2}|\d{1,2}[-/]\d{1,2}[-/]\d{2,4}")
            .Select(m => (m.Index, End: m.Index + m.Length)).ToList();
        foreach (Match match in Regex.Matches(text,
            @"(?<![\d.,])\d{1,3}(?:[ .,\u00A0]\d{3})+(?:[.,]\d{1,4})?(?![\d])|(?<![\d.,])\d+(?:[.,]\d{1,4})?(?![\d])"))
        {
            if (dateSpans.Any(span => match.Index < span.End &&
                    match.Index + match.Length > span.Index))
                continue;
            var raw = match.Value.Trim();
            var before = text[..match.Index].TrimEnd();
            var after = text[(match.Index + match.Length)..].TrimStart();
            if (after.StartsWith('%') || after.StartsWith("percent", StringComparison.OrdinalIgnoreCase))
                continue;
            if ((before.EndsWith('-') || before.EndsWith('/')) &&
                Regex.IsMatch(before, @"\d{4}[-/]\d{1,2}[-/]?$"))
                continue;
            if (!TryParseGrouped(raw, out var value) || value <= 0)
                continue;
            var score = 0;
            var window = (before.Length > 24 ? before[^24..] : before) + " " +
                         (after.Length > 16 ? after[..16] : after);
            if (Regex.IsMatch(window,
                @"\b(for|from|amount|total|price|value|of|de|pour|tutar)\b|SAR|USD|EUR|TRY|KWD|AED|QAR|BHD|OMR|JOD|EGP|IQD|LBP|SYP|\$|€|£",
                RegexOptions.IgnoreCase))
                score += 10;
            if (raw.Contains('.') || raw.Contains(',') || raw.Contains(' '))
                score += 2;
            if (value is >= 1900 and <= 2100 && raw.Length == 4)
                score -= 8;
            candidates.Add((value, score, match.Index));
        }
        return candidates.Count == 0
            ? null
            : candidates.OrderByDescending(c => c.Score).ThenBy(c => c.Index).First().Value;
    }

    private static string NormalizeDigits(string text)
    {
        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (chars[i] is >= '\u0660' and <= '\u0669') chars[i] = (char)('0' + chars[i] - '\u0660');
            else if (chars[i] is >= '\u06F0' and <= '\u06F9') chars[i] = (char)('0' + chars[i] - '\u06F0');
            else if (chars[i] == '\u066B') chars[i] = '.';
            else if (chars[i] == '\u066C') chars[i] = ',';
        }
        return new string(chars);
    }

    private static bool TryParseGrouped(string raw, out decimal value)
    {
        value = 0m;
        var text = raw.Replace("\u00A0", " ", StringComparison.Ordinal).Trim();
        var hasDot = text.Contains('.');
        var hasComma = text.Contains(',');
        string normalized;
        if (hasDot && hasComma)
        {
            var decimalSep = text.LastIndexOf('.') > text.LastIndexOf(',') ? '.' : ',';
            var groupSep = decimalSep == '.' ? ',' : '.';
            normalized = text.Replace(" ", string.Empty, StringComparison.Ordinal)
                .Replace(groupSep.ToString(), string.Empty, StringComparison.Ordinal)
                .Replace(decimalSep, '.');
        }
        else if (hasDot || hasComma)
        {
            var sep = hasDot ? '.' : ',';
            var parts = text.Replace(" ", string.Empty, StringComparison.Ordinal).Split(sep);
            normalized = parts.Length > 2 || (parts.Length == 2 && parts[1].Length == 3 && parts[0].Length <= 3)
                ? string.Concat(parts)
                : string.Join(".", parts);
        }
        else
        {
            normalized = text.Replace(" ", string.Empty, StringComparison.Ordinal);
        }
        return decimal.TryParse(normalized, NumberStyles.Number,
            CultureInfo.InvariantCulture, out value);
    }

    public sealed record Period(DateTime From, DateTime To, string LabelKey, string LabelFallback);

    /// <summary>Period named in the question; default is the current month.</summary>
    public static Period ParsePeriod(string question, DateTime? today = null)
    {
        var day = (today ?? DateTime.Today).Date;
        var q = LookupSearch.Normalize(question ?? string.Empty);
        bool Has(string key, params string[] words)
        {
            var localized = Langs.SelectMany(lang => AppHost.Localization
                .GetString($"Ai.Period.{key}", lang, string.Empty)
                .Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            return words.Concat(localized).Any(w =>
                q.Contains(LookupSearch.Normalize(w), StringComparison.Ordinal));
        }
        if (Has("Yesterday", "yesterday", "hier", "dün"))
            return new Period(day.AddDays(-1), day.AddDays(-1), "Ai.Answer.Yesterday", "yesterday");
        if (Has("Today", "today", "aujourd'hui", "bugün"))
            return new Period(day, day, "Ai.Answer.Today", "today");
        if (Has("LastWeek", "last week", "semaine dernière", "geçen hafta"))
        {
            var start = day.AddDays(-((int)day.DayOfWeek + 6) % 7 - 7);
            return new Period(start, start.AddDays(6), "Ai.Answer.LastWeek", "last week");
        }
        if (Has("LastMonth", "last month", "mois dernier", "geçen ay"))
        {
            var start = new DateTime(day.Year, day.Month, 1).AddMonths(-1);
            return new Period(start, start.AddMonths(1).AddDays(-1), "Ai.Answer.LastMonth", "last month");
        }
        if (Has("LastYear", "last year", "année dernière", "geçen yıl"))
            return new Period(new DateTime(day.Year - 1, 1, 1), new DateTime(day.Year - 1, 12, 31),
                "Ai.Answer.LastYear", "last year");
        if (Has("ThisYear", "this year", "year to date", "ytd", "cette année", "bu yıl"))
            return new Period(new DateTime(day.Year, 1, 1), day, "Ai.Answer.ThisYear", "this year");
        if (Has("ThisWeek", "this week", "cette semaine", "bu hafta"))
        {
            var start = day.AddDays(-((int)day.DayOfWeek + 6) % 7);
            return new Period(start, day, "Ai.Answer.ThisWeek", "this week");
        }
        return new Period(new DateTime(day.Year, day.Month, 1), day,
            "Ai.Answer.ThisMonth", "this month");
    }

    /// <summary>Subject of a categorize request: quoted text wins,
    /// otherwise the words after the categorize keyword/colon.</summary>
    public static string ExtractSubject(string question)
    {
        var text = (question ?? string.Empty).Trim();
        var quoted = Regex.Match(text, "[\"'«](.+?)[\"'»]");
        if (quoted.Success) return quoted.Groups[1].Value.Trim();
        var colon = text.IndexOf(':');
        if (colon >= 0 && colon + 1 < text.Length) return text[(colon + 1)..].Trim();
        foreach (var word in new[] { "categorize", "categorise", "classify", "catégoriser", "sınıflandır" })
        {
            var index = text.IndexOf(word, StringComparison.OrdinalIgnoreCase);
            if (index >= 0)
                return text[(index + word.Length)..].Trim(' ', ':', '-', '\u060C', ',');
        }
        return text;
    }

    private static decimal Dec(IReadOnlyDictionary<string, object?> r, string key)
        => r.TryGetValue(key, out var v) && v is not null
            ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : 0m;

    private static string Txt(IReadOnlyDictionary<string, object?> r, string key)
        => r.TryGetValue(key, out var v) ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";

    private static string Fmt(decimal v) => v.ToString("N2", CultureInfo.CurrentCulture);

    public static async Task<Answer> AskAsync(string question, CancellationToken ct)
    {
        var intent = Parse(question);
        var today = DateTime.Today;
        var period = ParsePeriod(question, today);
        Answer answer;
        switch (intent)
        {
            case Intent.Cash:
            {
                var rows = await RptQuery.CashPositionAsync(today, ct);
                var bal = rows.Count > 0 ? Dec(rows[0], "Balance") : 0m;
                var flow = await RptQuery.CashFlowSectionsAsync(period.From, period.To, ct);
                var lines = new List<string>
                    { Tf("Ai.Answer.CashBalance", "Cash & bank balance: {0}", Fmt(bal)) };
                lines.AddRange(flow.Select(r => $"{Txt(r, "Section")}: {Fmt(Dec(r, "Amount"))}"));
                answer = new Answer(intent, lines, "Rpt.CashPosition/CashFlowSections", null,
                    flow.Select(r => (Txt(r, "Section"), Dec(r, "Amount"))).ToList());
                break;
            }
            case Intent.TopCustomers:
            {
                var rows = await RptQuery.SalesByPartyAsync(period.From, period.To, ct);
                var top = rows.Select(r => (Name: Txt(r, "PartyName"), Total: Dec(r, "Actual")))
                    .Where(x => x.Total > 0).OrderByDescending(x => x.Total).ToList();
                var lines = new List<string>
                {
                    Tf("Ai.Answer.TopCustomers", "Top customers ({0}, net posted sales):",
                        T(period.LabelKey, period.LabelFallback))
                };
                lines.AddRange(top.Take(10).Select(x => $"{x.Name}: {Fmt(x.Total)}"));
                if (top.Count == 0)
                    lines.Add(T("Ai.Answer.NoData", "No posted data in this period."));
                answer = new Answer(intent, lines, "Rpt.SalesByParty", null,
                    top.Take(8).Select(x => (x.Name, x.Total)).ToList());
                break;
            }
            case Intent.Receivables:
            {
                var rows = await RptQuery.CustomerBalancesAsync(ct);
                var owing = rows.Where(r => Dec(r, "Balance") > 0)
                    .OrderByDescending(r => Dec(r, "Balance")).ToList();
                var lines = new List<string>
                    { Tf("Ai.Answer.ReceivablesTotal", "Total receivables: {0} ({1} customers)", Fmt(owing.Sum(r => Dec(r, "Balance"))), owing.Count) };
                lines.AddRange(owing.Take(10).Select(r =>
                    $"{Txt(r, "Code")} {Txt(r, "Name")}: {Fmt(Dec(r, "Balance"))}"));
                answer = new Answer(intent, lines, "Rpt.CustomerBalances", null,
                    owing.Take(8).Select(r => (Txt(r, "Name"), Dec(r, "Balance"))).ToList());
                break;
            }
            case Intent.Payables:
            {
                var rows = await RptQuery.SupplierBalancesAsync(ct);
                var owed = rows.Where(r => Dec(r, "Balance") > 0)
                    .OrderByDescending(r => Dec(r, "Balance")).ToList();
                var lines = new List<string>
                    { Tf("Ai.Answer.PayablesTotal", "Total payables: {0} ({1} suppliers)", Fmt(owed.Sum(r => Dec(r, "Balance"))), owed.Count) };
                lines.AddRange(owed.Take(10).Select(r =>
                    $"{Txt(r, "Code")} {Txt(r, "Name")}: {Fmt(Dec(r, "Balance"))}"));
                answer = new Answer(intent, lines, "Rpt.SupplierBalances", null,
                    owed.Take(8).Select(r => (Txt(r, "Name"), Dec(r, "Balance"))).ToList());
                break;
            }
            case Intent.Sales:
            case Intent.Purchases:
            {
                var sales = intent == Intent.Sales;
                var allRows = sales
                    ? await RptQuery.SalesInvoiceListAsync(period.From, period.To, ct)
                    : await RptQuery.PurchaseInvoiceListAsync(period.From, period.To, ct);
                // Posted only, and never add different currencies together.
                var rows = allRows.Where(r => string.Equals(
                    Txt(r, "Status"), "Posted", StringComparison.OrdinalIgnoreCase)).ToList();
                var byCurrency = rows.GroupBy(r => Txt(r, "Currency"))
                    .Select(g => (Currency: g.Key, Total: g.Sum(r => Dec(r, "Total")), Count: g.Count()))
                    .OrderByDescending(x => x.Total).ToList();
                var lines = new List<string>();
                if (byCurrency.Count == 0)
                    lines.Add(T("Ai.Answer.NoData", "No posted data in this period."));
                foreach (var group in byCurrency)
                    lines.Add(Tf(sales ? "Ai.Answer.SalesTotal" : "Ai.Answer.PurchasesTotal",
                        sales ? "Sales ({0}): {1} {2} ({3} posted documents)"
                              : "Purchases ({0}): {1} {2} ({3} posted documents)",
                        T(period.LabelKey, period.LabelFallback),
                        Fmt(group.Total), group.Currency, group.Count));
                var byParty = rows.GroupBy(r => (Name: Txt(r, "PartyName"), Currency: Txt(r, "Currency")))
                    .Select(g => (g.Key.Name, g.Key.Currency, Total: g.Sum(r => Dec(r, "Total"))))
                    .OrderByDescending(x => x.Total).ToList();
                lines.AddRange(byParty.Take(10).Select(x => $"{x.Name}: {Fmt(x.Total)} {x.Currency}"));
                answer = new Answer(intent, lines,
                    sales ? "Rpt.SalesInvoiceList" : "Rpt.PurchaseInvoiceList", null,
                    byCurrency.Count == 1
                        ? byParty.Take(8).Select(x => (x.Name, x.Total)).ToList()
                        : byCurrency.Select(x => (x.Currency, x.Total)).ToList());
                break;
            }
            case Intent.LowStock:
            {
                var rows = await RptQuery.ShortagesAsync(null, null, null, ct);
                var lines = new List<string>
                    { Tf("Ai.Answer.ShortageLines", "Shortage lines: {0}", rows.Count) };
                lines.AddRange(rows.Take(15).Select(r =>
                    $"{Txt(r, "MaterialCode")} {Txt(r, "MaterialName")}: {Fmt(Dec(r, "AvailableQty"))} / min {Fmt(Dec(r, "MinQty"))} {Txt(r, "Unit")}"));
                answer = new Answer(intent, lines, "Rpt.Shortages", null,
                    rows.Take(8).Select(r => (Txt(r, "MaterialName"), Dec(r, "AvailableQty"))).ToList());
                break;
            }
            case Intent.Overdue:
            {
                var rows = await RptQuery.PartyAgingAsync(true, ct);
                var overdue = rows.Select(r => (
                        Code: Txt(r, "Code"), Name: Txt(r, "Name"),
                        Amount: Dec(r, "Bucket31_60") + Dec(r, "Bucket61_90") + Dec(r, "Bucket90Plus")))
                    .Where(x => x.Amount > 0).OrderByDescending(x => x.Amount).ToList();
                var lines = new List<string>
                {
                    Tf("Ai.Answer.OverdueTotal",
                        "Overdue over 30 days: {0} ({1} customers)",
                        Fmt(overdue.Sum(x => x.Amount)), overdue.Count)
                };
                lines.AddRange(overdue.Take(15).Select(x => $"{x.Code} {x.Name}: {Fmt(x.Amount)}"));
                answer = new Answer(intent, lines, "Rpt.PartyAging", null,
                    overdue.Take(8).Select(x => (x.Name, x.Amount)).ToList());
                break;
            }
            case Intent.Categorize:
            {
                var subject = ExtractSubject(question);
                var match = AccRepo.MatchAccount(subject);
                var details = match.Account is not null
                    ? Tf("Ai.Answer.SuggestedAccount", "Suggested account: {0} - {1} ({2})",
                        match.Account.Code, match.Account.Name, match.Kind)
                    : Tf("Ai.Answer.NoUniqueAccount",
                        "No unique account found for '{0}' ({1} matches). Open the chart to choose.",
                        subject, match.MatchCount);
                answer = new Answer(intent, new[] { details }, "AccRepo.MatchAccount",
                    match.Account is null
                        ? null
                        : new Proposal("categorize",
                            T("Ai.Answer.CategorizeProposal", "Categorize proposal"),
                            details, "chart_of_accounts"),
                    Array.Empty<(string, decimal)>());
                break;
            }
            case Intent.Reconcile:
            {
                var ar = await RptQuery.AccountsReceivableReconciliationAsync(today, ct);
                var inv = await RptQuery.InventoryReconciliationAsync(today, ct);
                decimal Diff(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows)
                    => rows.Count > 0 ? Dec(rows[0], "DifferenceBase") : 0m;
                var arDiff = Diff(ar);
                var invDiff = Diff(inv);
                var lines = new List<string>
                {
                    Tf("Ai.Answer.ReconcileReceivables",
                        "Receivables: subledger {0}, GL {1}, difference {2}",
                        Fmt(ar.Count > 0 ? Dec(ar[0], "SubledgerBase") : 0m),
                        Fmt(ar.Count > 0 ? Dec(ar[0], "GlBalanceBase") : 0m), Fmt(arDiff)),
                    Tf("Ai.Answer.ReconcileInventory",
                        "Inventory: valuation {0}, GL {1}, difference {2}",
                        Fmt(inv.Count > 0 ? Dec(inv[0], "SubledgerBase") : 0m),
                        Fmt(inv.Count > 0 ? Dec(inv[0], "GlBalanceBase") : 0m), Fmt(invDiff)),
                    T("Ai.Answer.ReconcileNote",
                        "Review exceptions in the reconciliation windows; nothing is posted automatically.")
                };
                var hasDifference = Math.Abs(arDiff) > 0.005m || Math.Abs(invDiff) > 0.005m;
                answer = new Answer(intent, lines, "Rpt.Reconciliation",
                    hasDifference
                        ? new Proposal("reconcile",
                            T("Ai.Answer.ReconcileProposal", "Reconciliation review"),
                            string.Join("; ", lines), "journal_entries/party_ledger")
                        : null,
                    Array.Empty<(string, decimal)>());
                break;
            }
            case Intent.DraftInvoice:
            case Intent.DraftBill:
            {
                var amount = ParseAmount(question);
                var kind = intent == Intent.DraftInvoice
                    ? T("Ai.Answer.SalesInvoice", "sales invoice")
                    : T("Ai.Answer.PurchaseBill", "purchase bill");
                var details = amount is null
                    ? Tf("Ai.Answer.DraftNoAmount",
                        "Draft {0}: amount not found in the request. Add an amount and party, then approve.", kind)
                    : Tf("Ai.Answer.DraftAmount",
                        "Draft {0}: amount {1}. Party and lines must be confirmed in the invoice window before posting.",
                        kind, Fmt(amount.Value));
                answer = new Answer(intent, new[] { details }, "proposal-only",
                    new Proposal(intent == Intent.DraftInvoice ? "draft-invoice" : "draft-bill",
                        Tf("Ai.Answer.DraftTitle", "Draft {0}", kind), details, "sales_documents/purchase_documents"),
                    Array.Empty<(string, decimal)>());
                break;
            }
            case Intent.Dashboard:
            {
                var cash = await RptQuery.CashPositionAsync(today, ct);
                var cust = await RptQuery.CustomerBalancesAsync(ct);
                var supp = await RptQuery.SupplierBalancesAsync(ct);
                var sales = (await RptQuery.SalesInvoiceListAsync(period.From, period.To, ct))
                    .Where(r => string.Equals(Txt(r, "Status"), "Posted", StringComparison.OrdinalIgnoreCase)).ToList();
                var purch = (await RptQuery.PurchaseInvoiceListAsync(period.From, period.To, ct))
                    .Where(r => string.Equals(Txt(r, "Status"), "Posted", StringComparison.OrdinalIgnoreCase)).ToList();
                var shortRows = await RptQuery.ShortagesAsync(null, null, null, ct);
                var chart = new List<(string, decimal)>
                {
                    (T("Ai.Answer.Cash", "Cash"), cash.Count > 0 ? Dec(cash[0], "Balance") : 0m),
                    (T("Ai.Answer.Receivables", "Receivables"), cust.Where(r => Dec(r, "Balance") > 0).Sum(r => Dec(r, "Balance"))),
                    (T("Ai.Answer.Payables", "Payables"), supp.Where(r => Dec(r, "Balance") > 0).Sum(r => Dec(r, "Balance"))),
                    (Tf("Ai.Answer.SalesPeriod", "Sales ({0})", T(period.LabelKey, period.LabelFallback)), sales.Sum(r => Dec(r, "Total"))),
                    (Tf("Ai.Answer.PurchasesPeriod", "Purchases ({0})", T(period.LabelKey, period.LabelFallback)), purch.Sum(r => Dec(r, "Total"))),
                };
                var lines = chart.Select(c => $"{c.Item1}: {Fmt(c.Item2)}").ToList();
                lines.Add(Tf("Ai.Answer.ShortageLines", "Shortage lines: {0}", shortRows.Count));
                lines.Add(Tf("Ai.Answer.NetDocuments", "Sales minus purchases: {0}",
                    Fmt(chart[3].Item2 - chart[4].Item2)));
                answer = new Answer(intent, lines, "Rpt.Dashboard", null, chart);
                break;
            }
            default:
                answer = new Answer(intent,
                    new[] { T("Ai.Answer.Help",
                        "Ask about: cash, receivables, payables, sales, purchases, low stock, overdue, top customers, dashboard/analysis, categorize <text>, reconcile, invoice for <amount>, bill from <amount>.") },
                    "help", null,
                    Array.Empty<(string, decimal)>());
                break;
        }
        Audit(question, answer, "proposed");
        return answer;
    }

    /// <summary>Records the user's approval/rejection of a proposal. Approval
    /// here never posts: it only stamps the audit trace; the actual document
    /// is created/posted in its own window under normal permissions.</summary>
    public static void RecordDecision(string question, Answer answer, bool approved)
        => Audit(question, answer, approved ? "approved" : "rejected");

    private static void Audit(string question, Answer answer, string decision)
    {
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(cs)) return;
            var isPg = DatabaseRuntime.IsPostgreSql();
            using DbConnection connection = isPg
                ? new NpgsqlConnection(cs) : new SqliteConnection(cs);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ai_assistant_audit
                    (company_id, user_name, question_hash, intent, proposal, validation, decision, source_ref, created_at)
                VALUES ($c, $u, $h, $i, $p, $v, $d, $s, $t);
                """;
            void Add(string name, object value)
            {
                var p = cmd.CreateParameter();
                p.ParameterName = name;
                p.Value = value;
                cmd.Parameters.Add(p);
            }
            Add("$c", AppState.CurrentCompanyCode ?? string.Empty);
            Add("$u", AppState.CurrentUser?.Username ?? string.Empty);
            Add("$h", Convert.ToHexString(SHA256.HashData(
                Encoding.UTF8.GetBytes(question ?? string.Empty))));
            Add("$i", answer.Intent.ToString());
            Add("$p", answer.Proposal?.Details ?? string.Join("\n", answer.Lines));
            Add("$v", answer.Proposal is null ? "read-only" : "approval-required");
            Add("$d", decision);
            Add("$s", answer.SourceRef);
            Add("$t", DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture));
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AiSvc.Audit");
        }
    }
}
