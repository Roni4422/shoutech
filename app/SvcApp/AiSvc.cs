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

    private static readonly string[] HelpLines =
    {
        "Ask about: cash, receivables, payables, sales, purchases, low stock, overdue, top customers, dashboard/analysis, categorize <text>, reconcile, invoice for <amount>, bill from <amount>."
    };

    private static readonly string[] Langs = { "ar", "en", "fr", "tr" };

    private static readonly (Intent Intent, string[] Keys)[] Rules =
    {
        (Intent.Categorize, new[] { "categor", "classify", "catégor", "sınıflandır" }),
        (Intent.Reconcile, new[] { "reconcil", "rapproch", "mutabakat" }),
        (Intent.DraftInvoice, new[] { "invoice for", "create invoice", "facture pour", "fatura oluştur" }),
        (Intent.DraftBill, new[] { "bill from", "create bill", "facture d'achat", "alış faturası" }),
        (Intent.Cash, new[] { "cash", "trésorerie", "nakit", "kasa" }),
        (Intent.Receivables, new[] { "receivable", "owed to", "créances", "alacak" }),
        (Intent.Payables, new[] { "payable", "we owe", "dettes", "borç" }),
        (Intent.Overdue, new[] { "overdue", "late", "en retard", "gecikmiş" }),
        (Intent.LowStock, new[] { "low stock", "shortage", "rupture", "düşük stok" }),
        (Intent.TopCustomers, new[] { "top customer", "best customer", "meilleurs clients", "en iyi müşteri" }),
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

    public static decimal? ParseAmount(string question)
    {
        var m = Regex.Match(question ?? string.Empty, @"\d+(?:[.,]\d+)?");
        return m.Success && decimal.TryParse(m.Value.Replace(',', '.'),
            NumberStyles.Number, CultureInfo.InvariantCulture, out var v) ? v : null;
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
        var monthStart = new DateTime(today.Year, today.Month, 1);
        Answer answer;
        switch (intent)
        {
            case Intent.Cash:
            {
                var rows = await RptQuery.CashPositionAsync(today, ct);
                var bal = rows.Count > 0 ? Dec(rows[0], "Balance") : 0m;
                var flow = await RptQuery.CashFlowSectionsAsync(monthStart, today, ct);
                var lines = new List<string> { $"Cash & bank balance: {Fmt(bal)}" };
                lines.AddRange(flow.Select(r => $"{Txt(r, "Section")}: {Fmt(Dec(r, "Amount"))}"));
                answer = new Answer(intent, lines, "Rpt.CashPosition/CashFlowSections", null,
                    flow.Select(r => (Txt(r, "Section"), Dec(r, "Amount"))).ToList());
                break;
            }
            case Intent.Receivables:
            case Intent.TopCustomers:
            {
                var rows = await RptQuery.CustomerBalancesAsync(ct);
                var owing = rows.Where(r => Dec(r, "Balance") > 0)
                    .OrderByDescending(r => Dec(r, "Balance")).ToList();
                var lines = new List<string>
                    { $"Total receivables: {Fmt(owing.Sum(r => Dec(r, "Balance")))} ({owing.Count} customers)" };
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
                    { $"Total payables: {Fmt(owed.Sum(r => Dec(r, "Balance")))} ({owed.Count} suppliers)" };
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
                var rows = sales
                    ? await RptQuery.SalesInvoiceListAsync(monthStart, today, ct)
                    : await RptQuery.PurchaseInvoiceListAsync(monthStart, today, ct);
                var byParty = rows.GroupBy(r => Txt(r, "PartyName"))
                    .Select(g => (Name: g.Key, Total: g.Sum(r => Dec(r, "Total"))))
                    .OrderByDescending(x => x.Total).ToList();
                var lines = new List<string>
                {
                    $"{(sales ? "Sales" : "Purchases")} this month: {Fmt(rows.Sum(r => Dec(r, "Total")))} ({rows.Count} documents)"
                };
                lines.AddRange(byParty.Take(10).Select(x => $"{x.Name}: {Fmt(x.Total)}"));
                answer = new Answer(intent, lines,
                    sales ? "Rpt.SalesInvoiceList" : "Rpt.PurchaseInvoiceList", null,
                    byParty.Take(8).Select(x => (x.Name, x.Total)).ToList());
                break;
            }
            case Intent.LowStock:
            {
                var rows = await RptQuery.ShortagesAsync(null, null, null, ct);
                var lines = new List<string> { $"Shortage lines: {rows.Count}" };
                lines.AddRange(rows.Take(15).Select(r =>
                    $"{Txt(r, "MaterialCode")} {Txt(r, "MaterialName")}: {Fmt(Dec(r, "AvailableQty"))} / min {Fmt(Dec(r, "MinQty"))} {Txt(r, "Unit")}"));
                answer = new Answer(intent, lines, "Rpt.Shortages", null,
                    rows.Take(8).Select(r => (Txt(r, "MaterialName"), Dec(r, "AvailableQty"))).ToList());
                break;
            }
            case Intent.Overdue:
            {
                var rows = await RptQuery.PartyAgingAsync(true, ct);
                var lines = new List<string> { $"Aging rows: {rows.Count}" };
                lines.AddRange(rows.Take(15).Select(r =>
                    string.Join("  ", r.Take(6).Select(p => $"{p.Key}={p.Value}"))));
                answer = new Answer(intent, lines, "Rpt.PartyAging", null,
                    Array.Empty<(string, decimal)>());
                break;
            }
            case Intent.Categorize:
            {
                var match = AccRepo.MatchAccount(question);
                var details = match.Account is not null
                    ? $"Suggested account: {match.Account.Code} - {match.Account.Name} ({match.Kind})"
                    : $"No unique account found ({match.Kind}). Open the chart to choose.";
                answer = new Answer(intent, new[] { details }, "AccRepo.MatchAccount",
                    new Proposal("categorize", "Categorize proposal", details, "chart_of_accounts"),
                    Array.Empty<(string, decimal)>());
                break;
            }
            case Intent.Reconcile:
            {
                var ar = await RptQuery.AccountsReceivableReconciliationAsync(today, ct);
                var inv = await RptQuery.InventoryReconciliationAsync(today, ct);
                var lines = new List<string>
                {
                    $"Receivables reconciliation rows: {ar.Count}",
                    $"Inventory reconciliation rows: {inv.Count}",
                    "Review exceptions in the reconciliation windows; nothing is posted automatically."
                };
                answer = new Answer(intent, lines, "Rpt.Reconciliation",
                    new Proposal("reconcile", "Reconciliation review",
                        string.Join("; ", lines), "journal_entries/party_ledger"),
                    Array.Empty<(string, decimal)>());
                break;
            }
            case Intent.DraftInvoice:
            case Intent.DraftBill:
            {
                var amount = ParseAmount(question);
                var kind = intent == Intent.DraftInvoice ? "sales invoice" : "purchase bill";
                var details = amount is null
                    ? $"Draft {kind}: amount not found in the request. Add an amount and party, then approve."
                    : $"Draft {kind}: amount {Fmt(amount.Value)}. Party and lines must be confirmed in the invoice window before posting.";
                answer = new Answer(intent, new[] { details }, "proposal-only",
                    new Proposal(intent == Intent.DraftInvoice ? "draft-invoice" : "draft-bill",
                        $"Draft {kind}", details, "sales_documents/purchase_documents"),
                    Array.Empty<(string, decimal)>());
                break;
            }
            case Intent.Dashboard:
            {
                var cash = await RptQuery.CashPositionAsync(today, ct);
                var cust = await RptQuery.CustomerBalancesAsync(ct);
                var supp = await RptQuery.SupplierBalancesAsync(ct);
                var sales = await RptQuery.SalesInvoiceListAsync(monthStart, today, ct);
                var purch = await RptQuery.PurchaseInvoiceListAsync(monthStart, today, ct);
                var shortRows = await RptQuery.ShortagesAsync(null, null, null, ct);
                var chart = new List<(string, decimal)>
                {
                    ("Cash", cash.Count > 0 ? Dec(cash[0], "Balance") : 0m),
                    ("Receivables", cust.Where(r => Dec(r, "Balance") > 0).Sum(r => Dec(r, "Balance"))),
                    ("Payables", supp.Where(r => Dec(r, "Balance") > 0).Sum(r => Dec(r, "Balance"))),
                    ("Sales (month)", sales.Sum(r => Dec(r, "Total"))),
                    ("Purchases (month)", purch.Sum(r => Dec(r, "Total"))),
                };
                var lines = chart.Select(c => $"{c.Item1}: {Fmt(c.Item2)}").ToList();
                lines.Add($"Shortage lines: {shortRows.Count}");
                lines.Add($"Net month documents: {Fmt(chart[3].Item2 - chart[4].Item2)}");
                answer = new Answer(intent, lines, "Rpt.Dashboard", null, chart);
                break;
            }
            default:
                answer = new Answer(intent, HelpLines, "help", null,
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
