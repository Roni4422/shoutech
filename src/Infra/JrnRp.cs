using System.Data;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Domain.Interfaces;
using ShouTech.Infra;

namespace ShouTech.Infrastructure;

/// <summary>Provider-neutral journal persistence for the supported SQLite and PostgreSQL engines.</summary>
public sealed partial class JournalRepository : IJournalRepository
{
    private readonly string _provider;
    private readonly string _connectionString;

    public JournalRepository(string provider, string connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new ArgumentException("A database connection string is required.", nameof(connectionString));
        _provider = NormalizeProvider(provider);
        _connectionString = connectionString;
    }

    public async Task<Guid> ResolveCompanyIdAsync(string companyCode, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new ArgumentException("Company code is required.", nameof(companyCode));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT company_id FROM companies WHERE company_code=@code AND is_active=" + (_provider == "PostgreSQL" ? "true" : "1") + " AND is_deleted=" + (_provider == "PostgreSQL" ? "false" : "0");
        Add(command, "@code", companyCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var companyId) || companyId == Guid.Empty)
            throw new InvalidOperationException($"Active company '{companyCode.Trim()}' could not be resolved to a valid database company ID.");
        return companyId;
    }

    /// <summary>
    /// Resolves an installment receipt rate from a master row dated on or before
    /// the receipt date. Future rates are never used for installment collection.
    /// </summary>
    public async Task<decimal> ResolveDatedExchangeRateAsync(
        Guid companyId, string currencyCode, DateOnly entryDate,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty)
            throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(currencyCode) || currencyCode.Trim().Length != 3)
            throw new ArgumentException("A three-letter currency code is required.", nameof(currencyCode));

        var currency = currencyCode.Trim().ToUpperInvariant();
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        var baseCurrency = FxRates.ResolveBaseCurrency(connection, null, _provider, companyId);
        if (string.Equals(currency, baseCurrency, StringComparison.OrdinalIgnoreCase))
            return 1m;

        var companyKeys = new List<string> { companyId.ToString("D") };
        await using (var company = CreateCommand(connection, null,
            "SELECT company_code FROM companies WHERE CAST(company_id AS TEXT) = @company"))
        {
            Add(company, "@company", FormatGuid(companyId));
            var companyCode = Convert.ToString(
                await company.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (!string.IsNullOrWhiteSpace(companyCode))
                companyKeys.Insert(0, companyCode.Trim());
        }

        var rate = FxRates.LookupDatedMasterRate(
            connection, null, _provider, companyKeys, currency, entryDate);
        if (rate is not decimal resolvedRate)
            throw new AppError(ErrorCodes.ExchangeRateMissing,
                $"No exchange rate for '{currency}' exists on or before {entryDate:yyyy-MM-dd}.",
                currency, entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        return resolvedRate;
    }

    public async Task<Guid> ResolveAccountIdAsync(Guid companyId, string accountCode, CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(accountCode)) throw new ArgumentException("Account code is required.", nameof(accountCode));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var activePredicate = _provider == "PostgreSQL"
            ? "is_active=true AND is_deleted=false AND is_postable=true"
            : "is_active=1 AND is_deleted=0 AND is_postable=1";
        command.CommandText = $"SELECT account_id FROM chart_of_accounts WHERE company_id=@company AND account_code=@code AND {activePredicate}";
        Add(command, "@company", FormatGuid(companyId));
        Add(command, "@code", accountCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var accountId) || accountId == Guid.Empty)
            throw new InvalidOperationException($"Account code '{accountCode.Trim()}' is missing, inactive, deleted, or not postable for this company.");
        return accountId;
    }

    public async Task<string> ResolveAccountNameAsync(Guid companyId, string accountCode, CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(accountCode)) throw new ArgumentException("Account code is required.", nameof(accountCode));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var activePredicate = _provider == "PostgreSQL"
            ? "is_active=true AND is_deleted=false AND is_postable=true"
            : "is_active=1 AND is_deleted=0 AND is_postable=1";
        command.CommandText = $"SELECT account_name FROM chart_of_accounts WHERE company_id=@company AND account_code=@code AND {activePredicate}";
        Add(command, "@company", FormatGuid(companyId));
        Add(command, "@code", accountCode.Trim());
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null or DBNull || string.IsNullOrWhiteSpace(Convert.ToString(value, CultureInfo.InvariantCulture)))
            throw new InvalidOperationException($"Account code '{accountCode.Trim()}' could not be resolved to an active, postable account for this company.");
        return Convert.ToString(value, CultureInfo.InvariantCulture)!;
    }

    public Task<JournalEntrySnapshot?> FindByDocumentNumberAsync(
        Guid companyId,
        string documentNumber,
        CancellationToken cancellationToken = default)
        => FindByDocumentNumberAsync(companyId, documentNumber, null, cancellationToken);

    public async Task<JournalEntrySnapshot?> FindByIdAsync(
        Guid companyId,
        Guid journalEntryId,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var header = connection.CreateCommand();
        header.CommandText = "SELECT COALESCE(document_number, source_doc_no), entry_date FROM journal_entries WHERE company_id = @company AND journal_entry_id = @id";
        Add(header, "@company", FormatGuid(companyId));
        Add(header, "@id", FormatGuid(journalEntryId));
        await using var reader = await header.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false) || reader.IsDBNull(0))
            return null;
        var documentNumber = reader.GetString(0);
        var entryDate = _provider == "PostgreSQL"
            ? reader.GetFieldValue<DateOnly>(1)
            : DateOnly.Parse(Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
        return await FindByDocumentNumberAsync(companyId, documentNumber, entryDate, cancellationToken).ConfigureAwait(false);
    }

    public async Task<JournalEntrySnapshot?> FindByDocumentNumberAsync(
        Guid companyId,
        string documentNumber,
        DateOnly? lookupEntryDate,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(documentNumber)) throw new ArgumentException("Document number is required.", nameof(documentNumber));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        string? lookupPeriodId = null;
        if (documentNumber.Trim().StartsWith("JRN-", StringComparison.OrdinalIgnoreCase))
        {
            if (!lookupEntryDate.HasValue)
                throw new InvalidOperationException("A fiscal-period date is required when looking up a central JRN number.");
            object lookupDate = _provider == "PostgreSQL"
                ? lookupEntryDate.Value
                : lookupEntryDate.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await using var periodLookup = connection.CreateCommand();
            periodLookup.CommandText = "SELECT fiscal_period_id FROM fiscal_periods WHERE company_id = @company AND @date BETWEEN start_date AND end_date";
            Add(periodLookup, "@company", FormatGuid(companyId));
            Add(periodLookup, "@date", lookupDate);
            var periodValue = await periodLookup.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
            if (periodValue is null or DBNull)
                return null;
            lookupPeriodId = Convert.ToString(periodValue, CultureInfo.InvariantCulture);
        }

        Guid journalId;
        DateOnly entryDate;
        string companyIdText;
        string description;
        int statusValue;
        string? referenceNumber;
        string currencyCode;
        decimal exchangeRate;
        string? storedDocumentNumber;
        string? sourceDocType;
        string? sourceDocId;
        string? sourceDocNo;

        await using (var header = connection.CreateCommand())
        {
            // Recycle bin (migration 122): a binned entry is invisible
            // to the voucher windows — it can only come back through
            // the bin's restore.
            var notDeleted = _provider == "PostgreSQL" ? "is_deleted=false" : "is_deleted=0";
            var hasVoucherLinks = PartyLedger.TableExists(connection, null, _provider, "voucher_party_links");
            var voucherJoin = hasVoucherLinks
                ? "LEFT JOIN voucher_party_links vpl ON vpl.journal_entry_id = e.journal_entry_id"
                : string.Empty;
            var sourceTypeExpression = hasVoucherLinks
                ? "COALESCE(NULLIF(e.source_doc_type, ''), vpl.doc_kind)"
                : "e.source_doc_type";
            var sourceIdExpression = hasVoucherLinks
                ? "COALESCE(CAST(e.source_doc_id AS TEXT), CASE WHEN vpl.doc_kind IS NOT NULL THEN CAST(e.journal_entry_id AS TEXT) END)"
                : "CAST(e.source_doc_id AS TEXT)";
            var sourceNoExpression = hasVoucherLinks
                ? "COALESCE(NULLIF(e.source_doc_no, ''), vpl.doc_no)"
                : "e.source_doc_no";
            header.CommandText = $"""
                SELECT e.journal_entry_id, e.company_id, e.entry_date, e.description, e.status,
                       e.reference_number, e.currency_code, e.exchange_rate, e.document_number, e.source_doc_no,
                       {sourceTypeExpression} AS resolved_source_type,
                       {sourceIdExpression} AS resolved_source_id,
                       {sourceNoExpression} AS resolved_source_no
                FROM journal_entries e
                {voucherJoin}
                WHERE e.company_id = @company AND (e.document_number = @documentNumber OR (e.source_doc_no = @documentNumber AND e.reversal_of_entry_id IS NULL AND (e.document_number IS NULL OR e.document_number NOT LIKE 'BIN-%')))
                  AND (@period IS NULL OR e.fiscal_period_id = @period) AND e.{notDeleted}
                """;
            Add(header, "@company", FormatGuid(companyId));
            Add(header, "@documentNumber", documentNumber.Trim());
            Add(header, "@period", lookupPeriodId is null
                ? DBNull.Value
                : _provider == "PostgreSQL" ? (object)Guid.Parse(lookupPeriodId) : lookupPeriodId);

            await using var reader = await header.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                return null;

            if (!Guid.TryParse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture), out journalId) ||
                journalId == Guid.Empty)
                throw new InvalidOperationException("The saved journal has an invalid identifier.");
            companyIdText = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
            entryDate = _provider == "PostgreSQL"
                ? reader.GetFieldValue<DateOnly>(2)
                : DateOnly.Parse(Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
            description = reader.GetString(3);
            statusValue = Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture);
            referenceNumber = reader.IsDBNull(5) ? null : reader.GetString(5);
            currencyCode = reader.GetString(6);
            exchangeRate = Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture);
            var centralDocumentNumber = reader.IsDBNull(8) ? null : reader.GetString(8);
            var sourceDocumentNumber = reader.IsDBNull(9) ? null : reader.GetString(9);
            storedDocumentNumber = documentNumber.Trim().StartsWith("JRN-", StringComparison.OrdinalIgnoreCase)
                ? centralDocumentNumber
                : sourceDocumentNumber ?? centralDocumentNumber;
            sourceDocType = reader.IsDBNull(10) ? null : reader.GetString(10);
            sourceDocId = reader.IsDBNull(11) ? null : reader.GetString(11);
            sourceDocNo = reader.IsDBNull(12) ? null : reader.GetString(12);

            if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException(
                    $"More than one journal uses document number '{documentNumber.Trim()}' for this company. Resolve the duplicate records before opening this journal.");
        }

        if (!Guid.TryParse(companyIdText, out var storedCompanyId) || storedCompanyId != companyId)
            throw new InvalidOperationException("The saved journal company does not match the requested company.");
        if (!Enum.IsDefined(typeof(JournalEntryStatus), statusValue))
            throw new InvalidOperationException($"The saved journal has an unknown status value '{statusValue}'.");

        var linesResult = new List<JournalEntryLineSnapshot>();
        var hasLineBase = PartyLedger.ColumnExists(connection, null, _provider, "journal_entry_lines", "base_debit");
        var hasInvoiceRef = PartyLedger.ColumnExists(connection, null, _provider, "journal_entry_lines", "invoice_ref");
        await using (var lines = connection.CreateCommand())
        {
            var baseAmountColumns = (hasLineBase
                ? ", l.base_debit, l.base_credit, l.exchange_rate"
                : string.Empty) + (hasInvoiceRef ? ", l.invoice_ref" : string.Empty);
            lines.CommandText = $"""
                SELECT l.line_number, l.account_id, a.account_code, a.account_name,
                       l.debit, l.credit, l.cost_center, l.note{baseAmountColumns}
                FROM journal_entry_lines l
                LEFT JOIN chart_of_accounts a
                  ON a.account_id = l.account_id AND a.company_id = @company
                WHERE l.journal_entry_id = @journalId
                ORDER BY l.line_number
                """;
            Add(lines, "@company", FormatGuid(companyId));
            Add(lines, "@journalId", FormatGuid(journalId));
            await using var reader = await lines.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (reader.IsDBNull(2) || reader.IsDBNull(3))
                    throw new InvalidOperationException(
                        $"Journal line {Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)} refers to an account missing from the selected company.");

                if (!Guid.TryParse(Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture), out var accountId) ||
                    accountId == Guid.Empty)
                    throw new InvalidOperationException("A saved journal line contains an invalid account identifier.");

                linesResult.Add(new JournalEntryLineSnapshot(
                    Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    accountId,
                    reader.GetString(2),
                    reader.GetString(3),
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    // Step 7: base amounts as stored (migration 062
                    // backfill guarantees them on migrated databases);
                    // a NULL on an unmigrated fixture falls back to the
                    // header rate so the snapshot is never base-blind.
                    hasLineBase
                        ? reader.IsDBNull(8) ? FxRates.ToBase(Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture), exchangeRate) : Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture)
                        : FxRates.ToBase(Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture), exchangeRate),
                    hasLineBase
                        ? reader.IsDBNull(9) ? FxRates.ToBase(Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture), exchangeRate) : Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture)
                        : FxRates.ToBase(Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture), exchangeRate),
                    hasLineBase && !reader.IsDBNull(10) ? Convert.ToDecimal(reader.GetValue(10), CultureInfo.InvariantCulture) : exchangeRate,
                    hasInvoiceRef && !reader.IsDBNull(hasLineBase ? 11 : 8) ? reader.GetString(hasLineBase ? 11 : 8) : null));
            }
        }

        if (linesResult.Count < 2)
            throw new InvalidOperationException("The saved journal contains fewer than two lines; its integrity must be reviewed.");

        AccountingClassificationResult? classification = null;
        if (PartyLedger.TableExists(connection, null, _provider, "journal_entry_classifications"))
        {
            await using var classificationCommand = CreateCommand(connection, null, """
                SELECT source_kind, transaction_nature, report_class, affects_profit_loss,
                       included_in_sales_report, included_in_purchases_report, is_settlement,
                       settlement_source_type, settlement_source_id, settlement_source_number
                FROM journal_entry_classifications
                WHERE company_id = @company AND journal_entry_id = @journalId
                """);
            Add(classificationCommand, "@company", FormatGuid(companyId));
            Add(classificationCommand, "@journalId", FormatGuid(journalId));
            await using var classificationReader = await classificationCommand.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (await classificationReader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                classification = new AccountingClassificationResult(
                    Enum.Parse<AccountingSourceKind>(classificationReader.GetString(0), true),
                    Enum.Parse<AccountingTransactionNature>(classificationReader.GetString(1), true),
                    Enum.Parse<AccountingReportClass>(classificationReader.GetString(2), true),
                    Convert.ToBoolean(classificationReader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(classificationReader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(classificationReader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(classificationReader.GetValue(6), CultureInfo.InvariantCulture),
                    classificationReader.IsDBNull(7) ? null : classificationReader.GetString(7),
                    classificationReader.IsDBNull(8) ? null : classificationReader.GetString(8),
                    classificationReader.IsDBNull(9) ? null : classificationReader.GetString(9));
            }
        }

        return new JournalEntrySnapshot(
            journalId,
            storedCompanyId,
            entryDate,
            description,
            storedDocumentNumber,
            referenceNumber,
            currencyCode,
            exchangeRate,
            (JournalEntryStatus)statusValue,
            linesResult.AsReadOnly(),
            sourceDocType,
            sourceDocId,
            sourceDocNo,
            classification);
    }

    public async Task<string?> FindAdjacentDocumentNumberAsync(
        Guid companyId,
        string currentDocumentNumber,
        string seriesPrefix,
        int offset,
        CancellationToken cancellationToken = default)
    {
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        var prefix = (seriesPrefix ?? string.Empty).Trim().ToUpperInvariant();
        if (prefix.Length is < 2 or > 8 || prefix.Any(ch => !char.IsAsciiLetterOrDigit(ch)))
            throw new ArgumentException("A valid document series prefix is required.", nameof(seriesPrefix));
        if (offset is not (int.MinValue or int.MaxValue or -10 or -1 or 1 or 10))
            throw new ArgumentOutOfRangeException(nameof(offset), "Navigation must be first, last, -10, -1, 1, or 10.");

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var notDeleted = _provider == "PostgreSQL" ? "is_deleted = FALSE" : "is_deleted = 0";
        command.CommandText = $"""
            SELECT DISTINCT CASE
                WHEN source_doc_no LIKE @pattern THEN source_doc_no
                ELSE document_number
            END
            FROM journal_entries
            WHERE company_id = @company AND {notDeleted}
              AND (source_doc_no LIKE @pattern OR document_number LIKE @pattern)
            """;
        Add(command, "@company", FormatGuid(companyId));
        Add(command, "@pattern", prefix + "-%");

        var marker = prefix + "-";
        var numbers = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var number = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(number) ||
                    !number.StartsWith(marker, StringComparison.OrdinalIgnoreCase))
                    continue;
                numbers.Add(number.Trim());
            }
        }

        var ordered = numbers
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(number =>
                long.TryParse(number.AsSpan(marker.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                    ? value : long.MaxValue)
            .ThenBy(number => number, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ordered.Count == 0) return null;

        if (offset == int.MinValue) return ordered[0];
        if (offset == int.MaxValue) return ordered[^1];

        var currentIndex = ordered.FindIndex(number =>
            string.Equals(number, currentDocumentNumber?.Trim(), StringComparison.OrdinalIgnoreCase));
        var targetIndex = offset switch
        {
            -10 => Math.Max(0, (currentIndex < 0 ? ordered.Count : currentIndex) - 10),
            -1 => Math.Max(0, (currentIndex < 0 ? ordered.Count : currentIndex) - 1),
            1 => Math.Min(ordered.Count - 1, (currentIndex < 0 ? -1 : currentIndex) + 1),
            10 => Math.Min(ordered.Count - 1, (currentIndex < 0 ? -1 : currentIndex) + 10),
            _ => currentIndex < 0 ? 0 : currentIndex
        };
        return ordered[targetIndex];
    }

    public async Task SaveDraftAsync(Guid companyId, JournalEntry entry, string userId, CancellationToken cancellationToken = default, VoucherPartyLinkRequest? partyLink = null, string? sourceDocType = null)
    {
        ArgumentNullException.ThrowIfNull(entry);
        sourceDocType = string.IsNullOrWhiteSpace(sourceDocType) ? null : sourceDocType.Trim().ToUpperInvariant();
        if (sourceDocType is not null && sourceDocType is not ("RCV" or "PAY"))
            throw new ArgumentException("Only receipt and payment source types may be assigned to a journal voucher.", nameof(sourceDocType));
        if (partyLink is not null && sourceDocType is not null &&
            !string.Equals(partyLink.DocKind, sourceDocType, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("The source type must match the voucher party link kind.", nameof(sourceDocType));
        if (partyLink is not null)
        {
            // G23: validate the link BEFORE opening the transaction so a
            // malformed link never starts a draft write at all; the row
            // itself is inserted inside the transaction below.
            if (string.IsNullOrWhiteSpace(partyLink.CompanyCode))
                throw new ArgumentException("The voucher party link requires a company code.", nameof(partyLink));
            if (partyLink.PartyKind is not ("C" or "S"))
                throw new ArgumentException("The voucher party link party kind must be 'C' or 'S'.", nameof(partyLink));
            if (partyLink.PartyId <= 0)
                throw new ArgumentException("The voucher party link requires a resolved party.", nameof(partyLink));
            if (partyLink.Amount <= 0)
                throw new ArgumentException("The voucher party link amount must be greater than zero.", nameof(partyLink));
            if (!((partyLink.DocKind == "RCV" && partyLink.PartyKind == "C")
                  || (partyLink.DocKind == "PAY" && partyLink.PartyKind == "S")))
                throw new ArgumentException(
                    "Cash receipt vouchers must be linked to customers and payment vouchers must be linked to suppliers.", nameof(partyLink));
        }
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));
        entry.EnsureBalanced();

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            object entryDateValue = _provider == "PostgreSQL"
                ? entry.EntryDate
                : entry.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string periodId;
            await using (var period = CreateCommand(connection, transaction,
                "SELECT fp.fiscal_period_id FROM fiscal_periods fp JOIN fiscal_years fy ON fy.fiscal_year_id=fp.fiscal_year_id WHERE fp.company_id=@company AND @date BETWEEN fp.start_date AND fp.end_date AND fp.status='OPEN' AND fy.is_closed=" + (_provider == "PostgreSQL" ? "false" : "0")))
            {
                Add(period, "@company", FormatGuid(companyId));
                Add(period, "@date", entryDateValue);
                var value = await period.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is null || value is DBNull)
                    throw new InvalidOperationException("No open fiscal period matches the journal date and company.");
                periodId = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            }

            var activePredicate = _provider == "PostgreSQL" ? "a.is_active = true AND a.is_deleted = false AND a.is_postable = true" : "a.is_active = 1 AND a.is_deleted = 0 AND a.is_postable = 1";
            foreach (var line in entry.Lines)
            {
                await using var accountCheck = CreateCommand(connection, transaction,
                    $"SELECT COUNT(*) FROM chart_of_accounts a WHERE a.account_id=@account AND a.company_id=@company AND {activePredicate}");
                Add(accountCheck, "@account", FormatGuid(line.AccountId));
                Add(accountCheck, "@company", FormatGuid(companyId));
                if (Convert.ToInt64(await accountCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException($"Account '{line.AccountId}' is missing, inactive, deleted, or not postable for this company.");
            }

            // Allocate the source voucher number only when the draft is
            // actually saved. Opening/resetting a window uses a read-only
            // preview and never reserves a sequence value.
            var sourceSeries = partyLink?.DocKind ?? sourceDocType ?? "JV";
            var sourceDocumentNumber = entry.DocumentNumber;
            if (string.IsNullOrWhiteSpace(sourceDocumentNumber))
            {
                await using var companyCodeCommand = CreateCommand(connection, transaction,
                    "SELECT company_code FROM companies WHERE CAST(company_id AS TEXT) = @company");
                Add(companyCodeCommand, "@company", FormatGuid(companyId));
                var companyCode = Convert.ToString(
                    await companyCodeCommand.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(companyCode))
                    throw new InvalidOperationException("The company code is required to allocate the source voucher number.");
                sourceDocumentNumber = SequenceAllocator.AllocateSeriesNumber(
                    connection, transaction, _provider == "PostgreSQL", companyCode, sourceSeries);
            }

            // Step 7 (J-5): resolve the effective rate ONCE (the entry's
            // own rate is explicit here — JournalEntry requires > 0 —
            // base-currency entries resolve to 1) and write every line's
            // base-currency amounts alongside their transaction amounts.
            var fx = FxRates.Resolve(connection, transaction, _provider, companyId,
                entry.CurrencyCode, entry.EntryDate, entry.ExchangeRate);
            var hasLineBase = PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entry_lines", "base_debit");
            var hasInvoiceRef = PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entry_lines", "invoice_ref");
            var hasHeaderBase = PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entries", "base_currency_code");
            var hasSourceMetadata = PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entries", "source_doc_type")
                && PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entries", "source_doc_id")
                && PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entries", "source_doc_no");

            var insertSql = (hasHeaderBase, hasSourceMetadata) switch
            {
                (true, true) => "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, fiscal_period_id, reference_number, currency_code, exchange_rate, document_number, base_currency_code, source_doc_type, source_doc_id, source_doc_no) VALUES (@id, @company, @date, @description, @status, @actor, @period, @reference, @currency, @rate, @documentNumber, @baseCurrency, @sourceType, @sourceId, @sourceNo)",
                (true, false) => "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, fiscal_period_id, reference_number, currency_code, exchange_rate, document_number, base_currency_code) VALUES (@id, @company, @date, @description, @status, @actor, @period, @reference, @currency, @rate, @documentNumber, @baseCurrency)",
                (false, true) => "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, fiscal_period_id, reference_number, currency_code, exchange_rate, document_number, source_doc_type, source_doc_id, source_doc_no) VALUES (@id, @company, @date, @description, @status, @actor, @period, @reference, @currency, @rate, @documentNumber, @sourceType, @sourceId, @sourceNo)",
                _ => "INSERT INTO journal_entries (journal_entry_id, company_id, entry_date, description, status, created_by, fiscal_period_id, reference_number, currency_code, exchange_rate, document_number) VALUES (@id, @company, @date, @description, @status, @actor, @period, @reference, @currency, @rate, @documentNumber)"
            };

            await using (var command = CreateCommand(connection, transaction, insertSql))
            {
                Add(command, "@id", FormatGuid(entry.Id));
                Add(command, "@company", FormatGuid(companyId));
                Add(command, "@date", entryDateValue);
                Add(command, "@description", entry.Description);
                Add(command, "@status", (int)JournalEntryStatus.Draft);
                Add(command, "@actor", userId.Trim());
                Add(command, "@period", _provider == "PostgreSQL" ? (object)Guid.Parse(periodId) : periodId);
                Add(command, "@reference", (object?)entry.ReferenceNumber ?? DBNull.Value);
                Add(command, "@currency", entry.CurrencyCode);
                Add(command, "@rate", fx.Rate);
                Add(command, "@documentNumber", (object?)sourceDocumentNumber ?? DBNull.Value);
                if (hasHeaderBase)
                    Add(command, "@baseCurrency", (object?)fx.BaseCurrency ?? DBNull.Value);
                if (hasSourceMetadata)
                {
                    Add(command, "@sourceType", (object?)sourceDocType ?? DBNull.Value);
                    Add(command, "@sourceId", sourceDocType is null ? DBNull.Value : FormatGuid(entry.Id));
                    Add(command, "@sourceNo", sourceDocType is null ? DBNull.Value : (object?)sourceDocumentNumber ?? DBNull.Value);
                }
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var baseAmounts = FxRates.ConvertBalanced(
                entry.Lines.Select(l => (l.Debit, l.Credit)).ToList(), fx.Rate);
            var lineNumber = 0;
            foreach (var line in entry.Lines)
            {
                await using var command = CreateCommand(connection, transaction,
                    (hasLineBase
                        ? "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note, base_debit, base_credit, exchange_rate"
                        : "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note")
                    + (hasInvoiceRef ? ", invoice_ref" : string.Empty)
                    + (hasLineBase ? ") VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note, @baseDebit, @baseCredit, @rate" : ") VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note")
                    + (hasInvoiceRef ? ", @invoiceRef)" : ")"));
                Add(command, "@id", FormatGuid(entry.Id));
                Add(command, "@line", ++lineNumber);
                Add(command, "@account", FormatGuid(line.AccountId));
                Add(command, "@debit", line.Debit);
                Add(command, "@credit", line.Credit);
                Add(command, "@costCenter", (object?)line.CostCenter ?? DBNull.Value);
                Add(command, "@note", (object?)line.Note ?? DBNull.Value);
                if (hasInvoiceRef)
                    Add(command, "@invoiceRef", (object?)line.InvoiceRef ?? DBNull.Value);
                if (hasLineBase)
                {
                    Add(command, "@baseDebit", baseAmounts[lineNumber - 1].BaseDebit);
                    Add(command, "@baseCredit", baseAmounts[lineNumber - 1].BaseCredit);
                    Add(command, "@rate", fx.Rate);
                }
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var createAuditDetails = entry.Classification is null
                ? "Draft created"
                : $"Draft created; source={entry.Classification.SourceKind}; nature={entry.Classification.Nature}; reportClass={entry.Classification.ReportClass}";
            await AddAuditAsync(connection, transaction, entry.Id, 1, userId, createAuditDetails, cancellationToken).ConfigureAwait(false);
            await SaveAccountingClassificationAsync(connection, transaction, companyId, entry.Id, entry.Classification, cancellationToken).ConfigureAwait(false);

            // G23: the voucher party link is written INSIDE this draft
            // transaction (previously PartyLedgerSvc wrote it on a
            // separate connection after the draft committed, so a crash
            // left a silently unlinked draft whose posting then settled
            // no party). A missing links table fails the whole draft —
            // fail closed, never a link-less voucher.
            if (partyLink is not null)
            {
                if (!PartyLedger.TableExists(connection, transaction, _provider, "voucher_party_links"))
                    throw new InvalidOperationException(
                        "Voucher party-link schema is missing. Apply database migration 061 before saving a party-linked voucher.");
                await using var link = CreateCommand(connection, transaction, """
                    INSERT INTO voucher_party_links
                        (journal_entry_id, company_id, party_kind, party_id, party_code, doc_kind, doc_no, amount, currency_code, created_by)
                    VALUES
                        (@id, @company, @kind, @party, @code, @docKind, @docNo, @amount, @currency, @user)
                    """);
                Add(link, "@id", FormatGuid(entry.Id));
                Add(link, "@company", partyLink.CompanyCode.Trim());
                Add(link, "@kind", partyLink.PartyKind);
                Add(link, "@party", partyLink.PartyId);
                Add(link, "@code", partyLink.PartyCode.Trim());
                Add(link, "@docKind", partyLink.DocKind);
                Add(link, "@docNo", sourceDocumentNumber!.Trim());
                Add(link, "@amount", partyLink.Amount);
                Add(link, "@currency", string.IsNullOrWhiteSpace(partyLink.CurrencyCode) ? "SAR" : partyLink.CurrencyCode.Trim());
                Add(link, "@user", userId.Trim());
                await link.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task UpdateDraftAsync(Guid companyId, Guid journalEntryId, JournalEntry entry, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (companyId == Guid.Empty) throw new ArgumentException("Company is required.", nameof(companyId));
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));
        entry.EnsureBalanced();

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            int status;
            await using (var header = CreateCommand(connection, transaction,
                "SELECT company_id, status FROM journal_entries WHERE journal_entry_id = @id"))
            {
                Add(header, "@id", FormatGuid(journalEntryId));
                await using var reader = await header.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Journal entry was not found.");
                var storedCompany = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                if (!Guid.TryParse(storedCompany, out var storedCompanyId) || storedCompanyId != companyId)
                    throw new InvalidOperationException("The journal entry does not belong to the requested company.");
                status = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
            }

            // Drafts only: posted and reversed entries are immutable. The
            // status is re-checked by the UPDATE's WHERE clause below, so a
            // concurrent post cannot slip an edit in after this read.
            if (status != (int)JournalEntryStatus.Draft)
                throw new AppError(ErrorCodes.JournalEntryNotEditable,
                    "Only a draft journal entry can be edited. Posted and reversed entries are immutable.");

            object entryDateValue = _provider == "PostgreSQL"
                ? entry.EntryDate
                : entry.EntryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string periodId;
            await using (var period = CreateCommand(connection, transaction,
                "SELECT fp.fiscal_period_id FROM fiscal_periods fp JOIN fiscal_years fy ON fy.fiscal_year_id=fp.fiscal_year_id WHERE fp.company_id=@company AND @date BETWEEN fp.start_date AND fp.end_date AND fp.status='OPEN' AND fy.is_closed=" + (_provider == "PostgreSQL" ? "false" : "0")))
            {
                Add(period, "@company", FormatGuid(companyId));
                Add(period, "@date", entryDateValue);
                var value = await period.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                if (value is null || value is DBNull)
                    throw new InvalidOperationException("No open fiscal period matches the journal date and company.");
                periodId = Convert.ToString(value, CultureInfo.InvariantCulture)!;
            }

            var activePredicate = _provider == "PostgreSQL" ? "a.is_active = true AND a.is_deleted = false AND a.is_postable = true" : "a.is_active = 1 AND a.is_deleted = 0 AND a.is_postable = 1";
            foreach (var line in entry.Lines)
            {
                await using var accountCheck = CreateCommand(connection, transaction,
                    $"SELECT COUNT(*) FROM chart_of_accounts a WHERE a.account_id=@account AND a.company_id=@company AND {activePredicate}");
                Add(accountCheck, "@account", FormatGuid(line.AccountId));
                Add(accountCheck, "@company", FormatGuid(companyId));
                if (Convert.ToInt64(await accountCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                    throw new InvalidOperationException($"Account '{line.AccountId}' is missing, inactive, deleted, or not postable for this company.");
            }

            // Step 7 (J-5): same rate resolution + dual amounts as
            // SaveDraftAsync — an edited draft's lines are rewritten with
            // base amounts at the entry's (possibly changed) rate.
            var fx = FxRates.Resolve(connection, transaction, _provider, companyId,
                entry.CurrencyCode, entry.EntryDate, entry.ExchangeRate);
            var hasLineBase = PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entry_lines", "base_debit");
            var hasInvoiceRef = PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entry_lines", "invoice_ref");
            var hasHeaderBase = PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entries", "base_currency_code");

            // The document number is the entry's identity (windows load by
            // it) and is deliberately NOT updated.
            await using (var update = CreateCommand(connection, transaction,
                hasHeaderBase
                    ? "UPDATE journal_entries SET entry_date = @date, description = @description, reference_number = @reference, currency_code = @currency, exchange_rate = @rate, fiscal_period_id = @period, base_currency_code = @baseCurrency WHERE journal_entry_id = @id AND company_id = @company AND status = @draft"
                    : "UPDATE journal_entries SET entry_date = @date, description = @description, reference_number = @reference, currency_code = @currency, exchange_rate = @rate, fiscal_period_id = @period WHERE journal_entry_id = @id AND company_id = @company AND status = @draft"))
            {
                Add(update, "@date", entryDateValue);
                Add(update, "@description", entry.Description);
                Add(update, "@reference", (object?)entry.ReferenceNumber ?? DBNull.Value);
                Add(update, "@currency", entry.CurrencyCode);
                Add(update, "@rate", fx.Rate);
                Add(update, "@period", _provider == "PostgreSQL" ? (object)Guid.Parse(periodId) : periodId);
                if (hasHeaderBase)
                    Add(update, "@baseCurrency", (object?)fx.BaseCurrency ?? DBNull.Value);
                Add(update, "@id", FormatGuid(journalEntryId));
                Add(update, "@company", FormatGuid(companyId));
                Add(update, "@draft", (int)JournalEntryStatus.Draft);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Journal entry changed while it was being updated.");
            }

            await using (var deleteLines = CreateCommand(connection, transaction,
                "DELETE FROM journal_entry_lines WHERE journal_entry_id = @id"))
            {
                Add(deleteLines, "@id", FormatGuid(journalEntryId));
                await deleteLines.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var baseAmounts = FxRates.ConvertBalanced(
                entry.Lines.Select(l => (l.Debit, l.Credit)).ToList(), fx.Rate);
            var lineNumber = 0;
            foreach (var line in entry.Lines)
            {
                await using var command = CreateCommand(connection, transaction,
                    (hasLineBase
                        ? "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note, base_debit, base_credit, exchange_rate"
                        : "INSERT INTO journal_entry_lines (journal_entry_id, line_number, account_id, debit, credit, cost_center, note")
                    + (hasInvoiceRef ? ", invoice_ref" : string.Empty)
                    + (hasLineBase ? ") VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note, @baseDebit, @baseCredit, @rate" : ") VALUES (@id, @line, @account, @debit, @credit, @costCenter, @note")
                    + (hasInvoiceRef ? ", @invoiceRef)" : ")"));
                Add(command, "@id", FormatGuid(journalEntryId));
                Add(command, "@line", ++lineNumber);
                Add(command, "@account", FormatGuid(line.AccountId));
                Add(command, "@debit", line.Debit);
                Add(command, "@credit", line.Credit);
                Add(command, "@costCenter", (object?)line.CostCenter ?? DBNull.Value);
                Add(command, "@note", (object?)line.Note ?? DBNull.Value);
                if (hasInvoiceRef)
                    Add(command, "@invoiceRef", (object?)line.InvoiceRef ?? DBNull.Value);
                if (hasLineBase)
                {
                    Add(command, "@baseDebit", baseAmounts[lineNumber - 1].BaseDebit);
                    Add(command, "@baseCredit", baseAmounts[lineNumber - 1].BaseCredit);
                    Add(command, "@rate", fx.Rate);
                }
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var updateAuditDetails = entry.Classification is null
                ? "Draft updated"
                : $"Draft updated; source={entry.Classification.SourceKind}; nature={entry.Classification.Nature}; reportClass={entry.Classification.ReportClass}";
            await AddAuditAsync(connection, transaction, journalEntryId, 4, userId, updateAuditDetails, cancellationToken).ConfigureAwait(false);
            await SaveAccountingClassificationAsync(connection, transaction, companyId, journalEntryId, entry.Classification, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    public async Task<IReadOnlyList<BudgetWarning>> PostAsync(Guid journalEntryId, string userId, CancellationToken cancellationToken = default)
    {
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        // Phase B 055: BudgetGuard fills this sink with Stop violations
        // before throwing; the Blocked events are recorded after the
        // rollback below (an in-transaction row would roll back too).
        var budgetBlocked = new List<BudgetViolation>();
        IReadOnlyList<BudgetWarning> budgetWarnings = Array.Empty<BudgetWarning>();
        Guid companyId = Guid.Empty;
        try
        {
            DateOnly entryDate;
            string entryCurrency = "SAR";
            decimal entryRate = 1m;
            string storedPeriodId;
            await using (var header = CreateCommand(connection, transaction,
                "SELECT company_id, entry_date, currency_code, exchange_rate, fiscal_period_id FROM journal_entries WHERE journal_entry_id = @id"))
            {
                Add(header, "@id", FormatGuid(journalEntryId));
                await using var reader = await header.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("Journal entry was not found.");
                companyId = Guid.Parse(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
                entryDate = _provider == "PostgreSQL"
                    ? reader.GetFieldValue<DateOnly>(1)
                    : DateOnly.Parse(Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!, CultureInfo.InvariantCulture);
                if (!reader.IsDBNull(2)) entryCurrency = reader.GetString(2);
                if (!reader.IsDBNull(3)) entryRate = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture);
                storedPeriodId = reader.IsDBNull(4) ? string.Empty : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture)!;
            }

            // Revalidate the fiscal period at the moment of posting, not only
            // when the draft was saved. This uses the same resolver as
            // document-to-GL posting and rejects drafts whose period closed
            // or no longer matches the journal date.
            if (string.IsNullOrWhiteSpace(storedPeriodId))
                throw new InvalidOperationException("Journal entry has no assigned fiscal period.");
            GlPosting.EnsureOpsLock(connection, transaction, _provider, companyId, entryDate, userId);
            var openPeriodId = GlPosting.ResolveOpenPeriod(
                connection, transaction, _provider, companyId, entryDate);
            if (Guid.Parse(openPeriodId) != Guid.Parse(storedPeriodId))
                throw new InvalidOperationException("The journal fiscal period is no longer open for its entry date.");

            await using (var check = CreateCommand(connection, transaction,
                "SELECT COUNT(*), COALESCE(SUM(debit), 0), COALESCE(SUM(credit), 0) FROM journal_entry_lines WHERE journal_entry_id = @id"))
            {
                Add(check, "@id", FormatGuid(journalEntryId));
                await using var reader = await check.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)) throw new InvalidOperationException("Unable to validate journal lines.");
                var count = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                var debit = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
                var credit = Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture);
                if (count < 2 || debit <= 0 || debit != credit)
                    throw new InvalidOperationException("Only a balanced journal entry with at least two lines can be posted.");
            }

            // Step 7 (J-5): balance must ALSO hold in base currency.
            // Lines written by the current save paths always carry base
            // amounts; a legacy draft whose lines still lack them is
            // healed here from the header rate (the same conversion the
            // 062 backfill applies), inside the posting transaction.
            // A stored base imbalance (e.g. lines converted at mixed
            // rates that do not net) fails the posting with ACC-5001 —
            // mixed-rate entries must balance in base, by definition.
            if (PartyLedger.ColumnExists(connection, transaction, _provider, "journal_entry_lines", "base_debit"))
            {
                long missingBase;
                await using (var missing = CreateCommand(connection, transaction,
                    "SELECT COUNT(*) FROM journal_entry_lines WHERE journal_entry_id = @id AND base_debit IS NULL"))
                {
                    Add(missing, "@id", FormatGuid(journalEntryId));
                    missingBase = Convert.ToInt64(await missing.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
                }
                if (missingBase > 0)
                {
                    var fx = FxRates.Resolve(connection, transaction, _provider, companyId, entryCurrency, entryDate, entryRate);
                    var stored = await LoadCostLinesAsync(connection, transaction, companyId, journalEntryId, cancellationToken).ConfigureAwait(false);
                    var healed = FxRates.ConvertBalanced(stored.Select(l => (l.Debit, l.Credit)).ToList(), fx.Rate);
                    for (var i = 0; i < stored.Count; i++)
                    {
                        await using var heal = CreateCommand(connection, transaction,
                            "UPDATE journal_entry_lines SET base_debit = @bd, base_credit = @bc, exchange_rate = @rate WHERE journal_entry_id = @id AND line_number = @line");
                        Add(heal, "@bd", healed[i].BaseDebit);
                        Add(heal, "@bc", healed[i].BaseCredit);
                        Add(heal, "@rate", fx.Rate);
                        Add(heal, "@id", FormatGuid(journalEntryId));
                        Add(heal, "@line", stored[i].LineNumber);
                        await heal.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                await using var baseCheck = CreateCommand(connection, transaction,
                    "SELECT COALESCE(SUM(base_debit), 0), COALESCE(SUM(base_credit), 0) FROM journal_entry_lines WHERE journal_entry_id = @id");
                Add(baseCheck, "@id", FormatGuid(journalEntryId));
                await using var baseReader = await baseCheck.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                if (!await baseReader.ReadAsync(cancellationToken).ConfigureAwait(false)) throw new InvalidOperationException("Unable to validate journal base amounts.");
                var baseDebit = Convert.ToDecimal(baseReader.GetValue(0), CultureInfo.InvariantCulture);
                var baseCredit = Convert.ToDecimal(baseReader.GetValue(1), CultureInfo.InvariantCulture);
                if (baseDebit <= 0 || baseDebit != baseCredit)
                    throw new AppError(ErrorCodes.JournalNotBalanced,
                        "Journal entry debit and credit totals must balance in base currency.");
            }

            // J-3 (Step 3): cost-center validation is shared with document
            // postings (GlPosting.ApplyCostCenters): unknown cost centers
            // fail with ACC-5009 and cost_required accounts without a
            // center fail with ACC-5010, inside the posting transaction.
            var postLines = await LoadCostLinesAsync(connection, transaction, companyId, journalEntryId, cancellationToken).ConfigureAwait(false);
            GlPosting.ApplyCostCenters(connection, transaction, _provider, companyId, journalEntryId, entryDate, postLines, enforceValidation: true);

            // Phase B 055: BudgetGuard, beside the cost splits it reads —
            // a Stop (ACC-5018/5019) throws here and the whole posting
            // rolls back, leaving the entry Draft; Warn warnings are
            // returned to the caller after the commit.
            budgetWarnings = BudgetGuard.Check(connection, transaction, _provider,
                companyId, journalEntryId, userId, budgetBlocked);

            // The JV/RCV/PAY source number remains traceable, while the
            // immutable central JRN number is assigned only at posting.
            // Both the number and status transition share this transaction.
            string? sourceDocumentNumber = null;
            string? sourceSeries = null;
            await using (var source = CreateCommand(connection, transaction,
                "SELECT document_number FROM journal_entries WHERE journal_entry_id = @id"))
            {
                Add(source, "@id", FormatGuid(journalEntryId));
                sourceDocumentNumber = Convert.ToString(
                    await source.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
            }
            if (string.IsNullOrWhiteSpace(sourceDocumentNumber))
            {
                await using var company = CreateCommand(connection, transaction,
                    "SELECT company_code FROM companies WHERE CAST(company_id AS TEXT) = @company");
                Add(company, "@company", FormatGuid(companyId));
                var companyCode = Convert.ToString(
                    await company.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
                if (string.IsNullOrWhiteSpace(companyCode))
                    throw new InvalidOperationException("The company code is required to allocate the JV source number.");
                sourceDocumentNumber = SequenceAllocator.AllocateSeriesNumber(
                    connection, transaction, _provider == "PostgreSQL", companyCode, "JV");
            }
            var dash = sourceDocumentNumber.IndexOf('-');
            sourceSeries = dash > 0 ? sourceDocumentNumber[..dash] : null;
            if (sourceSeries is not ("JV" or "RCV" or "PAY"))
                throw new InvalidOperationException("A manual journal or cash voucher must have a valid JV, RCV, or PAY source number before posting.");

            if (!PartyLedger.TableExists(connection, transaction, _provider, "journal_entry_classifications"))
                throw new InvalidOperationException("Accounting classification schema is missing. Apply migration 170_source_aware_accounting_classification.sql.");

            string? storedSourceKind;
            await using (var classification = CreateCommand(connection, transaction,
                "SELECT source_kind FROM journal_entry_classifications WHERE company_id = @company AND journal_entry_id = @id"))
            {
                Add(classification, "@company", FormatGuid(companyId));
                Add(classification, "@id", FormatGuid(journalEntryId));
                storedSourceKind = Convert.ToString(
                    await classification.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                    CultureInfo.InvariantCulture);
            }

            var classificationMatchesSource = sourceSeries switch
            {
                "RCV" => storedSourceKind is "CustomerReceipt" or "CashReceipt",
                "PAY" => storedSourceKind is "SupplierPayment" or "CashPayment",
                "JV" => storedSourceKind == "JournalVoucher",
                _ => false
            };
            if (!classificationMatchesSource)
                throw new InvalidOperationException("Choose a valid accounting transaction nature before posting this voucher.");

            var centralNumber = SequenceAllocator.AllocateJournalNumber(
                connection, transaction, _provider == "PostgreSQL", companyId, storedPeriodId);
            await using (var update = CreateCommand(connection, transaction, """
                UPDATE journal_entries
                SET document_number = @centralNumber,
                    source_doc_type = @sourceType,
                    source_doc_id = @sourceId,
                    source_doc_no = @sourceNumber,
                    status = @posted,
                    posted_by = @actor,
                    posted_at = CURRENT_TIMESTAMP
                WHERE journal_entry_id = @id AND status = @draft
                """))
            {
                Add(update, "@centralNumber", centralNumber);
                Add(update, "@sourceType", sourceSeries);
                Add(update, "@sourceId", FormatGuid(journalEntryId));
                Add(update, "@sourceNumber", sourceDocumentNumber);
                Add(update, "@posted", (int)JournalEntryStatus.Posted);
                Add(update, "@actor", userId.Trim());
                Add(update, "@id", FormatGuid(journalEntryId));
                Add(update, "@draft", (int)JournalEntryStatus.Draft);
                if (await update.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) != 1)
                    throw new InvalidOperationException("Journal entry was not found or is not in draft status.");
            }
            await AddAuditAsync(connection, transaction, journalEntryId, 2, userId, "Journal posted", cancellationToken).ConfigureAwait(false);

            // Step 4 settlement (sweep B-03): a cash voucher saved with a
            // resolved party carries a voucher_party_links row (migration
            // 061). Posting the voucher writes the party_ledger settlement
            // entry INSIDE this transaction — credit for a customer, debit
            // for a supplier — linked back to this journal entry so the
            // shared reversal core can mirror it symmetrically.
            if (PartyLedger.TableExists(connection, transaction, _provider, "voucher_party_links"))
            {
                string? linkCompany = null, linkKind = null, linkDocKind = null, linkDocNo = null, linkCurrency = null;
                long linkParty = 0;
                decimal linkAmount = 0m;
                // Supplier advances (migration 110): the link may flag the
                // voucher as an advance against one PO. Fixtures predating
                // 095 have no advance columns and simply never advance.
                var hasAdvanceCols = PartyLedger.ColumnExists(connection, transaction, _provider, "voucher_party_links", "po_doc_id");
                long? linkPoDocId = null;
                var linkIsAdvance = false;
                await using (var link = CreateCommand(connection, transaction,
                    "SELECT company_id, party_kind, party_id, doc_kind, doc_no, amount, currency_code"
                    + (hasAdvanceCols ? ", po_doc_id, is_advance" : "")
                    + " FROM voucher_party_links WHERE journal_entry_id = @id"))
                {
                    Add(link, "@id", FormatGuid(journalEntryId));
                    await using var reader = await link.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        linkCompany = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                        linkKind = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
                        linkParty = Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture);
                        linkDocKind = Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture);
                        linkDocNo = Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture);
                        linkAmount = Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture);
                        linkCurrency = reader.IsDBNull(6) ? "SAR" : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture);
                        if (hasAdvanceCols)
                        {
                            linkPoDocId = reader.IsDBNull(7) ? null : Convert.ToInt64(reader.GetValue(7), CultureInfo.InvariantCulture);
                            linkIsAdvance = !reader.IsDBNull(8) && Convert.ToBoolean(reader.GetValue(8), CultureInfo.InvariantCulture);
                        }
                    }
                }

                if (linkCompany is not null && linkKind is not null && linkAmount > 0)
                {
                    await using (var companyCheck = CreateCommand(connection, transaction,
                        "SELECT company_id FROM companies WHERE company_code = @code"))
                    {
                        Add(companyCheck, "@code", linkCompany.Trim());
                        var linkedCompany = await companyCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                        if (linkedCompany is null or DBNull
                            || !Guid.TryParse(Convert.ToString(linkedCompany, CultureInfo.InvariantCulture), out var linkedCompanyId)
                            || linkedCompanyId != companyId)
                            throw new InvalidOperationException("The voucher party link belongs to a different company.");
                    }

                    var isCustomerRefund = linkDocKind == "PAY" && linkKind == "C";
                    if (!((linkDocKind == "RCV" && linkKind == "C")
                        || (linkDocKind == "PAY" && linkKind == "S")
                        || isCustomerRefund))
                        throw new InvalidOperationException(
                            "Receipt vouchers must be linked to customers; payment vouchers must be linked to suppliers or be classified as customer refunds.");

                    await using (var partyCheck = CreateCommand(connection, transaction,
                        "SELECT COUNT(*) FROM parties WHERE company_id = @company AND kind = @kind AND ledger_id = @party AND is_deleted = " + (_provider == "PostgreSQL" ? "FALSE" : "0")))
                    {
                        Add(partyCheck, "@company", linkCompany.Trim());
                        Add(partyCheck, "@kind", linkKind);
                        Add(partyCheck, "@party", linkParty);
                        if (Convert.ToInt64(await partyCheck.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture) != 1)
                            throw new InvalidOperationException("The linked customer or supplier no longer exists in this company.");
                    }

                    // Advance exception (Y1): a PAY voucher flagged as an
                    // advance must name a live PO of THIS company whose
                    // supplier is the linked party; its settlement debit
                    // then goes to Advances to Suppliers (1215), never to
                    // AP control (2201) — the money is a prepayment asset
                    // until PayRecWin allocation clears it against an
                    // invoice of that same PO.
                    if (linkIsAdvance)
                    {
                        if (linkDocKind != "PAY" || linkKind != "S" || linkPoDocId is null)
                            throw new AppError(ErrorCodes.AdvancePurchaseOrderMismatch,
                                "A supplier advance must be a payment voucher linked to a purchase order.", linkDocNo ?? string.Empty);
                        await using var po = CreateCommand(connection, transaction,
                            "SELECT party_id, status FROM purchase_documents WHERE doc_id = @po AND doc_kind = 'PO' AND "
                            + (_provider == "PostgreSQL" ? "is_deleted = FALSE" : "is_deleted = 0")
                            + " AND CAST(company_id AS TEXT) IN (@companyCode, @companyGuid)");
                        Add(po, "@po", linkPoDocId.Value);
                        Add(po, "@companyCode", linkCompany.Trim());
                        Add(po, "@companyGuid", FormatGuid(companyId));
                        await using var poReader = await po.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                        if (!await poReader.ReadAsync(cancellationToken).ConfigureAwait(false)
                            || poReader.IsDBNull(0)
                            || Convert.ToInt64(poReader.GetValue(0), CultureInfo.InvariantCulture) != linkParty
                            || !string.Equals(Convert.ToString(poReader.GetValue(1), CultureInfo.InvariantCulture), "Posted", StringComparison.OrdinalIgnoreCase))
                            throw new AppError(ErrorCodes.AdvancePurchaseOrderMismatch,
                                $"The advance purchase order '{linkPoDocId.Value}' is not a posted purchase order of the linked supplier in this company.", linkPoDocId.Value.ToString(CultureInfo.InvariantCulture));
                    }

                    // Stage 2: a customer receipt voucher must settle
                    // through the customer's own settlement account when
                    // configured (SAL-7031 when configured but not
                    // postable), else the 1201 control account — the
                    // account their invoices debit.
                    var controlAccount = linkIsAdvance
                        ? GlAccounts.SupplierAdvances
                        : linkKind == "C"
                            ? GlPosting.ResolveCustomerAccount(connection, transaction, _provider,
                                companyId, linkCompany, linkParty, null)
                            : GlAccounts.Payable;
                    decimal totalDebit, totalCredit, controlDebit, controlCredit;
                    await using (var control = CreateCommand(connection, transaction, """
                        SELECT COALESCE(SUM(l.debit), 0), COALESCE(SUM(l.credit), 0),
                               COALESCE(SUM(CASE WHEN a.account_code = @account THEN l.debit ELSE 0 END), 0),
                               COALESCE(SUM(CASE WHEN a.account_code = @account THEN l.credit ELSE 0 END), 0)
                        FROM journal_entry_lines l
                        INNER JOIN chart_of_accounts a
                            ON a.account_id = l.account_id AND a.company_id = @company
                        WHERE l.journal_entry_id = @journal
                        """))
                    {
                        Add(control, "@company", FormatGuid(companyId));
                        Add(control, "@journal", FormatGuid(journalEntryId));
                        Add(control, "@account", controlAccount);
                        await using var controlReader = await control.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                        if (!await controlReader.ReadAsync(cancellationToken).ConfigureAwait(false))
                            throw new InvalidOperationException("The party control account could not be validated on the voucher.");
                        totalDebit = Convert.ToDecimal(controlReader.GetValue(0), CultureInfo.InvariantCulture);
                        totalCredit = Convert.ToDecimal(controlReader.GetValue(1), CultureInfo.InvariantCulture);
                        controlDebit = Convert.ToDecimal(controlReader.GetValue(2), CultureInfo.InvariantCulture);
                        controlCredit = Convert.ToDecimal(controlReader.GetValue(3), CultureInfo.InvariantCulture);
                    }

                    var controlAmount = isCustomerRefund || linkKind == "S" ? controlDebit : controlCredit;
                    var wrongSideAmount = isCustomerRefund || linkKind == "S" ? controlCredit : controlDebit;
                    var voucherAmount = isCustomerRefund || linkKind == "S" ? totalDebit : totalCredit;
                    if (Math.Abs(voucherAmount - linkAmount) > 0.005m
                        || Math.Abs(controlAmount - linkAmount) > 0.005m
                        || wrongSideAmount > 0.005m)
                        throw new InvalidOperationException(
                            $"The voucher must post exactly {linkAmount:N2} to the supplier/customer control account {controlAccount} on the settlement side before it can update the party ledger.");

                    var (debit, credit) = isCustomerRefund
                        ? (linkAmount, 0m)
                        : PartyLedger.SettlementSides(linkKind, linkAmount);
                    // Step 7: the settlement inherits the voucher's own
                    // currency + header rate, so its base amount is the
                    // converted amount, never the raw foreign sum.
                    // An advance writes its party-ledger entry under the
                    // ADV kind against the advance account's settlement:
                    // the supplier statement shows the debit (prepayment)
                    // entry, and PayRecWin offers it as an advance source
                    // — never as a normal AP payment.
                    PartyLedger.WriteEntry(connection, transaction, _provider,
                        linkCompany, linkKind, linkParty, linkIsAdvance ? "ADV" : linkDocKind, null, linkDocNo,
                        entryDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        debit, credit, linkCurrency ?? entryCurrency,
                        linkIsAdvance ? "Supplier advance" : "Cash voucher settlement",
                        journalEntryId.ToString("D"),
                        exchangeRate: entryRate);
                }
            }

            GlPosting.SyncInstallmentScheduleFromReceipt(
                connection, transaction, _provider, journalEntryId, userId, reversing: false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return budgetWarnings;
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            var recordFailure = await TryRecordBudgetBlockedAsync(connection, companyId, userId, budgetBlocked).ConfigureAwait(false);
            if (recordFailure is not null && ex is AppError appError)
                throw new AppError(appError.Code, appError.Message, recordFailure, appError.Args.ToArray());
            throw;
        }
    }

    public async Task<Guid> ReverseAsync(Guid journalEntryId, string userId, string? details = null, CancellationToken cancellationToken = default)
    {
        if (journalEntryId == Guid.Empty) throw new ArgumentException("Journal entry is required.", nameof(journalEntryId));
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));

        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // The reversal core is shared with document cancellations
            // (GlPosting.ReverseInTransaction): identical semantics —
            // mirrored lines, source-period check, source columns copied,
            // cost splits recorded without re-validation.
            var reversalId = GlPosting.ReverseInTransaction(connection, transaction, _provider, journalEntryId, userId, details);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return reversalId;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Posts a source document to the GL inside its own transaction
    /// (Fix Phase Step 3): balanced entry, source-document link, real
    /// document number returned. Used by document repositories that own
    /// no transaction of their own; repositories that DO own one call
    /// GlPosting.PostInTransaction directly so document + entry commit
    /// atomically.
    /// </summary>
    public async Task<GlPostingResult> PostDocumentAsync(GlDocumentRequest request, string userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));
        await using var connection = CreateConnection();
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var budgetBlocked = new List<BudgetViolation>();
        try
        {
            var result = GlPosting.PostInTransaction(connection, transaction, _provider, request, userId, budgetBlocked);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (Exception ex)
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            var recordFailure = await TryRecordBudgetBlockedAsync(connection, request.CompanyId, userId, budgetBlocked).ConfigureAwait(false);
            if (recordFailure is not null && ex is AppError appError)
                throw new AppError(appError.Code, appError.Message, recordFailure, appError.Args.ToArray());
            throw;
        }
    }

    /// <summary>Phase B 055: records BudgetGuard Blocked events after a
    /// refused posting rolled back (the events table is the audit of
    /// every block; an in-transaction row would have rolled back with
    /// the posting). Returns the recording failure, if any, instead of
    /// throwing it: the caller attaches it to the refusal's AppError as
    /// the inner exception, so a failed audit write never masks the
    /// refusal itself.</summary>
    private async Task<Exception?> TryRecordBudgetBlockedAsync(
        DbConnection connection, Guid companyId, string userId,
        List<BudgetViolation> violations)
    {
        if (violations.Count == 0 || companyId == Guid.Empty)
            return null;
        try
        {
            await using var eventsTx = await connection.BeginTransactionAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                BudgetGuard.RecordBlockedEvents(connection, eventsTx, _provider, companyId, userId, violations);
                await eventsTx.CommitAsync(CancellationToken.None).ConfigureAwait(false);
                return null;
            }
            catch
            {
                await eventsTx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                throw;
            }
        }
        catch (Exception recordEx)
        {
            return recordEx;
        }
    }

    /// <summary>Loads an entry's lines with account code + cost_required
    /// for the shared cost-center validation.</summary>
    private async Task<List<GlPosting.CostLine>> LoadCostLinesAsync(
        DbConnection connection, DbTransaction transaction, Guid companyId, Guid journalEntryId, CancellationToken cancellationToken)
    {
        var lines = new List<GlPosting.CostLine>();
        await using var load = CreateCommand(connection, transaction,
            "SELECT l.line_number, l.account_id, a.account_code, l.debit, l.credit, l.cost_center, COALESCE(a.cost_required, 0) FROM journal_entry_lines l LEFT JOIN chart_of_accounts a ON a.account_id = l.account_id AND a.company_id = @company WHERE l.journal_entry_id = @id ORDER BY l.line_number");
        Add(load, "@company", FormatGuid(companyId));
        Add(load, "@id", FormatGuid(journalEntryId));
        await using var reader = await load.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            lines.Add(new GlPosting.CostLine(
                Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                Guid.Parse(Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)!),
                reader.IsDBNull(2) ? string.Empty : reader.GetString(2),
                Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                Convert.ToBoolean(reader.GetValue(6), CultureInfo.InvariantCulture)));
        }
        return lines;
    }

    private async Task AddAuditAsync(DbConnection connection, DbTransaction transaction, Guid entryId, int eventType, string actor, string? details, CancellationToken cancellationToken)
    {
        await using var command = CreateCommand(connection, transaction,
            "INSERT INTO journal_audit_events (journal_entry_id, event_type, actor, details) VALUES (@id, @type, @actor, @details)");
        Add(command, "@id", FormatGuid(entryId));
        Add(command, "@type", eventType);
        Add(command, "@actor", actor.Trim());
        Add(command, "@details", (object?)details ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Allocates a source voucher number (JV, RCV or PAY) independently,
    /// or the central JRN number when explicitly requested. All counters
    /// are company-scoped, continuous and updated transactionally.
    /// </summary>
    /// <summary>Read-only preview for JV, RCV and PAY source voucher numbers.</summary>
    public string PreviewDocumentNumber(string companyCode, string seriesKey, DateOnly entryDate)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new ArgumentException("Company code is required.", nameof(companyCode));
        var key = seriesKey.Trim().ToUpperInvariant();
        if (key is not ("JV" or "RCV" or "PAY"))
            throw new ArgumentOutOfRangeException(nameof(seriesKey), "Only JV, RCV and PAY previews are supported.");
        using var connection = CreateConnection();
        connection.Open();
        using var transaction = connection.BeginTransaction();
        try
        {
            var isPg = _provider == "PostgreSQL";
            var defaults = new SequenceAllocator.SeriesConfig(key, 1, false, 1);
            var config = SequenceAllocator.ReadConfig(connection, transaction, isPg, companyCode.Trim(), key, defaults);
            var companyCommand = CreateCommand(connection, transaction,
                "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @code");
            Add(companyCommand, "@code", companyCode.Trim());
            var companyId = Convert.ToString(companyCommand.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (string.IsNullOrWhiteSpace(companyId))
                throw new InvalidOperationException("The company could not be resolved for voucher numbering.");

            long seed = SequenceAllocator.PeekMax(connection, transaction, companyCode, key);
            var pattern = config.Prefix + "-%";
            if (PartyLedger.TableExists(connection, transaction, _provider, "journal_entries"))
            {
                using var entries = CreateCommand(connection, transaction,
                    "SELECT document_number FROM journal_entries WHERE CAST(company_id AS TEXT) = @company AND document_number LIKE @pattern");
                Add(entries, "@company", companyId);
                Add(entries, "@pattern", pattern);
                using var reader = entries.ExecuteReader();
                while (reader.Read())
                {
                    var value = reader.IsDBNull(0) ? string.Empty : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
                    var dash = value.LastIndexOf('-');
                    if (dash >= 0 && long.TryParse(value.AsSpan(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var suffix))
                        seed = Math.Max(seed, suffix);
                }
            }
            if (key == "RCV" && PartyLedger.TableExists(connection, transaction, _provider, "purchase_documents"))
            {
                using var receipts = CreateCommand(connection, transaction,
                    "SELECT doc_no FROM purchase_documents WHERE CAST(company_id AS TEXT) IN (@company, @code) AND doc_kind = 'RCV' AND doc_no LIKE @pattern");
                Add(receipts, "@company", companyId);
                Add(receipts, "@code", companyCode.Trim());
                Add(receipts, "@pattern", pattern);
                using var reader = receipts.ExecuteReader();
                while (reader.Read())
                {
                    var value = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                    var dash = value.LastIndexOf('-');
                    if (dash >= 0 && long.TryParse(value.AsSpan(dash + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var suffix))
                        seed = Math.Max(seed, suffix);
                }
            }
            transaction.Commit();
            return SequenceAllocator.Format(config, 0, Math.Max(seed + 1, config.StartValue));
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    public string NextDocumentNumber(string companyCode, string seriesKey, DateOnly entryDate)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            throw new ArgumentException("Company code is required.", nameof(companyCode));
        if (string.IsNullOrWhiteSpace(seriesKey))
            throw new ArgumentException("Document series is required.", nameof(seriesKey));

        var normalizedSeries = seriesKey.Trim().ToUpperInvariant();
        var isPg = _provider == "PostgreSQL";
        using var connection = CreateConnection();
        connection.Open();
        string companyGuid;
        using (var resolve = CreateCommand(connection, null!,
            "SELECT CAST(company_id AS TEXT) FROM companies WHERE company_code = @code"))
        {
            Add(resolve, "@code", companyCode.Trim());
            companyGuid = Convert.ToString(resolve.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(companyGuid) || !Guid.TryParse(companyGuid, out var companyId))
            throw new AppError(ErrorCodes.NumberingAllocationFailed,
                $"Company '{companyCode.Trim()}' could not be resolved for journal number allocation.");

        using var transaction = connection.BeginTransaction();
        try
        {
            if (string.Equals(normalizedSeries, "JRN", StringComparison.Ordinal))
                throw new InvalidOperationException("JRN numbers are allocated only by the posting transaction and cannot be reserved from a window.");
            var number = SequenceAllocator.AllocateSeriesNumber(connection, transaction, isPg, companyCode, normalizedSeries);
            transaction.Commit();
            return number;
        }
        catch
        {
            transaction.Rollback();
            throw;
        }
    }

    private DbConnection CreateConnection() => _provider == "SQLite"
        ? new SqliteConnection(_connectionString)
        : new NpgsqlConnection(_connectionString);

    private static DbCommand CreateCommand(DbConnection connection, DbTransaction? transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static void Add(DbCommand command, string name, object value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }

    private object FormatGuid(Guid value) => _provider == "PostgreSQL" ? value : value.ToString();

    private static string NormalizeProvider(string provider) => provider.Trim().ToLowerInvariant() switch
    {
        "sqlite" or "sqlite3" => "SQLite",
        "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
        _ => throw new NotSupportedException($"Unsupported database provider '{provider}'. Use SQLite or PostgreSQL.")
    };
    private async Task SaveAccountingClassificationAsync(
        DbConnection connection,
        DbTransaction transaction,
        Guid companyId,
        Guid journalEntryId,
        AccountingClassificationResult? classification,
        CancellationToken cancellationToken)
    {
        if (classification is null)
            return;

        if (!PartyLedger.TableExists(connection, transaction, _provider, "journal_entry_classifications"))
            throw new InvalidOperationException("Accounting classification schema is missing. Apply migration 170_source_aware_accounting_classification.sql.");

        await using (var delete = CreateCommand(connection, transaction,
            "DELETE FROM journal_entry_classifications WHERE company_id = @company AND journal_entry_id = @journalId"))
        {
            Add(delete, "@company", FormatGuid(companyId));
            Add(delete, "@journalId", FormatGuid(journalEntryId));
            await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        await using var insert = CreateCommand(connection, transaction, """
            INSERT INTO journal_entry_classifications
                (journal_entry_id, company_id, source_kind, transaction_nature, report_class,
                 affects_profit_loss, included_in_sales_report, included_in_purchases_report, is_settlement,
                 settlement_source_type, settlement_source_id, settlement_source_number)
            VALUES
                (@journalId, @company, @sourceKind, @nature, @reportClass,
                 @profitLoss, @sales, @purchases, @settlement,
                 @settlementType, @settlementId, @settlementNumber)
            """);
        Add(insert, "@journalId", FormatGuid(journalEntryId));
        Add(insert, "@company", FormatGuid(companyId));
        Add(insert, "@sourceKind", classification.SourceKind.ToString());
        Add(insert, "@nature", classification.Nature.ToString());
        Add(insert, "@reportClass", classification.ReportClass.ToString());
        Add(insert, "@profitLoss", classification.AffectsProfitOrLoss);
        Add(insert, "@sales", classification.IncludedInSalesReport);
        Add(insert, "@purchases", classification.IncludedInPurchasesReport);
        Add(insert, "@settlement", classification.IsSettlement);
        Add(insert, "@settlementType", (object?)classification.SettlementSourceType ?? DBNull.Value);
        Add(insert, "@settlementId", (object?)classification.SettlementSourceId ?? DBNull.Value);
        Add(insert, "@settlementNumber", (object?)classification.SettlementSourceNumber ?? DBNull.Value);
        await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

}
