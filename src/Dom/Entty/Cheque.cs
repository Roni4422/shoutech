namespace ShouTech.Domain.Entities;

/// <summary>Cheque direction: IN = received into the portfolio, OUT = issued.</summary>
public static class ChequeDirections
{
    public const string In = "IN";
    public const string Out = "OUT";

    public static readonly IReadOnlyList<string> All = new[] { In, Out };
}

/// <summary>
/// Cheque lifecycle statuses (RS-4). Incoming cheques start InPortfolio;
/// outgoing cheques start Issued. Terminal: Bounced, Endorsed,
/// Cancelled. Legal transitions are enforced by ChequeService.
/// </summary>
public static class ChequeStatuses
{
    public const string InPortfolio = "InPortfolio";
    public const string Issued = "Issued";
    public const string Deposited = "Deposited";
    public const string Cleared = "Cleared";
    public const string Bounced = "Bounced";
    public const string Endorsed = "Endorsed";
    public const string Cancelled = "Cancelled";

    public static readonly IReadOnlyList<string> All =
        new[] { InPortfolio, Issued, Deposited, Cleared, Bounced, Endorsed, Cancelled };
}

/// <summary>One cheque in the company portfolio / issued-cheque register.</summary>
public sealed class Cheque
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Direction { get; set; } = ChequeDirections.In;
    public string ChequeNo { get; set; } = string.Empty;
    public string BankName { get; set; } = string.Empty;
    public string? BranchName { get; set; }
    public string? DrawerName { get; set; }
    public string? PartyAccountCode { get; set; }
    public string? PartyName { get; set; }
    /// <summary>Party link (migration 196): kind C for IN / S for OUT,
    /// stable parties.ledger_id, and the code snapshot. Null on
    /// party-less legacy cheques, which keep working account-only.</summary>
    public string? PartyKind { get; set; }
    public long? PartyId { get; set; }
    public string? PartyCode { get; set; }
    /// <summary>Supplier settled when an IN cheque is endorsed to them
    /// (migration 196); null = account-only endorsement.</summary>
    public long? EndorsedPartyId { get; set; }
    public string? EndorsedPartyCode { get; set; }
    public decimal Amount { get; set; }
    public string CurrencyCode { get; set; } = string.Empty;
    public decimal ExchangeRate { get; set; } = 1m;
    public DateOnly? IssueDate { get; set; }
    public DateOnly DueDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public string Status { get; set; } = ChequeStatuses.InPortfolio;
    public string? PortfolioAccountCode { get; set; }
    public string? DepositBankAccountCode { get; set; }
    public DateOnly? DepositDate { get; set; }
    public DateOnly? ClearanceDate { get; set; }
    public string? EndorsedToAccountCode { get; set; }
    public DateOnly? BounceDate { get; set; }
    public string? BounceReason { get; set; }
    public decimal FeesAmount { get; set; }
    /// <summary>The cheque's OWN issue journal entry (Step 8: one entry
    /// per cheque, linked via migration-060 source columns with
    /// source_doc_type CHQ-ISSUE and source_doc_id = this cheque's id).
    /// Pre-Step-8 rows may still carry a batch entry shared with sibling
    /// cheques; ChequeService detects that sharing before reversing.</summary>
    public Guid? JournalEntryId { get; set; }
    public string? Notes { get; set; }
    /// <summary>The batch voucher number shown in ChqWin (migration 063;
    /// CHQ-05: previously displayed but never persisted).</summary>
    public string? BatchDocNo { get; set; }
    /// <summary>Stop-payment note recorded when an outgoing cheque is
    /// cancelled (migration 063).</summary>
    public string? CancelReason { get; set; }
}

/// <summary>Journal source-document types for cheque postings (migration
/// 060 link columns). One live entry per (type, cheque id).</summary>
public static class ChequeSourceTypes
{
    public const string Issue = "CHQ-ISSUE";
    public const string Clear = "CHQ-CLEAR";
    public const string Bounce = "CHQ-BOUNCE";
    public const string Endorse = "CHQ-ENDORSE";
    public const string Cancel = "CHQ-CANCEL";
    public const string Fee = "CHQ-FEE";
}

/// <summary>
/// One atomic cheque-bounce unit of work, planned by ChequeService and
/// executed by the repository in ONE database transaction: the cheque
/// status compare-and-swap, the optional reversal of the cheque's own
/// issue entry, every compensating/fee GL entry, and the audit row
/// commit or roll back together — a crash or GL failure can never
/// strand a Bounced cheque without its GL (or GL without the status).
/// For a collected (Cleared) cheque <see cref="ReverseEntryId"/> is
/// null and <see cref="Entries"/> carries the clawback
/// (Dr Party / Cr deposit bank) plus any fee entry; the repository
/// re-verifies the posted CHQ-CLEAR entry inside the transaction.
/// </summary>
public sealed record ChequeBouncePlan(
    Guid CompanyGuid,
    string ExpectedStatus,
    Guid? ReverseEntryId,
    string? ReversalDetails,
    IReadOnlyList<GlDocumentRequest> Entries);

/// <summary>
/// One atomic cheque-transition unit of work (collect/clear, endorse,
/// cancel — the bounce twin), planned by ChequeService and executed by
/// the repository in ONE database transaction: the cheque status
/// compare-and-swap (with the transition fields), the GL effect and
/// the audit row commit or roll back together — a crash or GL failure
/// can never strand a Cleared/Endorsed/Cancelled cheque without its GL
/// (or GL without the status), and no compensating status rollback is
/// ever needed.
///
/// GL semantics: when <see cref="ReverseEntryId"/> is set and
/// <see cref="ReverseOnlyIfUnshared"/> is false, that entry is
/// reversed and every entry in <see cref="Entries"/> is posted. When
/// <see cref="ReverseOnlyIfUnshared"/> is true (cancel), the sharing
/// count is re-read INSIDE the transaction: an entry referenced by
/// this cheque alone is reversed outright and <see cref="Entries"/>
/// is skipped; a historical batch entry shared with siblings is left
/// untouched and <see cref="Entries"/> carries the per-cheque
/// compensating entry instead. With no <see cref="ReverseEntryId"/>
/// (clear/endorse) <see cref="Entries"/> is simply posted.
/// </summary>
public sealed record ChequeTransitionPlan(
    Guid CompanyGuid,
    string ExpectedStatus,
    string TargetStatus,
    Guid? ReverseEntryId,
    bool ReverseOnlyIfUnshared,
    string? ReversalDetails,
    IReadOnlyList<GlDocumentRequest> Entries,
    string AuditAction,
    string AuditDetails,
    // Cleared-cheque reversal (un-clear): the repository resolves the
    // cheque's one posted CHQ-CLEAR entry inside the transaction and
    // reverses it as a linked compensating entry dated
    // ReversalDate, so GL nets without rewriting the clearance.
    bool ReverseClearanceEntry = false,
    DateOnly? ReversalDate = null,
    // Endorse-to-supplier settlement: when set, the repository writes
    // the supplier party debit + FIFO allocation linked to the
    // CHQ-ENDORSE entry inside the same transaction.
    string? EndorsedPartyCode = null);
