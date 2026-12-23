using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// P1 bank/cheque integrity (cycles audit backlog): atomic cheque
/// bounce (status + GL reversal/clawback + fees + audit in ONE
/// transaction), collected-cheque bounce as bank clawback, bank
/// match stealing refused, closed statement immutable with a
/// permissioned/audited reopen, service-layer permissions, and
/// audit rows for cheque/bank transitions. Real migrated SQLite
/// (incl. migration 178) with the real services/repositories.
/// </summary>
public class P1BankChequeTests
{
    private const string Actor = "p1-test";
    private const string CompanyCode = "P1B";
    private const string Portfolio = "1101";
    private const string Bank = "1102";
    private const string Party = "4101";

    [Fact]
    public async Task CollectedCheque_Bounce_ClawsBackBank_AndReinstatesParty()
    {
        using var db = await SeededAsync();
        var service = db.Cheques();
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { NewCheque("8001", 500m) }, Portfolio, Actor, new DateOnly(2026, 11, 17));
        await service.DepositAsync(CompanyCode, ids[0], Bank, new DateOnly(2026, 11, 18), Actor, transitionAuthorized: true);
        await service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 19), Actor, transitionAuthorized: true);
        Assert.Equal(500m, db.AccountNetDebit(Bank));
        Assert.Equal(0m, db.AccountNetDebit(Portfolio));
        Assert.Equal(-500m, db.AccountNetDebit(Party));

        // Service-layer permission: unauthorized bounce is refused.
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            service.BounceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 25), "Returned", 20m, Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        Assert.Equal(ChequeStatuses.Cleared, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);

        // Bounce before clearance date is refused whole.
        var early = await Assert.ThrowsAsync<AppError>(() =>
            service.BounceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 18), "Returned", 0m, Actor, bounceAuthorized: true));
        Assert.Equal(ErrorCodes.ChequeBounceInvalid, early.Code);

        await service.BounceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 25),
            "Returned unpaid", 20m, Actor, bounceAuthorized: true);

        var bounced = await service.GetByIdAsync(CompanyCode, ids[0]);
        Assert.Equal(ChequeStatuses.Bounced, bounced!.Status);
        Assert.Equal(20m, bounced.FeesAmount);
        // Clawback Dr Party / Cr Bank 500 + fee Dr Party / Cr Bank 20:
        // bank -20, party +20 (receivable + fee owed), portfolio 0.
        Assert.Equal(-20m, db.AccountNetDebit(Bank));
        Assert.Equal(20m, db.AccountNetDebit(Party));
        Assert.Equal(0m, db.AccountNetDebit(Portfolio));
        // Issue and clear entries stay posted (they happened); the
        // clawback and fee are their own entries.
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-ISSUE'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-CLEAR'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-BOUNCE'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-FEE'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_BOUNCE'"));

        // A bounced cheque cannot bounce again.
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.BounceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 26), "Again", 0m, Actor, bounceAuthorized: true));
    }

    [Fact]
    public async Task ClearedCheque_ReverseClearance_InAndOut_ReclearAndBounceStillWork()
    {
        using var db = await SeededAsync();
        var service = db.Cheques();
        // IN: clear to the wrong bank date, reverse, clear again,
        // then bounce after collection — the bounce guard must see
        // exactly one live CHQ-CLEAR (the reversed one excluded).
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { NewCheque("8010", 500m) }, Portfolio, Actor, new DateOnly(2026, 11, 17));
        await service.DepositAsync(CompanyCode, ids[0], Bank, new DateOnly(2026, 11, 18), Actor, transitionAuthorized: true);
        await service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 19), Actor, transitionAuthorized: true);
        Assert.Equal(500m, db.AccountNetDebit(Bank));

        var denied = await Assert.ThrowsAsync<AppError>(() =>
            service.ReverseClearanceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 20), "Wrong bank", Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseClearanceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 20), " ", Actor, transitionAuthorized: true));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseClearanceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 18), "Too early", Actor, transitionAuthorized: true));

        await service.ReverseClearanceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 20),
            "Cleared to the wrong bank", Actor, transitionAuthorized: true);
        var deposited = await service.GetByIdAsync(CompanyCode, ids[0]);
        Assert.Equal(ChequeStatuses.Deposited, deposited!.Status);
        Assert.Null(deposited.ClearanceDate);
        Assert.Equal(0m, db.AccountNetDebit(Bank));
        Assert.Equal(500m, db.AccountNetDebit(Portfolio));
        Assert.Equal(-500m, db.AccountNetDebit(Party));
        // The reversal copies the CHQ-CLEAR source type (trace) and
        // posts; the ORIGINAL is marked Reversed (status 2). Live
        // clearance = posted non-reversal entry: none remains.
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-CLEAR' AND reversal_of_entry_id IS NULL"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 2 AND source_doc_type = 'CHQ-CLEAR' AND reversal_of_entry_id IS NULL"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE reversal_of_entry_id IS NOT NULL AND status = 1"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_CLEARANCE_REVERSED'"));

        await service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 21), Actor, transitionAuthorized: true);
        Assert.Equal(500m, db.AccountNetDebit(Bank));
        await service.BounceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 25),
            "Returned unpaid", 0m, Actor, bounceAuthorized: true);
        Assert.Equal(ChequeStatuses.Bounced, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);
        Assert.Equal(0m, db.AccountNetDebit(Bank));
        Assert.Equal(0m, db.AccountNetDebit(Party));

        // OUT: clear, reverse back to Issued, then cancel normally.
        var outgoing = NewCheque("8011", 400m);
        outgoing.Direction = ChequeDirections.Out;
        var outIds = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { outgoing }, Portfolio, Actor, new DateOnly(2026, 11, 17));
        await service.ClearAsync(CompanyCode, outIds[0], new DateOnly(2026, 11, 19), Actor, Bank, transitionAuthorized: true);
        Assert.Equal(-400m, db.AccountNetDebit(Bank));
        Assert.Equal(0m, db.AccountNetDebit(Portfolio));
        await service.ReverseClearanceAsync(CompanyCode, outIds[0], new DateOnly(2026, 11, 20),
            "Bank did not pay", Actor, transitionAuthorized: true);
        var issued = await service.GetByIdAsync(CompanyCode, outIds[0]);
        Assert.Equal(ChequeStatuses.Issued, issued!.Status);
        Assert.Null(issued.ClearanceDate);
        Assert.Equal(0m, db.AccountNetDebit(Bank));
        Assert.Equal(-400m, db.AccountNetDebit(Portfolio));
        await service.CancelOutgoingAsync(CompanyCode, outIds[0], Actor, "Stop payment",
            new DateOnly(2026, 11, 21), transitionAuthorized: true);
        Assert.Equal(ChequeStatuses.Cancelled, (await service.GetByIdAsync(CompanyCode, outIds[0]))!.Status);
        Assert.Equal(0m, db.AccountNetDebit(Portfolio));
    }

    [Fact]
    public async Task ClearedCheque_ReverseClearance_BankReconciledClearanceRefused()
    {
        using var db = await SeededAsync();
        var service = db.Cheques();
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { NewCheque("8012", 250m) }, Portfolio, Actor, new DateOnly(2026, 11, 17));
        await service.DepositAsync(CompanyCode, ids[0], Bank, new DateOnly(2026, 11, 18), Actor, transitionAuthorized: true);
        await service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 19), Actor, transitionAuthorized: true);
        // Match the clearance bank line in bank reconciliation.
        db.Exec($"""
            INSERT INTO bank_reconciliation_marks
                (id, company_id, journal_entry_id, journal_line_key, account_code, statement_date, cleared_amount, is_cleared, created_by)
            SELECT 'mark-8012', '{CompanyCode}', CAST(e.journal_entry_id AS TEXT),
                   CAST(l.journal_entry_line_id AS TEXT), '{Bank}', '2026-11-19', 250, 1, '{Actor}'
            FROM journal_entries e
            JOIN journal_entry_lines l ON l.journal_entry_id = e.journal_entry_id
            JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.account_code = '{Bank}'
            WHERE e.source_doc_type = 'CHQ-CLEAR' AND e.status = 1;
            """);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ReverseClearanceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 20),
                "Wrong bank", Actor, transitionAuthorized: true));
        Assert.Contains("bank reconciliation", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ChequeStatuses.Cleared, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);
        Assert.Equal(250m, db.AccountNetDebit(Bank));
    }

    [Fact]
    public async Task Bounce_FeePostingFails_RollsBackStatusAndReversal()
    {
        using var db = await SeededAsync();
        var service = db.Cheques();
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { NewCheque("8002", 300m) }, Portfolio, Actor, new DateOnly(2026, 11, 17));
        await service.DepositAsync(CompanyCode, ids[0], Bank, new DateOnly(2026, 11, 18), Actor, transitionAuthorized: true);
        // The fee leg credits the deposit bank; make it unpostable so
        // the fee entry fails AFTER the reversal inside the bounce
        // transaction. Atomicity: everything must roll back.
        db.Exec($"UPDATE chart_of_accounts SET is_postable = 0 WHERE account_code = '{Bank}'");

        await Assert.ThrowsAnyAsync<Exception>(() =>
            service.BounceAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 20), "Returned", 10m, Actor, bounceAuthorized: true));

        var cheque = await service.GetByIdAsync(CompanyCode, ids[0]);
        Assert.Equal(ChequeStatuses.Deposited, cheque!.Status);
        Assert.Equal(0m, cheque.FeesAmount);
        Assert.Null(cheque.BounceDate);
        // Issue entry still posted, no reversal, no fee, no audit row.
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-ISSUE'"));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE reversal_of_entry_id IS NOT NULL"));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'CHQ-FEE'"));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_BOUNCE'"));
        Assert.Equal(300m, db.AccountNetDebit(Portfolio));
    }

    [Fact]
    public async Task Clear_GlPostingFails_RollsBackStatusAndAudit()
    {
        using var db = await SeededAsync();
        var service = db.Cheques();
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { NewCheque("8003", 300m) }, Portfolio, Actor, new DateOnly(2026, 11, 17));
        await service.DepositAsync(CompanyCode, ids[0], Bank, new DateOnly(2026, 11, 18), Actor, transitionAuthorized: true);

        // Service-layer permission: unauthorized clear is refused.
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 19), Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        Assert.Equal(ChequeStatuses.Deposited, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);

        // The CHQ-CLEAR leg debits the deposit bank; make it
        // unpostable so the GL entry fails inside the clear
        // transaction. Atomicity: status, clearance date and audit
        // must roll back with it — no Cleared cheque without GL.
        db.Exec($"UPDATE chart_of_accounts SET is_postable = 0 WHERE account_code = '{Bank}'");
        await Assert.ThrowsAnyAsync<Exception>(() =>
            service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 19), Actor, transitionAuthorized: true));

        var cheque = await service.GetByIdAsync(CompanyCode, ids[0]);
        Assert.Equal(ChequeStatuses.Deposited, cheque!.Status);
        Assert.Null(cheque.ClearanceDate);
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'CHQ-CLEAR'"));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_CLEARED'"));
        Assert.Equal(300m, db.AccountNetDebit(Portfolio));
        Assert.Equal(0m, db.AccountNetDebit(Bank));

        // Retry once the bank is postable again: one entry, one audit.
        db.Exec($"UPDATE chart_of_accounts SET is_postable = 1 WHERE account_code = '{Bank}'");
        await service.ClearAsync(CompanyCode, ids[0], new DateOnly(2026, 11, 19), Actor, transitionAuthorized: true);
        Assert.Equal(ChequeStatuses.Cleared, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);
        Assert.Equal(300m, db.AccountNetDebit(Bank));
        Assert.Equal(0m, db.AccountNetDebit(Portfolio));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-CLEAR'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_CLEARED'"));
    }

    [Fact]
    public async Task Endorse_GlPostingFails_RollsBackStatusAndAudit()
    {
        using var db = await SeededAsync();
        var service = db.Cheques();
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { NewCheque("8004", 200m) }, Portfolio, Actor, new DateOnly(2026, 11, 17));

        // Service-layer permission: unauthorized endorse is refused.
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            service.EndorseAsync(CompanyCode, ids[0], Bank, new DateOnly(2026, 11, 19), Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);

        // Endorse to a nonexistent account: the CHQ-ENDORSE entry
        // fails inside the transaction, so the status and the
        // endorsed-to field roll back with it.
        await Assert.ThrowsAnyAsync<Exception>(() =>
            service.EndorseAsync(CompanyCode, ids[0], "9999", new DateOnly(2026, 11, 19), Actor, transitionAuthorized: true));

        var cheque = await service.GetByIdAsync(CompanyCode, ids[0]);
        Assert.Equal(ChequeStatuses.InPortfolio, cheque!.Status);
        Assert.Null(cheque.EndorsedToAccountCode);
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'CHQ-ENDORSE'"));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_ENDORSED'"));
        Assert.Equal(200m, db.AccountNetDebit(Portfolio));

        // Endorse to a real account: Dr Endorsed-To / Cr Portfolio,
        // status + GL + audit together.
        await service.EndorseAsync(CompanyCode, ids[0], Bank, new DateOnly(2026, 11, 19), Actor, transitionAuthorized: true);
        var endorsed = await service.GetByIdAsync(CompanyCode, ids[0]);
        Assert.Equal(ChequeStatuses.Endorsed, endorsed!.Status);
        Assert.Equal(Bank, endorsed.EndorsedToAccountCode);
        Assert.Equal(200m, db.AccountNetDebit(Bank));
        Assert.Equal(0m, db.AccountNetDebit(Portfolio));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-ENDORSE'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_ENDORSED'"));
    }

    [Fact]
    public async Task Cancel_ReversalFails_RollsBackStatusAndAudit_ThenOwnEntryCancelSucceeds()
    {
        using var db = await SeededAsync();
        var service = db.Cheques();
        var outgoing = NewCheque("8005", 400m);
        outgoing.Direction = ChequeDirections.Out;
        var ids = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { outgoing }, Portfolio, Actor, new DateOnly(2026, 11, 17));
        Assert.Equal(400m, db.AccountNetDebit(Party));
        Assert.Equal(-400m, db.AccountNetDebit(Portfolio));

        // Service-layer permission: unauthorized cancel is refused.
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            service.CancelOutgoingAsync(CompanyCode, ids[0], Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        Assert.Equal(ChequeStatuses.Issued, (await service.GetByIdAsync(CompanyCode, ids[0]))!.Status);

        // Reverse the issue entry behind the cheque's back: the
        // cancel's in-transaction reversal now fails, so the status
        // and stop-payment note must roll back with it.
        var issued = await service.GetByIdAsync(CompanyCode, ids[0]);
        // Settlement journals cannot be reversed directly (slice guard):
        // only the cheque lifecycle path reverses them.
        await Assert.ThrowsAnyAsync<Exception>(() =>
            db.Journal().ReverseAsync(issued!.JournalEntryId!.Value, Actor, "Manual reversal"));

        var cheque = await service.GetByIdAsync(CompanyCode, ids[0]);
        Assert.Equal(ChequeStatuses.Issued, cheque!.Status);
        Assert.Null(cheque.CancelReason);
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_CANCELLED'"));

        // A healthy outgoing cheque cancels atomically: its own
        // issue entry is reversed (no compensating CHQ-CANCEL entry),
        // balances unwind to zero, one audit row.
        var second = NewCheque("8006", 150m);
        second.Direction = ChequeDirections.Out;
        var secondIds = await service.SaveBatchAsync(CompanyCode,
            new List<Cheque> { second }, Portfolio, Actor, new DateOnly(2026, 11, 17));
        await service.CancelOutgoingAsync(CompanyCode, secondIds[0], Actor, "Stop payment",
            new DateOnly(2026, 11, 20), transitionAuthorized: true);

        var cancelled = await service.GetByIdAsync(CompanyCode, secondIds[0]);
        Assert.Equal(ChequeStatuses.Cancelled, cancelled!.Status);
        Assert.Equal("Stop payment", cancelled.CancelReason);
        // First cheque still issued (manual reversal blocked): 400 remains.
        Assert.Equal(400m, db.AccountNetDebit(Party));
        Assert.Equal(-400m, db.AccountNetDebit(Portfolio));
        Assert.Equal(0L, db.ScalarLong("SELECT COUNT(*) FROM journal_entries WHERE source_doc_type = 'CHQ-CANCEL'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_CANCELLED'"));
    }

    [Fact]
    public async Task Cancel_LegacySharedBatchEntry_CompensatesOnlyThatCheque()
    {
        using var db = await SeededAsync();
        var journal = db.Journal();
        var companyGuid = await db.ChequeRepo().ResolveCompanyGuidAsync(CompanyCode);
        // Simulate pre-Step-8 data: ONE posted entry shared by two
        // outgoing cheques (200 + 300 = Dr Party 500 / Cr Portfolio 500).
        var shared = await journal.PostDocumentAsync(new GlDocumentRequest(
            companyGuid, new DateOnly(2026, 11, 10), "Legacy cheque batch",
            "LEGACY-BATCH", "legacy-out-1", "LEGACY-OUT-1", "SAR", 1m,
            new[]
            {
                new GlLineRequest(Party, 500m, 0m),
                new GlLineRequest(Portfolio, 0m, 500m)
            }), Actor);
        var first = NewCheque("8007", 200m);
        var second = NewCheque("8008", 300m);
        foreach (var cheque in new[] { first, second })
        {
            cheque.Direction = ChequeDirections.Out;
            cheque.JournalEntryId = shared.JournalEntryId;
            cheque.PortfolioAccountCode = Portfolio;
            cheque.Status = ChequeStatuses.Issued;
        }
        await db.ChequeRepo().InsertBatchAsync(CompanyCode, new List<Cheque> { first, second }, Actor);

        var service = db.Cheques();
        await service.CancelOutgoingAsync(CompanyCode, first.Id, Actor, "Stop payment",
            new DateOnly(2026, 11, 20), transitionAuthorized: true);

        // The shared entry is STILL POSTED (never reversed for one
        // cheque — the sharing decision is re-read inside the cancel
        // transaction), a per-cheque CHQ-CANCEL compensation of
        // exactly 200 exists, and the sibling's 300 remains exact.
        Assert.Equal(ChequeStatuses.Cancelled, (await service.GetByIdAsync(CompanyCode, first.Id))!.Status);
        Assert.Equal(ChequeStatuses.Issued, (await service.GetByIdAsync(CompanyCode, second.Id))!.Status);
        Assert.Equal(0L, db.ScalarLong(
            $"SELECT COUNT(*) FROM journal_entries WHERE status = 2 AND journal_entry_id = '{shared.JournalEntryId:D}'"));
        Assert.Equal(1L, db.ScalarLong(
            "SELECT COUNT(*) FROM journal_entries WHERE status = 1 AND source_doc_type = 'CHQ-CANCEL'"));
        Assert.Equal(300m, db.AccountNetDebit(Party));
        Assert.Equal(-300m, db.AccountNetDebit(Portfolio));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'CHEQUE_CANCELLED'"));
    }

    [Fact]
    public async Task BankMatch_CannotStealAnotherStatementsMatch()
    {
        using var db = await SeededAsync();
        var ops = db.Operations();
        var book = await PostReceiptAsync(db, 600m);
        var (statementA, lineA) = await StatementWithLineAsync(ops, "STMT-A", 600m);
        var (statementB, lineB) = await StatementWithLineAsync(ops, "STMT-B", 600m);

        await ops.MatchBankLineAsync(CompanyCode, lineA, book, statementA.Id, Actor, executeAuthorized: true);

        // Stale book copy (IsCleared still false) must not steal.
        var steal = await Assert.ThrowsAsync<AppError>(() =>
            ops.MatchBankLineAsync(CompanyCode, lineB, book, statementB.Id, Actor, executeAuthorized: true));
        Assert.Equal(ErrorCodes.BookLineAlreadyMatched, steal.Code);

        // Bare mark / unmark cannot steal or break the statement match.
        var markSteal = await Assert.ThrowsAsync<AppError>(() => ops.SaveBankMarksAsync(CompanyCode,
            new[]
            {
                new BankReconciliationMark
                {
                    JournalEntryId = book.EntryId, JournalLineKey = book.LineKey, AccountCode = Bank,
                    StatementDate = new DateOnly(2026, 11, 30), ClearedAmount = 600m
                }
            }, Actor, executeAuthorized: true));
        Assert.Equal(ErrorCodes.BookLineAlreadyMatched, markSteal.Code);
        await Assert.ThrowsAsync<AppError>(() =>
            ops.UnmarkBankLinesAsync(CompanyCode, new[] { book.LineKey }, Actor, executeAuthorized: true));

        // Original match intact; B's line still unmatched.
        var linesA = await ops.GetBankStatementLinesAsync(CompanyCode, statementA.Id);
        Assert.Equal(book.LineKey, linesA.Single().MatchedJournalLineKey);
        var linesB = await ops.GetBankStatementLinesAsync(CompanyCode, statementB.Id);
        Assert.Null(linesB.Single().MatchedJournalLineKey);
        Assert.Equal(1L, db.ScalarLong(
            $"SELECT COUNT(*) FROM bank_reconciliation_marks WHERE statement_line_id = '{lineA.Id:D}'"));
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'BANK_MATCH'"));
    }

    [Fact]
    public async Task ClosedStatement_Immutable_ReopenNeedsPermissionAndReason()
    {
        using var db = await SeededAsync();
        var ops = db.Operations();
        var book = await PostReceiptAsync(db, 600m);
        var (statement, line) = await StatementWithLineAsync(ops, "STMT-C", 600m);
        await ops.MatchBankLineAsync(CompanyCode, line, book, statement.Id, Actor, executeAuthorized: true);
        await ops.CloseBankStatementAsync(CompanyCode, statement.Id, Actor, executeAuthorized: true);
        Assert.Equal(1L, db.ScalarLong("SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'BANK_STATEMENT_CLOSE'"));

        // Edit, add line, unmatch: all refused as closed (ACC-5033).
        statement.ClosingBalance = 999m;
        var edit = await Assert.ThrowsAsync<AppError>(() =>
            ops.SaveBankStatementAsync(CompanyCode, statement, Actor, executeAuthorized: true));
        Assert.Equal(ErrorCodes.BankStatementClosed, edit.Code);
        var add = await Assert.ThrowsAsync<AppError>(() => ops.AddBankStatementLineAsync(CompanyCode,
            new BankStatementLine
            {
                StatementId = statement.Id, AccountCode = Bank,
                LineDate = new DateOnly(2026, 11, 30), Amount = 1m
            }, Actor, executeAuthorized: true));
        Assert.Equal(ErrorCodes.BankStatementClosed, add.Code);
        var unmatch = await Assert.ThrowsAsync<AppError>(() =>
            ops.UnmatchBankLineAsync(CompanyCode, line.Id, Actor, executeAuthorized: true));
        Assert.Equal(ErrorCodes.BankStatementClosed, unmatch.Code);
        Assert.Equal(600m, (await ops.GetBankStatementAsync(CompanyCode, statement.Id))!.ClosingBalance);

        // Reopen: permission first, then a recorded reason.
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            ops.ReopenBankStatementAsync(CompanyCode, statement.Id, Actor, "fix", reopenAuthorized: false));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        var noReason = await Assert.ThrowsAsync<AppError>(() =>
            ops.ReopenBankStatementAsync(CompanyCode, statement.Id, Actor, "  ", reopenAuthorized: true));
        Assert.Equal(ErrorCodes.BankStatementReopenReasonRequired, noReason.Code);

        await ops.ReopenBankStatementAsync(CompanyCode, statement.Id, Actor,
            "Bank corrected the closing balance", reopenAuthorized: true);
        Assert.Equal(BankStatementStatuses.Open,
            (await ops.GetBankStatementAsync(CompanyCode, statement.Id))!.Status);
        Assert.Equal(1L, db.ScalarLong(
            "SELECT COUNT(*) FROM security_audit_log WHERE event_type = 'BANK_STATEMENT_REOPEN' AND details LIKE '%Bank corrected%'"));

        // Editable again after reopen; Save cannot smuggle Closed.
        statement.Status = BankStatementStatuses.Closed;
        await ops.SaveBankStatementAsync(CompanyCode, statement, Actor, executeAuthorized: true);
        var saved = await ops.GetBankStatementAsync(CompanyCode, statement.Id);
        Assert.Equal(BankStatementStatuses.Open, saved!.Status);
        Assert.Equal(999m, saved.ClosingBalance);
    }

    [Fact]
    public async Task BankWrites_RequireExecutePermission_AndMigration178Seeded()
    {
        using var db = await SeededAsync();
        var ops = db.Operations();
        var statement = new BankStatement
        {
            AccountCode = Bank, StatementDate = new DateOnly(2026, 11, 30),
            OpeningBalance = 0m, ClosingBalance = 0m
        };
        var denied = await Assert.ThrowsAsync<AppError>(() =>
            ops.SaveBankStatementAsync(CompanyCode, statement, Actor));
        Assert.Equal(ErrorCodes.PermissionDenied, denied.Code);
        Assert.Null(await ops.GetBankStatementAsync(CompanyCode, statement.Id));

        // Migration 178: unique matched-key index + reopen permission.
        Assert.Equal(1L, db.ScalarLong(
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = 'ux_bank_statement_lines_matched_key'"));
        Assert.Equal(1L, db.ScalarLong(
            "SELECT COUNT(*) FROM permissions WHERE permission_code = 'BANK.RECONCILIATION.REOPEN' AND is_sensitive = 1"));
    }

    // ------------------------------------------------------------------

    private async Task<BankJournalLineRow> PostReceiptAsync(TestDb db, decimal amount)
    {
        var companyGuid = await db.ChequeRepo().ResolveCompanyGuidAsync(CompanyCode);
        await db.Journal().PostDocumentAsync(new GlDocumentRequest(
            companyGuid, new DateOnly(2026, 11, 15), $"Receipt {amount}",
            "TEST-RCPT", Guid.NewGuid().ToString("D"), $"RCPT-{amount}", "SAR", 1m,
            new[]
            {
                new GlLineRequest(Bank, amount, 0m),
                new GlLineRequest(Party, 0m, amount)
            }), Actor);
        var lines = await db.Operations().GetBankJournalLinesAsync(CompanyCode, Bank);
        return lines.Single(l => l.Amount == amount && !l.IsCleared);
    }

    private static async Task<(BankStatement Statement, BankStatementLine Line)> StatementWithLineAsync(
        OperationsService ops, string reference, decimal amount)
    {
        var statement = new BankStatement
        {
            AccountCode = Bank, StatementDate = new DateOnly(2026, 11, 30),
            StatementRef = reference, OpeningBalance = 0m, ClosingBalance = amount
        };
        await ops.SaveBankStatementAsync(CompanyCode, statement, Actor, executeAuthorized: true);
        var line = new BankStatementLine
        {
            StatementId = statement.Id, AccountCode = Bank,
            LineDate = new DateOnly(2026, 11, 15), Amount = amount,
            Description = $"Statement movement {amount}"
        };
        await ops.AddBankStatementLineAsync(CompanyCode, line, Actor, executeAuthorized: true);
        return (statement, line);
    }

    private static Cheque NewCheque(string no, decimal amount) => new()
    {
        Direction = ChequeDirections.In,
        ChequeNo = no,
        BankName = "Bank A",
        DrawerName = "Drawer",
        PartyName = "Drawer",
        PartyAccountCode = Party,
        Amount = amount,
        CurrencyCode = "SAR",
        ExchangeRate = 1m,
        IssueDate = new DateOnly(2026, 11, 17),
        DueDate = new DateOnly(2026, 12, 17)
    };

    private static async Task<TestDb> SeededAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), "p1bank-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var dbPath = Path.Combine(root, "p1bank.db");
        var companyId = Guid.NewGuid();
        var connectionString = $"Data Source={dbPath};";
        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);
        // Double-run: migration 178 (and the whole chain) idempotent.
        Assert.True((await TstMig.ApplyAllAsync("SQLite", dbPath)).Success);

        using (var connection = new SqliteConnection(connectionString))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "INSERT INTO companies (company_id, company_code, company_name_ar, company_name_en, currency_code) VALUES ($id, $code, 'P1 Co', 'P1 Co', 'SAR');";
            cmd.Parameters.AddWithValue("$id", companyId.ToString("D"));
            cmd.Parameters.AddWithValue("$code", CompanyCode);
            cmd.ExecuteNonQuery();
            foreach (var code in new[] { Portfolio, Bank, Party })
            {
                cmd.Parameters.Clear();
                cmd.CommandText = "INSERT INTO chart_of_accounts (account_id, company_id, account_code, account_name, account_type, is_active, is_deleted, is_postable, cost_required) VALUES ($id, $company, $code, $code, 'ASSET', 1, 0, 1, 0);";
                cmd.Parameters.AddWithValue("$id", Guid.NewGuid().ToString("D"));
                cmd.Parameters.AddWithValue("$company", companyId.ToString("D"));
                cmd.Parameters.AddWithValue("$code", code);
                cmd.ExecuteNonQuery();
            }
        }

        var structure = new AccountingStructureRepository("SQLite", connectionString);
        await structure.CreateFiscalYearAsync(companyId, 2026, Actor);
        return new TestDb { Root = root, ConnectionString = connectionString };
    }

    private sealed class TestDb : IDisposable
    {
        public required string Root { get; init; }
        public required string ConnectionString { get; init; }

        public JournalRepository Journal() => new("SQLite", ConnectionString);
        public ChequeRepository ChequeRepo() => new("SQLite", ConnectionString);
        public ChequeService Cheques() => new(ChequeRepo(), Journal());
        public OperationsService Operations() => new(new OperationsRepository("SQLite", ConnectionString));

        public void Exec(string sql)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.ExecuteNonQuery();
        }

        public long ScalarLong(string sql)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public decimal AccountNetDebit(string accountCode)
        {
            using var connection = new SqliteConnection(ConnectionString);
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT COALESCE(SUM(l.debit - l.credit), 0)
                FROM journal_entry_lines l
                JOIN journal_entries e ON e.journal_entry_id = l.journal_entry_id
                JOIN chart_of_accounts a ON a.account_id = l.account_id
                WHERE e.status IN (1, 2) AND a.account_code = $code;
                """;
            cmd.Parameters.AddWithValue("$code", accountCode);
            return Convert.ToDecimal(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(Root, recursive: true);
        }
    }
}
