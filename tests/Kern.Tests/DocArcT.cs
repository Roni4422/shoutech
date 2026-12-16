using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.Domain;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Document archiving, retention policy and legal hold (migration
/// 170): archive state for invoices/vouchers/journals, hold blocks
/// purge and binning, retention floor blocks purge until reached,
/// eligibility lists and the archive sweep consume the policy, and
/// every transition lands in the audit events. Schema mirrors
/// migration 170 on SQLite.
/// </summary>
public sealed class DocArcT : IDisposable
{
    private const string Co = "C1";
    private static readonly string[] Keys = { Co, "11111111-1111-1111-1111-111111111111" };
    private readonly string _path = Path.Combine(Path.GetTempPath(),
        "docarc-" + Guid.NewGuid().ToString("N") + ".db");

    public DocArcT()
    {
        Exec("""
            CREATE TABLE companies (
                company_id TEXT PRIMARY KEY, company_code TEXT NOT NULL);
            INSERT INTO companies VALUES ('11111111-1111-1111-1111-111111111111', 'C1');
            CREATE TABLE company_options (
                company_id TEXT PRIMARY KEY,
                doc_retention_days INTEGER NOT NULL DEFAULT 0,
                doc_archive_after_days INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE sales_documents (
                doc_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL,
                doc_kind TEXT NOT NULL DEFAULT 'SAL', doc_no TEXT NOT NULL,
                doc_date TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'Draft',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE purchase_documents (
                doc_id INTEGER PRIMARY KEY AUTOINCREMENT, company_id TEXT NOT NULL,
                doc_kind TEXT NOT NULL DEFAULT 'PUR', doc_no TEXT NOT NULL,
                doc_date TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'Draft',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE journal_entries (
                journal_entry_id TEXT PRIMARY KEY, company_id TEXT NOT NULL,
                entry_date TEXT NOT NULL, document_number TEXT,
                source_doc_type TEXT, status INTEGER NOT NULL DEFAULT 0,
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE doc_archive_state (
                archive_id TEXT NOT NULL PRIMARY KEY, company_id TEXT NOT NULL,
                subject_table TEXT NOT NULL
                    CHECK (subject_table IN ('sales_documents','purchase_documents','journal_entries','cheques','mfg_orders','mfg_job_cards','hr_employees','hr_payroll_runs','hr_final_settlements','fixed_assets','crm_leads','crm_opportunities','crm_activities','crm_campaigns','crm_service_requests')),
                subject_key TEXT NOT NULL, doc_kind TEXT NOT NULL DEFAULT '',
                doc_no TEXT NOT NULL DEFAULT '', doc_date TEXT,
                is_archived INTEGER NOT NULL DEFAULT 0, archived_at TEXT, archived_by TEXT,
                legal_hold INTEGER NOT NULL DEFAULT 0, hold_reason TEXT,
                hold_by TEXT, hold_at TEXT,
                created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP,
                updated_at TEXT, updated_by TEXT,
                UNIQUE (company_id, subject_table, subject_key));
            CREATE TABLE doc_archive_events (
                event_id TEXT NOT NULL PRIMARY KEY, company_id TEXT NOT NULL,
                subject_table TEXT NOT NULL
                    CHECK (subject_table IN ('sales_documents','purchase_documents','journal_entries','cheques','mfg_orders','mfg_job_cards','hr_employees','hr_payroll_runs','hr_final_settlements','fixed_assets','crm_leads','crm_opportunities','crm_activities','crm_campaigns','crm_service_requests')),
                subject_key TEXT NOT NULL, doc_kind TEXT NOT NULL DEFAULT '',
                doc_no TEXT NOT NULL DEFAULT '',
                action TEXT NOT NULL CHECK (action IN ('ARCHIVE','UNARCHIVE','HOLD','RELEASE')),
                actor TEXT NOT NULL DEFAULT '', reason TEXT,
                created_at TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP);
            CREATE TABLE purchase_document_attachments (
                attachment_id TEXT PRIMARY KEY, company_id TEXT NOT NULL,
                document_id INTEGER NOT NULL, storage_key TEXT NOT NULL,
                original_name TEXT NOT NULL, media_type TEXT NOT NULL,
                byte_length INTEGER NOT NULL, sha256 TEXT NOT NULL,
                uploaded_by TEXT NOT NULL, uploaded_at TEXT NOT NULL,
                is_deleted INTEGER NOT NULL DEFAULT 0,
                deleted_by TEXT, deleted_at TEXT,
                owner_kind TEXT, owner_ref TEXT);
            INSERT INTO sales_documents (company_id, doc_kind, doc_no, doc_date, status) VALUES
                ('C1', 'SAL', 'SAL-OLD', '2020-01-15', 'Posted'),
                ('C1', 'SAL', 'SAL-NEW', '2026-12-01', 'Posted'),
                ('C1', 'SAL', 'SAL-DRAFT', '2020-01-15', 'Draft'),
                ('C2', 'SAL', 'SAL-OTHER', '2020-01-15', 'Posted');
            INSERT INTO purchase_documents (company_id, doc_kind, doc_no, doc_date, status, is_deleted) VALUES
                ('C1', 'PUR', 'PUR-BIN', '2020-02-01', 'Posted', 1),
                ('C1', 'PUR', 'PUR-BIN-NEW', '2026-12-01', 'Posted', 1);
            CREATE TABLE cheques (
                id TEXT PRIMARY KEY, company_id TEXT NOT NULL, direction TEXT NOT NULL,
                cheque_no TEXT NOT NULL, issue_date TEXT, due_date TEXT,
                status TEXT NOT NULL DEFAULT 'Issued', is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE mfg_orders (
                id TEXT PRIMARY KEY, company_id TEXT NOT NULL, doc_no INTEGER NOT NULL,
                doc_date TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'Posted',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE mfg_job_cards (
                id TEXT PRIMARY KEY, company_id TEXT NOT NULL, step_no INTEGER NOT NULL,
                started_at TEXT, created_at TEXT, status TEXT NOT NULL DEFAULT 'Completed',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE hr_employees (
                id TEXT PRIMARY KEY, company_id TEXT NOT NULL, employee_code TEXT NOT NULL,
                hire_date TEXT, created_at TEXT, status TEXT NOT NULL DEFAULT 'Active',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE hr_payroll_runs (
                id TEXT PRIMARY KEY, company_id TEXT NOT NULL, run_no TEXT NOT NULL,
                period_to TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'Posted',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE hr_final_settlements (
                id TEXT PRIMARY KEY, company_id TEXT NOT NULL, settlement_no TEXT NOT NULL,
                termination_date TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'Posted',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE fixed_assets (
                asset_id TEXT PRIMARY KEY, company_id TEXT NOT NULL, asset_code TEXT NOT NULL,
                purchase_date TEXT NOT NULL, status TEXT NOT NULL DEFAULT 'Active',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE crm_leads (
                lead_id TEXT PRIMARY KEY, company_id TEXT NOT NULL, lead_name TEXT NOT NULL,
                created_at TEXT, status TEXT NOT NULL DEFAULT 'New',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE crm_opportunities (
                opp_id TEXT PRIMARY KEY, company_id TEXT NOT NULL, title TEXT NOT NULL,
                expected_close_date TEXT, created_at TEXT,
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE crm_activities (
                activity_id TEXT PRIMARY KEY, company_id TEXT NOT NULL, subject TEXT NOT NULL,
                due_at TEXT, created_at TEXT, status TEXT NOT NULL DEFAULT 'Planned',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE crm_campaigns (
                campaign_id TEXT PRIMARY KEY, company_id TEXT NOT NULL, name TEXT NOT NULL,
                start_date TEXT, created_at TEXT, status TEXT NOT NULL DEFAULT 'Active',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE crm_service_requests (
                request_id TEXT PRIMARY KEY, company_id TEXT NOT NULL, request_no TEXT NOT NULL,
                opened_date TEXT, created_at TEXT, status TEXT NOT NULL DEFAULT 'Open',
                is_deleted INTEGER NOT NULL DEFAULT 0);
            INSERT INTO cheques VALUES ('chq-1','C1','IN','CHQ-100','2026-01-05','2026-02-05','Issued',0);
            INSERT INTO mfg_orders VALUES ('mfg-1','C1',7,'2026-01-06','Posted',0);
            INSERT INTO mfg_job_cards VALUES ('job-1','C1',1,'2026-01-07','2026-01-06','Completed',0);
            INSERT INTO hr_employees VALUES ('emp-1','C1','E-1','2020-01-01','2020-01-01','Active',0);
            INSERT INTO hr_payroll_runs VALUES ('pay-1','C1','PAY-2026-01','2026-01-31','Posted',0);
            INSERT INTO hr_final_settlements VALUES ('eos-1','C1','EOS-1','2026-01-31','Posted',0);
            INSERT INTO fixed_assets VALUES ('ast-1','C1','AST-1','2024-05-01','Active',0);
            INSERT INTO crm_leads VALUES ('lead-1','C1','Lead One','2026-01-01','New',0);
            INSERT INTO crm_opportunities VALUES ('opp-1','C1','Big deal','2026-03-01','2026-01-01',0);
            INSERT INTO crm_activities VALUES ('act-1','C1','Call','2026-01-10','2026-01-01','Planned',0);
            INSERT INTO crm_campaigns VALUES ('cmp-1','C1','Launch','2026-01-01','2026-01-01','Active',0);
            INSERT INTO crm_service_requests VALUES ('svc-1','C1','SVC-1','2026-01-08','2026-01-08','Open',0);
            INSERT INTO journal_entries VALUES
                ('22222222-2222-2222-2222-222222222222',
                 '11111111-1111-1111-1111-111111111111', '2020-03-01', 'JV-1', 'JRN', 1, 0),
                ('33333333-3333-3333-3333-333333333333',
                 '11111111-1111-1111-1111-111111111111', '2026-12-01', 'JV-2', 'CSH', 0, 1);
            """);
    }

    public void Dispose()
    {
        try { File.Delete(_path); } catch { /* temp cleanup */ }
    }

    [Fact]
    public async Task Archive_PostedOnly_StateAndAuditTrail()
    {
        var state = await Tx((c, tx) => DocArchive.ArchiveAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.SalesTable, "1", "tester"));
        Assert.True(state.IsArchived);
        Assert.Equal("SAL-OLD", state.DocNo);
        Assert.Equal("tester", state.ArchivedBy);
        Assert.False(state.LegalHold);

        var again = await Assert.ThrowsAsync<AppError>(() =>
            Tx((c, tx) => DocArchive.ArchiveAsync(c, tx, "SQLite", Co, Keys,
                DocArchive.SalesTable, "1", "tester")));
        Assert.Equal(ErrorCodes.ArchiveStateConflict, again.Code);

        // Drafts and other companies' documents cannot be archived.
        var draft = await Assert.ThrowsAsync<AppError>(() =>
            Tx((c, tx) => DocArchive.ArchiveAsync(c, tx, "SQLite", Co, Keys,
                DocArchive.SalesTable, "3", "tester")));
        Assert.Equal(ErrorCodes.ArchiveStateConflict, draft.Code);
        var other = await Assert.ThrowsAsync<AppError>(() =>
            Tx((c, tx) => DocArchive.ArchiveAsync(c, tx, "SQLite", Co, Keys,
                DocArchive.SalesTable, "4", "tester")));
        Assert.Equal(ErrorCodes.ArchiveSubjectNotFound, other.Code);

        // Archived records must be unarchived before binning.
        var bin = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => DocArchive.GuardBinAsync(c, tx, "SQLite", Co,
                DocArchive.SalesTable, "1")));
        Assert.Equal(ErrorCodes.ArchiveStateConflict, bin.Code);

        var unarchived = await Tx((c, tx) => DocArchive.UnarchiveAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.SalesTable, "1", "tester"));
        Assert.False(unarchived.IsArchived);

        var events = await Tx((c, tx) => DocArchive.ListEventsAsync(c, tx, "SQLite", Co,
            DocArchive.SalesTable, "1"));
        Assert.Equal(2, events.Count);
        Assert.Equal(DocArchive.ActionArchive, events[0].Action);
        Assert.Equal(DocArchive.ActionUnarchive, events[1].Action);

        // Journals (vouchers) archive through the same registry.
        var journal = await Tx((c, tx) => DocArchive.ArchiveAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.JournalTable, "22222222-2222-2222-2222-222222222222", "tester"));
        Assert.True(journal.IsArchived);
        Assert.Equal("JV-1", journal.DocNo);
    }

    [Fact]
    public async Task LegalHold_BlocksPurgeAndBin_UntilReleased()
    {
        var noReason = await Assert.ThrowsAsync<AppError>(() =>
            Tx((c, tx) => DocArchive.PlaceHoldAsync(c, tx, "SQLite", Co, Keys,
                DocArchive.PurchaseTable, "1", "legal", "  ")));
        Assert.Equal(ErrorCodes.LegalHoldReasonRequired, noReason.Code);

        // Hold on an already binned purchase invoice.
        var held = await Tx((c, tx) => DocArchive.PlaceHoldAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.PurchaseTable, "1", "legal", "Case 2026/114"));
        Assert.True(held.LegalHold);
        Assert.Equal("Case 2026/114", held.HoldReason);

        var purge = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => DocArchive.GuardPurgeAsync(c, tx, "SQLite", Co, Keys,
                DocArchive.PurchaseTable, "1", DocArchive.Policy.Off,
                new DateOnly(2026, 12, 11))));
        Assert.Equal(ErrorCodes.LegalHoldBlocksPurge, purge.Code);

        var bin = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => DocArchive.GuardBinAsync(c, tx, "SQLite", Co,
                DocArchive.PurchaseTable, "1")));
        Assert.Equal(ErrorCodes.LegalHoldBlocksPurge, bin.Code);

        // Held records never appear as purge-eligible.
        var eligible = await Tx((c, tx) => DocArchive.ListPurgeEligibleAsync(
            c, tx, "SQLite", Co, Keys, DocArchive.Policy.Off, new DateOnly(2026, 12, 11)));
        Assert.DoesNotContain(eligible, e => e.DocNo == "PUR-BIN");
        Assert.Contains(eligible, e => e.DocNo == "PUR-BIN-NEW");

        var released = await Tx((c, tx) => DocArchive.ReleaseHoldAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.PurchaseTable, "1", "legal", "Case closed"));
        Assert.False(released.LegalHold);
        Assert.Null(released.HoldReason);

        await TxRun((c, tx) => DocArchive.GuardPurgeAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.PurchaseTable, "1", DocArchive.Policy.Off, new DateOnly(2026, 12, 11)));

        var events = await Tx((c, tx) => DocArchive.ListEventsAsync(c, tx, "SQLite", Co,
            DocArchive.PurchaseTable, "1"));
        Assert.Equal(2, events.Count);
        Assert.Equal(DocArchive.ActionHold, events[0].Action);
        Assert.Equal(DocArchive.ActionRelease, events[1].Action);
    }

    [Fact]
    public async Task RetentionFloor_BlocksPurgeUntilReached_AndPolicyLoads()
    {
        Exec("INSERT INTO company_options VALUES ('C1', 365, 30)");
        var policy = await Tx((c, tx) => DocArchive.LoadPolicyAsync(c, tx, "SQLite", Co));
        Assert.Equal(365, policy.RetentionDays);
        Assert.Equal(30, policy.ArchiveAfterDays);

        // Recent binned invoice, never archived: the floor reads the
        // subject's own date and blocks purge.
        var blocked = await Assert.ThrowsAsync<AppError>(() =>
            TxRun((c, tx) => DocArchive.GuardPurgeAsync(c, tx, "SQLite", Co, Keys,
                DocArchive.PurchaseTable, "2", policy, new DateOnly(2026, 12, 11))));
        Assert.Equal(ErrorCodes.RetentionNotReached, blocked.Code);

        // Old binned invoice passes; recent one is not purge-eligible.
        await TxRun((c, tx) => DocArchive.GuardPurgeAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.PurchaseTable, "1", policy, new DateOnly(2026, 12, 11)));
        var eligible = await Tx((c, tx) => DocArchive.ListPurgeEligibleAsync(
            c, tx, "SQLite", Co, Keys, policy, new DateOnly(2026, 12, 11)));
        Assert.Contains(eligible, e => e.DocNo == "PUR-BIN");
        Assert.DoesNotContain(eligible, e => e.DocNo == "PUR-BIN-NEW");
        // Recent draft binned journal is held back by the same floor.
        Assert.DoesNotContain(eligible, e => e.DocNo == "JV-2");
    }

    [Fact]
    public async Task ArchiveSweep_ConsumesPolicy_AndIsIdempotent()
    {
        var policy = new DocArchive.Policy(RetentionDays: 0, ArchiveAfterDays: 30);
        var eligible = await Tx((c, tx) => DocArchive.ListArchiveEligibleAsync(
            c, tx, "SQLite", Co, Keys, policy, new DateOnly(2026, 12, 11)));
        Assert.Contains(eligible, e => e.DocNo == "SAL-OLD");
        Assert.Contains(eligible, e => e.DocNo == "JV-1");
        Assert.DoesNotContain(eligible, e => e.DocNo == "SAL-NEW");
        Assert.DoesNotContain(eligible, e => e.DocNo == "SAL-DRAFT");
        Assert.DoesNotContain(eligible, e => e.DocNo == "SAL-OTHER");

        var archived = await Tx((c, tx) => DocArchive.ArchiveEligibleAsync(
            c, tx, "SQLite", Co, Keys, policy, new DateOnly(2026, 12, 11), "sweep"));
        Assert.Equal(2, archived);

        var listed = await Tx((c, tx) => DocArchive.ListStatesAsync(
            c, tx, "SQLite", Co, archivedOnly: true));
        Assert.Equal(2, listed.Count);

        // Second sweep archives nothing new; policy off archives nothing.
        Assert.Equal(0, await Tx((c, tx) => DocArchive.ArchiveEligibleAsync(
            c, tx, "SQLite", Co, Keys, policy, new DateOnly(2026, 12, 11), "sweep")));
        Assert.Equal(0, await Tx((c, tx) => DocArchive.ArchiveEligibleAsync(
            c, tx, "SQLite", Co, Keys, DocArchive.Policy.Off,
            new DateOnly(2026, 12, 11), "sweep")));
    }

    [Fact]
    public async Task AttachmentDelete_BlockedWhileOwnerHeld()
    {
        var company = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var attachment = Guid.Parse("44444444-4444-4444-4444-444444444444");
        Exec($"""
            INSERT INTO purchase_document_attachments VALUES
                ('{attachment:D}', '{company:D}', 1, 'k1', 'scan.pdf',
                 'application/pdf', 10, 'abc', 'tester', '2026-01-01', 0,
                 NULL, NULL, 'PURDOC', '1');
            """);
        await Tx((c, tx) => DocArchive.PlaceHoldAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.PurchaseTable, "1", "legal", "Audit 2026"));

        var repo = new PurchaseDocumentAttachmentRepository(
            "SQLite", $"Data Source={_path}");
        var blocked = await Assert.ThrowsAsync<AppError>(() =>
            repo.SoftDeleteAsync(company, attachment, "tester"));
        Assert.Equal(ErrorCodes.LegalHoldBlocksPurge, blocked.Code);

        await Tx((c, tx) => DocArchive.ReleaseHoldAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.PurchaseTable, "1", "legal"));
        await repo.SoftDeleteAsync(company, attachment, "tester");
        Assert.Null(await repo.FindAsync(company, attachment));
    }

    [Fact]
    public async Task LegalHold_ExpandsToChequesMfgHrAssetsCrm_GuardsAndAttachment()
    {
        var subjects = new (string Table, string Key, string No)[]
        {
            (DocArchive.ChequesTable, "chq-1", "CHQ-100"),
            (DocArchive.MfgOrdersTable, "mfg-1", "7"),
            (DocArchive.MfgJobCardsTable, "job-1", "1"),
            (DocArchive.HrEmployeesTable, "emp-1", "E-1"),
            (DocArchive.HrPayrollRunsTable, "pay-1", "PAY-2026-01"),
            (DocArchive.HrSettlementsTable, "eos-1", "EOS-1"),
            (DocArchive.FixedAssetsTable, "ast-1", "AST-1"),
            (DocArchive.CrmLeadsTable, "lead-1", "Lead One"),
            (DocArchive.CrmOpportunitiesTable, "opp-1", "Big deal"),
            (DocArchive.CrmActivitiesTable, "act-1", "Call"),
            (DocArchive.CrmCampaignsTable, "cmp-1", "Launch"),
            (DocArchive.CrmServiceRequestsTable, "svc-1", "SVC-1"),
        };
        foreach (var (table, key, no) in subjects)
        {
            Assert.True(DocArchive.IsSubject(table));
            var held = await Tx((c, tx) => DocArchive.PlaceHoldAsync(c, tx, "SQLite", Co, Keys,
                table, key, "legal", "Case 2026/200"));
            Assert.True(held.LegalHold);
            Assert.Equal(no, held.DocNo);
            // Mutation, bin and purge are all refused while held.
            var mutation = await Assert.ThrowsAsync<AppError>(() =>
                TxRun((c, tx) =>
                {
                    DocArchive.GuardMutation(c, tx, "SQLite", Co, table, key);
                    return Task.CompletedTask;
                }));
            Assert.Equal(ErrorCodes.LegalHoldBlocksMutation, mutation.Code);
            var bin = await Assert.ThrowsAsync<AppError>(() =>
                TxRun((c, tx) => DocArchive.GuardBinAsync(c, tx, "SQLite", Co, table, key)));
            Assert.Equal(ErrorCodes.LegalHoldBlocksPurge, bin.Code);
            var purge = await Assert.ThrowsAsync<AppError>(() =>
                TxRun((c, tx) => DocArchive.GuardPurgeAsync(c, tx, "SQLite", Co, Keys,
                    table, key, DocArchive.Policy.Off, new DateOnly(2026, 12, 11))));
            Assert.Equal(ErrorCodes.LegalHoldBlocksPurge, purge.Code);
            await Tx((c, tx) => DocArchive.ReleaseHoldAsync(c, tx, "SQLite", Co, Keys,
                table, key, "legal", "Released"));
            await TxRun((c, tx) =>
            {
                DocArchive.GuardMutation(c, tx, "SQLite", Co, table, key);
                return Task.CompletedTask;
            });
        }

        // Attachment of a held cheque cannot be deleted either.
        var company = Guid.Parse("11111111-1111-1111-1111-111111111111");
        var attachment = Guid.Parse("55555555-5555-5555-5555-555555555555");
        Exec($"""
            INSERT INTO purchase_document_attachments VALUES
                ('{attachment:D}', '{company:D}', 0, 'k2', 'cheque.pdf',
                 'application/pdf', 10, 'def', 'tester', '2026-01-01', 0,
                 NULL, NULL, 'CHEQUE', 'chq-1');
            """);
        await Tx((c, tx) => DocArchive.PlaceHoldAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.ChequesTable, "chq-1", "legal", "Audit 2026"));
        var repo = new PurchaseDocumentAttachmentRepository("SQLite", $"Data Source={_path}");
        Assert.True(await repo.OwnerExistsAsync(company, "CHEQUE", "chq-1"));
        var blocked = await Assert.ThrowsAsync<AppError>(() =>
            repo.SoftDeleteAsync(company, attachment, "tester"));
        Assert.Equal(ErrorCodes.LegalHoldBlocksPurge, blocked.Code);
        await Tx((c, tx) => DocArchive.ReleaseHoldAsync(c, tx, "SQLite", Co, Keys,
            DocArchive.ChequesTable, "chq-1", "legal"));
        await repo.SoftDeleteAsync(company, attachment, "tester");
        Assert.Null(await repo.FindAsync(company, attachment));
    }

    private async Task<T> Tx<T>(Func<SqliteConnection, SqliteTransaction, Task<T>> work)
    {
        await using var connection = new SqliteConnection($"Data Source={_path}");
        await connection.OpenAsync();
        await using var tx = (SqliteTransaction)await connection.BeginTransactionAsync();
        try
        {
            var result = await work(connection, tx);
            await tx.CommitAsync();
            return result;
        }
        catch
        {
            await tx.RollbackAsync();
            throw;
        }
    }

    private Task TxRun(Func<SqliteConnection, SqliteTransaction, Task> work)
        => Tx(async (c, tx) => { await work(c, tx); return true; });

    private void Exec(string sql)
    {
        using var connection = new SqliteConnection($"Data Source={_path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
