using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Views;
using ShouTech.App.Views.Reports;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Sales report filter set (S2-R1): master codes collected by the
/// Customer/Rep/CostCenter/Currency filter kinds; null/empty means
/// "all". Customer matches sales_documents.party_code, Currency
/// matches currency_code; Rep and CostCenter match the document's
/// free-text sales_rep_name / cost_center either directly or through
/// the master row carrying that code (the invoice header stores the
/// rep NAME and the cost-center CODE, in the UI language at entry).
/// There is deliberately no Project field: sales_documents has no
/// project column, so a project filter cannot be honoured.
/// </summary>
public sealed record SalFlt(
    string? Customer = null,
    string? Rep = null,
    string? CostCenter = null,
    string? Currency = null,
    string? Warehouse = null,
    string? Item = null,
    string? ItemGroup = null)
{
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Customer) && string.IsNullOrWhiteSpace(Rep) &&
        string.IsNullOrWhiteSpace(CostCenter) && string.IsNullOrWhiteSpace(Currency) &&
        string.IsNullOrWhiteSpace(Warehouse) && string.IsNullOrWhiteSpace(Item) &&
        string.IsNullOrWhiteSpace(ItemGroup);
}

/// <summary>
/// Purchase report filter set (P1), the mirror of <see cref="SalFlt"/>:
/// master codes collected by the Supplier/CostCenter/Currency filter
/// kinds; null/empty means "all". Supplier matches the document's
/// party_code or the supplier master's code (chain documents carry the
/// Guid company key and may leave party_code empty, so the master join
/// is part of the match); CostCenter matches purchase_documents.
/// cost_center directly or through the master row carrying that code,
/// exactly like the sales side.
/// </summary>
public sealed record PurFlt(
    string? Supplier = null,
    string? CostCenter = null,
    string? Currency = null,
    string? Warehouse = null,
    string? Item = null,
    string? ItemGroup = null)
{
    public bool IsEmpty =>
        string.IsNullOrWhiteSpace(Supplier) &&
        string.IsNullOrWhiteSpace(CostCenter) &&
        string.IsNullOrWhiteSpace(Currency) &&
        string.IsNullOrWhiteSpace(Warehouse) &&
        string.IsNullOrWhiteSpace(Item) &&
        string.IsNullOrWhiteSpace(ItemGroup);
}


/// <summary>
/// Cost-center report filter set (Man 2026-12-25): the report must
/// express its purpose — profit/cost per center — so the first
/// options window carries rich sections like the warehouse
/// reports: scope (center incl. children, account, account type,
/// active only), period, content (revenue / expenses / other
/// accounts, unassigned lines, minimum amount) and display
/// (grouping, sorting, zero rows, top N). Empty = all.
/// </summary>
public sealed record CcRptFlt(
    string? Center = null,
    bool IncludeChildren = true,
    string? AccountCode = null,
    string? AccountType = null,
    bool OnlyActive = true,
    bool ShowRevenue = true,
    bool ShowExpenses = true,
    bool ShowOther = true,
    bool IncludeUnassigned = false,
    decimal MinAmount = 0,
    string GroupBy = "Center",
    string SortBy = "Code",
    bool ShowZero = false,
    int Top = 0);

/// <summary>Branch account movement filters (Man 2026-12-25):
/// branch card (code or name part), linked account, period,
/// unregistered branch names discovered on documents, active only.</summary>
public sealed record BranchFlt(
    string? Branch = null, string? Account = null,
    bool IncludeUnregistered = true, bool OnlyActive = true,
    bool ShowZero = true);

/// <summary>One company branch card and its linked GL accounts.</summary>
public sealed record BranchCard(
    string Id, string Code, string? NameAr, string? NameEn, bool IsMain,
    string? WarehouseCode, string? CostCenterCode, string? CurrentAccount,
    string? CashAccount, string? BankAccount, string? ReceivableAccount,
    string? PayableAccount, string? RevenueAccount, string? ExpenseAccount,
    string? City, string? Country, string? Phone, bool IsActive, string? Notes);

/// <summary>
/// General-ledger / account-statement filter set (Man 2026-12-25):
/// the ledger is the most important accounting report, so its top
/// section carries the rich fields the benchmarks carry (Al-Ameen
/// ledger, ERPNext General Ledger, Odoo journal items) — account
/// with children and level, counter account, customer/supplier
/// party account, cost center with children, currency, source
/// document kind/number, entry status, amount range, created-by,
/// source-family checkboxes, opening-balance options and grouping.
/// Empty text = all. Amounts are base-currency amounts; original
/// currency amounts ride along per line.
/// </summary>
public sealed record GlFlt(
    string? Account = null,
    bool IncludeChildren = true,
    string? AccountType = null,
    int? Level = null,
    string? CounterAccount = null,
    string? Customer = null,
    string? Supplier = null,
    string? CostCenter = null,
    bool CostCenterChildren = true,
    string? Currency = null,
    string? SourceKind = null,
    string? DocNo = null,
    string Status = "Posted",
    string Side = "",
    decimal? AmountFrom = null,
    decimal? AmountTo = null,
    string? CreatedBy = null,
    bool SrcSales = true,
    bool SrcPurchases = true,
    bool SrcVouchers = true,
    bool SrcCheques = true,
    bool SrcManual = true,
    bool ShowOpening = true,
    bool ZeroStart = false,
    bool CombineSameEntry = false,
    bool ShowZeroLines = false,
    bool FxOnly = false,
    string GroupBy = "Detail",
    int Limit = 5000);

/// <summary>
/// General-journal filter set (Man 2026-12-25): the journal is the
/// chronological register of EVERY voucher in the database and every
/// movement that affects the accounts — deferred and non-deferred
/// alike (cash sale, credit sale, purchase, returns, POS, receipt/
/// payment vouchers, cheques, manual journals, depreciation, FX,
/// opening, reversal). Unlike the ledger it is ordered by entry,
/// not by account, and carries no opening balance; unlike the
/// account statement it is not tied to one party/account. Default
/// status is All so no voucher hides, with the status column telling
/// draft from posted; every source family defaults on. Benchmarks:
/// Odoo journal items (journal/partner/state filters, debit/credit
/// totals with difference check), ERPNext journal entry list,
/// Al-Ameen voucher register. Empty text = all.
/// </summary>
public sealed record JrFlt(
    string? Account = null,
    bool IncludeChildren = true,
    string? AccountType = null,
    string? CounterAccount = null,
    string? Customer = null,
    string? Supplier = null,
    string? CostCenter = null,
    bool CostCenterChildren = true,
    string? Currency = null,
    string? DocNo = null,
    string? Search = null,
    string Status = "All",
    string Side = "",
    decimal? AmountFrom = null,
    decimal? AmountTo = null,
    string? CreatedBy = null,
    bool SrcSales = true,
    bool SrcPurchases = true,
    bool SrcVouchers = true,
    bool SrcCheques = true,
    bool SrcManual = true,
    bool ShowZeroLines = false,
    bool UnbalancedOnly = false,
    string GroupBy = "Detail",
    bool NewestFirst = false,
    int Limit = 5000);

/// <summary>
/// Account-balance filter set (Man 2026-12-25): blank account =
/// balances of EVERY account in the chart of accounts; a named
/// account = its balance alone; a parent account = its balance
/// (rolled up from its subtree) plus the balance of every
/// subordinate account under it. Period defaults from the start
/// of the period (1 January) to today in the window; opening is
/// every posted line before From under the same scope filters, so
/// Opening + Debit - Credit = Balance reconciles to the trial
/// balance. Benchmarks: Al-Ameen account balances (account/level/
/// currency, previous balance then movement), ERPNext trial
/// balance (period, party, cost center, show zero), Odoo chart of
/// accounts balances (type, debit/credit columns, hierarchy).
/// </summary>
public sealed record AccBalFlt(
    string? Account = null,
    bool IncludeChildren = true,
    bool RollUpParents = true,
    string? AccountType = null,
    int? Level = null,
    bool OnlyActive = false,
    bool PostableOnly = false,
    string? Customer = null,
    string? Supplier = null,
    string? CostCenter = null,
    bool CostCenterChildren = true,
    string? Currency = null,
    string Status = "Posted",
    string Side = "",
    decimal? MinAbsBalance = null,
    bool ShowZero = true,
    string SortBy = "Code");


/// <summary>
/// Final-statement filter set (Man 2026-12-25): the closing
/// reports are very important, so their start window carries
/// from/to dates (default start of period to today in the
/// window), account display level 1-4, branch, cost center,
/// currency, entry status, previous-period comparison, zero
/// rows and list/T shape. Journal lines carry no branch column;
/// a branch therefore resolves through its branch card's linked
/// cost center (the branch dimension the GL actually carries),
/// and a branch without that link yields no lines rather than
/// silently showing the whole company. Empty text = all.
/// </summary>
public sealed record FinalFlt(
    int Level = 4,
    string? Branch = null,
    string? CostCenter = null,
    bool CostCenterChildren = true,
    string? Currency = null,
    string Status = "Posted",
    bool ComparePrevious = true,
    bool ShowZero = false,
    string Shape = "List");

/// <summary>
/// Financial-statement aggregates (issue 39): the ONE formula-to-
/// account mapping shared by the final statements and Financial
/// Analysis. Classification is stable data only — account_type,
/// account_role and system_role (own or inherited through the real
/// parent chain). Code prefixes and account names are NEVER used:
/// on the shipped templates 21xx is equity, 3xx revenue and 4xx/5xx
/// expense, so the old prefix rule (1 assets, 2 liabilities,
/// 3 equity, 4 COGS, 5 revenue, 6 expenses) put revenue in equity
/// and rent in revenue. Amounts are each account's OWN movement /
/// closing from FinalAccountsAsync, so summing a family counts
/// every journal line once — a postable parent is included for its
/// own lines and never double-counted with its children. Signs are
/// natural: assets/expenses debit-positive, liabilities/equity/
/// revenue credit-positive. Equity includes unclosed cumulative
/// earnings to the report date (provisional profit), so
/// Assets = Liabilities + Equity exactly when the trial balance
/// balances (BalanceCheck). Current/non-current splits are null
/// when any nonzero balance carries no stable split marker —
/// ratios needing the split then show n/a instead of a guess
/// (ERPNext/Odoo show a ratio only from mapped accounts).
/// </summary>
public sealed record FinAgg(
    decimal Assets, decimal Liabilities, decimal Equity,
    decimal EquityBook, decimal EarningsCum, decimal BalanceCheck,
    decimal? CurrentAssets, decimal? CurrentLiabilities,
    decimal FixedAssets, decimal NonCurrentLiabilities,
    decimal Cash, decimal Receivables, decimal Payables,
    decimal Inventory, decimal Sales, decimal OtherIncome,
    decimal Revenue, decimal Cogs, decimal CostOfSales,
    decimal Purchases, decimal OperatingExpenses,
    decimal FinanceTax, decimal DirectLabor, decimal Industrial,
    decimal GrossProfit, decimal NetIncome,
    bool HasCash, bool HasReceivables, bool HasPayables,
    bool HasInventory, bool HasCogs,
    // Average (opening+closing)/2 balances for return/turnover
    // ratios (issue 39): a flow over a period divided by the
    // closing balance alone overstates/understates whenever the
    // balance moved during the period.
    decimal AvgAssets, decimal AvgEquity, decimal AvgReceivables,
    decimal AvgPayables, decimal AvgInventory);

public static class FinClass
{
    public static readonly string[] SalesRoles =
        { "SALES_REVENUE", "SALES_RETURNS", "SALES_DISCOUNTS" };
    public static readonly string[] OtherIncomeRoles =
        { "OTHER_INCOME", "GAIN_ON_DISPOSAL", "FX_GAINS" };
    public static readonly string[] CogsRoles =
        { "COGS", "MANUFACTURING_VARIANCE" };
    public static readonly string[] PurchaseRoles =
        { "PURCHASES", "PURCHASE_RETURNS", "PURCHASE_DISCOUNTS",
          "PURCHASE_PRICE_VARIANCE" };
    public static readonly string[] DirectLaborRoles = { "DIRECT_LABOR" };
    public static readonly string[] IndustrialRoles =
        { "INDUSTRIAL_EXPENSE", "APPLIED_OVERHEAD" };
    public static readonly string[] FinanceTaxRoles =
        { "FINANCE_COST", "INCOME_TAX", "ZAKAT_EXPENSE" };
    public static readonly string[] FixedRoles =
        { "FIXED_ASSETS", "ACCUMULATED_DEPRECIATION" };
    public static readonly string[] NonCurrentLiabilityRoles =
        { "LONG_TERM_LIABILITY", "LEASE_LIABILITY",
          "NON_CURRENT_LIABILITY" };
    public static readonly string[] InventoryRoles =
        { "INVENTORY", "FINISHED_GOODS", "WORK_IN_PROGRESS",
          "RAW_INVENTORY" };
    public static readonly string[] CashRoles = { "CASH", "BANK" };
    public static readonly string[] ReceivableRoles = { "RECEIVABLE" };
    public static readonly string[] PayableRoles = { "PAYABLE" };
    private static readonly string[] FinishedRoles =
        { "FINISHED_GOODS", "INVENTORY" };
    private static readonly string[] InventoryOnlyRoles = { "INVENTORY" };

    public static FinAgg Aggregate(
        IReadOnlyList<IReadOnlyDictionary<string, object?>> rows,
        bool previous = false)
    {
        static string Text(IReadOnlyDictionary<string, object?> r, string k)
            => Convert.ToString(r.GetValueOrDefault(k),
                   CultureInfo.InvariantCulture) ?? string.Empty;
        static decimal Dec(IReadOnlyDictionary<string, object?> r, string k)
            => r.GetValueOrDefault(k) is { } v
                ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : 0m;

        var byCode = rows.GroupBy(r => Text(r, "Code"), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        string Type(IReadOnlyDictionary<string, object?> r)
            => Text(r, "AccountType").ToUpperInvariant();
        string Role(IReadOnlyDictionary<string, object?> r)
            => Text(r, "AccountRole").ToUpperInvariant();
        bool HasRole(IReadOnlyDictionary<string, object?> r, string[] roles)
            => roles.Contains(Role(r));
        string SystemRole(IReadOnlyDictionary<string, object?> r)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var current = r;
            while (seen.Add(Text(current, "Code")))
            {
                var role = Text(current, "SystemRole").ToUpperInvariant();
                if (role.Length > 0)
                    return role;
                var parent = Text(current, "ParentCode");
                if (parent.Length == 0
                    || !byCode.TryGetValue(parent, out var next))
                    return string.Empty;
                current = next;
            }
            return string.Empty;
        }
        decimal Closing(IReadOnlyDictionary<string, object?> r)
            => Dec(r, previous ? "PrevClosing" : "Closing");
        decimal Opening(IReadOnlyDictionary<string, object?> r)
            => Dec(r, previous ? "PrevOpening" : "Opening");
        decimal Move(IReadOnlyDictionary<string, object?> r)
            => previous
                ? Dec(r, "PrevDebit") - Dec(r, "PrevCredit")
                : Dec(r, "Debit") - Dec(r, "Credit");
        decimal Debit(IReadOnlyDictionary<string, object?> r)
            => Dec(r, previous ? "PrevDebit" : "Debit");
        decimal SumClosing(Func<IReadOnlyDictionary<string, object?>, bool> f)
            => rows.Where(f).Sum(Closing);
        decimal SumMove(Func<IReadOnlyDictionary<string, object?>, bool> f)
            => rows.Where(f).Sum(Move);

        var assets = SumClosing(r => Type(r) == "ASSET");
        var liabilities = -SumClosing(r => Type(r) == "LIABILITY");
        var equityBook = -SumClosing(r => Type(r) == "EQUITY");
        var earnings = -rows
            .Where(r => Type(r) is "REVENUE" or "EXPENSE")
            .Sum(r => Dec(r, previous ? "PrevCumBalance" : "CumBalance"));
        var equity = equityBook + earnings;

        bool? Split(IReadOnlyDictionary<string, object?> r)
        {
            // true = current, false = non-current, null = unmapped.
            var sys = SystemRole(r);
            if (sys is "SYSTEM_CLASS_CURRENT_ASSET"
                    or "SYSTEM_CLASS_CURRENT_LIABILITY")
                return true;
            if (sys is "SYSTEM_CLASS_NON_CURRENT_ASSET"
                    or "SYSTEM_CLASS_NON_CURRENT_LIABILITY")
                return false;
            if (Type(r) == "ASSET" && HasRole(r, FixedRoles))
                return false;
            if (Type(r) == "LIABILITY"
                && HasRole(r, NonCurrentLiabilityRoles))
                return false;
            return null;
        }
        decimal? Current(string type, decimal total)
        {
            var family = rows.Where(r => Type(r) == type).ToList();
            if (family.Any(r => Closing(r) != 0m && Split(r) is null))
                return null;
            var nonCurrent = family.Where(r => Split(r) == false)
                .Sum(Closing);
            return type == "ASSET" ? total - nonCurrent
                : total + nonCurrent;
        }
        var fixedAssets = SumClosing(r => Type(r) == "ASSET"
            && Split(r) == false);
        var nonCurrentLiabilities = -SumClosing(r =>
            Type(r) == "LIABILITY" && Split(r) == false);

        var hasSalesRoles = rows.Any(r => HasRole(r, SalesRoles));
        var sales = -SumMove(r => Type(r) == "REVENUE"
            && (hasSalesRoles ? HasRole(r, SalesRoles)
                              : !HasRole(r, OtherIncomeRoles)));
        var revenue = -SumMove(r => Type(r) == "REVENUE");
        var otherIncome = revenue - sales;
        var cogs = SumMove(r => Type(r) == "EXPENSE"
            && HasRole(r, CogsRoles));
        var purchases = SumMove(r => HasRole(r, PurchaseRoles));
        var finished = rows.Where(r =>
            HasRole(r, FinishedRoles)).ToList();
        var inputs = purchases != 0m ? purchases
            : rows.Where(r => HasRole(r, InventoryOnlyRoles))
                  .Sum(Debit);
        var traditional = finished.Sum(Opening) + inputs
            - finished.Sum(Closing);
        var costOfSales = cogs != 0m ? cogs : traditional;
        var directLabor = SumMove(r => Type(r) == "EXPENSE"
            && HasRole(r, DirectLaborRoles));
        var industrial = SumMove(r => Type(r) == "EXPENSE"
            && HasRole(r, IndustrialRoles));
        var financeTax = SumMove(r => Type(r) == "EXPENSE"
            && HasRole(r, FinanceTaxRoles));
        // Direct labor / industrial accounts are operating cost
        // here by their RESIDUAL movement: when manufacturing
        // capitalizes them into WIP/COGS the transfer credit
        // already reduced the movement, so including the residue
        // never double-counts — while excluding it (the old rule)
        // silently dropped uncapitalized production cost from
        // net income, which then disagreed with the GL earnings
        // movement (revenue - expenses) in the balance sheet.
        var operating = SumMove(r => Type(r) == "EXPENSE"
            && !HasRole(r, CogsRoles) && !HasRole(r, PurchaseRoles)
            && !HasRole(r, FinanceTaxRoles));
        var gross = sales - costOfSales;
        var net = gross + otherIncome - operating - financeTax;

        decimal Avg(Func<IReadOnlyDictionary<string, object?>, bool> f, bool credit)
        {
            var opening = rows.Where(f).Sum(Opening);
            var closing = rows.Where(f).Sum(Closing);
            return (credit ? -1m : 1m) * (opening + closing) / 2m;
        }
        var avgEquity = Avg(r => Type(r) == "EQUITY", credit: true)
            - rows.Where(r => Type(r) is "REVENUE" or "EXPENSE")
                .Sum(r => (Opening(r) + Dec(r,
                    previous ? "PrevCumBalance" : "CumBalance")) / 2m);

        return new FinAgg(
            assets, liabilities, equity, equityBook, earnings,
            assets - liabilities - equity,
            Current("ASSET", assets), Current("LIABILITY", liabilities),
            fixedAssets, nonCurrentLiabilities,
            SumClosing(r => HasRole(r, CashRoles)),
            SumClosing(r => HasRole(r, ReceivableRoles)),
            -SumClosing(r => HasRole(r, PayableRoles)),
            SumClosing(r => HasRole(r, InventoryRoles)),
            sales, otherIncome, revenue, cogs, costOfSales, purchases,
            operating, financeTax, directLabor, industrial,
            gross, net,
            rows.Any(r => HasRole(r, CashRoles)),
            rows.Any(r => HasRole(r, ReceivableRoles)),
            rows.Any(r => HasRole(r, PayableRoles)),
            rows.Any(r => HasRole(r, InventoryRoles)),
            rows.Any(r => HasRole(r, CogsRoles)),
            Avg(r => Type(r) == "ASSET", credit: false), avgEquity,
            Avg(r => HasRole(r, ReceivableRoles), credit: false),
            Avg(r => HasRole(r, PayableRoles), credit: true),
            Avg(r => HasRole(r, InventoryRoles), credit: false));
    }
}

/// <summary>
/// Trial-balance filter set (Man 2026-12-25): the trial balance
/// is a very important report listing EVERY account with the
/// columns Debit, Credit, Debit balance, Credit balance, and it
/// needs NO start/options window — it opens directly with rich
/// integrated top filters. Researched against Al-Ameen ERP 10
/// trial balance (account with sub-accounts, customer, level,
/// cost center with children, currency, main/sub accounts,
/// balanced/empty accounts, posted/unposted, previous balance),
/// ERPNext trial balance (opening debit/credit, period
/// debit/credit, closing debit/credit, group accounts, zero
/// rows) and Odoo trial balance (initial balance, period
/// movement, ending balance, journals/accounts, posted/draft,
/// hide zero lines). ShouTech shape: Man's four columns visible,
/// opening split and audit fields as hidden columns, main
/// accounts rolled up from their children in the window, totals
/// over last-level accounts only so a parent is never added
/// together with its children. Empty text = all.
/// </summary>
public sealed record TbFlt(
    string? Account = null,
    bool IncludeChildren = true,
    string? AccountType = null,
    int? Level = null,
    string? Customer = null,
    string? Supplier = null,
    string? CostCenter = null,
    bool CostCenterChildren = true,
    string? Currency = null,
    bool ActiveOnly = false,
    string Status = "Posted",
    string? Search = null);

/// <summary>
/// Warehouse Inventory (جرد المستودعات) rich top-filter set (owner
/// 2026-12-18): item, warehouse, class (صنف) and items group as
/// DISTINCT entities, unit (quantities/prices converted by the
/// unit's equivalent), stock status, sales-period date range,
/// most-sold/stagnant ranking with Top N, quantity range and price
/// range on a chosen basis. Limit 0 = all rows; otherwise the page
/// size (the query fetches one extra row to report truncation).
/// </summary>
public sealed record WhInvFlt(
    string? Item = null,
    string? Warehouse = null,
    string? Class = null,
    string? ItemsGroup = null,
    string? Unit = null,
    string? State = null,
    string? Ranking = null,
    int Top = 0,
    decimal? QtyFrom = null,
    decimal? QtyTo = null,
    string? PriceBasis = null,
    decimal? PriceFrom = null,
    decimal? PriceTo = null,
    int Limit = 1000);

/// <summary>One page of Warehouse Inventory rows plus whether more
/// rows exist beyond the page (never silently truncated).</summary>
public sealed record WhInvPage(
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    bool Truncated);

/// <summary>
/// Shared, company-scoped query surface for standard report windows.
/// Failures SURFACE (Step 6, sweep RC-5): a failed report query is
/// reported through the central error mechanism (DB-1005) and thrown
/// as a cataloged AppError — never silently swallowed into an empty
/// result set that looks like "no data". Report windows handle the
/// error through RptBase, which reports it and shows the load-failed
/// status; a genuinely empty result still renders as 0 rows.
///
/// GL BASIS (Fix Phase Step 2, migration 059): every general-ledger report
/// below computes from POSTED journal_entry_lines (journal_entries.status
/// 1 = Posted or 2 = Reversed original — a reversal posts a compensating
/// entry, so counting both nets the pair to zero) joined to the ONE
/// canonical chart, chart_of_accounts, on the Guid account_id the lines
/// actually carry. Company scoping for the journal
/// family goes through the companies row (the shell carries the company
/// CODE; journal tables carry the company Guid). No GL report reads stored
/// account balances — the legacy accounts.balance/debit/credit columns
/// were never maintained (sweep C-2) and their table no longer exists.
///
/// BASE-CURRENCY BASIS (Fix Phase Step 7, migration 062, sweep J-5):
/// every GL total below sums the lines' BASE amounts
/// (COALESCE(base_debit, debit) / COALESCE(base_credit, credit) — the
/// fallback keeps rows written before the 062 backfill honest), and
/// every party-balance total sums party_ledger's base amounts, so a
/// foreign-currency entry reports at its converted value, never at
/// face value. Document-list reports (invoice lists, price history,
/// targets) still show DOCUMENT amounts in the document's own
/// currency — they are transaction-currency views by design.
/// </summary>
public static class RptQuery
{
    // CA1861: constant separator arrays allocated once, not per call.
    private static readonly char[] AccountSearchSeparators = { ' ', '\t', '-', '_' };
    private static readonly char[] SearchSeparators = { ' ', '\t' };
    // Shortage-report movement sources (Man 2026-12-26).
    private static readonly string[] ShortageSourceCodes =
        { "SAL", "POS", "PUR", "SRT", "PRT", "ENT", "EXT", "OPN" };

    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;
    private static object DateStart(DateTime value)
        => DatabaseRuntime.IsPostgreSql()
            ? DateTime.SpecifyKind(value.Date, DateTimeKind.Utc)
            : value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static object DateEndExclusive(DateTime value)
        => DateStart(value.Date.AddDays(1));

    /// <summary>Service-item rule (owner 2026-11-17) for stock
    /// reports: a service / non-stock item is never stock, so no
    /// stock balance, movement, batch, shortage or stagnant/negative
    /// report may list it — even if a legacy/imported balance or
    /// movement row exists for it. Mirrors the three views
    /// StkPost.TryGetStockableItem honors (is_stocked, is_service,
    /// item_type), with NULL flags treated as stocked/not-service so
    /// legacy rows are not silently dropped. Every stock query below
    /// appends this one fragment; sales reports deliberately do not
    /// (service items are sellable).</summary>
    private static string StockedOnly(string alias = "m")
        => DatabaseRuntime.IsPostgreSql()
            ? $"({alias}.is_service IS NULL OR {alias}.is_service = FALSE) AND ({alias}.is_stocked IS NULL OR {alias}.is_stocked = TRUE) AND LOWER(COALESCE({alias}.item_type, '')) NOT IN ('service', 'nonstock', 'non-stock', 'non_stock')"
            : $"COALESCE({alias}.is_service, 0) = 0 AND COALESCE({alias}.is_stocked, 1) = 1 AND LOWER(COALESCE({alias}.item_type, '')) NOT IN ('service', 'nonstock', 'non-stock', 'non_stock')";

    /// <summary>Deleted-item exclusion for stock reports that
    /// LEFT JOIN items (a deleted item's leftover balance or
    /// movement row must not resurface as live stock).</summary>
    private static string ItemNotDeleted(string alias = "m")
        => $"CAST({alias}.is_deleted AS TEXT) IN ('0', 'false')";

    // ---- Sales filters (S2-R1) -------------------------------------
    // One parameterized fragment over a sales_documents alias; every
    // sales aggregate below appends it so the filter set means the
    // same thing in every report. Empty value = no restriction.
    // Company scoping is DUAL-KEY, mirroring the purchase fix
    // (PurCompanyJoin): sales_documents carries BOTH spellings (manual
    // InvoiceWin path = company CODE, order-chain path = company
    // Guid), so a plain `d.company_id = $company` silently excluded
    // every chain document. Each sales site therefore scopes with
    //   EXISTS (SELECT 1 FROM companies co
    //           WHERE co.company_code = $company
    //             AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
    //                  OR d.company_id = co.company_code))
    // and joins to CODE-keyed masters (parties, items, warehouses,
    // movements, reps, cost centers) key on $company, never on the
    // document's own company_id spelling.
    private static string SalWhere(string alias) => $"""
          AND ($salCustomer = '' OR COALESCE({alias}.party_code, '') = $salCustomer)
          AND ($salCurrency = '' OR COALESCE({alias}.currency_code, '') = $salCurrency)
          AND ($salRep = '' OR COALESCE({alias}.sales_rep_name, '') = $salRep
               OR EXISTS (SELECT 1 FROM sales_reps sr
                          WHERE (sr.company_id = {alias}.company_id OR sr.company_id = $company) AND sr.code = $salRep
                            AND COALESCE({alias}.sales_rep_name, '') <> ''
                            AND {alias}.sales_rep_name IN (sr.name_en, sr.name_ar)))
          AND ($salCostCenter = '' OR COALESCE({alias}.cost_center, '') = $salCostCenter
               OR EXISTS (SELECT 1 FROM cost_centers cc
                          WHERE (cc.company_id = {alias}.company_id OR cc.company_id = $company) AND cc.code = $salCostCenter
                            AND COALESCE({alias}.cost_center, '') <> ''
                            AND {alias}.cost_center IN (cc.name_en, cc.name_ar)))
          AND ($salWarehouse = '' OR CAST(COALESCE({alias}.warehouse_id, 0) AS TEXT) = $salWarehouse)
          AND ($salItem = '' OR EXISTS (SELECT 1 FROM sales_document_lines fl
                          WHERE fl.doc_id = {alias}.doc_id
                            AND (LOWER(COALESCE(fl.item_code, '')) LIKE '%' || LOWER($salItem) || '%'
                                 OR LOWER(COALESCE(fl.description, '')) LIKE '%' || LOWER($salItem) || '%')))
          AND ($salGroup = '' OR EXISTS (SELECT 1 FROM sales_document_lines fl
                          INNER JOIN items fm ON (fm.company_id = {alias}.company_id OR fm.company_id = $company)
                                                 AND fm.item_id = fl.item_id
                          WHERE fl.doc_id = {alias}.doc_id AND COALESCE(fm.group_code, '') = $salGroup))
        """;
    // Item/group semantics (catalog filter matrix): on header
    // reports the two filters SELECT documents containing a matching
    // line (document totals stay whole); on line reports
    // (by-item/by-group/pricing) SalLineWhere additionally sums
    // only the matching lines. Warehouse is a header column, so it
    // reconciles exactly across every view.
    private static string SalLineWhere(string lineAlias, string matAlias) => $"""
          AND ($salItem = '' OR LOWER(COALESCE({lineAlias}.item_code, '')) LIKE '%' || LOWER($salItem) || '%'
               OR LOWER(COALESCE({lineAlias}.description, '')) LIKE '%' || LOWER($salItem) || '%')
          AND ($salGroup = '' OR COALESCE({matAlias}.group_code, '') = $salGroup)
        """;

    /// <summary>Contract rows carry party_code + currency_code but no
    /// rep/cost-center columns; only those two filters can apply.</summary>
    private static string SalContractWhere(string alias) => $"""
          AND ($salCustomer = '' OR COALESCE({alias}.party_code, '') = $salCustomer)
          AND ($salCurrency = '' OR COALESCE({alias}.currency_code, '') = $salCurrency)
        """;

    private static (string Name, object? Value)[] SalParams(SalFlt? flt) => new (string, object?)[]
    {
        ("$salCustomer", flt?.Customer?.Trim() ?? string.Empty),
        ("$salRep", flt?.Rep?.Trim() ?? string.Empty),
        ("$salCostCenter", flt?.CostCenter?.Trim() ?? string.Empty),
        ("$salCurrency", flt?.Currency?.Trim() ?? string.Empty),
        ("$salWarehouse", flt?.Warehouse?.Trim() ?? string.Empty),
        ("$salItem", flt?.Item?.Trim() ?? string.Empty),
        ("$salGroup", flt?.ItemGroup?.Trim() ?? string.Empty),
    };

    private static (string Name, object? Value)[] WithSal(
        SalFlt? flt, params (string Name, object? Value)[] args)
        => args.Concat(SalParams(flt)).ToArray();

    /// <summary>Base-currency factor of a sales document: aggregate
    /// sales totals are grand_total * exchange_rate (S2-R1), never a
    /// face-value sum across currencies.</summary>
    private static string SalRate(string alias)
        => $"COALESCE(NULLIF({alias}.exchange_rate, 0), 1)";

    // ---- Purchase filters (P1) -------------------------------------
    // purchase_documents carries BOTH company-key spellings (manual
    // InvoiceWin path = company CODE, order-chain path = company Guid),
    // so every purchase aggregate joins companies once and scopes on
    // either spelling — the PurchaseInvoiceListAsync pattern. The
    // supplier master (parties) is keyed by company CODE.
    private static string PurCompanyJoin(string alias) => $"""
        INNER JOIN companies co
          ON co.company_code = $company
         AND (CAST(co.company_id AS TEXT) = CAST({alias}.company_id AS TEXT)
              OR {alias}.company_id = co.company_code)
        """;

    private static string PurSupplierJoin(string alias) => $"""
        LEFT JOIN parties s
          ON s.ledger_id = {alias}.party_id AND s.company_id = $company AND s.kind = 'S'
        """;

    /// <summary>One parameterized fragment over a purchase_documents
    /// alias "d" with the supplier master joined as "s"; every purchase
    /// aggregate appends it so the filter set means the same thing in
    /// every report. Empty value = no restriction.</summary>
    private static string PurWhere(string alias) => $"""
          AND ($purSupplier = '' OR COALESCE({alias}.party_code, '') = $purSupplier
               OR COALESCE(s.code, '') = $purSupplier)
          AND ($purCurrency = '' OR COALESCE({alias}.currency_code, '') = $purCurrency)
          AND ($purCostCenter = '' OR COALESCE({alias}.cost_center, '') = $purCostCenter
               OR EXISTS (SELECT 1 FROM cost_centers cc
                          WHERE cc.company_id = $company AND cc.code = $purCostCenter
                            AND COALESCE({alias}.cost_center, '') <> ''
                            AND {alias}.cost_center IN (cc.name_en, cc.name_ar)))
          AND ($purWarehouse = '' OR CAST(COALESCE({alias}.warehouse_id, 0) AS TEXT) = $purWarehouse)
          AND ($purItem = '' OR EXISTS (SELECT 1 FROM purchase_document_lines fl
                          WHERE fl.doc_id = {alias}.doc_id
                            AND (LOWER(COALESCE(fl.item_code, '')) LIKE '%' || LOWER($purItem) || '%'
                                 OR LOWER(COALESCE(fl.description, '')) LIKE '%' || LOWER($purItem) || '%')))
          AND ($purGroup = '' OR EXISTS (SELECT 1 FROM purchase_document_lines fl
                          INNER JOIN items fm ON fm.company_id = $company
                                                 AND fm.item_id = fl.item_id
                          WHERE fl.doc_id = {alias}.doc_id AND COALESCE(fm.group_code, '') = $purGroup))
        """;
    private static string PurLineWhere(string lineAlias, string matAlias) => $"""
          AND ($purItem = '' OR LOWER(COALESCE({lineAlias}.item_code, '')) LIKE '%' || LOWER($purItem) || '%'
               OR LOWER(COALESCE({lineAlias}.description, '')) LIKE '%' || LOWER($purItem) || '%')
          AND ($purGroup = '' OR COALESCE({matAlias}.group_code, '') = $purGroup)
        """;

    private static (string Name, object? Value)[] PurParams(PurFlt? flt) => new (string, object?)[]
    {
        ("$purSupplier", flt?.Supplier?.Trim() ?? string.Empty),
        ("$purCostCenter", flt?.CostCenter?.Trim() ?? string.Empty),
        ("$purCurrency", flt?.Currency?.Trim() ?? string.Empty),
        ("$purWarehouse", flt?.Warehouse?.Trim() ?? string.Empty),
        ("$purItem", flt?.Item?.Trim() ?? string.Empty),
        ("$purGroup", flt?.ItemGroup?.Trim() ?? string.Empty),
    };

    private static (string Name, object? Value)[] WithPur(
        PurFlt? flt, params (string Name, object? Value)[] args)
        => args.Concat(PurParams(flt)).ToArray();

    /// <summary>Base-currency factor of a purchase document: aggregate
    /// purchase totals are grand_total * exchange_rate, never a
    /// face-value sum across currencies (the sales basis).</summary>
    private static string PurRate(string alias)
        => $"COALESCE(NULLIF({alias}.exchange_rate, 0), 1)";

    /// <summary>Account filter semantics (tie-out rule): text that
    /// is exactly an account code means THAT account — code 13 must
    /// never pull in 131/213 by substring, or a drilled ledger
    /// cannot tie to the trial-balance row clicked. Only when no
    /// account bears the text as its code does it act as a
    /// code/name search. {alias} is the chart alias, {param} the
    /// bound parameter name.</summary>
    private static string AccountMatch(string alias, string param) => $"""
        ({param} = '' OR {alias}.account_code = {param}
         OR (NOT EXISTS (SELECT 1 FROM chart_of_accounts ea
                         INNER JOIN companies eco ON eco.company_id = ea.company_id
                         WHERE eco.company_code = $company
                           AND ea.account_code = {param}
                           AND CAST(ea.is_deleted AS TEXT) IN ('0', 'false'))
             AND (LOWER({alias}.account_code) LIKE '%' || LOWER({param}) || '%'
                  OR LOWER(COALESCE({alias}.name_ar, '')) LIKE '%' || LOWER({param}) || '%'
                  OR LOWER(COALESCE({alias}.account_name, '')) LIKE '%' || LOWER({param}) || '%')))
        """;

    /// <summary>Seed predicate for the account-tree CTEs, same
    /// exact-code-first semantics as <see cref="AccountMatch"/>.</summary>
    private static string AccountSeed(string alias, string param) => $"""
        {param} <> ''
        AND ({alias}.account_code = {param}
             OR (NOT EXISTS (SELECT 1 FROM chart_of_accounts ea
                             INNER JOIN companies eco ON eco.company_id = ea.company_id
                             WHERE eco.company_code = $company
                               AND ea.account_code = {param}
                               AND CAST(ea.is_deleted AS TEXT) IN ('0', 'false'))
                 AND (LOWER({alias}.account_code) LIKE '%' || LOWER({param}) || '%'
                      OR LOWER(COALESCE({alias}.name_ar, '')) LIKE '%' || LOWER({param}) || '%'
                      OR LOWER(COALESCE({alias}.account_name, '')) LIKE '%' || LOWER({param}) || '%')))
        """;

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> TrialBalanceAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        // Computed from POSTED journal lines — the pre-059 version
        // selected the never-maintained cached accounts columns and
        // ignored its own date parameters entirely (sweep R-1).
        // Posted-lines basis: status 1 (Posted) AND 2 (Reversed
        // original) — a reversal posts a compensating entry and marks
        // the original Reversed, so counting both nets the pair to
        // zero; status 1 alone would show the negative of the
        // original. Opening carries every posted line before $from,
        // so Closing reconciles to the cumulative balance sheet.
        DocSchema.Ensure();
        var sql = """
            SELECT a.account_code AS Code,
                   COALESCE(a.name_ar, a.account_name) AS Name,
                   a.account_name AS NameEn,
                   COALESCE(SUM(m.opening), 0) AS Opening,
                   COALESCE(SUM(m.debit), 0) AS Debit,
                   COALESCE(SUM(m.credit), 0) AS Credit,
                   COALESCE(SUM(m.opening), 0) + COALESCE(SUM(m.debit), 0) - COALESCE(SUM(m.credit), 0) AS Closing,
                   COALESCE(SUM(m.opening), 0) + COALESCE(SUM(m.debit), 0) - COALESCE(SUM(m.credit), 0) AS Balance
            FROM chart_of_accounts a
            INNER JOIN companies co ON co.company_id = a.company_id
            LEFT JOIN chart_of_accounts pa ON pa.account_id = a.parent_account_id
            LEFT JOIN (
                SELECT l.account_id AS aid,
                       CASE WHEN j.entry_date < $from
                            THEN COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit)
                            ELSE 0 END AS opening,
                       CASE WHEN j.entry_date >= $from
                            THEN COALESCE(l.base_debit, l.debit) ELSE 0 END AS debit,
                       CASE WHEN j.entry_date >= $from
                            THEN COALESCE(l.base_credit, l.credit) ELSE 0 END AS credit
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                INNER JOIN chart_of_accounts ja ON ja.account_id = l.account_id AND ja.company_id = j.company_id
                INNER JOIN companies jc ON jc.company_id = j.company_id
                WHERE jc.company_code = $company AND j.status IN (1, 2) AND j.entry_date < $to
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
            ) m ON m.aid = a.account_id
            WHERE co.company_code = $company AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            GROUP BY a.account_id, a.account_code, a.name_ar, a.account_name
            ORDER BY a.account_code;
            """;
        if (DatabaseRuntime.IsPostgreSql())
            sql = sql.Replace("CAST(a.is_deleted AS TEXT) IN ('0', 'false')", "a.is_deleted = FALSE", StringComparison.Ordinal);
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)));
    }

    /// <summary>
    /// Trial balance, rich form (Man 2026-12-25): EVERY account of
    /// the chart (empty accounts included — the window's display
    /// checks hide them only when asked), each with its own
    /// opening debit/credit (before the period), period debit and
    /// credit, closing signed balance, parent code, level,
    /// postable/active flags and whether it has children, so the
    /// window rolls main accounts up from their children and
    /// totals last-level accounts only. Same posted-lines basis
    /// as the plain overload (status 1 + reversed original 2 by
    /// default; Draft/Reversed/All selectable like the ledger),
    /// base-currency amounts, company-scoped, parameterized.
    /// Movement-scope filters (cost center with children, entry
    /// currency, entry status) apply to opening and period alike,
    /// so the closing balance reconciles to the ledger under the
    /// same filters. Account/type/level/party/active/search are
    /// DISPLAY selection: the query returns the whole chart with
    /// CustomerMatch/SupplierMatch flags and the window selects
    /// after rolling children into parents — filtering accounts in
    /// SQL first stripped the children a selected main account
    /// must carry, so its balance and the totals understated.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> TrialBalanceAsync(
        DateTime from, DateTime to, TbFlt flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var statusPredicate = flt.Status switch
        {
            "Draft" => "j.status = 0",
            "Reversed" => "j.status = 2",
            "All" => "j.status IN (0, 1, 2)",
            _ => "j.status IN (1, 2)"
        };
        var sql = $$"""
            WITH RECURSIVE depth(account_id, lvl) AS (
                SELECT a.account_id, 1 FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company AND a.parent_account_id IS NULL
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.account_id, d.lvl + 1 FROM chart_of_accounts c
                INNER JOIN depth d ON d.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            center_tree(code) AS (
                SELECT code FROM cost_centers
                WHERE company_id = $company AND code = $center
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.code FROM cost_centers c
                INNER JOIN cost_centers p ON p.id = c.parent_id
                INNER JOIN center_tree s ON s.code = p.code
                WHERE c.company_id = $company
                  AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            movement(account_id, opening_debit, opening_credit, debit, credit, line_count, last_movement) AS (
                SELECT l.account_id,
                       SUM(CASE WHEN j.entry_date < $from
                                THEN COALESCE(l.base_debit, l.debit) ELSE 0 END),
                       SUM(CASE WHEN j.entry_date < $from
                                THEN COALESCE(l.base_credit, l.credit) ELSE 0 END),
                       SUM(CASE WHEN j.entry_date >= $from
                                THEN COALESCE(l.base_debit, l.debit) ELSE 0 END),
                       SUM(CASE WHEN j.entry_date >= $from
                                THEN COALESCE(l.base_credit, l.credit) ELSE 0 END),
                       SUM(CASE WHEN j.entry_date >= $from THEN 1 ELSE 0 END),
                       MAX(CASE WHEN j.entry_date >= $from THEN j.entry_date END)
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                INNER JOIN companies jc ON jc.company_id = j.company_id
                WHERE jc.company_code = $company
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
                  AND {{statusPredicate}}
                  AND j.entry_date < $to
                  AND ($currency = '' OR COALESCE(j.currency_code, '') = $currency)
                  AND ($center = '' OR COALESCE(l.cost_center, '') = $center
                       OR ($ccChildren = 1 AND COALESCE(l.cost_center, '') IN (SELECT code FROM center_tree)))
                GROUP BY l.account_id
            )
            SELECT a.account_code AS Code,
                   COALESCE(a.name_ar, a.account_name) AS Name,
                   a.account_name AS NameEn,
                   COALESCE(a.account_type, '') AS AccountType,
                   COALESCE(p.account_code, '') AS ParentCode,
                   COALESCE(d.lvl, 1) AS AccountLevel,
                   CASE WHEN EXISTS (SELECT 1 FROM chart_of_accounts ch
                                     WHERE ch.parent_account_id = a.account_id
                                       AND CAST(ch.is_deleted AS TEXT) IN ('0', 'false'))
                        THEN 1 ELSE 0 END AS HasChildren,
                   CASE WHEN CAST(a.is_postable AS TEXT) IN ('1', 'true') THEN 1 ELSE 0 END AS IsPostable,
                   CASE WHEN CAST(a.is_active AS TEXT) IN ('1', 'true') THEN 1 ELSE 0 END AS IsActive,
                   COALESCE(m.opening_debit, 0) AS OpeningDebit,
                   COALESCE(m.opening_credit, 0) AS OpeningCredit,
                   COALESCE(m.opening_debit, 0) - COALESCE(m.opening_credit, 0) AS Opening,
                   COALESCE(m.debit, 0) AS Debit,
                   COALESCE(m.credit, 0) AS Credit,
                   COALESCE(m.opening_debit, 0) - COALESCE(m.opening_credit, 0)
                       + COALESCE(m.debit, 0) - COALESCE(m.credit, 0) AS Balance,
                   COALESCE(m.line_count, 0) AS LineCount,
                   m.last_movement AS LastMovement,
                   CASE WHEN EXISTS (SELECT 1 FROM parties pc
                        WHERE pc.company_id = $company AND pc.kind = 'C'
                          AND pc.code = $customer
                          AND pc.gl_account_code = a.account_code)
                        THEN 1 ELSE 0 END AS CustomerMatch,
                   CASE WHEN EXISTS (SELECT 1 FROM parties ps
                        WHERE ps.company_id = $company AND ps.kind = 'S'
                          AND ps.code = $supplier
                          AND ps.gl_account_code = a.account_code)
                        THEN 1 ELSE 0 END AS SupplierMatch
            FROM chart_of_accounts a
            INNER JOIN companies co ON co.company_id = a.company_id
            LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
            LEFT JOIN depth d ON d.account_id = a.account_id
            LEFT JOIN movement m ON m.account_id = a.account_id
            WHERE co.company_code = $company
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY a.account_code;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$customer", flt.Customer?.Trim() ?? string.Empty),
            ("$supplier", flt.Supplier?.Trim() ?? string.Empty),
            ("$center", flt.CostCenter?.Trim() ?? string.Empty),
            ("$ccChildren", flt.CostCenterChildren ? 1 : 0),
            ("$currency", flt.Currency?.Trim() ?? string.Empty),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)));
    }

    /// <summary>
    /// Account balances (Man 2026-12-25): blank account shows the
    /// balance of every account in the chart of accounts; a named
    /// account shows its balance; a parent account shows its own
    /// rolled-up balance plus every subordinate account under it
    /// (real parent chain, never code prefix). Opening = posted
    /// lines before $from, Debit/Credit = movement inside the
    /// period, Balance = Opening + Debit - Credit, all under the
    /// same scope filters (cost center with children, currency,
    /// entry status) so the report reconciles to the trial
    /// balance and the ledger. Account text is multi-part search
    /// in any order with Arabic-Indic digits converted. Parent
    /// rows roll up their whole subtree (RollUpParents) while each
    /// child row keeps its own balance; IsRoot marks the rows the
    /// totals may sum without double counting. Display filters
    /// (type/level/active/postable/party/side/minimum/zero) never
    /// change a rolled-up parent balance.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> AccountBalancesAsync(
        DateTime from, DateTime to, AccBalFlt flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var statusPredicate = flt.Status switch
        {
            "Draft" => "j.status = 0",
            "Reversed" => "j.status = 2",
            "All" => "j.status IN (0, 1, 2)",
            _ => "j.status IN (1, 2)"
        };
        var sql = $$"""
            WITH RECURSIVE depth(account_id, lvl) AS (
                SELECT a.account_id, 1 FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company AND a.parent_account_id IS NULL
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.account_id, d.lvl + 1 FROM chart_of_accounts c
                INNER JOIN depth d ON d.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            center_tree(code) AS (
                SELECT code FROM cost_centers
                WHERE company_id = $company AND code = $center
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.code FROM cost_centers c
                INNER JOIN cost_centers p ON p.id = c.parent_id
                INNER JOIN center_tree s ON s.code = p.code
                WHERE c.company_id = $company
                  AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            )
            SELECT a.account_code AS Code,
                   COALESCE(a.name_ar, a.account_name, '') AS Name,
                   COALESCE(a.account_name, '') AS NameEn,
                   COALESCE(a.account_type, '') AS AccountType,
                   COALESCE(p.account_code, '') AS ParentCode,
                   COALESCE(d.lvl, 1) AS AccountLevel,
                   CAST(a.is_postable AS TEXT) AS IsPostable,
                   CAST(a.is_active AS TEXT) AS IsActive,
                   CASE WHEN EXISTS (SELECT 1 FROM parties pc
                        WHERE pc.company_id = $company AND pc.kind = 'C'
                          AND pc.code = $customer
                          AND pc.gl_account_code = a.account_code)
                        THEN 1 ELSE 0 END AS CustomerMatch,
                   CASE WHEN EXISTS (SELECT 1 FROM parties ps
                        WHERE ps.company_id = $company AND ps.kind = 'S'
                          AND ps.code = $supplier
                          AND ps.gl_account_code = a.account_code)
                        THEN 1 ELSE 0 END AS SupplierMatch,
                   COALESCE(SUM(m.opening), 0) AS Opening,
                   COALESCE(SUM(m.debit), 0) AS Debit,
                   COALESCE(SUM(m.credit), 0) AS Credit,
                   MAX(m.last_date) AS LastMovement,
                   COALESCE(SUM(m.entries), 0) AS EntryCount
            FROM chart_of_accounts a
            INNER JOIN companies co ON co.company_id = a.company_id
            LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
            LEFT JOIN depth d ON d.account_id = a.account_id
            LEFT JOIN (
                SELECT l.account_id AS aid,
                       CASE WHEN j.entry_date < $from
                            THEN COALESCE(l.base_debit, l.debit)
                               - COALESCE(l.base_credit, l.credit)
                            ELSE 0 END AS opening,
                       CASE WHEN j.entry_date >= $from
                            THEN COALESCE(l.base_debit, l.debit) ELSE 0 END AS debit,
                       CASE WHEN j.entry_date >= $from
                            THEN COALESCE(l.base_credit, l.credit) ELSE 0 END AS credit,
                       CASE WHEN j.entry_date >= $from
                            THEN j.entry_date ELSE NULL END AS last_date,
                       CASE WHEN j.entry_date >= $from THEN 1 ELSE 0 END AS entries
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                INNER JOIN chart_of_accounts ja ON ja.account_id = l.account_id
                     AND ja.company_id = j.company_id
                INNER JOIN companies jc ON jc.company_id = j.company_id
                WHERE jc.company_code = $company
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
                  AND {{statusPredicate}}
                  AND j.entry_date < $to
                  AND ($currency = '' OR COALESCE(j.currency_code, '') = $currency)
                  AND ($center = '' OR COALESCE(l.cost_center, '') = $center
                       OR ($ccChildren = 1
                           AND COALESCE(l.cost_center, '') IN (SELECT code FROM center_tree)))
            ) m ON m.aid = a.account_id
            WHERE co.company_code = $company
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            GROUP BY a.account_id, a.account_code, a.name_ar, a.account_name,
                     a.account_type, p.account_code, d.lvl,
                     a.is_postable, a.is_active
            ORDER BY a.account_code;
            """;
        var raw = await QueryAsync(sql, ct,
            ("$company", Company),
            ("$customer", flt.Customer?.Trim() ?? string.Empty),
            ("$supplier", flt.Supplier?.Trim() ?? string.Empty),
            ("$center", flt.CostCenter?.Trim() ?? string.Empty),
            ("$ccChildren", flt.CostCenterChildren ? 1 : 0),
            ("$currency", flt.Currency?.Trim() ?? string.Empty),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)));

        static string Text(IReadOnlyDictionary<string, object?> r, string key)
            => Convert.ToString(r.GetValueOrDefault(key),
                   System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
        static decimal Dec(IReadOnlyDictionary<string, object?> r, string key)
            => r.GetValueOrDefault(key) is { } v
                ? Convert.ToDecimal(v, System.Globalization.CultureInfo.InvariantCulture)
                : 0m;
        static bool Flag(IReadOnlyDictionary<string, object?> r, string key)
            => Text(r, key) is "1" or "true" or "True";
        static string Norm(string value)
        {
            var chars = value.Select(c => c switch
            {
                >= '٠' and <= '٩' => (char)('0' + (c - '٠')),
                >= '۰' and <= '۹' => (char)('0' + (c - '۰')),
                _ => c
            }).ToArray();
            return new string(chars).ToLowerInvariant();
        }

        var byCode = raw.ToDictionary(r => Text(r, "Code"), StringComparer.Ordinal);
        var children = raw
            .Where(r => Text(r, "ParentCode").Length > 0)
            .GroupBy(r => Text(r, "ParentCode"), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        List<IReadOnlyDictionary<string, object?>> Subtree(string code)
        {
            var result = new List<IReadOnlyDictionary<string, object?>>();
            var stack = new Stack<string>();
            stack.Push(code);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (stack.Count > 0)
            {
                var current = stack.Pop();
                if (!seen.Add(current) || !byCode.TryGetValue(current, out var row))
                    continue;
                result.Add(row);
                if (children.TryGetValue(current, out var kids))
                    foreach (var kid in kids)
                        stack.Push(Text(kid, "Code"));
            }
            return result;
        }

        // Selection: blank = whole chart; otherwise every account
        // matching all search parts, plus its subtree when children
        // are included (a parent therefore shows itself and every
        // subordinate account, as Man specified).
        var tokens = Norm(flt.Account?.Trim() ?? string.Empty)
            .Split(AccountSearchSeparators,
                   StringSplitOptions.RemoveEmptyEntries);
        var selected = new HashSet<string>(StringComparer.Ordinal);
        // An exact account code means THAT account (plus children
        // when asked), never every code/name containing it as text
        // (code 13 must not pull in 131's siblings or 213).
        var exactCode = raw.Select(r => Text(r, "Code")).FirstOrDefault(
            code => string.Equals(code, flt.Account?.Trim(),
                StringComparison.OrdinalIgnoreCase));
        if (exactCode is not null)
        {
            selected.Add(exactCode);
            if (flt.IncludeChildren)
                foreach (var sub in Subtree(exactCode))
                    selected.Add(Text(sub, "Code"));
        }
        else if (tokens.Length == 0)
        {
            foreach (var row in raw)
                selected.Add(Text(row, "Code"));
        }
        else
        {
            foreach (var row in raw)
            {
                var haystack = Norm(Text(row, "Code") + " " + Text(row, "Name")
                                    + " " + Text(row, "NameEn"));
                if (!tokens.All(t => haystack.Contains(t, StringComparison.Ordinal)))
                    continue;
                selected.Add(Text(row, "Code"));
                if (flt.IncludeChildren)
                    foreach (var sub in Subtree(Text(row, "Code")))
                        selected.Add(Text(sub, "Code"));
            }
        }

        var rows = new List<Dictionary<string, object?>>();
        foreach (var row in raw)
        {
            var code = Text(row, "Code");
            if (!selected.Contains(code))
                continue;
            if (!string.IsNullOrWhiteSpace(flt.AccountType)
                && !string.Equals(Text(row, "AccountType"),
                       flt.AccountType.Trim(), StringComparison.OrdinalIgnoreCase))
                continue;
            if (flt.Level is { } level
                && (int)Dec(row, "AccountLevel") != level)
                continue;
            if (flt.OnlyActive && !Flag(row, "IsActive"))
                continue;
            if (flt.PostableOnly && !Flag(row, "IsPostable"))
                continue;
            if (!string.IsNullOrWhiteSpace(flt.Customer)
                && Dec(row, "CustomerMatch") == 0m)
                continue;
            if (!string.IsNullOrWhiteSpace(flt.Supplier)
                && Dec(row, "SupplierMatch") == 0m)
                continue;

            var members = flt.RollUpParents ? Subtree(code) : new() { row };
            var opening = members.Sum(m => Dec(m, "Opening"));
            var debit = members.Sum(m => Dec(m, "Debit"));
            var credit = members.Sum(m => Dec(m, "Credit"));
            var balance = opening + debit - credit;
            if (!flt.ShowZero && opening == 0m && debit == 0m && credit == 0m)
                continue;
            if (flt.Side == "Debit" && balance <= 0m)
                continue;
            if (flt.Side == "Credit" && balance >= 0m)
                continue;
            if (flt.Side == "Zero" && balance != 0m)
                continue;
            if (flt.MinAbsBalance is { } min && Math.Abs(balance) < min)
                continue;

            var parent = Text(row, "ParentCode");
            rows.Add(new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Code"] = code,
                ["Name"] = Text(row, "Name"),
                ["NameEn"] = Text(row, "NameEn"),
                ["AccountType"] = Text(row, "AccountType"),
                ["ParentCode"] = parent,
                ["AccountLevel"] = (int)Dec(row, "AccountLevel"),
                ["IsPostable"] = Flag(row, "IsPostable") ? 1 : 0,
                ["IsActive"] = Flag(row, "IsActive") ? 1 : 0,
                ["Opening"] = opening,
                ["Debit"] = debit,
                ["Credit"] = credit,
                ["Movement"] = debit - credit,
                ["Balance"] = balance,
                ["DebitBalance"] = balance > 0m ? balance : 0m,
                ["CreditBalance"] = balance < 0m ? -balance : 0m,
                ["OwnBalance"] = Dec(row, "Opening") + Dec(row, "Debit")
                                 - Dec(row, "Credit"),
                ["LastMovement"] = members
                    .Select(m => Text(m, "LastMovement"))
                    .Where(v => v.Length > 0)
                    .OrderByDescending(v => v, StringComparer.Ordinal)
                    .FirstOrDefault() ?? string.Empty,
                ["EntryCount"] = members.Sum(m => (long)Dec(m, "EntryCount")),
                // IsRoot/Tot* are assigned after the loop, once
                // the DISPLAYED set is known (display filters may
                // hide a parent or an intermediate account).
                ["IsRoot"] = 0,
                ["TotDebitBalance"] = 0m,
                ["TotCreditBalance"] = 0m,
            });
        }

        // Totals may sum roots only: a displayed parent already
        // carries its children. A root is a displayed row with no
        // DISPLAYED ancestor (walking the whole parent chain, so
        // a hidden intermediate cannot make both grandparent and
        // grandchild roots and double-count). The debit/credit
        // balance split totals come from each account's OWN
        // balance assigned to its nearest displayed ancestor, so
        // they tie to the trial-balance leaf split instead of
        // netting inside a rolled-up parent.
        var displayed = rows.Select(r => (string)r["Code"]!)
            .ToHashSet(StringComparer.Ordinal);
        string? NearestDisplayed(string code)
        {
            var current = code;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (seen.Add(current))
            {
                if (displayed.Contains(current))
                    return current;
                if (!byCode.TryGetValue(current, out var row))
                    return null;
                var parentCode = Text(row, "ParentCode");
                if (parentCode.Length == 0)
                    return null;
                current = parentCode;
            }
            return null;
        }
        foreach (var row in rows)
        {
            var code = (string)row["Code"]!;
            var parentCode = (string)row["ParentCode"]!;
            var hasDisplayedAncestor = parentCode.Length > 0
                && NearestDisplayed(parentCode) is not null;
            row["IsRoot"] = !flt.RollUpParents || !hasDisplayedAncestor
                ? 1 : 0;
        }
        if (flt.RollUpParents)
        {
            foreach (var rawRow in raw)
            {
                var owner = NearestDisplayed(Text(rawRow, "Code"));
                if (owner is null)
                    continue;
                var target = rows.First(r => (string)r["Code"]! == owner);
                var own = Dec(rawRow, "Opening") + Dec(rawRow, "Debit")
                          - Dec(rawRow, "Credit");
                if (own > 0m)
                    target["TotDebitBalance"] =
                        (decimal)target["TotDebitBalance"]! + own;
                else if (own < 0m)
                    target["TotCreditBalance"] =
                        (decimal)target["TotCreditBalance"]! - own;
            }
        }
        else
        {
            foreach (var row in rows)
            {
                row["TotDebitBalance"] = row["DebitBalance"];
                row["TotCreditBalance"] = row["CreditBalance"];
            }
        }

        IEnumerable<Dictionary<string, object?>> ordered = flt.SortBy switch
        {
            "Balance" => rows.OrderByDescending(
                r => Math.Abs((decimal)r["Balance"]!)),
            "Name" => rows.OrderBy(r => Text(r, "Name"),
                StringComparer.CurrentCultureIgnoreCase),
            _ => rows.OrderBy(r => Text(r, "Code"), StringComparer.Ordinal)
        };
        return ordered
            .Select(r => (IReadOnlyDictionary<string, object?>)r)
            .ToList();
    }


    /// <summary>
    /// Final statements data (Man 2026-12-25): every chart account
    /// with its type, parent, tree level and semantic account_role,
    /// opening balance before From, period debit/credit, closing
    /// balance at To, and the same figures for the immediately
    /// preceding period of equal length (comparison). Amounts are
    /// signed debit-positive; the window presents each statement
    /// in its natural sign. Scope filters (branch via its linked
    /// cost center, cost center with children, journal currency,
    /// entry status) apply identically to opening, period and
    /// comparison, so the statements reconcile to the trial
    /// balance and ledger under the same filters. Posted basis by
    /// default (status 1 + reversed original 2).
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> FinalAccountsAsync(
        DateTime from, DateTime to, FinalFlt flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        if (to.Date < from.Date) (from, to) = (to, from);
        var days = (to.Date - from.Date).Days + 1;
        var prevTo = from.Date.AddDays(-1);
        var prevFrom = prevTo.AddDays(-(days - 1));
        var statusPredicate = flt.Status switch
        {
            "Draft" => "j.status = 0",
            "Reversed" => "j.status = 2",
            "All" => "j.status IN (0, 1, 2)",
            _ => "j.status IN (1, 2)"
        };
        var sql = $$"""
            WITH RECURSIVE depth(account_id, lvl) AS (
                SELECT a.account_id, 1 FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company AND a.parent_account_id IS NULL
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.account_id, d.lvl + 1 FROM chart_of_accounts c
                INNER JOIN depth d ON d.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            branch_center(code) AS (
                SELECT b.cost_center_code FROM branches b
                WHERE $branch <> '' AND b.company_id = $company
                  AND CAST(b.is_deleted AS TEXT) IN ('0', 'false')
                  AND COALESCE(b.cost_center_code, '') <> ''
                  AND (LOWER(b.code) LIKE $branchLike ESCAPE '\'
                       OR LOWER(COALESCE(b.name_ar, '')) LIKE $branchLike ESCAPE '\'
                       OR LOWER(COALESCE(b.name_en, '')) LIKE $branchLike ESCAPE '\')
            ),
            center_tree(code) AS (
                SELECT code FROM cost_centers
                WHERE company_id = $company
                  AND (code = $center OR code IN (SELECT code FROM branch_center))
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.code FROM cost_centers c
                INNER JOIN cost_centers p ON p.id = c.parent_id
                INNER JOIN center_tree s ON s.code = p.code
                WHERE c.company_id = $company
                  AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            )
            SELECT a.account_code AS Code,
                   COALESCE(a.name_ar, a.account_name, '') AS Name,
                   COALESCE(a.account_name, '') AS NameEn,
                   COALESCE(a.account_type, '') AS AccountType,
                   COALESCE(p.account_code, '') AS ParentCode,
                   COALESCE(d.lvl, 1) AS AccountLevel,
                   COALESCE(a.account_role, '') AS AccountRole,
                   COALESCE(a.system_role, '') AS SystemRole,
                   CAST(a.is_postable AS TEXT) AS IsPostable,
                   CAST(a.is_active AS TEXT) AS IsActive,
                   COALESCE(SUM(m.opening), 0) AS Opening,
                   COALESCE(SUM(m.debit), 0) AS Debit,
                   COALESCE(SUM(m.credit), 0) AS Credit,
                   COALESCE(SUM(m.prev_opening), 0) AS PrevOpening,
                   COALESCE(SUM(m.prev_debit), 0) AS PrevDebit,
                   COALESCE(SUM(m.prev_credit), 0) AS PrevCredit,
                   COALESCE(SUM(m.cum_debit), 0) AS CumDebit,
                   COALESCE(SUM(m.cum_credit), 0) AS CumCredit,
                   COALESCE(SUM(m.prev_cum_debit), 0) AS PrevCumDebit,
                   COALESCE(SUM(m.prev_cum_credit), 0) AS PrevCumCredit
            FROM chart_of_accounts a
            INNER JOIN companies co ON co.company_id = a.company_id
            LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
            LEFT JOIN depth d ON d.account_id = a.account_id
            LEFT JOIN (
                SELECT l.account_id AS aid,
                       CASE WHEN j.entry_date < $from
                            THEN COALESCE(l.base_debit, l.debit)
                               - COALESCE(l.base_credit, l.credit)
                            ELSE 0 END AS opening,
                       CASE WHEN j.entry_date >= $from
                            THEN COALESCE(l.base_debit, l.debit) ELSE 0 END AS debit,
                       CASE WHEN j.entry_date >= $from
                            THEN COALESCE(l.base_credit, l.credit) ELSE 0 END AS credit,
                       CASE WHEN j.entry_date < $prevFrom
                            THEN COALESCE(l.base_debit, l.debit)
                               - COALESCE(l.base_credit, l.credit)
                            ELSE 0 END AS prev_opening,
                       CASE WHEN j.entry_date >= $prevFrom AND j.entry_date < $from
                            THEN COALESCE(l.base_debit, l.debit) ELSE 0 END AS prev_debit,
                       CASE WHEN j.entry_date >= $prevFrom AND j.entry_date < $from
                            THEN COALESCE(l.base_credit, l.credit) ELSE 0 END AS prev_credit,
                       COALESCE(l.base_debit, l.debit) AS cum_debit,
                       COALESCE(l.base_credit, l.credit) AS cum_credit,
                       CASE WHEN j.entry_date < $from
                            THEN COALESCE(l.base_debit, l.debit) ELSE 0 END AS prev_cum_debit,
                       CASE WHEN j.entry_date < $from
                            THEN COALESCE(l.base_credit, l.credit) ELSE 0 END AS prev_cum_credit
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                INNER JOIN chart_of_accounts ja ON ja.account_id = l.account_id
                     AND ja.company_id = j.company_id
                INNER JOIN companies jc ON jc.company_id = j.company_id
                WHERE jc.company_code = $company
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
                  AND {{statusPredicate}}
                  AND j.entry_date < $to
                  AND ($currency = '' OR COALESCE(j.currency_code, '') = $currency)
                  AND (($center = '' AND $branch = '')
                       OR ($center <> '' AND COALESCE(l.cost_center, '') = $center)
                       OR COALESCE(l.cost_center, '') IN (SELECT code FROM branch_center)
                       OR ($ccChildren = 1
                           AND COALESCE(l.cost_center, '') IN (SELECT code FROM center_tree)))
            ) m ON m.aid = a.account_id
            WHERE co.company_code = $company
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            GROUP BY a.account_id, a.account_code, a.name_ar, a.account_name,
                     a.account_type, p.account_code, d.lvl, a.account_role,
                     a.system_role, a.is_postable, a.is_active
            ORDER BY a.account_code;
            """;
        var branch = flt.Branch?.Trim() ?? string.Empty;
        var raw = await QueryAsync(sql, ct,
            ("$company", Company),
            ("$branch", branch),
            ("$branchLike", "%" + EscapeLike(branch.ToLowerInvariant()) + "%"),
            ("$center", flt.CostCenter?.Trim() ?? string.Empty),
            ("$ccChildren", flt.CostCenterChildren ? 1 : 0),
            ("$currency", flt.Currency?.Trim() ?? string.Empty),
            ("$prevFrom", DateStart(prevFrom)),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)));
        static decimal Dec(IReadOnlyDictionary<string, object?> r, string key)
            => r.GetValueOrDefault(key) is { } v
                ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : 0m;
        return raw.Select(r =>
        {
            var row = new Dictionary<string, object?>(r, StringComparer.OrdinalIgnoreCase);
            row["Closing"] = Dec(r, "Opening") + Dec(r, "Debit") - Dec(r, "Credit");
            row["PrevClosing"] = Dec(r, "PrevOpening")
                + Dec(r, "PrevDebit") - Dec(r, "PrevCredit");
            row["CumBalance"] = Dec(r, "CumDebit") - Dec(r, "CumCredit");
            row["PrevCumBalance"] = Dec(r, "PrevCumDebit") - Dec(r, "PrevCumCredit");
            return (IReadOnlyDictionary<string, object?>)row;
        }).ToList();
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> BalanceSheetAsync(
        DateTime asOf, CancellationToken ct)
    {
        // Same posted-lines basis as the trial balance (status 1 and
        // 2, company-scoped, base amounts). Every balance-sheet
        // account that actually carries posted lines appears — no
        // child-account exclusion and no amount threshold, either of
        // which silently dropped real balances. The Current earnings
        // row (Code 'EARNINGS', localized by the window) carries the
        // REVENUE/EXPENSE posted lines to the same date, so Assets =
        // Liabilities + Equity + Current earnings exactly when the
        // trial balance balances.
        DocSchema.Ensure();
        var sql = """
            SELECT Code, Type, Name, NameEn, Amount FROM (
                SELECT a.account_code AS Code,
                       a.account_type AS Type,
                       COALESCE(a.name_ar, a.account_name) AS Name,
                       a.account_name AS NameEn,
                       CASE WHEN a.account_type IN ('LIABILITY', 'EQUITY')
                            THEN SUM(COALESCE(COALESCE(l.base_credit, l.credit), 0) - COALESCE(COALESCE(l.base_debit, l.debit), 0))
                            ELSE SUM(COALESCE(COALESCE(l.base_debit, l.debit), 0) - COALESCE(COALESCE(l.base_credit, l.credit), 0))
                       END AS Amount
                FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                INNER JOIN journal_entry_lines l
                  ON l.account_id = a.account_id
                INNER JOIN journal_entries j
                  ON j.journal_entry_id = l.journal_entry_id
                 AND j.company_id = a.company_id
                WHERE co.company_code = $company
                  AND a.is_deleted = 0
                  AND j.status IN (1, 2)
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
                  AND j.entry_date < $to
                  AND a.account_type IN ('ASSET', 'LIABILITY', 'EQUITY')
                GROUP BY a.account_id, a.account_code, a.name_ar, a.account_name, a.account_type
                UNION ALL
                SELECT 'EARNINGS' AS Code,
                       'EQUITY' AS Type,
                       '' AS Name,
                       '' AS NameEn,
                       SUM(COALESCE(COALESCE(l.base_credit, l.credit), 0) - COALESCE(COALESCE(l.base_debit, l.debit), 0)) AS Amount
                FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                INNER JOIN journal_entry_lines l
                  ON l.account_id = a.account_id
                INNER JOIN journal_entries j
                  ON j.journal_entry_id = l.journal_entry_id
                 AND j.company_id = a.company_id
                WHERE co.company_code = $company
                  AND a.is_deleted = 0
                  AND j.status IN (1, 2)
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
                  AND j.entry_date < $to
                  AND a.account_type IN ('REVENUE', 'EXPENSE')
                HAVING ABS(SUM(COALESCE(COALESCE(l.base_credit, l.credit), 0) - COALESCE(COALESCE(l.base_debit, l.debit), 0))) > 0.0001
            ) bs
            ORDER BY CASE WHEN Code = 'EARNINGS' THEN 1 ELSE 0 END, Code;
            """;
        if (DatabaseRuntime.IsPostgreSql())
            sql = sql.Replace("a.is_deleted = 0", "a.is_deleted = FALSE", StringComparison.Ordinal);
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$to", DateEndExclusive(asOf)));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> IncomeStatementAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = """
            SELECT a.account_code AS Code,
                   a.account_type AS Type,
                   COALESCE(p.account_code, '') AS ParentCode,
                   COALESCE(a.name_ar, a.account_name) AS Name,
                   a.account_name AS NameEn,
                   CASE WHEN a.account_type = 'REVENUE'
                        THEN SUM(COALESCE(COALESCE(l.base_credit, l.credit), 0) - COALESCE(COALESCE(l.base_debit, l.debit), 0))
                        ELSE SUM(COALESCE(COALESCE(l.base_debit, l.debit), 0) - COALESCE(COALESCE(l.base_credit, l.credit), 0))
                   END AS Amount
            FROM chart_of_accounts a
            LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
            INNER JOIN companies co ON co.company_id = a.company_id
            INNER JOIN journal_entry_lines l
              ON l.account_id = a.account_id
            INNER JOIN journal_entries j
              ON j.journal_entry_id = l.journal_entry_id
             AND j.company_id = a.company_id
            WHERE co.company_code = $company
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND j.status IN (1, 2)
              AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
              AND j.entry_date >= $from
              AND j.entry_date < $to
              AND a.account_type IN ('REVENUE', 'EXPENSE')
            GROUP BY a.account_id, a.account_code, a.name_ar, a.account_name, a.account_type, p.account_code
            HAVING ABS(SUM(COALESCE(COALESCE(l.base_debit, l.debit), 0) - COALESCE(COALESCE(l.base_credit, l.credit), 0))) > 0.0001
            ORDER BY a.account_code;
            """;
        if (DatabaseRuntime.IsPostgreSql())
            sql = sql.Replace("CAST(a.is_deleted AS TEXT) IN ('0', 'false')", "a.is_deleted = FALSE", StringComparison.Ordinal);
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)));
    }

    /// <summary>Compatibility wrapper: the single-account statement
    /// is the general ledger filtered to that account.</summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> AccountStatementAsync(
        string accountCode, DateTime from, DateTime to, CancellationToken ct, string? currency = null,
        bool currencyDifferencesOnly = false)
        => GeneralLedgerAsync(from, to,
            new GlFlt(Account: accountCode, IncludeChildren: false,
                Currency: currency, FxOnly: currencyDifferencesOnly, Limit: 0), ct);

    /// <summary>
    /// General ledger / account statement (Man 2026-12-25 rebuild).
    /// Posted basis by default (status 1 + reversed original 2, so a
    /// reversal pair nets to zero); Draft/All/Reversed selectable.
    /// Every line carries its account (code/name/type/level/parent),
    /// counter accounts of the same entry, party whose GL account it
    /// is, cost center, currency + rate + original amounts beside the
    /// base amounts, source document kind/number, reference, audit
    /// mark and creator — the Al-Ameen/ERPNext/Odoo ledger fields.
    /// Opening is per account: every line before the period under
    /// the same scope filters (account/children/type/level, cost
    /// center, currency, party, status), never under the line
    /// filters (amount/search/document), so the running balance
    /// reconciles to the trial balance. Limit 0 = all lines;
    /// otherwise one extra row is fetched so truncation is reported,
    /// never silent.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GeneralLedgerAsync(
        DateTime from, DateTime to, GlFlt flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var pg = DatabaseRuntime.IsPostgreSql();
        // Account text matches code or name (Arabic or English);
        // children come from the real parent chain, not code prefix.
        var accountMatch = AccountMatch("a", "$account");
        var counterMatch = $"""
            ($counter = '' OR EXISTS (
                SELECT 1 FROM journal_entry_lines cl
                INNER JOIN chart_of_accounts ca
                  ON ca.account_id = cl.account_id AND ca.company_id = j.company_id
                WHERE cl.journal_entry_id = j.journal_entry_id
                  AND cl.journal_entry_line_id <> l.journal_entry_line_id
                  AND ({AccountMatch("ca", "$counter")}
                       OR ($children = 1 AND ca.account_id IN (SELECT account_id FROM counter_tree)))))
            """;
        var statusPredicate = flt.Status switch
        {
            "Draft" => "j.status = 0",
            "Reversed" => "j.status = 2",
            "All" => "j.status IN (0, 1, 2)",
            _ => "j.status IN (1, 2)"
        };
        var openingStatus = statusPredicate.Replace("j.", "jx.", StringComparison.Ordinal);
        var sidePredicate = flt.Side switch
        {
            "Debit" => "AND COALESCE(l.base_debit, l.debit) > 0",
            "Credit" => "AND COALESCE(l.base_credit, l.credit) > 0",
            _ => string.Empty
        };
        var counterAgg = pg
            ? "string_agg(DISTINCT ca.account_code, ', ')"
            : "GROUP_CONCAT(DISTINCT ca.account_code)";
        var openingRow = flt.ShowOpening && !flt.ZeroStart
            && flt.AmountFrom is null && flt.AmountTo is null
            && string.IsNullOrWhiteSpace(flt.DocNo)
            && string.IsNullOrWhiteSpace(flt.SourceKind)
            && string.IsNullOrWhiteSpace(flt.CreatedBy)
            && string.IsNullOrWhiteSpace(flt.CounterAccount)
            && string.IsNullOrWhiteSpace(flt.Side)
            && flt.SrcSales && flt.SrcPurchases && flt.SrcVouchers
            && flt.SrcCheques && flt.SrcManual;
        var limit = flt.Limit > 0 ? $" LIMIT {Math.Min(flt.Limit, 50000) + 1}" : string.Empty;
        var sql = $$"""
            WITH RECURSIVE account_tree(account_id) AS (
                SELECT a.account_id FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND {{AccountSeed("a", "$account")}}
                UNION ALL
                SELECT c.account_id FROM chart_of_accounts c
                INNER JOIN account_tree t ON t.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            counter_tree(account_id) AS (
                SELECT a.account_id FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND {{AccountSeed("a", "$counter")}}
                UNION ALL
                SELECT c.account_id FROM chart_of_accounts c
                INNER JOIN counter_tree t ON t.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            depth(account_id, lvl) AS (
                SELECT a.account_id, 1 FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company AND a.parent_account_id IS NULL
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.account_id, d.lvl + 1 FROM chart_of_accounts c
                INNER JOIN depth d ON d.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            center_tree(code) AS (
                SELECT code FROM cost_centers
                WHERE company_id = $company AND code = $center
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.code FROM cost_centers c
                INNER JOIN cost_centers p ON p.id = c.parent_id
                INNER JOIN center_tree s ON s.code = p.code
                WHERE c.company_id = $company
                  AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            openings(account_id, opening) AS (
                SELECT x.account_id,
                       SUM(COALESCE(COALESCE(x.base_debit, x.debit), 0)
                           - COALESCE(COALESCE(x.base_credit, x.credit), 0))
                FROM journal_entry_lines x
                INNER JOIN journal_entries jx ON jx.journal_entry_id = x.journal_entry_id
                INNER JOIN chart_of_accounts a ON a.account_id = x.account_id AND a.company_id = jx.company_id
                LEFT JOIN depth d ON d.account_id = a.account_id
                INNER JOIN companies cx ON cx.company_id = jx.company_id
                WHERE cx.company_code = $company
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND CAST(COALESCE(jx.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
                  AND {{openingStatus}}
                  AND jx.entry_date < $from
                  AND (($fx = 1 AND $account = '') OR {{accountMatch}}
                       OR ($children = 1 AND a.account_id IN (SELECT account_id FROM account_tree)))
                  AND ($fx = 0 OR COALESCE(a.account_role, '') IN ('FX_LOSSES', 'FX_GAINS'))
                  AND ($atype = '' OR a.account_type = $atype)
                  AND ($level < 0 OR COALESCE(d.lvl, 1) = $level)
                  AND ($currency = '' OR COALESCE(jx.currency_code, '') = $currency)
                  AND ($center = '' OR COALESCE(x.cost_center, '') = $center
                       OR ($ccChildren = 1 AND COALESCE(x.cost_center, '') IN (SELECT code FROM center_tree)))
                  AND ($customer = '' OR EXISTS (SELECT 1 FROM parties pc
                           WHERE pc.company_id = $company AND pc.kind = 'C'
                             AND pc.code = $customer AND pc.gl_account_code = a.account_code))
                  AND ($supplier = '' OR EXISTS (SELECT 1 FROM parties ps
                           WHERE ps.company_id = $company AND ps.kind = 'S'
                             AND ps.code = $supplier AND ps.gl_account_code = a.account_code))
                GROUP BY x.account_id
            )
            SELECT * FROM (
            SELECT j.entry_date AS EntryDate,
                   a.account_code AS AccountCode,
                   COALESCE(a.name_ar, a.account_name, '') AS AccountName,
                   COALESCE(a.account_name, '') AS AccountNameEn,
                   COALESCE(a.account_type, '') AS AccountType,
                   COALESCE(p.account_code, '') AS ParentCode,
                   COALESCE(d.lvl, 1) AS AccountLevel,
                   COALESCE(j.document_number, CAST(j.journal_entry_id AS TEXT)) AS DocNo,
                   COALESCE(j.source_doc_type, '') AS SourceKind,
                   COALESCE(j.source_doc_no, '') AS SourceDocNo,
                   COALESCE(j.source_doc_id, '') AS SourceDocId,
                   COALESCE(j.reference_number, '') AS Reference,
                   COALESCE(j.description, '') AS Description,
                   COALESCE(l.note, '') AS Note,
                   COALESCE(l.invoice_ref, '') AS InvoiceRef,
                   COALESCE((SELECT {{counterAgg}}
                             FROM journal_entry_lines cl
                             INNER JOIN chart_of_accounts ca
                               ON ca.account_id = cl.account_id AND ca.company_id = j.company_id
                             WHERE cl.journal_entry_id = j.journal_entry_id
                               AND cl.journal_entry_line_id <> l.journal_entry_line_id), '') AS CounterAccount,
                   COALESCE((SELECT MAX(COALESCE(NULLIF(pt.name_ar, ''), pt.name_en))
                             FROM parties pt
                             WHERE pt.company_id = $company
                               AND pt.gl_account_code = a.account_code), '') AS PartyName,
                   COALESCE(l.cost_center, '') AS CostCenter,
                   COALESCE(cc.name_ar, cc.name_en, '') AS CostCenterName,
                   COALESCE(j.currency_code, '') AS Currency,
                   COALESCE(l.exchange_rate, j.exchange_rate, 1) AS Rate,
                   COALESCE(l.debit, 0) AS OrigDebit,
                   COALESCE(l.credit, 0) AS OrigCredit,
                   COALESCE(COALESCE(l.base_debit, l.debit), 0) AS Debit,
                   COALESCE(COALESCE(l.base_credit, l.credit), 0) AS Credit,
                   CASE j.status WHEN 0 THEN 'Draft' WHEN 1 THEN 'Posted' ELSE 'Reversed' END AS Status,
                   COALESCE(l.mark_color, '') AS AuditMark,
                   COALESCE(j.created_by, '') AS CreatedBy,
                   COALESCE(j.posted_by, '') AS PostedBy,
                   CAST(j.journal_entry_id AS TEXT) AS EntryId,
                   l.line_number AS LineNo,
                   COALESCE(o.opening, 0) AS Opening
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
            LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
            LEFT JOIN depth d ON d.account_id = a.account_id
            LEFT JOIN openings o ON o.account_id = a.account_id
            INNER JOIN companies co ON co.company_id = j.company_id
            LEFT JOIN cost_centers cc ON cc.company_id = $company AND cc.code = l.cost_center
                AND CAST(cc.is_deleted AS TEXT) IN ('0', 'false')
            WHERE co.company_code = $company
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
              AND {{statusPredicate}}
              AND j.entry_date >= $from AND j.entry_date < $to
              AND (($fx = 1 AND $account = '') OR {{accountMatch}}
                   OR ($children = 1 AND a.account_id IN (SELECT account_id FROM account_tree)))
              AND ($fx = 0 OR COALESCE(a.account_role, '') IN ('FX_LOSSES', 'FX_GAINS'))
              AND ($atype = '' OR a.account_type = $atype)
              AND ($level < 0 OR COALESCE(d.lvl, 1) = $level)
              AND {{counterMatch}}
              AND ($customer = '' OR EXISTS (SELECT 1 FROM parties pc
                       WHERE pc.company_id = $company AND pc.kind = 'C'
                         AND pc.code = $customer AND pc.gl_account_code = a.account_code))
              AND ($supplier = '' OR EXISTS (SELECT 1 FROM parties ps
                       WHERE ps.company_id = $company AND ps.kind = 'S'
                         AND ps.code = $supplier AND ps.gl_account_code = a.account_code))
              AND ($center = '' OR COALESCE(l.cost_center, '') = $center
                   OR ($ccChildren = 1 AND COALESCE(l.cost_center, '') IN (SELECT code FROM center_tree)))
              AND ($currency = '' OR COALESCE(j.currency_code, '') = $currency)
              AND ($srcKind = '' OR COALESCE(j.source_doc_type, '') = $srcKind)
              AND ($docNo = '' OR LOWER(COALESCE(j.document_number, '')) LIKE '%' || LOWER($docNo) || '%'
                   OR LOWER(COALESCE(j.source_doc_no, '')) LIKE '%' || LOWER($docNo) || '%'
                   OR LOWER(COALESCE(j.reference_number, '')) LIKE '%' || LOWER($docNo) || '%')
              AND ($createdBy = '' OR LOWER(COALESCE(j.created_by, '')) LIKE '%' || LOWER($createdBy) || '%')
              AND (CAST($amtFrom AS NUMERIC) < 0 OR COALESCE(l.base_debit, l.debit) + COALESCE(l.base_credit, l.credit) >= CAST($amtFrom AS NUMERIC))
              AND (CAST($amtTo AS NUMERIC) < 0 OR COALESCE(l.base_debit, l.debit) + COALESCE(l.base_credit, l.credit) <= CAST($amtTo AS NUMERIC))
              AND ($zeroLines = 1 OR COALESCE(l.base_debit, l.debit) + COALESCE(l.base_credit, l.credit) <> 0)
              {{sidePredicate}}
              AND (
                   ($srcSales = 1 AND COALESCE(j.source_doc_type, '') IN ('SAL', 'SRT', 'POS'))
                OR ($srcPurchases = 1 AND COALESCE(j.source_doc_type, '') IN ('PUR', 'PRT'))
                OR ($srcVouchers = 1 AND COALESCE(j.source_doc_type, '') IN ('RCV', 'PAY', 'VCH-RCV', 'VCH-PAY'))
                OR ($srcCheques = 1 AND COALESCE(j.source_doc_type, '') LIKE 'CHQ-%')
                OR ($srcManual = 1 AND COALESCE(j.source_doc_type, '') NOT IN
                    ('SAL', 'SRT', 'POS', 'PUR', 'PRT')
                    AND COALESCE(j.source_doc_type, '') NOT IN ('RCV', 'PAY', 'VCH-RCV', 'VCH-PAY')
                    AND COALESCE(j.source_doc_type, '') NOT LIKE 'CHQ-%')
              )
            UNION ALL
            SELECT $from AS EntryDate,
                   a.account_code, COALESCE(a.name_ar, a.account_name, ''),
                   COALESCE(a.account_name, ''), COALESCE(a.account_type, ''),
                   COALESCE(p.account_code, ''), COALESCE(d.lvl, 1),
                   '', 'OPENING', '', '', '', '', '', '', '',
                   COALESCE((SELECT MAX(COALESCE(NULLIF(pt.name_ar, ''), pt.name_en))
                             FROM parties pt
                             WHERE pt.company_id = $company
                               AND pt.gl_account_code = a.account_code), ''),
                   '', '', '', 1, 0, 0, 0, 0, '', '', '', '', '', 0,
                   o.opening
            FROM openings o
            INNER JOIN chart_of_accounts a ON a.account_id = o.account_id
            LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
            LEFT JOIN depth d ON d.account_id = a.account_id
            INNER JOIN companies co ON co.company_id = a.company_id
            WHERE co.company_code = $company AND $openingRow = 1 AND o.opening <> 0
            ) ledger
            ORDER BY AccountCode, EntryDate,
                     CASE WHEN EntryId = '' THEN 0 ELSE 1 END, EntryId, LineNo{{limit}};
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$account", flt.Account?.Trim() ?? string.Empty),
            ("$children", flt.IncludeChildren ? 1 : 0),
            ("$atype", flt.AccountType?.Trim().ToUpperInvariant() ?? string.Empty),
            ("$level", flt.Level ?? -1),
            ("$counter", flt.CounterAccount?.Trim() ?? string.Empty),
            ("$customer", flt.Customer?.Trim() ?? string.Empty),
            ("$supplier", flt.Supplier?.Trim() ?? string.Empty),
            ("$center", flt.CostCenter?.Trim() ?? string.Empty),
            ("$ccChildren", flt.CostCenterChildren ? 1 : 0),
            ("$currency", flt.Currency?.Trim() ?? string.Empty),
            ("$srcKind", flt.SourceKind?.Trim() ?? string.Empty),
            ("$docNo", flt.DocNo?.Trim() ?? string.Empty),
            ("$createdBy", flt.CreatedBy?.Trim() ?? string.Empty),
            ("$amtFrom", flt.AmountFrom ?? -1m),
            ("$amtTo", flt.AmountTo ?? -1m),
            ("$zeroLines", flt.ShowZeroLines ? 1 : 0),
            ("$fx", flt.FxOnly ? 1 : 0),
            ("$openingRow", openingRow ? 1 : 0),
            ("$srcSales", flt.SrcSales ? 1 : 0),
            ("$srcPurchases", flt.SrcPurchases ? 1 : 0),
            ("$srcVouchers", flt.SrcVouchers ? 1 : 0),
            ("$srcCheques", flt.SrcCheques ? 1 : 0),
            ("$srcManual", flt.SrcManual ? 1 : 0),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)));
    }

    /// <summary>
    /// General journal (Man 2026-12-25): every voucher in the
    /// database and every movement that affects the accounts,
    /// deferred and non-deferred alike, as chronological entry
    /// LINES (the old register showed one header row per entry with
    /// only a date filter). Each line carries its account, counter
    /// accounts, party, cost center, currency/rate/original amounts,
    /// source document kind/number, reference, status, audit mark
    /// and creator/poster; each entry carries its whole-entry debit,
    /// credit, difference (balance check) and line count computed
    /// over ALL its lines, never only the filtered ones, so an
    /// unbalanced entry is visible even under a line filter.
    /// Default status All: a draft voucher is still a voucher in the
    /// database, and its status column says so. Limit 0 = all;
    /// otherwise one extra row is fetched so truncation is reported.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GeneralJournalAsync(
        DateTime from, DateTime to, JrFlt flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var pg = DatabaseRuntime.IsPostgreSql();
        var accountMatch = AccountMatch("a", "$account");
        var counterMatch = $"""
            ($counter = '' OR EXISTS (
                SELECT 1 FROM journal_entry_lines cl
                INNER JOIN chart_of_accounts ca
                  ON ca.account_id = cl.account_id AND ca.company_id = j.company_id
                WHERE cl.journal_entry_id = j.journal_entry_id
                  AND cl.journal_entry_line_id <> l.journal_entry_line_id
                  AND {AccountMatch("ca", "$counter")}))
            """;
        var statusPredicate = flt.Status switch
        {
            "Draft" => "j.status = 0",
            "Reversed" => "j.status = 2",
            "Posted" => "j.status IN (1, 2)",
            _ => "j.status IN (0, 1, 2)"
        };
        var sidePredicate = flt.Side switch
        {
            "Debit" => "AND COALESCE(l.base_debit, l.debit) > 0",
            "Credit" => "AND COALESCE(l.base_credit, l.credit) > 0",
            _ => string.Empty
        };
        var counterAgg = pg
            ? "string_agg(DISTINCT ca.account_code, ', ')"
            : "GROUP_CONCAT(DISTINCT ca.account_code)";
        // Multi-part search, any order, Arabic-Indic digits folded:
        // every token must match some searchable field of the line.
        var tokens = (flt.Search ?? string.Empty)
            .Select(ch => ch is >= '٠' and <= '٩' ? (char)('0' + ch - '٠') : ch)
            .Aggregate(new System.Text.StringBuilder(), (sb, ch) => sb.Append(ch))
            .ToString()
            .Split(SearchSeparators, StringSplitOptions.RemoveEmptyEntries)
            .Take(6).ToList();
        var searchPredicate = string.Concat(tokens.Select((_, i) => $"""
              AND (LOWER(COALESCE(j.description, '')) LIKE '%' || LOWER($srch{i}) || '%'
                   OR LOWER(COALESCE(l.note, '')) LIKE '%' || LOWER($srch{i}) || '%'
                   OR LOWER(a.account_code) LIKE '%' || LOWER($srch{i}) || '%'
                   OR LOWER(COALESCE(a.name_ar, '')) LIKE '%' || LOWER($srch{i}) || '%'
                   OR LOWER(COALESCE(a.account_name, '')) LIKE '%' || LOWER($srch{i}) || '%'
                   OR LOWER(COALESCE(j.document_number, '')) LIKE '%' || LOWER($srch{i}) || '%'
                   OR LOWER(COALESCE(j.source_doc_no, '')) LIKE '%' || LOWER($srch{i}) || '%'
                   OR LOWER(COALESCE(j.reference_number, '')) LIKE '%' || LOWER($srch{i}) || '%')
            """));
        var order = flt.NewestFirst
            ? "j.entry_date DESC, j.journal_entry_id DESC, l.line_number"
            : "j.entry_date, j.journal_entry_id, l.line_number";
        var limit = flt.Limit > 0 ? $" LIMIT {Math.Min(flt.Limit, 50000) + 1}" : string.Empty;
        var sql = $$"""
            WITH RECURSIVE account_tree(account_id) AS (
                SELECT a.account_id FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND {{AccountSeed("a", "$account")}}
                UNION ALL
                SELECT c.account_id FROM chart_of_accounts c
                INNER JOIN account_tree t ON t.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            center_tree(code) AS (
                SELECT code FROM cost_centers
                WHERE company_id = $company AND code = $center
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.code FROM cost_centers c
                INNER JOIN cost_centers p ON p.id = c.parent_id
                INNER JOIN center_tree s ON s.code = p.code
                WHERE c.company_id = $company
                  AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            entry_totals(journal_entry_id, entry_debit, entry_credit, line_count) AS (
                SELECT x.journal_entry_id,
                       SUM(COALESCE(COALESCE(x.base_debit, x.debit), 0)),
                       SUM(COALESCE(COALESCE(x.base_credit, x.credit), 0)),
                       COUNT(*)
                FROM journal_entry_lines x
                GROUP BY x.journal_entry_id
            )
            SELECT j.entry_date AS EntryDate,
                   COALESCE(j.document_number, CAST(j.journal_entry_id AS TEXT)) AS DocNo,
                   COALESCE(j.source_doc_type, '') AS SourceKind,
                   COALESCE(j.source_doc_no, '') AS SourceDocNo,
                   COALESCE(j.source_doc_id, '') AS SourceDocId,
                   COALESCE(j.reference_number, '') AS Reference,
                   COALESCE(j.description, '') AS Description,
                   a.account_code AS AccountCode,
                   COALESCE(a.name_ar, a.account_name, '') AS AccountName,
                   COALESCE(a.account_name, '') AS AccountNameEn,
                   COALESCE(a.account_type, '') AS AccountType,
                   COALESCE((SELECT {{counterAgg}}
                             FROM journal_entry_lines cl
                             INNER JOIN chart_of_accounts ca
                               ON ca.account_id = cl.account_id AND ca.company_id = j.company_id
                             WHERE cl.journal_entry_id = j.journal_entry_id
                               AND cl.journal_entry_line_id <> l.journal_entry_line_id), '') AS CounterAccount,
                   COALESCE((SELECT MAX(COALESCE(NULLIF(pt.name_ar, ''), pt.name_en))
                             FROM parties pt
                             WHERE pt.company_id = $company
                               AND pt.gl_account_code = a.account_code), '') AS PartyName,
                   COALESCE(l.cost_center, '') AS CostCenter,
                   COALESCE(cc.name_ar, cc.name_en, '') AS CostCenterName,
                   COALESCE(l.note, '') AS Note,
                   COALESCE(l.invoice_ref, '') AS InvoiceRef,
                   COALESCE(j.currency_code, '') AS Currency,
                   COALESCE(l.exchange_rate, j.exchange_rate, 1) AS Rate,
                   COALESCE(l.debit, 0) AS OrigDebit,
                   COALESCE(l.credit, 0) AS OrigCredit,
                   COALESCE(COALESCE(l.base_debit, l.debit), 0) AS Debit,
                   COALESCE(COALESCE(l.base_credit, l.credit), 0) AS Credit,
                   COALESCE(et.entry_debit, 0) AS EntryDebit,
                   COALESCE(et.entry_credit, 0) AS EntryCredit,
                   COALESCE(et.entry_debit, 0) - COALESCE(et.entry_credit, 0) AS EntryDiff,
                   COALESCE(et.line_count, 0) AS LineCount,
                   CASE j.status WHEN 0 THEN 'Draft' WHEN 1 THEN 'Posted' ELSE 'Reversed' END AS Status,
                   COALESCE(l.mark_color, '') AS AuditMark,
                   COALESCE(j.created_by, '') AS CreatedBy,
                   COALESCE(j.posted_by, '') AS PostedBy,
                   CAST(j.journal_entry_id AS TEXT) AS EntryId,
                   l.line_number AS LineNo
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
            INNER JOIN companies co ON co.company_id = j.company_id
            LEFT JOIN entry_totals et ON et.journal_entry_id = j.journal_entry_id
            LEFT JOIN cost_centers cc ON cc.company_id = $company AND cc.code = l.cost_center
                AND CAST(cc.is_deleted AS TEXT) IN ('0', 'false')
            WHERE co.company_code = $company
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
              AND {{statusPredicate}}
              AND j.entry_date >= $from AND j.entry_date < $to
              AND ({{accountMatch}}
                   OR ($children = 1 AND a.account_id IN (SELECT account_id FROM account_tree)))
              AND ($atype = '' OR a.account_type = $atype)
              AND {{counterMatch}}
              AND ($customer = '' OR EXISTS (SELECT 1 FROM parties pc
                       WHERE pc.company_id = $company AND pc.kind = 'C'
                         AND pc.code = $customer AND pc.gl_account_code = a.account_code))
              AND ($supplier = '' OR EXISTS (SELECT 1 FROM parties ps
                       WHERE ps.company_id = $company AND ps.kind = 'S'
                         AND ps.code = $supplier AND ps.gl_account_code = a.account_code))
              AND ($center = '' OR COALESCE(l.cost_center, '') = $center
                   OR ($ccChildren = 1 AND COALESCE(l.cost_center, '') IN (SELECT code FROM center_tree)))
              AND ($currency = '' OR COALESCE(j.currency_code, '') = $currency)
              AND ($docNo = '' OR LOWER(COALESCE(j.document_number, '')) LIKE '%' || LOWER($docNo) || '%'
                   OR LOWER(COALESCE(j.source_doc_no, '')) LIKE '%' || LOWER($docNo) || '%'
                   OR LOWER(COALESCE(j.reference_number, '')) LIKE '%' || LOWER($docNo) || '%')
              AND ($createdBy = '' OR LOWER(COALESCE(j.created_by, '')) LIKE '%' || LOWER($createdBy) || '%')
              AND (CAST($amtFrom AS NUMERIC) < 0 OR COALESCE(l.base_debit, l.debit) + COALESCE(l.base_credit, l.credit) >= CAST($amtFrom AS NUMERIC))
              AND (CAST($amtTo AS NUMERIC) < 0 OR COALESCE(l.base_debit, l.debit) + COALESCE(l.base_credit, l.credit) <= CAST($amtTo AS NUMERIC))
              AND ($zeroLines = 1 OR COALESCE(l.base_debit, l.debit) + COALESCE(l.base_credit, l.credit) <> 0)
              AND ($unbalanced = 0
                   OR ABS(COALESCE(et.entry_debit, 0) - COALESCE(et.entry_credit, 0)) > 0.0001)
              {{sidePredicate}}
              {{searchPredicate}}
              AND (
                   ($srcSales = 1 AND COALESCE(j.source_doc_type, '') IN ('SAL', 'SRT', 'POS'))
                OR ($srcPurchases = 1 AND COALESCE(j.source_doc_type, '') IN ('PUR', 'PRT'))
                OR ($srcVouchers = 1 AND COALESCE(j.source_doc_type, '') IN ('RCV', 'PAY', 'VCH-RCV', 'VCH-PAY'))
                OR ($srcCheques = 1 AND COALESCE(j.source_doc_type, '') LIKE 'CHQ-%')
                OR ($srcManual = 1 AND COALESCE(j.source_doc_type, '') NOT IN
                    ('SAL', 'SRT', 'POS', 'PUR', 'PRT')
                    AND COALESCE(j.source_doc_type, '') NOT IN ('RCV', 'PAY', 'VCH-RCV', 'VCH-PAY')
                    AND COALESCE(j.source_doc_type, '') NOT LIKE 'CHQ-%')
              )
            ORDER BY {{order}}{{limit}};
            """;
        var args = new List<(string, object?)>
        {
            ("$company", Company),
            ("$account", flt.Account?.Trim() ?? string.Empty),
            ("$children", flt.IncludeChildren ? 1 : 0),
            ("$atype", flt.AccountType?.Trim().ToUpperInvariant() ?? string.Empty),
            ("$counter", flt.CounterAccount?.Trim() ?? string.Empty),
            ("$customer", flt.Customer?.Trim() ?? string.Empty),
            ("$supplier", flt.Supplier?.Trim() ?? string.Empty),
            ("$center", flt.CostCenter?.Trim() ?? string.Empty),
            ("$ccChildren", flt.CostCenterChildren ? 1 : 0),
            ("$currency", flt.Currency?.Trim() ?? string.Empty),
            ("$docNo", flt.DocNo?.Trim() ?? string.Empty),
            ("$createdBy", flt.CreatedBy?.Trim() ?? string.Empty),
            ("$amtFrom", flt.AmountFrom ?? -1m),
            ("$amtTo", flt.AmountTo ?? -1m),
            ("$zeroLines", flt.ShowZeroLines ? 1 : 0),
            ("$unbalanced", flt.UnbalancedOnly ? 1 : 0),
            ("$srcSales", flt.SrcSales ? 1 : 0),
            ("$srcPurchases", flt.SrcPurchases ? 1 : 0),
            ("$srcVouchers", flt.SrcVouchers ? 1 : 0),
            ("$srcCheques", flt.SrcCheques ? 1 : 0),
            ("$srcManual", flt.SrcManual ? 1 : 0),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)),
        };
        for (var i = 0; i < tokens.Count; i++)
            args.Add(($"$srch{i}", tokens[i]));
        return await QueryAsync(sql, ct, args.ToArray());
    }

    /// <summary>Compatibility wrapper for the report runner/export:
    /// the general journal with its all-vouchers defaults.</summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> JournalListAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => GeneralJournalAsync(from, to, new JrFlt(Limit: 0), ct);


    /// <summary>
    /// Voucher monitor (Man 2026-12-25): automatic audit of every
    /// journal voucher in the period for the admin-only monitor
    /// window. One issue row per finding: unbalanced, no/single
    /// line, missing/duplicate/gapped/out-of-order numbering,
    /// exchange-rate deviation from the currency bulletin (latest
    /// rate on or before the entry date, Al-Ameen audit pattern),
    /// foreign rate 1, base-currency rate not 1, base amount not
    /// original x rate, inactive/non-postable/deleted/missing
    /// account, zero/both-side/negative line, closed or
    /// mismatched fiscal period, future date, old draft, missing
    /// poster/description/source number, broken reversal link and
    /// suspected duplicate. Read-only: fixing belongs to the
    /// originating window or a compensating reversal.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> VoucherMonitorAsync(
        DateTime from, DateTime to, decimal fxThresholdPct, CancellationToken ct)
    {
        // Issue 41: admin-only at the SERVICE boundary too (Man
        // 2026-12-25) — the ribbon group, route and window already
        // refuse non-admins, but no caller of this query may bypass
        // them. Denial is audited; the window keeps its localized
        // message and never reaches here for a non-admin.
        if (!UsrSession.IsAdministrator)
        {
            await SecurityAuditLog.WriteAsync(
                AppState.CurrentCompanyCode ?? string.Empty,
                AppState.CurrentUser?.Id,
                AppState.CurrentUser?.Username ?? "(unknown)",
                SecurityAuditLog.AccessDenied,
                "operation=voucher-monitor | admin-only");
            throw new UnauthorizedAccessException(
                "Voucher monitoring is for the administrator only.");
        }
        DocSchema.Ensure();
        const string entrySql = """
            SELECT CAST(j.journal_entry_id AS TEXT) AS EntryId,
                   j.entry_date AS EntryDate,
                   COALESCE(j.document_number, '') AS DocNo,
                   COALESCE(j.source_doc_type, '') AS SourceKind,
                   COALESCE(j.source_doc_no, '') AS SourceDocNo,
                   COALESCE(j.source_doc_id, '') AS SourceDocId,
                   COALESCE(j.description, '') AS Description,
                   COALESCE(NULLIF(j.currency_code, ''), COALESCE(co.currency_code, '')) AS Currency,
                   COALESCE(co.currency_code, '') AS BaseCurrency,
                   COALESCE(j.exchange_rate, 1) AS Rate,
                   CASE j.status WHEN 0 THEN 'Draft' WHEN 1 THEN 'Posted' ELSE 'Reversed' END AS Status,
                   COALESCE(j.created_by, '') AS CreatedBy,
                   COALESCE(j.posted_by, '') AS PostedBy,
                   COALESCE(CAST(j.reversal_of_entry_id AS TEXT), '') AS ReversalOf,
                   COALESCE(fp.status, '') AS PeriodStatus,
                   COALESCE(CAST(fp.start_date AS TEXT), '') AS PeriodStart,
                   COALESCE(CAST(fp.end_date AS TEXT), '') AS PeriodEnd,
                   COUNT(l.journal_entry_line_id) AS LineCount,
                   COALESCE(SUM(COALESCE(l.base_debit, l.debit)), 0) AS Debit,
                   COALESCE(SUM(COALESCE(l.base_credit, l.credit)), 0) AS Credit
            FROM journal_entries j
            INNER JOIN companies co ON co.company_id = j.company_id
            LEFT JOIN journal_entry_lines l ON l.journal_entry_id = j.journal_entry_id
            LEFT JOIN fiscal_periods fp ON fp.fiscal_period_id = j.fiscal_period_id
            WHERE co.company_code = $company
              AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
              AND j.entry_date >= $from AND j.entry_date < $to
            GROUP BY j.journal_entry_id, j.entry_date, j.document_number,
                     j.source_doc_type, j.source_doc_no, j.source_doc_id,
                     j.description, j.currency_code, co.currency_code,
                     j.exchange_rate, j.status, j.created_by, j.posted_by,
                     j.reversal_of_entry_id, fp.status, fp.start_date, fp.end_date
            ORDER BY j.entry_date, j.document_number;
            """;
        var entries = await QueryAsync(entrySql, ct,
            ("$company", Company), ("$from", DateStart(from)), ("$to", DateEndExclusive(to)));
        const string lineSql = """
            SELECT CAST(l.journal_entry_id AS TEXT) AS EntryId,
                   COALESCE(a.account_code, '') AS AccountCode,
                   COALESCE(a.name_ar, a.account_name, '') AS AccountName,
                   CASE WHEN a.account_id IS NULL THEN 'Missing'
                        WHEN CAST(a.is_deleted AS TEXT) NOT IN ('0', 'false') THEN 'Deleted'
                        WHEN CAST(a.is_active AS TEXT) NOT IN ('1', 'true') THEN 'Inactive'
                        WHEN CAST(a.is_postable AS TEXT) NOT IN ('1', 'true') THEN 'Group'
                        ELSE '' END AS AccountBad,
                   COALESCE(l.debit, 0) AS Debit,
                   COALESCE(l.credit, 0) AS Credit,
                   l.base_debit AS BaseDebit,
                   l.base_credit AS BaseCredit,
                   COALESCE(l.exchange_rate, j.exchange_rate, 1) AS Rate
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            INNER JOIN companies co ON co.company_id = j.company_id
            LEFT JOIN chart_of_accounts a
              ON a.account_id = l.account_id AND a.company_id = j.company_id
            WHERE co.company_code = $company
              AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
              AND j.entry_date >= $from AND j.entry_date < $to;
            """;
        var lines = await QueryAsync(lineSql, ct,
            ("$company", Company), ("$from", DateStart(from)), ("$to", DateEndExclusive(to)));
        const string rateSql = """
            SELECT r.currency_code AS Currency,
                   substr(CAST(r.rate_date AS TEXT), 1, 10) AS RateDate,
                   r.rate AS Rate
            FROM currency_rates r
            WHERE r.company_id IN ($company,
                  (SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = $company))
            ORDER BY r.currency_code, r.rate_date;
            """;
        var rates = await QueryAsync(rateSql, ct, ("$company", Company));
        const string reversalSql = """
            SELECT CAST(j.journal_entry_id AS TEXT) AS EntryId,
                   COALESCE(CAST(j.reversal_of_entry_id AS TEXT), '') AS ReversalOf
            FROM journal_entries j
            INNER JOIN companies co ON co.company_id = j.company_id
            WHERE co.company_code = $company
              AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false');
            """;
        var allLinks = await QueryAsync(reversalSql, ct, ("$company", Company));

        static string S(IReadOnlyDictionary<string, object?> r, string k)
            => Convert.ToString(r.GetValueOrDefault(k), CultureInfo.InvariantCulture) ?? string.Empty;
        static decimal D(IReadOnlyDictionary<string, object?> r, string k)
            => r.GetValueOrDefault(k) is null ? 0m
               : Convert.ToDecimal(r.GetValueOrDefault(k), CultureInfo.InvariantCulture);
        static DateTime Dt(IReadOnlyDictionary<string, object?> r, string k)
            => r.GetValueOrDefault(k) is DateTime d ? d
               : DateTime.TryParse(S(r, k), CultureInfo.InvariantCulture,
                     DateTimeStyles.None, out var p) ? p : DateTime.MinValue;

        var issues = new List<Dictionary<string, object?>>();
        void Add(IReadOnlyDictionary<string, object?> e, string severity, string check,
                 string detail, string account = "", decimal? bulletin = null, decimal? deviation = null)
        {
            var kind = S(e, "SourceKind");
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
            {
                ["Severity"] = severity,
                ["Check"] = check,
                ["EntryDate"] = Dt(e, "EntryDate"),
                ["DocNo"] = S(e, "DocNo"),
                ["SourceKind"] = kind,
                ["Account"] = account,
                ["Debit"] = D(e, "Debit"),
                ["Credit"] = D(e, "Credit"),
                ["Diff"] = D(e, "Debit") - D(e, "Credit"),
                ["Currency"] = S(e, "Currency"),
                ["Rate"] = D(e, "Rate"),
                ["BulletinRate"] = bulletin,
                ["DeviationPct"] = deviation,
                ["Detail"] = detail,
                ["Status"] = S(e, "Status"),
                ["CreatedBy"] = S(e, "CreatedBy"),
                ["_DocKind"] = kind.Length > 0 ? kind : "JV",
                ["_DocNo"] = S(e, "SourceDocNo").Length > 0 ? S(e, "SourceDocNo") : S(e, "DocNo"),
            };
            if (long.TryParse(S(e, "SourceDocId"), out var docId))
                row["_DocId"] = docId;
            issues.Add(row);
        }

        var bulletin = rates
            .GroupBy(r => S(r, "Currency"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key,
                g => g.Select(r => (Date: S(r, "RateDate"), Rate: D(r, "Rate")))
                      .OrderBy(x => x.Date, StringComparer.Ordinal).ToList(),
                StringComparer.OrdinalIgnoreCase);
        var reversedIds = allLinks.Select(r => S(r, "ReversalOf"))
            .Where(x => x.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var allIds = allLinks.Select(r => S(r, "EntryId"))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var linesByEntry = lines.GroupBy(r => S(r, "EntryId"), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var today = AppClock.Today;

        foreach (var e in entries)
        {
            var id = S(e, "EntryId");
            var date = Dt(e, "EntryDate");
            var diff = D(e, "Debit") - D(e, "Credit");
            var lineCount = (int)D(e, "LineCount");
            if (Math.Abs(diff) > 0.005m)
                Add(e, "Error", "Unbalanced", diff.ToString("N2", CultureInfo.InvariantCulture));
            if (lineCount == 0)
                Add(e, "Error", "NoLines", string.Empty);
            else if (lineCount == 1)
                Add(e, "Warning", "SingleLine", string.Empty);
            if (S(e, "DocNo").Trim().Length == 0)
                Add(e, "Warning", "MissingNumber", string.Empty);
            if (S(e, "Description").Trim().Length == 0)
                Add(e, "Warning", "MissingDescription", string.Empty);
            if (S(e, "SourceKind").Length > 0 && S(e, "SourceDocNo").Trim().Length == 0
                && !S(e, "SourceKind").StartsWith("VCH-", StringComparison.OrdinalIgnoreCase))
                Add(e, "Warning", "MissingSource", S(e, "SourceKind"));
            if (date.Date > today)
                Add(e, "Warning", "FutureDate", date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            if (S(e, "Status") == "Draft" && (today - date.Date).Days > 30)
                Add(e, "Warning", "OldDraft", (today - date.Date).Days.ToString(CultureInfo.InvariantCulture));
            if (S(e, "Status") != "Draft" && S(e, "PostedBy").Trim().Length == 0)
                Add(e, "Warning", "MissingPoster", string.Empty);
            if (S(e, "Status") == "Reversed" && !reversedIds.Contains(id))
                Add(e, "Warning", "ReversedNoLink", string.Empty);
            var reversalOf = S(e, "ReversalOf");
            if (reversalOf.Length > 0 && !allIds.Contains(reversalOf))
                Add(e, "Error", "OrphanReversal", reversalOf);
            var periodStatus = S(e, "PeriodStatus");
            if (periodStatus.Length == 0)
                Add(e, "Warning", "NoPeriod", string.Empty);
            else if (periodStatus != "OPEN" && S(e, "Status") != "Draft")
                Add(e, "Warning", "ClosedPeriod", periodStatus);
            else if (S(e, "PeriodStart").Length >= 10 && S(e, "PeriodEnd").Length >= 10
                     && (string.CompareOrdinal(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), S(e, "PeriodStart")[..10]) < 0
                         || string.CompareOrdinal(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), S(e, "PeriodEnd")[..10]) > 0))
                Add(e, "Error", "PeriodMismatch",
                    S(e, "PeriodStart")[..10] + " .. " + S(e, "PeriodEnd")[..10]);

            var currency = S(e, "Currency");
            var baseCurrency = S(e, "BaseCurrency");
            var rate = D(e, "Rate");
            if (currency.Length > 0 && baseCurrency.Length > 0
                && string.Equals(currency, baseCurrency, StringComparison.OrdinalIgnoreCase))
            {
                if (Math.Abs(rate - 1m) > 0.0000001m)
                    Add(e, "Error", "BaseRateNotOne", rate.ToString("N6", CultureInfo.InvariantCulture));
            }
            else if (currency.Length > 0)
            {
                if (Math.Abs(rate - 1m) <= 0.0000001m)
                    Add(e, "Warning", "FxRateOne", currency);
                var dateKey = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var eff = bulletin.TryGetValue(currency, out var list)
                    ? list.LastOrDefault(x => string.CompareOrdinal(x.Date, dateKey) <= 0)
                    : default;
                if (eff.Rate <= 0)
                    Add(e, "Info", "FxNoBulletin", currency);
                else
                {
                    var deviation = Math.Abs(rate - eff.Rate) * 100m / eff.Rate;
                    if (deviation > fxThresholdPct)
                        Add(e, "Warning", "FxDeviation",
                            eff.Date, bulletin: eff.Rate, deviation: deviation);
                }
            }

            if (linesByEntry.TryGetValue(id, out var entryLines))
            {
                foreach (var l in entryLines)
                {
                    var account = (S(l, "AccountCode") + " " + S(l, "AccountName")).Trim();
                    var bad = S(l, "AccountBad");
                    if (bad.Length > 0)
                        Add(e, "Error", "BadAccount", bad, account);
                    var debit = D(l, "Debit");
                    var credit = D(l, "Credit");
                    if (debit == 0m && credit == 0m)
                        Add(e, "Warning", "ZeroLine", string.Empty, account);
                    if (debit > 0m && credit > 0m)
                        Add(e, "Error", "BothSides", string.Empty, account);
                    if (debit < 0m || credit < 0m)
                        Add(e, "Error", "NegativeLine", string.Empty, account);
                    var lineRate = D(l, "Rate");
                    if (l.GetValueOrDefault("BaseDebit") is not null
                        && Math.Abs(D(l, "BaseDebit") - debit * lineRate) > 0.01m)
                        Add(e, "Error", "BaseMismatch",
                            D(l, "BaseDebit").ToString("N2", CultureInfo.InvariantCulture)
                            + " <> " + (debit * lineRate).ToString("N2", CultureInfo.InvariantCulture),
                            account);
                    if (l.GetValueOrDefault("BaseCredit") is not null
                        && Math.Abs(D(l, "BaseCredit") - credit * lineRate) > 0.01m)
                        Add(e, "Error", "BaseMismatch",
                            D(l, "BaseCredit").ToString("N2", CultureInfo.InvariantCulture)
                            + " <> " + (credit * lineRate).ToString("N2", CultureInfo.InvariantCulture),
                            account);
                }
            }
        }

        // Numbering: duplicates, gaps and date order per series
        // (prefix before the trailing number of the document number).
        static (string Series, long Number)? ParseNumber(string docNo)
        {
            var i = docNo.Length;
            while (i > 0 && char.IsDigit(docNo[i - 1]))
                i--;
            if (i == docNo.Length
                || !long.TryParse(docNo[i..], out var number))
                return null;
            return (docNo[..i], number);
        }
        foreach (var dup in entries
                     .Where(e => S(e, "DocNo").Trim().Length > 0)
                     .GroupBy(e => S(e, "DocNo"), StringComparer.OrdinalIgnoreCase)
                     .Where(g => g.Count() > 1))
            foreach (var e in dup)
                Add(e, "Error", "DuplicateNumber",
                    dup.Count().ToString(CultureInfo.InvariantCulture));
        var numbered = entries
            .Select(e => (Entry: e, Parsed: ParseNumber(S(e, "DocNo").Trim())))
            .Where(x => x.Parsed is not null)
            .Select(x => (x.Entry, x.Parsed!.Value.Series, x.Parsed!.Value.Number))
            .ToList();
        foreach (var series in numbered.GroupBy(x => x.Series, StringComparer.OrdinalIgnoreCase))
        {
            var numbers = series.Select(x => x.Number).Distinct().OrderBy(n => n).ToList();
            if (numbers.Count > 1)
            {
                var missing = new List<long>();
                var present = numbers.ToHashSet();
                for (var n = numbers[0]; n <= numbers[^1] && missing.Count <= 500; n++)
                    if (!present.Contains(n))
                        missing.Add(n);
                if (missing.Count > 0)
                {
                    var first = series.OrderBy(x => x.Number).First().Entry;
                    Add(first, "Warning", "NumberGap",
                        series.Key + string.Join(", ", missing.Take(20).Select(n =>
                            n.ToString(CultureInfo.InvariantCulture)))
                        + (missing.Count > 20
                            ? " +" + (missing.Count - 20).ToString(CultureInfo.InvariantCulture)
                            : string.Empty));
                }
            }
            var byNumber = series.OrderBy(x => x.Number).ToList();
            for (var i = 1; i < byNumber.Count; i++)
                if (Dt(byNumber[i].Entry, "EntryDate") < Dt(byNumber[i - 1].Entry, "EntryDate"))
                    Add(byNumber[i].Entry, "Info", "NumberOutOfOrder",
                        S(byNumber[i - 1].Entry, "DocNo"));
        }
        foreach (var dup in entries
                     .Where(e => S(e, "Description").Trim().Length > 0 && D(e, "Debit") > 0m)
                     .GroupBy(e => Dt(e, "EntryDate").ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                                   + "|" + S(e, "Description").Trim().ToLowerInvariant()
                                   + "|" + D(e, "Debit").ToString("N2", CultureInfo.InvariantCulture)
                                   + "|" + S(e, "SourceKind"))
                     .Where(g => g.Count() > 1))
            foreach (var e in dup)
                Add(e, "Info", "DuplicateSuspect",
                    dup.Count().ToString(CultureInfo.InvariantCulture));

        return issues
            .OrderBy(r => S(r, "Severity") switch { "Error" => 0, "Warning" => 1, _ => 2 })
            .ThenBy(r => Dt(r, "EntryDate"))
            .ThenBy(r => S(r, "DocNo"), StringComparer.OrdinalIgnoreCase)
            .Cast<IReadOnlyDictionary<string, object?>>()
            .ToList();
    }

    /// <summary>Shortage lines: free quantity (available minus
    /// reserved, never counting reserved stock) against the
    /// item's effective reorder level max(min, reorder point,
    /// safety stock) — the ReplenishEval rule planning also uses.
    /// With no warehouse chosen the quantity aggregates ALL
    /// warehouses into one row per item: the level is
    /// company-wide, so one row per warehouse double-counted the
    /// needed quantity. A chosen warehouse compares that warehouse
    /// alone (Al-Ameen exceeded-limit report warehouse filter).
    /// Items with a level but no balance row are included.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ShortagesAsync(
        string? warehouse, string? itemSearch, string? classCode, CancellationToken ct,
        DateTime? from = null, DateTime? to = null,
        IReadOnlyCollection<string>? sources = null)
    {
        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var pg = DatabaseRuntime.IsPostgreSql();
        var greatest = pg ? "GREATEST" : "MAX";
        var stocked = StockedOnly();
        // Man 2026-12-26 sources beside the dates: sales,
        // purchases, sales/purchase returns, stock in/out and
        // opening invoice gate the period QtyIn/QtyOut columns
        // only. The on-hand balance always counts EVERY
        // movement — excluding a source from the balance would
        // invent shortages that do not exist. Codes come from
        // a fixed whitelist, never from user text.
        var sourceCodes = ShortageSourceCodes
            .Where(code => sources is null || sources.Contains(code))
            .ToList();
        var sourceGate = sources is null
            ? string.Empty
            : " AND sm.movement_type IN (" +
              (sourceCodes.Count == 0
                  ? "''"
                  : string.Join(", ", sourceCodes.Select(c => $"'{c}'"))) +
              ")";
        // Owner redesign 2026-12-18: filter by ONE item, by
        // CLASS (صنف, never items group), warehouse, and a date
        // range. On hand is the movement balance as of the To
        // date; a item with no movements yet falls back to
        // its card quantity (the old balances-only read showed
        // 0 / no data for card-only stock). QtyIn/QtyOut are the
        // period movement inside From..To.
        var sql = $"""
            SELECT $wh AS Warehouse,
                   m.code AS ItemCode,
                   COALESCE(NULLIF(m.name,''), NULLIF(m.short_name,''), m.code) AS ItemName,
                   COALESCE(NULLIF(g.group_name,''), m.class_code, '') AS ClassName,
                   COALESCE(NULLIF(m.default_unit,''), m.unit1, '') AS Unit,
                   COALESCE(mv.balance, m.qty_on_hand, 0) AS AvailableQty,
                   COALESCE(mv.qty_in, 0) AS QtyIn,
                   COALESCE(mv.qty_out, 0) AS QtyOut,
                   COALESCE(m.min_qty, 0) AS MinQty,
                   COALESCE(m.max_qty, 0) AS MaxQty,
                   COALESCE(m.reorder_qty, 0) AS ReorderPoint,
                   COALESCE(m.safety_stock, 0) AS SafetyStock,
                   COALESCE(m.economic_order_qty, 0) AS EconomicOrderQty,
                   COALESCE(m.lot_size, 0) AS LotSize,
                   COALESCE(m.order_multiple, 0) AS OrderMultiple,
                   {greatest}(COALESCE(m.min_qty, 0), COALESCE(m.reorder_qty, 0),
                              COALESCE(m.safety_stock, 0)) AS EffectiveLevel,
                   COALESCE(m.avg_cost, m.cost, 0) AS AvgCost
            FROM items m
            LEFT JOIN item_groups g
              ON g.company_id = m.company_id AND g.group_code = m.class_code
             AND g.kind = 'class'
            LEFT JOIN (
                SELECT sm.company_id, sm.item_id,
                       SUM(CASE WHEN sm.movement_date < $toEx
                                THEN sm.qty_in - sm.qty_out ELSE 0 END) AS balance,
                       SUM(CASE WHEN sm.movement_date >= $from AND sm.movement_date < $toEx{sourceGate}
                                THEN sm.qty_in ELSE 0 END) AS qty_in,
                       SUM(CASE WHEN sm.movement_date >= $from AND sm.movement_date < $toEx{sourceGate}
                                THEN sm.qty_out ELSE 0 END) AS qty_out
                FROM item_stock_movements sm
                LEFT JOIN warehouses w
                  ON w.company_id = sm.company_id AND w.warehouse_id = sm.warehouse_id
                WHERE CAST(sm.is_deleted AS TEXT) IN ('0', 'false')
                  AND ($wh = '' OR CAST(COALESCE(w.warehouse_code, '') AS TEXT) = $wh)
                GROUP BY sm.company_id, sm.item_id
            ) mv ON mv.company_id = m.company_id AND mv.item_id = m.item_id
            WHERE m.company_id = $company AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
              AND {stocked}
              AND COALESCE(mv.balance, m.qty_on_hand, 0) <= {greatest}(
                    COALESCE(m.min_qty, 0), COALESCE(m.reorder_qty, 0),
                    COALESCE(m.safety_stock, 0))
              AND ($mat = '' OR LOWER(COALESCE(m.code, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.name, '')) LIKE '%' || LOWER($mat) || '%')
              AND ($class = '' OR COALESCE(m.class_code, '') = $class)
            ORDER BY ItemCode;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$wh", warehouse ?? string.Empty),
            ("$mat", itemSearch ?? string.Empty),
            ("$class", classCode ?? string.Empty),
            ("$from", DateStart(from ?? new DateTime(AppClock.Today.Year, 1, 1))),
            ("$toEx", DateEndExclusive(to ?? AppClock.Today)));
    }

    /// <summary>Item search / item list (owner 2026-12-18):
    /// the window opens EMPTY and loads only on an explicit
    /// request — one item, the items of one class (صنف,
    /// kind='class', never items group), or all items of one
    /// warehouse. An all-empty request returns no rows WITHOUT
    /// querying, so opening or refreshing the window can never
    /// pull the whole catalogue (the freeze the owner hit: every
    /// item, ~140 columns, plus analysis recompute, on open).
    /// The projection is the seven displayed columns only and the
    /// filtering happens in SQL, never by loading all items
    /// into memory. Service items are sellable/purchasable so
    /// item/class requests include them; a warehouse request
    /// reaches a item through a stock balance there, or its
    /// default warehouse only when stocked — a service item
    /// is never warehouse stock. No items-group field or column
    /// (owner 2026-12-18: not essential here) — the class
    /// column is the classification shown.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemSearchAsync(
        string? itemSearch, string? classSearch, string? warehouseSearch,
        CancellationToken ct)
    {
        var matTokens = SrchTok.Tokens(itemSearch);
        var clsTokens = SrchTok.Tokens(classSearch);
        var whTokens = SrchTok.Tokens(warehouseSearch);
        if (matTokens.Count == 0 && clsTokens.Count == 0 && whTokens.Count == 0)
            return Array.Empty<IReadOnlyDictionary<string, object?>>();

        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        string NotDeleted(string alias)
            => $"CAST({alias}.is_deleted AS TEXT) IN ('0', 'false')";
        // Multi-part search: every typed part must match some
        // column, in any order, Arabic-Indic digits folded to
        // Western ("عما ١٦٠ ٣٠" finds the 160*30 item).
        var args = new List<(string, object?)> { ("$company", Company) };
        string TokenPredicate(IReadOnlyList<string> tokens, string prefix,
            params string[] columns)
        {
            if (tokens.Count == 0)
                return "1 = 1";
            var groups = new List<string>();
            for (var i = 0; i < tokens.Count; i++)
            {
                args.Add(($"${prefix}{i}", EscapeLike(tokens[i])));
                groups.Add("(" + string.Join(" OR ", columns.Select(column =>
                    $"LOWER(COALESCE({column}, '')) LIKE '%' || ${prefix}{i} || '%' ESCAPE '\\'")) + ")");
            }
            return string.Join(" AND ", groups);
        }
        var matPredicate = TokenPredicate(matTokens, "mat",
            "m.code", "m.name", "m.short_name", "m.search_name",
            "m.alt_code", "m.gtin", "m.unit1_barcode");
        var clsPredicate = TokenPredicate(clsTokens, "cls",
            "m.class_code", "c.group_name", "c.group_name_en");
        var whPredicate = TokenPredicate(whTokens, "wh",
            "CAST(w.warehouse_code AS TEXT)", "w.warehouse_name_ar",
            "w.warehouse_name_en");
        args.Add(("$matExact", matTokens.Count == 1 ? matTokens[0] : string.Empty));
        args.Add(("$matPrefix", matTokens.Count > 0 ? EscapeLike(matTokens[0]) : string.Empty));
        var whExists = whTokens.Count == 0 ? "1 = 1" :
            "EXISTS (SELECT 1 FROM warehouses w WHERE w.company_id = m.company_id AND "
            + NotDeleted("w") + " AND (" + whPredicate + ") AND (EXISTS ("
            + "SELECT 1 FROM item_stock_balances b WHERE b.company_id = m.company_id "
            + "AND b.item_id = m.item_id AND b.warehouse_id = w.warehouse_id AND "
            + NotDeleted("b") + ") OR (COALESCE(m.default_warehouse, '') "
            + "= CAST(COALESCE(w.warehouse_code, '') AS TEXT) AND "
            + StockedOnly() + ")))";
        var sql = $"""
            SELECT COALESCE(m.code, '') AS Code,
                   COALESCE(NULLIF(m.name, ''), NULLIF(m.short_name, ''), m.code, '') AS Name,
                   COALESCE(NULLIF(c.group_name, ''), m.class_code, '') AS ClassName,
                   COALESCE(NULLIF(m.default_unit, ''), m.unit1, '') AS Unit,
                   COALESCE(NULLIF(m.unit1_barcode, ''), m.gtin, '') AS Barcode,
                   COALESCE(m.price_list, 0) AS Price
            FROM items m
            LEFT JOIN item_groups c
              ON c.company_id = m.company_id AND c.group_code = m.class_code
             AND c.kind = 'class' AND {NotDeleted("c")}
            WHERE m.company_id = $company AND {NotDeleted("m")}
              AND ({matPredicate})
              AND ({clsPredicate})
              AND ({whExists})
            ORDER BY CASE WHEN $matExact <> '' AND LOWER(COALESCE(m.code, '')) = $matExact THEN 0
                          WHEN $matPrefix <> '' AND LOWER(COALESCE(m.name, '')) LIKE $matPrefix || '%' ESCAPE '\' THEN 1
                          ELSE 2 END,
                     Code;
            """;
        return await QueryAsync(sql, ct, args.ToArray());
    }

    /// <summary>Escapes LIKE wildcards in typed search text so a
    /// literal % or _ in a code/name searches literally (paired
    /// with ESCAPE '\' in the query).</summary>
    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
                .Replace("%", "\\%", StringComparison.Ordinal)
                .Replace("_", "\\_", StringComparison.Ordinal);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> StockBalancesAsync(
        string? warehouseId,
        string? itemSearch,
        string? groupCode,
        string? stockStatus,
        CancellationToken ct)
    {
        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var sql = """
            SELECT COALESCE(w.warehouse_code, CAST(s.warehouse_id AS TEXT)) AS Warehouse,
                   COALESCE(m.code, CAST(s.item_id AS TEXT)) AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COALESCE(m.name, '') AS ItemNameEn,
                   COALESCE(m.default_unit, '') AS Unit,
                   COALESCE(s.available_qty, 0) - COALESCE(s.reserved_qty, 0) AS Qty,
                   COALESCE(s.reserved_qty, 0) AS Reserved,
                   COALESCE(s.available_qty, 0) AS OnHand,
                   COALESCE(m.min_qty, 0) AS MinQty,
                   COALESCE(s.average_cost, 0) AS AvgCost,
                   CASE WHEN COALESCE(s.stock_value, 0) <> 0 THEN s.stock_value
                        ELSE COALESCE(s.available_qty, 0) * COALESCE(s.average_cost, 0) END AS Value
            FROM item_stock_balances s
            LEFT JOIN warehouses w
              ON w.company_id = s.company_id AND w.warehouse_id = s.warehouse_id
            LEFT JOIN items m
              ON m.company_id = s.company_id AND m.item_id = s.item_id
            WHERE s.company_id = $company AND CAST(s.is_deleted AS TEXT) IN ('0', 'false')
              AND ($mat = '' OR LOWER(COALESCE(m.code, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.name, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.name, '')) LIKE '%' || LOWER($mat) || '%')
              AND ($group = '' OR COALESCE(m.group_code, '') = $group
                   OR EXISTS (SELECT 1 FROM item_group_items gi
                              INNER JOIN item_groups g
                                ON g.company_id = gi.company_id AND g.group_id = gi.group_id
                               AND g.kind = 'itemsGroup' AND COALESCE(g.is_deleted, 0) = 0
                              WHERE gi.company_id = s.company_id
                                AND gi.item_id = s.item_id
                                AND g.group_code = $group))
              AND (
                    $state = ''
                    OR ($state = 'IN_STOCK' AND COALESCE(s.available_qty, 0) > 0)
                    OR ($state = 'OUT_OF_STOCK' AND COALESCE(s.available_qty, 0) = 0)
                    OR ($state = 'NEGATIVE' AND COALESCE(s.available_qty, 0) < 0)
                    OR ($state = 'REORDER'
                        AND (COALESCE(m.min_qty, 0) > 0 OR COALESCE(m.reorder_qty, 0) > 0
                             OR COALESCE(m.safety_stock, 0) > 0)
                        AND COALESCE(s.available_qty, 0) - COALESCE(s.reserved_qty, 0)
                            <= CASE WHEN COALESCE(m.safety_stock, 0) >
                                         (CASE WHEN COALESCE(m.reorder_qty, 0) > COALESCE(m.min_qty, 0)
                                               THEN COALESCE(m.reorder_qty, 0) ELSE COALESCE(m.min_qty, 0) END)
                                    THEN COALESCE(m.safety_stock, 0)
                                    ELSE (CASE WHEN COALESCE(m.reorder_qty, 0) > COALESCE(m.min_qty, 0)
                                               THEN COALESCE(m.reorder_qty, 0) ELSE COALESCE(m.min_qty, 0) END) END)
                  )
            """;
        if (DatabaseRuntime.IsPostgreSql())
            sql = sql.Replace("CAST(s.is_deleted AS TEXT) IN ('0', 'false')", "s.is_deleted = FALSE", StringComparison.Ordinal);
        // Step 6: a STOCK report excludes service and non-stocked
        // items (sweep finding — they inflated the stock value),
        // and deleted items' leftover balances.
        sql += $" AND {StockedOnly()} AND {ItemNotDeleted()}";
        if (!string.IsNullOrWhiteSpace(warehouseId))
            sql += " AND CAST(s.warehouse_id AS TEXT) = $wh";
        sql += " ORDER BY Warehouse, ItemCode;";

        var args = new List<(string Name, object? Value)>
        {
            ("$company", Company),
            ("$mat", itemSearch ?? string.Empty),
            ("$group", groupCode ?? string.Empty),
            ("$state", stockStatus ?? string.Empty)
        };
        if (!string.IsNullOrWhiteSpace(warehouseId))
            args.Add(("$wh", warehouseId));
        return await QueryAsync(sql, ct, args.ToArray());
    }

    /// <summary>Item Movement query options (owner 2026-12-18).
    /// Types null = ALL operation types (the default); an empty set
    /// means the user unchecked every operation family and honestly
    /// yields no rows. Limit caps rows AFTER the running balance is
    /// computed, so a capped page never shows a wrong balance.</summary>
    public sealed record MatMoveQuery(
        string? ItemSearch,
        string? WarehouseId,
        IReadOnlyCollection<string>? Types,
        string? DocumentNo,
        DateTime From,
        DateTime To,
        string? ClassCode = null,
        string? CostCenter = null,
        string? User = null,
        string? Party = null,
        int Limit = 5000);


    /// <summary>
    /// Warehouse Inventory (جرد المستودعات, owner 2026-12-18): one
    /// row per warehouse x stocked item with the rich top
    /// filters of <see cref="WhInvFlt"/>. Balances are the current
    /// book balances; the date range is the sales period behind
    /// QtySold / sold value / ABC / days cover. Service and
    /// non-stock items never appear (StockedOnly). Class
    /// (صنف, kind='class' / class_code) and items group
    /// (kind='itemsGroup' / group_code + membership) are distinct
    /// filters and never conflated. A chosen unit keeps only
    /// items that have that unit among their UNLIMITED units
    /// (units_json authoritative, legacy unit1..unit5 fallback) and
    /// converts quantities by its equivalent (المعادل: qty /
    /// equivalent, unit price x equivalent, value unchanged).
    /// Ranking orders in SQL; quantity/price/unit post-filters run
    /// in memory after conversion, so the SQL page limit applies
    /// only when no post-filter is active.
    /// </summary>
    public static async Task<WhInvPage> WarehouseInventoryAsync(
        WhInvFlt flt, DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var order = flt.Ranking switch
        {
            "MOST_QTY" => "QtySold DESC, Value DESC",
            "MOST_VALUE" => "SoldValue DESC, QtySold DESC",
            "LEAST_QTY" => "QtySold ASC, Value DESC",
            "STAGNANT" => "Value DESC",
            _ => "Warehouse, ItemCode"
        };
        var stagnant = flt.Ranking == "STAGNANT"
            ? " AND QtySold <= 0 AND OnHand > 0"
            : string.Empty;
        var sql = $$"""
            SELECT * FROM (
            SELECT s.item_id AS ItemId,
                   CAST(s.warehouse_id AS TEXT) AS WarehouseId,
                   COALESCE(w.warehouse_code, CAST(s.warehouse_id AS TEXT)) AS Warehouse,
                   COALESCE(w.warehouse_name_ar, '') AS WarehouseName,
                   COALESCE(w.warehouse_name_en, '') AS WarehouseNameEn,
                   COALESCE(m.code, CAST(s.item_id AS TEXT)) AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COALESCE(m.class_code, '') AS ClassCode,
                   COALESCE(cg.group_name, '') AS ClassName,
                   COALESCE(cg.group_name_en, '') AS ClassNameEn,
                   COALESCE(m.group_code, '') AS GroupCode,
                   COALESCE(ig.group_name, '') AS GroupName,
                   COALESCE(ig.group_name_en, '') AS GroupNameEn,
                   COALESCE(NULLIF(m.default_unit, ''), m.unit1, '') AS Unit,
                   COALESCE(s.available_qty, 0) AS OnHand,
                   COALESCE(s.reserved_qty, 0) AS Reserved,
                   COALESCE(s.available_qty, 0) - COALESCE(s.reserved_qty, 0) AS Qty,
                   COALESCE(m.min_qty, 0) AS MinQty,
                   COALESCE(m.reorder_qty, 0) AS ReorderQty,
                   COALESCE(m.max_qty, 0) AS MaxQty,
                   COALESCE(s.average_cost, m.avg_cost, m.cost, 0) AS AvgCost,
                   CASE WHEN COALESCE(s.stock_value, 0) <> 0 THEN s.stock_value
                        ELSE COALESCE(s.available_qty, 0)
                             * COALESCE(s.average_cost, m.avg_cost, m.cost, 0) END AS Value,
                   COALESCE(m.price_list, 0) AS SalePrice,
                   COALESCE(sold.QtySold, 0) AS QtySold,
                   COALESCE(sold.QtySold, 0)
                       * COALESCE(m.price_list, 0) AS SoldValue,
                   COALESCE(sold.SoldCost, 0) AS SoldCost,
                   sold.LastSale AS LastSale,
                   lastmv.LastMovement AS LastMovement,
                   COALESCE(NULLIF(m.gtin, ''), m.unit1_barcode, '') AS Barcode,
                   COALESCE(m.brand, '') AS Brand,
                   COALESCE(m.shelf_bin, '') AS ShelfBin,
                   COALESCE(m.units_json, '') AS UnitsJson,
                   COALESCE(m.unit1, '') AS Unit1, COALESCE(m.unit1_factor, 0) AS Unit1Factor,
                   COALESCE(m.unit1_barcode, '') AS Unit1Barcode,
                   COALESCE(m.unit2, '') AS Unit2, COALESCE(m.unit2_factor, 0) AS Unit2Factor,
                   COALESCE(m.unit2_barcode, '') AS Unit2Barcode,
                   COALESCE(m.unit3, '') AS Unit3, COALESCE(m.unit3_factor, 0) AS Unit3Factor,
                   COALESCE(m.unit3_barcode, '') AS Unit3Barcode,
                   COALESCE(m.unit4, '') AS Unit4, COALESCE(m.unit4_factor, 0) AS Unit4Factor,
                   COALESCE(m.unit4_barcode, '') AS Unit4Barcode,
                   COALESCE(m.unit5, '') AS Unit5, COALESCE(m.unit5_factor, 0) AS Unit5Factor,
                   COALESCE(m.unit5_barcode, '') AS Unit5Barcode,
                   CASE WHEN COALESCE(SUM(COALESCE(sold.SoldCost, 0)) OVER (), 0) > 0
                        THEN SUM(COALESCE(sold.SoldCost, 0)) OVER (
                                 ORDER BY COALESCE(sold.SoldCost, 0) DESC
                                 ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW)
                             / SUM(COALESCE(sold.SoldCost, 0)) OVER ()
                        ELSE 1 END AS SoldShare
            FROM item_stock_balances s
            LEFT JOIN warehouses w
              ON w.company_id = s.company_id AND w.warehouse_id = s.warehouse_id
            LEFT JOIN items m
              ON m.company_id = s.company_id AND m.item_id = s.item_id
            LEFT JOIN item_groups cg
              ON cg.company_id = m.company_id AND cg.kind = 'class'
             AND cg.group_code = m.class_code
             AND CAST(cg.is_deleted AS TEXT) IN ('0', 'false')
            LEFT JOIN item_groups ig
              ON ig.company_id = m.company_id AND ig.kind = 'itemsGroup'
             AND ig.group_code = m.group_code
             AND CAST(ig.is_deleted AS TEXT) IN ('0', 'false')
            LEFT JOIN (
                SELECT mv.item_id, mv.warehouse_id,
                       SUM(COALESCE(mv.qty_out, 0) - COALESCE(mv.qty_in, 0)) AS QtySold,
                       -SUM(COALESCE(mv.cost_amount,
                           (COALESCE(mv.qty_in, 0) - COALESCE(mv.qty_out, 0))
                           * COALESCE(mv.unit_cost, 0))) AS SoldCost,
                       MAX(mv.movement_date) AS LastSale
                FROM item_stock_movements mv
                WHERE mv.company_id = $company
                  AND CAST(mv.is_deleted AS TEXT) IN ('0', 'false')
                  AND mv.movement_type IN ('SAL', 'POS', 'SRT')
                  AND mv.movement_date >= $from AND mv.movement_date < $toEx
                GROUP BY mv.item_id, mv.warehouse_id
            ) sold ON sold.item_id = s.item_id
                  AND sold.warehouse_id = s.warehouse_id
            LEFT JOIN (
                SELECT mv.item_id, mv.warehouse_id,
                       MAX(mv.movement_date) AS LastMovement
                FROM item_stock_movements mv
                WHERE mv.company_id = $company
                  AND CAST(mv.is_deleted AS TEXT) IN ('0', 'false')
                GROUP BY mv.item_id, mv.warehouse_id
            ) lastmv ON lastmv.item_id = s.item_id
                    AND lastmv.warehouse_id = s.warehouse_id
            WHERE s.company_id = $company AND CAST(s.is_deleted AS TEXT) IN ('0', 'false')
              AND {{StockedOnly()}} AND {{ItemNotDeleted()}}
              AND ($wh = '' OR CAST(s.warehouse_id AS TEXT) = $wh)
              AND ($mat = '' OR LOWER(COALESCE(m.code, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.name, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.gtin, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.brand, '')) LIKE '%' || LOWER($mat) || '%')
              AND ($class = '' OR COALESCE(m.class_code, '') = $class
                   OR EXISTS (SELECT 1 FROM item_group_items gi
                              INNER JOIN item_groups g
                                ON g.company_id = gi.company_id AND g.group_id = gi.group_id
                               AND g.kind = 'class' AND COALESCE(g.is_deleted, 0) = 0
                              WHERE gi.company_id = s.company_id
                                AND gi.item_id = s.item_id
                                AND g.group_code = $class))
              AND ($group = '' OR COALESCE(m.group_code, '') = $group
                   OR EXISTS (SELECT 1 FROM item_group_items gi
                              INNER JOIN item_groups g
                                ON g.company_id = gi.company_id AND g.group_id = gi.group_id
                               AND g.kind = 'itemsGroup' AND COALESCE(g.is_deleted, 0) = 0
                              WHERE gi.company_id = s.company_id
                                AND gi.item_id = s.item_id
                                AND g.group_code = $group))
              AND ($state = ''
                   OR ($state = 'IN_STOCK' AND COALESCE(s.available_qty, 0) > 0)
                   OR ($state = 'OUT_OF_STOCK' AND COALESCE(s.available_qty, 0) = 0)
                   OR ($state = 'NEGATIVE' AND COALESCE(s.available_qty, 0) < 0)
                   OR ($state = 'REORDER'
                       AND (COALESCE(m.min_qty, 0) > 0 OR COALESCE(m.reorder_qty, 0) > 0
                            OR COALESCE(m.safety_stock, 0) > 0)
                       AND COALESCE(s.available_qty, 0) - COALESCE(s.reserved_qty, 0)
                           <= CASE WHEN COALESCE(m.safety_stock, 0) >
                                        (CASE WHEN COALESCE(m.reorder_qty, 0) > COALESCE(m.min_qty, 0)
                                              THEN COALESCE(m.reorder_qty, 0)
                                              ELSE COALESCE(m.min_qty, 0) END)
                                   THEN COALESCE(m.safety_stock, 0)
                                   ELSE (CASE WHEN COALESCE(m.reorder_qty, 0) > COALESCE(m.min_qty, 0)
                                              THEN COALESCE(m.reorder_qty, 0)
                                              ELSE COALESCE(m.min_qty, 0) END) END))
            ) inv
            WHERE 1 = 1{{stagnant}}
            ORDER BY {{order}}
            """;
        var postFilter = !string.IsNullOrWhiteSpace(flt.Unit)
            || flt.QtyFrom is not null || flt.QtyTo is not null
            || flt.PriceFrom is not null || flt.PriceTo is not null;
        var limit = flt.Top > 0
            ? (flt.Limit > 0 ? Math.Min(flt.Top, flt.Limit) : flt.Top)
            : flt.Limit;
        var args = new List<(string Name, object? Value)>
        {
            ("$company", Company),
            ("$wh", flt.Warehouse?.Trim() ?? string.Empty),
            ("$mat", flt.Item?.Trim() ?? string.Empty),
            ("$class", flt.Class?.Trim() ?? string.Empty),
            ("$group", flt.ItemsGroup?.Trim() ?? string.Empty),
            ("$state", flt.State?.Trim() ?? string.Empty),
            ("$from", DateStart(from)),
            ("$toEx", DateEndExclusive(to))
        };
        if (!postFilter && limit > 0)
        {
            sql += " LIMIT $limitPlus";
            args.Add(("$limitPlus", limit + 1));
        }
        var raw = await QueryAsync(sql, ct, args.ToArray());
        var days = Math.Max(1, (to.Date - from.Date).Days + 1);
        var rows = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var r in raw)
        {
            ct.ThrowIfCancellationRequested();
            if (ConvertWhInvRow(r, flt, days) is { } row)
                rows.Add(row);
        }
        var truncated = limit > 0 && rows.Count > limit;
        if (truncated)
            rows = rows.Take(limit).ToList();
        return new WhInvPage(rows, truncated);
    }

    /// <summary>Unit conversion + quantity/price post-filters for
    /// one Warehouse Inventory row; null = filtered out.</summary>
    private static Dictionary<string, object?>? ConvertWhInvRow(
        IReadOnlyDictionary<string, object?> r, WhInvFlt flt, int periodDays)
    {
        decimal Dec(string key) => r.TryGetValue(key, out var v) && v is not null
            ? Convert.ToDecimal(v, CultureInfo.InvariantCulture) : 0m;
        string Str(string key) => r.TryGetValue(key, out var v)
            ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? string.Empty
            : string.Empty;

        var units = ParseWhInvUnits(r);
        var equivalent = 1m;
        var unitName = Str("Unit");
        var barcode = Str("Barcode");
        var salePrice = Dec("SalePrice");
        if (!string.IsNullOrWhiteSpace(flt.Unit))
        {
            var match = units.FirstOrDefault(u =>
                string.Equals(u.Name, flt.Unit.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match is null || match.Equivalent <= 0)
                return null;
            equivalent = match.Equivalent;
            unitName = match.Name;
            if (!string.IsNullOrWhiteSpace(match.Barcode))
                barcode = match.Barcode;
            salePrice = match.PriceSale > 0 ? match.PriceSale : salePrice * equivalent;
        }
        var onHand = Dec("OnHand") / equivalent;
        var available = Dec("Qty") / equivalent;
        var avgCost = Dec("AvgCost") * equivalent;
        var value = Dec("Value");
        var qtySold = Dec("QtySold") / equivalent;

        if (flt.QtyFrom is { } qtyFrom && available < qtyFrom) return null;
        if (flt.QtyTo is { } qtyTo && available > qtyTo) return null;
        var price = flt.PriceBasis switch
        {
            "COST" => avgCost,
            "VALUE" => value,
            _ => salePrice
        };
        if (flt.PriceFrom is { } priceFrom && price < priceFrom) return null;
        if (flt.PriceTo is { } priceTo && price > priceTo) return null;

        var share = Dec("SoldShare");
        var status = onHand < 0 ? "NEGATIVE"
            : onHand == 0 ? "OUT_OF_STOCK"
            : (Dec("MinQty") > 0 || Dec("ReorderQty") > 0) &&
              available <= Math.Max(Dec("MinQty"), Dec("ReorderQty")) / equivalent
                ? "REORDER" : "IN_STOCK";
        return new Dictionary<string, object?>
        {
            ["ItemId"] = r.GetValueOrDefault("ItemId"),
            ["WarehouseId"] = Str("WarehouseId"),
            ["Warehouse"] = Str("Warehouse"),
            ["WarehouseName"] = Str("WarehouseName"),
            ["WarehouseNameEn"] = Str("WarehouseNameEn"),
            ["ItemCode"] = Str("ItemCode"),
            ["ItemName"] = Str("ItemName"),
            ["ClassCode"] = Str("ClassCode"),
            ["ClassName"] = Str("ClassName"),
            ["ClassNameEn"] = Str("ClassNameEn"),
            ["GroupCode"] = Str("GroupCode"),
            ["GroupName"] = Str("GroupName"),
            ["GroupNameEn"] = Str("GroupNameEn"),
            ["Unit"] = unitName,
            ["Equivalent"] = equivalent,
            ["UnitsCount"] = units.Count,
            ["OnHand"] = onHand,
            ["Reserved"] = Dec("Reserved") / equivalent,
            ["Qty"] = available,
            ["MinQty"] = Dec("MinQty") / equivalent,
            ["ReorderQty"] = Dec("ReorderQty") / equivalent,
            ["MaxQty"] = Dec("MaxQty") / equivalent,
            ["AvgCost"] = avgCost,
            ["Value"] = value,
            ["SalePrice"] = salePrice,
            ["SaleValue"] = onHand * salePrice,
            ["QtySold"] = qtySold,
            ["SoldValue"] = qtySold * salePrice,
            ["LastSale"] = r.GetValueOrDefault("LastSale"),
            ["LastMovement"] = r.GetValueOrDefault("LastMovement"),
            ["DaysCover"] = qtySold > 0
                ? Math.Round(onHand / (qtySold / periodDays), 1) : null,
            ["Abc"] = Dec("SoldCost") <= 0 ? "C"
                : share <= 0.80m ? "A" : share <= 0.95m ? "B" : "C",
            ["Barcode"] = barcode,
            ["Brand"] = Str("Brand"),
            ["ShelfBin"] = Str("ShelfBin"),
            ["Status"] = status
        };
    }

    private sealed record WhInvUnit(
        string Name, decimal Equivalent, string Barcode, decimal PriceSale);

    /// <summary>The item's unlimited units: units_json is
    /// authoritative; legacy unit1..unit5 only when no JSON rows.</summary>
    private static List<WhInvUnit> ParseWhInvUnits(
        IReadOnlyDictionary<string, object?> r)
    {
        var units = new List<WhInvUnit>();
        var json = r.TryGetValue("UnitsJson", out var j)
            ? Convert.ToString(j, CultureInfo.InvariantCulture) : null;
        if (!string.IsNullOrWhiteSpace(json))
        {
            try
            {
                using var doc = System.Text.Json.JsonDocument.Parse(json);
                if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        string? Text(string name) =>
                            item.TryGetProperty(name, out var p) &&
                            p.ValueKind == System.Text.Json.JsonValueKind.String
                                ? p.GetString() : null;
                        decimal Num(string name) =>
                            item.TryGetProperty(name, out var p) &&
                            p.ValueKind == System.Text.Json.JsonValueKind.Number &&
                            p.TryGetDecimal(out var d) ? d : 0m;
                        var name = Text("UnitName")?.Trim();
                        if (!string.IsNullOrWhiteSpace(name))
                            units.Add(new WhInvUnit(
                                name, Num("Factor"), Text("Barcode") ?? string.Empty,
                                Num("PriceSale")));
                    }
                }
            }
            catch (System.Text.Json.JsonException exJson)
            {
                AppHost.Errors.Report(
                    ErrorCodes.DatabaseQueryFailed, exJson, "RptQuery.ParseWhInvUnits");
            }
        }
        if (units.Count > 0)
            return units;
        for (var i = 1; i <= 5; i++)
        {
            var name = r.TryGetValue($"Unit{i}", out var n)
                ? Convert.ToString(n, CultureInfo.InvariantCulture)?.Trim() : null;
            if (string.IsNullOrWhiteSpace(name))
                continue;
            var factor = r.TryGetValue($"Unit{i}Factor", out var f) && f is not null
                ? Convert.ToDecimal(f, CultureInfo.InvariantCulture) : 0m;
            var barcode = r.TryGetValue($"Unit{i}Barcode", out var b)
                ? Convert.ToString(b, CultureInfo.InvariantCulture) ?? string.Empty
                : string.Empty;
            units.Add(new WhInvUnit(name, factor, barcode, 0m));
        }
        return units;
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemMovesAsync(
        string? itemSearch,
        string? warehouseId,
        string? movementType,
        string? documentNo,
        DateTime from,
        DateTime to,
        CancellationToken ct)
        => ItemMovesAsync(new MatMoveQuery(
            itemSearch, warehouseId,
            string.IsNullOrWhiteSpace(movementType) ? null : new[] { movementType },
            documentNo, from, to), ct);

    /// <summary>
    /// ALL movements on a item (حركة مادة, owner 2026-12-18):
    /// stock-ledger rows for stocked items (qty/balance in the
    /// FIRST/base unit — postings already applied qty × equivalent)
    /// UNION posted-document lines for service / non-stock items,
    /// which are sellable + purchasable but NEVER stock, so their
    /// Balance is NULL (blank), never invented. Document joins add
    /// party, cost center, user and the transacted unit/price.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemMovesAsync(
        MatMoveQuery query, CancellationToken ct)
    {
        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var pg = DatabaseRuntime.IsPostgreSql();
        var notDeleted = pg ? "FALSE" : "0"; // item_stock_movements: BOOLEAN on PostgreSQL
        var notDeletedInt = "0"; // sales/purchase_documents: INTEGER on both providers
        var serviceOnly = pg
            ? "(m.is_service = TRUE OR m.is_stocked = FALSE OR LOWER(COALESCE(m.item_type, '')) IN ('service', 'nonstock', 'non-stock', 'non_stock'))"
            : "(COALESCE(m.is_service, 0) = 1 OR COALESCE(m.is_stocked, 1) = 0 OR LOWER(COALESCE(m.item_type, '')) IN ('service', 'nonstock', 'non-stock', 'non_stock'))";
        var types = query.Types is null
            ? string.Empty
            : query.Types.Count == 0 ? "__NONE__" : string.Join(",", query.Types);
        var sql = $"""
            WITH ledger AS (
                SELECT sm.stock_movement_id AS SortId,
                       sm.movement_date AS MoveDate,
                       sm.movement_type AS MoveType,
                       COALESCE(sm.document_no, '') AS DocNo,
                       sm.warehouse_id AS WarehouseId,
                       COALESCE(w.warehouse_code, CAST(sm.warehouse_id AS TEXT)) AS Warehouse,
                       COALESCE(w.warehouse_name_ar, '') AS WarehouseName,
                       COALESCE(w.warehouse_name_en, '') AS WarehouseNameEn,
                       COALESCE(m.code, '') AS ItemCode,
                       COALESCE(m.name, '') AS ItemName,
                       COALESCE(m.class_code, '') AS ClassCode,
                       COALESCE(sm.qty_in, 0) AS QtyIn,
                       COALESCE(sm.qty_out, 0) AS QtyOut,
                       COALESCE(sm.unit_cost, 0) AS UnitCost,
                       COALESCE(sm.cost_amount, (COALESCE(sm.qty_in, 0) - COALESCE(sm.qty_out, 0)) * COALESCE(sm.unit_cost, 0)) AS MoveValue,
                       COALESCE(sm.valuation_rate, sm.unit_cost, 0) AS ValuationRate,
                       COALESCE(sm.stock_value_after, 0) AS BalanceValue,
                       COALESCE(sm.note, '') AS Note,
                       COALESCE(sd.doc_id, pd.doc_id) AS DocId,
                       COALESCE(sd.party_name, pd.party_name, '') AS PartyName,
                       COALESCE(sd.cost_center, pd.cost_center, '') AS CostCenter,
                       COALESCE(sd.posted_by, sd.created_by, pd.posted_by, pd.created_by, '') AS UserName,
                       COALESCE(
                           (SELECT l.unit FROM sales_document_lines l
                             WHERE l.doc_id = sd.doc_id AND l.item_id = sm.item_id
                             ORDER BY l.line_no LIMIT 1),
                           (SELECT l.unit FROM purchase_document_lines l
                             WHERE l.doc_id = pd.doc_id AND l.item_id = sm.item_id
                             ORDER BY l.line_no LIMIT 1),
                           NULLIF(m.unit1, ''), COALESCE(m.default_unit, '')) AS Unit,
                       COALESCE(
                           (SELECT l.unit_price FROM sales_document_lines l
                             WHERE l.doc_id = sd.doc_id AND l.item_id = sm.item_id
                             ORDER BY l.line_no LIMIT 1),
                           (SELECT l.unit_price FROM purchase_document_lines l
                             WHERE l.doc_id = pd.doc_id AND l.item_id = sm.item_id
                             ORDER BY l.line_no LIMIT 1),
                           sm.unit_cost, 0) AS UnitPrice,
                       1 AS IsStocked,
                       SUM(COALESCE(sm.qty_in, 0) - COALESCE(sm.qty_out, 0))
                           OVER (
                               PARTITION BY sm.warehouse_id, sm.item_id
                               ORDER BY sm.movement_date, sm.stock_movement_id
                               ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW
                           ) AS Balance
                FROM item_stock_movements sm
                LEFT JOIN warehouses w
                  ON w.company_id = sm.company_id AND w.warehouse_id = sm.warehouse_id
                LEFT JOIN items m
                  ON m.company_id = sm.company_id AND m.item_id = sm.item_id
                LEFT JOIN sales_documents sd
                  ON sd.company_id = sm.company_id AND sd.doc_kind = sm.movement_type
                 AND sd.doc_no = sm.document_no AND sd.is_deleted = {notDeletedInt}
                LEFT JOIN purchase_documents pd
                  ON pd.company_id = sm.company_id AND pd.doc_kind = sm.movement_type
                 AND pd.doc_no = sm.document_no AND pd.is_deleted = {notDeletedInt}
                WHERE sm.company_id = $company AND sm.is_deleted = {notDeleted}
                  AND {StockedOnly()} AND {ItemNotDeleted()}
                UNION ALL
                SELECT l.line_id, d.doc_date, d.doc_kind, d.doc_no,
                       COALESCE(l.warehouse_id, d.warehouse_id),
                       COALESCE(w.warehouse_code, CAST(COALESCE(l.warehouse_id, d.warehouse_id) AS TEXT), ''),
                       COALESCE(w.warehouse_name_ar, ''), COALESCE(w.warehouse_name_en, ''),
                       COALESCE(m.code, l.item_code, ''), COALESCE(m.name, l.description, ''),
                       COALESCE(m.class_code, ''),
                       CASE WHEN d.doc_kind = 'SRT' THEN l.qty ELSE 0 END,
                       CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE l.qty END,
                       0, l.line_total, 0, 0, COALESCE(d.notes, ''),
                       d.doc_id, COALESCE(d.party_name, ''), COALESCE(d.cost_center, ''),
                       COALESCE(d.posted_by, d.created_by, ''),
                       COALESCE(NULLIF(l.unit, ''), NULLIF(m.unit1, ''), COALESCE(m.default_unit, '')),
                       l.unit_price, 0, NULL
                FROM sales_document_lines l
                JOIN sales_documents d ON d.doc_id = l.doc_id
                JOIN items m ON m.company_id = d.company_id AND m.item_id = l.item_id
                LEFT JOIN warehouses w
                  ON w.company_id = d.company_id
                 AND w.warehouse_id = COALESCE(l.warehouse_id, d.warehouse_id)
                WHERE d.company_id = $company AND d.is_deleted = {notDeletedInt}
                  AND d.status = 'Posted' AND d.doc_kind IN ('SAL', 'SRT', 'POS')
                  AND {serviceOnly} AND {ItemNotDeleted()}
                UNION ALL
                SELECT l.line_id, d.doc_date, d.doc_kind, d.doc_no,
                       COALESCE(l.warehouse_id, d.warehouse_id),
                       COALESCE(w.warehouse_code, CAST(COALESCE(l.warehouse_id, d.warehouse_id) AS TEXT), ''),
                       COALESCE(w.warehouse_name_ar, ''), COALESCE(w.warehouse_name_en, ''),
                       COALESCE(m.code, l.item_code, ''), COALESCE(m.name, l.description, ''),
                       COALESCE(m.class_code, ''),
                       CASE WHEN d.doc_kind = 'PUR' THEN l.qty ELSE 0 END,
                       CASE WHEN d.doc_kind = 'PUR' THEN 0 ELSE l.qty END,
                       0, l.line_total, 0, 0, COALESCE(d.notes, ''),
                       d.doc_id, COALESCE(d.party_name, ''), COALESCE(d.cost_center, ''),
                       COALESCE(d.posted_by, d.created_by, ''),
                       COALESCE(NULLIF(l.unit, ''), NULLIF(m.unit1, ''), COALESCE(m.default_unit, '')),
                       l.unit_price, 0, NULL
                FROM purchase_document_lines l
                JOIN purchase_documents d ON d.doc_id = l.doc_id
                JOIN items m ON m.company_id = d.company_id AND m.item_id = l.item_id
                LEFT JOIN warehouses w
                  ON w.company_id = d.company_id
                 AND w.warehouse_id = COALESCE(l.warehouse_id, d.warehouse_id)
                WHERE d.company_id = $company AND d.is_deleted = {notDeletedInt}
                  AND d.status = 'Posted' AND d.doc_kind IN ('PUR', 'PRT')
                  AND {serviceOnly} AND {ItemNotDeleted()}
            )
            SELECT SortId AS "MovementId", MoveDate AS "MoveDate", MoveType AS "MoveType",
                   DocNo AS "DocNo", DocId AS "DocId", Warehouse AS "Warehouse",
                   WarehouseName AS "WarehouseName", WarehouseNameEn AS "WarehouseNameEn",
                   ItemCode AS "ItemCode", ItemName AS "ItemName",
                   ItemName AS "ItemNameEn", ClassCode AS "ClassCode",
                   Unit AS "Unit", QtyIn AS "QtyIn", QtyOut AS "QtyOut",
                   UnitPrice AS "UnitPrice", UnitCost AS "UnitCost",
                   MoveValue AS "MoveValue", ValuationRate AS "ValuationRate",
                   BalanceValue AS "BalanceValue", Balance AS "Balance",
                   PartyName AS "PartyName", CostCenter AS "CostCenter",
                   UserName AS "UserName", IsStocked AS "IsStocked", Note AS "Note"
            FROM ledger
            WHERE MoveDate >= $from AND MoveDate < $to
              AND ($mat = '' OR LOWER(ItemCode) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(ItemName) LIKE '%' || LOWER($mat) || '%')
              AND ($wh = '' OR CAST(WarehouseId AS TEXT) = $wh)
              AND ($types = '' OR (',' || $types || ',') LIKE ('%,' || MoveType || ',%'))
              AND ($doc = '' OR DocNo LIKE '%' || $doc || '%')
              AND ($class = '' OR ClassCode = $class)
              AND ($cc = '' OR CostCenter = $cc)
              AND ($user = '' OR LOWER(UserName) LIKE '%' || LOWER($user) || '%')
              AND ($party = '' OR LOWER(PartyName) LIKE '%' || LOWER($party) || '%')
            ORDER BY MoveDate, SortId
            LIMIT $limit;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", DateStart(query.From)),
            ("$to", DateEndExclusive(query.To)),
            ("$mat", query.ItemSearch ?? string.Empty),
            ("$wh", query.WarehouseId ?? string.Empty),
            ("$types", types),
            ("$doc", query.DocumentNo ?? string.Empty),
            ("$class", query.ClassCode ?? string.Empty),
            ("$cc", query.CostCenter ?? string.Empty),
            ("$user", query.User ?? string.Empty),
            ("$party", query.Party ?? string.Empty),
            ("$limit", Math.Clamp(query.Limit, 1, 50000)));
    }

    /// <summary>
    /// Item GROUP movement (R3): stock movements aggregated per
    /// items group over the period. A item belonging to
    /// several groups contributes its movement to EACH of them
    /// (membership is many-to-many — see MatGroupRepo); items
    /// with no group land in the empty-code bucket the window
    /// labels "Ungrouped". Values split by direction from the
    /// stored cost_amount (absolute), falling back to qty × unit
    /// cost exactly like the movement ledger query.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GroupMovesAsync(
        string? warehouseId,
        DateTime from,
        DateTime to,
        CancellationToken ct)
    {
        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var sql = $"""
            SELECT COALESCE(g.group_code, '') AS "GroupCode",
                   COALESCE(g.group_name, '') AS "GroupName",
                   COALESCE(g.group_name_en, '') AS "GroupNameEn",
                   COUNT(DISTINCT sm.item_id) AS "ItemCount",
                   COALESCE(SUM(COALESCE(sm.qty_in, 0)), 0) AS "QtyIn",
                   COALESCE(SUM(COALESCE(sm.qty_out, 0)), 0) AS "QtyOut",
                   COALESCE(SUM(CASE WHEN COALESCE(sm.qty_in, 0) > 0
                        THEN ABS(COALESCE(sm.cost_amount, COALESCE(sm.qty_in, 0) * COALESCE(sm.unit_cost, 0))) ELSE 0 END), 0) AS "ValueIn",
                   COALESCE(SUM(CASE WHEN COALESCE(sm.qty_out, 0) > 0
                        THEN ABS(COALESCE(sm.cost_amount, COALESCE(sm.qty_out, 0) * COALESCE(sm.unit_cost, 0))) ELSE 0 END), 0) AS "ValueOut"
            FROM item_stock_movements sm
            INNER JOIN items m
              ON m.company_id = sm.company_id AND m.item_id = sm.item_id
            -- Membership rows for items groups only (a class-kind
            -- membership row must not claim the movement), falling
            -- back to the item's single group_code when it has
            -- no membership row, so grouped items do not land
            -- in the Ungrouped bucket.
            LEFT JOIN item_group_items gi
              ON gi.company_id = sm.company_id AND gi.item_id = sm.item_id
             AND EXISTS (SELECT 1 FROM item_groups gg
                         WHERE gg.company_id = gi.company_id
                           AND gg.group_id = gi.group_id
                           AND gg.kind = 'itemsGroup'
                           AND COALESCE(gg.is_deleted, 0) = 0)
            LEFT JOIN item_groups g
              ON g.company_id = sm.company_id AND g.kind = 'itemsGroup'
             AND COALESCE(g.is_deleted, 0) = 0
             AND (g.group_id = gi.group_id
                  OR (gi.group_id IS NULL AND COALESCE(m.group_code, '') <> ''
                      AND g.group_code = m.group_code))
            WHERE sm.company_id = $company AND CAST(sm.is_deleted AS TEXT) IN ('0', 'false')
              AND {StockedOnly()} AND {ItemNotDeleted()}
              AND sm.movement_date >= $from AND sm.movement_date < $to
              AND ($wh = '' OR CAST(sm.warehouse_id AS TEXT) = $wh)
            GROUP BY g.group_code, g.group_name, g.group_name_en
            ORDER BY g.group_code;
            """;
        if (DatabaseRuntime.IsPostgreSql())
            sql = sql.Replace("CAST(sm.is_deleted AS TEXT) IN ('0', 'false')", "sm.is_deleted = FALSE", StringComparison.Ordinal);
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)),
            ("$wh", warehouseId ?? string.Empty));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CustomerBalancesAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure();
        // Step 4: parties is the ONE master (migration 061); the ledger
        // joins on the party's ledger_id in this company + kind. Name is
        // the English name with the Arabic name as fallback (RP-5).
        const string sql = """
            SELECT c.code AS Code,
                   COALESCE(NULLIF(c.name_en, ''), c.name_ar, '') AS Name,
                   COALESCE(c.name_en, '') AS NameEn,
                   COALESCE(c.phone, '') AS Phone,
                   COALESCE(bal.balance, 0) AS Balance,
                   c.is_active AS IsActive,
                   COALESCE(c.is_blacklisted, FALSE) AS IsBlacklisted
            FROM parties c
            LEFT JOIN (
                SELECT party_id, SUM(COALESCE(base_debit, debit) - COALESCE(base_credit, credit)) AS balance
                FROM party_ledger
                WHERE company_id = $company AND party_kind = 'C'
                GROUP BY party_id
            ) bal ON bal.party_id = c.ledger_id
            WHERE c.company_id = $company AND c.kind = 'C' AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY c.code;
            """;
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SupplierBalancesAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure();
        // Supplier balances are amounts OWED: credit - debit (RP-2 — the
        // pre-unification report printed payables negative).
        const string sql = """
            SELECT s.code AS Code,
                   COALESCE(NULLIF(s.name_en, ''), s.name_ar, '') AS Name,
                   COALESCE(s.name_en, '') AS NameEn,
                   COALESCE(s.phone, '') AS Phone,
                   COALESCE(bal.balance, 0) AS Balance
            FROM parties s
            LEFT JOIN (
                SELECT party_id, SUM(COALESCE(base_credit, credit) - COALESCE(base_debit, debit)) AS balance
                FROM party_ledger
                WHERE company_id = $company AND party_kind = 'S'
                GROUP BY party_id
            ) bal ON bal.party_id = s.ledger_id
            WHERE s.company_id = $company AND s.kind = 'S' AND CAST(s.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY s.code;
            """;
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesInvoiceListAsync(
        DateTime from, DateTime to, CancellationToken ct, string? status = null)
        => SalesInvoiceListAsync(from, to, status, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesInvoiceListAsync(
        DateTime from, DateTime to, string? status, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        // S2-R1: invoices only (SAL/POS) — returns, quotations and
        // orders no longer leak into the invoice list. Amounts stay
        // document-currency (the Currency column rides along).
        var sql = $"""
            SELECT d.doc_date AS DocDate,
                   d.doc_no AS DocNo,
                   d.doc_kind AS Kind,
                   COALESCE(c.code, '') AS PartyCode,
                   COALESCE(NULLIF(c.name_en, ''), c.name_ar, d.party_name) AS PartyName,
                   COALESCE(d.subtotal, 0) AS Subtotal,
                   COALESCE(d.tax_amount, 0) AS Tax,
                   COALESCE(d.grand_total, 0) AS Total,
                   COALESCE(d.status, 'Draft') AS Status,
                   COALESCE(NULLIF(d.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company)) AS Currency
            FROM sales_documents d
            LEFT JOIN parties c ON c.ledger_id = d.party_id AND c.company_id = $company AND c.kind = 'C'
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code))
              AND d.doc_kind IN ('SAL', 'POS')
              AND d.doc_date >= $from
              AND d.doc_date <= $to
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND ($status = '' OR COALESCE(d.status, 'Draft') = $status)
            {SalWhere("d")}
            ORDER BY d.doc_date DESC, d.doc_no DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company),
            ("$from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$to", to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$status", status ?? string.Empty)));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchaseInvoiceListAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => PurchaseInvoiceListAsync(from, to, null, null, ct);

    /// <summary>Purchase invoice list with the same status + filter
    /// matrix as the sales list (posted/draft/cancelled selectable;
    /// document-currency amounts with the Currency column).</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchaseInvoiceListAsync(
        DateTime from, DateTime to, string? status, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT d.doc_date AS DocDate,
                   d.doc_no AS DocNo,
                   d.doc_kind AS Kind,
                   COALESCE(s.code, '') AS PartyCode,
                   COALESCE(NULLIF(s.name_en, ''), s.name_ar, d.party_name) AS PartyName,
                   COALESCE(d.subtotal, 0) AS Subtotal,
                   COALESCE(d.tax_amount, 0) AS Tax,
                   COALESCE(d.grand_total, 0) AS Total,
                   COALESCE(d.status, 'Draft') AS Status,
                   COALESCE(NULLIF(d.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company)) AS Currency
            FROM purchase_documents d
            INNER JOIN companies co
              ON co.company_code = $company
             AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                  OR d.company_id = co.company_code)
            LEFT JOIN parties s
              ON s.ledger_id = d.party_id AND s.company_id = $company AND s.kind = 'S'
            WHERE d.doc_kind = 'PUR'
              AND d.doc_date >= $from
              AND d.doc_date <= $to
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND ($status = '' OR COALESCE(d.status, 'Draft') = $status)
            {PurWhere("d")}
            ORDER BY d.doc_date DESC, d.doc_no DESC;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company),
            ("$from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$to", to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$status", status ?? string.Empty)));
    }


    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SupplierStatementAsync(
        DateTime from, DateTime to, string? search, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            WITH supplier_ledger AS (
                SELECT p.code AS SupplierCode,
                       COALESCE(NULLIF(p.name_en, ''), p.name_ar, '') AS SupplierName,
                       l.ledger_id AS LedgerId,
                       l.entry_date AS EntryDate,
                       COALESCE(l.doc_no, '') AS DocumentNo,
                       COALESCE(l.doc_kind, '') AS DocumentKind,
                       COALESCE(l.note, '') AS Note,
                       COALESCE(l.currency_code, '') AS CurrencyCode,
                       COALESCE(l.base_debit, l.debit) AS DebitBase,
                       COALESCE(l.base_credit, l.credit) AS CreditBase,
                       SUM(COALESCE(l.base_credit, l.credit) - COALESCE(l.base_debit, l.debit))
                           OVER (PARTITION BY l.party_id ORDER BY l.entry_date, l.ledger_id
                                 ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS RunningBalanceBase,
                       SUM(CASE WHEN l.entry_date < $from
                                THEN COALESCE(l.base_credit, l.credit) - COALESCE(l.base_debit, l.debit)
                                ELSE 0 END)
                           OVER (PARTITION BY l.party_id) AS OpeningBalanceBase
                FROM party_ledger l
                INNER JOIN parties p
                  ON p.ledger_id = l.party_id AND p.company_id = l.company_id AND p.kind = 'S'
                WHERE l.company_id = $company AND l.party_kind = 'S'
            )
            SELECT SupplierCode, SupplierName, EntryDate, DocumentNo, DocumentKind,
                   Note, CurrencyCode, DebitBase, CreditBase,
                   OpeningBalanceBase, RunningBalanceBase
            FROM supplier_ledger
            WHERE EntryDate >= $from AND EntryDate < $toEx
              AND ($search = '' OR LOWER(SupplierCode) LIKE LOWER($search)
                   OR LOWER(SupplierName) LIKE LOWER($search)
                   OR LOWER(DocumentNo) LIKE LOWER($search))
            ORDER BY SupplierCode, EntryDate, LedgerId;
            """;
        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? string.Empty : "%" + search.Trim() + "%";
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", from.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$toEx", to.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$search", normalizedSearch));
    }

    /// <summary>
    /// Customer ledger statement (W1): the mirror of
    /// SupplierStatementAsync with customer orientation — the running
    /// balance is debit − credit (what the customer owes), computed over
    /// ALL of the party's ledger rows so the opening balance (entries
    /// before the range) and the running balance stay exact.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CustomerStatementAsync(
        DateTime from, DateTime to, string? search, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            WITH customer_ledger AS (
                SELECT p.code AS CustomerCode,
                       COALESCE(NULLIF(p.name_en, ''), p.name_ar, '') AS CustomerName,
                       l.ledger_id AS LedgerId,
                       l.entry_date AS EntryDate,
                       COALESCE(l.doc_no, '') AS DocumentNo,
                       COALESCE(l.doc_kind, '') AS DocumentKind,
                       COALESCE(l.note, '') AS Note,
                       COALESCE(l.currency_code, '') AS CurrencyCode,
                       COALESCE(l.base_debit, l.debit) AS DebitBase,
                       COALESCE(l.base_credit, l.credit) AS CreditBase,
                       SUM(COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit))
                           OVER (PARTITION BY l.party_id ORDER BY l.entry_date, l.ledger_id
                                 ROWS BETWEEN UNBOUNDED PRECEDING AND CURRENT ROW) AS RunningBalanceBase,
                       SUM(CASE WHEN l.entry_date < $from
                                THEN COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit)
                                ELSE 0 END)
                           OVER (PARTITION BY l.party_id) AS OpeningBalanceBase
                FROM party_ledger l
                INNER JOIN parties p
                  ON p.ledger_id = l.party_id AND p.company_id = l.company_id AND p.kind = 'C'
                WHERE l.company_id = $company AND l.party_kind = 'C'
            )
            SELECT CustomerCode, CustomerName, EntryDate, DocumentNo, DocumentKind,
                   Note, CurrencyCode, DebitBase, CreditBase,
                   OpeningBalanceBase, RunningBalanceBase
            FROM customer_ledger
            WHERE EntryDate >= $from AND EntryDate < $toEx
              AND ($search = '' OR LOWER(CustomerCode) LIKE LOWER($search)
                   OR LOWER(CustomerName) LIKE LOWER($search)
                   OR LOWER(DocumentNo) LIKE LOWER($search))
            ORDER BY CustomerCode, EntryDate, LedgerId;
            """;
        var normalizedSearch = string.IsNullOrWhiteSpace(search) ? string.Empty : "%" + search.Trim() + "%";
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", from.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$toEx", to.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$search", normalizedSearch));
    }

    /// <summary>
    /// Account statement — ALL movements, cash or deferred (Man
    /// 2026-12-25). This is the distinction from the general ledger:
    /// the ledger shows the deferred/financial movements that create
    /// or settle a party balance (credit sales/purchases, returns,
    /// payments, withdrawals — the party_ledger), while the statement
    /// shows every movement of the party or account regardless of
    /// cash or credit. So for a customer/supplier this unions the
    /// party_ledger (IsDeferred = 1) with posted sales/purchase
    /// documents that never entered the party ledger because they
    /// were settled in cash at once (IsDeferred = 0); a document
    /// already in the ledger is never counted twice. For an employee
    /// or any chart account it reads the journal lines of that
    /// account. Rows before the period are returned too so the
    /// window computes the exact opening balance; running balance,
    /// movement checkboxes and totals are applied there.
    /// partyType: C customer, S supplier, E employee, A account.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> AccountStatementAllAsync(
        DateTime from, DateTime to, string partyType, string? search, string? currency,
        CancellationToken ct)
    {
        DocSchema.Ensure();
        var kind = (partyType ?? "C").Trim().ToUpperInvariant();
        var term = string.IsNullOrWhiteSpace(search) ? string.Empty : "%" + search.Trim() + "%";
        if (kind is "E" or "A")
        {
            // Employee: the employee's own account(s) — code equal to
            // the employee code or account name carrying the employee
            // name. Account: code or name search over the chart.
            var partyMatch = kind == "E"
                ? """
                  EXISTS (SELECT 1 FROM hr_employees e
                          WHERE e.company_id = $company
                            AND CAST(e.is_deleted AS TEXT) IN ('0', 'false')
                            AND ($search = '' OR LOWER(e.employee_code) LIKE LOWER($search)
                                 OR LOWER(COALESCE(e.name_ar, '')) LIKE LOWER($search)
                                 OR LOWER(e.first_name || ' ' || COALESCE(e.last_name, '')) LIKE LOWER($search))
                            AND (a.account_code = e.employee_code
                                 OR (COALESCE(e.name_ar, '') <> ''
                                     AND LOWER(COALESCE(a.name_ar, '')) LIKE '%' || LOWER(e.name_ar) || '%')
                                 OR LOWER(COALESCE(a.account_name, ''))
                                    LIKE '%' || LOWER(e.first_name || ' ' || COALESCE(e.last_name, '')) || '%'))
                  """
                : """
                  ($search = '' OR LOWER(a.account_code) LIKE LOWER($search)
                   OR LOWER(COALESCE(a.name_ar, '')) LIKE LOWER($search)
                   OR LOWER(COALESCE(a.account_name, '')) LIKE LOWER($search))
                  """;
            var sqlA = $$"""
                SELECT $kind AS PartyType,
                       a.account_code AS PartyCode,
                       COALESCE(NULLIF(a.name_ar, ''), a.account_name, '') AS PartyName,
                       j.entry_date AS EntryDate,
                       COALESCE(j.document_number, CAST(j.journal_entry_id AS TEXT)) AS DocumentNo,
                       COALESCE(j.source_doc_type, 'JE') AS DocumentKind,
                       COALESCE(NULLIF(l.note, ''), j.description, '') AS Note,
                       COALESCE(j.currency_code, '') AS CurrencyCode,
                       COALESCE(COALESCE(l.base_debit, l.debit), 0) AS DebitBase,
                       COALESCE(COALESCE(l.base_credit, l.credit), 0) AS CreditBase,
                       '' AS PaymentMethod, '' AS DueDate,
                       0 AS PaidBase, 0 AS OpenBase, 1 AS IsDeferred,
                       '' AS Branch,
                       COALESCE(l.cost_center, '') AS CostCenter,
                       0 AS CreditLimit
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
                INNER JOIN companies co ON co.company_id = j.company_id
                WHERE co.company_code = $company
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND j.status IN (1, 2)
                  AND j.entry_date < $toEx
                  AND ($currency = '' OR COALESCE(j.currency_code, '') = $currency)
                  AND {{partyMatch}}
                ORDER BY PartyCode, EntryDate, j.journal_entry_id, l.line_number;
                """;
            return await QueryAsync(sqlA, ct,
                ("$company", Company), ("$kind", kind), ("$search", term),
                ("$currency", currency ?? string.Empty),
                ("$toEx", to.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
        }

        var docTable = kind == "S" ? "purchase_documents" : "sales_documents";
        var docKinds = kind == "S" ? "('PUR', 'PRT')" : "('SAL', 'SRT', 'POS')";
        // Orientation: customer sale debit / return credit;
        // supplier purchase credit / return debit.
        // A missing/zero stored rate means base currency (rate 1),
        // never a zero-amount movement on the statement.
        const string rate = "COALESCE(NULLIF(d.exchange_rate, 0), 1)";
        var docDebit = kind == "S"
            ? $"CASE WHEN d.doc_kind = 'PRT' THEN d.grand_total * {rate} ELSE 0 END"
            : $"CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE d.grand_total * {rate} END";
        var docCredit = kind == "S"
            ? $"CASE WHEN d.doc_kind = 'PRT' THEN 0 ELSE d.grand_total * {rate} END"
            : $"CASE WHEN d.doc_kind = 'SRT' THEN d.grand_total * {rate} ELSE 0 END";
        var sql = $$"""
            SELECT $kind AS PartyType, p.code AS PartyCode,
                   COALESCE(NULLIF(p.name_ar, ''), p.name_en, '') AS PartyName,
                   l.entry_date AS EntryDate,
                   COALESCE(l.doc_no, '') AS DocumentNo,
                   COALESCE(l.doc_kind, '') AS DocumentKind,
                   COALESCE(l.note, '') AS Note,
                   COALESCE(l.currency_code, '') AS CurrencyCode,
                   COALESCE(l.base_debit, l.debit) AS DebitBase,
                   COALESCE(l.base_credit, l.credit) AS CreditBase,
                   '' AS PaymentMethod, '' AS DueDate,
                   0 AS PaidBase, 0 AS OpenBase, 1 AS IsDeferred,
                   '' AS Branch, '' AS CostCenter,
                   COALESCE(p.credit_limit, 0) AS CreditLimit
            FROM party_ledger l
            INNER JOIN parties p
              ON p.ledger_id = l.party_id AND p.company_id = l.company_id AND p.kind = $kind
            WHERE l.company_id = $company AND l.party_kind = $kind
              AND l.entry_date < $toEx
              AND ($currency = '' OR COALESCE(l.currency_code, '') = $currency)
              AND ($search = '' OR LOWER(p.code) LIKE LOWER($search)
                   OR LOWER(COALESCE(p.name_ar, '')) LIKE LOWER($search)
                   OR LOWER(COALESCE(p.name_en, '')) LIKE LOWER($search)
                   OR LOWER(COALESCE(l.doc_no, '')) LIKE LOWER($search))
            UNION ALL
            SELECT $kind, p.code,
                   COALESCE(NULLIF(p.name_ar, ''), p.name_en, ''),
                   d.doc_date, d.doc_no, d.doc_kind,
                   COALESCE(d.notes, ''),
                   COALESCE(d.currency_code, ''),
                   {{docDebit}}, {{docCredit}},
                   COALESCE(d.payment_method, ''),
                   COALESCE(d.due_date, ''),
                   COALESCE(d.paid_amount, 0) * COALESCE(NULLIF(d.exchange_rate, 0), 1),
                   CASE WHEN d.grand_total > COALESCE(d.paid_amount, 0)
                        THEN (d.grand_total - COALESCE(d.paid_amount, 0)) * COALESCE(NULLIF(d.exchange_rate, 0), 1)
                        ELSE 0 END,
                   0,
                   COALESCE(d.branch_name, ''),
                   COALESCE(d.cost_center, ''),
                   COALESCE(p.credit_limit, 0)
            FROM {{docTable}} d
            INNER JOIN parties p
              ON p.company_id = $company AND p.kind = $kind
             AND (p.ledger_id = d.party_id
                  OR (COALESCE(d.party_id, 0) = 0
                      AND COALESCE(d.party_code, '') <> '' AND p.code = d.party_code))
            WHERE (d.company_id = $company
                   OR CAST(d.company_id AS TEXT) = (SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = $company))
              AND d.doc_kind IN {{docKinds}}
              AND d.status = 'Posted'
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND d.doc_date < $toEx
              AND ($currency = '' OR COALESCE(d.currency_code, '') = $currency)
              AND ($search = '' OR LOWER(p.code) LIKE LOWER($search)
                   OR LOWER(COALESCE(p.name_ar, '')) LIKE LOWER($search)
                   OR LOWER(COALESCE(p.name_en, '')) LIKE LOWER($search)
                   OR LOWER(d.doc_no) LIKE LOWER($search))
              AND NOT EXISTS (SELECT 1 FROM party_ledger x
                              WHERE x.company_id = $company AND x.party_kind = $kind
                                AND x.doc_kind = d.doc_kind AND x.doc_id = d.doc_id)
            ORDER BY PartyCode, EntryDate, DocumentNo;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company), ("$kind", kind), ("$search", term),
            ("$currency", currency ?? string.Empty),
            ("$toEx", to.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GoodsReceivedNotInvoicedAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT r.doc_date AS ReceiptDate,
                   r.doc_no AS ReceiptNo,
                   po.doc_no AS PurchaseOrderNo,
                   COALESCE(NULLIF(s.name_en, ''), s.name_ar, r.party_name, '') AS SupplierName,
                   COALESCE(l.item_code, '') AS ItemCode,
                   l.description AS Description,
                   l.qty AS ReceivedQty,
                   COALESCE(m.MatchedQty, 0) AS InvoicedQty,
                   COALESCE(rt.ReturnedQty, 0) AS ReturnedQty,
                   CASE WHEN l.qty - COALESCE(m.MatchedQty, 0) - COALESCE(rt.ReturnedQty, 0) > 0
                        THEN l.qty - COALESCE(m.MatchedQty, 0) - COALESCE(rt.ReturnedQty, 0)
                        ELSE 0 END AS RemainingQty,
                   CASE WHEN l.qty > 0 AND
                       l.qty - COALESCE(m.MatchedQty, 0) - COALESCE(rt.ReturnedQty, 0) > 0
                       THEN l.line_subtotal * r.exchange_rate * CASE WHEN r.subtotal > 0 THEN (r.subtotal - COALESCE(r.discount_amount, 0) + COALESCE(r.extra_amount, 0)) * 1.0 / r.subtotal ELSE 1 END *
                           (l.qty - COALESCE(m.MatchedQty, 0) - COALESCE(rt.ReturnedQty, 0)) * 1.0 / l.qty
                       ELSE 0 END AS RemainingBaseAmount
            FROM purchase_documents r
            INNER JOIN companies co ON CAST(co.company_id AS TEXT) = r.company_id
            INNER JOIN document_links dl
              ON dl.company_id = r.company_id
             AND dl.source_doc_kind = 'PO'
             AND dl.target_doc_kind = 'RCV'
             AND dl.target_doc_id = r.doc_id
            INNER JOIN purchase_documents po
              ON po.company_id = r.company_id
             AND po.doc_id = dl.source_doc_id
             AND po.doc_kind = 'PO'
            INNER JOIN purchase_document_lines l ON l.doc_id = r.doc_id
            LEFT JOIN parties s
              ON s.ledger_id = r.party_id AND s.company_id = r.company_id AND s.kind = 'S'
            LEFT JOIN (
                SELECT m.company_id, m.receipt_doc_id, m.receipt_line_id,
                       SUM(m.matched_qty) AS MatchedQty
                FROM purchase_receipt_invoice_matches m
                INNER JOIN purchase_documents inv
                  ON inv.company_id = m.company_id
                 AND inv.doc_id = m.invoice_doc_id
                 AND inv.doc_kind = 'PUR'
                 AND inv.status = 'Posted'
                 AND CAST(inv.is_deleted AS TEXT) IN ('0', 'false')
                 AND inv.doc_date < $toEx
                GROUP BY m.company_id, m.receipt_doc_id, m.receipt_line_id
            ) m ON m.company_id = r.company_id
               AND m.receipt_doc_id = r.doc_id
               AND m.receipt_line_id = l.line_id
            LEFT JOIN (
                SELECT a.company_id, a.original_doc_id, a.original_line_id,
                       SUM(a.returned_qty) AS ReturnedQty
                FROM purchase_receipt_return_line_allocations a
                INNER JOIN purchase_documents rd
                  ON rd.company_id = a.company_id
                 AND rd.doc_id = a.return_doc_id
                 AND rd.doc_kind = 'RCR'
                 AND rd.status = 'Posted'
                 AND CAST(rd.is_deleted AS TEXT) IN ('0', 'false')
                 AND rd.doc_date < $toEx
                GROUP BY a.company_id, a.original_doc_id, a.original_line_id
            ) rt ON rt.company_id = r.company_id
                AND rt.original_doc_id = r.doc_id
                AND rt.original_line_id = l.line_id
            WHERE co.company_code = $company
              AND r.doc_kind = 'RCV'
              AND r.status = 'Posted'
              AND CAST(r.is_deleted AS TEXT) IN ('0', 'false')
              AND r.doc_date >= $from
              AND r.doc_date < $toEx
            ORDER BY r.doc_date, r.doc_no, l.line_no;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", from.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$toEx", to.Date.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GoodsReceivedNotInvoicedReconciliationAsync(
        DateTime asOf, CancellationToken ct)
        => await GoodsReceivedNotInvoicedReconciliationAsync(null, asOf, ct);

    /// <summary>
    /// GRNI tie-out whose receipt scope ALIGNS with the detail query (Y2
    /// defect fix): when a from-date is supplied it bounds BOTH the open
    /// receipt lines and the GL 2203 balance, so the difference the report
    /// shows can always be explained by the rows above it. A null from-date
    /// is unbounded, matching the detail query's new default.
    /// The remaining-qty pro-rata factor carries an explicit * 1.0: in
    /// SQLite, quantities stored as integers would otherwise make
    /// (remaining / qty) an INTEGER division and zero out every
    /// partially-matched line (PostgreSQL NUMERIC division is exact and
    /// unaffected). The same factor guards the detail query and the
    /// by-period tie-out, so all three always agree.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GoodsReceivedNotInvoicedReconciliationAsync(
        DateTime? from, DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        var receiptFrom = from.HasValue ? "AND r.doc_date >= $from" : string.Empty;
        var glFrom = from.HasValue ? "AND j.entry_date >= $from" : string.Empty;
        var sql = $"""
            WITH open_receipt_lines AS (
                SELECT l.line_subtotal * r.exchange_rate * CASE WHEN r.subtotal > 0 THEN (r.subtotal - COALESCE(r.discount_amount, 0) + COALESCE(r.extra_amount, 0)) * 1.0 / r.subtotal ELSE 1 END *
                    CASE WHEN l.qty > 0 AND l.qty - COALESCE(m.MatchedQty, 0) - COALESCE(rt.ReturnedQty, 0) > 0
                         THEN (l.qty - COALESCE(m.MatchedQty, 0) - COALESCE(rt.ReturnedQty, 0)) * 1.0 / l.qty
                         ELSE 0 END AS OpenBaseAmount
                FROM purchase_documents r
                INNER JOIN companies co ON CAST(co.company_id AS TEXT) = r.company_id
                INNER JOIN purchase_document_lines l ON l.doc_id = r.doc_id
                INNER JOIN document_links dl
                  ON dl.company_id = r.company_id
                 AND dl.source_doc_kind = 'PO'
                 AND dl.target_doc_kind = 'RCV'
                 AND dl.target_doc_id = r.doc_id
                LEFT JOIN (
                    SELECT m.company_id, m.receipt_doc_id, m.receipt_line_id,
                           SUM(m.matched_qty) AS MatchedQty
                    FROM purchase_receipt_invoice_matches m
                    INNER JOIN purchase_documents inv
                      ON inv.company_id = m.company_id
                     AND inv.doc_id = m.invoice_doc_id
                     AND inv.doc_kind = 'PUR'
                     AND inv.status = 'Posted'
                     AND CAST(inv.is_deleted AS TEXT) IN ('0', 'false')
                     AND inv.doc_date <= $asOf
                    GROUP BY m.company_id, m.receipt_doc_id, m.receipt_line_id
                ) m ON m.company_id = r.company_id
                   AND m.receipt_doc_id = r.doc_id
                   AND m.receipt_line_id = l.line_id
                LEFT JOIN (
                    SELECT a.company_id, a.original_doc_id, a.original_line_id,
                           SUM(a.returned_qty) AS ReturnedQty
                    FROM purchase_receipt_return_line_allocations a
                    INNER JOIN purchase_documents rd
                      ON rd.company_id = a.company_id
                     AND rd.doc_id = a.return_doc_id
                     AND rd.doc_kind = 'RCR'
                     AND rd.status = 'Posted'
                     AND CAST(rd.is_deleted AS TEXT) IN ('0', 'false')
                     AND rd.doc_date <= $asOf
                    GROUP BY a.company_id, a.original_doc_id, a.original_line_id
                ) rt ON rt.company_id = r.company_id
                    AND rt.original_doc_id = r.doc_id
                    AND rt.original_line_id = l.line_id
                WHERE co.company_code = $company
                  AND r.doc_kind = 'RCV'
                  AND r.status = 'Posted'
                  AND CAST(r.is_deleted AS TEXT) IN ('0', 'false')
                  {receiptFrom}
                  AND r.doc_date <= $asOf
            ),
            receipt_control AS (
                SELECT COALESCE(SUM(OpenBaseAmount), 0) AS OpenReceiptBase
                FROM open_receipt_lines
            ),
            gl_control AS (
                SELECT COALESCE(SUM(COALESCE(l.base_credit, l.credit) -
                                    COALESCE(l.base_debit, l.debit)), 0) AS GlBalanceBase
                FROM journal_entries j
                INNER JOIN companies co ON co.company_id = j.company_id
                INNER JOIN journal_entry_lines l ON l.journal_entry_id = j.journal_entry_id
                INNER JOIN chart_of_accounts a
                  ON a.account_id = l.account_id AND a.company_id = j.company_id
                WHERE co.company_code = $company
                  AND (COALESCE(a.account_role, '') = 'GRNI' OR a.account_code = '2203')
                  AND j.status IN (1, 2)
                  {glFrom}
                  AND j.entry_date <= $asOf
            )
            SELECT receipt_control.OpenReceiptBase,
                   gl_control.GlBalanceBase,
                   receipt_control.OpenReceiptBase - gl_control.GlBalanceBase AS DifferenceBase
            FROM receipt_control CROSS JOIN gl_control;
            """;
        var args = new List<(string, object?)>
        {
            ("$company", Company),
            ("$asOf", DateStart(asOf))
        };
        if (from.HasValue)
            args.Add(("$from", DateStart(from.Value)));
        return await QueryAsync(sql, ct, args.ToArray());
    }

    /// <summary>
    /// Y2 exception (c): the GL 2203 tie-out broken down per period
    /// (calendar month). ReceiptBase is the still-open receipt value of
    /// receipts dated in the period (valued as of the as-of date, exactly
    /// like the reconciliation CTE); GlMovementBase is the net posted
    /// movement of account 2203 in the period. The window accumulates both
    /// sides and flags every period whose cumulative difference is not
    /// zero. Company-scoped, parameterized, provider-neutral (period is a
    /// plain yyyy-MM prefix of the ISO date text on both providers).
    /// </summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GrniTieOutByPeriodAsync(
        DateTime asOf, CancellationToken ct)
        => GrniTieOutByPeriodAsync(null, asOf, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> GrniTieOutByPeriodAsync(
        DateTime? from, DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        var receiptFrom = from.HasValue ? "AND r.doc_date >= $from" : string.Empty;
        var glFrom = from.HasValue ? "AND j.entry_date >= $from" : string.Empty;
        var sql = $"""
            WITH open_receipt_lines AS (
                SELECT substr(CAST(r.doc_date AS TEXT), 1, 7) AS Period,
                       l.line_subtotal * r.exchange_rate * CASE WHEN r.subtotal > 0 THEN (r.subtotal - COALESCE(r.discount_amount, 0) + COALESCE(r.extra_amount, 0)) * 1.0 / r.subtotal ELSE 1 END *
                       CASE WHEN l.qty > 0 AND l.qty - COALESCE(m.MatchedQty, 0) - COALESCE(rt.ReturnedQty, 0) > 0
                            THEN (l.qty - COALESCE(m.MatchedQty, 0) - COALESCE(rt.ReturnedQty, 0)) * 1.0 / l.qty
                            ELSE 0 END AS OpenBaseAmount
                FROM purchase_documents r
                INNER JOIN companies co ON CAST(co.company_id AS TEXT) = r.company_id
                INNER JOIN purchase_document_lines l ON l.doc_id = r.doc_id
                INNER JOIN document_links dl
                  ON dl.company_id = r.company_id
                 AND dl.source_doc_kind = 'PO'
                 AND dl.target_doc_kind = 'RCV'
                 AND dl.target_doc_id = r.doc_id
                LEFT JOIN (
                    SELECT m.company_id, m.receipt_doc_id, m.receipt_line_id,
                           SUM(m.matched_qty) AS MatchedQty
                    FROM purchase_receipt_invoice_matches m
                    INNER JOIN purchase_documents inv
                      ON inv.company_id = m.company_id
                     AND inv.doc_id = m.invoice_doc_id
                     AND inv.doc_kind = 'PUR'
                     AND inv.status = 'Posted'
                     AND CAST(inv.is_deleted AS TEXT) IN ('0', 'false')
                     AND inv.doc_date <= $asOf
                    GROUP BY m.company_id, m.receipt_doc_id, m.receipt_line_id
                ) m ON m.company_id = r.company_id
                   AND m.receipt_doc_id = r.doc_id
                   AND m.receipt_line_id = l.line_id
                LEFT JOIN (
                    SELECT a.company_id, a.original_doc_id, a.original_line_id,
                           SUM(a.returned_qty) AS ReturnedQty
                    FROM purchase_receipt_return_line_allocations a
                    INNER JOIN purchase_documents rd
                      ON rd.company_id = a.company_id
                     AND rd.doc_id = a.return_doc_id
                     AND rd.doc_kind = 'RCR'
                     AND rd.status = 'Posted'
                     AND CAST(rd.is_deleted AS TEXT) IN ('0', 'false')
                     AND rd.doc_date <= $asOf
                    GROUP BY a.company_id, a.original_doc_id, a.original_line_id
                ) rt ON rt.company_id = r.company_id
                    AND rt.original_doc_id = r.doc_id
                    AND rt.original_line_id = l.line_id
                WHERE co.company_code = $company
                  AND r.doc_kind = 'RCV'
                  AND r.status = 'Posted'
                  AND CAST(r.is_deleted AS TEXT) IN ('0', 'false')
                  {receiptFrom}
                  AND r.doc_date <= $asOf
            ),
            receipt_by_period AS (
                SELECT Period, SUM(OpenBaseAmount) AS ReceiptBase
                FROM open_receipt_lines
                GROUP BY Period
            ),
            gl_by_period AS (
                SELECT substr(CAST(j.entry_date AS TEXT), 1, 7) AS Period,
                       SUM(COALESCE(l.base_credit, l.credit) -
                           COALESCE(l.base_debit, l.debit)) AS GlMovementBase
                FROM journal_entries j
                INNER JOIN companies co ON co.company_id = j.company_id
                INNER JOIN journal_entry_lines l ON l.journal_entry_id = j.journal_entry_id
                INNER JOIN chart_of_accounts a
                  ON a.account_id = l.account_id AND a.company_id = j.company_id
                WHERE co.company_code = $company
                  AND (COALESCE(a.account_role, '') = 'GRNI' OR a.account_code = '2203')
                  AND j.status IN (1, 2)
                  {glFrom}
                  AND j.entry_date <= $asOf
                GROUP BY substr(CAST(j.entry_date AS TEXT), 1, 7)
            ),
            periods AS (
                SELECT Period FROM receipt_by_period
                UNION
                SELECT Period FROM gl_by_period
            )
            SELECT p.Period AS Period,
                   COALESCE(r.ReceiptBase, 0) AS ReceiptBase,
                   COALESCE(g.GlMovementBase, 0) AS GlMovementBase
            FROM periods p
            LEFT JOIN receipt_by_period r ON r.Period = p.Period
            LEFT JOIN gl_by_period g ON g.Period = p.Period
            ORDER BY p.Period;
            """;
        var args = new List<(string, object?)>
        {
            ("$company", Company),
            ("$asOf", DateStart(asOf))
        };
        if (from.HasValue)
            args.Add(("$from", DateStart(from.Value)));
        return await QueryAsync(sql, ct, args.ToArray());
    }

    /// <summary>
    /// W8 reconciliation (a), mirroring the GRNI control pattern above:
    /// the customer subledger (party_ledger, kind C, BASE amounts —
    /// migration 062 basis) against the receivable control in the GL
    /// (posted + reversed originals, status 1/2, so a reversed pair
    /// nets to zero exactly as in the GRNI query), as of the given
    /// date. One row: SubledgerBase / GlBalanceBase / DifferenceBase
    /// for the RECEIVABLE side, plus AdvanceSubledgerBase /
    /// AdvanceGlBase / AdvanceDifferenceBase for customer advances.
    ///
    /// The two sides must be split, never pooled: an advance credits
    /// the Customer Advances liability (2206, migration 165), not the
    /// receivable, and a customer with a configured settlement account
    /// (parties.gl_account_code) posts to that account, not 1201 — the
    /// old query compared the WHOLE customer ledger (advances
    /// included) with 1201 alone, so every advance and every custom
    /// settlement account showed as a false difference.
    ///
    /// Advance party-ledger rows are doc_kind ADV (receipt) and ADR
    /// (refund), mirrors included. Allocating an advance posts GL
    /// Dr 2206 / Cr receivable with NO new party-ledger row, so the
    /// allocated base amount (payment_allocations, source ADVANCE,
    /// restated at the advance row's own base ratio) moves from the
    /// advance side to the receivable side of the subledger split.
    /// payment_allocations is a current-state table (unallocation
    /// deletes the row), so a past as-of date reflects allocations
    /// still standing today, allocated on or before that date.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> AccountsReceivableReconciliationAsync(
        DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            WITH party AS (
                SELECT COALESCE(SUM(CASE WHEN COALESCE(l.doc_kind, '') IN ('ADV', 'ADR') THEN 0
                                         ELSE COALESCE(l.base_debit, l.debit) -
                                              COALESCE(l.base_credit, l.credit) END), 0) AS ReceivableParty,
                       COALESCE(SUM(CASE WHEN COALESCE(l.doc_kind, '') IN ('ADV', 'ADR')
                                         THEN COALESCE(l.base_debit, l.debit) -
                                              COALESCE(l.base_credit, l.credit)
                                         ELSE 0 END), 0) AS AdvanceParty
                FROM party_ledger l
                WHERE l.company_id = $company AND l.party_kind = 'C'
                  AND l.entry_date <= $asOf
            ),
            allocated AS (
                SELECT COALESCE(SUM(pa.amount *
                           CASE WHEN COALESCE(adv.credit, 0) = 0 THEN 1
                                ELSE COALESCE(adv.base_credit, adv.credit) / adv.credit END), 0)
                           AS AllocatedBase
                FROM payment_allocations pa
                INNER JOIN party_ledger adv
                  ON adv.ledger_id = pa.payment_ledger_id
                 AND adv.company_id = pa.company_id
                 AND adv.party_kind = 'C' AND adv.doc_kind = 'ADV'
                WHERE pa.company_id = $company
                  AND COALESCE(pa.source_kind, 'PAYMENT') = 'ADVANCE'
                  AND substr(CAST(pa.allocated_at AS TEXT), 1, 10) <= $asOfText
            ),
            gl_control AS (
                SELECT COALESCE(SUM(CASE WHEN a.account_code = '2206' THEN 0
                                         ELSE COALESCE(l.base_debit, l.debit) -
                                              COALESCE(l.base_credit, l.credit) END), 0) AS GlBalanceBase,
                       COALESCE(SUM(CASE WHEN a.account_code = '2206'
                                         THEN COALESCE(l.base_debit, l.debit) -
                                              COALESCE(l.base_credit, l.credit)
                                         ELSE 0 END), 0) AS AdvanceGlBase
                FROM journal_entries j
                INNER JOIN companies co ON co.company_id = j.company_id
                INNER JOIN journal_entry_lines l ON l.journal_entry_id = j.journal_entry_id
                INNER JOIN chart_of_accounts a
                  ON a.account_id = l.account_id AND a.company_id = j.company_id
                WHERE co.company_code = $company
                  AND (a.account_code IN ('1201', '2206')
                       OR a.account_code IN (
                            SELECT DISTINCT p.gl_account_code FROM parties p
                            WHERE p.company_id = $company AND p.kind = 'C'
                              AND COALESCE(p.gl_account_code, '') NOT IN ('', '2206')))
                  AND j.status IN (1, 2)
                  AND j.entry_date <= $asOf
            )
            SELECT party.ReceivableParty - allocated.AllocatedBase AS SubledgerBase,
                   gl_control.GlBalanceBase,
                   party.ReceivableParty - allocated.AllocatedBase
                       - gl_control.GlBalanceBase AS DifferenceBase,
                   party.AdvanceParty + allocated.AllocatedBase AS AdvanceSubledgerBase,
                   gl_control.AdvanceGlBase,
                   party.AdvanceParty + allocated.AllocatedBase
                       - gl_control.AdvanceGlBase AS AdvanceDifferenceBase
            FROM party CROSS JOIN allocated CROSS JOIN gl_control;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$asOf", DateStart(asOf)),
            ("$asOfText", FmtDate(asOf)));
    }

    /// <summary>
    /// Mirror of the AR reconciliation for payables: the supplier
    /// subledger (party_ledger, kind S, BASE amounts) against the
    /// payable control in the GL (2201 plus each supplier's configured
    /// settlement account), with supplier advances split onto their
    /// own control (1216 Supplier Advances) — never pooled, exactly
    /// as customer advances split onto 2206. Sign convention is the
    /// payable one: credit balances positive. Advance party-ledger
    /// rows are doc_kind ADV (debit) and ADR (refund, credit);
    /// allocating an advance posts GL Dr 2201 / Cr 1216 with NO new
    /// party-ledger row, so the allocated base amount (restated at
    /// the advance row's own base ratio) leaves both subledger sides.
    /// Withholding payable (2215) is not part of the supplier
    /// subledger and is deliberately excluded.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> AccountsPayableReconciliationAsync(
        DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            WITH party AS (
                SELECT COALESCE(SUM(CASE WHEN COALESCE(l.doc_kind, '') IN ('ADV', 'ADR') THEN 0
                                         ELSE COALESCE(l.base_credit, l.credit) -
                                              COALESCE(l.base_debit, l.debit) END), 0) AS PayableParty,
                       COALESCE(SUM(CASE WHEN COALESCE(l.doc_kind, '') IN ('ADV', 'ADR')
                                         THEN COALESCE(l.base_debit, l.debit) -
                                              COALESCE(l.base_credit, l.credit)
                                         ELSE 0 END), 0) AS AdvanceParty
                FROM party_ledger l
                WHERE l.company_id = $company AND l.party_kind = 'S'
                  AND l.entry_date <= $asOf
            ),
            allocated AS (
                SELECT COALESCE(SUM(pa.amount *
                           CASE WHEN COALESCE(adv.debit, 0) = 0 THEN 1
                                ELSE COALESCE(adv.base_debit, adv.debit) / adv.debit END), 0)
                           AS AllocatedBase
                FROM payment_allocations pa
                INNER JOIN party_ledger adv
                  ON adv.ledger_id = pa.payment_ledger_id
                 AND adv.company_id = pa.company_id
                 AND adv.party_kind = 'S' AND adv.doc_kind = 'ADV'
                WHERE pa.company_id = $company
                  AND COALESCE(pa.source_kind, 'PAYMENT') = 'ADVANCE'
                  AND substr(CAST(pa.allocated_at AS TEXT), 1, 10) <= $asOfText
            ),
            gl_control AS (
                SELECT COALESCE(SUM(CASE WHEN a.account_code = '1216' THEN 0
                                         ELSE COALESCE(l.base_credit, l.credit) -
                                              COALESCE(l.base_debit, l.debit) END), 0) AS GlBalanceBase,
                       COALESCE(SUM(CASE WHEN a.account_code = '1216'
                                         THEN COALESCE(l.base_debit, l.debit) -
                                              COALESCE(l.base_credit, l.credit)
                                         ELSE 0 END), 0) AS AdvanceGlBase
                FROM journal_entries j
                INNER JOIN companies co ON co.company_id = j.company_id
                INNER JOIN journal_entry_lines l ON l.journal_entry_id = j.journal_entry_id
                INNER JOIN chart_of_accounts a
                  ON a.account_id = l.account_id AND a.company_id = j.company_id
                WHERE co.company_code = $company
                  AND (a.account_code IN ('2201', '1216')
                       OR a.account_code IN (
                            SELECT DISTINCT p.gl_account_code FROM parties p
                            WHERE p.company_id = $company AND p.kind = 'S'
                              AND COALESCE(p.gl_account_code, '') NOT IN ('', '1216')))
                  AND j.status IN (1, 2)
                  AND j.entry_date <= $asOf
            )
            SELECT party.PayableParty - allocated.AllocatedBase AS SubledgerBase,
                   gl_control.GlBalanceBase,
                   party.PayableParty - allocated.AllocatedBase
                       - gl_control.GlBalanceBase AS DifferenceBase,
                   party.AdvanceParty - allocated.AllocatedBase AS AdvanceSubledgerBase,
                   gl_control.AdvanceGlBase,
                   party.AdvanceParty - allocated.AllocatedBase
                       - gl_control.AdvanceGlBase AS AdvanceDifferenceBase
            FROM party CROSS JOIN allocated CROSS JOIN gl_control;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$asOf", DateStart(asOf)),
            ("$asOfText", FmtDate(asOf)));
    }

    /// <summary>
    /// W8 reconciliation (b): the stock valuation total against the
    /// inventory control accounts in the GL, as of the given date.
    /// The valuation side is the movement ledger's SIGNED cost_amount
    /// (the engine's own figure: receipts positive, issues negative,
    /// landed-cost adjustments carry cost with no quantity, so a
    /// qty x unit_cost recomputation silently dropped landed cost);
    /// rows written before cost_amount existed fall back to
    /// (qty_in - qty_out) x unit_cost. The GL control set is
    /// 1203 Inventory / 1211 WIP / 1212 Finished Goods.
    ///
    /// 1215 Stock Delivered But Not Billed is reconciled SEPARATELY
    /// (DeliveredNotBilledGlBase beside DeliveredMovementCostBase):
    /// a posted delivery already issues the goods out of the movement
    /// ledger (Dr 1215 / Cr 1203), so pooling 1215 into the control
    /// total double-counted every delivered-but-unbilled position.
    /// DeliveredMovementCostBase is the gross DLV movement cost;
    /// its excess over the 1215 GL balance is the part already
    /// relieved by linked invoices (and delivery returns), which
    /// post GL only and write no movement.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> InventoryReconciliationAsync(
        DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = """
            WITH valuation AS (
                -- As-of valuation from the movement ledger, not the
                -- current balance snapshot: a past as-of date must
                -- value the stock that existed then.
                SELECT COALESCE(SUM(COALESCE(m.cost_amount,
                    (COALESCE(m.qty_in, 0) - COALESCE(m.qty_out, 0)) * COALESCE(m.unit_cost, 0))), 0)
                           AS ValuationBase,
                       COALESCE(-SUM(CASE WHEN m.movement_type = 'DLV'
                                          THEN COALESCE(m.cost_amount,
                                              (COALESCE(m.qty_in, 0) - COALESCE(m.qty_out, 0))
                                                  * COALESCE(m.unit_cost, 0))
                                          ELSE 0 END), 0) AS DeliveredMovementCostBase
                FROM item_stock_movements m
                WHERE m.company_id = $company AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
                  AND CAST(m.movement_date AS TEXT) <= $asOfText
            ),
            gl_control AS (
                SELECT COALESCE(SUM(CASE WHEN a.account_code = '1215' THEN 0
                                         ELSE COALESCE(l.base_debit, l.debit) -
                                              COALESCE(l.base_credit, l.credit) END), 0) AS GlBalanceBase,
                       COALESCE(SUM(CASE WHEN a.account_code = '1215'
                                         THEN COALESCE(l.base_debit, l.debit) -
                                              COALESCE(l.base_credit, l.credit)
                                         ELSE 0 END), 0) AS DeliveredNotBilledGlBase
                FROM journal_entries j
                INNER JOIN companies co ON co.company_id = j.company_id
                INNER JOIN journal_entry_lines l ON l.journal_entry_id = j.journal_entry_id
                INNER JOIN chart_of_accounts a
                  ON a.account_id = l.account_id AND a.company_id = j.company_id
                WHERE co.company_code = $company
                  AND a.account_code IN ('1203', '1211', '1212', '1215')
                  AND j.status IN (1, 2)
                  AND j.entry_date <= $asOf
            )
            SELECT valuation.ValuationBase AS SubledgerBase,
                   gl_control.GlBalanceBase,
                   valuation.ValuationBase - gl_control.GlBalanceBase AS DifferenceBase,
                   valuation.DeliveredMovementCostBase,
                   gl_control.DeliveredNotBilledGlBase,
                   valuation.DeliveredMovementCostBase
                       - gl_control.DeliveredNotBilledGlBase AS DeliveredNotBilledDifferenceBase
            FROM valuation CROSS JOIN gl_control;
            """;
        if (DatabaseRuntime.IsPostgreSql())
            sql = sql.Replace("CAST(m.is_deleted AS TEXT) IN ('0', 'false')", "m.is_deleted = FALSE", StringComparison.Ordinal);
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$asOf", DateStart(asOf)),
            ("$asOfText", FmtDate(asOf)));
    }

    /// <summary>
    /// Y2 exception (b): posted purchase invoices that have NO rows in
    /// purchase_receipt_invoice_matches (migration 078) — the manual
    /// InvoiceWin/InvRepo path creates such invoices whenever the
    /// three-way-match policy is off, and nothing flagged them before.
    /// The match check keys on the invoice doc_id alone: doc_id is the
    /// table's primary key, unique across both company-key spellings
    /// (code for the manual path, Guid for the chain path). Company scope
    /// uses the dual-key companies join, as in PurchaseInvoiceListAsync.
    /// Amounts are document currency plus the base-currency restatement
    /// (grand_total × exchange_rate), the report family's base basis.
    /// </summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> InvoicedWithoutReceiptAsync(
        DateTime asOf, CancellationToken ct)
        => InvoicedWithoutReceiptAsync(null, asOf, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> InvoicedWithoutReceiptAsync(
        DateTime? from, DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        var fromFilter = from.HasValue ? "AND d.doc_date >= $from" : string.Empty;
        var sql = $"""
            SELECT d.doc_no AS InvoiceNo,
                   d.doc_date AS InvoiceDate,
                   COALESCE(s.code, '') AS SupplierCode,
                   COALESCE(NULLIF(s.name_en, ''), s.name_ar, d.party_name, '') AS SupplierName,
                   COALESCE(d.currency_code, '') AS CurrencyCode,
                   COALESCE(d.grand_total, 0) AS InvoiceAmount,
                   COALESCE(d.grand_total, 0) * COALESCE(NULLIF(d.exchange_rate, 0), 1) AS InvoiceBaseAmount,
                   COALESCE(d.paid_amount, 0) AS PaidAmount
            FROM purchase_documents d
            INNER JOIN companies co
              ON co.company_code = $company
             AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                  OR d.company_id = co.company_code)
            LEFT JOIN parties s
              ON s.ledger_id = d.party_id AND s.company_id = $company AND s.kind = 'S'
            WHERE d.doc_kind = 'PUR'
              AND d.status = 'Posted'
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              {fromFilter}
              AND d.doc_date <= $asOf
              AND NOT EXISTS (
                    SELECT 1 FROM purchase_receipt_invoice_matches m
                    WHERE m.invoice_doc_id = d.doc_id)
            ORDER BY d.doc_date, d.doc_no;
            """;
        var args = new List<(string, object?)>
        {
            ("$company", Company),
            ("$asOf", FmtDate(asOf))
        };
        if (from.HasValue)
            args.Add(("$from", FmtDate(from.Value)));
        return await QueryAsync(sql, ct, args.ToArray());
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PartyAgingAsync(
        bool customers, CancellationToken ct)
        => await PartyAgingAsync(customers, AppClock.Today, ct);

    /// <summary>
    /// Y3: the entry-date aging gains an as-of date — entries after the
    /// as-of date are excluded and ages are measured against it, so a past
    /// period-end aging can be reproduced exactly. The no-as-of overload
    /// above keeps the historical "age against today" behaviour for the
    /// customer side.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PartyAgingAsync(
        bool customers, DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        var partyKind = customers ? "C" : "S";
        // Step 4: canonical parties store, joined on ledger_id; the aged
        // amount is oriented per kind (suppliers age their payables,
        // credit - debit — RP-2). Day difference is provider-aware
        // (julianday is SQLite-only — report-family R-5).
        // Step 7: aging buckets are BASE amounts — a foreign invoice
        // ages at its converted value, not its face value.
        var amount = customers ? "COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit)" : "COALESCE(l.base_credit, l.credit) - COALESCE(l.base_debit, l.debit)";
        // W1 (migration 095): aging is DUE-DATE based when the ledger
        // row's source document carries a due_date (doc_date +
        // credit_days on SAL/PUR invoices); legacy rows without one fall
        // back to the ledger entry date. The document join is on doc_id
        // alone — doc_id is a table-wide identity, unique across
        // companies — because documents key the company by Guid while
        // party_ledger keys it by code.
        var docTable = customers ? "sales_documents" : "purchase_documents";
        // due_date exists only on sales_documents (migration 095);
        // supplier aging keeps the entry-date basis.
        var ageBasis = customers ? "COALESCE(d.due_date, l.entry_date)" : "l.entry_date";
        var ageDays = DatabaseRuntime.IsPostgreSql()
            ? $"(CAST($asOf AS DATE) - CAST({ageBasis} AS DATE))"
            : $"(julianday($asOf) - julianday({ageBasis}))";
        var sql = $"""
            SELECT p.code AS Code,
                   COALESCE(NULLIF(p.name_en, ''), p.name_ar, '') AS Name,
                   COALESCE(SUM(CASE WHEN {ageDays} <= 30 THEN {amount} ELSE 0 END), 0) AS Bucket0_30,
                   COALESCE(SUM(CASE WHEN {ageDays} > 30 AND {ageDays} <= 60 THEN {amount} ELSE 0 END), 0) AS Bucket31_60,
                   COALESCE(SUM(CASE WHEN {ageDays} > 60 AND {ageDays} <= 90 THEN {amount} ELSE 0 END), 0) AS Bucket61_90,
                   COALESCE(SUM(CASE WHEN {ageDays} > 90 THEN {amount} ELSE 0 END), 0) AS Bucket90Plus,
                   COALESCE(SUM({amount}), 0) AS Balance
            FROM parties p
            LEFT JOIN party_ledger l
              ON l.party_id = p.ledger_id AND l.company_id = p.company_id AND l.party_kind = $pk
             AND l.entry_date <= $asOf
            LEFT JOIN {docTable} d
              ON d.doc_id = l.doc_id
            WHERE p.company_id = $company AND p.kind = $pk AND CAST(p.is_deleted AS TEXT) IN ('0', 'false') AND CAST(p.is_active AS TEXT) IN ('1', 'true')
            GROUP BY p.code, p.name_en, p.name_ar
            HAVING ABS(COALESCE(SUM({amount}), 0)) > 0.0001
            ORDER BY p.code;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$pk", partyKind), ("$asOf", FmtDate(asOf)));
    }

    /// <summary>
    /// Y3: open purchase invoices aged by DUE DATE as of a given date —
    /// one row per invoice (ERPNext Accounts Payable shape), not a
    /// supplier-level ledger aggregate. The due date is
    /// purchase_documents.due_date (migration 109), falling back to the
    /// document date for invoices that predate the column. Open amount is
    /// the stored grand_total − paid_amount; buckets and DaysOverdue are
    /// computed in SQL from the as-of date with the provider-aware day
    /// difference, on the BASE amount (open × exchange_rate), matching
    /// the entry-date mode's base basis. An invoice not yet due has
    /// negative DaysOverdue and lands in the 0-30 bucket.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PayableDueDateAgingAsync(
        DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        var daysOverdue = DatabaseRuntime.IsPostgreSql()
            ? "(CAST($asOf AS DATE) - CAST(COALESCE(d.due_date, d.doc_date) AS DATE))"
            : "CAST(julianday($asOf) - julianday(COALESCE(d.due_date, d.doc_date)) AS INTEGER)";
        var sql = $"""
            SELECT d.doc_no AS InvoiceNo,
                   d.doc_date AS InvoiceDate,
                   COALESCE(d.due_date, d.doc_date) AS DueDate,
                   COALESCE(s.code, '') AS SupplierCode,
                   COALESCE(NULLIF(s.name_en, ''), s.name_ar, d.party_name, '') AS SupplierName,
                   COALESCE(d.currency_code, '') AS CurrencyCode,
                   COALESCE(d.grand_total, 0) - COALESCE(d.paid_amount, 0) AS OpenAmount,
                   (COALESCE(d.grand_total, 0) - COALESCE(d.paid_amount, 0))
                       * COALESCE(NULLIF(d.exchange_rate, 0), 1) AS OpenBaseAmount,
                   {daysOverdue} AS DaysOverdue,
                   CASE WHEN {daysOverdue} <= 30 THEN 'Bucket0_30'
                        WHEN {daysOverdue} <= 60 THEN 'Bucket31_60'
                        WHEN {daysOverdue} <= 90 THEN 'Bucket61_90'
                        ELSE 'Bucket90Plus' END AS Bucket
            FROM purchase_documents d
            INNER JOIN companies co
              ON co.company_code = $company
             AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                  OR d.company_id = co.company_code)
            LEFT JOIN parties s
              ON s.ledger_id = d.party_id AND s.company_id = $company AND s.kind = 'S'
            WHERE d.doc_kind = 'PUR'
              AND d.status = 'Posted'
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND d.doc_date <= $asOf
              AND COALESCE(d.grand_total, 0) - COALESCE(d.paid_amount, 0) > 0.0001
            ORDER BY COALESCE(d.due_date, d.doc_date), d.doc_no;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$asOf", FmtDate(asOf)));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemProfitabilityAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => ItemProfitabilityAsync(from, to, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemProfitabilityAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        // Step 6: Cost/Profit/MarginPct added — cost is the engine's
        // movement cost_amount per item (net of returns), so this
        // report finally shows profitability instead of revenue only.
        // Sales returns net against qty/revenue/cost.
        // S2-R1: revenue/tax/total are base-currency (line amount *
        // exchange_rate) so Profit compares like with like against
        // the base-currency movement cost. With a sales filter set,
        // the cost side is scoped through the movement's document
        // (doc_no + kind, unique per company); unfiltered it keeps
        // the legacy all-movements basis.
        var costScope = flt is { IsEmpty: false }
            ? $"""
              INNER JOIN sales_documents sd
                ON EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(sd.company_id AS TEXT) OR sd.company_id = co.company_code)) AND sd.doc_no = mv.document_no
               AND sd.doc_kind = mv.movement_type AND sd.status = 'Posted'
               AND CAST(sd.is_deleted AS TEXT) IN ('0', 'false')
              {SalWhere("sd")}
              """
            : string.Empty;
        var sql = PgBoolFix($"""
            SELECT agg.ItemCode AS ItemCode,
                   agg.ItemName AS ItemName,
                   agg.QtySold AS QtySold,
                   agg.Revenue AS Revenue,
                   agg.Tax AS Tax,
                   agg.Total AS Total,
                   COALESCE(c.Cost, 0) AS Cost,
                   agg.Revenue - COALESCE(c.Cost, 0) AS Profit,
                   CASE WHEN agg.Revenue = 0 THEN 0
                        ELSE (agg.Revenue - COALESCE(c.Cost, 0)) / agg.Revenue END AS MarginPct
            FROM (
                SELECT COALESCE(l.item_code, '') AS ItemCode,
                       COALESCE(l.description, '') AS ItemName,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty ELSE l.qty END), 0) AS QtySold,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                    * {SalRate("d")}), 0) AS Revenue,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_tax ELSE l.line_tax END
                                    * {SalRate("d")}), 0) AS Tax,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_total ELSE l.line_total END
                                    * {SalRate("d")}), 0) AS Total
                FROM sales_document_lines l
                INNER JOIN sales_documents d ON d.doc_id = l.doc_id
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code))
                  AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
                  AND d.status = 'Posted'
                  AND d.doc_kind IN ('SAL','POS','SRT')
                  AND d.doc_date >= $from AND d.doc_date <= $to
                {SalWhere("d")}
                GROUP BY l.item_code, l.description
            ) agg
            LEFT JOIN (
                SELECT mm.code AS code, -SUM(mv.cost_amount) AS Cost
                FROM item_stock_movements mv
                INNER JOIN items mm ON mm.company_id = mv.company_id AND mm.item_id = mv.item_id
                {costScope}
                WHERE mv.company_id = $company AND CAST(mv.is_deleted AS TEXT) IN ('0', 'false')
                  AND mv.movement_type IN ('SAL', 'POS', 'SRT')
                  AND mv.movement_date >= $from AND mv.movement_date < $toEx
                GROUP BY mm.code
            ) c ON c.code = agg.ItemCode
            ORDER BY Revenue DESC;
            """);
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company),
            ("$from", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$to", to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$toEx", DateEndExclusive(to))));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> StockAdjustmentsAsync(
        string? itemSearch,
        string? warehouseId,
        string? documentNo,
        DateTime from,
        DateTime to,
        CancellationToken ct)
    {
        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var sql = $"""
            SELECT sm.movement_date AS MoveDate,
                   sm.movement_type AS MoveType,
                   COALESCE(sm.document_no, '') AS DocNo,
                   COALESCE(w.warehouse_code, CAST(sm.warehouse_id AS TEXT)) AS Warehouse,
                   COALESCE(w.warehouse_name_ar, '') AS WarehouseName,
                   COALESCE(w.warehouse_name_en, '') AS WarehouseNameEn,
                   COALESCE(m.code, CAST(sm.item_id AS TEXT)) AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COALESCE(sm.qty_in, 0) AS QtyIn,
                   COALESCE(sm.qty_out, 0) AS QtyOut,
                   COALESCE(sm.unit_cost, 0) AS UnitCost,
                   COALESCE(sm.note, '') AS Note
            FROM item_stock_movements sm
            LEFT JOIN warehouses w
              ON w.company_id = sm.company_id AND w.warehouse_id = sm.warehouse_id
            LEFT JOIN items m
              ON m.company_id = sm.company_id AND m.item_id = sm.item_id
            WHERE sm.company_id = $company
              AND CAST(sm.is_deleted AS TEXT) IN ('0', 'false')
              AND {StockedOnly()} AND {ItemNotDeleted()}
              AND sm.movement_type IN ('ADJ', 'COUNT_CLOSE')
              AND sm.movement_date >= $from AND sm.movement_date < $to
              AND ($mat = '' OR LOWER(COALESCE(m.code, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.name, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.name, '')) LIKE '%' || LOWER($mat) || '%')
              AND ($doc = '' OR COALESCE(sm.document_no, '') LIKE '%' || $doc || '%')
            """;
        if (DatabaseRuntime.IsPostgreSql())
            sql = sql.Replace("CAST(sm.is_deleted AS TEXT) IN ('0', 'false')", "sm.is_deleted = FALSE", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(warehouseId))
            sql += " AND CAST(sm.warehouse_id AS TEXT) = $wh";
        sql += " ORDER BY sm.movement_date DESC, sm.stock_movement_id DESC;";
        var args = new List<(string Name, object? Value)>
        {
            ("$company", Company),
            ("$from", DateStart(from)),
            ("$to", DateEndExclusive(to)),
            ("$mat", itemSearch ?? string.Empty),
            ("$doc", documentNo ?? string.Empty)
        };
        if (!string.IsNullOrWhiteSpace(warehouseId))
            args.Add(("$wh", warehouseId));
        return await QueryAsync(sql, ct, args.ToArray());
    }

    public static IReadOnlyList<KeyValuePair<string, string>> WarehouseChoices()
    {
        DocSchema.Ensure();
        var sql = """
            SELECT warehouse_id,
                   CAST(COALESCE(warehouse_code, 0) AS TEXT),
                   COALESCE(warehouse_name_ar, ''),
                   COALESCE(warehouse_name_en, '')
            FROM warehouses
            WHERE company_id = $company AND CAST(is_deleted AS TEXT) IN ('0', 'false') AND CAST(is_active AS TEXT) IN ('1', 'true')
            ORDER BY warehouse_code;
            """;
        // warehouses flags are INTEGER on PostgreSQL: keep the neutral
        // CAST form (valid for INTEGER and BOOLEAN alike).

        var rows = QueryAsync(sql, CancellationToken.None, ("$company", Company))
            .GetAwaiter().GetResult();
        var list = new List<KeyValuePair<string, string>> { new("", "—") };
        foreach (var row in rows)
        {
            var values = row.Values.ToArray();
            if (values.Length >= 4)
            {
                var code = Convert.ToString(values[1], CultureInfo.InvariantCulture) ?? "";
                var nameAr = Convert.ToString(values[2], CultureInfo.InvariantCulture) ?? "";
                var nameEn = Convert.ToString(values[3], CultureInfo.InvariantCulture) ?? "";
                var name = string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                    || string.IsNullOrWhiteSpace(nameEn)
                    ? nameAr
                    : nameEn;
                list.Add(new(
                    Convert.ToString(values[0], CultureInfo.InvariantCulture) ?? "",
                    $"{code} — {name}"));
            }
        }
        return list;
    }

    // Sales filter choices (S2-R1): master code + display name, first
    // row empty = all. Same shape as WarehouseChoices.
    public static IReadOnlyList<KeyValuePair<string, string>> CustomerChoices()
        => MasterChoices("""
            SELECT code, COALESCE(name_ar, ''), COALESCE(name_en, '')
            FROM parties
            WHERE company_id = $company AND kind = 'C'
              AND CAST(is_deleted AS TEXT) IN ('0', 'false') AND CAST(is_active AS TEXT) IN ('1', 'true')
            ORDER BY code;
            """);

    public static IReadOnlyList<KeyValuePair<string, string>> SupplierChoices()
        => MasterChoices("""
            SELECT code, COALESCE(name_ar, ''), COALESCE(name_en, '')
            FROM parties
            WHERE company_id = $company AND kind = 'S'
              AND CAST(is_deleted AS TEXT) IN ('0', 'false') AND CAST(is_active AS TEXT) IN ('1', 'true')
            ORDER BY code;
            """);

    public static IReadOnlyList<KeyValuePair<string, string>> RepChoices()
        => MasterChoices("""
            SELECT code, COALESCE(name_ar, ''), COALESCE(name_en, '')
            FROM sales_reps
            WHERE company_id = $company
              AND CAST(is_deleted AS TEXT) IN ('0', 'false') AND CAST(is_active AS TEXT) IN ('1', 'true')
            ORDER BY code;
            """);

    public static IReadOnlyList<KeyValuePair<string, string>> CostCenterChoices()
        => MasterChoices("""
            SELECT code, COALESCE(name_ar, ''), COALESCE(name_en, '')
            FROM cost_centers
            WHERE company_id = $company
              AND CAST(is_deleted AS TEXT) IN ('0', 'false') AND CAST(is_active AS TEXT) IN ('1', 'true')
            ORDER BY code;
            """);

    public static IReadOnlyList<KeyValuePair<string, string>> CurrencyChoices()
        => MasterChoices("""
            SELECT code, COALESCE(name_ar, ''), COALESCE(name_en, '')
            FROM currencies
            WHERE company_id = $company
              AND CAST(is_deleted AS TEXT) IN ('0', 'false') AND CAST(is_active AS TEXT) IN ('1', 'true')
            ORDER BY code;
            """);

    public static IReadOnlyList<KeyValuePair<string, string>> ItemGroupChoices()
        => MasterChoices("""
            SELECT group_code, COALESCE(group_name, ''), COALESCE(group_name_en, '')
            FROM item_groups
            WHERE company_id = $company
              AND kind = 'itemsGroup'
              AND CAST(is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY group_code;
            """);

    /// <summary>Class (صنف) filter choices: kind='class' only,
    /// never items groups (owner 2026-12-18).</summary>
    public static IReadOnlyList<KeyValuePair<string, string>> ClassChoices()
        => MasterChoices("""
            SELECT group_code, COALESCE(group_name, ''), COALESCE(group_name_en, '')
            FROM item_groups
            WHERE company_id = $company
              AND kind = 'class'
              AND CAST(is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY group_code;
            """);

    private static List<KeyValuePair<string, string>> MasterChoices(string sql)
    {
        DocSchema.Ensure();
        // Callers mix INTEGER-flag tables (sales_reps, currencies,
        // item_groups) with BOOLEAN-flag tables (parties, cost_centers)
        // on PostgreSQL, so the neutral CAST form stays as written.
        var rows = QueryAsync(sql, CancellationToken.None, ("$company", Company))
            .GetAwaiter().GetResult();
        var list = new List<KeyValuePair<string, string>> { new("", "—") };
        foreach (var row in rows)
        {
            var values = row.Values.ToArray();
            if (values.Length < 3) continue;
            var code = Convert.ToString(values[0], CultureInfo.InvariantCulture) ?? "";
            var nameAr = Convert.ToString(values[1], CultureInfo.InvariantCulture) ?? "";
            var nameEn = Convert.ToString(values[2], CultureInfo.InvariantCulture) ?? "";
            // CurrentUICulture carries the app language
            // (LangDirSv.ApplyCulture) without touching WPF types,
            // so headless harnesses can call the choice queries.
            var name = string.Equals(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName, "ar", StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrWhiteSpace(nameEn)
                ? nameAr
                : nameEn;
            list.Add(new(code, string.IsNullOrWhiteSpace(name) ? code : $"{code} — {name}"));
        }
        return list;
    }

    // ==================================================================
    // Chunk E (ribbon completion RS-11): report query methods.
    // Every method is a real, company-scoped, parameterized query over
    // existing tables. Tables owned by parallel chunks (cheques 033,
    // mfg_orders 034, targets/banks 031/036) are queried with the agreed
    // column contract; QueryAsync returns an empty set while those
    // migrations are absent, and the windows fall back where specified.
    // ==================================================================

    private static string FmtDate(DateTime v) => v.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string PgBoolFix(string sql)
        => DatabaseRuntime.IsPostgreSql()
            ? sql.Replace("CAST(is_deleted AS TEXT) IN ('0', 'false')", "is_deleted = FALSE", StringComparison.Ordinal)
                 .Replace("CAST(is_service AS TEXT) IN ('1', 'true')", "is_service = TRUE", StringComparison.Ordinal)
                 .Replace("CAST(has_expiry AS TEXT) IN ('1', 'true')", "has_expiry = TRUE", StringComparison.Ordinal)
                 .Replace("CAST(is_active AS TEXT) IN ('1', 'true')", "is_active = TRUE", StringComparison.Ordinal)
            : sql;

    // Cash/bank GL accounts are the stable account_role CASH/BANK
    // (migration 183 backfill; template seeding sets it for new
    // companies). The previous English-name guess (cash/bank/box)
    // broke on renamed or non-English charts and matched unrelated
    // accounts (issue 39).
    private const string CashAccountSql =
        "(COALESCE(a.account_role, '') IN ('CASH', 'BANK'))";
    private const string BankAccountSql =
        "(COALESCE(a.account_role, '') = 'BANK')";

    // ---------------- Inventory ----------------

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> EndOfPeriodAsync(
        DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        // Every stocked item appears (owner 2026-12-16:
        // year-end inventory missing items): items with no
        // movement yet were dropped by the movements-only FROM.
        // They show with their card quantity/cost as the balance.
        var sql = PgBoolFix("""
            SELECT COALESCE(w.warehouse_code, CAST(agg.warehouse_id AS TEXT), '') AS Warehouse,
                   COALESCE(m.code, '') AS ItemCode,
                   COALESCE(NULLIF(m.name,''), NULLIF(m.short_name,''), m.code) AS ItemName,
                   COALESCE(NULLIF(m.default_unit,''), m.unit1, '') AS Unit,
                   COALESCE(agg.QtyIn, 0) AS QtyIn,
                   COALESCE(agg.QtyOut, 0) AS QtyOut,
                   COALESCE(agg.Balance, m.qty_on_hand, 0) AS Balance,
                   COALESCE(agg.AvgCost, m.avg_cost, m.cost, 0) AS AvgCost,
                   COALESCE(agg.Value, COALESCE(m.qty_on_hand, 0) * COALESCE(m.avg_cost, m.cost, 0)) AS Value
            FROM items m
            LEFT JOIN (
                SELECT sm.item_id, sm.warehouse_id,
                       SUM(sm.qty_in) AS QtyIn, SUM(sm.qty_out) AS QtyOut,
                       SUM(sm.qty_in - sm.qty_out) AS Balance,
                       CASE WHEN SUM(sm.qty_in - sm.qty_out) = 0 THEN 0
                            ELSE SUM(COALESCE(sm.cost_amount, (sm.qty_in - sm.qty_out) * sm.unit_cost)) / SUM(sm.qty_in - sm.qty_out) END AS AvgCost,
                       SUM(COALESCE(sm.cost_amount, (sm.qty_in - sm.qty_out) * sm.unit_cost)) AS Value
                FROM item_stock_movements sm
                WHERE sm.company_id = $company AND CAST(sm.is_deleted AS TEXT) IN ('0', 'false') AND sm.movement_date < $asof
                GROUP BY sm.item_id, sm.warehouse_id
            ) agg ON agg.item_id = m.item_id
            LEFT JOIN warehouses w ON w.company_id = m.company_id AND w.warehouse_id = agg.warehouse_id
            WHERE m.company_id = $company AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
              AND CAST(m.is_service AS TEXT) IN ('0', 'false')
              AND CAST(m.is_stocked AS TEXT) IN ('1', 'true')
            ORDER BY Warehouse, ItemCode;
            """);
        // Step 6: Value is the sum of the engine's signed cost_amount
        // (legacy rows fall back to qty x recorded unit_cost), and the
        // as-of boundary is end-exclusive like every other report here —
        // the old '<= date' form dropped same-day movements whose
        // timestamps carried a time component on PostgreSQL, which is
        // how this report disagreed with Stock Balances (70 vs 40).
        return await QueryAsync(sql, ct, ("$company", Company), ("$asof", DateEndExclusive(asOf)));
    }

    /// <summary>Item movement chart series (owner 2026-12-25):
    /// monthly quantities per operation family for ONE searched
    /// item (or all when blank), warehouse-scoped, with running
    /// stock balance (opening balance before the period included),
    /// weighted average price/cost and movement value. Offers
    /// (QUO), sales orders (SO) and purchase orders (PO) come from
    /// document lines — they never move stock, so they are their
    /// own series, never mixed into the balance. Service items
    /// have no stock movements; their sales/purchases still chart
    /// from posted document lines via the movement ledger union in
    /// ItemMovesAsync, so here the ledger is the source and a
    /// service item honestly shows only document series.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemMovementChartAsync(
        string? itemSearch, string? warehouseId,
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var pg = DatabaseRuntime.IsPostgreSql();
        var notDeleted = pg ? "FALSE" : "0";
        string Fam(string codes, string qty) =>
            $"COALESCE(SUM(CASE WHEN sm.movement_type IN ({codes}) THEN {qty} ELSE 0 END), 0)";
        var sql = PgBoolFix($"""
            SELECT COALESCE(m.code, '') AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   substr(CAST(sm.movement_date AS TEXT), 1, 7) AS Month,
                   {Fam("'SAL','POS'", "sm.qty_out")} AS Sales,
                   {Fam("'PUR'", "sm.qty_in")} AS Purchases,
                   {Fam("'SRT'", "sm.qty_in")} AS SalesReturns,
                   {Fam("'PRT'", "sm.qty_out")} AS PurchaseReturns,
                   {Fam("'ENT','OPN'", "sm.qty_in")} AS StockIn,
                   {Fam("'EXT'", "sm.qty_out")} AS StockOut,
                   {Fam("'TRANSFER_IN','TRANSFER_OUT','TRN'", "sm.qty_in + sm.qty_out")} AS Transfers,
                   {Fam("'ADJ','COUNT_CLOSE','CNT'", "sm.qty_in - sm.qty_out")} AS Adjustments,
                   COALESCE(SUM(sm.qty_in - sm.qty_out), 0) AS NetQty,
                   COALESCE(SUM(ABS(COALESCE(sm.cost_amount,
                       (sm.qty_in - sm.qty_out) * sm.unit_cost))), 0) AS Value,
                   CASE WHEN SUM(sm.qty_in + sm.qty_out) = 0 THEN 0
                        ELSE SUM((sm.qty_in + sm.qty_out) * COALESCE(sm.valuation_rate, sm.unit_cost, 0))
                             / SUM(sm.qty_in + sm.qty_out) END AS AvgPrice,
                   COUNT(*) AS MoveCount
            FROM item_stock_movements sm
            LEFT JOIN items m ON m.company_id = sm.company_id AND m.item_id = sm.item_id
            WHERE sm.company_id = $company AND sm.is_deleted = {notDeleted}
              AND {ItemNotDeleted()}
              AND sm.movement_date >= $from AND sm.movement_date < $toEx
              AND ($mat = '' OR LOWER(COALESCE(m.code,'')) = LOWER($mat)
                   OR LOWER(COALESCE(m.name,'')) LIKE '%' || LOWER($mat) || '%')
              AND ($wh = '' OR CAST(sm.warehouse_id AS TEXT) = $wh)
            GROUP BY m.code, m.name, substr(CAST(sm.movement_date AS TEXT), 1, 7)
            ORDER BY Month;
            """);
        var rows = await QueryAsync(sql, ct, ("$company", Company),
            ("$from", DateStart(from)), ("$toEx", DateEndExclusive(to)),
            ("$mat", itemSearch ?? string.Empty),
            ("$wh", warehouseId ?? string.Empty));

        // Opening balance before the period, same scope.
        var openSql = PgBoolFix($"""
            SELECT COALESCE(SUM(sm.qty_in - sm.qty_out), 0) AS Opening
            FROM item_stock_movements sm
            LEFT JOIN items m ON m.company_id = sm.company_id AND m.item_id = sm.item_id
            WHERE sm.company_id = $company AND sm.is_deleted = {notDeleted}
              AND {ItemNotDeleted()} AND sm.movement_date < $from
              AND ($mat = '' OR LOWER(COALESCE(m.code,'')) = LOWER($mat)
                   OR LOWER(COALESCE(m.name,'')) LIKE '%' || LOWER($mat) || '%')
              AND ($wh = '' OR CAST(sm.warehouse_id AS TEXT) = $wh);
            """);
        var openingRows = await QueryAsync(openSql, ct, ("$company", Company),
            ("$from", DateStart(from)),
            ("$mat", itemSearch ?? string.Empty),
            ("$wh", warehouseId ?? string.Empty));
        var balance = openingRows.Count > 0
            ? Convert.ToDecimal(openingRows[0].GetValueOrDefault("Opening") ?? 0,
                CultureInfo.InvariantCulture)
            : 0m;

        // Document series: offers / sales orders / purchase orders.
        async Task<Dictionary<string, decimal>> DocSeries(
            string table, string lines, string kind)
        {
            var docSql = $"""
                SELECT substr(CAST(d.doc_date AS TEXT), 1, 7) AS Month,
                       COALESCE(SUM(l.qty), 0) AS Qty
                FROM {lines} l
                JOIN {table} d ON d.doc_id = l.doc_id
                LEFT JOIN items m ON m.company_id = d.company_id AND m.item_id = l.item_id
                WHERE d.company_id = $company AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
                  AND d.doc_kind = $kind
                  AND d.doc_date >= $from AND d.doc_date < $toEx
                  AND ($mat = '' OR LOWER(COALESCE(m.code, l.item_code, '')) = LOWER($mat)
                       OR LOWER(COALESCE(m.name, l.description, '')) LIKE '%' || LOWER($mat) || '%')
                  AND ($wh = '' OR CAST(COALESCE(l.warehouse_id, d.warehouse_id) AS TEXT) = $wh)
                GROUP BY substr(CAST(d.doc_date AS TEXT), 1, 7);
                """;
            var docRows = await QueryAsync(docSql, ct, ("$company", Company),
                ("$kind", kind), ("$from", DateStart(from)),
                ("$toEx", DateEndExclusive(to)),
                ("$mat", itemSearch ?? string.Empty),
                ("$wh", warehouseId ?? string.Empty));
            return docRows.ToDictionary(
                r => Convert.ToString(r.GetValueOrDefault("Month"),
                    CultureInfo.InvariantCulture) ?? string.Empty,
                r => Convert.ToDecimal(r.GetValueOrDefault("Qty") ?? 0,
                    CultureInfo.InvariantCulture),
                StringComparer.Ordinal);
        }
        var offers = await DocSeries("sales_documents", "sales_document_lines", "QUO");
        var salesOrders = await DocSeries("sales_documents", "sales_document_lines", "SO");
        var purchaseOrders = await DocSeries(
            "purchase_documents", "purchase_document_lines", "PO");

        // Merge into one row per month across the whole period so
        // the graph axis is continuous even in quiet months.
        var byMonth = new Dictionary<string, Dictionary<string, object?>>(
            StringComparer.Ordinal);
        foreach (var row in rows)
        {
            var month = Convert.ToString(row.GetValueOrDefault("Month"),
                CultureInfo.InvariantCulture) ?? string.Empty;
            if (!byMonth.TryGetValue(month, out var merged))
            {
                merged = new Dictionary<string, object?>(row);
                byMonth[month] = merged;
                continue;
            }
            foreach (var key in new[]
            {
                "Sales", "Purchases", "SalesReturns", "PurchaseReturns",
                "StockIn", "StockOut", "Transfers", "Adjustments",
                "NetQty", "Value", "MoveCount"
            })
                merged[key] = Convert.ToDecimal(merged.GetValueOrDefault(key) ?? 0,
                        CultureInfo.InvariantCulture)
                    + Convert.ToDecimal(row.GetValueOrDefault(key) ?? 0,
                        CultureInfo.InvariantCulture);
        }
        var result = new List<IReadOnlyDictionary<string, object?>>();
        for (var cursor = new DateTime(from.Year, from.Month, 1);
             cursor <= new DateTime(to.Year, to.Month, 1);
             cursor = cursor.AddMonths(1))
        {
            var month = cursor.ToString("yyyy-MM", CultureInfo.InvariantCulture);
            var row = byMonth.GetValueOrDefault(month)
                ?? new Dictionary<string, object?>
                {
                    ["ItemCode"] = itemSearch ?? string.Empty,
                    ["ItemName"] = string.Empty, ["Month"] = month,
                    ["Sales"] = 0m, ["Purchases"] = 0m, ["SalesReturns"] = 0m,
                    ["PurchaseReturns"] = 0m, ["StockIn"] = 0m, ["StockOut"] = 0m,
                    ["Transfers"] = 0m, ["Adjustments"] = 0m, ["NetQty"] = 0m,
                    ["Value"] = 0m, ["AvgPrice"] = 0m, ["MoveCount"] = 0
                };
            balance += Convert.ToDecimal(row.GetValueOrDefault("NetQty") ?? 0,
                CultureInfo.InvariantCulture);
            row["Balance"] = balance;
            row["Offers"] = offers.GetValueOrDefault(month);
            row["SalesOrders"] = salesOrders.GetValueOrDefault(month);
            row["PurchaseOrders"] = purchaseOrders.GetValueOrDefault(month);
            result.Add(row);
        }
        return result;
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemMovementChartAsync(
        int year, CancellationToken ct)
        => ItemMovementChartAsync(null, null,
            new DateTime(year, 1, 1), new DateTime(year, 12, 31), ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ExpiredItemsAsync(
        CancellationToken ct)
    {
        // Phase B 054: REAL batch expiry. Rows are batches with stock on
        // hand whose stock_batches.expiry_date is past, or within the
        // item's alert_before_expiry_days of today — the same rule
        // BatchSerialService.GetExpiredBatches implements for the
        // headless proof. The pre-054 inference (last movement + shelf
        // life) is gone: no date is ever fabricated here.
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var sql = PgBoolFix($"""
            SELECT m.code AS ItemCode,
                   m.name AS ItemName,
                   COALESCE(m.default_unit, '') AS Unit,
                   b.batch_no AS BatchNo,
                   COALESCE(w.warehouse_code, CAST(bb.warehouse_id AS TEXT)) AS Warehouse,
                   b.expiry_date AS ExpiryDate,
                   COALESCE(m.alert_before_expiry_days, 0) AS AlertDays,
                   bb.qty_on_hand AS OnHand
            FROM stock_batch_balances bb
            INNER JOIN stock_batches b ON b.batch_id = bb.batch_id
            INNER JOIN items m ON m.company_id = b.company_id AND m.item_id = b.item_id
            LEFT JOIN warehouses w ON w.company_id = bb.company_id AND w.warehouse_id = bb.warehouse_id
            WHERE bb.company_id = $company AND bb.qty_on_hand > 0
              AND CAST(b.is_deleted AS TEXT) IN ('0', 'false') AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
              AND {StockedOnly()}
              AND b.expiry_date IS NOT NULL AND b.expiry_date <> ''
            ORDER BY b.expiry_date, m.code, b.batch_no;
            """);
        var rows = await QueryAsync(sql, ct, ("$company", Company));
        var today = AppClock.Today;
        var kept = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var row in rows)
        {
            var expiryText = Convert.ToString(row.GetValueOrDefault("ExpiryDate"), CultureInfo.InvariantCulture);
            if (!DateTime.TryParseExact(expiryText, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var expiry))
                continue;
            var alertDays = (int)RptWinUtil.Dec(row.GetValueOrDefault("AlertDays"));
            var daysRemaining = (expiry.Date - today).Days;
            if (daysRemaining >= 0 && daysRemaining > alertDays)
                continue;
            var copy = new Dictionary<string, object?>(row)
            {
                ["DaysRemaining"] = daysRemaining,
                ["IsExpired"] = daysRemaining < 0 ? 1 : 0
            };
            kept.Add(copy);
        }
        return kept;
    }

    /// <summary>Stock by batch x warehouse (Phase B 054): every batch
    /// balance row with its batch master data — the BatchBalWin source.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> BatchBalancesAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var sql = PgBoolFix($"""
            SELECT m.code AS ItemCode,
                   m.name AS ItemName,
                   COALESCE(m.default_unit, '') AS Unit,
                   b.batch_no AS BatchNo,
                   COALESCE(b.supplier_batch_no, '') AS SupplierBatchNo,
                   b.mfg_date AS MfgDate,
                   b.expiry_date AS ExpiryDate,
                   b.status AS BatchStatus,
                   COALESCE(w.warehouse_code, CAST(bb.warehouse_id AS TEXT)) AS Warehouse,
                   bb.qty_on_hand AS OnHand
            FROM stock_batch_balances bb
            INNER JOIN stock_batches b ON b.batch_id = bb.batch_id
            INNER JOIN items m ON m.company_id = b.company_id AND m.item_id = b.item_id
            LEFT JOIN warehouses w ON w.company_id = bb.company_id AND w.warehouse_id = bb.warehouse_id
            WHERE bb.company_id = $company AND CAST(b.is_deleted AS TEXT) IN ('0', 'false') AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
              AND {StockedOnly()}
            ORDER BY m.code, b.batch_no, Warehouse;
            """);
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    /// <summary>Budget vs actual (Phase B 055): one row per budget line
    /// with the annual and accumulated-monthly budget/actual pairs. The
    /// computation is delegated to BudgetRepository, whose actuals are
    /// the BudgetGuard's own — the report can never disagree with the
    /// posting guard. Budgets live in the journal world, so the shell's
    /// company CODE is first resolved to the companies Guid.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> BudgetVarianceAsync(
        CancellationToken ct)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new AppError(ErrorCodes.DatabaseNotInitialized,
                "No database connection is configured for reports.");
        var companyRows = await QueryAsync(
            "SELECT company_id AS CompanyId FROM companies WHERE company_code = $company", ct,
            ("$company", Company));
        if (companyRows.Count == 0 ||
            !Guid.TryParse(Convert.ToString(companyRows[0]["CompanyId"], CultureInfo.InvariantCulture), out var companyId))
            return Array.Empty<IReadOnlyDictionary<string, object?>>();

        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var repository = new ShouTech.Infrastructure.BudgetRepository(provider, cs);
        var variance = await repository.GetVarianceAsync(companyId, ct);
        var result = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var row in variance)
        {
            result.Add(new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["Budget"] = row.BudgetName,
                ["FiscalYear"] = row.FiscalYearLabel,
                ["Account"] = string.IsNullOrWhiteSpace(row.AccountName)
                    ? row.AccountCode
                    : $"{row.AccountCode} — {row.AccountName}",
                ["Dimension"] = row.DimensionCode ?? string.Empty,
                ["AnnualBudget"] = row.AnnualBudget,
                ["AnnualActual"] = row.AnnualActual,
                ["Remaining"] = row.AnnualRemaining,
                ["Percent"] = row.PercentConsumed,
                ["MonthlyBudget"] = row.MonthlyBudgetToDate,
                ["MonthlyActual"] = row.MonthlyActualToDate
            });
        }
        return result;
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> InvoiceAgeInvoicesAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(d.party_code, '') AS PartyCode,
                   COALESCE(d.party_name, '') AS PartyName,
                   d.doc_no AS DocNo,
                   d.doc_date AS DocDate,
                   COALESCE(d.grand_total, 0) - COALESCE(d.paid_amount, 0) AS OpenAmount
            FROM sales_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS')
              AND COALESCE(d.grand_total, 0) - COALESCE(d.paid_amount, 0) > 0.0001
            ORDER BY d.doc_date;
            """;
        var invoices = await QueryAsync(sql, ct, ("$company", Company));
        // Standalone credit notes (posted sales returns with no
        // origin invoice) reduce the customer's ledger balance; apply
        // their remaining credit FIFO to the oldest open invoices so
        // aging agrees with the customer balance.
        const string creditSql = """
            SELECT COALESCE(d.party_code, '') AS PartyCode,
                   COALESCE(d.grand_total, 0) - COALESCE(d.paid_amount, 0) AS Credit
            FROM sales_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind = 'SRT'
              AND (d.original_doc_id IS NULL OR d.original_doc_id = 0)
              AND COALESCE(d.grand_total, 0) - COALESCE(d.paid_amount, 0) > 0.0001;
            """;
        var credits = await QueryAsync(creditSql, ct, ("$company", Company));
        if (credits.Count == 0)
            return invoices;
        var creditByParty = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        foreach (var c in credits)
        {
            var party = Convert.ToString(c.GetValueOrDefault("PartyCode"), CultureInfo.InvariantCulture) ?? "";
            creditByParty[party] = creditByParty.GetValueOrDefault(party)
                + Convert.ToDecimal(c.GetValueOrDefault("Credit") ?? 0m, CultureInfo.InvariantCulture);
        }
        var result = new List<IReadOnlyDictionary<string, object?>>();
        foreach (var invoice in invoices) // ordered by doc_date: FIFO
        {
            var party = Convert.ToString(invoice.GetValueOrDefault("PartyCode"), CultureInfo.InvariantCulture) ?? "";
            var open = Convert.ToDecimal(invoice.GetValueOrDefault("OpenAmount") ?? 0m, CultureInfo.InvariantCulture);
            if (creditByParty.TryGetValue(party, out var credit) && credit > 0)
            {
                var applied = Math.Min(credit, open);
                open -= applied;
                creditByParty[party] = credit - applied;
            }
            if (open <= 0.0001m)
                continue;
            var row = new Dictionary<string, object?>(invoice, StringComparer.OrdinalIgnoreCase)
            {
                ["OpenAmount"] = open,
            };
            result.Add(row);
        }
        return result;
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PriceHistoryAsync(
        string? itemSearch, DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT d.doc_date AS DocDate, d.doc_no AS DocNo, d.doc_kind AS Kind,
                   COALESCE(d.party_name, '') AS PartyName,
                   COALESCE(l.item_code, '') AS ItemCode,
                   COALESCE(l.description, '') AS ItemName,
                   COALESCE(l.qty, 0) AS Qty,
                   COALESCE(l.unit_price, 0) AS UnitPrice,
                   COALESCE(l.line_total, 0) AS Total
            FROM sales_document_lines l
            INNER JOIN sales_documents d ON d.doc_id = l.doc_id
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_date >= $from AND d.doc_date <= $to
              AND ($mat = '' OR LOWER(COALESCE(l.item_code, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(l.description, '')) LIKE '%' || LOWER($mat) || '%')
            UNION ALL
            SELECT d.doc_date, d.doc_no, d.doc_kind,
                   COALESCE(d.party_name, ''),
                   COALESCE(l.item_code, ''),
                   COALESCE(l.description, ''),
                   COALESCE(l.qty, 0), COALESCE(l.unit_price, 0), COALESCE(l.line_total, 0)
            FROM purchase_document_lines l
            INNER JOIN purchase_documents d ON d.doc_id = l.doc_id
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_date >= $from AND d.doc_date <= $to
              AND ($mat = '' OR LOWER(COALESCE(l.item_code, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(l.description, '')) LIKE '%' || LOWER($mat) || '%')
            ORDER BY DocDate DESC, DocNo DESC;
            """;
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$from", FmtDate(from)), ("$to", FmtDate(to)), ("$mat", itemSearch ?? string.Empty));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ServiceItemsAsync(
        CancellationToken ct)
        => ServiceItemsAsync(new DateTime(AppClock.Today.Year, 1, 1), AppClock.Today, null, ct);

    /// <summary>Service items in a period: sold/purchased quantities
    /// and values only — a service item is never stock, so no
    /// movement/on-hand figures belong in this report.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ServiceItemsAsync(
        DateTime from, DateTime to, string? itemSearch, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var sql = PgBoolFix($"""
            SELECT m.code AS ItemCode,
                   m.name AS ItemName,
                   COALESCE(m.default_unit, '') AS Unit,
                   COALESCE(s.QtySold, 0) AS QtySold,
                   COALESCE(s.Revenue, 0) AS Revenue,
                   COALESCE(s.SaleDocs, 0) AS SaleDocs,
                   COALESCE(s.LastSaleDate, '') AS LastSaleDate,
                   COALESCE(p.QtyPurchased, 0) AS QtyPurchased,
                   COALESCE(p.PurchaseAmount, 0) AS PurchaseAmount,
                   COALESCE(p.PurchaseDocs, 0) AS PurchaseDocs,
                   COALESCE(p.LastPurchaseDate, '') AS LastPurchaseDate
            FROM items m
            LEFT JOIN (
                SELECT l.item_code AS code,
                       SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty ELSE l.qty END) AS QtySold,
                       SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                           * COALESCE(d.exchange_rate, 1)) AS Revenue,
                       COUNT(DISTINCT d.doc_id) AS SaleDocs,
                       MAX(CAST(d.doc_date AS TEXT)) AS LastSaleDate
                FROM sales_document_lines l
                INNER JOIN sales_documents d ON d.doc_id = l.doc_id
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company
                              AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                                   OR d.company_id = co.company_code))
                  AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('SAL', 'POS', 'SRT')
                  AND d.doc_date >= $from AND d.doc_date <= $to
                GROUP BY l.item_code
            ) s ON s.code = m.code
            LEFT JOIN (
                SELECT l.item_code AS code,
                       SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.qty ELSE l.qty END) AS QtyPurchased,
                       SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                           * COALESCE(d.exchange_rate, 1)) AS PurchaseAmount,
                       COUNT(DISTINCT d.doc_id) AS PurchaseDocs,
                       MAX(CAST(d.doc_date AS TEXT)) AS LastPurchaseDate
                FROM purchase_document_lines l
                INNER JOIN purchase_documents d ON d.doc_id = l.doc_id
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company
                              AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                                   OR d.company_id = co.company_code))
                  AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('PUR', 'PRT')
                  AND d.doc_date >= $from AND d.doc_date <= $to
                GROUP BY l.item_code
            ) p ON p.code = m.code
            WHERE m.company_id = $company AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
              AND (CAST(m.is_service AS TEXT) IN ('1', 'true') OR LOWER(COALESCE(m.item_type, '')) = 'service')
              AND ($mat = '' OR LOWER(COALESCE(m.code, '')) LIKE '%' || LOWER($mat) || '%'
                   OR LOWER(COALESCE(m.name, '')) LIKE '%' || LOWER($mat) || '%')
            ORDER BY Revenue DESC, m.code;
            """);
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$mat", itemSearch ?? string.Empty));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemStatisticsAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        // Step 6: Cost comes from the engine's movement cost_amount
        // (per item, net of sales returns), and sales/purchase
        // aggregates net their returns (SRT/PRT) instead of ignoring
        // them. The old Cost multiplied raw line qty by the card's
        // avg_cost — a figure no posting path maintained.
        var sql = PgBoolFix("""
            SELECT m.code AS ItemCode,
                   m.name AS ItemName,
                   COALESCE(m.class_code, '') AS ClassCode,
                   COALESCE(s.QtySold, 0) AS QtySold,
                   COALESCE(s.Revenue, 0) AS Revenue,
                   COALESCE(p.QtyPurchased, 0) AS QtyPurchased,
                   COALESCE(p.PurchaseAmount, 0) AS PurchaseAmount,
                   COALESCE(c.Cost, 0) AS Cost,
                   COALESCE(s.Revenue, 0) - COALESCE(c.Cost, 0) AS Margin,
                   CASE WHEN COALESCE(s.Revenue, 0) = 0 THEN 0
                        ELSE (COALESCE(s.Revenue, 0) - COALESCE(c.Cost, 0)) / s.Revenue END AS MarginPct
            FROM items m
            LEFT JOIN (
                SELECT l.item_code AS code,
                       SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty ELSE l.qty END) AS QtySold,
                       SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_total ELSE l.line_total END) AS Revenue
                FROM sales_document_lines l INNER JOIN sales_documents d ON d.doc_id = l.doc_id
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('SAL', 'POS', 'SRT') AND d.doc_date >= $from AND d.doc_date <= $to
                GROUP BY l.item_code
            ) s ON s.code = m.code
            LEFT JOIN (
                SELECT l.item_code AS code,
                       SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.qty ELSE l.qty END) AS QtyPurchased,
                       SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_total ELSE l.line_total END) AS PurchaseAmount
                FROM purchase_document_lines l INNER JOIN purchase_documents d ON d.doc_id = l.doc_id
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('PUR', 'PRT') AND d.doc_date >= $from AND d.doc_date <= $to
                GROUP BY l.item_code
            ) p ON p.code = m.code
            LEFT JOIN (
                SELECT mv.item_id AS mid, -SUM(mv.cost_amount) AS Cost
                FROM item_stock_movements mv
                WHERE mv.company_id = $company AND CAST(mv.is_deleted AS TEXT) IN ('0', 'false')
                  AND mv.movement_type IN ('SAL', 'POS', 'SRT')
                  AND mv.movement_date >= $from AND mv.movement_date < $toEx
                GROUP BY mv.item_id
            ) c ON c.mid = m.item_id
            WHERE m.company_id = $company AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
              AND (COALESCE(s.QtySold, 0) <> 0 OR COALESCE(p.QtyPurchased, 0) <> 0)
            ORDER BY Revenue DESC;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$toEx", DateEndExclusive(to)));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> StagnantItemsAsync(
        int days, CancellationToken ct)
        => StagnantItemsAsync(days, null, null, 0m, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> StagnantItemsAsync(
        int days, string? warehouseId, string? classCode, decimal minValue, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var cutoff = FmtDate(AppClock.Today.AddDays(-Math.Max(0, days)));
        var sql = PgBoolFix($"""
            SELECT COALESCE(w.warehouse_code, CAST(b.warehouse_id AS TEXT)) AS Warehouse,
                   COALESCE(m.code, '') AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COALESCE(m.class_code, '') AS ClassCode,
                   COALESCE(b.available_qty, 0) AS OnHand,
                   COALESCE(b.average_cost, 0) AS AvgCost,
                   CASE WHEN COALESCE(b.stock_value, 0) <> 0 THEN b.stock_value
                        ELSE COALESCE(b.available_qty, 0) * COALESCE(b.average_cost, 0) END AS Value,
                   (SELECT MAX(x.movement_date) FROM item_stock_movements x
                     WHERE x.company_id = b.company_id AND x.warehouse_id = b.warehouse_id
                       AND x.item_id = b.item_id AND CAST(x.is_deleted AS TEXT) IN ('0', 'false') AND x.qty_out > 0) AS LastOutDate
            FROM item_stock_balances b
            LEFT JOIN items m ON m.company_id = b.company_id AND m.item_id = b.item_id
            LEFT JOIN warehouses w ON w.company_id = b.company_id AND w.warehouse_id = b.warehouse_id
            WHERE b.company_id = $company AND CAST(b.is_deleted AS TEXT) IN ('0', 'false') AND COALESCE(b.available_qty, 0) > 0
              AND {StockedOnly()} AND {ItemNotDeleted()}
              AND NOT EXISTS (
                  SELECT 1 FROM item_stock_movements x
                  WHERE x.company_id = b.company_id AND x.warehouse_id = b.warehouse_id
                    AND x.item_id = b.item_id AND CAST(x.is_deleted AS TEXT) IN ('0', 'false')
                    AND x.qty_out > 0 AND x.movement_date >= $cutoff)
                          AND ($wh = '' OR CAST(b.warehouse_id AS TEXT) = $wh)
              AND ($cls = '' OR COALESCE(m.class_code, '') = $cls)
              AND (CASE WHEN COALESCE(b.stock_value, 0) <> 0 THEN b.stock_value
                        ELSE COALESCE(b.available_qty, 0) * COALESCE(b.average_cost, 0) END) >= $minValue
            ORDER BY Value DESC;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$cutoff", cutoff),
            ("$wh", warehouseId ?? string.Empty), ("$cls", classCode ?? string.Empty),
            ("$minValue", minValue));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> MostActiveItemsAsync(
        int limit, DateTime from, DateTime to, CancellationToken ct)
        => MostActiveItemsAsync(limit, from, to, null, null, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> MostActiveItemsAsync(
        int limit, DateTime from, DateTime to, string? warehouseId, string? classCode,
        string? rankBy, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var sql = PgBoolFix($"""
            SELECT COALESCE(m.code, '') AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COUNT(*) AS MoveCount,
                   COALESCE(SUM(sm.qty_in), 0) AS QtyIn,
                   COALESCE(SUM(sm.qty_out), 0) AS QtyOut,
                   COALESCE(SUM(sm.qty_in + sm.qty_out), 0) AS TotalQty,
                   COALESCE(SUM(ABS(COALESCE(sm.cost_amount, (sm.qty_in - sm.qty_out) * sm.unit_cost))), 0) AS Value
            FROM item_stock_movements sm
            LEFT JOIN items m ON m.company_id = sm.company_id AND m.item_id = sm.item_id
            WHERE sm.company_id = $company AND CAST(sm.is_deleted AS TEXT) IN ('0', 'false')
              AND {StockedOnly()} AND {ItemNotDeleted()}
              AND sm.movement_date >= $from AND sm.movement_date < $toEx
              AND ($wh = '' OR CAST(sm.warehouse_id AS TEXT) = $wh)
              AND ($cls = '' OR COALESCE(m.class_code, '') = $cls)
            GROUP BY m.code, m.name
            ORDER BY CASE WHEN $rank = 'value' THEN Value WHEN $rank = 'count' THEN MoveCount ELSE TotalQty END DESC
            LIMIT $limit;
            """);
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$from", DateStart(from)), ("$toEx", DateEndExclusive(to)), ("$limit", Math.Max(1, limit)),
            ("$wh", warehouseId ?? string.Empty), ("$cls", classCode ?? string.Empty),
            ("$rank", rankBy ?? string.Empty));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemComparisonAsync(
        DateTime f1, DateTime t1, DateTime f2, DateTime t2, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var sql = PgBoolFix($"""
            SELECT COALESCE(m.code, '') AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COALESCE(SUM(CASE WHEN sm.movement_date >= $f1 AND sm.movement_date < $t1Ex THEN sm.qty_in - sm.qty_out ELSE 0 END), 0) AS Qty1,
                   COALESCE(SUM(CASE WHEN sm.movement_date >= $f1 AND sm.movement_date < $t1Ex THEN COALESCE(sm.cost_amount, (sm.qty_in - sm.qty_out) * sm.unit_cost) ELSE 0 END), 0) AS Value1,
                   COALESCE(SUM(CASE WHEN sm.movement_date >= $f2 AND sm.movement_date < $t2Ex THEN sm.qty_in - sm.qty_out ELSE 0 END), 0) AS Qty2,
                   COALESCE(SUM(CASE WHEN sm.movement_date >= $f2 AND sm.movement_date < $t2Ex THEN COALESCE(sm.cost_amount, (sm.qty_in - sm.qty_out) * sm.unit_cost) ELSE 0 END), 0) AS Value2,
                   COALESCE(SUM(CASE WHEN sm.movement_date >= $f2 AND sm.movement_date < $t2Ex THEN sm.qty_in - sm.qty_out ELSE 0 END), 0)
                     - COALESCE(SUM(CASE WHEN sm.movement_date >= $f1 AND sm.movement_date < $t1Ex THEN sm.qty_in - sm.qty_out ELSE 0 END), 0) AS QtyDiff,
                   COALESCE(SUM(CASE WHEN sm.movement_date >= $f2 AND sm.movement_date < $t2Ex THEN COALESCE(sm.cost_amount, (sm.qty_in - sm.qty_out) * sm.unit_cost) ELSE 0 END), 0)
                     - COALESCE(SUM(CASE WHEN sm.movement_date >= $f1 AND sm.movement_date < $t1Ex THEN COALESCE(sm.cost_amount, (sm.qty_in - sm.qty_out) * sm.unit_cost) ELSE 0 END), 0) AS ValueDiff
            FROM item_stock_movements sm
            LEFT JOIN items m ON m.company_id = sm.company_id AND m.item_id = sm.item_id
            WHERE sm.company_id = $company AND CAST(sm.is_deleted AS TEXT) IN ('0', 'false')
              AND {StockedOnly()} AND {ItemNotDeleted()}
              AND ((sm.movement_date >= $f1 AND sm.movement_date < $t1Ex) OR (sm.movement_date >= $f2 AND sm.movement_date < $t2Ex))
            GROUP BY m.code, m.name
            ORDER BY ItemCode;
            """);
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$f1", DateStart(f1)), ("$t1Ex", DateEndExclusive(t1)),
            ("$f2", DateStart(f2)), ("$t2Ex", DateEndExclusive(t2)));
    }


    /// <summary>
    /// Item comparison (Man 2026-12-25): compare the SELECTED items
    /// (two or more, by exact code from the item search fields) over
    /// one period — sale, purchase, returns, stock movement,
    /// on-hand/value, last activity — instead of the old window
    /// that compared two periods for every item and never let the
    /// user choose which items to compare. Warehouse empty = all
    /// warehouses. Service items may be compared (sellable /
    /// purchasable) but carry no stock figures by construction:
    /// balances/movements are only read for stocked items.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ItemCompareSelectedAsync(
        IReadOnlyList<string> codes, DateTime from, DateTime to, string? warehouseId,
        CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var picked = codes.Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => c.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (picked.Count == 0)
            return Array.Empty<IReadOnlyDictionary<string, object?>>();
        var placeholders = string.Join(", ", picked.Select((_, i) => "$c" + i));
        var sql = PgBoolFix($$"""
            SELECT m.code AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COALESCE(m.class_code, '') AS ClassCode,
                   COALESCE(m.group_code, '') AS ItemsGroup,
                   COALESCE(NULLIF(m.default_unit, ''), COALESCE(m.unit1, '')) AS Unit,
                   CASE WHEN CAST(m.is_service AS TEXT) IN ('1', 'true') THEN 1 ELSE 0 END AS IsService,
                   COALESCE(m.price_list, 0) AS SalePrice,
                   COALESCE(b.OnHand, 0) AS OnHand,
                   COALESCE(b.Reserved, 0) AS Reserved,
                   COALESCE(b.StockValue, 0) AS StockValue,
                   COALESCE(b.AvgCost, m.avg_cost, m.cost, 0) AS AvgCost,
                   COALESCE(s.QtySold, 0) AS QtySold,
                   COALESCE(s.Revenue, 0) AS Revenue,
                   COALESCE(s.QtySalesReturn, 0) AS QtySalesReturn,
                   COALESCE(s.SalesReturnValue, 0) AS SalesReturnValue,
                   COALESCE(s.SaleDocs, 0) AS SaleDocs,
                   COALESCE(s.LastSaleDate, '') AS LastSaleDate,
                   COALESCE(p.QtyPurchased, 0) AS QtyPurchased,
                   COALESCE(p.PurchaseAmount, 0) AS PurchaseAmount,
                   COALESCE(p.QtyPurchaseReturn, 0) AS QtyPurchaseReturn,
                   COALESCE(p.PurchaseReturnValue, 0) AS PurchaseReturnValue,
                   COALESCE(p.PurchaseDocs, 0) AS PurchaseDocs,
                   COALESCE(p.LastPurchaseDate, '') AS LastPurchaseDate,
                   COALESCE(mv.MoveCount, 0) AS MoveCount,
                   COALESCE(mv.QtyIn, 0) AS QtyIn,
                   COALESCE(mv.QtyOut, 0) AS QtyOut,
                   COALESCE(mv.StockInQty, 0) AS StockInQty,
                   COALESCE(mv.StockOutQty, 0) AS StockOutQty,
                   COALESCE(mv.TransferQty, 0) AS TransferQty,
                   COALESCE(mv.AdjustQty, 0) AS AdjustQty,
                   COALESCE(mv.SalesCost, 0) AS SalesCost,
                   COALESCE(mv.LastMoveDate, '') AS LastMoveDate,
                   COALESCE(mv.LastOutDate, '') AS LastOutDate
            FROM items m
            LEFT JOIN (
                SELECT item_id,
                       SUM(COALESCE(available_qty, 0)) AS OnHand,
                       SUM(COALESCE(reserved_qty, 0)) AS Reserved,
                       SUM(CASE WHEN COALESCE(stock_value, 0) <> 0 THEN stock_value
                                ELSE COALESCE(available_qty, 0) * COALESCE(average_cost, 0) END) AS StockValue,
                       CASE WHEN SUM(COALESCE(available_qty, 0)) = 0 THEN NULL
                            ELSE SUM(COALESCE(available_qty, 0) * COALESCE(average_cost, 0))
                                 / SUM(COALESCE(available_qty, 0)) END AS AvgCost
                FROM item_stock_balances
                WHERE company_id = $company AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                  AND ($wh = '' OR CAST(warehouse_id AS TEXT) = $wh)
                GROUP BY item_id
            ) b ON b.item_id = m.item_id
            LEFT JOIN (
                SELECT l.item_code AS code,
                       SUM(CASE WHEN d.doc_kind IN ('SAL', 'POS') THEN l.qty ELSE 0 END) AS QtySold,
                       SUM(CASE WHEN d.doc_kind IN ('SAL', 'POS') THEN l.line_subtotal ELSE -l.line_subtotal END
                           * COALESCE(d.exchange_rate, 1)) AS Revenue,
                       SUM(CASE WHEN d.doc_kind = 'SRT' THEN l.qty ELSE 0 END) AS QtySalesReturn,
                       SUM(CASE WHEN d.doc_kind = 'SRT' THEN l.line_subtotal ELSE 0 END
                           * COALESCE(d.exchange_rate, 1)) AS SalesReturnValue,
                       COUNT(DISTINCT CASE WHEN d.doc_kind IN ('SAL', 'POS') THEN d.doc_id END) AS SaleDocs,
                       MAX(CASE WHEN d.doc_kind IN ('SAL', 'POS') THEN CAST(d.doc_date AS TEXT) END) AS LastSaleDate
                FROM sales_document_lines l
                INNER JOIN sales_documents d ON d.doc_id = l.doc_id
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company
                              AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                                   OR d.company_id = co.company_code))
                  AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('SAL', 'POS', 'SRT')
                  AND d.doc_date >= $from AND d.doc_date <= $to
                  AND ($wh = '' OR CAST(COALESCE(l.warehouse_id, d.warehouse_id, 0) AS TEXT) = $wh)
                GROUP BY l.item_code
            ) s ON s.code = m.code
            LEFT JOIN (
                SELECT l.item_code AS code,
                       SUM(CASE WHEN d.doc_kind = 'PUR' THEN l.qty ELSE 0 END) AS QtyPurchased,
                       SUM(CASE WHEN d.doc_kind = 'PUR' THEN l.line_subtotal ELSE -l.line_subtotal END
                           * COALESCE(d.exchange_rate, 1)) AS PurchaseAmount,
                       SUM(CASE WHEN d.doc_kind = 'PRT' THEN l.qty ELSE 0 END) AS QtyPurchaseReturn,
                       SUM(CASE WHEN d.doc_kind = 'PRT' THEN l.line_subtotal ELSE 0 END
                           * COALESCE(d.exchange_rate, 1)) AS PurchaseReturnValue,
                       COUNT(DISTINCT CASE WHEN d.doc_kind = 'PUR' THEN d.doc_id END) AS PurchaseDocs,
                       MAX(CASE WHEN d.doc_kind = 'PUR' THEN CAST(d.doc_date AS TEXT) END) AS LastPurchaseDate
                FROM purchase_document_lines l
                INNER JOIN purchase_documents d ON d.doc_id = l.doc_id
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company
                              AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                                   OR d.company_id = co.company_code))
                  AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('PUR', 'PRT')
                  AND d.doc_date >= $from AND d.doc_date <= $to
                  AND ($wh = '' OR CAST(COALESCE(l.warehouse_id, d.warehouse_id, 0) AS TEXT) = $wh)
                GROUP BY l.item_code
            ) p ON p.code = m.code
            LEFT JOIN (
                SELECT item_id,
                       COUNT(*) AS MoveCount,
                       SUM(COALESCE(qty_in, 0)) AS QtyIn,
                       SUM(COALESCE(qty_out, 0)) AS QtyOut,
                       SUM(CASE WHEN movement_type IN ('ENT', 'OPN') THEN COALESCE(qty_in, 0) ELSE 0 END) AS StockInQty,
                       SUM(CASE WHEN movement_type = 'EXT' THEN COALESCE(qty_out, 0) ELSE 0 END) AS StockOutQty,
                       SUM(CASE WHEN movement_type IN ('TRANSFER_IN', 'TRANSFER_OUT', 'TRN')
                                THEN COALESCE(qty_in, 0) + COALESCE(qty_out, 0) ELSE 0 END) AS TransferQty,
                       SUM(CASE WHEN movement_type IN ('ADJ', 'COUNT_CLOSE', 'CNT')
                                THEN COALESCE(qty_in, 0) - COALESCE(qty_out, 0) ELSE 0 END) AS AdjustQty,
                       -SUM(CASE WHEN movement_type IN ('SAL', 'POS', 'SRT')
                                 THEN COALESCE(cost_amount, (COALESCE(qty_in, 0) - COALESCE(qty_out, 0)) * COALESCE(unit_cost, 0))
                                 ELSE 0 END) AS SalesCost,
                       MAX(CAST(movement_date AS TEXT)) AS LastMoveDate,
                       MAX(CASE WHEN COALESCE(qty_out, 0) > 0 THEN CAST(movement_date AS TEXT) END) AS LastOutDate
                FROM item_stock_movements
                WHERE company_id = $company AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                  AND movement_date >= $from AND movement_date < $toEx
                  AND ($wh = '' OR CAST(warehouse_id AS TEXT) = $wh)
                GROUP BY item_id
            ) mv ON mv.item_id = m.item_id
            WHERE m.company_id = $company AND CAST(m.is_deleted AS TEXT) IN ('0', 'false')
              AND m.code IN ({{placeholders}})
            ORDER BY m.code;
            """);
        var args = new List<(string, object?)>
        {
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$toEx", DateEndExclusive(to)), ("$wh", warehouseId ?? string.Empty)
        };
        for (var i = 0; i < picked.Count; i++)
            args.Add(("$c" + i, picked[i]));
        var rows = await QueryAsync(sql, ct, args.ToArray());
        // Keep the user's pick order (first pick = comparison base).
        var order = picked.Select((c, i) => (c, i))
            .ToDictionary(x => x.c, x => x.i, StringComparer.OrdinalIgnoreCase);
        return rows.OrderBy(r => order.TryGetValue(
            Convert.ToString(r.GetValueOrDefault("ItemCode"), CultureInfo.InvariantCulture) ?? "",
            out var i) ? i : int.MaxValue).ToList();
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> NegativeStockAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        // Step 6: read from the balances (the valuation of record), so
        // this report agrees with Stock Balances' NEGATIVE filter by
        // construction — the old movement-sum version could disagree
        // with it whenever the two derivations diverged.
        var sql = PgBoolFix($"""
            SELECT COALESCE(w.warehouse_code, CAST(b.warehouse_id AS TEXT)) AS Warehouse,
                   COALESCE(m.code, '') AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COALESCE(b.available_qty, 0) AS Balance,
                   COALESCE(b.average_cost, 0) AS AvgCost,
                   CASE WHEN COALESCE(b.stock_value, 0) <> 0 THEN b.stock_value
                        ELSE COALESCE(b.available_qty, 0) * COALESCE(b.average_cost, 0) END AS Value
            FROM item_stock_balances b
            LEFT JOIN items m ON m.company_id = b.company_id AND m.item_id = b.item_id
            LEFT JOIN warehouses w ON w.company_id = b.company_id AND w.warehouse_id = b.warehouse_id
            WHERE b.company_id = $company AND CAST(b.is_deleted AS TEXT) IN ('0', 'false') AND COALESCE(b.available_qty, 0) < -0.0001
              AND {StockedOnly()} AND {ItemNotDeleted()}
            ORDER BY Balance;
            """);
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> InventoryCustomersAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(d.party_code, '') AS PartyCode,
                   COALESCE(d.party_name, '') AS PartyName,
                   COALESCE(l.item_code, '') AS ItemCode,
                   COALESCE(l.description, '') AS ItemName,
                   COALESCE(SUM(l.qty), 0) AS Qty,
                   COALESCE(SUM(l.line_total), 0) AS Value,
                   COUNT(DISTINCT d.doc_id) AS InvoiceCount
            FROM sales_document_lines l
            INNER JOIN sales_documents d ON d.doc_id = l.doc_id
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS') AND d.doc_date >= $from AND d.doc_date <= $to
            GROUP BY d.party_code, d.party_name, l.item_code, l.description
            ORDER BY PartyName, Value DESC;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> BranchItemsAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var sql = PgBoolFix($"""
            SELECT CAST(COALESCE(w.warehouse_code, b.warehouse_id) AS TEXT) || ' - ' || COALESCE(w.warehouse_name_en, w.warehouse_name_ar, '') AS Branch,
                   COALESCE(m.code, '') AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   COALESCE(b.available_qty, 0) AS Qty,
                   COALESCE(b.average_cost, 0) AS AvgCost,
                   CASE WHEN COALESCE(b.stock_value, 0) <> 0 THEN b.stock_value
                        ELSE COALESCE(b.available_qty, 0) * COALESCE(b.average_cost, 0) END AS Value
            FROM item_stock_balances b
            LEFT JOIN items m ON m.company_id = b.company_id AND m.item_id = b.item_id
            LEFT JOIN warehouses w ON w.company_id = b.company_id AND w.warehouse_id = b.warehouse_id
            WHERE b.company_id = $company AND CAST(b.is_deleted AS TEXT) IN ('0', 'false')
              AND {StockedOnly()} AND {ItemNotDeleted()}
            ORDER BY Branch, ItemCode;
            """);
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    // ---------------- Accounts ----------------

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CostCenterReportAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => CostCenterReportAsync(from, to, new CcRptFlt(IncludeUnassigned: true, ShowZero: true), ct);

    /// <summary>Cost centers by purpose (Man 2026-12-25): per
    /// center (optionally per account / per period) the revenue,
    /// expenses and net result of the posted journal lines tagged
    /// with the center, margin and expense share, linked
    /// expense/revenue accounts, parent/level and the allocation
    /// percentage that targets the center. Revenue is credit-debit
    /// on REVENUE accounts, expenses debit-credit on EXPENSE
    /// accounts, so NetProfit = Revenue - Expenses ties to the
    /// income statement for the same period.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CostCenterReportAsync(
        DateTime from, DateTime to, CcRptFlt flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var groupAccount = string.Equals(flt.GroupBy, "CenterAccount", StringComparison.OrdinalIgnoreCase)
            || string.Equals(flt.GroupBy, "Account", StringComparison.OrdinalIgnoreCase);
        var groupPeriod = string.Equals(flt.GroupBy, "Period", StringComparison.OrdinalIgnoreCase);
        var periodExpr = groupPeriod
            ? "substr(CAST(j.entry_date AS TEXT), 1, 7)"
            : "''";
        var accountExpr = groupAccount ? "a.account_code" : "''";
        var accountNameExpr = groupAccount ? "COALESCE(a.name_ar, a.account_name, '')" : "''";
        var accountNameEnExpr = groupAccount ? "COALESCE(a.account_name, '')" : "''";
        var order = flt.SortBy switch
        {
            "Expenses" => "Expenses DESC, CostCenter",
            "Revenue" => "Revenue DESC, CostCenter",
            "Profit" => "NetProfit DESC, CostCenter",
            _ => groupPeriod ? "CostCenter, Period" : "CostCenter, AccountCode"
        };
        var limit = flt.Top > 0 ? $" LIMIT {Math.Min(flt.Top, 10000)}" : string.Empty;
        var sql = PgBoolFix($"""
            WITH RECURSIVE subtree(code) AS (
                SELECT code FROM cost_centers
                WHERE company_id = $company AND code = $center
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.code FROM cost_centers c
                INNER JOIN cost_centers p ON p.id = c.parent_id
                INNER JOIN subtree s ON s.code = p.code
                WHERE c.company_id = $company
                  AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            lines AS (
                SELECT COALESCE(NULLIF(l.cost_center, ''), '-') AS CostCenter,
                       {periodExpr} AS Period,
                       {accountExpr} AS AccountCode,
                       {accountNameExpr} AS AccountName,
                       {accountNameEnExpr} AS AccountNameEn,
                       a.account_type AS AccountType,
                       COALESCE(l.base_debit, l.debit) AS Debit,
                       COALESCE(l.base_credit, l.credit) AS Credit,
                       l.journal_entry_id AS EntryId
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                INNER JOIN companies co ON co.company_id = j.company_id
                INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
                WHERE co.company_code = $company AND j.status IN (1, 2)
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND j.entry_date >= $from AND j.entry_date <= $to
                  AND ($unassigned = 1 OR COALESCE(l.cost_center, '') <> '')
                  AND ($center = '' OR COALESCE(l.cost_center, '') = $center
                       OR ($children = 1 AND COALESCE(l.cost_center, '') IN (SELECT code FROM subtree)))
                  AND ($account = '' OR a.account_code = $account
                       OR a.account_code LIKE $account || '%')
                  AND ($atype = '' OR a.account_type = $atype)
                  AND (($rev = 1 AND a.account_type = 'REVENUE')
                       OR ($exp = 1 AND a.account_type = 'EXPENSE')
                       OR ($other = 1 AND a.account_type NOT IN ('REVENUE', 'EXPENSE')))
            ),
            agg AS (
                SELECT CostCenter, Period, AccountCode,
                       MAX(AccountName) AS AccountName,
                       MAX(AccountNameEn) AS AccountNameEn,
                       COALESCE(SUM(CASE WHEN AccountType = 'REVENUE' THEN Credit - Debit ELSE 0 END), 0) AS Revenue,
                       COALESCE(SUM(CASE WHEN AccountType = 'EXPENSE' THEN Debit - Credit ELSE 0 END), 0) AS Expenses,
                       COALESCE(SUM(Debit), 0) AS Debit,
                       COALESCE(SUM(Credit), 0) AS Credit,
                       COALESCE(SUM(Debit - Credit), 0) AS Balance,
                       COUNT(*) AS LineCount,
                       COUNT(DISTINCT EntryId) AS EntryCount
                FROM lines
                GROUP BY CostCenter, Period, AccountCode
            )
            SELECT agg.CostCenter AS CostCenter,
                   COALESCE(cc.name_ar, '') AS CenterNameAr,
                   COALESCE(cc.name_en, '') AS CenterNameEn,
                   COALESCE(p.code, '') AS ParentCenter,
                   COALESCE(cc.level, 0) AS Level,
                   COALESCE(cc.expense_account_code, '') AS ExpenseAccount,
                   COALESCE(cc.revenue_account_code, '') AS RevenueAccount,
                   agg.Period AS Period,
                   agg.AccountCode AS AccountCode,
                   agg.AccountName AS AccountName,
                   agg.AccountNameEn AS AccountNameEn,
                   agg.Revenue AS Revenue,
                   agg.Expenses AS Expenses,
                   agg.Revenue - agg.Expenses AS NetProfit,
                   CASE WHEN agg.Revenue = 0 THEN 0
                        ELSE (agg.Revenue - agg.Expenses) * 100.0 / agg.Revenue END AS MarginPct,
                   agg.Debit AS Debit,
                   agg.Credit AS Credit,
                   agg.Balance AS Balance,
                   agg.LineCount AS LineCount,
                   agg.EntryCount AS EntryCount,
                   CASE WHEN (SELECT COALESCE(SUM(Expenses), 0) FROM agg) = 0 THEN 0
                        ELSE agg.Expenses * 100.0 / (SELECT SUM(Expenses) FROM agg) END AS SharePct,
                   COALESCE((SELECT SUM(al.percentage)
                             FROM cost_center_allocation_lines al
                             INNER JOIN cost_center_allocations ca ON ca.id = al.allocation_id
                             INNER JOIN cost_centers tc ON tc.id = al.cost_center_id
                             WHERE ca.company_id = $company AND tc.code = agg.CostCenter
                               AND CAST(ca.is_active AS TEXT) IN ('1', 'true')
                               AND CAST(ca.is_deleted AS TEXT) IN ('0', 'false')), 0) AS AllocationPct
            FROM agg
            LEFT JOIN cost_centers cc ON cc.company_id = $company AND cc.code = agg.CostCenter
                AND CAST(cc.is_deleted AS TEXT) IN ('0', 'false')
            LEFT JOIN cost_centers p ON p.id = cc.parent_id
            WHERE ($active = 0 OR agg.CostCenter = '-' OR cc.id IS NULL
                   OR CAST(cc.is_active AS TEXT) IN ('1', 'true'))
              AND ($zero = 1 OR agg.Revenue <> 0 OR agg.Expenses <> 0 OR agg.Balance <> 0)
              AND ($min = 0 OR ABS(agg.Revenue) >= $min OR ABS(agg.Expenses) >= $min
                   OR ABS(agg.Revenue - agg.Expenses) >= $min)
            ORDER BY {order}{limit};
            """);
        return await QueryAsync(sql, ct,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$center", flt.Center?.Trim() ?? string.Empty),
            ("$children", flt.IncludeChildren ? 1 : 0),
            ("$account", flt.AccountCode?.Trim() ?? string.Empty),
            ("$atype", flt.AccountType?.Trim().ToUpperInvariant() ?? string.Empty),
            ("$active", flt.OnlyActive ? 1 : 0),
            ("$rev", flt.ShowRevenue ? 1 : 0),
            ("$exp", flt.ShowExpenses ? 1 : 0),
            ("$other", flt.ShowOther ? 1 : 0),
            ("$unassigned", flt.IncludeUnassigned ? 1 : 0),
            ("$zero", flt.ShowZero ? 1 : 0),
            ("$min", (double)flt.MinAmount));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CostCenterTrialAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT a.account_code AS AccountCode,
                   a.name_ar AS AccountName,
                   COALESCE(NULLIF(l.cost_center, ''), '-') AS CostCenter,
                   COALESCE(SUM(COALESCE(l.base_debit, l.debit)), 0) AS Debit,
                   COALESCE(SUM(COALESCE(l.base_credit, l.credit)), 0) AS Credit,
                   COALESCE(SUM(COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit)), 0) AS Balance
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
            INNER JOIN companies co ON co.company_id = j.company_id
            WHERE co.company_code = $company AND j.status IN (1, 2) AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND j.entry_date >= $from AND j.entry_date <= $to
            GROUP BY a.account_code, a.name_ar, COALESCE(NULLIF(l.cost_center, ''), '-')
            ORDER BY CostCenter, AccountCode;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    /// <summary>
    /// Currency rates bulletin (Man 2026-12-25), absorbing the former
    /// average-currency-rates report: one row per currency effective at
    /// the period end (mode "bulletin") or one row per dated rate change
    /// inside the period (mode "history"). Rate semantics follow FxRates:
    /// base amount = foreign amount x rate, so Rate reads "1 unit of the
    /// currency = Rate units of the company base currency" and InverseRate
    /// reads the opposite. Period min/max/average come from the dated
    /// currency_rates master; voucher columns show how the currency was
    /// actually calculated in posted journal vouchers of the period
    /// (count, simple and debit-weighted average voucher rate, foreign and
    /// base debit totals, last voucher date). USD and EUR always appear
    /// (blank rate when undefined) so the local currency can be compared
    /// with the world currencies; the window adds neighbouring-country
    /// currencies the same way. Posted voucher rates are never rewritten.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CurrencyBulletinAsync(
        DateTime from, DateTime to, string? currency, string? mode, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            WITH co AS (
                SELECT company_id, COALESCE(NULLIF(currency_code, ''), 'USD') AS base_code,
                       COALESCE(country, '') AS country
                FROM companies WHERE company_code = $company
            ),
            codes AS (
                SELECT code FROM currencies
                WHERE company_id IN ($company, (SELECT CAST(company_id AS TEXT) FROM co))
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                UNION
                SELECT currency_code FROM currency_rates
                WHERE company_id IN ($company, (SELECT CAST(company_id AS TEXT) FROM co))
                UNION
                SELECT COALESCE(NULLIF(j.currency_code, ''), (SELECT base_code FROM co))
                FROM journal_entries j
                WHERE j.company_id = (SELECT company_id FROM co) AND j.status IN (1, 2)
                  AND substr(CAST(j.entry_date AS TEXT), 1, 10) >= $from
                  AND substr(CAST(j.entry_date AS TEXT), 1, 10) <= $to
                UNION SELECT base_code FROM co
                UNION SELECT 'USD'
                UNION SELECT 'EUR'
            ),
            rates AS (
                SELECT currency_code AS code,
                       substr(CAST(rate_date AS TEXT), 1, 10) AS d,
                       rate, min_rate, max_rate,
                       LAG(rate) OVER (PARTITION BY currency_code
                                       ORDER BY substr(CAST(rate_date AS TEXT), 1, 10), CAST(id AS TEXT)) AS prev_rate,
                       LAG(substr(CAST(rate_date AS TEXT), 1, 10)) OVER (PARTITION BY currency_code
                                       ORDER BY substr(CAST(rate_date AS TEXT), 1, 10), CAST(id AS TEXT)) AS prev_date
                FROM currency_rates
                WHERE company_id IN ($company, (SELECT CAST(company_id AS TEXT) FROM co))
            ),
            period AS (
                SELECT code, MIN(rate) AS mn, MAX(rate) AS mx, AVG(rate) AS av, COUNT(*) AS n
                FROM rates WHERE d >= $from AND d <= $to GROUP BY code
            ),
            eff AS (
                SELECT code, d, rate, prev_rate, prev_date FROM (
                    SELECT r.*, ROW_NUMBER() OVER (PARTITION BY code ORDER BY d DESC) AS rn
                    FROM rates r WHERE r.d <= $to
                ) x WHERE rn = 1
            ),
            vch AS (
                SELECT COALESCE(NULLIF(j.currency_code, ''), (SELECT base_code FROM co)) AS code,
                       COUNT(*) AS entries,
                       AVG(COALESCE(j.exchange_rate, 1)) AS avg_rate,
                       MIN(COALESCE(j.exchange_rate, 1)) AS min_rate,
                       MAX(COALESCE(j.exchange_rate, 1)) AS max_rate,
                       CASE WHEN COALESCE(SUM(t.base_debit), 0) = 0 THEN AVG(COALESCE(j.exchange_rate, 1))
                            ELSE SUM(COALESCE(j.exchange_rate, 1) * t.base_debit) / SUM(t.base_debit) END AS weighted_rate,
                       COALESCE(SUM(t.debit), 0) AS foreign_debit,
                       COALESCE(SUM(t.base_debit), 0) AS base_debit,
                       MAX(substr(CAST(j.entry_date AS TEXT), 1, 10)) AS last_date
                FROM journal_entries j
                LEFT JOIN (
                    SELECT journal_entry_id, SUM(debit) AS debit,
                           SUM(COALESCE(base_debit, debit)) AS base_debit
                    FROM journal_entry_lines GROUP BY journal_entry_id
                ) t ON t.journal_entry_id = j.journal_entry_id
                WHERE j.company_id = (SELECT company_id FROM co) AND j.status IN (1, 2)
                  AND substr(CAST(j.entry_date AS TEXT), 1, 10) >= $from
                  AND substr(CAST(j.entry_date AS TEXT), 1, 10) <= $to
                GROUP BY COALESCE(NULLIF(j.currency_code, ''), (SELECT base_code FROM co))
            ),
            rows_out AS (
                SELECT c.code AS code,
                       CASE WHEN $mode = 'history' THEN r.d ELSE e.d END AS rate_date,
                       CASE WHEN $mode = 'history' THEN r.rate ELSE e.rate END AS rate,
                       CASE WHEN $mode = 'history' THEN r.prev_rate ELSE e.prev_rate END AS prev_rate,
                       CASE WHEN $mode = 'history' THEN r.prev_date ELSE e.prev_date END AS prev_date
                FROM codes c
                LEFT JOIN eff e ON e.code = c.code
                LEFT JOIN rates r ON $mode = 'history' AND r.code = c.code AND r.d >= $from AND r.d <= $to
                WHERE ($mode <> 'history' OR r.code IS NOT NULL)
            )
            SELECT ro.code AS Currency,
                   COALESCE(cur.name_ar, '') AS NameAr,
                   COALESCE(cur.name_en, '') AS NameEn,
                   COALESCE(cur.symbol, '') AS Symbol,
                   (SELECT base_code FROM co) AS BaseCurrency,
                   (SELECT country FROM co) AS Country,
                   ro.rate_date AS RateDate,
                   ro.rate AS Rate,
                   CASE WHEN ro.rate IS NULL OR ro.rate = 0 THEN NULL ELSE 1.0 / ro.rate END AS InverseRate,
                   ro.prev_date AS PrevDate,
                   ro.prev_rate AS PrevRate,
                   CASE WHEN ro.rate IS NULL OR ro.prev_rate IS NULL OR ro.prev_rate = 0 THEN NULL
                        ELSE (ro.rate - ro.prev_rate) * 100.0 / ro.prev_rate END AS ChangePct,
                   p.mn AS PeriodMinRate,
                   p.mx AS PeriodMaxRate,
                   p.av AS AvgRate,
                   COALESCE(p.n, 0) AS RateChanges,
                   COALESCE(v.entries, 0) AS DocCount,
                   v.avg_rate AS VoucherAvgRate,
                   v.weighted_rate AS WeightedRate,
                   v.min_rate AS VoucherMinRate,
                   v.max_rate AS VoucherMaxRate,
                   COALESCE(v.foreign_debit, 0) AS ForeignDebit,
                   COALESCE(v.base_debit, 0) AS BaseDebit,
                   v.last_date AS LastVoucherDate
            FROM rows_out ro
            LEFT JOIN currencies cur
              ON cur.code = ro.code
             AND cur.company_id IN ($company, (SELECT CAST(company_id AS TEXT) FROM co))
             AND CAST(cur.is_deleted AS TEXT) IN ('0', 'false')
            LEFT JOIN period p ON p.code = ro.code
            LEFT JOIN vch v ON v.code = ro.code
            WHERE ($currency = '' OR ro.code = $currency)
            ORDER BY CASE WHEN ro.code = (SELECT base_code FROM co) THEN 0
                          WHEN ro.code = 'USD' THEN 1
                          WHEN ro.code = 'EUR' THEN 2 ELSE 3 END,
                     ro.code, ro.rate_date;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$currency", (currency ?? string.Empty).Trim().ToUpperInvariant()),
            ("$mode", string.Equals(mode, "history", StringComparison.OrdinalIgnoreCase) ? "history" : "bulletin"));
    }

    /// <summary>Currency balance (Al-Ameen currency-balance report): posted GL
    /// debit/credit grouped by entry currency, transaction amounts
    /// beside their stored base amounts.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CurrencyBalancesAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(NULLIF(j.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company)) AS Currency,
                   COUNT(DISTINCT j.journal_entry_id) AS DocCount,
                   COALESCE(SUM(l.debit), 0) AS Debit,
                   COALESCE(SUM(l.credit), 0) AS Credit,
                   COALESCE(SUM(l.debit), 0) - COALESCE(SUM(l.credit), 0) AS Balance,
                   COALESCE(SUM(COALESCE(l.base_debit, l.debit)), 0) AS BaseDebit,
                   COALESCE(SUM(COALESCE(l.base_credit, l.credit)), 0) AS BaseCredit,
                   COALESCE(SUM(COALESCE(l.base_debit, l.debit)), 0) - COALESCE(SUM(COALESCE(l.base_credit, l.credit)), 0) AS BaseBalance
            FROM journal_entries j
            INNER JOIN companies co ON co.company_id = j.company_id
            INNER JOIN journal_entry_lines l ON l.journal_entry_id = j.journal_entry_id
            WHERE co.company_code = $company AND j.status IN (1, 2)
              AND j.entry_date >= $from AND j.entry_date <= $to
            GROUP BY COALESCE(NULLIF(j.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company))
            ORDER BY Currency;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    /// <summary>
    /// Account movement CHART data (Man 2026-12-25): daily posted
    /// debit/credit per account and source family (sales, sales
    /// returns, purchases, purchase returns, receipt/payment
    /// vouchers, cheques, manual/other), plus one OPENING row per
    /// account carrying every movement before the period under the
    /// same scope/status/source filters, so opening + period net =
    /// closing and the running-balance series reconciles to the
    /// general ledger / trial balance. The window buckets the days
    /// (day/week/month/quarter/year) and draws the checked series
    /// above the period table, like the item movement chart.
    /// Researched: Al-Ameen account movement (period split
    /// day/week/month/quarter, debit/credit/net per period, child
    /// accounts gathered, cost-center detail), ERPNext General
    /// Ledger (party/cost center/voucher, running balance) and
    /// Odoo journal-item graph/pivot (period, journal, partner,
    /// analytic, posted/draft) — function taken, ShouTech shape.
    /// Amounts are base-currency amounts.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> AccountMovementChartAsync(
        DateTime from, DateTime to, GlFlt flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var statusPredicate = flt.Status switch
        {
            "Draft" => "j.status = 0",
            "Reversed" => "j.status = 2",
            "All" => "j.status IN (0, 1, 2)",
            _ => "j.status IN (1, 2)"
        };
        const string family = """
            CASE WHEN COALESCE(j.source_doc_type, '') IN ('SAL', 'POS') THEN 'Sales'
                 WHEN COALESCE(j.source_doc_type, '') = 'SRT' THEN 'SalesReturns'
                 WHEN COALESCE(j.source_doc_type, '') = 'PUR' THEN 'Purchases'
                 WHEN COALESCE(j.source_doc_type, '') = 'PRT' THEN 'PurchaseReturns'
                 WHEN COALESCE(j.source_doc_type, '') IN ('RCV', 'PAY', 'VCH-RCV', 'VCH-PAY') THEN 'Vouchers'
                 WHEN COALESCE(j.source_doc_type, '') LIKE 'CHQ-%' THEN 'Cheques'
                 ELSE 'Manual' END
            """;
        var sql = $$"""
            WITH RECURSIVE account_tree(account_id) AS (
                SELECT a.account_id FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND {{AccountSeed("a", "$account")}}
                UNION ALL
                SELECT c.account_id FROM chart_of_accounts c
                INNER JOIN account_tree t ON t.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            counter_tree(account_id) AS (
                SELECT a.account_id FROM chart_of_accounts a
                INNER JOIN companies co ON co.company_id = a.company_id
                WHERE co.company_code = $company
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND {{AccountSeed("a", "$counter")}}
                UNION ALL
                SELECT c.account_id FROM chart_of_accounts c
                INNER JOIN counter_tree t ON t.account_id = c.parent_account_id
                WHERE CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            center_tree(code) AS (
                SELECT code FROM cost_centers
                WHERE company_id = $company AND code = $center
                  AND CAST(is_deleted AS TEXT) IN ('0', 'false')
                UNION ALL
                SELECT c.code FROM cost_centers c
                INNER JOIN cost_centers p ON p.id = c.parent_id
                INNER JOIN center_tree s ON s.code = p.code
                WHERE c.company_id = $company
                  AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
            ),
            lines AS (
                SELECT a.account_code AS AccountCode,
                       COALESCE(a.name_ar, a.account_name, '') AS AccountName,
                       COALESCE(a.account_name, '') AS AccountNameEn,
                       substr(CAST(j.entry_date AS TEXT), 1, 10) AS EntryDate,
                       {{family}} AS Family,
                       COALESCE(COALESCE(l.base_debit, l.debit), 0) AS Debit,
                       COALESCE(COALESCE(l.base_credit, l.credit), 0) AS Credit,
                       j.journal_entry_id AS EntryId
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
                INNER JOIN companies co ON co.company_id = j.company_id
                WHERE co.company_code = $company
                  AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
                  AND {{statusPredicate}}
                  AND j.entry_date < $to
                  AND ({{AccountMatch("a", "$account")}}
                       OR ($children = 1 AND a.account_id IN (SELECT account_id FROM account_tree)))
                  AND ($atype = '' OR a.account_type = $atype)
                  AND ($counter = '' OR EXISTS (
                        SELECT 1 FROM journal_entry_lines cl
                        INNER JOIN chart_of_accounts ca
                          ON ca.account_id = cl.account_id AND ca.company_id = j.company_id
                        WHERE cl.journal_entry_id = j.journal_entry_id
                          AND cl.journal_entry_line_id <> l.journal_entry_line_id
                          AND ({{AccountMatch("ca", "$counter")}}
                               OR ($children = 1 AND ca.account_id IN (SELECT account_id FROM counter_tree)))))
                  AND ($customer = '' OR EXISTS (SELECT 1 FROM parties pc
                           WHERE pc.company_id = $company AND pc.kind = 'C'
                             AND pc.code = $customer AND pc.gl_account_code = a.account_code))
                  AND ($supplier = '' OR EXISTS (SELECT 1 FROM parties ps
                           WHERE ps.company_id = $company AND ps.kind = 'S'
                             AND ps.code = $supplier AND ps.gl_account_code = a.account_code))
                  AND ($center = '' OR COALESCE(l.cost_center, '') = $center
                       OR ($ccChildren = 1 AND COALESCE(l.cost_center, '') IN (SELECT code FROM center_tree)))
                  AND ($currency = '' OR COALESCE(j.currency_code, '') = $currency)
                  AND (
                       ($srcSales = 1 AND COALESCE(j.source_doc_type, '') IN ('SAL', 'SRT', 'POS'))
                    OR ($srcPurchases = 1 AND COALESCE(j.source_doc_type, '') IN ('PUR', 'PRT'))
                    OR ($srcVouchers = 1 AND COALESCE(j.source_doc_type, '') IN ('RCV', 'PAY', 'VCH-RCV', 'VCH-PAY'))
                    OR ($srcCheques = 1 AND COALESCE(j.source_doc_type, '') LIKE 'CHQ-%')
                    OR ($srcManual = 1 AND COALESCE(j.source_doc_type, '') NOT IN
                        ('SAL', 'SRT', 'POS', 'PUR', 'PRT')
                        AND COALESCE(j.source_doc_type, '') NOT IN ('RCV', 'PAY', 'VCH-RCV', 'VCH-PAY')
                        AND COALESCE(j.source_doc_type, '') NOT LIKE 'CHQ-%')
                  )
            )
            SELECT AccountCode, AccountName, AccountNameEn,
                   $fromDay AS EntryDate, 'OPENING' AS Family,
                   COALESCE(SUM(Debit), 0) AS Debit,
                   COALESCE(SUM(Credit), 0) AS Credit,
                   COUNT(DISTINCT EntryId) AS EntryCount,
                   COUNT(*) AS LineCount
            FROM lines WHERE EntryDate < $fromDay
            GROUP BY AccountCode, AccountName, AccountNameEn
            UNION ALL
            SELECT AccountCode, AccountName, AccountNameEn,
                   EntryDate, Family,
                   COALESCE(SUM(Debit), 0), COALESCE(SUM(Credit), 0),
                   COUNT(DISTINCT EntryId), COUNT(*)
            FROM lines WHERE EntryDate >= $fromDay
            GROUP BY AccountCode, AccountName, AccountNameEn, EntryDate, Family
            ORDER BY AccountCode, EntryDate, Family;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$account", flt.Account?.Trim() ?? string.Empty),
            ("$children", flt.IncludeChildren ? 1 : 0),
            ("$atype", flt.AccountType?.Trim().ToUpperInvariant() ?? string.Empty),
            ("$counter", flt.CounterAccount?.Trim() ?? string.Empty),
            ("$customer", flt.Customer?.Trim() ?? string.Empty),
            ("$supplier", flt.Supplier?.Trim() ?? string.Empty),
            ("$center", flt.CostCenter?.Trim() ?? string.Empty),
            ("$ccChildren", flt.CostCenterChildren ? 1 : 0),
            ("$currency", flt.Currency?.Trim() ?? string.Empty),
            ("$srcSales", flt.SrcSales ? 1 : 0),
            ("$srcPurchases", flt.SrcPurchases ? 1 : 0),
            ("$srcVouchers", flt.SrcVouchers ? 1 : 0),
            ("$srcCheques", flt.SrcCheques ? 1 : 0),
            ("$srcManual", flt.SrcManual ? 1 : 0),
            ("$fromDay", from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            ("$to", DateEndExclusive(to)));
    }

    /// <summary>Compatibility wrapper: every account, posted basis.</summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> AccountMovementChartAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => AccountMovementChartAsync(from, to, new GlFlt(), ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> BranchAccountMovementAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        // Journal entries carry no branch column; branch movement is therefore
        // the posted document totals grouped by the branch_name stored on the
        // document headers (migration 023).
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(NULLIF(d.branch_name, ''), '-') AS Branch, d.doc_kind AS Kind,
                   COUNT(*) AS DocCount, COALESCE(SUM(d.grand_total), 0) AS Total
            FROM sales_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_date >= $from AND d.doc_date <= $to
            GROUP BY COALESCE(NULLIF(d.branch_name, ''), '-'), d.doc_kind
            UNION ALL
            SELECT COALESCE(NULLIF(d.branch_name, ''), '-'), d.doc_kind,
                   COUNT(*), COALESCE(SUM(d.grand_total), 0)
            FROM purchase_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_date >= $from AND d.doc_date <= $to
            GROUP BY COALESCE(NULLIF(d.branch_name, ''), '-'), d.doc_kind
            ORDER BY Branch, Kind;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    /// <summary>Branch account movement (Man 2026-12-25): the program
    /// knows the branch cards (branches table, migration 209), the
    /// accounts linked to each branch, and the movements on a branch:
    /// posted GL debit/credit/balance on every linked account plus
    /// posted sales/purchase/return document totals carrying the
    /// branch name/code. Branch names found on documents but with no
    /// card yet appear as unregistered rows so the gap is visible,
    /// never silent. Double-click/drill keys ride along.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> BranchMovementAsync(
        DateTime from, DateTime to, BranchFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        flt ??= new BranchFlt();
        const string sql = """
            WITH docs AS (
                SELECT COALESCE(NULLIF(d.branch_name,''),'-') AS BranchKey, d.doc_kind AS Kind,
                       COUNT(*) AS Cnt, COALESCE(SUM(d.grand_total),0) AS Total, MAX(d.doc_date) AS LastDate
                FROM sales_documents d
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code=$company
                        AND (CAST(co.company_id AS TEXT)=CAST(d.company_id AS TEXT) OR d.company_id=co.company_code))
                  AND CAST(d.is_deleted AS TEXT) IN ('0','false') AND d.status='Posted'
                  AND d.doc_date >= $from AND d.doc_date <= $to
                GROUP BY COALESCE(NULLIF(d.branch_name,''),'-'), d.doc_kind
                UNION ALL
                SELECT COALESCE(NULLIF(d.branch_name,''),'-'), d.doc_kind, COUNT(*),
                       COALESCE(SUM(d.grand_total),0), MAX(d.doc_date)
                FROM purchase_documents d
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code=$company
                        AND (CAST(co.company_id AS TEXT)=CAST(d.company_id AS TEXT) OR d.company_id=co.company_code))
                  AND CAST(d.is_deleted AS TEXT) IN ('0','false') AND d.status='Posted'
                  AND d.doc_date >= $from AND d.doc_date <= $to
                GROUP BY COALESCE(NULLIF(d.branch_name,''),'-'), d.doc_kind
            ),
            docagg AS (
                SELECT BranchKey,
                       SUM(Cnt) AS DocCount,
                       SUM(CASE WHEN Kind IN ('SAL','POS','INV') THEN Total ELSE 0 END) AS Sales,
                       SUM(CASE WHEN Kind IN ('PUR','RCV') THEN Total ELSE 0 END) AS Purchases,
                       SUM(CASE WHEN Kind LIKE '%RT%' OR Kind LIKE '%RET%' THEN Total ELSE 0 END) AS Returns,
                       MAX(LastDate) AS LastMovement
                FROM docs GROUP BY BranchKey
            ),
            cards AS (
                SELECT b.code AS BranchCode, COALESCE(NULLIF(b.name_ar,''),b.name_en,b.code) AS Branch,
                       b.name_en AS BranchEn, CAST(b.is_main AS TEXT) AS IsMain,
                       COALESCE(b.warehouse_code,'') AS Warehouse, COALESCE(b.cost_center_code,'') AS CostCenter,
                       CAST(b.is_active AS TEXT) AS IsActive, 'Card' AS CardState,
                       b.current_account_code AS CurrentAcc, b.cash_account_code AS CashAcc,
                       b.bank_account_code AS BankAcc, b.receivable_account_code AS RecAcc,
                       b.payable_account_code AS PayAcc, b.revenue_account_code AS RevAcc,
                       b.expense_account_code AS ExpAcc
                FROM branches b
                WHERE b.company_id=$company AND CAST(b.is_deleted AS TEXT) IN ('0','false')
                UNION ALL
                SELECT d.BranchKey, d.BranchKey, d.BranchKey, '0', '', '', '1', 'Unregistered',
                       NULL,NULL,NULL,NULL,NULL,NULL,NULL
                FROM docagg d
                WHERE $unreg='1' AND NOT EXISTS (
                    SELECT 1 FROM branches b WHERE b.company_id=$company
                      AND CAST(b.is_deleted AS TEXT) IN ('0','false')
                      AND (b.code=d.BranchKey OR b.name_ar=d.BranchKey OR b.name_en=d.BranchKey))
            ),
            linked AS (
                SELECT BranchCode,Branch,BranchEn,IsMain,Warehouse,CostCenter,IsActive,CardState,'Current' AS Role,CurrentAcc AS AccountCode FROM cards WHERE COALESCE(CurrentAcc,'')<>''
                UNION ALL SELECT BranchCode,Branch,BranchEn,IsMain,Warehouse,CostCenter,IsActive,CardState,'Cash',CashAcc FROM cards WHERE COALESCE(CashAcc,'')<>''
                UNION ALL SELECT BranchCode,Branch,BranchEn,IsMain,Warehouse,CostCenter,IsActive,CardState,'Bank',BankAcc FROM cards WHERE COALESCE(BankAcc,'')<>''
                UNION ALL SELECT BranchCode,Branch,BranchEn,IsMain,Warehouse,CostCenter,IsActive,CardState,'Receivable',RecAcc FROM cards WHERE COALESCE(RecAcc,'')<>''
                UNION ALL SELECT BranchCode,Branch,BranchEn,IsMain,Warehouse,CostCenter,IsActive,CardState,'Payable',PayAcc FROM cards WHERE COALESCE(PayAcc,'')<>''
                UNION ALL SELECT BranchCode,Branch,BranchEn,IsMain,Warehouse,CostCenter,IsActive,CardState,'Revenue',RevAcc FROM cards WHERE COALESCE(RevAcc,'')<>''
                UNION ALL SELECT BranchCode,Branch,BranchEn,IsMain,Warehouse,CostCenter,IsActive,CardState,'Expense',ExpAcc FROM cards WHERE COALESCE(ExpAcc,'')<>''
                UNION ALL SELECT BranchCode,Branch,BranchEn,IsMain,Warehouse,CostCenter,IsActive,CardState,'None','' FROM cards
                 WHERE COALESCE(CurrentAcc,'')='' AND COALESCE(CashAcc,'')='' AND COALESCE(BankAcc,'')=''
                   AND COALESCE(RecAcc,'')='' AND COALESCE(PayAcc,'')='' AND COALESCE(RevAcc,'')='' AND COALESCE(ExpAcc,'')=''
            )
            SELECT l.BranchCode AS BranchCode, l.Branch AS Branch, l.CardState AS CardState,
                   l.IsMain AS IsMain, l.Warehouse AS Warehouse, l.CostCenter AS CostCenter,
                   l.Role AS AccountRole, l.AccountCode AS AccountCode,
                   COALESCE(a.name_ar,a.account_name,'') AS AccountName,
                   COALESCE(gl.Debit,0) AS Debit, COALESCE(gl.Credit,0) AS Credit,
                   COALESCE(gl.Debit,0)-COALESCE(gl.Credit,0) AS Balance,
                   COALESCE(gl.LineCount,0) AS LineCount,
                   COALESCE(da.DocCount,0) AS DocCount, COALESCE(da.Sales,0) AS Sales,
                   COALESCE(da.Purchases,0) AS Purchases, COALESCE(da.Returns,0) AS Returns,
                   da.LastMovement AS LastMovement
            FROM linked l
            LEFT JOIN companies co ON co.company_code=$company
            LEFT JOIN chart_of_accounts a ON a.company_id=co.company_id AND a.account_code=l.AccountCode
            LEFT JOIN (
                SELECT a2.account_code AS Code,
                       SUM(COALESCE(le.base_debit,le.debit)) AS Debit,
                       SUM(COALESCE(le.base_credit,le.credit)) AS Credit, COUNT(*) AS LineCount
                FROM journal_entry_lines le
                INNER JOIN journal_entries j ON j.journal_entry_id=le.journal_entry_id
                INNER JOIN companies co2 ON co2.company_id=j.company_id AND co2.company_code=$company
                INNER JOIN chart_of_accounts a2 ON a2.account_id=le.account_id AND a2.company_id=j.company_id
                WHERE j.status IN (1,2) AND j.entry_date >= $from AND j.entry_date <= $to
                GROUP BY a2.account_code
            ) gl ON gl.Code=l.AccountCode
            LEFT JOIN docagg da ON da.BranchKey=l.BranchCode OR da.BranchKey=l.Branch OR da.BranchKey=l.BranchEn
            WHERE ($branch='' OR LOWER(l.BranchCode) LIKE $branchLike OR LOWER(l.Branch) LIKE $branchLike OR LOWER(COALESCE(l.BranchEn,'')) LIKE $branchLike)
              AND ($account='' OR l.AccountCode=$account OR LOWER(COALESCE(a.name_ar,'')) LIKE $accountLike)
              AND ($active='0' OR l.IsActive IN ('1','true'))
              AND ($zero='1' OR COALESCE(gl.Debit,0)+COALESCE(gl.Credit,0)<>0 OR COALESCE(da.DocCount,0)>0)
            ORDER BY l.Branch, l.Role, l.AccountCode;
            """;
        var branch = (flt.Branch ?? string.Empty).Trim();
        var account = (flt.Account ?? string.Empty).Trim();
        return await QueryAsync(sql, ct,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$branch", branch), ("$branchLike", "%" + branch.ToLowerInvariant() + "%"),
            ("$account", account), ("$accountLike", "%" + account.ToLowerInvariant() + "%"),
            ("$unreg", flt.IncludeUnregistered ? "1" : "0"),
            ("$active", flt.OnlyActive ? "1" : "0"),
            ("$zero", flt.ShowZero ? "1" : "0"));
    }

    public static async Task<IReadOnlyList<BranchCard>> BranchCardsAsync(CancellationToken ct)
    {
        DocSchema.Ensure();
        var rows = await QueryAsync("""
            SELECT id,code,name_ar,name_en,CAST(is_main AS TEXT) AS is_main,warehouse_code,
                   cost_center_code,current_account_code,cash_account_code,bank_account_code,
                   receivable_account_code,payable_account_code,revenue_account_code,
                   expense_account_code,city,country,phone,CAST(is_active AS TEXT) AS is_active,notes
            FROM branches WHERE company_id=$company AND CAST(is_deleted AS TEXT) IN ('0','false')
            ORDER BY code;
            """, ct, ("$company", Company));
        static string? S(IReadOnlyDictionary<string,object?> r,string k)=>Convert.ToString(r.GetValueOrDefault(k),CultureInfo.InvariantCulture);
        static bool B(IReadOnlyDictionary<string,object?> r,string k)=>S(r,k) is "1" or "true" or "True";
        return rows.Select(r=>new BranchCard(S(r,"id")??"",S(r,"code")??"",S(r,"name_ar"),S(r,"name_en"),B(r,"is_main"),
            S(r,"warehouse_code"),S(r,"cost_center_code"),S(r,"current_account_code"),S(r,"cash_account_code"),
            S(r,"bank_account_code"),S(r,"receivable_account_code"),S(r,"payable_account_code"),
            S(r,"revenue_account_code"),S(r,"expense_account_code"),S(r,"city"),S(r,"country"),S(r,"phone"),
            B(r,"is_active"),S(r,"notes"))).ToList();
    }

    public static async Task SaveBranchCardAsync(BranchCard c, string user, CancellationToken ct)
    {
        DocSchema.Ensure();
        if (string.IsNullOrWhiteSpace(c.Code)) throw new InvalidOperationException("Branch code is required.");
        if (string.IsNullOrWhiteSpace(c.NameAr) && string.IsNullOrWhiteSpace(c.NameEn))
            throw new InvalidOperationException("Branch name is required.");
        var id = string.IsNullOrWhiteSpace(c.Id) ? Guid.NewGuid().ToString("D") : c.Id;
        await ExecuteAsync("""
            INSERT INTO branches (id,company_id,code,name_ar,name_en,is_main,warehouse_code,cost_center_code,
              current_account_code,cash_account_code,bank_account_code,receivable_account_code,payable_account_code,
              revenue_account_code,expense_account_code,city,country,phone,is_active,notes,created_by,updated_by)
            VALUES ($id,$company,$code,$nameAr,$nameEn,$main,$wh,$cc,$cur,$cash,$bank,$rec,$pay,$rev,$exp,$city,$country,$phone,$active,$notes,$user,$user)
            ON CONFLICT(id) DO UPDATE SET code=EXCLUDED.code,name_ar=EXCLUDED.name_ar,name_en=EXCLUDED.name_en,
              is_main=EXCLUDED.is_main,warehouse_code=EXCLUDED.warehouse_code,cost_center_code=EXCLUDED.cost_center_code,
              current_account_code=EXCLUDED.current_account_code,cash_account_code=EXCLUDED.cash_account_code,
              bank_account_code=EXCLUDED.bank_account_code,receivable_account_code=EXCLUDED.receivable_account_code,
              payable_account_code=EXCLUDED.payable_account_code,revenue_account_code=EXCLUDED.revenue_account_code,
              expense_account_code=EXCLUDED.expense_account_code,city=EXCLUDED.city,country=EXCLUDED.country,
              phone=EXCLUDED.phone,is_active=EXCLUDED.is_active,notes=EXCLUDED.notes,updated_by=EXCLUDED.updated_by;
            """, ct,
            ("$id",id),("$company",Company),("$code",c.Code.Trim()),("$nameAr",c.NameAr),("$nameEn",c.NameEn),
            ("$main",DatabaseRuntime.IsPostgreSql()?(object)c.IsMain:(c.IsMain?1:0)),
            ("$wh",c.WarehouseCode),("$cc",c.CostCenterCode),("$cur",c.CurrentAccount),("$cash",c.CashAccount),
            ("$bank",c.BankAccount),("$rec",c.ReceivableAccount),("$pay",c.PayableAccount),("$rev",c.RevenueAccount),
            ("$exp",c.ExpenseAccount),("$city",c.City),("$country",c.Country),("$phone",c.Phone),
            ("$active",DatabaseRuntime.IsPostgreSql()?(object)c.IsActive:(c.IsActive?1:0)),
            ("$notes",c.Notes),("$user",user));
    }

    public static async Task DeleteBranchCardAsync(string id, string user, CancellationToken ct)
    {
        DocSchema.Ensure();
        await ExecuteAsync("UPDATE branches SET is_deleted=" +
            (DatabaseRuntime.IsPostgreSql()?"true":"1") +
            ",updated_by=$user WHERE company_id=$company AND id=$id;", ct,
            ("$company",Company),("$id",id),("$user",user));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CashFlowSectionsAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        // Exact counterpart allocation: for every posted entry
        // that touches a CASH/BANK-role account, each non-cash
        // counterpart line contributes the NEGATIVE of its signed
        // amount to its section — EQUITY or non-current LIABILITY
        // (role / system_role) is Financing, non-current ASSET is
        // Investing, everything else is Operating. A balanced
        // entry makes the sections sum to the cash movement
        // exactly, including multi-counterpart entries (buy a
        // fixed asset 1000 with cash 600 + loan 400: Investing
        // -1000, Financing +400, net -600). The previous rule
        // classified the whole cash line by the FIRST counterpart
        // line, so section totals depended on line order. Pure
        // cash<->bank transfers have no non-cash counterpart and
        // correctly contribute nothing. No code prefixes, no
        // name guesses (issue 39).
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT CASE
                     WHEN a.account_type = 'EQUITY' THEN 'Financing'
                     WHEN a.account_type = 'LIABILITY' AND (
                            COALESCE(a.account_role, '') IN
                                ('LONG_TERM_LIABILITY', 'LEASE_LIABILITY',
                                 'NON_CURRENT_LIABILITY')
                            OR COALESCE(NULLIF(a.system_role, ''),
                                        p.system_role, '') =
                                'SYSTEM_CLASS_NON_CURRENT_LIABILITY')
                         THEN 'Financing'
                     WHEN a.account_type = 'ASSET' AND (
                            COALESCE(a.account_role, '') IN
                                ('FIXED_ASSETS', 'ACCUMULATED_DEPRECIATION')
                            OR COALESCE(NULLIF(a.system_role, ''),
                                        p.system_role, '') =
                                'SYSTEM_CLASS_NON_CURRENT_ASSET')
                         THEN 'Investing'
                     ELSE 'Operating' END AS Section,
                   COALESCE(SUM(-(COALESCE(l.base_debit, l.debit)
                                  - COALESCE(l.base_credit, l.credit))), 0) AS Amount
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
            INNER JOIN companies co ON co.company_id = j.company_id
            LEFT JOIN chart_of_accounts p ON p.account_id = a.parent_account_id
            WHERE co.company_code = $company AND j.status IN (1, 2)
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND COALESCE(a.account_role, '') NOT IN ('CASH', 'BANK')
              AND j.entry_date >= $from AND j.entry_date <= $to
              AND EXISTS (
                    SELECT 1 FROM journal_entry_lines lc
                    INNER JOIN chart_of_accounts ac
                        ON ac.account_id = lc.account_id
                       AND ac.company_id = j.company_id
                    WHERE lc.journal_entry_id = j.journal_entry_id
                      AND COALESCE(ac.account_role, '') IN ('CASH', 'BANK'))
            GROUP BY Section
            ORDER BY Section;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CashPositionAsync(
        DateTime asOf, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix($"""
            SELECT COALESCE(SUM(COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit)), 0) AS Balance
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
            INNER JOIN companies co ON co.company_id = j.company_id
            WHERE co.company_code = $company AND j.status IN (1, 2) AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND {CashAccountSql}
              AND j.entry_date <= $asof;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$asof", FmtDate(asOf)));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> DormantAccountsAsync(
        int days, CancellationToken ct)
    {
        DocSchema.Ensure();
        var cutoff = FmtDate(AppClock.Today.AddDays(-Math.Max(0, days)));
        var sql = PgBoolFix("""
            SELECT a.account_code AS AccountCode,
                   COALESCE(a.name_ar, a.account_name) AS AccountName,
                   a.account_type AS AccountType,
                   COALESCE(pa.account_code, '') AS ParentCode,
                   CAST(a.is_active AS TEXT) AS IsActive,
                   CAST(a.is_postable AS TEXT) AS IsPostable,
                   COUNT(m.entry_date) AS MoveCount,
                   COALESCE(SUM(m.debit), 0) AS Debit,
                   COALESCE(SUM(m.credit), 0) AS Credit,
                   COALESCE(SUM(m.debit - m.credit), 0) AS Balance,
                   MAX(m.entry_date) AS LastMoveDate
            FROM chart_of_accounts a
            INNER JOIN companies co ON co.company_id = a.company_id
            LEFT JOIN chart_of_accounts pa ON pa.account_id = a.parent_account_id
            LEFT JOIN (
                SELECT l.account_id AS aid, COALESCE(l.base_debit, l.debit) AS debit, COALESCE(l.base_credit, l.credit) AS credit, j.entry_date AS entry_date
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                WHERE j.status IN (1, 2)
            ) m ON m.aid = a.account_id
            WHERE co.company_code = $company AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            GROUP BY a.account_id, a.account_code, a.name_ar, a.account_name,
                     a.account_type, pa.account_code, a.is_active, a.is_postable
            HAVING COALESCE(MAX(m.entry_date), '0001-01-01') < $cutoff
            ORDER BY a.account_code;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$cutoff", cutoff));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CollectionRatesAsync(
        CancellationToken ct)
        => CollectionRatesAsync(new DateTime(1900, 1, 1), AppClock.Today, ct);

    /// <summary>Collection analysis for a period (Man 2026-12-25,
    /// Accounts Analysis): invoiced vs collected per customer inside
    /// the period, with document counts and last invoice/payment
    /// dates; balance is the period movement balance.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CollectionRatesAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(c.code, CAST(pl.party_id AS TEXT)) AS PartyCode,
                   COALESCE(NULLIF(c.name_en, ''), c.name_ar, '') AS PartyName,
                   COALESCE(c.phone, '') AS Phone,
                   COALESCE(SUM(COALESCE(pl.base_debit, pl.debit)), 0) AS Invoiced,
                   COALESCE(SUM(COALESCE(pl.base_credit, pl.credit)), 0) AS Collected,
                   COALESCE(SUM(COALESCE(pl.base_debit, pl.debit) - COALESCE(pl.base_credit, pl.credit)), 0) AS Balance,
                   CASE WHEN SUM(COALESCE(pl.base_debit, pl.debit)) = 0 THEN 0 ELSE SUM(COALESCE(pl.base_credit, pl.credit)) / SUM(COALESCE(pl.base_debit, pl.debit)) END AS CollectionPct,
                   SUM(CASE WHEN COALESCE(pl.base_debit, pl.debit) > 0 THEN 1 ELSE 0 END) AS InvoiceCount,
                   SUM(CASE WHEN COALESCE(pl.base_credit, pl.credit) > 0 THEN 1 ELSE 0 END) AS PaymentCount,
                   MAX(CASE WHEN COALESCE(pl.base_debit, pl.debit) > 0 THEN pl.entry_date END) AS LastInvoiceDate,
                   MAX(CASE WHEN COALESCE(pl.base_credit, pl.credit) > 0 THEN pl.entry_date END) AS LastPaymentDate
            FROM party_ledger pl
            LEFT JOIN parties c ON c.ledger_id = pl.party_id AND c.company_id = pl.company_id AND c.kind = 'C'
            WHERE pl.company_id = $company AND pl.party_kind = 'C'
              AND pl.entry_date >= $from AND pl.entry_date <= $to
            GROUP BY pl.party_id, c.code, c.name_en, c.name_ar, c.phone
            HAVING ABS(COALESCE(SUM(COALESCE(pl.base_debit, pl.debit)), 0)) > 0.0001
                OR ABS(COALESCE(SUM(COALESCE(pl.base_credit, pl.credit)), 0)) > 0.0001
            ORDER BY PartyCode;
            """;
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> AccountComparisonAsync(
        DateTime f1, DateTime t1, DateTime f2, DateTime t2, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT a.account_code AS AccountCode,
                   a.name_ar AS AccountName,
                   a.account_type AS AccountType,
                   COALESCE(pa.account_code, '') AS ParentCode,
                   COALESCE(SUM(CASE WHEN j.entry_date >= $f1 AND j.entry_date <= $t1 THEN COALESCE(l.base_debit, l.debit) ELSE 0 END), 0) AS Debit1,
                   COALESCE(SUM(CASE WHEN j.entry_date >= $f1 AND j.entry_date <= $t1 THEN COALESCE(l.base_credit, l.credit) ELSE 0 END), 0) AS Credit1,
                   COALESCE(SUM(CASE WHEN j.entry_date >= $f1 AND j.entry_date <= $t1 THEN COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit) ELSE 0 END), 0) AS Balance1,
                   COALESCE(SUM(CASE WHEN j.entry_date >= $f2 AND j.entry_date <= $t2 THEN COALESCE(l.base_debit, l.debit) ELSE 0 END), 0) AS Debit2,
                   COALESCE(SUM(CASE WHEN j.entry_date >= $f2 AND j.entry_date <= $t2 THEN COALESCE(l.base_credit, l.credit) ELSE 0 END), 0) AS Credit2,
                   COALESCE(SUM(CASE WHEN j.entry_date >= $f2 AND j.entry_date <= $t2 THEN COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit) ELSE 0 END), 0) AS Balance2,
                   COALESCE(SUM(CASE WHEN j.entry_date >= $f2 AND j.entry_date <= $t2 THEN COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit) ELSE 0 END), 0)
                     - COALESCE(SUM(CASE WHEN j.entry_date >= $f1 AND j.entry_date <= $t1 THEN COALESCE(l.base_debit, l.debit) - COALESCE(l.base_credit, l.credit) ELSE 0 END), 0) AS Diff
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
            LEFT JOIN chart_of_accounts pa ON pa.account_id = a.parent_account_id
            INNER JOIN companies co ON co.company_id = j.company_id
            WHERE co.company_code = $company AND j.status IN (1, 2) AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND ((j.entry_date >= $f1 AND j.entry_date <= $t1) OR (j.entry_date >= $f2 AND j.entry_date <= $t2))
            GROUP BY a.account_code, a.name_ar, a.account_type, pa.account_code
            ORDER BY AccountCode;
            """);
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$f1", FmtDate(f1)), ("$t1", FmtDate(t1)), ("$f2", FmtDate(f2)), ("$t2", FmtDate(t2)));
    }

    // ---------------- Bonds ----------------

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CashJournalAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix($"""
            SELECT j.entry_date AS EntryDate,
                   COALESCE(j.document_number, j.journal_entry_id) AS DocNo,
                   COALESCE(j.description, '') AS Description,
                   COALESCE(j.reference_number, '') AS Reference,
                   COALESCE(SUM(COALESCE(l.base_debit, l.debit)), 0) AS Debit,
                   COALESCE(SUM(COALESCE(l.base_credit, l.credit)), 0) AS Credit,
                   CASE j.status WHEN 0 THEN 'Draft' WHEN 1 THEN 'Posted' ELSE 'Reversed' END AS Status
            FROM journal_entries j
            INNER JOIN journal_entry_lines l ON l.journal_entry_id = j.journal_entry_id
            INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
            INNER JOIN companies co ON co.company_id = j.company_id
            WHERE co.company_code = $company AND CAST(a.is_deleted AS TEXT) IN ('0', 'false') AND {CashAccountSql}
              AND j.status IN (1, 2)
              AND j.entry_date >= $from AND j.entry_date <= $to
            GROUP BY j.journal_entry_id, j.entry_date, j.document_number, j.description, j.reference_number, j.status
            ORDER BY j.entry_date DESC, j.journal_entry_id DESC;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    /// <summary>
    /// Cash journal lines (Man 2026-12-25): the cash day-book is a
    /// report AND the main entry window. Every row is one journal
    /// voucher whose one side is the cash account; the row shows
    /// the counterpart account line (name, debit, credit, currency,
    /// base-currency equivalent, statement). Entries touching the
    /// cash account from any window appear; only CSH-series rows
    /// created here may be edited/deleted here.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CashJournalLinesAsync(
        DateTime from, DateTime to, string cashAccountCode, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT CAST(j.journal_entry_id AS TEXT) AS EntryId,
                   j.entry_date AS EntryDate,
                   COALESCE(j.document_number, CAST(j.journal_entry_id AS TEXT)) AS DocNo,
                   j.status AS Status,
                   a.account_code AS AccountCode,
                   COALESCE(NULLIF(a.name_ar, ''), a.account_name) AS AccountNameAr,
                   COALESCE(NULLIF(a.name_en, ''), a.account_name) AS AccountNameEn,
                   COALESCE(l.debit, 0) AS Debit,
                   COALESCE(l.credit, 0) AS Credit,
                   COALESCE(j.currency_code, '') AS Currency,
                   COALESCE(j.exchange_rate, 1) AS Rate,
                   COALESCE(COALESCE(l.base_debit, l.debit), 0)
                     + COALESCE(COALESCE(l.base_credit, l.credit), 0) AS Equivalent,
                   COALESCE(NULLIF(l.note, ''), COALESCE(j.description, '')) AS Statement,
                   l.line_number AS LineNo
            FROM journal_entry_lines l
            INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
            INNER JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = j.company_id
            INNER JOIN companies co ON co.company_id = j.company_id
            WHERE co.company_code = $company
              AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
              AND a.account_code <> $cash
              AND j.entry_date >= $from AND j.entry_date <= $to
              AND EXISTS (
                    SELECT 1 FROM journal_entry_lines cl
                    INNER JOIN chart_of_accounts ca
                        ON ca.account_id = cl.account_id AND ca.company_id = j.company_id
                    WHERE cl.journal_entry_id = j.journal_entry_id
                      AND ca.account_code = $cash)
            ORDER BY j.entry_date, j.document_number, l.line_number;
            """);
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$cash", cashAccountCode ?? string.Empty));
    }

    // ---------------- Invoices ----------------

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> InvoiceProfitsAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        // Step 6: Cost is the valuation engine's signed cost_amount for
        // the document's own movements — valued per cost_method, in
        // base units, at posting time. The old formula (line qty in the
        // CHOSEN unit x the card's avg_cost, which no posting path ever
        // updated) reported a margin of 235 on a true profit of 100 in
        // the sweep case. Sales returns are included, netted: their
        // revenue and their re-entry cost both reverse.
        var sql = PgBoolFix("""
            SELECT d.doc_date AS DocDate,
                   d.doc_no AS DocNo,
                   COALESCE(d.party_name, '') AS PartyName,
                   CASE WHEN d.doc_kind = 'SRT' THEN -COALESCE(SUM(l.line_total), 0)
                        ELSE COALESCE(SUM(l.line_total), 0) END AS Revenue,
                   -COALESCE((
                       SELECT SUM(mv.cost_amount) FROM item_stock_movements mv
                       WHERE mv.company_id = $company AND mv.document_no = d.doc_no
                         AND mv.movement_type IN ('SAL', 'POS', 'SRT') AND CAST(mv.is_deleted AS TEXT) IN ('0', 'false')
                   ), 0) AS Cost,
                   (CASE WHEN d.doc_kind = 'SRT' THEN -COALESCE(SUM(l.line_total), 0)
                         ELSE COALESCE(SUM(l.line_total), 0) END)
                   + COALESCE((
                       SELECT SUM(mv.cost_amount) FROM item_stock_movements mv
                       WHERE mv.company_id = $company AND mv.document_no = d.doc_no
                         AND mv.movement_type IN ('SAL', 'POS', 'SRT') AND CAST(mv.is_deleted AS TEXT) IN ('0', 'false')
                   ), 0) AS Profit,
                   CASE WHEN SUM(l.line_total) = 0 THEN 0
                        ELSE ((CASE WHEN d.doc_kind = 'SRT' THEN -COALESCE(SUM(l.line_total), 0)
                                    ELSE COALESCE(SUM(l.line_total), 0) END)
                              + COALESCE((
                                  SELECT SUM(mv.cost_amount) FROM item_stock_movements mv
                                  WHERE mv.company_id = $company AND mv.document_no = d.doc_no
                                    AND mv.movement_type IN ('SAL', 'POS', 'SRT') AND CAST(mv.is_deleted AS TEXT) IN ('0', 'false')
                              ), 0))
                             / (CASE WHEN d.doc_kind = 'SRT' THEN -SUM(l.line_total) ELSE SUM(l.line_total) END) END AS MarginPct
            FROM sales_documents d
            INNER JOIN sales_document_lines l ON l.doc_id = d.doc_id
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS', 'SRT') AND d.doc_date >= $from AND d.doc_date <= $to
            GROUP BY d.doc_id, d.doc_date, d.doc_no, d.party_name, d.doc_kind
            ORDER BY d.doc_date DESC, d.doc_no DESC;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PackingListAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        var sql = PgBoolFix("""
            SELECT d.doc_date AS DocDate,
                   d.doc_no AS DocNo,
                   COALESCE(d.party_name, '') AS PartyName,
                   COALESCE(l.item_code, '') AS ItemCode,
                   COALESCE(l.description, '') AS ItemName,
                   COALESCE(l.qty, 0) AS Qty,
                   COALESCE(l.unit, '') AS Unit,
                   COALESCE(l.qty, 0) * COALESCE(m.weight_net, 0) AS WeightNet,
                   COALESCE(l.qty, 0) * COALESCE(m.weight_gross, 0) AS WeightGross
            FROM sales_documents d
            INNER JOIN sales_document_lines l ON l.doc_id = d.doc_id
            LEFT JOIN items m ON m.company_id = $company AND m.code = l.item_code
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'DLV', 'POS') AND d.doc_date >= $from AND d.doc_date <= $to
            ORDER BY d.doc_date DESC, d.doc_no DESC, l.line_no;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    // ---------------- POS ----------------

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PosCashReportAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        // sales_documents has no terminal/session column; POS documents are
        // doc_kind='POS' and the schedule groups them by date + warehouse.
        DocSchema.Ensure();
        const string sql = """
            SELECT d.doc_date AS DocDate,
                   COALESCE(NULLIF(d.warehouse_name, ''), CAST(d.warehouse_id AS TEXT)) AS Warehouse,
                   COUNT(*) AS DocCount,
                   COALESCE(SUM(d.subtotal), 0) AS Subtotal,
                   COALESCE(SUM(d.discount_amount), 0) AS Discount,
                   COALESCE(SUM(d.tax_amount), 0) AS Tax,
                   COALESCE(SUM(d.grand_total), 0) AS Total,
                   CASE WHEN COUNT(*) = 0 THEN 0 ELSE SUM(d.grand_total) / COUNT(*) END AS AvgTicket
            FROM sales_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind = 'POS' AND d.doc_date >= $from AND d.doc_date <= $to
            GROUP BY d.doc_date, COALESCE(NULLIF(d.warehouse_name, ''), CAST(d.warehouse_id AS TEXT))
            ORDER BY d.doc_date DESC;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    /// <summary>Per-terminal / per-cashier POS performance (sales
    /// cycle W9, migration 104): sales count and gross, returns,
    /// discounts given, paid-outs and average basket for the sessions
    /// in the period. The aggregation itself lives in PosRepository
    /// (the session world is keyed by session id, not by document
    /// columns); this is its RptQuery-shaped projection.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PosPerformanceAsync(
        DateTime from, DateTime to, string? terminalCode, string? cashier, CancellationToken ct)
    {
        DocSchema.Ensure();
        var connection = DatabaseRuntime.GetConnectionString()
            ?? throw new AppError(ErrorCodes.DatabaseNotInitialized, "No database connection is configured for the POS performance report.");
        var repo = new ShouTech.Infrastructure.PosRepository(DatabaseRuntime.GetProvider(), connection);
        var rows = await repo.GetPerformanceAsync(Company, from, to, terminalCode, cashier, ct);
        return rows.Select(r => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
        {
            ["Terminal"] = r.TerminalCode,
            ["Cashier"] = r.Cashier,
            ["SalesCount"] = r.SalesCount,
            ["GrossSales"] = r.GrossSales,
            ["ReturnsCount"] = r.ReturnsCount,
            ["ReturnsTotal"] = r.ReturnsTotal,
            ["Discounts"] = r.DiscountsGiven,
            ["PaidOuts"] = r.PaidOuts,
            ["PaidIns"] = r.PaidIns,
            ["NetSales"] = r.NetSales,
            ["AvgBasket"] = r.AverageBasket
        }).ToList();
    }

    // ---------------- Customers ----------------

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CustomerDueAsync(
        CancellationToken ct)
    {
        // Written against party_ledger + the canonical parties master
        // (migration 061) — the only party store that exists now.
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(c.code, CAST(pl.party_id AS TEXT)) AS PartyCode,
                   COALESCE(NULLIF(c.name_en, ''), c.name_ar, '') AS PartyName,
                   COALESCE(c.phone, '') AS Phone,
                   COALESCE(SUM(COALESCE(pl.base_debit, pl.debit)), 0) AS Invoiced,
                   COALESCE(SUM(COALESCE(pl.base_credit, pl.credit)), 0) AS Collected,
                   COALESCE(SUM(COALESCE(pl.base_debit, pl.debit) - COALESCE(pl.base_credit, pl.credit)), 0) AS Balance,
                   MIN(pl.entry_date) AS OldestDate
            FROM party_ledger pl
            LEFT JOIN parties c ON c.ledger_id = pl.party_id AND c.company_id = pl.company_id AND c.kind = 'C'
            WHERE pl.company_id = $company AND pl.party_kind = 'C'
            GROUP BY pl.party_id, c.code, c.name_en, c.name_ar, c.phone
            HAVING COALESCE(SUM(COALESCE(pl.base_debit, pl.debit) - COALESCE(pl.base_credit, pl.credit)), 0) > 0.0001
            ORDER BY OldestDate, Balance DESC;
            """;
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> TargetsAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        // targets (migration 036, parallel chunk): owner_kind PARTY/REP,
        // owner_code, period_start, target_amount. Actuals are posted sales
        // totals in the same range; parties with sales but no target row are
        // unioned in with a zero target.
        DocSchema.Ensure();
        const string sql = """
            SELECT t.owner_code AS PartyCode,
                   COALESCE(NULLIF(c.name_en, ''), c.name_ar, t.owner_code) AS PartyName,
                   COALESCE(SUM(t.target_amount), 0) AS Target,
                   COALESCE((SELECT SUM(d.grand_total) FROM sales_documents d
                     WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                       AND d.doc_kind IN ('SAL', 'POS') AND d.party_code = t.owner_code
                       AND d.doc_date >= $from AND d.doc_date <= $to), 0) AS Actual
            FROM targets t
            LEFT JOIN parties c ON c.company_id = t.company_id AND c.kind = 'C' AND c.code = t.owner_code
            WHERE t.company_id = $company AND t.owner_kind = 'PARTY'
              AND t.period_start >= $from AND t.period_start <= $to
            GROUP BY t.owner_code, c.name_en, c.name_ar
            UNION ALL
            SELECT d.party_code, COALESCE(MAX(d.party_name), d.party_code), 0,
                   COALESCE(SUM(d.grand_total), 0)
            FROM sales_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS') AND COALESCE(d.party_code, '') <> ''
              AND d.doc_date >= $from AND d.doc_date <= $to
              AND NOT EXISTS (SELECT 1 FROM targets t2
                  WHERE t2.company_id = $company AND t2.owner_kind = 'PARTY' AND t2.owner_code = d.party_code
                    AND t2.period_start >= $from AND t2.period_start <= $to)
            GROUP BY d.party_code
            ORDER BY PartyCode;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByPartyAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesByPartyAsync(from, to, null, ct);

    /// <summary>Net posted sales by customer (S2-R1): returns (SRT)
    /// subtract, amounts are base-currency (grand_total *
    /// exchange_rate), so Actual reconciles with the period net.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByPartyAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT COALESCE(d.party_code, '') AS PartyCode,
                   COALESCE(MAX(d.party_name), '') AS PartyName,
                   SUM(CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE 1 END) AS DocCount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE d.subtotal END
                                * {SalRate("d")}), 0) AS Subtotal,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE d.tax_amount END
                                * {SalRate("d")}), 0) AS Tax,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE d.grand_total END
                                * {SalRate("d")}), 0) AS Invoiced,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN d.grand_total ELSE 0 END
                                * {SalRate("d")}), 0) AS Returns,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.grand_total ELSE d.grand_total END
                                * {SalRate("d")}), 0) AS Actual,
                   MAX(d.doc_date) AS LastDate
            FROM sales_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS', 'SRT') AND d.doc_date >= $from AND d.doc_date <= $to
            {SalWhere("d")}
            GROUP BY d.party_code
            ORDER BY Actual DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    // ---------------- Sales catalog (spec section 13 classes) ----------------

    /// <summary>Net sales per day/month/year from posted documents:
    /// invoices (SAL/POS) minus returns (SRT), so the period total
    /// reconciles with the by-customer and by-warehouse reports.</summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByPeriodAsync(
        DateTime from, DateTime to, string granularity, CancellationToken ct)
        => SalesByPeriodAsync(from, to, granularity, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByPeriodAsync(
        DateTime from, DateTime to, string granularity, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var len = granularity switch { "Day" => 10, "Year" => 4, _ => 7 };
        var sql = $"""
            SELECT substr(CAST(d.doc_date AS TEXT), 1, {len}) AS Period,
                   SUM(CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE 1 END) AS DocCount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE d.grand_total END
                                * {SalRate("d")}), 0) AS Invoiced,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN d.grand_total ELSE 0 END
                                * {SalRate("d")}), 0) AS Returns,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.grand_total ELSE d.grand_total END
                                * {SalRate("d")}), 0) AS Net
            FROM sales_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS', 'SRT') AND d.doc_date >= $from AND d.doc_date <= $to
            {SalWhere("d")}
            GROUP BY substr(CAST(d.doc_date AS TEXT), 1, {len})
            ORDER BY Period;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    /// <summary>Net posted sales grouped by warehouse (spec: sales by warehouse).</summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByWarehouseAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesByWarehouseAsync(from, to, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByWarehouseAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT COALESCE(CAST(w.warehouse_code AS TEXT), '') AS WarehouseCode,
                   COALESCE(NULLIF(d.warehouse_name, ''), NULLIF(w.warehouse_name_en, ''), w.warehouse_name_ar, '') AS WarehouseName,
                   SUM(CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE 1 END) AS DocCount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.subtotal ELSE d.subtotal END
                                * {SalRate("d")}), 0) AS Subtotal,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.tax_amount ELSE d.tax_amount END
                                * {SalRate("d")}), 0) AS Tax,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.grand_total ELSE d.grand_total END
                                * {SalRate("d")}), 0) AS Total
            FROM sales_documents d
            LEFT JOIN warehouses w ON w.company_id = $company AND w.warehouse_id = d.warehouse_id
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS', 'SRT') AND d.doc_date >= $from AND d.doc_date <= $to
            {SalWhere("d")}
            GROUP BY COALESCE(CAST(w.warehouse_code AS TEXT), ''),
                     COALESCE(NULLIF(d.warehouse_name, ''), NULLIF(w.warehouse_name_en, ''), w.warehouse_name_ar, '')
            ORDER BY Total DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    /// <summary>Net posted sales grouped by items group
    /// (items.group_code, S2-R1): returns subtract, amounts are
    /// base-currency; lines whose item carries no group (or no
    /// item) fall in the empty-code bucket, never dropped.</summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByGroupAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesByGroupAsync(from, to, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByGroupAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT agg.GroupCode AS GroupCode,
                   COALESCE((SELECT COALESCE(NULLIF(g.group_name_en, ''), g.group_name)
                             FROM item_groups g
                             WHERE g.company_id = $company AND g.kind = 'itemsGroup' AND g.group_code = agg.GroupCode
                             ORDER BY g.group_id LIMIT 1), '') AS GroupName,
                   agg.DocCount AS DocCount,
                   agg.Qty AS Qty,
                   agg.Subtotal AS Subtotal,
                   agg.Tax AS Tax,
                   agg.Total AS Total
            FROM (
                SELECT COALESCE(NULLIF(m.group_code, ''), '') AS GroupCode,
                       COUNT(DISTINCT CASE WHEN d.doc_kind = 'SRT' THEN NULL ELSE d.doc_id END) AS DocCount,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty ELSE l.qty END), 0) AS Qty,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                    * {SalRate("d")}), 0) AS Subtotal,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_tax ELSE l.line_tax END
                                    * {SalRate("d")}), 0) AS Tax,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_total ELSE l.line_total END
                                    * {SalRate("d")}), 0) AS Total
                FROM sales_document_lines l
                INNER JOIN sales_documents d ON d.doc_id = l.doc_id
                LEFT JOIN items m
                  ON m.company_id = $company AND m.item_id = l.item_id
                WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('SAL', 'POS', 'SRT') AND d.doc_date >= $from AND d.doc_date <= $to
                {SalWhere("d")} {SalLineWhere("l", "m")}
                GROUP BY COALESCE(NULLIF(m.group_code, ''), '')
            ) agg
            ORDER BY Total DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    /// <summary>Posted sales returns with their recorded reasons
    /// (spec: sales returns and return reasons).</summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesReturnsAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesReturnsAsync(from, to, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesReturnsAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT d.doc_date AS DocDate,
                   d.doc_no AS DocNo,
                   COALESCE(d.party_code, '') AS PartyCode,
                   COALESCE(d.party_name, '') AS PartyName,
                   COALESCE(d.return_reason_code, '') AS ReasonCode,
                   COALESCE(NULLIF(r.name_en, ''), r.name_ar, d.return_reason_code, '') AS ReasonName,
                   COALESCE(d.subtotal, 0) AS Subtotal,
                   COALESCE(d.tax_amount, 0) AS Tax,
                   COALESCE(d.grand_total, 0) AS Total,
                   COALESCE(NULLIF(d.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company)) AS Currency
            FROM sales_documents d
            LEFT JOIN srt_return_reasons r
              ON r.code = d.return_reason_code
             AND (r.company_id = $company OR r.company_id = '')
             AND CAST(r.is_deleted AS TEXT) IN ('0', 'false')
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind = 'SRT' AND d.doc_date >= $from AND d.doc_date <= $to
            {SalWhere("d")}
            ORDER BY d.doc_date DESC, d.doc_no DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    /// <summary>Contract fulfillment: contracted vs delivered vs invoiced
    /// value per contract overlapping the period (spec: contracts).</summary>
    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ContractFulfillmentAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => ContractFulfillmentAsync(from, to, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ContractFulfillmentAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT c.contract_no AS ContractNo,
                   COALESCE(c.party_name, '') AS PartyName,
                   c.status AS Status,
                   c.start_date AS StartDate,
                   c.end_date AS EndDate,
                   COALESCE(SUM(l.contracted_qty * l.unit_price), 0) AS ContractedValue,
                   COALESCE(SUM(l.delivered_qty * l.unit_price), 0) AS DeliveredValue,
                   COALESCE(SUM(l.invoiced_qty * l.unit_price), 0) AS InvoicedValue,
                   COALESCE(SUM(l.contracted_qty * l.unit_price), 0) - COALESCE(SUM(l.invoiced_qty * l.unit_price), 0) AS RemainingValue,
                   CASE WHEN COALESCE(SUM(l.contracted_qty * l.unit_price), 0) = 0 THEN 0
                        ELSE COALESCE(SUM(l.invoiced_qty * l.unit_price), 0) * 100.0 / SUM(l.contracted_qty * l.unit_price) END AS FulfillmentPct
            FROM sct_contracts c
            LEFT JOIN sct_contract_lines l
              ON l.contract_id = c.contract_id AND l.company_id = c.company_id
             AND CAST(l.is_deleted AS TEXT) IN ('0', 'false')
            WHERE c.company_id = $company AND CAST(c.is_deleted AS TEXT) IN ('0', 'false')
              AND c.start_date <= $to AND c.end_date >= $from
            {SalContractWhere("c")}
            GROUP BY c.contract_no, c.party_name, c.status, c.start_date, c.end_date
            ORDER BY c.end_date, c.contract_no;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    // ---------------- Purchase catalog (P1) ----------------
    // The purchase mirror of the sales catalog above: posted purchase
    // invoices (PUR) net of posted purchase returns (PRT), amounts in
    // BASE currency (grand_total * exchange_rate) so the by-supplier,
    // by-item, by-period, by-warehouse and by-group totals all
    // reconcile to the same period net. Drafts never count. Every
    // query scopes through the dual company-key join (manual code key
    // + chain Guid key) and honours the shared PurFlt fragment.

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesBySupplierAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => PurchasesBySupplierAsync(from, to, null, ct);

    /// <summary>Net posted purchases by supplier, with the paid/open
    /// split of the invoices and each supplier's share of the net.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesBySupplierAsync(
        DateTime from, DateTime to, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT agg.PartyCode AS PartyCode,
                   agg.PartyName AS PartyName,
                   agg.DocCount AS DocCount,
                   agg.Subtotal AS Subtotal,
                   agg.Tax AS Tax,
                   agg.Total AS Total,
                   agg.PaidBase AS PaidBase,
                   agg.OpenBase AS OpenBase,
                   CASE WHEN COALESCE(SUM(agg.Total) OVER (), 0) = 0 THEN 0
                        ELSE agg.Total * 1.0 / SUM(agg.Total) OVER () END AS SharePct
            FROM (
                SELECT COALESCE(NULLIF(d.party_code, ''), s.code, '') AS PartyCode,
                       COALESCE(NULLIF(s.name_en, ''), s.name_ar, MAX(d.party_name), '') AS PartyName,
                       SUM(CASE WHEN d.doc_kind = 'PRT' THEN 0 ELSE 1 END) AS DocCount,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -d.subtotal ELSE d.subtotal END
                                    * {PurRate("d")}), 0) AS Subtotal,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -d.tax_amount ELSE d.tax_amount END
                                    * {PurRate("d")}), 0) AS Tax,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -d.grand_total ELSE d.grand_total END
                                    * {PurRate("d")}), 0) AS Total,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN 0 ELSE COALESCE(d.paid_amount, 0) END
                                    * {PurRate("d")}), 0) AS PaidBase,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN 0
                                         ELSE d.grand_total - COALESCE(d.paid_amount, 0) END
                                    * {PurRate("d")}), 0) AS OpenBase
                FROM purchase_documents d
                {PurCompanyJoin("d")}
                {PurSupplierJoin("d")}
                WHERE CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('PUR', 'PRT') AND d.doc_date >= $from AND d.doc_date <= $to
                {PurWhere("d")}
                GROUP BY COALESCE(NULLIF(d.party_code, ''), s.code, ''),
                         COALESCE(NULLIF(s.name_en, ''), s.name_ar, '')
            ) agg
            ORDER BY Total DESC;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesByItemAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => PurchasesByItemAsync(from, to, null, ct);

    /// <summary>Net posted purchases by item: quantity (returns
    /// subtract), base subtotal/tax/total, the weighted average base
    /// unit price actually paid, how many suppliers supplied it and
    /// the last purchase date in the period.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesByItemAsync(
        DateTime from, DateTime to, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT COALESCE(NULLIF(l.item_code, ''), '') AS ItemCode,
                   COALESCE(MAX(NULLIF(m.name, '')), MAX(l.description), '') AS ItemName,
                   COALESCE(MAX(l.unit), '') AS Unit,
                   COUNT(DISTINCT CASE WHEN d.doc_kind = 'PRT' THEN NULL ELSE d.doc_id END) AS DocCount,
                   COUNT(DISTINCT COALESCE(NULLIF(d.party_code, ''), s.code, '')) AS SupplierCount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.qty ELSE l.qty END), 0) AS Qty,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                * {PurRate("d")}), 0) AS Subtotal,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_tax ELSE l.line_tax END
                                * {PurRate("d")}), 0) AS Tax,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_total ELSE l.line_total END
                                * {PurRate("d")}), 0) AS Total,
                   CASE WHEN COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.qty ELSE l.qty END), 0) = 0 THEN 0
                        ELSE COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                          * {PurRate("d")}), 0) * 1.0
                             / SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.qty ELSE l.qty END) END AS AvgPrice,
                   MAX(CASE WHEN d.doc_kind = 'PRT' THEN NULL ELSE d.doc_date END) AS LastDate
            FROM purchase_document_lines l
            INNER JOIN purchase_documents d ON d.doc_id = l.doc_id
            {PurCompanyJoin("d")}
            {PurSupplierJoin("d")}
            LEFT JOIN items m
              ON m.company_id = $company AND m.item_id = l.item_id
            WHERE CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('PUR', 'PRT') AND d.doc_date >= $from AND d.doc_date <= $to
            {PurWhere("d")} {PurLineWhere("l", "m")}
            GROUP BY COALESCE(NULLIF(l.item_code, ''), '')
            ORDER BY Total DESC;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesByPeriodAsync(
        DateTime from, DateTime to, string granularity, CancellationToken ct)
        => PurchasesByPeriodAsync(from, to, granularity, null, ct);

    /// <summary>Net purchases per day/month/year from posted documents:
    /// invoices (PUR) minus returns (PRT), so the period total
    /// reconciles with the by-supplier and by-warehouse reports.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesByPeriodAsync(
        DateTime from, DateTime to, string granularity, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var len = granularity switch { "Day" => 10, "Year" => 4, _ => 7 };
        var sql = $"""
            SELECT substr(CAST(d.doc_date AS TEXT), 1, {len}) AS Period,
                   SUM(CASE WHEN d.doc_kind = 'PRT' THEN 0 ELSE 1 END) AS DocCount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN 0 ELSE d.grand_total END
                                * {PurRate("d")}), 0) AS Invoiced,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN d.grand_total ELSE 0 END
                                * {PurRate("d")}), 0) AS Returns,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -d.grand_total ELSE d.grand_total END
                                * {PurRate("d")}), 0) AS Net
            FROM purchase_documents d
            {PurCompanyJoin("d")}
            {PurSupplierJoin("d")}
            WHERE CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('PUR', 'PRT') AND d.doc_date >= $from AND d.doc_date <= $to
            {PurWhere("d")}
            GROUP BY substr(CAST(d.doc_date AS TEXT), 1, {len})
            ORDER BY Period;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesByWarehouseAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => PurchasesByWarehouseAsync(from, to, null, ct);

    /// <summary>Net posted purchases grouped by receiving warehouse.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesByWarehouseAsync(
        DateTime from, DateTime to, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT COALESCE(CAST(w.warehouse_code AS TEXT), '') AS WarehouseCode,
                   COALESCE(NULLIF(d.warehouse_name, ''), NULLIF(w.warehouse_name_en, ''), w.warehouse_name_ar, '') AS WarehouseName,
                   SUM(CASE WHEN d.doc_kind = 'PRT' THEN 0 ELSE 1 END) AS DocCount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -d.subtotal ELSE d.subtotal END
                                * {PurRate("d")}), 0) AS Subtotal,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -d.tax_amount ELSE d.tax_amount END
                                * {PurRate("d")}), 0) AS Tax,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -d.grand_total ELSE d.grand_total END
                                * {PurRate("d")}), 0) AS Total
            FROM purchase_documents d
            {PurCompanyJoin("d")}
            {PurSupplierJoin("d")}
            LEFT JOIN warehouses w ON w.company_id = $company AND w.warehouse_id = d.warehouse_id
            WHERE CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('PUR', 'PRT') AND d.doc_date >= $from AND d.doc_date <= $to
            {PurWhere("d")}
            GROUP BY COALESCE(CAST(w.warehouse_code AS TEXT), ''),
                     COALESCE(NULLIF(d.warehouse_name, ''), NULLIF(w.warehouse_name_en, ''), w.warehouse_name_ar, '')
            ORDER BY Total DESC;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesByGroupAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => PurchasesByGroupAsync(from, to, null, ct);

    /// <summary>Net posted purchases grouped by items group
    /// (items.group_code): returns subtract, amounts are
    /// base-currency; lines whose item carries no group (or no
    /// item) fall in the empty-code bucket, never dropped.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasesByGroupAsync(
        DateTime from, DateTime to, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT agg.GroupCode AS GroupCode,
                   COALESCE((SELECT COALESCE(NULLIF(g.group_name_en, ''), g.group_name)
                             FROM item_groups g
                             WHERE g.company_id = $company AND g.kind = 'itemsGroup' AND g.group_code = agg.GroupCode
                             ORDER BY g.group_id LIMIT 1), '') AS GroupName,
                   agg.DocCount AS DocCount,
                   agg.Qty AS Qty,
                   agg.Subtotal AS Subtotal,
                   agg.Tax AS Tax,
                   agg.Total AS Total
            FROM (
                SELECT COALESCE(NULLIF(m.group_code, ''), '') AS GroupCode,
                       COUNT(DISTINCT CASE WHEN d.doc_kind = 'PRT' THEN NULL ELSE d.doc_id END) AS DocCount,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.qty ELSE l.qty END), 0) AS Qty,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                    * {PurRate("d")}), 0) AS Subtotal,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_tax ELSE l.line_tax END
                                    * {PurRate("d")}), 0) AS Tax,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_total ELSE l.line_total END
                                    * {PurRate("d")}), 0) AS Total
                FROM purchase_document_lines l
                INNER JOIN purchase_documents d ON d.doc_id = l.doc_id
                {PurCompanyJoin("d")}
                {PurSupplierJoin("d")}
                LEFT JOIN items m
                  ON m.company_id = $company AND m.item_id = l.item_id
                WHERE CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('PUR', 'PRT') AND d.doc_date >= $from AND d.doc_date <= $to
                {PurWhere("d")} {PurLineWhere("l", "m")}
                GROUP BY COALESCE(NULLIF(m.group_code, ''), '')
            ) agg
            ORDER BY Total DESC;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchaseReturnsAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => PurchaseReturnsAsync(from, to, null, ct);

    /// <summary>Posted purchase returns (PRT) with the original invoice
    /// they reverse. Amounts are document-currency, like the sales
    /// returns list; the Currency column rides along.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchaseReturnsAsync(
        DateTime from, DateTime to, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT d.doc_date AS DocDate,
                   d.doc_no AS DocNo,
                   COALESCE(NULLIF(d.party_code, ''), s.code, '') AS PartyCode,
                   COALESCE(NULLIF(s.name_en, ''), s.name_ar, d.party_name, '') AS PartyName,
                   COALESCE(d.original_doc_no, '') AS OriginalDocNo,
                   COALESCE(d.subtotal, 0) AS Subtotal,
                   COALESCE(d.tax_amount, 0) AS Tax,
                   COALESCE(d.grand_total, 0) AS Total,
                   COALESCE(NULLIF(d.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company)) AS Currency
            FROM purchase_documents d
            {PurCompanyJoin("d")}
            {PurSupplierJoin("d")}
            WHERE CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind = 'PRT' AND d.doc_date >= $from AND d.doc_date <= $to
            {PurWhere("d")}
            ORDER BY d.doc_date DESC, d.doc_no DESC;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByItemAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesByItemAsync(from, to, null, ct);

    /// <summary>Net posted sales by item (P1 sales gap — the
    /// catalog had by-customer/warehouse/group/period but not the
    /// item view): quantity (returns subtract), base
    /// subtotal/tax/total, weighted average base unit price, customer
    /// count and last sale date. Reconciles with the other sales
    /// aggregates on the same base basis.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesByItemAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT COALESCE(NULLIF(l.item_code, ''), '') AS ItemCode,
                   COALESCE(MAX(NULLIF(m.name, '')), MAX(l.description), '') AS ItemName,
                   COALESCE(MAX(l.unit), '') AS Unit,
                   COUNT(DISTINCT CASE WHEN d.doc_kind = 'SRT' THEN NULL ELSE d.doc_id END) AS DocCount,
                   COUNT(DISTINCT COALESCE(d.party_code, '')) AS CustomerCount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty ELSE l.qty END), 0) AS Qty,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                * {SalRate("d")}), 0) AS Subtotal,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_tax ELSE l.line_tax END
                                * {SalRate("d")}), 0) AS Tax,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_total ELSE l.line_total END
                                * {SalRate("d")}), 0) AS Total,
                   CASE WHEN COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty ELSE l.qty END), 0) = 0 THEN 0
                        ELSE COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                          * {SalRate("d")}), 0) * 1.0
                             / SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty ELSE l.qty END) END AS AvgPrice,
                   MAX(CASE WHEN d.doc_kind = 'SRT' THEN NULL ELSE d.doc_date END) AS LastDate
            FROM sales_document_lines l
            INNER JOIN sales_documents d ON d.doc_id = l.doc_id
            LEFT JOIN items m
              ON m.company_id = $company AND m.item_id = l.item_id
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS', 'SRT') AND d.doc_date >= $from AND d.doc_date <= $to
            {SalWhere("d")} {SalLineWhere("l", "m")}
            GROUP BY COALESCE(NULLIF(l.item_code, ''), '')
            ORDER BY Total DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    /// <summary>Serial-number movement trace: every allocation of a
    /// serial to a stock movement (Al-Ameen serial reports group;
    /// serials and allocations existed, no report read them).</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SerialMovesAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        var sql = $"""
            SELECT sm.movement_date AS MoveDate,
                   s.serial_no AS SerialNo,
                   COALESCE(m.code, CAST(s.item_id AS TEXT)) AS ItemCode,
                   COALESCE(m.name, '') AS ItemName,
                   sm.movement_type AS MoveType,
                   COALESCE(sm.document_no, '') AS DocNo,
                   COALESCE(CAST(w.warehouse_code AS TEXT), CAST(sm.warehouse_id AS TEXT), '') AS Warehouse,
                   COALESCE(s.status, '') AS Status,
                   COALESCE(a.qty, 0) AS Qty
            FROM stock_movement_allocations a
            INNER JOIN stock_serials s ON s.serial_id = a.serial_id
            INNER JOIN item_stock_movements sm ON sm.stock_movement_id = a.stock_movement_id
            LEFT JOIN items m ON m.company_id = s.company_id AND m.item_id = s.item_id
            LEFT JOIN warehouses w ON w.company_id = sm.company_id AND w.warehouse_id = sm.warehouse_id
            WHERE s.company_id = $company AND CAST(s.is_deleted AS TEXT) IN ('0', 'false')
              AND {StockedOnly()} AND {ItemNotDeleted()}
              AND CAST(sm.is_deleted AS TEXT) IN ('0', 'false')
              AND sm.movement_date >= $from AND sm.movement_date < $toEx
            ORDER BY sm.movement_date DESC, s.serial_no;
            """;
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$from", DateStart(from)), ("$toEx", DateEndExclusive(to)));
    }

    /// <summary>Customers created in the period (Al-Ameen new-customers report).</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> NewCustomersAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT p.code AS PartyCode,
                   COALESCE(NULLIF(p.name_en, ''), p.name_ar, '') AS PartyName,
                   substr(CAST(p.created_at AS TEXT), 1, 10) AS CreatedDate,
                   COALESCE(p.created_by, '') AS CreatedBy
            FROM parties p
            WHERE p.company_id = $company AND p.kind = 'C' AND CAST(p.is_deleted AS TEXT) IN ('0', 'false')
              AND substr(CAST(p.created_at AS TEXT), 1, 10) >= $from
              AND substr(CAST(p.created_at AS TEXT), 1, 10) <= $to
            ORDER BY p.created_at DESC;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    // ---------------- Sales reps ----------------

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesRepMovementAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesRepMovementAsync(from, to, null, ct);

    /// <summary>Net posted sales by representative (spec:
    /// representatives): SAL/POS minus SRT, base currency, so the
    /// total reconciles with the period net. The pre-catalog version
    /// summed every document kind gross at face value (orders and
    /// delivery notes double-counted the same sale).</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesRepMovementAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT COALESCE(NULLIF(d.sales_rep_name, ''), '-') AS Rep,
                   SUM(CASE WHEN d.doc_kind = 'SRT' THEN 0 ELSE 1 END) AS DocCount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.subtotal ELSE d.subtotal END
                                * {SalRate("d")}), 0) AS Subtotal,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.discount_amount ELSE d.discount_amount END
                                * {SalRate("d")}), 0) AS Discount,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.tax_amount ELSE d.tax_amount END
                                * {SalRate("d")}), 0) AS Tax,
                   COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -d.grand_total ELSE d.grand_total END
                                * {SalRate("d")}), 0) AS Total
            FROM sales_documents d
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
              AND d.doc_kind IN ('SAL', 'POS', 'SRT')
              AND d.doc_date >= $from AND d.doc_date <= $to
            {SalWhere("d")}
            GROUP BY COALESCE(NULLIF(d.sales_rep_name, ''), '-')
            ORDER BY Total DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesRepCollectionsAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesRepCollectionsAsync(from, to, null, ct);

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesRepCollectionsAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        // party_ledger carries no rep column; collections per rep are the
        // payment_allocations (025) settled against that rep's invoices.
        DocSchema.Ensure();
        var sql = $"""
            SELECT COALESCE(NULLIF(d.sales_rep_name, ''), '-') AS Rep,
                   COUNT(*) AS AllocationCount,
                   COUNT(DISTINCT d.party_code) AS CustomerCount,
                   COUNT(DISTINCT pa.doc_id) AS DocCount,
                   COALESCE(SUM(pa.amount), 0) AS Collected,
                   COALESCE(AVG(pa.amount), 0) AS AvgAmount,
                   MAX(pa.allocated_at) AS LastDate
            FROM payment_allocations pa
            INNER JOIN sales_documents d ON d.doc_id = pa.doc_id AND EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code))
            WHERE pa.company_id = $company AND pa.doc_table = 'SALES'
              AND pa.allocated_at >= $from AND pa.allocated_at <= $to
            {SalWhere("d")}
            GROUP BY COALESCE(NULLIF(d.sales_rep_name, ''), '-')
            ORDER BY Collected DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt, ("$company", Company),
            ("$from", FmtDate(from)), ("$to", FmtDate(to) + " 23:59:59")));
    }

    // ---------------- Manufacturing (migration 034, parallel chunk) ----------------

    // Live orders only: a Draft has posted nothing (its total_cost /
    // line amounts are still editable estimates), a Cancelled order's
    // postings were reversed, and a deleted order is gone -- pooling
    // them into cost/variance reports invented variance that never
    // hit the GL. Live = every status that has actually run:
    // Confirmed / InProcess / Completed / Closed (staged workflow)
    // and Posted (legacy one-step).
    private const string MfgLiveOrder =
        "o.status IN ('Confirmed', 'InProcess', 'Completed', 'Closed', 'Posted') " +
        "AND CAST(o.is_deleted AS TEXT) IN ('0', 'false')";

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> MfgOrderCostsAsync(
        CancellationToken ct)
    {
        var sql = $"""
            SELECT o.doc_no AS DocNo,
                   o.doc_date AS DocDate,
                   o.item_code AS ItemCode,
                   COALESCE(o.qty, 0) AS Qty,
                   COALESCE(o.unit_cost, 0) AS UnitCost,
                   COALESCE(o.standard_unit_cost, 0) AS StandardUnitCost,
                   COALESCE(o.total_cost, 0) AS TotalCost,
                   COALESCE(o.qty, 0) * COALESCE(o.standard_unit_cost, 0) AS StandardTotal,
                   COALESCE(o.total_cost, 0) - COALESCE(o.qty, 0) * COALESCE(o.standard_unit_cost, 0) AS Variance,
                   COALESCE(o.status, '') AS Status
            FROM mfg_orders o
            WHERE o.company_id = $company AND {MfgLiveOrder}
            ORDER BY o.doc_date DESC, o.doc_no DESC;
            """;
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> MfgVarianceAsync(
        string mode, CancellationToken ct)
    {
        // Step 11 (sweep MFG-1 / MFG-4): re-sourced to the REAL migration
        // 034 schema. mfg_orders is keyed by `id` (there is no order_id
        // column) and mfg_order_lines carries NO company_id — company
        // scoping flows through the parent order. The pre-Step-11 SQL
        // joined o.order_id = l.order_id AND o.company_id = l.company_id
        // and filtered l.company_id, so every variance mode crashed on
        // open ("no such column").
        //
        // Mode semantics, against the kinds the domain actually allows
        // (MfgLineKinds: RAW and COST only — the old filters hunted
        // OVERHEAD/LABOR/FINISHED line kinds that can never exist):
        //   Total    — every order line (RAW + COST).
        //   Raw      — RAW lines only (items consumed).
        //   Overhead — COST lines only (the additional-cost lines; the
        //              order's lump overhead_amount is a header figure
        //              with no standard, so it has no line variance).
        //   Finished — header-level per order: actual total_cost vs
        //              qty × standard_unit_cost (the MfgCosts figure),
        //              because finished goods are not order lines.
        // Variance = actual amount − qty × standard unit cost throughout.
        if (string.Equals(mode, "Finished", StringComparison.Ordinal))
        {
            var finishedSql = $"""
                SELECT o.doc_no AS DocNo,
                       o.item_code AS ItemCode,
                       'FINISHED' AS LineKind,
                       COALESCE(o.qty, 0) AS Qty,
                       COALESCE(o.total_cost, 0) AS Amount,
                       COALESCE(o.qty, 0) * COALESCE(o.standard_unit_cost, 0) AS StandardAmount,
                       COALESCE(o.total_cost, 0) - COALESCE(o.qty, 0) * COALESCE(o.standard_unit_cost, 0) AS Variance
                FROM mfg_orders o
                WHERE o.company_id = $company AND {MfgLiveOrder}
                ORDER BY o.doc_no;
                """;
            return await QueryAsync(finishedSql, ct, ("$company", Company));
        }

        var kindFilter = mode switch
        {
            "Raw" => "AND l.line_kind = 'RAW'",
            "Overhead" => "AND l.line_kind = 'COST'",
            _ => ""
        };
        var sql = $"""
            SELECT o.doc_no AS DocNo,
                   l.item_code AS ItemCode,
                   l.line_kind AS LineKind,
                   COALESCE(SUM(l.qty), 0) AS Qty,
                   COALESCE(SUM(l.amount), 0) AS Amount,
                   COALESCE(SUM(l.qty * l.standard_unit_cost), 0) AS StandardAmount,
                   COALESCE(SUM(l.amount - l.qty * l.standard_unit_cost), 0) AS Variance
            FROM mfg_order_lines l
            INNER JOIN mfg_orders o ON o.id = l.order_id
            WHERE o.company_id = $company AND {MfgLiveOrder} {kindFilter}
            GROUP BY o.doc_no, l.item_code, l.line_kind
            ORDER BY o.doc_no, l.line_kind, l.item_code;
            """;
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    /// <summary>Manufacturing operations report (migration 147): one
    /// row per live job card with planned vs actual minutes and the
    /// operation cost accumulated into WIP, company-scoped through
    /// the card's company.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> MfgOperationsAsync(
        CancellationToken ct)
    {
        var sql = $"""
            SELECT o.doc_no AS DocNo,
                   o.item_code AS ItemCode,
                   c.step_no AS Step,
                   w.code AS WorkCenter,
                   c.operation_name AS Operation,
                   COALESCE(c.planned_qty, 0) AS PlannedQty,
                   COALESCE(c.completed_qty, 0) AS CompletedQty,
                   COALESCE(c.scrap_qty, 0) AS ScrapQty,
                   COALESCE(c.planned_minutes, 0) AS PlannedMinutes,
                   COALESCE(c.actual_minutes, 0) AS ActualMinutes,
                   COALESCE(c.actual_minutes, 0) - COALESCE(c.planned_minutes, 0) AS MinutesVariance,
                   COALESCE(c.operation_cost, 0) AS OperationCost,
                   c.status AS Status
            FROM mfg_job_cards c
            INNER JOIN mfg_orders o ON o.id = c.order_id
            INNER JOIN mfg_work_centers w ON w.id = c.work_center_id
            WHERE c.company_id = $company AND c.is_deleted = $notDeleted AND {MfgLiveOrder}
            ORDER BY o.doc_no, c.step_no;
            """;
        return await QueryAsync(sql, ct, ("$company", Company),
            ("$notDeleted", DatabaseRuntime.IsPostgreSql() ? false : 0));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> MfgFeasibilityAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure(); MatRepo.EnsureSchema();
        // Step 11 (sweep MFG-1): same 034 re-sourcing as MfgVarianceAsync
        // (join on o.id, company through the order, RAW lines only — the
        // only lines that consume stock). Required is restated in BASE
        // units below (line qty × unit equivalent, the StkPost rule),
        // because OnHand (item_stock_balances) is a base-unit figure;
        // comparing a display-unit requirement against it understated or
        // overstated shortages for every non-base-unit line.
        //
        // Feasibility is about orders that will actually run: Confirmed
        // and InProcess only (a Draft may never be confirmed; Completed /
        // Closed / Posted / Cancelled need nothing more), not deleted,
        // and Required is the REMAINING quantity to issue
        // (qty - consumed_qty, the domain's RemainingToIssue), not the
        // full line qty -- item already issued is no longer a
        // shortage. Service / non-stock items never consume stock
        // (the service-item rule), so their lines are excluded
        // instead of reporting a permanent false shortage.
        var sql = PgBoolFix("""
            SELECT o.doc_no AS DocNo,
                   o.item_code AS ItemCode,
                   l.item_code AS LineItemCode,
                   COALESCE(l.qty, 0) - COALESCE(l.consumed_qty, 0) AS RequiredQty,
                   COALESCE(l.unit_code, '') AS Unit,
                   m2.item_id AS LineItemId,
                   COALESCE((SELECT SUM(b.available_qty) FROM item_stock_balances b
                     INNER JOIN items m ON m.company_id = b.company_id AND m.item_id = b.item_id
                     WHERE b.company_id = o.company_id AND m.code = l.item_code AND CAST(b.is_deleted AS TEXT) IN ('0', 'false')), 0) AS OnHand
            FROM mfg_orders o
            INNER JOIN mfg_order_lines l ON l.order_id = o.id
            LEFT JOIN items m2 ON m2.company_id = o.company_id AND m2.code = l.item_code AND CAST(m2.is_deleted AS TEXT) IN ('0', 'false')
            WHERE o.company_id = $company AND o.status IN ('Confirmed', 'InProcess')
              AND CAST(o.is_deleted AS TEXT) IN ('0', 'false')
              AND l.line_kind = 'RAW'
              AND COALESCE(l.qty, 0) - COALESCE(l.consumed_qty, 0) > 0
              AND (m2.item_id IS NULL
                   OR ((m2.is_service IS NULL OR CAST(m2.is_service AS TEXT) IN ('0', 'false'))
                       AND (m2.is_stocked IS NULL OR CAST(m2.is_stocked AS TEXT) IN ('1', 'true'))
                       AND LOWER(COALESCE(m2.item_type, '')) NOT IN ('service', 'nonstock', 'non-stock', 'non_stock')))
            ORDER BY o.doc_no, l.item_code;
            """);
        var raw = await QueryAsync(sql, ct, ("$company", Company));
        if (raw.Count == 0)
            return raw;

        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new AppError(ErrorCodes.DatabaseNotInitialized,
                "No database connection is configured for reports.");
        try
        {
            await using var connection = Open(cs);
            await connection.OpenAsync(ct);
            await using var tx = await connection.BeginTransactionAsync(ct);
            var rows = new List<IReadOnlyDictionary<string, object?>>(raw.Count);
            foreach (var r in raw)
            {
                var requiredQty = RptWinUtil.Dec(r.GetValueOrDefault("RequiredQty"));
                var unit = Convert.ToString(r.GetValueOrDefault("Unit"), CultureInfo.InvariantCulture);
                var itemIdValue = r.GetValueOrDefault("LineItemId");
                var required = requiredQty;
                if (itemIdValue is not null && !string.IsNullOrWhiteSpace(unit))
                {
                    var itemId = Convert.ToInt64(itemIdValue, CultureInfo.InvariantCulture);
                    required = StkPost.ToBaseUnits(connection, tx, itemId, unit, requiredQty, 0m).BaseQty;
                }
                rows.Add(new Dictionary<string, object?>
                {
                    ["DocNo"] = r.GetValueOrDefault("DocNo"),
                    ["ItemCode"] = r.GetValueOrDefault("ItemCode"),
                    ["LineItemCode"] = r.GetValueOrDefault("LineItemCode"),
                    ["Required"] = required,
                    ["OnHand"] = r.GetValueOrDefault("OnHand")
                });
            }
            await tx.RollbackAsync(CancellationToken.None);
            return rows;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (AppError)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "RptQuery.MfgFeasibilityAsync");
            throw new AppError(ErrorCodes.DatabaseQueryFailed,
                "A database operation failed.", ex);
        }
    }

    // ---------------- Banks ----------------

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> BankBalancesFromBanksAsync(
        CancellationToken ct)
    {
        // banks (migration 031, parallel chunk) carries gl_account_code; the
        // balance is the posted GL balance of that account.
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT a.account_code AS AccountCode,
                   a.name_ar AS AccountName,
                   COALESCE(SUM(l.debit), 0) AS Debit,
                   COALESCE(SUM(l.credit), 0) AS Credit,
                   COALESCE(SUM(l.debit - l.credit), 0) AS Balance
            FROM (SELECT DISTINCT company_id, gl_account_code FROM banks) b
            INNER JOIN companies co ON co.company_code = b.company_id
            INNER JOIN chart_of_accounts a ON a.company_id = co.company_id AND a.account_code = b.gl_account_code
            LEFT JOIN (
                SELECT l.account_id AS aid, COALESCE(l.base_debit, l.debit) AS debit, COALESCE(l.base_credit, l.credit) AS credit
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                WHERE j.status IN (1, 2)
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
            ) l ON l.aid = a.account_id
            WHERE co.company_code = $company AND CAST(a.is_deleted AS TEXT) IN ('0', 'false')
            GROUP BY a.account_code, a.name_ar
            ORDER BY a.account_code;
            """);
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> BankAccountsGlAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix($"""
            SELECT a.account_code AS AccountCode,
                   a.name_ar AS AccountName,
                   COALESCE(SUM(l.debit), 0) AS Debit,
                   COALESCE(SUM(l.credit), 0) AS Credit,
                   COALESCE(SUM(l.debit - l.credit), 0) AS Balance
            FROM chart_of_accounts a
            INNER JOIN companies co ON co.company_id = a.company_id
            LEFT JOIN chart_of_accounts pa ON pa.account_id = a.parent_account_id
            LEFT JOIN (
                SELECT l.account_id AS aid, COALESCE(l.base_debit, l.debit) AS debit, COALESCE(l.base_credit, l.credit) AS credit
                FROM journal_entry_lines l
                INNER JOIN journal_entries j ON j.journal_entry_id = l.journal_entry_id
                WHERE j.status IN (1, 2)
                  AND CAST(COALESCE(j.is_deleted, FALSE) AS TEXT) IN ('0', 'false')
            ) l ON l.aid = a.account_id
            WHERE co.company_code = $company AND CAST(a.is_deleted AS TEXT) IN ('0', 'false') AND {BankAccountSql}
            GROUP BY a.account_code, a.name_ar
            ORDER BY a.account_code;
            """);
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> ChequesDueSummaryAsync(
        int days, CancellationToken ct)
    {
        // cheques (migration 033, parallel chunk): direction IN/OUT, amount,
        // due_date, status. Cancelled/void cheques are excluded.
        var from = FmtDate(AppClock.Today);
        var to = FmtDate(AppClock.Today.AddDays(Math.Max(0, days)));
        const string sql = """
            SELECT c.direction AS Direction,
                   COUNT(*) AS ChequeCount,
                   COALESCE(SUM(c.amount), 0) AS Amount
            FROM cheques c
            WHERE c.company_id = $company
              AND c.due_date >= $from AND c.due_date <= $to
              AND COALESCE(c.status, '') NOT IN ('Cancelled', 'Void', 'CANCELLED', 'VOID')
            GROUP BY c.direction
            ORDER BY c.direction;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", from), ("$to", to));
    }

    // ---------------- Orders ----------------

    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> OrderPaymentsAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        // Paid per order = payment_allocations settled against the order when
        // allocations exist, otherwise the document's own paid_amount.
        DocSchema.Ensure();
        const string sql = """
            SELECT d.doc_date AS DocDate, d.doc_no AS DocNo, d.doc_kind AS Kind,
                   COALESCE(d.party_name, '') AS PartyName,
                   COALESCE(d.grand_total, 0) AS Total,
                   COALESCE(NULLIF(alloc.Paid, 0), d.paid_amount, 0) AS Paid,
                   COALESCE(d.grand_total, 0) - COALESCE(NULLIF(alloc.Paid, 0), d.paid_amount, 0) AS Remaining,
                   COALESCE(d.status, '') AS Status
            FROM sales_documents d
            LEFT JOIN (
                SELECT doc_id, SUM(amount) AS Paid FROM payment_allocations
                WHERE company_id = $company AND doc_table = 'SALES' GROUP BY doc_id
            ) alloc ON alloc.doc_id = d.doc_id
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND d.doc_kind IN ('SO', 'QUO') AND d.doc_date >= $from AND d.doc_date <= $to
            UNION ALL
            SELECT d.doc_date, d.doc_no, d.doc_kind,
                   COALESCE(d.party_name, ''),
                   COALESCE(d.grand_total, 0),
                   COALESCE(NULLIF(alloc.Paid, 0), d.paid_amount, 0),
                   COALESCE(d.grand_total, 0) - COALESCE(NULLIF(alloc.Paid, 0), d.paid_amount, 0),
                   COALESCE(d.status, '')
            FROM purchase_documents d
            LEFT JOIN (
                SELECT doc_id, SUM(amount) AS Paid FROM payment_allocations
                WHERE company_id = $company AND doc_table = 'PURCHASE' GROUP BY doc_id
            ) alloc ON alloc.doc_id = d.doc_id
            WHERE EXISTS (SELECT 1 FROM companies co WHERE co.company_code = $company AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT) OR d.company_id = co.company_code)) AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND d.doc_kind IN ('PO', 'RFQ') AND d.doc_date >= $from AND d.doc_date <= $to
            ORDER BY DocDate DESC, DocNo DESC;
            """;
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }


    // ==================================================================
    // Sales cycle upgrade B5 (G22): CRM funnel + sales-chain exception
    // reports. All read-only, company-scoped and parameterized.
    // CRM tables key company_id by company CODE (migration 057 note);
    // sales_documents rows may carry EITHER the code or the company Guid
    // (the chain repositories require the Guid key — Fix Phase Step 9),
    // so document queries resolve the company through the companies
    // registry accepting both keys, exactly like PurchaseInvoiceList.
    // ==================================================================

    /// <summary>Open pipeline per stage: opportunity count, raw expected
    /// total and probability-weighted total (expected_amount x the
    /// opportunity's own probability %, the CrmOpportunity.WeightedValue
    /// rule). Only Open stages: Won/Lost stages are outcomes, not
    /// pipeline. Stages with no opportunities still appear (LEFT JOIN).</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CrmPipelineByStageAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT COALESCE(NULLIF(s.name_en, ''), s.name_ar, '') AS Stage,
                   COALESCE(s.name_ar, '') AS StageAr,
                   COUNT(o.opp_id) AS OppCount,
                   COALESCE(SUM(COALESCE(o.expected_amount, 0)), 0) AS RawTotal,
                   COALESCE(SUM(COALESCE(o.expected_amount, 0) * COALESCE(o.probability, 0) / 100.0), 0) AS WeightedTotal
            FROM crm_stages s
            LEFT JOIN crm_opportunities o
              ON o.company_id = s.company_id AND o.stage_id = s.stage_id AND CAST(o.is_deleted AS TEXT) IN ('0', 'false')
             AND CAST(o.expected_close_date AS TEXT) >= $from AND CAST(o.expected_close_date AS TEXT) <= $to
            WHERE s.company_id = $company AND CAST(s.is_deleted AS TEXT) IN ('0', 'false') AND CAST(s.is_active AS TEXT) IN ('1', 'true') AND s.stage_type = 'Open'
            GROUP BY s.stage_id, s.name_en, s.name_ar, s.sequence
            ORDER BY s.sequence;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    /// <summary>Pipeline forecast (W10, sales Level 3): OPEN
    /// opportunities grouped by expected close month and owner rep,
    /// weighted by the STAGE probability (crm_stages.probability,
    /// migration 057 — the stage's own forecast weight, distinct from
    /// the per-opportunity override the funnel's Pipeline section
    /// uses). Opportunities without an expected close date cannot be
    /// placed in a month and are excluded rather than guessed.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CrmForecastByMonthAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT substr(CAST(o.expected_close_date AS TEXT), 1, 7) AS CloseMonth,
                   COALESCE(NULLIF(o.assigned_rep_code, ''), '') AS Rep,
                   COUNT(o.opp_id) AS OppCount,
                   COALESCE(SUM(COALESCE(o.expected_amount, 0)), 0) AS RawTotal,
                   COALESCE(SUM(COALESCE(o.expected_amount, 0) * COALESCE(s.probability, 0) / 100.0), 0) AS WeightedTotal
            FROM crm_opportunities o
            INNER JOIN crm_stages s
              ON s.company_id = o.company_id AND s.stage_id = o.stage_id AND CAST(s.is_deleted AS TEXT) IN ('0', 'false') AND s.stage_type = 'Open'
            WHERE o.company_id = $company AND CAST(o.is_deleted AS TEXT) IN ('0', 'false')
              AND COALESCE(o.expected_close_date, '') <> ''
              AND CAST(o.expected_close_date AS TEXT) >= $from AND CAST(o.expected_close_date AS TEXT) <= $to
            GROUP BY substr(CAST(o.expected_close_date AS TEXT), 1, 7), o.assigned_rep_code
            ORDER BY CloseMonth, Rep;
            """);
        return await QueryAsync(sql, ct, ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    /// <summary>Closed outcomes per sales rep over [from, to]: opportunities
    /// whose CURRENT stage is Won/Lost, dated by the stage-history entry
    /// that closed them (crm_opportunity_stage_history.changed_at of the
    /// latest move into a Won/Lost stage), falling back to updated_at
    /// only for rows closed before history existed. The window derives
    /// the win rate won / (won + lost).</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CrmWinRateByRepAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT COALESCE(NULLIF(o.assigned_rep_code, ''), '') AS Rep,
                   SUM(CASE WHEN s.stage_type = 'Won' THEN 1 ELSE 0 END) AS Won,
                   SUM(CASE WHEN s.stage_type = 'Lost' THEN 1 ELSE 0 END) AS Lost,
                   COALESCE(SUM(COALESCE(o.expected_amount, 0)), 0) AS ClosedAmount
            FROM crm_opportunities o
            INNER JOIN crm_stages s
              ON s.company_id = o.company_id AND s.stage_id = o.stage_id AND CAST(s.is_deleted AS TEXT) IN ('0', 'false')
            LEFT JOIN (
                SELECT h.opp_id, MAX(h.changed_at) AS ClosedAt
                FROM crm_opportunity_stage_history h
                INNER JOIN crm_stages hs
                  ON hs.company_id = h.company_id AND hs.stage_id = h.to_stage_id AND hs.stage_type IN ('Won', 'Lost')
                WHERE h.company_id = $company
                GROUP BY h.opp_id
            ) hc ON hc.opp_id = o.opp_id
            WHERE o.company_id = $company AND CAST(o.is_deleted AS TEXT) IN ('0', 'false')
              AND s.stage_type IN ('Won', 'Lost')
              AND COALESCE(hc.ClosedAt, o.updated_at, o.created_at) >= $from
              AND COALESCE(hc.ClosedAt, o.updated_at, o.created_at) < $toEx
            GROUP BY o.assigned_rep_code
            ORDER BY Rep;
            """);
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", DateStart(from)),
            ("$toEx", DateEndExclusive(to)));
    }

    /// <summary>Every OPEN opportunity with its last touch: the latest
    /// activity timestamp recorded against it (crm_activities, any
    /// status — a scheduled or completed follow-up both count as
    /// activity), falling back to the opportunity's own updated_at /
    /// created_at when it has no activities. The window applies the
    /// stale-days threshold so the day math stays provider-neutral.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CrmOpenOpportunitiesAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = PgBoolFix("""
            SELECT o.title AS Title,
                   COALESCE(NULLIF(p.name_en, ''), p.name_ar, '') AS PartyName,
                   COALESCE(p.name_ar, '') AS PartyNameAr,
                   COALESCE(o.expected_amount, 0) AS Amount,
                   o.expected_close_date AS ExpectedClose,
                   act.LastActivity AS LastActivity,
                   COALESCE(o.updated_at, o.created_at) AS UpdatedAt
            FROM crm_opportunities o
            INNER JOIN crm_stages s
              ON s.company_id = o.company_id AND s.stage_id = o.stage_id AND s.stage_type = 'Open'
            LEFT JOIN parties p
              ON p.id = o.party_id AND p.company_id = o.company_id AND CAST(p.is_deleted AS TEXT) IN ('0', 'false')
            LEFT JOIN (
                SELECT opp_id, MAX(COALESCE(completed_at, created_at)) AS LastActivity
                FROM crm_activities
                WHERE company_id = $company AND CAST(is_deleted AS TEXT) IN ('0', 'false') AND opp_id IS NOT NULL
                GROUP BY opp_id
            ) act ON act.opp_id = o.opp_id
            WHERE o.company_id = $company AND CAST(o.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY o.expected_close_date, o.title;
            """);
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    /// <summary>Lost and expired quotations in [from, to]: QUO documents
    /// marked Lost (DocSearchWin SetLost) or Expired, plus Posted
    /// quotations whose valid_till is already past (they read as expired
    /// even before any status sweep flips them).</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CrmLostExpiredQuotationsAsync(
        DateTime from, DateTime to, DateTime today, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT d.doc_no AS DocNo,
                   d.doc_date AS DocDate,
                   COALESCE(NULLIF(d.party_name, ''), '') AS PartyName,
                   COALESCE(d.grand_total, 0) AS Total,
                   COALESCE(d.status, '') AS Status,
                   d.valid_till AS ValidTill
            FROM sales_documents d
            INNER JOIN companies co
              ON co.company_code = $company
             AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                  OR d.company_id = co.company_code)
            WHERE d.doc_kind = 'QUO'
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
              AND d.doc_date >= $from AND d.doc_date <= $to
              AND (d.status IN ('Lost', 'Expired')
                   OR (d.status = 'Posted'
                       AND COALESCE(d.valid_till, '') <> ''
                       AND d.valid_till < $today))
            ORDER BY d.doc_date DESC, d.doc_no DESC;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", FmtDate(from)),
            ("$to", FmtDate(to)),
            ("$today", FmtDate(today)));
    }

    /// <summary>Service requests opened in [from, to] (stage 8,
    /// migration 153) with party, kind/priority/status, due and resolved
    /// dates and the derived overdue flag — the service report data.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CrmServiceRequestsAsync(
        DateTime from, DateTime to, DateTime today, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT r.request_no AS RequestNo,
                   COALESCE(NULLIF(p.name_en, ''), p.name_ar, '') AS PartyName,
                   r.subject AS Subject,
                   r.kind AS Kind,
                   r.priority AS Priority,
                   r.status AS Status,
                   COALESCE(r.assigned_to, '') AS AssignedTo,
                   r.opened_date AS OpenedDate,
                   r.due_date AS DueDate,
                   r.resolved_date AS ResolvedDate,
                   CASE WHEN r.status IN ('Open','InProgress','WaitingCustomer')
                         AND r.due_date < $today THEN 1 ELSE 0 END AS Overdue
            FROM crm_service_requests r
            LEFT JOIN parties p
              ON p.id = r.party_id AND p.company_id = r.company_id
             AND CAST(p.is_deleted AS TEXT) IN ('0', 'false')
            WHERE r.company_id = $company
              AND CAST(r.is_deleted AS TEXT) IN ('0', 'false')
              AND r.opened_date >= $from AND r.opened_date <= $to
            ORDER BY r.due_date, r.request_no;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", FmtDate(from)),
            ("$to", FmtDate(to)),
            ("$today", FmtDate(today)));
    }

    /// <summary>Lines of every Posted sales order of the current company.
    /// The exceptions window allocates the linked delivered quantities
    /// against these lines with the same item-key, line-order
    /// consumption OrderDocumentRepository.GetProgressAsync uses.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesOrderLinesAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT d.doc_id AS DocId,
                   d.doc_no AS DocNo,
                   d.doc_date AS DocDate,
                   COALESCE(NULLIF(d.party_name, ''), '') AS PartyName,
                   d.delivery_date AS DeliveryDate,
                   l.line_no AS LineNo,
                   l.item_id AS ItemId,
                   COALESCE(l.qty, 0) AS Qty
            FROM sales_documents d
            INNER JOIN companies co
              ON co.company_code = $company
             AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                  OR d.company_id = co.company_code)
            INNER JOIN sales_document_lines l ON l.doc_id = d.doc_id
            WHERE d.doc_kind = 'SO' AND d.status = 'Posted'
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY d.doc_date, d.doc_no, l.line_no;
            """;
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    /// <summary>Lines of every Posted delivery note of the current
    /// company, with line totals so the window can value the uninvoiced
    /// remainder at the delivery lines' own prices.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesDeliveryLinesAsync(
        CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT d.doc_id AS DocId,
                   d.doc_no AS DocNo,
                   d.doc_date AS DocDate,
                   COALESCE(NULLIF(d.party_name, ''), '') AS PartyName,
                   l.line_no AS LineNo,
                   l.item_id AS ItemId,
                   COALESCE(l.qty, 0) AS Qty,
                   COALESCE(l.line_total, 0) AS LineTotal,
                   COALESCE(d.delivery_cost, 0) AS DeliveryCost
            FROM sales_documents d
            INNER JOIN companies co
              ON co.company_code = $company
             AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                  OR d.company_id = co.company_code)
            INNER JOIN sales_document_lines l ON l.doc_id = d.doc_id
            WHERE d.doc_kind = 'DLV' AND d.status = 'Posted'
              AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
            ORDER BY d.doc_date, d.doc_no, l.line_no;
            """;
        return await QueryAsync(sql, ct, ("$company", Company));
    }

    /// <summary>Quantities carried from Posted chain documents into a
    /// target kind, aggregated per source document + target line
    /// (item_id, line_no) — the raw shape of
    /// OrderDocumentRepository.LinkedQuantitiesAsync, set-based over
    /// the whole company instead of per document. Used with
    /// (SO -&gt; DLV) for delivered quantities and (DLV -&gt; SAL) for
    /// invoiced quantities.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesLinkedQuantitiesAsync(
        string sourceKind, string targetKind, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT dl.source_doc_id AS SourceId,
                   l.item_id AS ItemId,
                   l.line_no AS LineNo,
                   COALESCE(SUM(l.qty), 0) AS Qty
            FROM document_links dl
            INNER JOIN companies co
              ON co.company_code = $company
             AND (CAST(co.company_id AS TEXT) = CAST(dl.company_id AS TEXT)
                  OR dl.company_id = co.company_code)
            INNER JOIN sales_documents td
              ON td.company_id = dl.company_id
             AND td.doc_id = dl.target_doc_id
             AND td.doc_kind = dl.target_doc_kind
             AND td.status = 'Posted'
             AND CAST(td.is_deleted AS TEXT) IN ('0', 'false')
            INNER JOIN sales_document_lines l ON l.doc_id = td.doc_id
            WHERE dl.source_doc_kind = $sk AND dl.target_doc_kind = $tk
            GROUP BY dl.source_doc_id, l.item_id, l.line_no;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$sk", sourceKind),
            ("$tk", targetKind));
    }

    /// <summary>Delivery-desk requests of the current company in the
    /// date range (sales cycle W4): one row per request with its driver,
    /// status, request date, proof-of-delivery timestamp, and the linked
    /// delivery note's recorded delivery cost. The exceptions window
    /// aggregates these per driver into the Delivery Performance
    /// section. delivery_requests.company_id carries the company CODE
    /// (the definitions family's convention).</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> DeliveryPerformanceAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(NULLIF(r.driver_code, ''), '') AS DriverCode,
                   COALESCE(r.status, '') AS Status,
                   r.request_date AS RequestDate,
                   r.delivered_at AS DeliveredAt,
                   COALESCE(d.delivery_cost, 0) AS DeliveryCost
            FROM delivery_requests r
            LEFT JOIN companies co
              ON co.company_code = $company
            LEFT JOIN sales_documents d
              ON d.doc_id = r.sales_doc_id
             AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                  OR d.company_id = co.company_code)
            WHERE r.company_id = $company
              AND CAST(r.is_deleted AS TEXT) IN ('0', 'false')
              AND r.request_date >= $from AND r.request_date <= $to
            ORDER BY r.driver_code, r.request_date;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company),
            ("$from", FmtDate(from)),
            ("$to", FmtDate(to)));
    }

    // ---------------- Catalog completion (17 sales classes +
    // purchase mirror): pricing/discount, open orders, open
    // deliveries, collections/payments. All posted-only (orders and
    // deliveries count when Posted; drafts/cancelled never enter),
    // company-scoped, base-currency, shared filter fragments. -------

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesPricingAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesPricingAsync(from, to, null, ct);

    /// <summary>Price and discount analysis by item (spec:
    /// pricing): gross at list line price (qty x unit_price), line
    /// discount actually given (gross minus line subtotal), net
    /// subtotal, discount %, weighted average and min/max unit price
    /// actually charged. Returns net against qty/gross/discount.
    /// Header discount_amount is not allocated to lines (no recorded
    /// allocation basis), so Discount is the line discount only.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesPricingAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT agg.ItemCode AS ItemCode,
                   agg.ItemName AS ItemName,
                   agg.Unit AS Unit,
                   agg.DocCount AS DocCount,
                   agg.Qty AS Qty,
                   agg.Gross AS Gross,
                   agg.Gross - agg.Subtotal AS Discount,
                   CASE WHEN agg.Gross = 0 THEN 0 ELSE (agg.Gross - agg.Subtotal) / agg.Gross END AS DiscountPct,
                   agg.Subtotal AS Subtotal,
                   CASE WHEN agg.Qty = 0 THEN 0 ELSE agg.Subtotal / agg.Qty END AS AvgPrice,
                   agg.MinPrice AS MinPrice,
                   agg.MaxPrice AS MaxPrice
            FROM (
                SELECT COALESCE(NULLIF(l.item_code, ''), '') AS ItemCode,
                       COALESCE(MAX(NULLIF(m.name, '')), MAX(l.description), '') AS ItemName,
                       COALESCE(MAX(l.unit), '') AS Unit,
                       COUNT(DISTINCT CASE WHEN d.doc_kind = 'SRT' THEN NULL ELSE d.doc_id END) AS DocCount,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty ELSE l.qty END), 0) AS Qty,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.qty * l.unit_price ELSE l.qty * l.unit_price END
                                    * {SalRate("d")}), 0) AS Gross,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'SRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                    * {SalRate("d")}), 0) AS Subtotal,
                       COALESCE(MIN(CASE WHEN d.doc_kind = 'SRT' THEN NULL ELSE l.unit_price * {SalRate("d")} END), 0) AS MinPrice,
                       COALESCE(MAX(CASE WHEN d.doc_kind = 'SRT' THEN NULL ELSE l.unit_price * {SalRate("d")} END), 0) AS MaxPrice
                FROM sales_document_lines l
                INNER JOIN sales_documents d ON d.doc_id = l.doc_id
                LEFT JOIN items m
                  ON m.company_id = d.company_id AND m.item_id = l.item_id
                WHERE d.company_id = $company AND CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('SAL', 'POS', 'SRT') AND d.doc_date >= $from AND d.doc_date <= $to
                {SalWhere("d")} {SalLineWhere("l", "m")}
                GROUP BY COALESCE(NULLIF(l.item_code, ''), '')
            ) agg
            ORDER BY agg.Subtotal DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasePricingAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => PurchasePricingAsync(from, to, null, ct);

    /// <summary>Purchase mirror of SalesPricingAsync: price/discount
    /// actually obtained from suppliers, by item.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchasePricingAsync(
        DateTime from, DateTime to, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT agg.ItemCode AS ItemCode,
                   agg.ItemName AS ItemName,
                   agg.Unit AS Unit,
                   agg.DocCount AS DocCount,
                   agg.Qty AS Qty,
                   agg.Gross AS Gross,
                   agg.Gross - agg.Subtotal AS Discount,
                   CASE WHEN agg.Gross = 0 THEN 0 ELSE (agg.Gross - agg.Subtotal) / agg.Gross END AS DiscountPct,
                   agg.Subtotal AS Subtotal,
                   CASE WHEN agg.Qty = 0 THEN 0 ELSE agg.Subtotal / agg.Qty END AS AvgPrice,
                   agg.MinPrice AS MinPrice,
                   agg.MaxPrice AS MaxPrice
            FROM (
                SELECT COALESCE(NULLIF(l.item_code, ''), '') AS ItemCode,
                       COALESCE(MAX(NULLIF(m.name, '')), MAX(l.description), '') AS ItemName,
                       COALESCE(MAX(l.unit), '') AS Unit,
                       COUNT(DISTINCT CASE WHEN d.doc_kind = 'PRT' THEN NULL ELSE d.doc_id END) AS DocCount,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.qty ELSE l.qty END), 0) AS Qty,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.qty * l.unit_price ELSE l.qty * l.unit_price END
                                    * {PurRate("d")}), 0) AS Gross,
                       COALESCE(SUM(CASE WHEN d.doc_kind = 'PRT' THEN -l.line_subtotal ELSE l.line_subtotal END
                                    * {PurRate("d")}), 0) AS Subtotal,
                       COALESCE(MIN(CASE WHEN d.doc_kind = 'PRT' THEN NULL ELSE l.unit_price * {PurRate("d")} END), 0) AS MinPrice,
                       COALESCE(MAX(CASE WHEN d.doc_kind = 'PRT' THEN NULL ELSE l.unit_price * {PurRate("d")} END), 0) AS MaxPrice
                FROM purchase_document_lines l
                INNER JOIN purchase_documents d ON d.doc_id = l.doc_id
                {PurCompanyJoin("d")}
                {PurSupplierJoin("d")}
                LEFT JOIN items m
                  ON m.company_id = $company AND m.item_id = l.item_id
                WHERE CAST(d.is_deleted AS TEXT) IN ('0', 'false') AND d.status = 'Posted'
                  AND d.doc_kind IN ('PUR', 'PRT') AND d.doc_date >= $from AND d.doc_date <= $to
                {PurWhere("d")} {PurLineWhere("l", "m")}
                GROUP BY COALESCE(NULLIF(l.item_code, ''), '')
            ) agg
            ORDER BY agg.Subtotal DESC;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesOrdersOpenAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesOrdersOpenAsync(from, to, null, null, ct);

    /// <summary>Open/pending/overdue sales orders (spec: orders):
    /// one row per Posted sales order in the period with ordered vs
    /// delivered (linked Posted DLV lines, matched per order line)
    /// vs remaining quantity and value at order-line prices.
    /// state: '' all, 'Open' remaining &gt; 0, 'Overdue' open past
    /// delivery_date, 'Completed' fully delivered.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesOrdersOpenAsync(
        DateTime from, DateTime to, string? state, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT agg.DocDate AS DocDate, agg.DocNo AS DocNo,
                   agg.PartyCode AS PartyCode, agg.PartyName AS PartyName,
                   agg.DeliveryDate AS DeliveryDate, agg.Status AS Status,
                   agg.OrderedQty AS OrderedQty, agg.DeliveredQty AS DeliveredQty,
                   agg.RemainingQty AS RemainingQty,
                   agg.OrderedValue AS OrderedValue, agg.RemainingValue AS RemainingValue,
                   agg.Currency AS Currency
            FROM (
                SELECT d.doc_date AS DocDate, d.doc_no AS DocNo,
                       COALESCE(d.party_code, '') AS PartyCode,
                       COALESCE(d.party_name, '') AS PartyName,
                       d.delivery_date AS DeliveryDate, d.status AS Status,
                       COALESCE(SUM(l.qty), 0) AS OrderedQty,
                       COALESCE(SUM(COALESCE(del.Qty, 0)), 0) AS DeliveredQty,
                       COALESCE(SUM(CASE WHEN l.qty > COALESCE(del.Qty, 0)
                                         THEN l.qty - COALESCE(del.Qty, 0) ELSE 0 END), 0) AS RemainingQty,
                       COALESCE(SUM(l.line_total * {SalRate("d")}), 0) AS OrderedValue,
                       COALESCE(SUM(CASE WHEN l.qty > COALESCE(del.Qty, 0) AND l.qty <> 0
                                         THEN (l.qty - COALESCE(del.Qty, 0)) * 1.0 / l.qty * l.line_total
                                         ELSE 0 END * {SalRate("d")}), 0) AS RemainingValue,
                       COALESCE(NULLIF(d.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company)) AS Currency
                FROM sales_documents d
                INNER JOIN companies co
                  ON co.company_code = $company
                 AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                      OR d.company_id = co.company_code)
                INNER JOIN sales_document_lines l ON l.doc_id = d.doc_id
                LEFT JOIN (
                    SELECT dl.source_doc_id AS SourceId, tl.item_id AS ItemId,
                           tl.line_no AS LineNo, SUM(tl.qty) AS Qty
                    FROM document_links dl
                    INNER JOIN sales_documents td
                      ON td.doc_id = dl.target_doc_id AND td.doc_kind = 'DLV'
                     AND td.status = 'Posted' AND CAST(td.is_deleted AS TEXT) IN ('0', 'false')
                    INNER JOIN sales_document_lines tl ON tl.doc_id = td.doc_id
                    WHERE dl.source_doc_kind = 'SO' AND dl.target_doc_kind = 'DLV'
                    GROUP BY dl.source_doc_id, tl.item_id, tl.line_no
                ) del ON del.SourceId = d.doc_id
                     AND ((del.ItemId IS NULL AND l.item_id IS NULL) OR del.ItemId = l.item_id)
                     AND del.LineNo = l.line_no
                WHERE d.doc_kind = 'SO' AND d.status = 'Posted'
                  AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
                  AND d.doc_date >= $from AND d.doc_date <= $to
                {SalWhere("d")}
                GROUP BY d.doc_id, d.doc_date, d.doc_no, d.party_code, d.party_name,
                         d.delivery_date, d.status, d.currency_code
            ) agg
            WHERE ($state = ''
                   OR ($state = 'Open' AND agg.RemainingQty > 0.0001)
                   OR ($state = 'Completed' AND agg.RemainingQty <= 0.0001)
                   OR ($state = 'Overdue' AND agg.RemainingQty > 0.0001
                       AND agg.DeliveryDate IS NOT NULL AND agg.DeliveryDate < $today))
            ORDER BY agg.DeliveryDate, agg.DocDate, agg.DocNo;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$state", state ?? string.Empty), ("$today", FmtDate(AppClock.Today))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesDeliveriesOpenAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SalesDeliveriesOpenAsync(from, to, null, null, ct);

    /// <summary>Delivered vs invoiced quantities/value (spec:
    /// deliveries): one row per Posted delivery note with the value
    /// already invoiced through linked Posted sales invoices and
    /// the uninvoiced remainder. state: ''/'Open'/'Completed'.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SalesDeliveriesOpenAsync(
        DateTime from, DateTime to, string? state, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT agg.DocDate AS DocDate, agg.DocNo AS DocNo,
                   agg.PartyCode AS PartyCode, agg.PartyName AS PartyName,
                   agg.Status AS Status,
                   agg.DeliveredQty AS DeliveredQty, agg.DeliveredValue AS DeliveredValue,
                   agg.InvoicedValue AS InvoicedValue,
                   agg.DeliveredValue - agg.InvoicedValue AS RemainingValue,
                   agg.Currency AS Currency
            FROM (
                SELECT d.doc_date AS DocDate, d.doc_no AS DocNo,
                       COALESCE(d.party_code, '') AS PartyCode,
                       COALESCE(d.party_name, '') AS PartyName,
                       d.status AS Status,
                       COALESCE(SUM(l.qty), 0) AS DeliveredQty,
                       COALESCE(SUM(l.line_total * {SalRate("d")}), 0) AS DeliveredValue,
                       COALESCE((SELECT SUM(tl.line_total * COALESCE(NULLIF(td.exchange_rate, 0), 1))
                                 FROM document_links dl
                                 INNER JOIN sales_documents td
                                   ON td.doc_id = dl.target_doc_id AND td.doc_kind = 'SAL'
                                  AND td.status = 'Posted' AND CAST(td.is_deleted AS TEXT) IN ('0', 'false')
                                 INNER JOIN sales_document_lines tl ON tl.doc_id = td.doc_id
                                 WHERE dl.source_doc_kind = 'DLV' AND dl.target_doc_kind = 'SAL'
                                   AND dl.source_doc_id = d.doc_id), 0) AS InvoicedValue,
                       COALESCE(NULLIF(d.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company)) AS Currency
                FROM sales_documents d
                INNER JOIN companies co
                  ON co.company_code = $company
                 AND (CAST(co.company_id AS TEXT) = CAST(d.company_id AS TEXT)
                      OR d.company_id = co.company_code)
                INNER JOIN sales_document_lines l ON l.doc_id = d.doc_id
                WHERE d.doc_kind = 'DLV' AND d.status = 'Posted'
                  AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
                  AND d.doc_date >= $from AND d.doc_date <= $to
                {SalWhere("d")}
                GROUP BY d.doc_id, d.doc_date, d.doc_no, d.party_code, d.party_name,
                         d.status, d.currency_code
            ) agg
            WHERE ($state = ''
                   OR ($state = 'Open' AND agg.DeliveredValue - agg.InvoicedValue > 0.0001)
                   OR ($state = 'Completed' AND agg.DeliveredValue - agg.InvoicedValue <= 0.0001))
            ORDER BY agg.DocDate, agg.DocNo;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$state", state ?? string.Empty)));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchaseOrdersOpenAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => PurchaseOrdersOpenAsync(from, to, null, null, ct);

    /// <summary>Purchase mirror of SalesOrdersOpenAsync: Posted
    /// purchase orders with ordered vs received (linked Posted RCV
    /// lines) vs remaining quantity/value; overdue past the
    /// required-by (delivery) date.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> PurchaseOrdersOpenAsync(
        DateTime from, DateTime to, string? state, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        var sql = $"""
            SELECT agg.DocDate AS DocDate, agg.DocNo AS DocNo,
                   agg.PartyCode AS PartyCode, agg.PartyName AS PartyName,
                   agg.DeliveryDate AS DeliveryDate, agg.Status AS Status,
                   agg.OrderedQty AS OrderedQty, agg.ReceivedQty AS ReceivedQty,
                   agg.RemainingQty AS RemainingQty,
                   agg.OrderedValue AS OrderedValue, agg.RemainingValue AS RemainingValue,
                   agg.Currency AS Currency
            FROM (
                SELECT d.doc_date AS DocDate, d.doc_no AS DocNo,
                       COALESCE(NULLIF(d.party_code, ''), s.code, '') AS PartyCode,
                       COALESCE(NULLIF(s.name_en, ''), s.name_ar, d.party_name, '') AS PartyName,
                       COALESCE(CAST(d.required_by_date AS TEXT), d.delivery_date) AS DeliveryDate,
                       d.status AS Status,
                       COALESCE(SUM(l.qty), 0) AS OrderedQty,
                       COALESCE(SUM(COALESCE(rec.Qty, 0)), 0) AS ReceivedQty,
                       COALESCE(SUM(CASE WHEN l.qty > COALESCE(rec.Qty, 0)
                                         THEN l.qty - COALESCE(rec.Qty, 0) ELSE 0 END), 0) AS RemainingQty,
                       COALESCE(SUM(l.line_total * {PurRate("d")}), 0) AS OrderedValue,
                       COALESCE(SUM(CASE WHEN l.qty > COALESCE(rec.Qty, 0) AND l.qty <> 0
                                         THEN (l.qty - COALESCE(rec.Qty, 0)) * 1.0 / l.qty * l.line_total
                                         ELSE 0 END * {PurRate("d")}), 0) AS RemainingValue,
                       COALESCE(NULLIF(d.currency_code, ''), (SELECT currency_code FROM companies WHERE company_code = $company)) AS Currency
                FROM purchase_documents d
                {PurCompanyJoin("d")}
                {PurSupplierJoin("d")}
                INNER JOIN purchase_document_lines l ON l.doc_id = d.doc_id
                LEFT JOIN (
                    SELECT dl.source_doc_id AS SourceId, tl.item_id AS ItemId,
                           tl.line_no AS LineNo, SUM(tl.qty) AS Qty
                    FROM document_links dl
                    INNER JOIN purchase_documents td
                      ON td.doc_id = dl.target_doc_id AND td.doc_kind = 'RCV'
                     AND td.status = 'Posted' AND CAST(td.is_deleted AS TEXT) IN ('0', 'false')
                    INNER JOIN purchase_document_lines tl ON tl.doc_id = td.doc_id
                    WHERE dl.source_doc_kind = 'PO' AND dl.target_doc_kind = 'RCV'
                    GROUP BY dl.source_doc_id, tl.item_id, tl.line_no
                ) rec ON rec.SourceId = d.doc_id
                     AND ((rec.ItemId IS NULL AND l.item_id IS NULL) OR rec.ItemId = l.item_id)
                     AND rec.LineNo = l.line_no
                WHERE d.doc_kind = 'PO' AND d.status = 'Posted'
                  AND CAST(d.is_deleted AS TEXT) IN ('0', 'false')
                  AND d.doc_date >= $from AND d.doc_date <= $to
                {PurWhere("d")}
                GROUP BY d.doc_id, d.doc_date, d.doc_no, d.party_code, s.code, s.name_en, s.name_ar,
                         d.party_name, d.required_by_date, d.delivery_date, d.status, d.currency_code
            ) agg
            WHERE ($state = ''
                   OR ($state = 'Open' AND agg.RemainingQty > 0.0001)
                   OR ($state = 'Completed' AND agg.RemainingQty <= 0.0001)
                   OR ($state = 'Overdue' AND agg.RemainingQty > 0.0001
                       AND agg.DeliveryDate IS NOT NULL AND agg.DeliveryDate < $today))
            ORDER BY agg.DeliveryDate, agg.DocDate, agg.DocNo;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)),
            ("$state", state ?? string.Empty), ("$today", FmtDate(AppClock.Today))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CustomerCollectionsAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => CustomerCollectionsAsync(from, to, null, ct);

    /// <summary>Receipts and outstanding balances (spec:
    /// collections): per customer, invoiced and collected in the
    /// period from the party ledger (base amounts) plus the balance
    /// outstanding as of the period end. Customer/currency filters
    /// apply; rep/warehouse/item have no ledger column and are
    /// not offered on this window.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> CustomerCollectionsAsync(
        DateTime from, DateTime to, SalFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(c.code, CAST(pl.party_id AS TEXT)) AS PartyCode,
                   COALESCE(NULLIF(c.name_en, ''), c.name_ar, '') AS PartyName,
                   COALESCE(SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                     THEN COALESCE(pl.base_debit, pl.debit) ELSE 0 END), 0) AS Invoiced,
                   COALESCE(SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                     THEN COALESCE(pl.base_credit, pl.credit) ELSE 0 END), 0) AS Collected,
                   COALESCE(SUM(COALESCE(pl.base_debit, pl.debit) - COALESCE(pl.base_credit, pl.credit)), 0) AS Balance,
                   CASE WHEN SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                      THEN COALESCE(pl.base_debit, pl.debit) ELSE 0 END) = 0 THEN 0
                        ELSE SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                      THEN COALESCE(pl.base_credit, pl.credit) ELSE 0 END)
                             / SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                        THEN COALESCE(pl.base_debit, pl.debit) ELSE 0 END) END AS CollectionPct
            FROM party_ledger pl
            LEFT JOIN parties c ON c.ledger_id = pl.party_id AND c.company_id = pl.company_id AND c.kind = 'C'
            WHERE pl.company_id = $company AND pl.party_kind = 'C' AND pl.entry_date <= $to
              AND ($salCustomer = '' OR COALESCE(c.code, '') = $salCustomer)
              AND ($salCurrency = '' OR COALESCE(pl.currency_code, '') = $salCurrency)
            GROUP BY pl.party_id, c.code, c.name_en, c.name_ar
            HAVING ABS(COALESCE(SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                         THEN COALESCE(pl.base_debit, pl.debit) + COALESCE(pl.base_credit, pl.credit)
                                         ELSE 0 END), 0)) > 0.0001
                OR ABS(COALESCE(SUM(COALESCE(pl.base_debit, pl.debit) - COALESCE(pl.base_credit, pl.credit)), 0)) > 0.0001
            ORDER BY Balance DESC;
            """;
        return await QueryAsync(sql, ct, WithSal(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    public static Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SupplierPaymentsAsync(
        DateTime from, DateTime to, CancellationToken ct)
        => SupplierPaymentsAsync(from, to, null, ct);

    /// <summary>Purchase mirror of CustomerCollectionsAsync:
    /// invoiced (ledger credit) and paid (ledger debit) in the
    /// period per supplier, balance owed as of period end.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> SupplierPaymentsAsync(
        DateTime from, DateTime to, PurFlt? flt, CancellationToken ct)
    {
        DocSchema.Ensure();
        const string sql = """
            SELECT COALESCE(s.code, CAST(pl.party_id AS TEXT)) AS PartyCode,
                   COALESCE(NULLIF(s.name_en, ''), s.name_ar, '') AS PartyName,
                   COALESCE(SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                     THEN COALESCE(pl.base_credit, pl.credit) ELSE 0 END), 0) AS Invoiced,
                   COALESCE(SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                     THEN COALESCE(pl.base_debit, pl.debit) ELSE 0 END), 0) AS Paid,
                   COALESCE(SUM(COALESCE(pl.base_credit, pl.credit) - COALESCE(pl.base_debit, pl.debit)), 0) AS Balance,
                   CASE WHEN SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                      THEN COALESCE(pl.base_credit, pl.credit) ELSE 0 END) = 0 THEN 0
                        ELSE SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                      THEN COALESCE(pl.base_debit, pl.debit) ELSE 0 END)
                             / SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                        THEN COALESCE(pl.base_credit, pl.credit) ELSE 0 END) END AS CollectionPct
            FROM party_ledger pl
            LEFT JOIN parties s ON s.ledger_id = pl.party_id AND s.company_id = pl.company_id AND s.kind = 'S'
            WHERE pl.company_id = $company AND pl.party_kind = 'S' AND pl.entry_date <= $to
              AND ($purSupplier = '' OR COALESCE(s.code, '') = $purSupplier)
              AND ($purCurrency = '' OR COALESCE(pl.currency_code, '') = $purCurrency)
            GROUP BY pl.party_id, s.code, s.name_en, s.name_ar
            HAVING ABS(COALESCE(SUM(CASE WHEN pl.entry_date >= $from AND pl.entry_date <= $to
                                         THEN COALESCE(pl.base_debit, pl.debit) + COALESCE(pl.base_credit, pl.credit)
                                         ELSE 0 END), 0)) > 0.0001
                OR ABS(COALESCE(SUM(COALESCE(pl.base_credit, pl.credit) - COALESCE(pl.base_debit, pl.debit)), 0)) > 0.0001
            ORDER BY Balance DESC;
            """;
        return await QueryAsync(sql, ct, WithPur(flt,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to))));
    }

    /// <summary>Installment schedule report source (migration 217):
    /// both modes with source invoice, down payment state, schedule
    /// paid/released/remaining and the settling voucher. Tracking
    /// marks are labelled by collection kind and never presented as
    /// accounting settlement; released amounts are subtracted.</summary>
    public static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> InstallmentsAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        DocSchema.Ensure();
        var deleted = DatabaseRuntime.IsPostgreSql() ? "i.is_deleted = FALSE" : "i.is_deleted = 0";
        var sql = $"""
            SELECT i.mode AS Mode, i.party_type AS PartyType, i.party_code AS PartyCode,
                   COALESCE(i.party_name, '') AS PartyName,
                   COALESCE(i.source_doc_kind, '') AS SourceDocKind,
                   COALESCE(i.source_doc_no, COALESCE(i.doc_ref, '')) AS SourceDocNo,
                   i.total_amount AS TotalAmount, i.down_payment AS DownPayment,
                   i.down_payment_covered AS DownPaymentCovered,
                   COALESCE((SELECT SUM(c.amount - c.released_amount) FROM installment_collections c
                             WHERE c.company_id = i.company_id AND c.installment_id = i.id
                               AND c.allocation_target = 'DownPayment' AND c.status = 'Posted'), 0) AS DownPaymentCoveredAmount,
                   s.seq AS Seq, s.due_date AS DueDate, s.amount AS Amount,
                   s.paid_amount AS PaidAmount, s.amount - s.paid_amount AS Remaining,
                   s.status AS ScheduleStatus, i.status AS PlanStatus,
                   COALESCE(i.currency_code, '') AS CurrencyCode,
                   COALESCE((SELECT SUM(c.released_amount) FROM installment_collections c
                             WHERE c.company_id = i.company_id AND c.schedule_id = s.id), 0) AS ReleasedAmount,
                   COALESCE((SELECT MAX(c.voucher_doc_kind || ' ' || c.voucher_doc_no)
                             FROM installment_collections c
                             WHERE c.company_id = i.company_id AND c.schedule_id = s.id
                               AND c.status = 'Posted' AND c.voucher_doc_no IS NOT NULL), '') AS Voucher,
                   COALESCE((SELECT MAX(c.collection_kind) FROM installment_collections c
                             WHERE c.company_id = i.company_id AND c.schedule_id = s.id
                               AND c.status = 'Posted'), '') AS CollectionKind
            FROM installments i
            JOIN installment_schedule s
              ON s.company_id = i.company_id AND s.installment_id = i.id
            WHERE i.company_id = $company AND {deleted}
              AND s.due_date >= $from AND s.due_date <= $to
            ORDER BY s.due_date, i.party_code, s.seq;
            """;
        return await QueryAsync(sql, ct,
            ("$company", Company), ("$from", FmtDate(from)), ("$to", FmtDate(to)));
    }

    private static async Task ExecuteAsync(string sql, CancellationToken ct,
        params (string Name, object? Value)[] args)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new AppError(ErrorCodes.DatabaseNotInitialized, "No database connection is configured.");
        try
        {
            await using var connection = Open(cs);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in args)
            {
                var p = command.CreateParameter();
                p.ParameterName = name;
                p.Value = value ?? DBNull.Value;
                command.Parameters.Add(p);
            }
            await command.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "RptQuery.ExecuteAsync");
            throw new AppError(ErrorCodes.DatabaseQueryFailed, "A database operation failed.", ex);
        }
    }

    private static async Task<IReadOnlyList<IReadOnlyDictionary<string, object?>>> QueryAsync(
        string sql, CancellationToken ct, params (string Name, object? Value)[] args)
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new AppError(ErrorCodes.DatabaseNotInitialized,
                "No database connection is configured for reports.");

        try
        {
            // ConfigureAwait(false) throughout: the filter-choice
            // loaders (WarehouseChoices/ClassChoices/...) block on
            // this task with GetResult() from the UI thread while
            // building a report's filter bar; a continuation that
            // captured the UI context would deadlock the window
            // (frozen, not responding) on a truly-async provider.
            await using var connection = Open(cs);
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in args)
            {
                var p = command.CreateParameter();
                p.ParameterName = name;
                p.Value = value ?? DBNull.Value;
                command.Parameters.Add(p);
            }

            var result = new List<IReadOnlyDictionary<string, object?>>();
            await using var reader = await command.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await reader.ReadAsync(ct).ConfigureAwait(false))
            {
                // PostgreSQL folds unquoted SQL aliases to lowercase; report column keys use PascalCase.
                // A case-insensitive row map keeps the same query contract on SQLite and PostgreSQL.
                var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < reader.FieldCount; i++)
                {
                    var name = reader.GetName(i);
                    row[name] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                }
                result.Add(row);
            }
            return result;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Sweep RC-5: this catch used to return an empty result set
            // for EVERY failure, so any SQL/schema/provider error
            // rendered as "0 rows" with a normal status line. Now the
            // failure is reported centrally (error catalog + LogServ via
            // AppHost.Errors) and thrown as a cataloged AppError; the
            // report window surfaces it instead of faking emptiness.
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "RptQuery.QueryAsync");
            throw new AppError(ErrorCodes.DatabaseQueryFailed,
                "A database operation failed.", ex);
        }
    }

    private static DbConnection Open(string connectionString)
    {
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new ShouTech.Infrastructure.GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    /// <summary>Qayd XBRL export for the current company: refuses
    /// non-Kuwait companies and missing commercial registration
    /// instead of emitting an unfileable instance. Qayd is a
    /// commerce filing, separate from tax (Ultimate 11.3/11.11).</summary>
    public static async Task<QaydXbrl.Result> QaydExportAsync(
        DateTime from, DateTime to, CancellationToken ct)
    {
        var rows = await QueryAsync("""
            SELECT COALESCE(commercial_registration,'') AS Cr,
                   COALESCE(currency_code,'KWD') AS Cur,
                   COALESCE(country,'') AS Country
            FROM companies WHERE company_code = $company;
            """, ct, ("$company", Company));
        var row = rows.Count > 0 ? rows[0] : null;
        string Get(string k) => row is not null && row.TryGetValue(k, out var v)
            ? Convert.ToString(v, CultureInfo.InvariantCulture) ?? "" : "";
        var issues = new List<string>();
        if (!string.Equals(Get("Country").Trim(), "KW", StringComparison.OrdinalIgnoreCase)
            && !Get("Country").Contains("Kuwait", StringComparison.OrdinalIgnoreCase)
            && !Get("Country").Contains("الكويت", StringComparison.Ordinal))
            issues.Add("Qayd filing applies to Kuwait companies only.");
        if (string.IsNullOrWhiteSpace(Get("Cr")))
            issues.Add("Commercial registration is missing on the company card.");
        if (issues.Count > 0)
            return new QaydXbrl.Result(string.Empty, issues);
        var bs = await BalanceSheetAsync(to, ct);
        var income = await IncomeStatementAsync(from, to, ct);
        return QaydXbrl.Build(Get("Cr"), Get("Cur"), from, to, bs, income);
    }
}

/// <summary>
/// Kuwait Qayd XBRL readiness: builds a well-formed XBRL instance
/// from the existing balance-sheet and income-statement report rows,
/// tagged with IFRS Taxonomy concepts, for filing audited financial
/// statements through qayd.moci.gov.kw (optional during 2026,
/// mandatory for all legal entities from 2027-01-01). Qayd is a
/// Ministry of Commerce and Industry financial-statement filing
/// duty, separate from taxation. The official Qayd taxonomy
/// version and template rules are published on the portal; the
/// generated instance must be validated there (or against the
/// official template) before submission, and figures must match
/// the audited statements exactly.
/// </summary>
public static class QaydXbrl
{
    public sealed record Result(string Xml, IReadOnlyList<string> Issues);

    public static Result Build(
        string commercialRegistration,
        string currencyCode,
        DateTime periodFrom,
        DateTime periodTo,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> balanceSheetRows,
        IReadOnlyList<IReadOnlyDictionary<string, object?>> incomeStatementRows)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(commercialRegistration);
        ArgumentException.ThrowIfNullOrWhiteSpace(currencyCode);
        ArgumentNullException.ThrowIfNull(balanceSheetRows);
        ArgumentNullException.ThrowIfNull(incomeStatementRows);
        ArgumentOutOfRangeException.ThrowIfLessThan(periodTo, periodFrom);

        var issues = new List<string>();
        decimal Sum(IReadOnlyList<IReadOnlyDictionary<string, object?>> rows, string type) =>
            rows.Where(r => string.Equals(Text(r, "Type"), type, StringComparison.OrdinalIgnoreCase))
                .Sum(r => Amount(r));

        var assets = Sum(balanceSheetRows, "ASSET");
        var liabilities = Sum(balanceSheetRows, "LIABILITY");
        var equity = Sum(balanceSheetRows, "EQUITY");
        var revenue = Sum(incomeStatementRows, "REVENUE");
        var expenses = Sum(incomeStatementRows, "EXPENSE");
        var profit = revenue - expenses;

        // KWD carries three decimals; the filing totals must add up.
        if (Math.Abs(assets - (liabilities + equity)) > 0.001m)
            issues.Add("Balance sheet does not balance: assets differ from liabilities plus equity.");
        if (balanceSheetRows.Count == 0)
            issues.Add("No balance-sheet rows were supplied.");
        if (incomeStatementRows.Count == 0)
            issues.Add("No income-statement rows were supplied.");

        var currency = currencyCode.Trim().ToUpperInvariant();
        // ISO 4217 minor units: KWD/BHD/OMR carry three decimals,
        // the other Gulf currencies two. Hardcoding 3 misstated
        // every non-KWD filing total.
        var decimals = currency is "KWD" or "BHD" or "OMR" ? 3 : 2;
        if (assets < 0 || liabilities < 0)
            issues.Add("Negative assets or liabilities cannot be filed; check account types and posted signs.");
        var entity = System.Security.SecurityElement.Escape(commercialRegistration.Trim());
        string Fact(string concept, string context, decimal value) =>
            $"  <ifrs-full:{concept} contextRef=\"{context}\" unitRef=\"u-{currency}\" decimals=\"{decimals}\">" +
            value.ToString("F" + decimals, CultureInfo.InvariantCulture) +
            $"</ifrs-full:{concept}>";

        var xml = string.Join("\n",
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>",
            "<xbrl xmlns=\"http://www.xbrl.org/2003/instance\"",
            "      xmlns:link=\"http://www.xbrl.org/2003/linkbase\"",
            "      xmlns:xlink=\"http://www.w3.org/1999/xlink\"",
            "      xmlns:xbrli=\"http://www.xbrl.org/2003/instance\"",
            "      xmlns:iso4217=\"http://www.xbrl.org/2003/iso4217\"",
            "      xmlns:ifrs-full=\"https://xbrl.ifrs.org/taxonomy/2024-03-27/ifrs-full\">",
            "  <!-- Kuwait Qayd filing readiness instance. Validate against the official Qayd taxonomy/template on qayd.moci.gov.kw before submission. -->",
            "  <link:schemaRef xlink:type=\"simple\" xlink:href=\"https://xbrl.ifrs.org/taxonomy/2024-03-27/full_ifrs_entry_point_2024-03-27.xsd\"/>",
            "  <context id=\"ctx-instant\">",
            $"    <entity><identifier scheme=\"https://qayd.moci.gov.kw\">{entity}</identifier></entity>",
            $"    <period><instant>{periodTo:yyyy-MM-dd}</instant></period>",
            "  </context>",
            "  <context id=\"ctx-duration\">",
            $"    <entity><identifier scheme=\"https://qayd.moci.gov.kw\">{entity}</identifier></entity>",
            $"    <period><startDate>{periodFrom:yyyy-MM-dd}</startDate><endDate>{periodTo:yyyy-MM-dd}</endDate></period>",
            "  </context>",
            $"  <unit id=\"u-{currency}\"><measure>iso4217:{currency}</measure></unit>",
            Fact("Assets", "ctx-instant", assets),
            Fact("Liabilities", "ctx-instant", liabilities),
            Fact("Equity", "ctx-instant", equity),
            Fact("EquityAndLiabilities", "ctx-instant", liabilities + equity),
            Fact("Revenue", "ctx-duration", revenue),
            Fact("Expenses", "ctx-duration", expenses),
            Fact("ProfitLoss", "ctx-duration", profit),
            "</xbrl>",
            string.Empty);
        return new Result(xml, issues.AsReadOnly());
    }

    private static string Text(IReadOnlyDictionary<string, object?> row, string key) =>
        row.TryGetValue(key, out var value)
            ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
            : string.Empty;

    private static decimal Amount(IReadOnlyDictionary<string, object?> row) =>
        row.TryGetValue("Amount", out var value) && value is not null and not DBNull
            ? Convert.ToDecimal(value, CultureInfo.InvariantCulture)
            : 0m;
}
