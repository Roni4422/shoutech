using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Xunit;

namespace Kern.Tests;

/// <summary>Finance/Accounting + Banks/Cheques menu guards
/// (owner audit 2026-12-16): every ribbon entry in the Accounts,
/// Bonds and Banks tabs has a unique key and a real route, the
/// finance windows carry a bottom Close action, report windows
/// search on Enter and highlight the found row, and the chart of
/// accounts search selects/highlights on Enter.</summary>
public sealed class FinMenuT
{
    private static readonly string[] FinanceTabs =
        { "TabAccounts", "TabBonds", "TabBanks" };

    [Fact]
    public void FinanceRibbonKeysAreUniqueAndRouted()
    {
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "app", "Views", "MWin.xaml"));
        var routers = string.Join("\n", new[]
        {
            "app/SvcApp/RibbonNav.cs", "app/SvcApp/RptNav.cs",
            "app/SvcApp/RbRpR.cs", "app/Views/MWin.xaml.cs"
        }.Select(f => File.ReadAllText(Path.Combine(root, f))));

        var tabs = Regex.Matches(xaml,
            "<ribbon:RibbonTab x:Name=\"(Tab\\w+)\"[^>]*>(.*?)</ribbon:RibbonTab>",
            RegexOptions.Singleline);
        var seenTabs = new HashSet<string>();
        foreach (Match tab in tabs)
        {
            var name = tab.Groups[1].Value;
            if (!FinanceTabs.Contains(name))
                continue;
            seenTabs.Add(name);
            var buttons = Regex.Matches(tab.Groups[2].Value,
                "<ribbon:RibbonButton(?: x:Name=\"(\\w+)\")? loc:LocProps\\.Key=\"([^\"]+)\"");
            Assert.True(buttons.Count > 0, $"{name}: no ribbon buttons parsed");
            var keys = buttons.Select(b => b.Groups[2].Value).ToList();
            var duplicates = keys.GroupBy(k => k, StringComparer.Ordinal)
                .Where(g => g.Count() > 1).Select(g => g.Key).ToList();
            Assert.True(duplicates.Count == 0,
                $"{name}: duplicate ribbon keys open the wrong window: "
                + string.Join(", ", duplicates));
            foreach (Match button in buttons)
            {
                var named = button.Groups[1].Value;
                var key = button.Groups[2].Value;
                var routed = routers.Contains($"\"{key}\"")
                    || (named.Length > 0 && routers.Contains(named));
                Assert.True(routed, $"{name}: {key} has no route");
            }
        }
        Assert.Equal(FinanceTabs.Length, seenTabs.Count);
    }

    [Fact]
    public void LinkWithAccountsDuplicateIsRemoved()
    {
        // Owner 2026-12-25: "Link with accounts" had no function of its
        // own - it opened the same cost-center tree as Cost Center.
        // Accounts and their parents/links are known from the chart of
        // accounts tree + account card parent field; posting mappings
        // stay internal. The duplicate entry must not return.
        var root = FindRepoRoot();
        foreach (var file in new[]
        {
            "app/Views/MWin.xaml", "app/SvcApp/RibbonNav.cs",
            "app/Resources/Lang/Ar.json", "app/Resources/Lang/En.json",
            "app/Resources/Lang/Fr.json", "app/Resources/Lang/Tr.json"
        })
            Assert.DoesNotContain("LinkWithAccounts",
                File.ReadAllText(Path.Combine(root, file)));
        // The real entries remain: cost centers and the COA tree/card.
        var xaml = File.ReadAllText(Path.Combine(root, "app", "Views", "MWin.xaml"));
        Assert.Contains("Accounts.CostCenter\"", xaml);
        Assert.Contains("Accounts.ChartOfAccounts\"", xaml);
        var coa = File.ReadAllText(Path.Combine(root, "app", "Views", "CoaWin.xaml.cs"));
        Assert.Contains("ParentCode", coa);
        var card = File.ReadAllText(Path.Combine(root, "app", "Views", "AccCdP.xaml"));
        Assert.Contains("AccCard.ParentAccount", card);
    }

    [Fact]
    public void TaxProgramsMergedIntoTaxSettings()
    {
        // Owner 2026-12-25: Tax Programs duplicated Tax Settings (as in
        // Al-Ameen/Phenix/Odoo/ERPNext there is one tax settings window).
        // Its program editor, country pack and SA/AE e-invoicing live on
        // a tab of TaxSetupWin; the ribbon entry and window must not return,
        // while program data/posting (TaxSvc) stays untouched.
        var root = FindRepoRoot();
        Assert.False(File.Exists(Path.Combine(root, "app", "Views", "TaxProgWin.cs")));
        foreach (var file in new[]
        {
            "app/Views/MWin.xaml", "app/SvcApp/RibbonNav.cs", "app/Views/ToolsWin.cs"
        })
            Assert.DoesNotContain("Accounts.TaxPrograms",
                File.ReadAllText(Path.Combine(root, file)));
        var setup = File.ReadAllText(Path.Combine(root, "app", "Views", "TaxSetupWin.cs"));
        Assert.Contains("BuildProgramsTab", setup);
        Assert.Contains("TaxSvc.SaveProgram", setup);
        Assert.Contains("TaxSvc.ApplyCountryPack", setup);
        Assert.Contains("EinvSvc.SaveConfig", setup);
        Assert.Contains("TaxSetup.RulesTab", setup);
    }

    [Fact]
    public void FinanceWindowsHaveBottomClose()
    {
        var root = FindRepoRoot();
        // Code-built finance/bank windows: a Close action wired to
        // Close() and a bottom-docked action bar.
        foreach (var file in new[]
        {
            "CcListWin.cs", "CcCard.cs", "AssetWin.cs", "TaxSetupWin.cs",
            "TaxReportWin.cs", "CurCard.cs", "FinAnW.cs",
            "AiWin.cs", "JrnWin.cs", "CshWin.cs", "ChqWin.cs",
            "ChqListWin.cs", "BnkCard.cs", "BankRecWin.cs", "PayRecWin.cs",
            "InsW.cs", "DefMgW.cs", "RptBase.cs"
        })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.True(
                text.Contains("\"Common.Close\"")
                || text.Contains("\"Buttons.Close\""),
                $"{file}: no Close action");
            Assert.Contains("Close()", text);
            Assert.True(
                text.Contains("Dock.Bottom") || text.Contains("BottomBar")
                || text.Contains("Grid.SetRow(actionBar, 5"),
                $"{file}: action bar is not at the bottom");
        }
        // XAML finance windows carry the bottom Close button too.
        foreach (var file in new[] { "CoaWin.xaml", "AccCard.xaml" })
        {
            var text = File.ReadAllText(Path.Combine(root, "app", "Views", file));
            Assert.Contains("loc:LocProps.Key=\"Common.Close\"", text);
        }
    }

    [Fact]
    public void ReportSearchEnterHighlightsRowAndCoaSearchSelects()
    {
        var root = FindRepoRoot();
        var rpt = File.ReadAllText(Path.Combine(root, "app", "Views", "RptBase.cs"));
        Assert.Contains("AttachFilterEnter", rpt);
        Assert.Contains("RefreshAndSelectFirstAsync", rpt);
        Assert.Contains("_grid.SelectedItem = first", rpt);
        Assert.Contains("_grid.ScrollIntoView(first)", rpt);
        Assert.Contains("GridSearchBehavior.OpenSearch(_grid)", rpt);

        var coaXaml = File.ReadAllText(Path.Combine(root, "app", "Views", "CoaWin.xaml"));
        Assert.Contains("KeyDown=\"TxtSearch_KeyDown\"", coaXaml);
        // Selected account row must change color visibly.
        Assert.Contains("SurfaceSelectedBrush", coaXaml);
        var coa = File.ReadAllText(Path.Combine(root, "app", "Views", "CoaWin.xaml.cs"));
        Assert.Contains("TxtSearch_KeyDown", coa);
        Assert.Contains("SelectVisibleTreeNode(best)", coa);
        Assert.Contains("item.BringIntoView()", coa);

        var ins = File.ReadAllText(Path.Combine(root, "app", "Views", "InsW.cs"));
        Assert.Contains("OnSearchEnter", ins);
        Assert.Contains("_grid.SelectedItem = first", ins);
    }

    [Fact]
    public void AccountCardHasCoaDirectoryAndFiveButtonsNoMoreNoPrint()
    {
        // Man (2026-12-25): chart-of-accounts directory beside the
        // account card (right in Arabic), click loads the account;
        // buttons New/Edit/Delete/Cancel/Close, no More, and cards
        // carry no Preview/Print (export covers them).
        var root = FindRepoRoot();
        var xaml = File.ReadAllText(Path.Combine(root, "app", "Views", "AccCard.xaml"));
        Assert.Contains("x:Name=\"LstAccounts\"", xaml);
        Assert.Contains("LstAccounts_SelectionChanged", xaml);
        Assert.Contains("x:Name=\"TxtDirSearch\"", xaml);
        var order = new[] { "Common.New", "Common.Edit", "Common.Delete", "Common.Cancel", "Common.Close" }
            .Select(k => xaml.IndexOf(k, StringComparison.Ordinal)).ToArray();
        Assert.True(order.All(i => i >= 0), "account card button missing");
        Assert.True(order.SequenceEqual(order.OrderBy(i => i)), "account card buttons out of order");
        Assert.DoesNotContain("Common.More", xaml);
        Assert.DoesNotContain("Common.Preview", xaml);
        Assert.DoesNotContain("Common.Print", xaml);
        var code = File.ReadAllText(Path.Combine(root, "app", "Views", "AccCard.xaml.cs"));
        Assert.Contains("CardPanel.LoadAccount(item.Rec)", code);
        Assert.Contains("EditSave_Click", code);
        Assert.Contains("Cancel_Click", code);
    }


    [Fact]
    public void CostCenterReportExpressesPurposeWithRichSections()
    {
        // Man 2026-12-25: cost-center report first options window
        // modified like the warehouse reports — rich filter/field
        // sections; rows by center/account/period with expenses,
        // revenues, net profit and allocation.
        var root = FindRepoRoot();
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "CloAcW.cs"));
        var start = win.IndexOf("public sealed class CostCenterRptWin", StringComparison.Ordinal);
        var end = win.IndexOf("public sealed class CostCenterTrialWin", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = win[start..end];
        foreach (var tab in new[] { "Reports.CcRpt.Scope", "Reports.CcRpt.Period",
                     "Reports.CcRpt.Content", "Reports.CcRpt.Display" })
            Assert.Contains(tab, body);
        foreach (var key in new[] { "\"Center\"", "\"AccountCode\"", "\"AccountType\"",
                     "\"IncludeChildren\"", "\"ShowRevenue\"", "\"ShowExpenses\"",
                     "\"IncludeUnassigned\"", "\"GroupBy\"", "\"SortBy\"", "\"Top\"" })
            Assert.Contains(key, body);
        foreach (var col in new[] { "\"Revenue\"", "\"Expenses\"", "\"NetProfit\"",
                     "\"MarginPct\"", "\"SharePct\"", "\"AllocationPct\"" })
            Assert.Contains(col, body);
        var query = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "Rpt.cs"));
        Assert.Contains("record CcRptFlt", query);
        Assert.Contains("WITH RECURSIVE subtree", query);
        Assert.Contains("cost_center_allocation_lines", query);
        Assert.Contains("agg.Revenue - agg.Expenses AS NetProfit", query);
    }


    [Fact]
    public void GeneralLedgerExpressesItsPowerWithRichSections()
    {
        // Man 2026-12-25: the general ledger is the most important
        // accounting report and was very weak — no fields, not
        // expressing the program's power. It now opens directly
        // with rich top sections like the warehouse reports:
        // scope/period/sources/values/display, counter account,
        // party, cost center, currency, source families, opening
        // options and grouping, researched against Al-Ameen,
        // ERPNext and Odoo.
        var root = FindRepoRoot();
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "CloAcW.cs"));
        var start = win.IndexOf("public sealed class AccStmtWin", StringComparison.Ordinal);
        var end = win.IndexOf("public sealed class BalSheetWin", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = win[start..end];
        foreach (var tab in new[] { "Reports.CcRpt.Scope", "Reports.CcRpt.Period",
                     "Reports.Section.Sources", "Reports.Section.Values",
                     "Reports.CcRpt.Display" })
            Assert.Contains(tab, body);
        foreach (var key in new[] { "\"Account\"", "\"IncludeChildren\"",
                     "\"CounterAccount\"", "\"Customer\"", "\"Supplier\"",
                     "\"CostCenter\"", "\"Currency\"", "\"Status\"",
                     "\"SrcSales\"", "\"SrcPurchases\"", "\"SrcVouchers\"",
                     "\"SrcCheques\"", "\"SrcManual\"", "\"AmountFrom\"",
                     "\"GroupBy\"", "\"ShowOpening\"", "\"ZeroStart\"",
                     "\"CombineSameEntry\"", "\"ShowZeroLines\"" })
            Assert.Contains(key, body);
        foreach (var col in new[] { "\"CounterAccount\"", "\"PartyName\"",
                     "\"OrigDebit\"", "\"OrigCredit\"", "\"AuditMark\"",
                     "\"Balance\"" })
            Assert.Contains(col, body);
        Assert.Contains("GeneralLedgerAsync", body);
        var query = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "Rpt.cs"));
        Assert.Contains("record GlFlt", query);
        Assert.Contains("WITH RECURSIVE account_tree", query);
        Assert.Contains("openings(account_id, opening)", query);
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = File.ReadAllText(Path.Combine(root, "app", "Resources", "Lang", lang + ".json"));
            Assert.Contains("\"Gl\": {", json);
            Assert.Contains("\"CounterAccount\"", json);
            Assert.Contains("\"ShowOpening\"", json);
        }
    }

    [Fact]
    public void GeneralJournalShowsEveryVoucherAndAbsorbsDailyReport()
    {
        // Man 2026-12-25: the general journal shows all deferred and
        // non-deferred movements, every voucher in the database and
        // any movement affecting the accounts; the daily report
        // merges into it with from/to dates (ByDay grouping).
        var root = FindRepoRoot();
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "CloAcW.cs"));
        var start = win.IndexOf("public sealed class JrnListWin", StringComparison.Ordinal);
        var end = win.IndexOf("public sealed class TrialBalanceWin", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = win[start..end];
        foreach (var tab in new[] { "Reports.CcRpt.Scope", "Reports.CcRpt.Period",
                     "Reports.Section.Sources", "Reports.Section.Values",
                     "Reports.Section.Search", "Reports.CcRpt.Display" })
            Assert.Contains(tab, body);
        foreach (var key in new[] { "\"Account\"", "\"CounterAccount\"",
                     "\"Customer\"", "\"Supplier\"", "\"CostCenter\"",
                     "\"Currency\"", "\"From\"", "\"To\"", "\"Status\"",
                     "\"SrcSales\"", "\"SrcPurchases\"", "\"SrcVouchers\"",
                     "\"SrcCheques\"", "\"SrcManual\"", "\"Search\"",
                     "\"GroupBy\"", "\"UnbalancedOnly\"", "\"NewestFirst\"" })
            Assert.Contains(key, body);
        foreach (var col in new[] { "\"EntryDiff\"", "\"CounterAccount\"",
                     "\"PartyName\"", "\"OrigDebit\"", "\"AuditMark\"" })
            Assert.Contains(col, body);
        Assert.Contains("GeneralJournalAsync", body);
        Assert.Contains("Choice(\"All\"", body);
        var query = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "Rpt.cs"));
        Assert.Contains("record JrFlt", query);
        Assert.Contains("entry_totals(journal_entry_id", query);
        Assert.Contains("ORDER BY {{order}}", query);
        // Daily report merged: no ribbon entry, route or label left.
        foreach (var file in new[] { "app/Views/MWin.xaml", "app/SvcApp/RbRpR.cs",
                     "app/Resources/Lang/Ar.json", "app/Resources/Lang/En.json",
                     "app/Resources/Lang/Fr.json", "app/Resources/Lang/Tr.json" })
            Assert.DoesNotContain("DailyReport",
                File.ReadAllText(Path.Combine(root, file)));
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = File.ReadAllText(Path.Combine(root, "app", "Resources", "Lang", lang + ".json"));
            Assert.Contains("\"Jr\": {", json);
            Assert.Contains("\"UnbalancedOnly\"", json);
            Assert.Contains("\"ByDay\"", json);
        }
    }

    [Fact]
    public void FinalReportsStartWindowLevelsAndLinkedAccounts()
    {
        // Man 2026-12-25: final reports are very important and
        // need a start window — from/to, account level 1-4 and
        // more fields; Operations / Trading / financial position
        // / balance sheet researched with their linked accounts.
        var root = FindRepoRoot();
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "CloAcW.cs"));
        var start = win.IndexOf("public abstract class FinalStmtWin", StringComparison.Ordinal);
        var end = win.IndexOf("public sealed class BankBalancesWin", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = win[start..end];
        Assert.Contains("ShowOptionsOnOpen => true", body);
        Assert.Contains("AllowComputedTotals => false", body);
        foreach (var tab in new[] { "Reports.CcRpt.Period", "Reports.CcRpt.Scope",
                     "Reports.CcRpt.Display" })
            Assert.Contains(tab, body);
        foreach (var key in new[] { "\"From\"", "\"To\"", "\"Status\"",
                     "\"ComparePrevious\"", "\"Branch\"", "\"CostCenter\"",
                     "\"CostCenterChildren\"", "\"Currency\"", "\"Level\"",
                     "\"Shape\"", "\"ShowZero\"" })
            Assert.Contains(key, body);
        foreach (var choice in new[] { "Choice(\"1\"", "Choice(\"2\"",
                     "Choice(\"3\"", "Choice(\"4\"", "Choice(\"List\"",
                     "Choice(\"T\"", "DefaultValue = \"4\"" })
            Assert.Contains(choice, body);
        foreach (var section in new[] { "OpeningRawWip", "DirectLabor",
                     "IndustrialExpenses", "ClosingRawWip", "ProductionCost",
                     "OpeningInventory", "PurchasesProduction",
                     "ClosingInventory", "NetSales", "GrossProfit",
                     "FixedAssets", "CurrentAssets", "CurrentLiabilities",
                     "NonCurrentLiabilities", "Equity", "BalanceCheck" })
            Assert.Contains(section, body);
        // Issue 39 classification: the window classifies by
        // account_type + account_role + system_role only, with
        // the role families centralized in FinClass (Rpt.cs) —
        // assert the real mechanism, not role literals copied
        // into the window.
        foreach (var role in new[] { "\"INVENTORY\"",
                     "\"WORK_IN_PROGRESS\"", "\"FINISHED_GOODS\"" })
            Assert.Contains(role, body);
        foreach (var family in new[] { "FinClass.SalesRoles",
                     "FinClass.OtherIncomeRoles", "FinClass.CogsRoles",
                     "FinClass.PurchaseRoles",
                     "FinClass.DirectLaborRoles",
                     "FinClass.IndustrialRoles",
                     "FinClass.FinanceTaxRoles", "FinClass.FixedRoles",
                     "FinClass.NonCurrentLiabilityRoles" })
            Assert.Contains(family, body);
        // Sales = REVENUE type carrying a sales role (residual
        // revenue only when no sales role exists in the chart);
        // fixed/current splits also read inherited system_role.
        Assert.Contains("bool IsSales(FinAcc a) => a.Type == \"REVENUE\"", body);
        Assert.Contains("Role(a, FinClass.SalesRoles)", body);
        Assert.Contains("InheritedSystemRole(a)", body);
        Assert.Contains("SYSTEM_CLASS_NON_CURRENT_ASSET", body);
        Assert.Contains("SYSTEM_CLASS_NON_CURRENT_LIABILITY", body);
        Assert.Contains("Text(r, \"AccountRole\")", body);
        Assert.Contains("Text(r, \"SystemRole\")", body);
        Assert.Contains("FinalAccountsAsync", body);
        Assert.Contains("RollupTarget", body);
        Assert.Contains("new AccStmtWin(code, from, to,", body);
        // All four final windows share the one base.
        Assert.Contains("class BalSheetWin : FinalStmtWin", win);
        Assert.Contains("class ClosingAccountsWin : FinalStmtWin", win);
        Assert.Contains("class IncStmtWin : FinalStmtWin", win);
        var query = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "Rpt.cs"));
        // The centralized families carry the actual linked
        // roles, and the query feeds account_role/system_role.
        var finClass = query.IndexOf("public static class FinClass",
            StringComparison.Ordinal);
        Assert.True(finClass >= 0);
        var finBody = query[finClass..];
        foreach (var role in new[] { "\"SALES_REVENUE\"",
                     "\"SALES_RETURNS\"", "\"COGS\"", "\"PURCHASES\"",
                     "\"APPLIED_OVERHEAD\"", "\"FIXED_ASSETS\"",
                     "\"ACCUMULATED_DEPRECIATION\"", "\"INVENTORY\"",
                     "\"WORK_IN_PROGRESS\"", "\"FINISHED_GOODS\"" })
            Assert.Contains(role, finBody);
        Assert.Contains("COALESCE(a.account_role, '') AS AccountRole", query);
        Assert.Contains("COALESCE(a.system_role, '') AS SystemRole", query);
        Assert.Contains("record FinalFlt", query);
        Assert.Contains("FinalAccountsAsync", query);
        Assert.Contains("PrevCumBalance", query);
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = File.ReadAllText(Path.Combine(root, "app", "Resources", "Lang", lang + ".json"));
            Assert.Contains("\"Final\": {", json);
            Assert.Contains("\"AccountLevel\"", json);
            Assert.Contains("\"ProductionCost\"", json);
            Assert.Contains("\"GrossProfit\"", json);
        }
    }

    [Fact]
    public void CurrencyCardSensesCompanyCurrency()
    {
        // Man 2026-12-25: currency definition showed no currency and
        // did not sense the company currency/symbol/fraction; raw
        // CurrencyCard.NameAr label; record number belongs on top;
        // cursor always on the currency code; no More on the card.
        var root = FindRepoRoot();
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "CurCard.cs"));
        Assert.Contains("OpenCompanyCurrencyAsync", win);
        Assert.Contains("companies WHERE company_code", win);
        Assert.Contains("PrefillFromCatalog", win);
        Assert.Contains("\"CurrencyCard.RecordNo\"", win);
        Assert.True(win.IndexOf("CurrencyCard.RecordNo", StringComparison.Ordinal)
            < win.IndexOf("CurrencyCard.Code\"", StringComparison.Ordinal));
        Assert.Contains("FocusCode()", win);
        Assert.Contains("\"Common.Cancel\"", win);
        Assert.DoesNotContain("MasterCards.AddRate", win);
        Assert.DoesNotContain("MasterCards.Load", win);
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = File.ReadAllText(Path.Combine(root, "app", "Resources", "Lang", lang + ".json"));
            Assert.Contains("\"NameAr\"", json);
            Assert.Contains("\"RecordNo\"", json);
        }
    }

    [Fact]
    public void AccountMovementChartIsGraphWithSeriesChecks()
    {
        // Man 2026-12-25: account movement chart is a graph like
        // the item movement chart, opening directly with rich
        // integrated top filters (no preceding options window, no
        // report behind it): account with children, counter
        // account, party, cost center, currency, stacked from/to,
        // period split day/week/month/quarter/year, status,
        // source families and many small series checkboxes over
        // the period table, opening + net = closing.
        var root = FindRepoRoot();
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "CloAcW.cs"));
        var start = win.IndexOf("public sealed class AccMoveChartWin", StringComparison.Ordinal);
        var end = win.IndexOf("public sealed class AccStmtWin", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        var body = win[start..end];
        Assert.Contains("BuildChartPanel", body);
        Assert.Contains("DrawChart", body);
        Assert.Contains("Polyline", body);
        Assert.DoesNotContain("ShowOptionsOnOpen => true", body);
        foreach (var tab in new[] { "Reports.CcRpt.Scope", "Reports.CcRpt.Period",
                     "Reports.Section.Sources", "Reports.AccChart.Series" })
            Assert.Contains(tab, body);
        foreach (var key in new[] { "\"Account\"", "\"IncludeChildren\"",
                     "\"CounterAccount\"", "\"Customer\"", "\"Supplier\"",
                     "\"CostCenter\"", "\"Currency\"", "\"Bucket\"",
                     "\"Status\"", "\"SrcSales\"", "\"SrcPurchases\"",
                     "\"SrcVouchers\"", "\"SrcCheques\"", "\"SrcManual\"",
                     "\"ChartType\"", "\"ShowZeroPeriods\"", "\"ZeroStart\"" })
            Assert.Contains(key, body);
        foreach (var series in new[]
        {
            "Debit", "Credit", "Net", "Balance", "CumDebit", "CumCredit",
            "Sales", "SalesReturns", "Purchases", "PurchaseReturns",
            "Vouchers", "Cheques", "Manual", "EntryCount", "AvgEntry"
        })
            Assert.Contains($"\"{series}\"", body);
        Assert.Contains("RptFltKind.Check", body);
        Assert.Contains("AccMoveChartOptions", body);
        Assert.Contains("AccountMovementChartAsync(from, to, flt, ct)", body);
        Assert.True(body.IndexOf("Key = \"From\"", StringComparison.Ordinal)
            < body.IndexOf("Key = \"To\"", StringComparison.Ordinal));
        var query = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "Rpt.cs"));
        Assert.Contains("'OPENING' AS Family", query);
        Assert.Contains("WITH RECURSIVE account_tree", query);
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = File.ReadAllText(Path.Combine(root, "app", "Resources", "Lang", lang + ".json"));
            Assert.Contains("\"AccChart\": {", json);
            Assert.Contains("\"NetMovement\"", json);
            Assert.Contains("\"ShowZeroPeriods\"", json);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
