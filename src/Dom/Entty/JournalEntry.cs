namespace ShouTech.Domain.Entities;

public sealed class JournalEntry
{
    private readonly List<JournalLine> _lines = new();

    public Guid Id { get; } = Guid.NewGuid();
    public DateOnly EntryDate { get; }
    public string Description { get; }
    public string? DocumentNumber { get; }
    public string? ReferenceNumber { get; }
    public string CurrencyCode { get; }
    public decimal ExchangeRate { get; }
    public JournalEntryStatus Status { get; private set; } = JournalEntryStatus.Draft;
    public IReadOnlyCollection<JournalLine> Lines => _lines.AsReadOnly();

    public JournalEntry(DateOnly entryDate, string description, string? referenceNumber = null, string currencyCode = "", decimal exchangeRate = 1m, string? documentNumber = null)
    {
        if (string.IsNullOrWhiteSpace(description))
            throw new ArgumentException("Description is required.", nameof(description));
        if (string.IsNullOrWhiteSpace(currencyCode) || currencyCode.Trim().Length is < 3 or > 3)
            throw new ArgumentException("Currency code must be a three-letter ISO code.", nameof(currencyCode));
        if (exchangeRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(exchangeRate), "Exchange rate must be greater than zero.");

        EntryDate = entryDate;
        Description = description.Trim();
        DocumentNumber = string.IsNullOrWhiteSpace(documentNumber) ? null : documentNumber.Trim();
        ReferenceNumber = string.IsNullOrWhiteSpace(referenceNumber) ? null : referenceNumber.Trim();
        CurrencyCode = currencyCode.Trim().ToUpperInvariant();
        ExchangeRate = exchangeRate;
    }

    public void AddLine(Guid accountId, decimal debit, decimal credit, string? note = null, string? costCenter = null, string? invoiceRef = null, string? markColor = null, string? projectId = null)
    {
        var line = new JournalLine(accountId, debit, credit, note, costCenter, invoiceRef, markColor, projectId);
        _lines.Add(line);
    }

    public void EnsureBalanced()
    {
        if (_lines.Count < 2)
            throw new AppError(ErrorCodes.JournalTooFewLines, "A journal entry requires at least two lines.");

        var totalDebit = _lines.Sum(l => l.Debit);
        var totalCredit = _lines.Sum(l => l.Credit);
        if (totalDebit <= 0 || totalCredit <= 0)
            throw new AppError(ErrorCodes.JournalZeroAmount, "Journal totals must be greater than zero.");
        if (totalDebit != totalCredit)
            throw new AppError(ErrorCodes.JournalNotBalanced, "Journal entry is not balanced.");
    }

    public void MarkPosted() => Status = JournalEntryStatus.Posted;
    public void MarkReversed() => Status = JournalEntryStatus.Reversed;
}

public sealed class JournalLine
{
    public Guid AccountId { get; }
    public decimal Debit { get; }
    public decimal Credit { get; }
    public string? Note { get; }
    public string? CostCenter { get; }
    public string? InvoiceRef { get; }
    /// <summary>Audit line mark colour key (migration 201):
    /// yellow/green/red/blue/orange/purple or null.</summary>
    public string? MarkColor { get; }
    /// <summary>Project dimension (migration 226): projects.project_id
    /// in text form, or null when the line carries no project. Project
    /// budgets and project profitability read this attribution.</summary>
    public string? ProjectId { get; }

    public JournalLine(Guid accountId, decimal debit, decimal credit, string? note = null, string? costCenter = null, string? invoiceRef = null, string? markColor = null, string? projectId = null)
    {
        if (accountId == Guid.Empty)
            throw new ArgumentException("Account is required.", nameof(accountId));
        if (debit < 0 || credit < 0)
            throw new ArgumentOutOfRangeException("Debit and credit cannot be negative.");
        if (debit > 0 && credit > 0)
            throw new ArgumentException("A line cannot have both debit and credit.");
        if (debit == 0 && credit == 0)
            throw new ArgumentException("A line must have a debit or a credit.");

        AccountId = accountId;
        Debit = debit;
        Credit = credit;
        Note = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        CostCenter = string.IsNullOrWhiteSpace(costCenter) ? null : costCenter.Trim();
        InvoiceRef = string.IsNullOrWhiteSpace(invoiceRef) ? null : invoiceRef.Trim();
        var mark = markColor?.Trim().ToLowerInvariant();
        MarkColor = mark is "yellow" or "green" or "red" or "blue"
            or "orange" or "purple" ? mark : null;
        ProjectId = string.IsNullOrWhiteSpace(projectId) ? null
            : Guid.TryParse(projectId.Trim(), out var pid) && pid != Guid.Empty
                ? pid.ToString("D")
                : throw new ArgumentException("Project id must be a project identifier.", nameof(projectId));
    }
}

public enum JournalEntryStatus
{
    Draft = 0,
    Posted = 1,
    Reversed = 2
}

public sealed record VoucherPartyLinkRequest(
    string CompanyCode,
    string PartyKind,
    long PartyId,
    string PartyCode,
    string DocKind,
    string DocNo,
    decimal Amount,
    string CurrencyCode,
    // Advances: a supplier advance (migration 110) is a PAY link
    // naming the PO it advances (posting debits Supplier Advances
    // instead of AP); a customer advance (migration 165) is an RCV
    // link with no PO (posting credits Customer Advances 2206
    // instead of the receivable control).
    long? PoDocId = null,
    bool IsAdvance = false,
    // Source-linked installments (migration 217): the exact invoice
    // this voucher settles and, when opened from a schedule row, that
    // plan/row. Posting allocates to the invoice and reflects into
    // the plan in the same transaction.
    string? SourceDocTable = null,
    string? SourceDocKind = null,
    long? SourceDocId = null,
    string? SourceDocNo = null,
    string? InstallmentPlanId = null,
    string? InstallmentScheduleId = null);

/// <summary>One source voucher on the cash day-book or a filtered list.
/// SourceDocNo is the RCV/PAY/JV number; CentralDocNo is the posted JRN when present.</summary>
public sealed record CashMovementRow(
    Guid Id,
    string SourceDocNo,
    string? CentralDocNo,
    DateOnly EntryDate,
    string Description,
    string Status,
    decimal TotalDebit,
    decimal TotalCredit);

public sealed record JournalEntrySnapshot(
    Guid Id,
    Guid CompanyId,
    DateOnly EntryDate,
    string Description,
    string? DocumentNumber,
    string? ReferenceNumber,
    string CurrencyCode,
    decimal ExchangeRate,
    JournalEntryStatus Status,
    IReadOnlyList<JournalEntryLineSnapshot> Lines,
    // Origin of the entry: JV = general journal voucher window,
    // RCV/PAY = cash voucher window, anything else (SAL/PUR/POS/
    // AST-DEP/...) was created by that document's own window and
    // may only be edited/deleted/reversed there (Man 2026-12-25).
    string? SourceDocType = null,
    string? SourceDocNo = null)
{
    /// <summary>True when this entry belongs to the general journal
    /// voucher window itself (manual JV, or a pre-source-column
    /// manual draft with no source type).</summary>
    public bool IsGeneralJournalVoucher =>
        string.IsNullOrWhiteSpace(SourceDocType) ||
        string.Equals(SourceDocType, "JV", StringComparison.OrdinalIgnoreCase);
}

public sealed record JournalEntryLineSnapshot(
    int LineNumber,
    Guid AccountId,
    string AccountCode,
    string AccountName,
    decimal Debit,
    decimal Credit,
    string? CostCenter,
    string? Note,
    decimal BaseDebit = 0m,
    decimal BaseCredit = 0m,
    decimal ExchangeRate = 1m,
    string? InvoiceRef = null,
    string? MarkColor = null,
    string? ProjectId = null,
    string? ProjectCode = null);

public sealed record CreditOverrideContext(string Actor, string? DocKind, string? DocNo);
