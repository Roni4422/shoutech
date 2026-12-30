using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>All-reports audit guards (Man 2026-12-25): every
/// report shows only Preview/Print/Close, rich common filters
/// really filter, header filtering is family-wide, and totals
/// never sum percents/averages/prices. Source-level guards: WPF
/// cannot run on this host, so the central wiring is pinned.</summary>
public sealed class RptAuditT
{
    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)))
            .Replace("\r\n", "\n");

    [Fact]
    public void ReportButtonsArePreviewPrintCloseOnly()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("toolbar.Children.Add(_preview);", rpt);
        Assert.Contains("toolbar.Children.Add(_print);", rpt);
        Assert.Contains("toolbar.Children.Add(_close);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_refresh);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_columns);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_export);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_search);", rpt);
        Assert.DoesNotContain("toolbar.Children.Add(_options);", rpt);
        Assert.DoesNotContain("heading.Children.Add(_refresh);", rpt);
        // Secondary commands live on grid right-click.
        Assert.Contains("Command(\"Common.Refresh\"", rpt);
        Assert.Contains("Command(\"Common.Columns\"", rpt);
        Assert.Contains("Command(\"Common.Export\"", rpt);
        Assert.Contains("Command(\"Reports.Options\"", rpt);

        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains(
            "internal static readonly string[] ReportButtonVerbs =\n        { \"Preview\", \"Print\", \"Close\" };",
            baseWin);
        Assert.DoesNotContain("topBar.Children.Add(topRefresh);", baseWin);
    }

    [Fact]
    public void CommonFiltersAreRichAndReal()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        foreach (var key in new[]
                 {
                     "CmnSearch", "CmnUnit", "CmnPriceFrom", "CmnQtyFrom",
                     "CmnAmountFrom", "CmnAmountTo", "CmnDateFrom",
                     "CmnDateTo", "CmnStagnantDays", "CmnNonZeroOnly",
                     "CmnShowTotals", "CmnSrcPurchases", "CmnSrcSales",
                     "CmnSrcReturns", "CmnSrcStockIn", "CmnSrcStockOut"
                 })
            Assert.Contains($"\"{key}\"", rpt);
        // Changing a check/choice/date re-queries without a
        // visible Refresh button.
        Assert.Contains("check.Click +=", rpt);
        Assert.Contains("choice.SelectionChanged +=", rpt);
        Assert.Contains("picker.SelectedDateChanged +=", rpt);
        // Header filtering is the whole family, not one window.
        Assert.Contains("HeaderFiltersEnabled => true;", rpt);
    }

    [Fact]
    public void TotalsNeverSumPercentsAveragesOrPrices()
    {
        var rpt = Read("app", "Views", "RptBase.cs");
        Assert.Contains("IsSummableColumn", rpt);
        Assert.Contains("col.Type != RptColType.Percent", rpt);
        Assert.Contains("\"Avg\"", rpt);
        Assert.Contains("\"Price\"", rpt);
        Assert.Contains("\"Rate\"", rpt);
    }

    [Fact]
    public void FinancialStatementsComparePreviousPeriod()
    {
        var clo = Read("app", "Views", "CloAcW.cs");
        Assert.Contains("Reports.Filter.ComparePrevious", clo);
        Assert.Contains("\"PrevAmount\"", clo);
        Assert.Contains("\"ChangePct\"", clo);
        Assert.Contains("\"SharePct\"", clo);
        // Section labels resolve dynamically from the section name
        // the query returns (Assets/Revenue/... in Reports.Section).
        Assert.Contains("Reports.Section.\" + name", clo);
    }

    [Fact]
    public void NewKeysExistInFourLanguages()
    {
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[]
                     {
                         "\"AmountFrom\"", "\"AmountTo\"", "\"NonZeroOnly\"",
                         "\"ShowTotals\"", "\"ComparePrevious\"",
                         "\"PrevAmount\"", "\"AvgAmount\"", "\"LastDate\"",
                         "\"Operating\"", "\"Investing\"", "\"Financing\""
                     })
                Assert.Contains(key, json);
        }
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}

/// <summary>Report row audit marks (migration 219, owner
/// 2026-12-30): marks keyed by source-document identity, separate
/// MARK/CLEAR permissions, and database triggers that auto-clear
/// a mark when the source content or its lines change — but not
/// when a payment only touches paid_amount.</summary>
public sealed class RptRowAuditT
{
    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    private static string Migration219(string provider) =>
        MigrationBundleReader.Load(
                Path.Combine(Root(), "dba", "mig", provider))
            .Single(m => m.Id == "219_report_row_audit.sql").Sql;

    [Fact]
    public void Migration219_BothProviders_TablesPermissionsTriggers()
    {
        foreach (var provider in new[] { "sqlite", "postgresql" })
        {
            var sql = Migration219(provider);
            Assert.Contains("CREATE TABLE IF NOT EXISTS report_row_audits", sql);
            Assert.Contains("CREATE TABLE IF NOT EXISTS report_row_audit_events", sql);
            Assert.Contains(
                "PRIMARY KEY (company_id, source_kind, source_doc_id, source_doc_no)",
                sql);
            Assert.Contains("'MARK', 'CLEAR', 'AUTO_CLEAR'", sql);
            // Permissions in the REPORTING group; CLEAR sensitive.
            Assert.Contains("'REPORTS.AUDIT.MARK'", sql);
            Assert.Contains("'REPORTS.AUDIT.CLEAR'", sql);
            Assert.Contains("'REPORTING','AUDIT','MARK'", sql);
            Assert.Contains("'REPORTING','AUDIT','CLEAR'", sql);
            Assert.Contains("التقارير - تدقيق ومراجعة الأسطر", sql);
            Assert.Contains("التقارير - إلغاء تدقيق الأسطر", sql);
            // Accountant template may mark; administrator gets both.
            Assert.Contains("SYS_ACCOUNTANT", sql);
            Assert.Contains("ROLE_ADMINISTRATOR", sql);
            // Auto-clear triggers on documents, journal and lines.
            foreach (var trigger in new[]
            {
                "trg_rpt_audit_sales_doc_upd",
                "trg_rpt_audit_purchase_doc_upd",
                "trg_rpt_audit_journal_upd",
                "trg_rpt_audit_sales_line_ins",
                "trg_rpt_audit_sales_line_upd",
                "trg_rpt_audit_sales_line_del",
                "trg_rpt_audit_purchase_line_ins",
                "trg_rpt_audit_purchase_line_upd",
                "trg_rpt_audit_purchase_line_del",
                "trg_rpt_audit_journal_line_ins",
                "trg_rpt_audit_journal_line_upd",
                "trg_rpt_audit_journal_line_del",
            })
                Assert.Contains(trigger, sql);
            Assert.Contains("'AUTO_CLEAR'", sql);
            // A payment (paid_amount only) must not clear the mark:
            // paid_amount is never a trigger content column.
            Assert.DoesNotContain("paid_amount IS NOT", sql);
            Assert.DoesNotContain("paid_amount IS DISTINCT FROM", sql);
        }
        // PostgreSQL carries the plpgsql clear helper + functions.
        var pg = Migration219("postgresql");
        Assert.Contains("shoutech_rpt_audit_clear", pg);
        Assert.Contains("LANGUAGE plpgsql", pg);
    }

    [Fact]
    public void Migration219_Sqlite_PaymentKeepsMark_EditsClearIt()
    {
        using var connection = new SqliteConnection("Data Source=:memory:");
        connection.Open();
        void Exec(string sql)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }
        long Scalar(string sql)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar());
        }

        Exec("""
            CREATE TABLE permissions(permission_id INTEGER PRIMARY KEY AUTOINCREMENT,
                permission_code TEXT UNIQUE, permission_name TEXT, group_code TEXT,
                feature_code TEXT, operation_code TEXT, name_ar TEXT, name_en TEXT,
                description TEXT, display_order INTEGER, is_sensitive INTEGER,
                is_active INTEGER DEFAULT 1);
            CREATE TABLE roles(role_id INTEGER PRIMARY KEY, role_code TEXT,
                is_active INTEGER DEFAULT 1);
            CREATE TABLE role_permissions(role_id INTEGER, permission_id INTEGER,
                PRIMARY KEY(role_id, permission_id));
            CREATE TABLE permission_templates(template_id INTEGER PRIMARY KEY,
                company_id TEXT, template_code TEXT);
            CREATE TABLE permission_template_grants(template_id INTEGER,
                permission_id INTEGER, PRIMARY KEY(template_id, permission_id));
            INSERT INTO roles VALUES(1,'ROLE_ADMINISTRATOR',1);
            INSERT INTO permission_templates VALUES(1,NULL,'SYS_ACCOUNTANT');
            CREATE TABLE sales_documents(doc_id INTEGER PRIMARY KEY, company_id TEXT,
                doc_kind TEXT, doc_no TEXT, doc_date TEXT, party_id INTEGER,
                warehouse_id INTEGER, currency_code TEXT, grand_total NUMERIC,
                subtotal NUMERIC, discount_amount NUMERIC, tax_amount NUMERIC,
                paid_amount NUMERIC DEFAULT 0, notes TEXT, status TEXT,
                is_deleted INTEGER DEFAULT 0);
            CREATE TABLE purchase_documents(doc_id INTEGER PRIMARY KEY, company_id TEXT,
                doc_kind TEXT, doc_no TEXT, doc_date TEXT, party_id INTEGER,
                warehouse_id INTEGER, currency_code TEXT, grand_total NUMERIC,
                subtotal NUMERIC, discount_amount NUMERIC, tax_amount NUMERIC,
                paid_amount NUMERIC DEFAULT 0, notes TEXT, status TEXT,
                is_deleted INTEGER DEFAULT 0);
            CREATE TABLE sales_document_lines(line_id INTEGER PRIMARY KEY,
                doc_id INTEGER, qty NUMERIC);
            CREATE TABLE purchase_document_lines(line_id INTEGER PRIMARY KEY,
                doc_id INTEGER, qty NUMERIC);
            CREATE TABLE journal_entries(journal_entry_id TEXT PRIMARY KEY,
                company_id TEXT, entry_date TEXT, description TEXT,
                status INTEGER, document_number TEXT);
            CREATE TABLE journal_entry_lines(journal_entry_line_id INTEGER PRIMARY KEY,
                journal_entry_id TEXT, debit NUMERIC);
            INSERT INTO sales_documents VALUES(10,'C1','SAL','S-1','2026-12-01',
                5,1,'SAR',100,100,0,0,0,'','Posted',0);
            INSERT INTO journal_entries VALUES('j1','C1','2026-12-01','x',1,'JV-7');
            """);
        Exec(Migration219("sqlite"));

        // Seeded permissions and grants.
        Assert.Equal(2, Scalar(
            "SELECT COUNT(*) FROM permissions WHERE permission_code " +
            "IN ('REPORTS.AUDIT.MARK','REPORTS.AUDIT.CLEAR') " +
            "AND group_code='REPORTING'"));
        Assert.Equal(1, Scalar(
            "SELECT is_sensitive FROM permissions " +
            "WHERE permission_code='REPORTS.AUDIT.CLEAR'"));
        Assert.Equal(2, Scalar("SELECT COUNT(*) FROM role_permissions"));
        Assert.Equal(1, Scalar(
            "SELECT COUNT(*) FROM permission_template_grants g " +
            "JOIN permissions p ON p.permission_id=g.permission_id " +
            "WHERE p.permission_code='REPORTS.AUDIT.MARK'"));

        Exec("""
            INSERT INTO report_row_audits VALUES
                ('C1','SAL',10,'S-1','aud','Auditor','2026-12-30T00:00:00.000Z'),
                ('C1','JV',0,'JV-7','aud','Auditor','2026-12-30T00:00:00.000Z'),
                ('C1','VCH-RCV',0,'JV-7','aud','Auditor','2026-12-30T00:00:00.000Z');
            """);

        // Payment only: mark survives, no event.
        Exec("UPDATE sales_documents SET paid_amount=50 WHERE doc_id=10");
        Assert.Equal(3, Scalar("SELECT COUNT(*) FROM report_row_audits"));
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM report_row_audit_events"));

        // Content edit: sales mark auto-clears with an event.
        Exec("UPDATE sales_documents SET notes='changed' WHERE doc_id=10");
        Assert.Equal(2, Scalar("SELECT COUNT(*) FROM report_row_audits"));
        Assert.Equal(1, Scalar(
            "SELECT COUNT(*) FROM report_row_audit_events " +
            "WHERE action='AUTO_CLEAR' AND source_kind='SAL'"));

        // Line insert clears a fresh mark on the same document.
        Exec("""
            INSERT INTO report_row_audits VALUES
                ('C1','SAL',10,'S-1','aud','Auditor','2026-12-30T00:00:00.000Z');
            INSERT INTO sales_document_lines VALUES(1,10,2);
            """);
        Assert.Equal(2, Scalar("SELECT COUNT(*) FROM report_row_audits"));

        // Journal edit clears JV and voucher marks on its number.
        Exec("UPDATE journal_entries SET description='y' WHERE journal_entry_id='j1'");
        Assert.Equal(0, Scalar("SELECT COUNT(*) FROM report_row_audits"));
        Assert.Equal(2, Scalar(
            "SELECT COUNT(*) FROM report_row_audit_events " +
            "WHERE action='AUTO_CLEAR' AND source_doc_no='JV-7'"));
    }

    [Fact]
    public void IdentityOf_ExplicitSourceAndNormalization()
    {
        var explicitRow = new Dictionary<string, object?>
        {
            ["_DocKind"] = "SAL", ["_DocId"] = 10L, ["_DocNo"] = "S-1",
            ["DocNo"] = "JV-99",
        };
        Assert.Equal(new RowAuditIdentity("SAL", 10, "S-1"),
            RptAudit.IdentityOf(explicitRow));

        var displayRow = new Dictionary<string, object?>
        {
            ["DocKind"] = "SalesInvoice", ["DocumentNo"] = "S-2",
        };
        Assert.Equal(new RowAuditIdentity("SAL", 0, "S-2"),
            RptAudit.IdentityOf(displayRow));

        var moveRow = new Dictionary<string, object?>
        {
            ["MoveTypeCode"] = "ENT", ["DocId"] = "7", ["DocNo"] = "E-1",
        };
        Assert.Equal(new RowAuditIdentity("ENT", 7, "E-1"),
            RptAudit.IdentityOf(moveRow));
    }

    [Fact]
    public void IdentityOf_AggregatesAndMissingIdentityAreNull()
    {
        Assert.Null(RptAudit.IdentityOf(new Dictionary<string, object?>
        {
            ["ItemName"] = "Widget", ["Total"] = 100m,
        }));
        // Kind without doc id and doc no: nothing to key on.
        Assert.Null(RptAudit.IdentityOf(new Dictionary<string, object?>
        {
            ["DocKind"] = "SAL", ["Total"] = 100m,
        }));
        Assert.Null(RptAudit.IdentityOf(
            new Dictionary<string, object?>()));
    }

    [Fact]
    public void IdentityOf_JournalNumberAloneIsJournalVoucher()
    {
        Assert.Equal(new RowAuditIdentity("JV", 0, "JV-7"),
            RptAudit.IdentityOf(new Dictionary<string, object?>
            {
                ["JournalNo"] = "JV-7", ["Debit"] = 50m,
            }));
        // RCV carrying its journal number is the receipt voucher,
        // keyed on the journal number, not the source doc no.
        Assert.Equal(new RowAuditIdentity("VCH-RCV", 0, "RCV-3"),
            RptAudit.IdentityOf(new Dictionary<string, object?>
            {
                ["_DocKind"] = "RCV", ["_DocNo"] = "P-9",
                ["JournalNo"] = "RCV-3",
            }));
        Assert.Equal(new RowAuditIdentity("VCH-PAY", 0, "PAY-4"),
            RptAudit.IdentityOf(new Dictionary<string, object?>
            {
                ["SourceKind"] = "PAY", ["VoucherNo"] = "PAY-4",
            }));
    }

    [Fact]
    public void PermissionAndEventConstants()
    {
        Assert.Equal("REPORTS.AUDIT.MARK", PermCat.Reporting.AuditMark);
        Assert.Equal("REPORTS.AUDIT.CLEAR", PermCat.Reporting.AuditClear);
        Assert.Equal("REPORT_ROW_AUDIT_MARK",
            SecurityAuditLog.ReportRowAuditMark);
        Assert.Equal("REPORT_ROW_AUDIT_CLEAR",
            SecurityAuditLog.ReportRowAuditClear);
        Assert.Equal("SAL|10|S-1", RptAudit.Key("sal", 10, " S-1 "));
        Assert.Equal(
            RptAudit.Key("JV", 0, "JV-7"),
            RptAudit.Key(new RowAuditIdentity("JV", 0, "JV-7")));
    }
}
