using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Views;

using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infra;
using ShouTech.Infrastructure;
namespace ShouTech.App.Services;

/// <summary>
/// Persistence for commercial invoices (sales / purchase).
/// Posted documents are immutable; corrections use returns (accounting standard).
/// </summary>
public static class InvRepo
{
    private static readonly string[] ManualServiceReasons = { "MANUAL_SERVICE_NO_RECEIPT" };
    private static readonly string[] ManualStockReasons = { "MANUAL_STOCK_INVOICE_NO_RECEIPT" };
    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;

    /// <summary>P1 legal hold: manual invoice documents freeze under
    /// hold exactly like chain documents. Guarded at every canonical
    /// mutation door of this repository — draft overwrite, posting
    /// (including the dedicated transfer/count engines and the
    /// delivery-linked chain route, via Post), invoice reversal and
    /// stock-document reversal — inside the caller's transaction
    /// where one exists, else a short read transaction before any
    /// reservation or compensating document is created.</summary>
    private static void GuardLegalHold(DbConnection connection, DbTransaction tx, InvDocKind kind, long docId)
    {
        if (docId <= 0) return;
        var table = kind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn
            or InvDocKind.PosSale or InvDocKind.Quotation
            ? DocArchive.SalesTable
            : DocArchive.PurchaseTable;
        DocArchive.GuardMutation(connection, tx, Provider, Company, table,
            docId.ToString(CultureInfo.InvariantCulture));
    }

    private static void GuardLegalHold(InvDocKind kind, long docId)
    {
        if (docId <= 0) return;
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        GuardLegalHold(connection, tx, kind, docId);
        tx.Commit();
    }

    /// <summary>Stage 3 residual (Man 2026-12-30, widened
    /// 2026-12-31): an invoice that carries a non-cancelled
    /// advanced installment plan — active OR completed — cannot be
    /// reversed, and a return linked to it cannot post, while the
    /// plan stands: a completed plan's voucher reflections and the
    /// invoice paid_amount would silently diverge exactly like an
    /// active plan's. Its collections must first be reversed from
    /// their vouchers and the plan deleted in the Installments
    /// window. Tracking-only (Independent) plans never block: they
    /// touch no money.</summary>
    private static void GuardAdvancedInstallmentPlan(string docTable, long docId)
    {
        if (docId <= 0 || string.IsNullOrWhiteSpace(Company)) return;
        var cs = DatabaseRuntime.GetConnectionString();
        if (cs is null) return;
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        if (!PartyLedger.TableExists(connection, tx, Provider, "installments")
            || !PartyLedger.ColumnExists(connection, tx, Provider, "installments", "mode"))
        { tx.Commit(); return; }
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText =
            "SELECT COUNT(*) FROM installments WHERE company_id = $company "
            + "AND mode = 'Advanced' AND status <> 'Cancelled' "
            + "AND CAST(is_deleted AS TEXT) IN ('0', 'false') "
            + "AND source_doc_table = $table AND source_doc_id = $doc";
        void Add(string name, object value)
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = name;
            parameter.Value = value;
            command.Parameters.Add(parameter);
        }
        Add("$company", Company.Trim());
        Add("$table", docTable);
        Add("$doc", docId);
        var count = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        tx.Commit();
        if (count > 0)
            throw new InvalidOperationException(
                "This invoice carries an advanced installment plan; reverse its collections from their vouchers and delete the plan in the Installments window before reversing the invoice or posting a return against it.");
    }

    /// <summary>AccessDenied audit row for a service-layer refusal on
    /// a POS invoice. A failed audit write is reported centrally and
    /// never changes the denial (PermServ.LogDenial pattern).</summary>
    private static void RecordDenialAudit(long docId, string? docNo, string? actor, string permission, string kindCode = "POS")
    {
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(cs)) return;
            DocEvents.RecordStandalone(Provider, cs, Company, "SALES", kindCode,
                docId, docNo, DocEventTypes.AccessDenied,
                string.IsNullOrWhiteSpace(actor) ? AppState.CurrentUser?.Username ?? string.Empty : actor.Trim(),
                $"permission={permission}");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "InvRepo.RecordDenialAudit");
        }
    }

    public static string NextDocNo(InvDocKind kind)
    {
        DocSchema.Ensure();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException(
                "A company database must be connected before allocating a document number.");

        try
        {
            using var connection = Open(cs);
            using var transaction = connection is SqliteConnection sqliteConnection
                ? sqliteConnection.BeginTransaction(deferred: false)
                : connection.BeginTransaction();
            var number = ResolveDocNo(connection, transaction, kind, allocate: true);
            transaction.Commit();
            return number;
        }
        catch (AppError)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "InvRepo.NextDocNo");
            throw new InvalidOperationException(
                "A new document number could not be allocated. Check the database connection and numbering configuration, then retry.",
                ex);
        }
    }

    /// <summary>Returns the next display value without advancing the counter.</summary>
    public static string PreviewDocNo(InvDocKind kind)
    {
        DocSchema.Ensure();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("A company database must be connected before previewing a document number.");
        using var connection = Open(cs);
        using var transaction = connection is SqliteConnection sqliteConnection
            ? sqliteConnection.BeginTransaction(deferred: false)
            : connection.BeginTransaction();
        var number = ResolveDocNo(connection, transaction, kind, allocate: false);
        transaction.Commit();
        return number;
    }

    private static string AllocateDocNo(
        DbConnection connection,
        DbTransaction transaction,
        InvDocKind kind) => ResolveDocNo(connection, transaction, kind, allocate: true);

    private static string ResolveDocNo(
        DbConnection connection,
        DbTransaction transaction,
        InvDocKind kind,
        bool allocate)
    {
        var table = kind.IsSales() ? "sales_documents" : "purchase_documents";
        var prefix = kind switch
        {
            InvDocKind.SalesInvoice => "SAL",
            InvDocKind.SalesReturn => "SRT",
            InvDocKind.PosSale => "POS",
            InvDocKind.PurchaseInvoice => "PUR",
            InvDocKind.PurchaseReturn => "PRT",
            InvDocKind.StockIn => "ENT",
            InvDocKind.StockOut => "EXT",
            InvDocKind.StockTransfer => "TRN",
            InvDocKind.OpeningStock => "OPN",
            InvDocKind.InventoryCount => "CNT",
            InvDocKind.Quotation => "QUO",
            _ => "DOC"
        };
        var isPg = DatabaseRuntime.IsPostgreSql();
        // Series key = the kind code. The prefix and start floor remain
        // configurable; document numbering is continuous and unpadded.
        var config = SequenceAllocator.ReadConfig(
            connection, transaction, isPg, Company, prefix,
            SequenceAllocator.DefaultConfig(prefix));
        // Document families run one continuous company-scoped sequence.
        // Read numeric tails from legacy (PREFIX-YEAR-NNNN) and current
        // (PREFIX-N) numbers so upgrades never reissue a historical value.
        const int segmentYear = 0;
        long maximum = 0;
        using (var maxCommand = connection.CreateCommand())
        {
            maxCommand.Transaction = transaction;
            maxCommand.CommandText = $"""
                SELECT doc_no
                FROM {table}
                WHERE company_id = $company
                  AND doc_kind = $kind
                  AND doc_no LIKE $pattern;
                """;
            Add(maxCommand, "$company", Company);
            Add(maxCommand, "$kind", prefix);
            Add(maxCommand, "$pattern", $"{config.Prefix}-%");
            using var reader = maxCommand.ExecuteReader();
            while (reader.Read())
            {
                var existing = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                var lastDash = existing.LastIndexOf('-');
                if (lastDash >= 0
                    && long.TryParse(existing.AsSpan(lastDash + 1), NumberStyles.None,
                        CultureInfo.InvariantCulture, out var suffix))
                    maximum = Math.Max(maximum, suffix);
            }
        }
        maximum = Math.Max(maximum, SequenceAllocator.PeekMax(connection, transaction, Company, prefix));
        var floor = Math.Max(maximum, SequenceAllocator.PeekMax(connection, transaction, Company, prefix));
        var value = allocate
            ? SequenceAllocator.Allocate(connection, transaction, isPg, Company, prefix, segmentYear,
                maximum, config.StartValue - 1)
            : checked(floor + 1);
        if (value <= 0 || value > SequenceAllocator.MaxValue)
            throw new AppError(ErrorCodes.NumberingLimitReached,
                $"The '{prefix}' document sequence has reached its supported limit.");
        return SequenceAllocator.Format(config, segmentYear, value);
    }

    /// <summary>
    /// W7a: the acting user's price-override context, derived from the
    /// session permissions exactly like OrdWin's credit override — the
    /// context exists only when the user holds SALES.PRICE.OVERRIDE
    /// and/or SALES.DISCOUNT.OVERRIDE, and the guard audits its use.
    /// </summary>
    private static PriceOverrideContext? CurrentPriceOverride()
    {
        var actor = AppState.CurrentUser?.Username ?? string.Empty;
        if (string.IsNullOrWhiteSpace(actor))
            return null;
        var price = AppHost.Permissions.Has(PermCat.Sales.PriceOverride);
        var discount = AppHost.Permissions.Has(PermCat.Sales.DiscountOverride);
        return price || discount ? new PriceOverrideContext(actor, price, discount) : null;
    }

    /// <summary>
    /// W7a BXGY at native save: earned free quantities are appended as
    /// zero-price companion lines (stock + COGS move at zero revenue
    /// through StkPost, which values issues from the balance, never
    /// from the selling price). Regenerated companions are replaced,
    /// never doubled (the resolver's expansion rule).
    /// </summary>
    private static void ExpandBonusLines(DbConnection connection, DbTransaction tx, InvDoc doc)
    {
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var drafts = doc.Lines.Select(l => new CommercialLineDraft(
            l.ItemId, l.ItemCode, l.Description, l.Unit, l.Qty, l.UnitPrice,
            l.DiscountPct, l.TaxRate, l.WarehouseId, l.LineNo)).ToList();
        var expanded = SalesPriceResolver.Default.ExpandBonusLines(
            connection, tx, provider, Company, doc.PartyCode, drafts,
            doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            channel: "INVOICE");
        // ExpandBonusLines keeps the surviving originals first (in
        // order) and appends the free lines; rebuild the doc lines from
        // the surviving originals plus the appended companions.
        var surviving = new List<InvLine>();
        var paidItems = new HashSet<long>(doc.Lines
            .Where(l => l.ItemId is > 0 && l.UnitPrice > 0m)
            .Select(l => l.ItemId!.Value));
        foreach (var line in doc.Lines)
        {
            if (line.UnitPrice == 0m
                && ((line.ItemId is > 0 && paidItems.Contains(line.ItemId.Value))
                    || GroupPromotionMath.IsGeneratedGiftDescription(line.Description)))
                continue; // generated gift companions are regenerated below
            surviving.Add(line);
        }
        foreach (var free in expanded.Skip(surviving.Count))
        {
            surviving.Add(new InvLine
            {
                ItemId = free.ItemId,
                ItemCode = free.ItemCode ?? string.Empty,
                Description = free.Description,
                Unit = free.Unit ?? string.Empty,
                Qty = free.Qty,
                UnitPrice = 0m,
                DiscountPct = 0m,
                TaxRate = free.TaxRate,
                WarehouseId = free.WarehouseId is null ? null : (int?)free.WarehouseId,
            });
        }
        doc.Lines = surviving;
        doc.RenumberLines();
    }

    /// <summary>W7a guard for the native sales-invoice path (save + post).</summary>
    private static void ValidateSalesPrices(DbConnection connection, DbTransaction tx, InvDoc doc, long? docId)
    {
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        SalesPriceGuard.Validate(connection, tx, provider, Company, doc.KindCode, doc.DocNo, docId,
            doc.Lines.Select(l => new PriceGuardLine(
                l.LineNo, l.ItemId, l.ItemCode, l.Qty, l.UnitPrice, l.DiscountPct,
                IsBonusFree: l.UnitPrice == 0m &&
                    GroupPromotionMath.IsGeneratedGiftDescription(l.Description))).ToList(),
            CurrentPriceOverride());
    }

    /// <summary>
    /// Central tax-system governance for native documents: the
    /// document's tax system is resolved ONCE here — a return inherits
    /// its original invoice's system, an unnamed system falls back to
    /// the company's chosen (default active) system — and taxed lines
    /// missing a code inherit the original line's code (returns) or
    /// the code of the chosen system whose approved rate matches.
    /// Draft saves also align an explicit code's rate/mode to the
    /// system; posting never rewrites a stored rate (the register
    /// validation rejects a mismatch instead).
    /// </summary>
    private static void NormalizeTaxProgram(
        DbConnection connection, DbTransaction tx, InvDoc doc, bool hasTaxProgram,
        bool alignExplicitRates, bool persistLineCodes)
    {
        doc.TaxProgramCode = (doc.TaxProgramCode ?? string.Empty).Trim().ToUpperInvariant();
        if (!hasTaxProgram) return;

        var headerTable = doc.IsSalesSide ? "sales_documents" : "purchase_documents";
        var lineTable = doc.IsSalesSide ? "sales_document_lines" : "purchase_document_lines";
        var originalByLine = new Dictionary<int, (string Code, decimal Rate, string Mode)>();
        var originalByItem = new Dictionary<string, (string Code, decimal Rate, string Mode)>(StringComparer.OrdinalIgnoreCase);

        if (doc.Kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn &&
            doc.OriginalDocId is long originalId && originalId > 0)
        {
            using (var original = connection.CreateCommand())
            {
                original.Transaction = tx;
                original.CommandText = $"SELECT COALESCE(tax_program_code, '') FROM {headerTable} WHERE doc_id=$id AND is_deleted=0;";
                Add(original, "$id", originalId);
                var program = Convert.ToString(original.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(program))
                    doc.TaxProgramCode = program.Trim().ToUpperInvariant();
            }
            using var originalLines = connection.CreateCommand();
            originalLines.Transaction = tx;
            originalLines.CommandText = $"""
                SELECT line_no, COALESCE(item_code, ''), COALESCE(tax_code, ''),
                       COALESCE(tax_rate, 0), COALESCE(tax_calculation_mode, 'Exclusive')
                FROM {lineTable} WHERE doc_id=$id ORDER BY line_no;
                """;
            Add(originalLines, "$id", originalId);
            using var reader = originalLines.ExecuteReader();
            while (reader.Read())
            {
                var entry = (
                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? "Exclusive");
                originalByLine[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] = entry;
                var itemCode = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
                if (itemCode.Length > 0 && !originalByItem.ContainsKey(itemCode))
                    originalByItem[itemCode] = entry;
            }
        }

        if (doc.TaxProgramCode.Length == 0)
            doc.TaxProgramCode = ResolveDefaultTaxProgramCode(connection, tx);

        var codes = LoadProgramTaxCodes(connection, tx, doc.TaxProgramCode, doc.DocDate);
        foreach (var line in doc.Lines)
        {
            var taxed = line.TaxRate != 0m || line.LineTax != 0m || !string.IsNullOrWhiteSpace(line.TaxCode);
            if (!taxed) continue;

            if (string.IsNullOrWhiteSpace(line.TaxCode))
            {
                (string Code, decimal Rate, string Mode)? inherited = null;
                if (originalByLine.TryGetValue(line.LineNo, out var byLine) && byLine.Code.Length > 0)
                    inherited = byLine;
                else if (!string.IsNullOrWhiteSpace(line.ItemCode) &&
                         originalByItem.TryGetValue(line.ItemCode.Trim(), out var byItem) &&
                         byItem.Code.Length > 0)
                    inherited = byItem;

                if (inherited is { } source)
                {
                    line.TaxCode = source.Code;
                    line.TaxCalculationMode = source.Mode;
                    if (line.TaxRate == 0m) line.TaxRate = source.Rate;
                }
                else
                {
                    var byRate = codes.FirstOrDefault(c => c.Rate == line.TaxRate);
                    if (byRate.Code is not null)
                    {
                        line.TaxCode = byRate.Code;
                        line.TaxCalculationMode = byRate.Mode;
                    }
                }
                if (persistLineCodes && !string.IsNullOrWhiteSpace(line.TaxCode))
                {
                    using var update = connection.CreateCommand();
                    update.Transaction = tx;
                    update.CommandText = $"UPDATE {lineTable} SET tax_code=$code, tax_calculation_mode=$mode WHERE doc_id=$id AND line_no=$line;";
                    Add(update, "$code", line.TaxCode);
                    Add(update, "$mode", line.TaxCalculationMode);
                    Add(update, "$id", doc.DocId);
                    Add(update, "$line", line.LineNo);
                    update.ExecuteNonQuery();
                }
            }
            else if (alignExplicitRates)
            {
                var selected = codes.FirstOrDefault(c =>
                    string.Equals(c.Code, line.TaxCode.Trim(), StringComparison.OrdinalIgnoreCase));
                if (selected.Code is not null)
                {
                    line.TaxRate = selected.Rate;
                    line.TaxCalculationMode = selected.Mode;
                }
            }
        }

        if (codes.Count > 0)
        {
            var headerSelected = codes.FirstOrDefault(c =>
                string.Equals(c.Code, (doc.TaxCode ?? string.Empty).Trim(), StringComparison.OrdinalIgnoreCase));
            if (headerSelected.Code is not null)
            {
                doc.DefaultTaxRate = headerSelected.Rate;
            }
            else if (string.IsNullOrWhiteSpace(doc.TaxCode))
            {
                var firstLine = doc.Lines.FirstOrDefault(l => !string.IsNullOrWhiteSpace(l.TaxCode));
                if (firstLine is not null)
                {
                    doc.TaxCode = firstLine.TaxCode;
                    doc.DefaultTaxRate = firstLine.TaxRate;
                }
                else if (doc.DefaultTaxRate > 0m)
                {
                    var byRate = codes.FirstOrDefault(c => c.Rate == doc.DefaultTaxRate);
                    if (byRate.Code is not null) doc.TaxCode = byRate.Code;
                }
            }
        }
    }

    private static string ResolveDefaultTaxProgramCode(DbConnection connection, DbTransaction tx)
    {
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.TableExists(connection, tx, provider, "tax_programs"))
            return "DEFAULT";
        using var command = connection.CreateCommand();
        command.Transaction = tx;
        var activeValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
        command.CommandText = $"""
            SELECT program_code FROM tax_programs
            WHERE company_code=$company AND is_active={activeValue}
            ORDER BY is_default DESC, compounding_order, program_code
            LIMIT 1;
            """;
        Add(command, "$company", Company);
        var value = command.ExecuteScalar();
        return value is null or DBNull
            ? "DEFAULT"
            : (Convert.ToString(value, CultureInfo.InvariantCulture) ?? "DEFAULT").Trim().ToUpperInvariant();
    }

    private static List<(string? Code, decimal Rate, string Mode)> LoadProgramTaxCodes(
        DbConnection connection, DbTransaction tx, string programCode, DateTime docDate)
    {
        var codes = new List<(string? Code, decimal Rate, string Mode)>();
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.TableExists(connection, tx, provider, "company_tax_rules") ||
            !PartyLedger.TableExists(connection, tx, provider, "tax_programs"))
            return codes;

        using var command = connection.CreateCommand();
        command.Transaction = tx;
        var activeValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
        var dateExpression = DatabaseRuntime.IsPostgreSql() ? "CAST($date AS date)" : "$date";
        command.CommandText = $"""
            SELECT r.tax_code, COALESCE(r.rate, 0), COALESCE(r.calculation_mode, 'Exclusive')
            FROM company_tax_rules r
            INNER JOIN company_tax_settings s ON s.company_code = r.company_code
            LEFT JOIN tax_programs p ON p.company_code = r.company_code
              AND p.program_code = COALESCE(r.program_code, 'DEFAULT') AND p.is_active = {activeValue}
            WHERE r.company_code = $company
              AND s.tax_enabled = {activeValue}
              AND r.is_active = {activeValue}
              AND {(DatabaseRuntime.IsPostgreSql() ? "COALESCE(r.is_withholding, FALSE) = FALSE" : "COALESCE(r.is_withholding, 0) = 0")}
              AND COALESCE(r.program_code, 'DEFAULT') = $program
              AND r.country_code = CASE WHEN COALESCE(p.country_code, '') = '' THEN s.country_code ELSE p.country_code END
              AND COALESCE(r.data_status, 'USER_CONFIGURED') IN ('USER_CONFIGURED', 'VERIFIED', 'APPROVED')
              AND r.effective_from <= {dateExpression}
              AND (r.effective_to IS NULL OR r.effective_to >= {dateExpression})
            ORDER BY r.is_default DESC, r.effective_from DESC, r.tax_code;
            """;
        Add(command, "$company", Company);
        Add(command, "$program", programCode);
        Add(command, "$date", docDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        using var reader = command.ExecuteReader();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            var code = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
            if (code.Length == 0 || !seen.Add(code)) continue;
            codes.Add((code,
                Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "Exclusive"));
        }
        return codes;
    }

    /// <summary>Saves a draft document. When
    /// <paramref name="hasPermission"/> is supplied (every window
    /// path), overwriting an EXISTING POS draft is a manager action:
    /// it requires POS.INVOICE.CORRECT in this service layer, so an
    /// ordinary cashier who found the bill by search cannot edit it
    /// even if a window button was wrongly enabled; the manager edit
    /// is audited (Modified event, before/after totals) in the save
    /// transaction. A null predicate is the trusted internal path
    /// only (POS checkout completion adopting its own crash draft,
    /// reversal/return draft creation) — never a searched-invoice
    /// edit. Posted documents are refused for everyone above and by
    /// the status='Draft' update below: no silent edit exists.</summary>
    public static long SaveDraft(InvDoc doc, Func<string, bool>? hasPermission = null, string? actor = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Status != InvDocStatus.Draft)
            throw new InvalidOperationException("Only Draft documents can be overwritten. Posted or in-progress documents require reconciliation or a return document.");
        decimal? posDraftPriorTotal = null;
        if (doc.Kind == InvDocKind.PosSale && doc.DocId > 0 && hasPermission is not null)
        {
            var stored = Load(doc.DocId, InvDocKind.PosSale);
            if (stored is not null && stored.Status != InvDocStatus.Draft)
                throw new InvalidOperationException("Only Draft documents can be overwritten. Posted or in-progress documents require reconciliation or a return document.");
            if (!hasPermission(PermCat.Pos.InvoiceCorrect))
            {
                RecordDenialAudit(doc.DocId, doc.DocNo, actor, PermCat.Pos.InvoiceCorrect);
                throw new AppError(ErrorCodes.PermissionDenied,
                    $"Editing a POS invoice requires the manager permission '{PermCat.Pos.InvoiceCorrect}'.",
                    PermCat.Pos.InvoiceCorrect);
            }
            posDraftPriorTotal = stored?.GrandTotal;
        }
        if (doc.Kind == InvDocKind.SalesInvoice && doc.PaymentMethod == InvPaymentMethod.Credit &&
            (doc.PartyId is not long partyId || partyId <= 0 || string.IsNullOrWhiteSpace(doc.PartyName)))
            throw new InvalidOperationException("A customer must be selected for a credit sales invoice.");

        DocSchema.Ensure();
        doc.RenumberLines();
        // Line sanity for every kind: mixed-sign quantities/prices or
        // out-of-range discounts must never reach stock or GL posting.
        foreach (var line in doc.Lines)
        {
            if (line.Qty <= 0)
                throw new InvalidOperationException($"Line {line.LineNo}: quantity must be greater than zero.");
            if (line.UnitPrice < 0)
                throw new InvalidOperationException($"Line {line.LineNo}: unit price cannot be negative.");
            if (line.DiscountPct < 0 || line.DiscountPct > 100)
                throw new InvalidOperationException($"Line {line.LineNo}: discount must be between 0 and 100 percent.");
            if (line.TaxRate < 0)
                throw new InvalidOperationException($"Line {line.LineNo}: tax rate cannot be negative.");
        }
        doc.RecalcLineTaxesFromDefault();

        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var tx = connection is SqliteConnection sqliteConnection
            ? sqliteConnection.BeginTransaction(deferred: false)
            : connection.BeginTransaction();

        // Blank currency = open company currency, stored explicitly
        // (Man 2026-12-30, 2.11); missing company currency fails
        // closed here instead of persisting an assumed currency.
        doc.CurrencyCode = CoCcy.OrCompany(doc.CurrencyCode);

        var isSales = doc.IsSalesSide;
        var headerTable = isSales ? "sales_documents" : "purchase_documents";
        var lineTable = isSales ? "sales_document_lines" : "purchase_document_lines";
        GuardLegalHold(connection, tx, doc.Kind, doc.DocId);

        // Draft creation and edits are operational mutations too. Keep them
        // inside the same fiscal-period boundary as posting; quotations are
        // non-posting commercial offers and do not enter the operational ledgers.
        if (doc.Kind != InvDocKind.Quotation)
            StkPost.EnsurePeriodOpenForStock(connection, tx, doc.DocDate);

        if (doc.Kind == InvDocKind.OpeningStock)
            EnsureSingleOpeningStockDocument(connection, tx, doc.DocId);

        // W6 (migration 100): sales-return workflow stamps. Computed
        // here, at save time, from the line conditions and the company
        // settings, so every creation path (window, SrtRepo, POS,
        // reversals) stores a consistent inspection / approval state
        // that InvRepo.Post then enforces. Pre-100 databases (columns
        // absent) keep the legacy behaviour untouched.
        var w6Provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var hasW6Header = PartyLedger.ColumnExists(connection, tx, w6Provider, headerTable, "return_reason_code");
        var hasW6Lines = PartyLedger.ColumnExists(connection, tx, w6Provider, lineTable, "return_condition");
        // W5 (migration 102): export invoice header fields exist only
        // on the SALES header table; pre-102 databases keep the legacy
        // behaviour untouched.
        var hasExportHeader = isSales && PartyLedger.ColumnExists(connection, tx, w6Provider, headerTable, "is_export");
        // Line notes (migration 120): ride along when present.
        var hasLineNotes = PartyLedger.ColumnExists(connection, tx, w6Provider, lineTable, "notes");
        var hasMarkColor = PartyLedger.ColumnExists(connection, tx, w6Provider, lineTable, "mark_color");
        var hasTaxProgram = PartyLedger.ColumnExists(connection, tx, w6Provider, headerTable, "tax_program_code");
        // P0-3 (migration 222): insurance / print counter / doc UUID.
        var hasHomed = PartyLedger.ColumnExists(connection, tx, w6Provider, headerTable, "doc_uuid");
        if (hasHomed && string.IsNullOrWhiteSpace(doc.DocUuid))
            doc.DocUuid = Guid.NewGuid().ToString("D");
        if (doc.Kind == InvDocKind.SalesReturn && hasW6Header)
        {
            var settings = SrtRepo.ReadSettings(connection, tx);
            var needsInspection = doc.Lines.Any(l => l.ReturnCondition is "Quarantine" or "Damaged")
                || (settings.InspectionAmountThreshold is decimal threshold && doc.InvoiceValue >= threshold);
            if (doc.InspectionStatus != "Inspected")
                doc.InspectionStatus = needsInspection ? "PendingInspection" : "NotRequired";
            if (settings.ApprovalRequired)
            {
                // Editing an existing return voids any Approved stamp:
                // the approver approved other content. It returns to
                // PendingApproval for a fresh decision.
                doc.ApprovalStatus = "PendingApproval";
            }
            else if (doc.ApprovalStatus == "PendingApproval")
            {
                doc.ApprovalStatus = "NotRequired";
            }
            if (string.IsNullOrWhiteSpace(doc.ReturnSourceKind))
                doc.ReturnSourceKind = doc.NoInvoice ? "NONE" : "INV";
        }

        EnsureUniqueSupplierInvoiceReference(connection, tx, doc);

        // Group/item gifts are expanded for both sales invoices
        // and POS sales at the native save boundary. The sales-invoice
        // price guard remains specific to invoice entry; POS applies its
        // own cashier/supervisor discount authority.
        if (isSales && (doc.Kind is InvDocKind.SalesInvoice or InvDocKind.PosSale))
        {
            ExpandBonusLines(connection, tx, doc);
            if (doc.Kind == InvDocKind.SalesInvoice)
                ValidateSalesPrices(connection, tx, doc, doc.DocId > 0 ? doc.DocId : null);
        }

        // Central tax-system governance: resolve the document system
        // (returns inherit the original's; empty = company choice)
        // and fill taxed lines' missing codes before anything is
        // written, so every creation path persists the same system.
        NormalizeTaxProgram(connection, tx, doc, hasTaxProgram,
            alignExplicitRates: true, persistLineCodes: false);

        // Financial invoices must carry a positive account total.
        // Stock entry/exit documents are exempt: inventory only, with
        // no journal voucher. The check runs after bonus-line expansion
        // and tax normalization so it judges the exact total that would
        // be persisted.
        InvoiceTotalGuard.RequirePositiveTotal(doc.KindCode, doc.InvoiceValue, doc.DocNo);

        // Payment-method allocations (migration 189): when present
        // they are the settlement truth — PaidAmount is their
        // collected part and the legacy single PaymentMethod derives
        // from them for reports/filters, never the other way round.
        // Validation is exact against the total being persisted; a
        // stale set (lines edited after allocating) refuses the save
        // so the user reopens the payment window. Fresh rows resolve
        // for validation only and their stamps clear again — the
        // snapshot stamps at posting, from the definition then in
        // force; rows copied from a posted original (generated
        // reversal) keep their snapshot through the save.
        if (doc.PaymentAllocations.Count > 0)
        {
            doc.PaidAmount = InvPayAllocMath.Collected(doc.PaymentAllocations);
            if (InvPayAllocMath.Credit(doc.PaymentAllocations) > 0m &&
                doc.Kind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn &&
                (doc.PartyId is not long creditPartyId || creditPartyId <= 0))
                throw new InvalidOperationException(
                    "A customer must be selected when part of the invoice stays on account (credit).");
            var stampedBefore = doc.PaymentAllocations
                .Select(a => !string.IsNullOrWhiteSpace(a.GlAccountCode)).ToList();
            ResolveAllocations(connection, tx, doc, doc.InvoiceValue);
            for (var i = 0; i < doc.PaymentAllocations.Count; i++)
            {
                if (stampedBefore[i]) continue;
                doc.PaymentAllocations[i].GlAccountCode = null;
                doc.PaymentAllocations[i].CommissionAmount = 0m;
                doc.PaymentAllocations[i].CommissionAccountCode = null;
            }
            doc.PaymentMethod = doc.PaidAmount <= 0m
                ? InvPaymentMethod.Credit
                : doc.PaymentAllocations.All(a => a.IsCredit ||
                      string.Equals(a.MethodKind, "Cheque", StringComparison.OrdinalIgnoreCase))
                    ? InvPaymentMethod.Checks
                    : InvPaymentMethod.Cash;
        }

        long docId = doc.DocId;
        if (docId <= 0)
        {
            if (string.IsNullOrWhiteSpace(doc.DocNo))
                doc.DocNo = AllocateDocNo(connection, tx, doc.Kind);

            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                // W6 columns ride at the end of the column list when
                // migration 100 has been applied (see the stamp block
                // above); the parameter values are bound after
                // BindHeader under the same condition.
                var w6Columns = hasW6Header
                    ? ", return_reason_code, return_source_kind, no_invoice, inspection_status, approval_status"
                    : string.Empty;
                var w6Values = hasW6Header
                    ? ", $rreason, $rsource, $noinv, $insp, $appr"
                    : string.Empty;
                var exportColumns = hasExportHeader
                    ? ", is_export, incoterm, port_of_loading, port_of_discharge, country_of_origin, customs_ref, vessel_flight, gross_weight, net_weight"
                    : string.Empty;
                var exportValues = hasExportHeader
                    ? ", $isexp, $incoterm, $pload, $pdisch, $origin, $customs, $vessel, $grossw, $netw"
                    : string.Empty;
                var taxProgramColumns = hasTaxProgram ? ", tax_program_code" : string.Empty;
                var taxProgramValues = hasTaxProgram ? ", $tprog" : string.Empty;
                var homedColumns = hasHomed ? ", insurance_amount, print_count, doc_uuid" : string.Empty;
                var homedValues = hasHomed ? ", $insur, $prcnt, $duuid" : string.Empty;
                cmd.CommandText = $"""
                    INSERT INTO {headerTable}
                    (company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id,
                     warehouse_name, currency_code, exchange_rate, subtotal, discount_amount, extra_amount,
                     tax_amount, grand_total, paid_amount, status, tax_code, tax_rate, notes,
                     payment_method, receipt_no, reference_no, supplier_credit_note_ref, branch_name, sales_rep_name, cost_center,
                     party_account_name, goods_account_name,
                     original_doc_id, original_doc_kind, original_doc_no, journal_doc_no,
                     target_warehouse_id, target_warehouse_name, valid_till,
                     created_by, is_deleted{w6Columns}{exportColumns}{taxProgramColumns}{homedColumns})
                    VALUES
                    ($company, $kind, $no, $date, $party, $pcode, $pname, $wh,
                     $whname, $cur, $fx, $sub, $disc, $extra,
                     $tax, $grand, $paid, 'Draft', $tcode, $trate, $notes,
                     $pay, $receipt, $ref, $cnref, $branch, $rep, $cc,
                     $pacc, $gacc,
                     $origId, $origKind, $origNo, $jrn,
                     $twh, $twhname, $validTill,
                     $user, 0{w6Values}{exportValues}{taxProgramValues}{homedValues});
                    SELECT last_insert_rowid();
                    """;
                if (DatabaseRuntime.IsPostgreSql())
                {
                    cmd.CommandText = $"""
                        INSERT INTO {headerTable}
                        (company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id,
                         warehouse_name, currency_code, exchange_rate, subtotal, discount_amount, extra_amount,
                         tax_amount, grand_total, paid_amount, status, tax_code, tax_rate, notes,
                         payment_method, receipt_no, reference_no, supplier_credit_note_ref, branch_name, sales_rep_name, cost_center,
                         party_account_name, goods_account_name,
                         original_doc_id, original_doc_kind, original_doc_no, journal_doc_no,
                         target_warehouse_id, target_warehouse_name, valid_till,
                         created_by, is_deleted{w6Columns}{exportColumns}{taxProgramColumns}{homedColumns})
                        VALUES
                        ($company, $kind, $no, $date, $party, $pcode, $pname, $wh,
                         $whname, $cur, $fx, $sub, $disc, $extra,
                         $tax, $grand, $paid, 'Draft', $tcode, $trate, $notes,
                         $pay, $receipt, $ref, $cnref, $branch, $rep, $cc,
                         $pacc, $gacc,
                         $origId, $origKind, $origNo, $jrn,
                         $twh, $twhname, $validTill,
                         $user, 0{w6Values}{exportValues}{taxProgramValues}{homedValues})
                        RETURNING doc_id;
                        """;
                }
                BindHeader(cmd, doc);
                if (hasW6Header) BindW6Header(cmd, doc);
                if (hasExportHeader) BindExportHeader(cmd, doc);
                if (hasHomed) BindHomedHeader(cmd, doc);
                docId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
        }
        else
        {
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    UPDATE {headerTable} SET
                      doc_date=$date, party_id=$party, party_code=$pcode, party_name=$pname,
                      warehouse_id=$wh, warehouse_name=$whname,
                      currency_code=$cur, exchange_rate=$fx, subtotal=$sub,
                      discount_amount=$disc, extra_amount=$extra, tax_amount=$tax,
                      grand_total=$grand, paid_amount=$paid, tax_code=$tcode, tax_rate=$trate, notes=$notes,
                      payment_method=$pay, receipt_no=$receipt, reference_no=$ref, supplier_credit_note_ref=$cnref, branch_name=$branch,
                      sales_rep_name=$rep, cost_center=$cc, party_account_name=$pacc, goods_account_name=$gacc,
                      original_doc_id=$origId, original_doc_kind=$origKind, original_doc_no=$origNo, journal_doc_no=$jrn,
                      target_warehouse_id=$twh, target_warehouse_name=$twhname, valid_till=$validTill
                      {(hasW6Header ? ", return_reason_code=$rreason, return_source_kind=$rsource, no_invoice=$noinv, inspection_status=$insp, approval_status=$appr" : string.Empty)}
                      {(hasExportHeader ? ", is_export=$isexp, incoterm=$incoterm, port_of_loading=$pload, port_of_discharge=$pdisch, country_of_origin=$origin, customs_ref=$customs, vessel_flight=$vessel, gross_weight=$grossw, net_weight=$netw" : string.Empty)}
                      {(hasTaxProgram ? ", tax_program_code=$tprog" : string.Empty)}
                      {(hasHomed ? ", insurance_amount=$insur, doc_uuid=COALESCE(doc_uuid, $duuid)" : string.Empty)}
                    WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND status='Draft' AND is_deleted=0;
                    """;
                BindHeader(cmd, doc);
                if (hasW6Header) BindW6Header(cmd, doc);
                if (hasExportHeader) BindExportHeader(cmd, doc);
                if (hasHomed) BindHomedHeader(cmd, doc);
                Add(cmd, "$guid", ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company);
                Add(cmd, "$id", docId);
                var affected = cmd.ExecuteNonQuery();
                if (affected == 0)
                    throw new InvalidOperationException("Document not found or not editable.");
            }

            using (var del = connection.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = $"DELETE FROM {lineTable} WHERE doc_id=$id;";
                Add(del, "$id", docId);
                del.ExecuteNonQuery();
            }
        }

        // Approval integrity (native path): editing a Pending/Approved
        // sales draft voids the approval in the same transaction.
        if (isSales && doc.DocId > 0
            && PartyLedger.ColumnExists(connection, tx, w6Provider, headerTable, "approval_state"))
        {
            string? priorState = null; string? priorCompany = null;
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT approval_state, company_id FROM sales_documents WHERE doc_id=$id AND is_deleted=0";
                Add(cmd, "$id", docId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    priorState = reader.IsDBNull(0) ? null : reader.GetString(0);
                    priorCompany = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture);
                }
            }
            if (priorState is "Pending" or "Approved")
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE sales_documents SET approval_state='NotRequired' WHERE doc_id=$id AND approval_state=$from";
                Add(cmd, "$id", docId); Add(cmd, "$from", priorState);
                cmd.ExecuteNonQuery();
                using var hist = connection.CreateCommand();
                hist.Transaction = tx;
                hist.CommandText = """
                    INSERT INTO sau_approval_history
                        (history_id, company_id, doc_id, doc_kind, action, from_state, to_state, actor, reason)
                    VALUES ($id, $company, $doc, $kind, 'EditedAfterApproval', $from, 'NotRequired', $actor, NULL)
                    """;
                Add(hist, "$id", Guid.NewGuid().ToString("D"));
                Add(hist, "$company", priorCompany ?? Company);
                Add(hist, "$doc", docId); Add(hist, "$kind", doc.KindCode);
                Add(hist, "$from", priorState);
                Add(hist, "$actor", AppState.CurrentUser?.Username ?? Environment.UserName);
                hist.ExecuteNonQuery();
            }
        }

        if (!isSales && doc.Kind == InvDocKind.PurchaseInvoice)
            StampPurchaseDueDate(connection, tx, docId, doc);

        foreach (var line in doc.Lines)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                INSERT INTO {lineTable}
                (doc_id, line_no, item_id, item_code, description, unit, qty, unit_price,
                 discount_pct, tax_code, tax_rate, tax_calculation_mode, line_subtotal, line_tax, line_total, warehouse_id, warehouse_name
                 {(hasW6Lines ? ", return_condition, return_reason_code" : string.Empty)}{(hasLineNotes ? ", notes" : string.Empty)}{(hasMarkColor ? ", mark_color" : string.Empty)})
                VALUES
                ($doc, $no, $mid, $mcode, $desc, $unit, $qty, $price,
                 $disc, $tcode, $trate, $taxMode, $sub, $ltax, $ltot, $wh, $whname
                 {(hasW6Lines ? ", $rcond, $rreason" : string.Empty)}{(hasLineNotes ? ", $notes" : string.Empty)}{(hasMarkColor ? ", $mark" : string.Empty)});
                """;
            if (hasW6Lines)
            {
                Add(cmd, "$rcond", string.IsNullOrWhiteSpace(line.ReturnCondition) ? "Good" : line.ReturnCondition);
                Add(cmd, "$rreason", line.ReturnReasonCode);
            }
            if (hasLineNotes)
                Add(cmd, "$notes", line.Notes);
            if (hasMarkColor)
                Add(cmd, "$mark", NormalizeMarkColor(line.MarkColor));
            Add(cmd, "$doc", docId);
            Add(cmd, "$no", line.LineNo);
            Add(cmd, "$mid", line.ItemId);
            Add(cmd, "$mcode", line.ItemCode);
            Add(cmd, "$desc", line.Description);
            Add(cmd, "$unit", line.Unit);
            Add(cmd, "$qty", line.Qty);
            Add(cmd, "$price", line.UnitPrice);
            Add(cmd, "$disc", line.DiscountPct);
            Add(cmd, "$tcode", line.TaxCode ?? string.Empty);
            Add(cmd, "$trate", line.TaxRate);
            Add(cmd, "$taxMode", line.TaxCalculationMode);
            Add(cmd, "$sub", line.LineSubtotal);
            Add(cmd, "$ltax", line.LineTax);
            Add(cmd, "$ltot", line.LineTotal);
            Add(cmd, "$wh", line.WarehouseId ?? doc.WarehouseId);
            Add(cmd, "$whname", string.IsNullOrWhiteSpace(line.WarehouseName) ? doc.WarehouseName : line.WarehouseName);
            cmd.ExecuteNonQuery();
        }

        // W1 (migration 095): a SAL invoice's due date is doc_date + the
        // party's credit_days, set at save when not already set (the
        // native InvoiceWin path; the chain path sets it in
        // CommercialDocumentRepository).
        if (isSales && doc.KindCode == "SAL" && doc.PartyId is not null)
        {
            try
            {
                var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
                if (PartyLedger.ColumnExists(connection, tx, provider, headerTable, "due_date"))
                {
                    var due = PartyLedger.ComputeDueDate(connection, tx, provider, Company,
                        doc.PartyId.Value, DateOnly.FromDateTime(doc.DocDate));
                    if (due is not null)
                    {
                        using var dueCmd = connection.CreateCommand();
                        dueCmd.Transaction = tx;
                        dueCmd.CommandText = $"UPDATE {headerTable} SET due_date=$due WHERE doc_id=$id AND due_date IS NULL;";
                        Add(dueCmd, "$due", due.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                        Add(dueCmd, "$id", docId);
                        dueCmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception exDue)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exDue, "InvRepo.SaveDraft.DueDate");
            }
        }

        // Edit-after-approval (migration 176): re-saving an existing
        // purchase-invoice draft voids its pending/approved approval
        // in this transaction; a fresh submit is required to post.
        if (doc.DocId > 0 && doc.Kind == InvDocKind.PurchaseInvoice)
            ApprSvc.InvalidateAsync(connection, tx,
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite", Company,
                ApprKinds.PurchaseInvoice,
                docId.ToString(CultureInfo.InvariantCulture), doc.DocNo,
                AppState.CurrentUser?.Username ?? Environment.UserName)
                .GetAwaiter().GetResult();

        // Allocations persist with the draft in the same transaction
        // (migration 189); clearing the set deletes the stored rows.
        WriteAllocations(connection, tx, doc, docId, actor);

        if (posDraftPriorTotal is not null)
            DocEvents.Write(connection, tx, Provider,
                ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company,
                "SALES", doc.KindCode, docId, doc.DocNo,
                DocEventTypes.Modified,
                string.IsNullOrWhiteSpace(actor) ? AppState.CurrentUser?.Username ?? Environment.UserName : actor.Trim(),
                $"Manager edit of POS draft invoice. Total {posDraftPriorTotal.Value.ToString("0.00", CultureInfo.InvariantCulture)} -> {doc.InvoiceValue.ToString("0.00", CultureInfo.InvariantCulture)}.");
        tx.Commit();
        doc.DocId = docId;
        doc.Status = InvDocStatus.Draft;
        return docId;
    }

    // ------------------------------------------- approval workflow (W23, mig 098)

    private static string Provider => DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";

    /// <summary>True when sau_sales_settings requires approval for the
    /// current company (keyed by company CODE; default OFF).</summary>
    public static bool IsSalesApprovalRequired()
    {
        DocSchema.Ensure();
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        var required = IsSalesApprovalRequired(connection, tx);
        tx.Commit();
        return required;
    }

    private static bool IsSalesApprovalRequired(DbConnection connection, DbTransaction tx)
    {
        if (!PartyLedger.ColumnExists(connection, tx, Provider, "sau_sales_settings", "require_approval"))
            return false;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT require_approval FROM sau_sales_settings WHERE company_code=$company";
        Add(cmd, "$company", Company);
        var value = cmd.ExecuteScalar();
        if (value is null or DBNull) return false;
        return value is bool flag ? flag : Convert.ToInt32(value, CultureInfo.InvariantCulture) != 0;
    }

    /// <summary>The stored approval state of a native sales document
    /// (NotRequired when the column predates migration 098).</summary>
    public static string GetSalesApprovalState(long docId)
    {
        DocSchema.Ensure();
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        var state = ReadSalesApprovalState(connection, tx, docId, out _, out _);
        tx.Commit();
        return state;
    }

    private static string ReadSalesApprovalState(DbConnection connection, DbTransaction tx, long docId, out string docKind, out string status)
    {
        docKind = string.Empty;
        status = string.Empty;
        if (!PartyLedger.ColumnExists(connection, tx, Provider, "sales_documents", "approval_state"))
            return ShouTech.Domain.Entities.SalesApprovalState.NotRequired;
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT approval_state, doc_kind, status FROM sales_documents
            WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND is_deleted=0
            """;
        Add(cmd, "$id", docId);
        Add(cmd, "$company", Company);
        Add(cmd, "$guid", ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException("Document not found.");
        docKind = reader.GetString(1);
        status = reader.GetString(2);
        return reader.IsDBNull(0) ? ShouTech.Domain.Entities.SalesApprovalState.NotRequired : reader.GetString(0);
    }

    private static void EnsureSalesApprovalGate(DbConnection connection, DbTransaction tx, long docId, string docNo)
    {
        var state = ReadSalesApprovalState(connection, tx, docId, out _, out _);
        if (state != ShouTech.Domain.Entities.SalesApprovalState.Approved && IsSalesApprovalRequired(connection, tx))
            throw new AppError(ErrorCodes.ApprovalStateInvalid,
                $"Document '{docNo}' requires approval before posting; its approval state is '{state}'.",
                docNo, state);
    }

    /// <summary>Submits a native sales invoice/quotation draft for approval.</summary>
    public static void SubmitSalesForApproval(long docId, string userId) =>
        TransitionSalesApproval(docId, userId,
            new[] { ShouTech.Domain.Entities.SalesApprovalState.NotRequired, ShouTech.Domain.Entities.SalesApprovalState.Rejected },
            ShouTech.Domain.Entities.SalesApprovalState.Pending, ShouTech.Domain.Entities.SalesApprovalAction.Submitted, null);

    /// <summary>Approves a Pending native sales invoice/quotation.</summary>
    public static void ApproveSalesDocument(long docId, string userId, Func<string, bool>? permissionCheck = null) =>
        TransitionSalesApproval(docId, userId,
            new[] { ShouTech.Domain.Entities.SalesApprovalState.Pending },
            ShouTech.Domain.Entities.SalesApprovalState.Approved, ShouTech.Domain.Entities.SalesApprovalAction.Approved, null, permissionCheck);

    /// <summary>Rejects a Pending native sales invoice/quotation; reason mandatory.</summary>
    public static void RejectSalesDocument(long docId, string userId, string reason, Func<string, bool>? permissionCheck = null)
    {
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A rejection reason is required.", nameof(reason));
        TransitionSalesApproval(docId, userId,
            new[] { ShouTech.Domain.Entities.SalesApprovalState.Pending },
            ShouTech.Domain.Entities.SalesApprovalState.Rejected, ShouTech.Domain.Entities.SalesApprovalAction.Rejected, reason.Trim(), permissionCheck);
    }

    private static void TransitionSalesApproval(long docId, string userId, string[] allowedFrom, string toState, string action, string? reason, Func<string, bool>? permissionCheck = null)
    {
        if (string.IsNullOrWhiteSpace(userId)) throw new ArgumentException("User is required.", nameof(userId));
        DocSchema.Ensure();
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        var fromState = ReadSalesApprovalState(connection, tx, docId, out var docKind, out var status);
        string companyKey;
        string docNo;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT company_id, doc_no FROM sales_documents WHERE doc_id=$id AND is_deleted=0";
            Add(cmd, "$id", docId);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) throw new InvalidOperationException("Document not found.");
            companyKey = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!;
            docNo = reader.GetString(1);
        }
        if (docKind is not ("QUO" or "SO" or "SAL")
            || !string.Equals(status, "Draft", StringComparison.OrdinalIgnoreCase)
            || Array.IndexOf(allowedFrom, fromState) < 0)
            throw new AppError(ErrorCodes.ApprovalStateInvalid,
                $"Document '{docNo}' in status '{status}' with approval state '{fromState}' cannot perform '{action}'.",
                docNo, fromState);
        if (action is "Approved" or "Rejected")
        {
            // Permission is enforced at the service, not only by UI
            // enablement: the kind's APPROVE permission is required.
            var permission = docKind switch
            {
                "QUO" => "SALES.QUOTATION.APPROVE",
                "SO" => "SALES.ORDER.APPROVE",
                _ => "SALES.INVOICE.APPROVE",
            };
            if (!(permissionCheck ?? AppHost.Permissions.Has)(permission))
                throw new UnauthorizedAccessException(
                    $"Deciding this document requires the '{permission}' permission.");
            string? submitter = null; string? creator = null;
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT actor FROM sau_approval_history WHERE doc_id=$doc AND action='Submitted' ORDER BY created_at DESC LIMIT 1";
                Add(cmd, "$doc", docId);
                var v = cmd.ExecuteScalar();
                submitter = v is null or DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
            }
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT created_by FROM sales_documents WHERE doc_id=$id";
                Add(cmd, "$id", docId);
                var v = cmd.ExecuteScalar();
                creator = v is null or DBNull ? null : Convert.ToString(v, CultureInfo.InvariantCulture);
            }
            if (string.Equals(submitter?.Trim(), userId.Trim(), StringComparison.OrdinalIgnoreCase)
                || string.Equals(creator?.Trim(), userId.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new AppError(ErrorCodes.ApprovalStateInvalid,
                    $"Document '{docNo}' cannot be approved or rejected by its submitter or creator '{userId.Trim()}'; a different approver is required.",
                    docNo, fromState);
        }
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "UPDATE sales_documents SET approval_state=$to WHERE doc_id=$id AND approval_state=$from AND is_deleted=0";
            Add(cmd, "$to", toState);
            Add(cmd, "$id", docId);
            Add(cmd, "$from", fromState);
            if (cmd.ExecuteNonQuery() != 1)
                throw new AppError(ErrorCodes.ApprovalStateInvalid,
                    $"Document '{docNo}' changed approval state concurrently; '{action}' was not applied.",
                    docNo, fromState);
        }
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO sau_approval_history
                    (history_id, company_id, doc_id, doc_kind, action, from_state, to_state, actor, reason)
                VALUES ($id, $company, $doc, $kind, $action, $from, $to, $actor, $reason)
                """;
            Add(cmd, "$id", Guid.NewGuid().ToString("D"));
            Add(cmd, "$company", companyKey);
            Add(cmd, "$doc", docId);
            Add(cmd, "$kind", docKind);
            Add(cmd, "$action", action);
            Add(cmd, "$from", fromState);
            Add(cmd, "$to", toState);
            Add(cmd, "$actor", userId.Trim());
            Add(cmd, "$reason", (object?)reason ?? DBNull.Value);
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>Creates AND posts a stock entry/exit document inside
    /// the caller's transaction (inventory settlement, owner
    /// 2026-12-18): header + lines persist as Posted, stock moves
    /// through StkPost.ApplyDocument, and NO journal voucher or party
    /// ledger is created (InvPostingPolicy: StockIn/StockOut are
    /// stock-only). The caller owns commit/rollback, so a settlement
    /// issuing both invoices plus its own record is atomic.</summary>
    internal static long PostStockDocInTx(
        DbConnection connection, DbTransaction tx, InvDoc doc, string userId)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Kind is not (InvDocKind.StockIn or InvDocKind.StockOut))
            throw new InvalidOperationException(
                "Only stock entry/exit documents post through this path.");
        if (doc.Lines.Count == 0)
            throw new InvalidOperationException("A stock document needs at least one line.");
        foreach (var line in doc.Lines)
        {
            if (line.Qty <= 0)
                throw new InvalidOperationException(
                    $"Line {line.LineNo}: quantity must be greater than zero.");
            if (line.UnitPrice < 0)
                throw new InvalidOperationException(
                    $"Line {line.LineNo}: unit price cannot be negative.");
        }
        doc.RenumberLines();
        doc.JournalDocNo = string.Empty;
        doc.PaidAmount = 0m;
        if (string.IsNullOrWhiteSpace(doc.DocNo))
            doc.DocNo = AllocateDocNo(connection, tx, doc.Kind);

        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var hasW6Header = PartyLedger.ColumnExists(
            connection, tx, provider, "purchase_documents", "return_reason_code");
        var hasW6Lines = PartyLedger.ColumnExists(
            connection, tx, provider, "purchase_document_lines", "return_condition");
        var hasLineNotes = PartyLedger.ColumnExists(
            connection, tx, provider, "purchase_document_lines", "notes");
        var hasMarkColor = PartyLedger.ColumnExists(
            connection, tx, provider, "purchase_document_lines", "mark_color");
        var hasTaxProgram = PartyLedger.ColumnExists(
            connection, tx, provider, "purchase_documents", "tax_program_code");
        var w6Columns = hasW6Header
            ? ", return_reason_code, return_source_kind, no_invoice, inspection_status, approval_status"
            : string.Empty;
        var w6Values = hasW6Header ? ", $rreason, $rsource, $noinv, $insp, $appr" : string.Empty;
        var taxColumns = hasTaxProgram ? ", tax_program_code" : string.Empty;
        var taxValues = hasTaxProgram ? ", $tprog" : string.Empty;
        var postedAt = DatabaseRuntime.IsPostgreSql() ? "NOW()" : "datetime('now')";
        long docId;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                INSERT INTO purchase_documents
                (company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id,
                 warehouse_name, currency_code, exchange_rate, subtotal, discount_amount, extra_amount,
                 tax_amount, grand_total, paid_amount, status, tax_code, tax_rate, notes,
                 payment_method, receipt_no, reference_no, supplier_credit_note_ref, branch_name, sales_rep_name, cost_center,
                 party_account_name, goods_account_name,
                 original_doc_id, original_doc_kind, original_doc_no, journal_doc_no,
                 target_warehouse_id, target_warehouse_name, valid_till,
                 created_by, posted_by, posted_at, is_deleted{w6Columns}{taxColumns})
                VALUES
                ($company, $kind, $no, $date, $party, $pcode, $pname, $wh,
                 $whname, $cur, $fx, $sub, $disc, $extra,
                 $tax, $grand, $paid, 'Posted', $tcode, $trate, $notes,
                 $pay, $receipt, $ref, $cnref, $branch, $rep, $cc,
                 $pacc, $gacc,
                 $origId, $origKind, $origNo, $jrn,
                 $twh, $twhname, $validTill,
                 $user, $postedBy, {postedAt}, 0{w6Values}{taxValues})
                {(DatabaseRuntime.IsPostgreSql() ? "RETURNING doc_id" : "; SELECT last_insert_rowid()")};
                """;
            BindHeader(cmd, doc);
            Add(cmd, "$postedBy", userId);
            if (hasW6Header) BindW6Header(cmd, doc);
            docId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        doc.DocId = docId;
        foreach (var line in doc.Lines)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                INSERT INTO purchase_document_lines
                (doc_id, line_no, item_id, item_code, description, unit, qty, unit_price,
                 discount_pct, tax_code, tax_rate, tax_calculation_mode, line_subtotal, line_tax, line_total, warehouse_id, warehouse_name
                 {(hasW6Lines ? ", return_condition, return_reason_code" : string.Empty)}{(hasLineNotes ? ", notes" : string.Empty)}{(hasMarkColor ? ", mark_color" : string.Empty)})
                VALUES
                ($doc, $no, $mid, $mcode, $desc, $unit, $qty, $price,
                 $disc, $tcode, $trate, $taxMode, $sub, $ltax, $ltot, $wh, $whname
                 {(hasW6Lines ? ", $rcond, $rreason" : string.Empty)}{(hasLineNotes ? ", $notes" : string.Empty)}{(hasMarkColor ? ", $mark" : string.Empty)});
                """;
            if (hasW6Lines)
            {
                Add(cmd, "$rcond", "Good");
                Add(cmd, "$rreason", null);
            }
            if (hasLineNotes) Add(cmd, "$notes", line.Notes);
            if (hasMarkColor) Add(cmd, "$mark", NormalizeMarkColor(line.MarkColor));
            Add(cmd, "$doc", docId);
            Add(cmd, "$no", line.LineNo);
            Add(cmd, "$mid", line.ItemId);
            Add(cmd, "$mcode", line.ItemCode);
            Add(cmd, "$desc", line.Description);
            Add(cmd, "$unit", line.Unit);
            Add(cmd, "$qty", line.Qty);
            Add(cmd, "$price", line.UnitPrice);
            Add(cmd, "$disc", 0m);
            Add(cmd, "$tcode", string.Empty);
            Add(cmd, "$trate", 0m);
            Add(cmd, "$taxMode", "Exclusive");
            Add(cmd, "$sub", line.LineSubtotal);
            Add(cmd, "$ltax", 0m);
            Add(cmd, "$ltot", line.LineSubtotal);
            Add(cmd, "$wh", line.WarehouseId ?? doc.WarehouseId);
            Add(cmd, "$whname", string.IsNullOrWhiteSpace(line.WarehouseName)
                ? doc.WarehouseName : line.WarehouseName);
            cmd.ExecuteNonQuery();
        }
        // Stock only: ApplyDocument moves quantities/values; no GL
        // lines are built for StockIn/StockOut anywhere in this path.
        StkPost.ApplyDocument(connection, tx, doc);
        BinRepo.ApplyPostingEffects(connection, tx, provider, Company, doc, userId);
        DocEvents.Write(connection, tx, provider,
            ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company,
            "PURCHASE", doc.KindCode, docId, doc.DocNo,
            DocEventTypes.Posted, userId,
            $"grand_total={doc.GrandTotal.ToString(CultureInfo.InvariantCulture)} {doc.CurrencyCode}; journal=none (stock only)");
        doc.Status = InvDocStatus.Posted;
        return docId;
    }

    public static void Post(long docId, InvDocKind kind, string userId,
        IReadOnlyDictionary<int, LineBatchSerialCapture>? batchSerialByLine = null,
        PosPostingContext? pos = null,
        ShouTech.Domain.Entities.CreditOverrideContext? creditOverride = null)
    {
        DocSchema.Ensure();
        MatRepo.EnsureSchema();
        GuardLegalHold(kind, docId);
        if (kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn)
        {
            var linked = Load(docId, kind);
            if (linked?.OriginalDocId is long sourceId && sourceId > 0)
                GuardAdvancedInstallmentPlan(
                    kind == InvDocKind.SalesReturn ? "SALES" : "PURCHASE", sourceId);
        }

        // Step 9 (Step 5 flag F-1): StockTransfer / InventoryCount post
        // through their DEDICATED engines — StkPost.PostTransfer
        // (two-sided, value-conserving) and StkPost.PostCount
        // (delta-only) — never through the generic flow below, whose
        // single-warehouse qty-in fabricated stock for both kinds
        // (sweep I-6/I-7). Step 5 blocked them here with ACC-5014
        // rather than let them fabricate; now that InvoiceWin's modes
        // are wired to the engines, the block is replaced by the route.
        if (kind is InvDocKind.StockTransfer or InvDocKind.InventoryCount)
        {
            PostDedicatedEngineDocument(docId, kind, userId, batchSerialByLine);
            return;
        }

        var isSales = kind.IsSales();
        var headerTable = isSales ? "sales_documents" : "purchase_documents";
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");

        // DLV-linked invoices use the commercial-chain posting path:
        // delivery already issued stock, so the invoice must not issue it again.
        if (kind == InvDocKind.SalesInvoice && IsDeliveryLinkedSalesInvoice(docId))
        {
            // The chain posting path settles through the single
            // header leg; a payment-method split on a delivery-linked
            // invoice would be silently flattened there, so refuse it
            // until the chain path posts per-method legs (gap noted).
            using (var allocConnection = Open(cs))
            {
                if (ReadAllocations(allocConnection, null, docId, kind).Count > 0)
                    throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                        "A delivery-linked invoice cannot carry payment-method allocations yet; clear the split or post it as a direct invoice.");
            }
            var chainRepository = new CommercialDocumentRepository(
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite", cs);
            chainRepository.PostSalesAsync(docId, userId).GetAwaiter().GetResult();
            return;
        }

        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        // Step 9: dual company key (code or Guid), as in Load.
        var guidKey = ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company;

        // W6 (migration 100): the return workflow columns ride along
        // when present; a pre-100 database posts exactly as before.
        var postProvider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var hasW6Header = PartyLedger.ColumnExists(connection, tx, postProvider, headerTable, "return_reason_code");
        var hasTaxProgram = PartyLedger.ColumnExists(connection, tx, postProvider, headerTable, "tax_program_code");
        var hasW6Lines = PartyLedger.ColumnExists(connection, tx, postProvider,
            isSales ? "sales_document_lines" : "purchase_document_lines", "return_condition");

        InvDoc? doc;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"""
                SELECT doc_id, doc_kind, doc_no, doc_date, party_id, party_name, warehouse_id,
                       currency_code, exchange_rate, subtotal, tax_amount, grand_total, status, tax_rate, party_code,
                       discount_amount, extra_amount,
                       paid_amount, payment_method, cost_center,
                       party_account_name, goods_account_name,
                       original_doc_id, original_doc_kind, original_doc_no
                       {(hasW6Header ? ", return_reason_code, return_source_kind, no_invoice, inspection_status, approval_status" : string.Empty)}
                       {(hasTaxProgram ? ", tax_program_code" : string.Empty)}
                FROM {headerTable}
                WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND is_deleted=0;
                """;
            Add(cmd, "$id", docId);
            Add(cmd, "$company", Company);
            Add(cmd, "$guid", guidKey);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("Document not found.");
            var storedKind = reader.GetString(reader.GetOrdinal("doc_kind"));
            var expectedKind = new InvDoc { Kind = kind }.KindCode;
            if (!string.Equals(storedKind, expectedKind, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Document kind mismatch. The stored document is '{storedKind}', not '{expectedKind}'.");
            if (string.Equals(reader.GetString(reader.GetOrdinal("status")), "Posted", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Document is already posted.");
            doc = new InvDoc
            {
                DocId = docId,
                Kind = kind,
                DocNo = reader.GetString(reader.GetOrdinal("doc_no")),
                DocDate = DateTime.Parse(reader.GetString(reader.GetOrdinal("doc_date")), CultureInfo.InvariantCulture),
                PartyId = reader.IsDBNull(reader.GetOrdinal("party_id")) ? null : Convert.ToInt64(reader.GetValue(reader.GetOrdinal("party_id")), CultureInfo.InvariantCulture),
                PartyCode = reader.IsDBNull(reader.GetOrdinal("party_code")) ? "" : reader.GetString(reader.GetOrdinal("party_code")),
                PartyName = reader.IsDBNull(reader.GetOrdinal("party_name")) ? "" : reader.GetString(reader.GetOrdinal("party_name")),
                WarehouseId = reader.IsDBNull(reader.GetOrdinal("warehouse_id")) ? null : Convert.ToInt32(reader.GetValue(reader.GetOrdinal("warehouse_id")), CultureInfo.InvariantCulture),
                CurrencyCode = reader.GetString(reader.GetOrdinal("currency_code")),
                ExchangeRate = Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("exchange_rate")), CultureInfo.InvariantCulture),
                PaidAmount = reader.IsDBNull(reader.GetOrdinal("paid_amount")) ? 0m : Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("paid_amount")), CultureInfo.InvariantCulture),
                PaymentMethod = ParsePaymentMethod(reader.IsDBNull(reader.GetOrdinal("payment_method")) ? null : reader.GetString(reader.GetOrdinal("payment_method"))),
                CostCenter = reader.IsDBNull(reader.GetOrdinal("cost_center")) ? "" : reader.GetString(reader.GetOrdinal("cost_center")),
                // Header accounts (owner header spec 2026-12-01): the
                // posting load must carry them or BuildGlLines can never
                // honor the header account / goods account fields.
                PartyAccountName = reader.IsDBNull(reader.GetOrdinal("party_account_name")) ? "" : reader.GetString(reader.GetOrdinal("party_account_name")),
                GoodsAccountName = reader.IsDBNull(reader.GetOrdinal("goods_account_name")) ? "" : reader.GetString(reader.GetOrdinal("goods_account_name")),
                TaxProgramCode = hasTaxProgram && !reader.IsDBNull(reader.GetOrdinal("tax_program_code")) ? reader.GetString(reader.GetOrdinal("tax_program_code")) : string.Empty,
                OriginalDocId = reader.IsDBNull(reader.GetOrdinal("original_doc_id"))
                    ? null : Convert.ToInt64(reader.GetValue(reader.GetOrdinal("original_doc_id")), CultureInfo.InvariantCulture),
                OriginalDocKind = ParseDocKind(reader.IsDBNull(reader.GetOrdinal("original_doc_kind"))
                    ? null : reader.GetString(reader.GetOrdinal("original_doc_kind"))),
                OriginalDocNo = reader.IsDBNull(reader.GetOrdinal("original_doc_no"))
                    ? "" : reader.GetString(reader.GetOrdinal("original_doc_no")),
                // Step 5 (sweep I-1): the STORED header totals are the
                // amounts of record for posting. Before this fix Post
                // selected subtotal/tax_amount/grand_total and discarded
                // them, then debited doc.GrandTotal — recomputed from the
                // lines with LinesDiscountAmount/LinesExtraAmount still
                // at their 0 defaults — so a document storing 1,050
                // (1,000 + 150 tax − 100 header discount) debited 1,150
                // to party_ledger, the GL and the credit guard.
                LinesDiscountAmount = reader.IsDBNull(reader.GetOrdinal("discount_amount")) ? 0m : Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("discount_amount")), CultureInfo.InvariantCulture),
                LinesExtraAmount = reader.IsDBNull(reader.GetOrdinal("extra_amount")) ? 0m : Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("extra_amount")), CultureInfo.InvariantCulture),
                StoredSubtotal = reader.IsDBNull(reader.GetOrdinal("subtotal")) ? null : Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("subtotal")), CultureInfo.InvariantCulture),
                StoredTaxAmount = reader.IsDBNull(reader.GetOrdinal("tax_amount")) ? null : Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("tax_amount")), CultureInfo.InvariantCulture),
                StoredGrandTotal = reader.IsDBNull(reader.GetOrdinal("grand_total")) ? null : Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("grand_total")), CultureInfo.InvariantCulture),
            };
            if (hasW6Header)
            {
                doc.ReturnReasonCode = ReadString(reader, "return_reason_code");
                doc.ReturnSourceKind = ReadString(reader, "return_source_kind");
                var noInvoiceValue = reader.GetValue(reader.GetOrdinal("no_invoice"));
                doc.NoInvoice = noInvoiceValue is bool b ? b : Convert.ToInt32(noInvoiceValue, CultureInfo.InvariantCulture) != 0;
                doc.InspectionStatus = string.IsNullOrWhiteSpace(ReadString(reader, "inspection_status")) ? "NotRequired" : ReadString(reader, "inspection_status");
                doc.ApprovalStatus = string.IsNullOrWhiteSpace(ReadString(reader, "approval_status")) ? "NotRequired" : ReadString(reader, "approval_status");
            }
        }

        // Approval gate (W23, migration 098): only when the company policy
        // requires approval (sau_sales_settings, default OFF) must a native
        // sales invoice / quotation be Approved before it posts — the same
        // SAL-7016 contract the chain repository enforces.
        if (isSales && kind is InvDocKind.SalesInvoice or InvDocKind.Quotation)
            EnsureSalesApprovalGate(connection, tx, docId, doc.DocNo);

        // Unified approval gate (migration 176): purchase and sales
        // invoices post only with an approved request when the
        // company enables a PUR/SAL policy tier covering the
        // base-currency total. No policy = posting unchanged. POS
        // sales are till documents and never approval-gated.
        if (kind is InvDocKind.PurchaseInvoice or InvDocKind.SalesInvoice)
            ApprSvc.GateAsync(connection, tx, postProvider, Company,
                kind == InvDocKind.PurchaseInvoice ? ApprKinds.PurchaseInvoice : ApprKinds.SalesInvoice,
                docId.ToString(CultureInfo.InvariantCulture), doc.DocNo,
                doc.PostingTotal * (doc.ExchangeRate > 0m ? doc.ExchangeRate : 1m),
                userId).GetAwaiter().GetResult();

        // Kind guard (Step 5, sweep I-2): the effects a kind may have are
        // defined ONCE in InvPostingPolicy and enforced here, at the
        // repository layer, so every caller (InvoiceWin, PosCheckoutWin,
        // any future caller) is safe. Unknown kinds are blocked outright.
        // StockTransfer / InventoryCount never reach this point — they
        // are routed to their dedicated engines at the top of Post
        // (Step 9); the generic flow's single-warehouse qty-in is what
        // fabricated stock for them (sweep I-6/I-7).
        var effects = InvPostingPolicy.For(kind);
        if (effects.Blocked)
            throw new AppError(
                ErrorCodes.DocumentKindNotPostable,
                $"Document kind '{kind}' cannot be posted through the invoice posting path.",
                kind.ToString());

        // Legacy/imported drafts cannot bypass the positive-total rule
        // at posting. Stock entry/exit remains exempt (no journal).
        InvoiceTotalGuard.RequirePositiveTotal(doc.KindCode, doc.PostingTotal, doc.DocNo);
        InvPostingPolicy.Validate(doc);

        // Payment-method allocations (migration 189) load with the
        // posting document and resolve/stamp inside this transaction,
        // before stock/GL/ledger writes: a stale or unresolvable set
        // refuses the whole posting. BuildGlLines then posts one
        // settlement leg per method (bank/cashbox net of commission,
        // commission expense, party-ledger remainder).
        doc.PaymentAllocations = ReadAllocations(connection, tx, docId, kind);
        ResolveAllocations(connection, tx, doc, doc.PostingTotal);

        // POS session / tender gate (Build POS 066): when the caller
        // supplies a POS context (the PosWin / PosCheckoutWin /
        // PosReturnWin path — the only till path), the sale or return
        // must belong to an OPEN session, or to an explicitly enabled
        // session-less mode, and its tenders must settle the stored
        // total exactly. The check runs INSIDE the posting transaction,
        // before stock / GL / ledger writes, so a refused sale posts
        // nothing at all (POS-1001 / POS-1004). Direct InvRepo posts
        // without a context keep the pre-066 engine behaviour — the
        // session rule binds the till, and PosService refuses earlier
        // still; see docs/BUILD_POS.md §2.
        if (pos is not null)
            ValidatePosContext(connection, tx, doc, pos, userId);

        // Load lines for inventory posting within this connection/transaction.
        {
            var lineTable = isSales ? "sales_document_lines" : "purchase_document_lines";
            using var lineCmd = connection.CreateCommand();
            lineCmd.Transaction = tx;
            lineCmd.CommandText = $"""
                SELECT line_no, item_id, item_code, description, unit, qty, unit_price,
                       discount_pct, tax_code, tax_rate, tax_calculation_mode, warehouse_id
                       {(hasW6Lines ? ", return_condition, return_reason_code" : string.Empty)}
                FROM {lineTable} WHERE doc_id=$id ORDER BY line_no;
                """;
            Add(lineCmd, "$id", docId);
            using var lr = lineCmd.ExecuteReader();
            while (lr.Read())
            {
                doc.Lines.Add(new InvLine
                {
                    LineNo = Convert.ToInt32(lr.GetValue(0), CultureInfo.InvariantCulture),
                    ItemId = lr.IsDBNull(1) ? null : Convert.ToInt64(lr.GetValue(1), CultureInfo.InvariantCulture),
                    ItemCode = lr.IsDBNull(2) ? "" : Convert.ToString(lr.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                    Description = Convert.ToString(lr.GetValue(3), CultureInfo.InvariantCulture) ?? "",
                    Unit = lr.IsDBNull(4) ? "" : Convert.ToString(lr.GetValue(4), CultureInfo.InvariantCulture) ?? "",
                    Qty = Convert.ToDecimal(lr.GetValue(5), CultureInfo.InvariantCulture),
                    UnitPrice = Convert.ToDecimal(lr.GetValue(6), CultureInfo.InvariantCulture),
                    DiscountPct = Convert.ToDecimal(lr.GetValue(7), CultureInfo.InvariantCulture),
                    TaxCode = lr.IsDBNull(8) ? string.Empty : Convert.ToString(lr.GetValue(8), CultureInfo.InvariantCulture) ?? string.Empty,
                    TaxRate = Convert.ToDecimal(lr.GetValue(9), CultureInfo.InvariantCulture),
                    TaxCalculationMode = lr.IsDBNull(10) ? "Exclusive" : Convert.ToString(lr.GetValue(10), CultureInfo.InvariantCulture) ?? "Exclusive",
                    WarehouseId = lr.IsDBNull(11) ? null : Convert.ToInt32(lr.GetValue(11), CultureInfo.InvariantCulture),
                    ReturnCondition = hasW6Lines && !lr.IsDBNull(12) ? Convert.ToString(lr.GetValue(12), CultureInfo.InvariantCulture) ?? "Good" : "Good",
                    ReturnReasonCode = hasW6Lines && !lr.IsDBNull(13) ? Convert.ToString(lr.GetValue(13), CultureInfo.InvariantCulture) : null,
                });
            }
        }

        // Manual supplier invoice (owner decision 2026-12-10): it posts,
        // but classification is evaluated in this same transaction.
        // Explicit service/non-stock lines pass without a receipt; any
        // stocked or unclassified line is payment-blocked until another
        // auditor releases the blocked evaluation. A paid-at-posting
        // amount on a blocked invoice is refused before stock/GL writes,
        // because accepting it would itself be the blocked payment.
        if (kind == InvDocKind.PurchaseInvoice)
            EvaluateManualPurchaseMatch(connection, tx, postProvider, guidKey, doc, userId);

        // Central tax-system governance at posting: legacy drafts
        // stored without a system (or a return stored without its
        // original's system) resolve here — returns inherit the
        // original invoice's system, empty falls back to the company
        // choice — and taxed lines missing a code inherit it from
        // the original line or the system's matching rate. Stored
        // rates are never rewritten; the register validation below
        // rejects a rate that does not match the chosen system.
        NormalizeTaxProgram(connection, tx, doc, hasTaxProgram,
            alignExplicitRates: false, persistLineCodes: true);

        // W7a pricing guard at POST for native sales invoices
        // (SAL-7018/7019/7020), inside the posting transaction before
        // any stock/GL/ledger write.
        if (kind == InvDocKind.SalesInvoice)
            ValidateSalesPrices(connection, tx, doc, docId);

        (decimal ReceiptBase, decimal InvoiceBase) unwoundChain = (0m, 0m);
        if (kind == InvDocKind.SalesReturn)
        {
            // W6 source branching: a no-invoice (walk-in) return and a
            // delivery-sourced return validate against their own
            // shapes; everything else keeps the Part I invoice
            // validation (which now raises SAL-7021 on over-return).
            if (doc.NoInvoice)
                ValidateNoInvoiceSalesReturn(doc);
            else if (string.Equals(doc.ReturnSourceKind, "DLV", StringComparison.OrdinalIgnoreCase))
                ValidateDeliverySalesReturn(connection, tx, guidKey, doc);
            else
                ValidateSalesReturnAgainstOriginal(connection, tx, guidKey, doc);

            // W6 gates: inspection (SAL-7022) and — when the company
            // flag is on — approval. POS-context returns settle at the
            // till in one step and generated full reversals are system
            // documents; neither is held by the back-office gates.
            if (pos is null && !IsGeneratedFullReversal(connection, tx, doc))
                EnforceSalesReturnGates(connection, tx, doc);
        }
        if (kind == InvDocKind.PurchaseReturn)
        {
            ValidateAndAllocatePurchaseReturnAgainstOriginal(connection, tx, guidKey, doc, userId);
            // I4: posting the debit note unwinds the mig-078 matches
            // and the PO's stored per_billed for the returned lines, in
            // this same transaction and under the same original-invoice
            // lock the allocation step holds. The unwound base totals
            // feed BuildGlLines, which mirrors the original chain
            // invoice's GRNI clearing for the unwound portion.
            unwoundChain = UnwindPurchaseReturnMatches(connection, tx, guidKey, doc, userId);
        }

        // Batch/serial capture (Phase B 054): merge the picker's
        // per-line selections (keyed by line number) into the loaded
        // lines so StkPost hands them to the valuation engine's
        // allocator. Lines without a capture entry post untracked —
        // for a tracked item the allocator then fails the posting
        // with INV-6005 rather than skipping silently.
        if (batchSerialByLine is not null)
        {
            foreach (var line in doc.Lines)
            {
                if (batchSerialByLine.TryGetValue(line.LineNo, out var capture))
                {
                    line.BatchAllocations = capture.Batches;
                    line.Serials = capture.Serials;
                    line.AllowExpiredBatchIssue = capture.AllowExpiredBatchIssue;
                }
            }
        }

        // Stored-total discrepancy report (Step 5): if the lines and the
        // header adjustments in storage no longer recompute to the stored
        // grand_total (a hand-edited or legacy-corrupted row), the STORED
        // total still wins for every posting consumer below — and the
        // disagreement is reported through the error catalog (ACC-5013),
        // never silently recomputed into a different posted number.
        if (doc.StoredGrandTotal is decimal storedGrand)
        {
            var recomputed = doc.GrandTotal;
            if (recomputed != storedGrand)
                AppHost.Errors.Report(
                    ErrorCodes.DocumentTotalMismatch,
                    new InvalidOperationException(
                        $"Document '{doc.DocNo}' stored grand_total {storedGrand} != recomputed {recomputed} (lines subtotal {doc.Subtotal} - discount {doc.LinesDiscountAmount} + extra {doc.LinesExtraAmount} + tax {doc.TaxAmount}); posting uses the stored total."),
                    "InvRepo.Post");
        }

        if (kind == InvDocKind.OpeningStock)
            EnsureSingleOpeningStockDocument(connection, tx, doc.DocId);

        // Step 7 (J-5): resolve the document's effective exchange rate
        // ONCE, through the one path (FxRates): the stored document rate
        // first, the currency_rates master where the document carries
        // none (stored rate <= 0), 1 for base-currency documents — and a
        // foreign-currency document with no rate anywhere fails here
        // with ACC-5015, before stock, GL, or ledger writes. Every
        // consumer below (GL via GlPosting's own resolution of the same
        // inputs, the party ledger, the credit guard) uses this rate,
        // so the document can never post at face value in one ledger
        // and converted in another.
        var fxProvider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var fx = FxRates.ResolveByCompanyCode(connection, tx, fxProvider,
            Company, doc.CurrencyCode, DateOnly.FromDateTime(doc.DocDate), doc.ExchangeRate);

        // Inventory effects FIRST (Step 6): the valuation engine writes
        // the document's movements inside this transaction, and the GL
        // COGS legs below are built from those movements' cost_amount —
        // the engine's per-method valuation — instead of a balance
        // average read before posting. Same transaction throughout, so
        // a GL failure still rolls the stock back with everything else.
        if (effects.Stock)
            StkPost.ApplyDocument(connection, tx, doc, fx.Rate,
                doc.Kind == InvDocKind.PurchaseInvoice
                    ? NonRecoverableTaxByLine(connection, tx, doc)
                    : null);

        // Real GL posting (Step 3, J-2): build the document's journal lines
        // from the document's STORED totals (Step 5) and post them INSIDE
        // this transaction. The journal number that used to be fabricated
        // as "JV-" + DocNo is now the REAL entry's document number,
        // returned by the posting engine. Kinds with no GL effect
        // (quotation, stock entry/exit) build no lines and keep an
        // empty journal number.
        // Withholding tax (W1, migration 114): evaluated ONCE here, on
        // the VAT-excluding base (stored grand total − stored tax), so
        // the GL legs, the party ledger and the tax register all carry
        // the same figure. A purchase return that reverses a withheld
        // invoice mirrors the ORIGINAL's stored withholding exactly.
        var withholding = ShouTech.Infrastructure.WithholdingTax.None;
        (decimal Amount, string? Account, string? Code, decimal Rate, decimal Base) reversalWithholding = (0m, null, null, 0m, 0m);
        if (kind == InvDocKind.PurchaseInvoice)
        {
            var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
            string? selection = null;
            if (ShouTech.Infrastructure.PartyLedger.ColumnExists(connection, tx, provider, "purchase_documents", "withholding_tax_code"))
            {
                using var sel = connection.CreateCommand();
                sel.Transaction = tx;
                sel.CommandText = "SELECT withholding_tax_code FROM purchase_documents WHERE doc_id=$id;";
                Add(sel, "$id", docId);
                var selValue = sel.ExecuteScalar();
                selection = selValue is null or DBNull ? null : Convert.ToString(selValue, CultureInfo.InvariantCulture);
            }
            withholding = ShouTech.Infrastructure.WithholdingTax.Evaluate(
                connection, tx, provider, Company, ResolveCompanyGuid(connection, tx),
                doc.PartyId, DateOnly.FromDateTime(doc.DocDate),
                doc.PostingTotal - doc.PostingTaxAmount, selection, excludeDocId: docId);
            if (withholding.Amount > doc.PostingTotal)
                throw new AppError(ErrorCodes.WithholdingExceedsPayable,
                    $"Withholding {withholding.Amount} on invoice '{doc.DocNo}' exceeds the amount payable to the supplier.", doc.DocNo);
        }
        else if (kind == InvDocKind.PurchaseReturn && doc.OriginalDocId is long withheldOriginalId)
        {
            var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
            // Only the returned share reverses (issue 39): a partial
            // return must not unwind the original's full withholding.
            reversalWithholding = ShouTech.Infrastructure.WithholdingTax.ReversalFor(
                connection, tx, provider, withheldOriginalId, docId,
                doc.PostingTotal - doc.PostingTaxAmount);
        }

        var glLines = effects.Gl ? BuildGlLines(connection, tx, doc, fx.Rate, withholding, reversalWithholding, unwoundChain) : new List<ShouTech.Domain.Entities.GlLineRequest>();
        string journalNo = string.Empty;
        if (glLines.Count > 0)
        {
            var companyGuid = ResolveCompanyGuid(connection, tx);
            var glResult = GlPosting.PostInTransaction(connection, tx,
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite",
                new ShouTech.Domain.Entities.GlDocumentRequest(
                    companyGuid,
                    DateOnly.FromDateTime(doc.DocDate),
                    $"{doc.KindCode} {doc.DocNo} - {doc.PartyName}".Trim(),
                    doc.KindCode,
                    docId.ToString(CultureInfo.InvariantCulture),
                    doc.DocNo ?? docId.ToString(CultureInfo.InvariantCulture),
                    doc.CurrencyCode,
                    fx.Rate,
                    glLines),
                userId);
            journalNo = glResult.DocumentNumber;
        }
        doc.JournalDocNo = journalNo;

        // Tax register rows are written in the same transaction as the
        // journal and document status. A failure rolls back the entire
        // post. Stock-only and quotation kinds have no GL effect, so
        // they must not write tax-register rows either.
        if (InvPostingPolicy.For(doc.Kind).Gl && doc.Kind != InvDocKind.OpeningStock)
            WriteTaxTransactions(connection, tx, doc, journalNo, userId, fx.Rate);

        // Withholding (W1): persist the evaluated outcome on the header
        // and register it in tax_transactions (line_no 0, WITHHOLDING) —
        // including a below-threshold evaluation with amount 0. A return
        // reversing a withheld invoice writes the NEGATIVE mirror row
        // under its own document; the original rows stay immutable.
        if (withholding.Evaluated)
        {
            var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
            ShouTech.Infrastructure.WithholdingTax.PersistOutcome(connection, tx, provider, docId, withholding);
            ShouTech.Infrastructure.WithholdingTax.WriteRegisterRow(
                connection, tx, provider, Company, withholding.CountryCode,
                doc.KindCode, docId, doc.DocNo ?? string.Empty, withholding, doc.CurrencyCode, fx.Rate,
                journalNo, userId, DateOnly.FromDateTime(doc.DocDate));
        }
        else if (reversalWithholding.Code is not null)
        {
            var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
            string mirrorCountry;
            using (var settings = connection.CreateCommand())
            {
                settings.Transaction = tx;
                settings.CommandText = "SELECT country_code FROM company_tax_settings WHERE company_code=$company LIMIT 1;";
                Add(settings, "$company", Company);
                mirrorCountry = Convert.ToString(settings.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
            }
            var mirror = new ShouTech.Infrastructure.WithholdingTax.Outcome(
                true, reversalWithholding.Code, reversalWithholding.Rate, reversalWithholding.Base,
                reversalWithholding.Base, reversalWithholding.Amount, reversalWithholding.Account, mirrorCountry);
            // Persist the negative share on the return header so the
            // cumulative-threshold base nets returns (issue 39).
            ShouTech.Infrastructure.WithholdingTax.PersistOutcome(connection, tx, provider, docId,
                mirror with { Base = -mirror.Base, TaxableBase = -mirror.TaxableBase, Amount = -mirror.Amount });
            ShouTech.Infrastructure.WithholdingTax.WriteRegisterRow(
                connection, tx, provider, Company, mirrorCountry,
                doc.KindCode, docId, doc.DocNo ?? string.Empty, mirror, doc.CurrencyCode, fx.Rate,
                journalNo, userId, DateOnly.FromDateTime(doc.DocDate), sign: -1);
        }

        using (var upd = connection.CreateCommand())
        {
            upd.Transaction = tx;

            upd.CommandText = $"""
                UPDATE {headerTable}
                SET status='Posted', posted_by=$user, posted_at=datetime('now'), journal_doc_no=$jrn
                    {(hasTaxProgram ? ", tax_program_code=$tprog" : string.Empty)}
                WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND status='Draft';
                """;
            if (DatabaseRuntime.IsPostgreSql())
                upd.CommandText = $"""
                    UPDATE {headerTable}
                    SET status='Posted', posted_by=$user, posted_at=NOW(), journal_doc_no=$jrn
                        {(hasTaxProgram ? ", tax_program_code=$tprog" : string.Empty)}
                    WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND status='Draft';
                    """;
            if (hasTaxProgram) Add(upd, "$tprog", doc.TaxProgramCode ?? string.Empty);
            Add(upd, "$user", userId);
            Add(upd, "$id", docId);
            Add(upd, "$company", Company);
            Add(upd, "$guid", guidKey);
            Add(upd, "$jrn", journalNo);
            if (upd.ExecuteNonQuery() == 0)
                throw new InvalidOperationException("Post failed — document may already be posted.");
        }

        // POS tenders + session link (Build POS 066): written in THIS
        // transaction, so a posted POS document and its tenders commit
        // or roll back together — there is no posted-but-tenderless
        // state. Refund rows of a return already carry negative
        // amounts (PosPosting), which is what makes the session's
        // expected cash a plain SUM in the Z report.
        if (pos is not null)
            WritePosTenders(connection, tx, doc, pos, userId);

        // Allocation snapshots stamp in the same transaction as the
        // journal they produced (migration 189).
        StampAllocations(connection, tx, doc);

        // POS refunds must reverse the original at-posting settlement in
        // this same transaction. Keeping this inside the document posting
        // boundary prevents a committed return from being left with stale
        // customer settlement/allocation balances after a process crash.
        if (pos is not null
            && doc.Kind == InvDocKind.SalesReturn
            && doc.OriginalDocKind == InvDocKind.PosSale
            && doc.OriginalDocId is long originalPosDocId
            && doc.PartyId is long originalPartyId
            && doc.PaidAmount > 0m)
        {
            UnsettleOriginalOnPosReturn(
                connection, tx, guidKey, originalPosDocId, originalPartyId,
                doc, doc.PaidAmount);
        }

        // Party ledger: sales increase receivable (debit customer),
        // purchases increase payable — ONLY for kinds whose policy carries
        // a party-ledger effect (Step 5). Before this gate the block ran
        // for ANY kind with a PartyId: a QUOTATION created a real
        // receivable and stock documents credited a supplier (sweep I-2).
        // The amount is the STORED grand total (doc.PostingTotal) — the
        // same figure the GL above and the credit guard below consume.
        // G16/G17: a sales return's ledger id is captured so the credit
        // note can be auto-allocated to its origin invoice below.
        // W6: a delivery-sourced return (DLV) has NO party-ledger
        // effect — nothing was ever billed, so there is no receivable
        // to credit; its only GL is the 1215 relief in BuildGlLines.
        long? salesReturnLedgerId = null;
        var isDeliveryReturn = kind == InvDocKind.SalesReturn
            && string.Equals(doc.ReturnSourceKind, "DLV", StringComparison.OrdinalIgnoreCase);
        if (effects.PartyLedger && !isDeliveryReturn && doc.PartyId is long partyId)
        {
            var partyKind = isSales ? "C" : "S";
            decimal debit = 0, credit = 0;
            if (isSales)
            {
                if (kind == InvDocKind.SalesReturn) credit = doc.PostingTotal;
                else debit = doc.PostingTotal;
            }
            else
            {
                if (kind == InvDocKind.PurchaseReturn) debit = doc.PostingTotal;
                else credit = doc.PostingTotal;
            }

            // Credit-limit gate (ACC-5006): only a movement that increases
            // the party's exposure is checked (customer debit / supplier
            // credit). Returns reduce the balance and never block. A
            // violation aborts the whole posting transaction. The guard is
            // fed the SAME stored total that is about to post (Step 5) —
            // before, it received the recomputed lines-only figure.
            // Step 7: the guard compares in BASE currency (it sums
            // base_debit/base_credit), so it is fed the document's base
            // exposure — stored total x the effective rate resolved
            // above — never the raw foreign total.
            var exposureIncrease = effects.CreditGuard ? (partyKind == "C" ? debit : credit) : 0m;
            // W23 carry-over: the credit override context is non-null only
            // when the posting user confirmed the override in InvoiceWin
            // AND holds SALES.CREDIT.OVERRIDE — the guard then audits the
            // breach in credit_overrides instead of hard-blocking ACC-5006
            // (the OrdWin pattern from W1, now on the native path too).
            PartyCreditGuard.EnsureWithinLimit(
                connection, tx,
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite",
                Company, partyKind, partyId,
                string.IsNullOrWhiteSpace(doc.PartyCode) ? null : doc.PartyCode,
                FxRates.ToBase(exposureIncrease, fx.Rate), "$",
                creditOverride is null ? null : creditOverride with { DocKind = doc.KindCode, DocNo = doc.DocNo });

            // Withholding (W1): the supplier's ledger balance is NET —
            // a purchase invoice credits (gross − withheld) because the
            // withheld part is owed to the tax authority, not the
            // supplier; a return reversing a withheld invoice debits the
            // same net figure, restoring the balance exactly. The
            // credit guard above still sees the GROSS exposure (the
            // total liability the invoice creates across AP + WHT).
            var ledgerDebit = kind == InvDocKind.PurchaseReturn && reversalWithholding.Amount > 0m
                ? debit - reversalWithholding.Amount : debit;
            var ledgerCredit = kind == InvDocKind.PurchaseInvoice && withholding.Amount > 0m
                ? credit - withholding.Amount : credit;

            // Step 7: the ledger row carries its base amounts alongside
            // the transaction amounts (migration 062), at the same
            // effective rate the GL used.
            var ledgerHasBase = PartyLedger.ColumnExists(connection, tx, fxProvider, "party_ledger", "base_debit");
            if (kind == InvDocKind.SalesReturn)
            {
                // G16/G17: the credit note's own ledger row is written
                // through the shared PartyLedger writer so its id is
                // known — it becomes the allocation SOURCE that settles
                // the origin invoice (and, later, other open invoices
                // through PayRecWin). Amounts and base conversion are
                // identical to the raw insert below (same stored total,
                // same effective rate).
                salesReturnLedgerId = PartyLedger.WriteEntry(
                    connection, tx, fxProvider,
                    Company, partyKind, partyId,
                    doc.KindCode, docId, doc.DocNo,
                    doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    debit, credit, doc.CurrencyCode,
                    "Auto post",
                    exchangeRate: fx.Rate);
            }
            else
            {
            using var led = connection.CreateCommand();
            led.Transaction = tx;
            led.CommandText = ledgerHasBase
                ? """
                INSERT INTO party_ledger
                (company_id, party_kind, party_id, doc_kind, doc_id, doc_no, entry_date, debit, credit, currency_code, note, base_debit, base_credit, exchange_rate)
                VALUES
                ($company, $pk, $pid, $dk, $did, $dno, $date, $debit, $credit, $cur, $note, $baseDebit, $baseCredit, $rate);
                """
                : """
                INSERT INTO party_ledger
                (company_id, party_kind, party_id, doc_kind, doc_id, doc_no, entry_date, debit, credit, currency_code, note)
                VALUES
                ($company, $pk, $pid, $dk, $did, $dno, $date, $debit, $credit, $cur, $note);
                """;
            Add(led, "$company", Company);
            Add(led, "$pk", partyKind);
            Add(led, "$pid", partyId);
            Add(led, "$dk", doc.KindCode);
            Add(led, "$did", docId);
            Add(led, "$dno", doc.DocNo);
            Add(led, "$date", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(led, "$debit", ledgerDebit);
            Add(led, "$credit", ledgerCredit);
            Add(led, "$cur", doc.CurrencyCode);
            Add(led, "$note", "Auto post");
            if (ledgerHasBase)
            {
                Add(led, "$baseDebit", FxRates.ToBase(ledgerDebit, fx.Rate));
                Add(led, "$baseCredit", FxRates.ToBase(ledgerCredit, fx.Rate));
                Add(led, "$rate", fx.Rate);
            }
            led.ExecuteNonQuery();
            }

            // Settlement at posting (Step 4, sweep B-03): money collected
            // on the document itself (paid_amount — POS cash sales carry
            // the full total) is a real party_ledger settlement entry in
            // this same transaction, pre-allocated to this document, so
            // the party balance falls by exactly the collected amount and
            // PayRecWin never sees it as an unallocated payment. The GL
            // cash/bank leg for the same money was posted by Step 3's
            // GlPosting above — the two stay consistent because both are
            // driven by the same paid_amount in the same transaction.
            // Returns are not payments and never take this path.
            if (effects.Settlement && doc.PaidAmount > 0m && kind is InvDocKind.SalesInvoice or InvDocKind.PurchaseInvoice or InvDocKind.PosSale)
            {
                // Withholding (W1): money collected at posting can only
                // settle the NET payable — the withheld part is never
                // payable to the supplier.
                var settled = Math.Min(doc.PaidAmount,
                    kind == InvDocKind.PurchaseInvoice ? doc.PostingTotal - withholding.Amount : doc.PostingTotal);
                if (settled > 0m)
                {
                    var (payDebit, payCredit) = PartyLedger.SettlementSides(partyKind, settled);
                    var paymentLedgerId = PartyLedger.WriteEntry(
                        connection, tx,
                        DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite",
                        Company, partyKind, partyId,
                        isSales ? "RCV" : "PAY", docId, doc.DocNo,
                        doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        payDebit, payCredit, doc.CurrencyCode,
                        "Collected at document posting",
                        exchangeRate: fx.Rate);

                    using var alloc = connection.CreateCommand();
                    alloc.Transaction = tx;
                    alloc.CommandText = """
                        INSERT INTO payment_allocations
                            (allocation_id, company_id, party_kind, party_id, payment_ledger_id, doc_table, doc_id, doc_no, amount, allocated_by, note)
                        VALUES
                            ($id, $company, $pk, $pid, $payment, $table, $did, $dno, $amount, $user, $note);
                        """;
                    Add(alloc, "$id", Guid.NewGuid().ToString("D"));
                    Add(alloc, "$company", Company);
                    Add(alloc, "$pk", partyKind);
                    Add(alloc, "$pid", partyId);
                    Add(alloc, "$payment", paymentLedgerId);
                    Add(alloc, "$table", isSales ? "SALES" : "PURCHASE");
                    Add(alloc, "$did", docId);
                    Add(alloc, "$dno", doc.DocNo);
                    Add(alloc, "$amount", settled);
                    Add(alloc, "$user", userId);
                    Add(alloc, "$note", "Collected at document posting");
                    alloc.ExecuteNonQuery();
                }
            }
        }

        // G16/G17/G18: an ordinary sales return (native window path —
        // not a POS-context return, whose unsettling above already
        // mirrors its settlement, and not a generated full reversal,
        // whose UnsettleOriginalOnReversal owns the original's
        // settlement) settles its origin invoice in THIS transaction:
        // the cash-refunded part leaves as a party-ledger debit mirror
        // (the POS-return pattern), and the remaining net credit is
        // auto-allocated from the credit note to the origin invoice so
        // its paid_amount — hence its open amount — falls by exactly
        // the credit the GL took off Receivable.
        if (kind == InvDocKind.SalesReturn
            && pos is null
            && salesReturnLedgerId is long creditNoteLedgerId
            && doc.OriginalDocKind == InvDocKind.SalesInvoice
            && doc.OriginalDocId is long originDocId
            && doc.PartyId is long returnPartyId
            && !IsGeneratedFullReversal(connection, tx, doc))
        {
            SettleSalesReturnAgainstOriginal(
                connection, tx, guidKey, doc, creditNoteLedgerId,
                originDocId, returnPartyId, fx.Rate, userId);
        }

        // (Inventory effects were applied before the GL block above —
        // Step 6 ordering, so COGS reads the engine's movement costs.)

        // W8: unified document event (migration 103), same transaction.
        if (doc is not null)
            DocEvents.Write(connection, tx, postProvider, guidKey,
                isSales ? "SALES" : "PURCHASE", doc.KindCode, docId, doc.DocNo,
                DocEventTypes.Posted, userId,
                $"grand_total={doc.GrandTotal.ToString(CultureInfo.InvariantCulture)} {doc.CurrencyCode}");

        // Warehouse bins (migration 166): putaway on receipts, directed
        // picking on issues, inside this posting transaction.
        if (doc is not null)
            BinRepo.ApplyPostingEffects(connection, tx, postProvider, Company, doc, userId);

        // Sales commissions, ATOMIC with posting: a sales invoice or
        // POS sale earns its Sales/Profit entries (net-of-tax, base
        // currency, the document rep or — POS only — the company's
        // default rep setting) and a sales return (POS returns
        // included) claws back proportionally (Sales/Profit +
        // Collection) inside this same transaction — every native
        // caller (InvoiceWin, the sales-return window, the till,
        // reversal documents) is covered, and a commission failure
        // rolls the posting back instead of losing the entries after
        // commit.
        if (kind is InvDocKind.SalesInvoice or InvDocKind.PosSale)
            CommRepository.GenerateForInvoiceInTransactionAsync(
                connection, tx, postProvider, docId, userId).GetAwaiter().GetResult();
        else if (kind == InvDocKind.SalesReturn)
            CommRepository.GenerateForReturnInTransactionAsync(
                connection, tx, postProvider, docId, userId).GetAwaiter().GetResult();

        // Customer price (Man 2026-12-24): a posted sales invoice /
        // POS sale records the price this customer actually paid
        // whenever it differs from the item/unit sale price; a
        // sales return writes the compensating entry. Same
        // transaction as the posting itself — never a side write.
        if (kind is InvDocKind.SalesInvoice or InvDocKind.PosSale or InvDocKind.SalesReturn)
            CustPriceHist.RecordPostedSalesDoc(connection, tx, postProvider, docId, userId);

        tx.Commit();
    }


    private static void EvaluateManualPurchaseMatch(
        DbConnection connection, DbTransaction tx, string provider,
        string guidKey, InvDoc doc, string userId)
    {
        if (!PartyLedger.TableExists(connection, tx, provider, "purchase_match_policies") ||
            !PartyLedger.TableExists(connection, tx, provider, "purchase_match_evaluations"))
            throw new InvalidOperationException(
                "Purchase three-way-match controls are not installed; the supplier invoice cannot be posted safely.");

        var policy = PurchaseMatchPolicy.Default();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT is_enabled, require_receipt_match, price_warning_percent, price_block_percent,
                       tax_warning_percent, tax_block_percent, base_variance_warning_amount,
                       base_variance_block_amount, policy_version, receipt_over_tolerance_pct
                FROM purchase_match_policies
                WHERE company_code = $company
                LIMIT 1;
                """;
            Add(cmd, "$company", Company);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                policy = new PurchaseMatchPolicy(
                    Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                    Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
                    ReceiptOverTolerancePct: reader.IsDBNull(9)
                        ? 0m
                        : Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture));
            }
        }
        policy.Validate();
        if (!policy.IsEnabled)
            return;
        if (doc.Lines.Count == 0)
            throw new InvalidOperationException("A supplier invoice requires at least one line.");

        var lineKinds = new List<object>();
        var allService = true;
        foreach (var line in doc.Lines)
        {
            var classification = "Unknown";
            if (line.ItemId is long itemId && itemId > 0)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                var notDeleted = provider == "PostgreSQL" ? "is_deleted = FALSE" : "is_deleted = 0";
                cmd.CommandText = $"""
                    SELECT is_stocked, is_service, item_type
                    FROM items
                    WHERE item_id = $item
                      AND (company_id = $company OR company_id = $guid)
                      AND {notDeleted}
                    LIMIT 1;
                    """;
                Add(cmd, "$item", itemId);
                Add(cmd, "$company", Company);
                Add(cmd, "$guid", guidKey);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    var stocked = !reader.IsDBNull(0) &&
                        Convert.ToBoolean(reader.GetValue(0), CultureInfo.InvariantCulture);
                    var service = !reader.IsDBNull(1) &&
                        Convert.ToBoolean(reader.GetValue(1), CultureInfo.InvariantCulture);
                    var itemType = reader.IsDBNull(2)
                        ? string.Empty
                        : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty;
                    classification = !ItemStockRule.IsStockable(stocked, service, itemType)
                        ? "Service"
                        : "Stock";
                }
            }
            if (classification != "Service")
                allService = false;
            lineKinds.Add(new { lineNo = line.LineNo, itemId = line.ItemId, classification });
        }

        var manualClassification = allService ? "Service" : "StockOrUnknown";
        if (!allService && doc.PaidAmount > 0m)
            throw new InvalidOperationException(
                "This stock supplier invoice has no goods receipt and is payment-blocked. " +
                "Post it on credit with no paid amount; payment requires release by another auditor.");

        var evaluation = allService
            ? new PurchaseMatchEvaluation("Pass", ManualServiceReasons, policy.PolicyVersion)
            : PurchaseMatchPolicyEvaluator.Evaluate(policy,
                new PurchaseMatchVariance(0m, 0m, Math.Abs(doc.PostingTotal), HasReceiptMatch: false));
        var reasons = allService
            ? evaluation.ReasonCodes
            : evaluation.ReasonCodes.Concat(ManualStockReasons).ToArray();

        int nextVersion;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT COALESCE(MAX(evaluation_version), 0) + 1
                FROM purchase_match_evaluations
                WHERE company_code = $company AND invoice_doc_id = $invoice;
                """;
            Add(cmd, "$company", Company);
            Add(cmd, "$invoice", doc.DocId);
            nextVersion = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        var policySnapshot = System.Text.Json.JsonSerializer.Serialize(new
        {
            policyEnabled = policy.IsEnabled,
            requireReceiptMatch = policy.RequireReceiptMatch,
            priceWarning = policy.PriceWarningPercent,
            priceBlock = policy.PriceBlockPercent,
            taxWarning = policy.TaxWarningPercent,
            taxBlock = policy.TaxBlockPercent,
            baseWarning = policy.BaseVarianceWarningAmount,
            baseBlock = policy.BaseVarianceBlockAmount,
            receiptOverTolerancePct = policy.ReceiptOverTolerancePct,
            policyVersion = policy.PolicyVersion
        });
        var resultSnapshot = System.Text.Json.JsonSerializer.Serialize(new
        {
            priceVariancePercent = 0m,
            taxVariancePercent = 0m,
            absoluteBaseVariance = allService ? 0m : Math.Abs(doc.PostingTotal),
            manualClassification,
            lineClassifications = lineKinds,
            matchDetails = Array.Empty<object>(),
            decision = evaluation.Decision,
            reasonCodes = reasons
        });
        var json = provider == "PostgreSQL" ? "CAST($value AS jsonb)" : "$value";
        using var insert = connection.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = $"""
            INSERT INTO purchase_match_evaluations
                (evaluation_id, company_code, invoice_doc_id, evaluation_version, policy_version,
                 decision, reason_codes_json, policy_snapshot_json, result_snapshot_json, evaluated_by)
            VALUES
                ($id, $company, $invoice, $version, $policyVersion,
                 $decision, {json.Replace("$value", "$reasons")},
                 {json.Replace("$value", "$policySnapshot")},
                 {json.Replace("$value", "$resultSnapshot")}, $actor);
            """;
        var evaluationId = Guid.NewGuid();
        Add(insert, "$id", provider == "PostgreSQL" ? evaluationId : evaluationId.ToString("D"));
        Add(insert, "$company", Company);
        Add(insert, "$invoice", doc.DocId);
        Add(insert, "$version", nextVersion);
        Add(insert, "$policyVersion", policy.PolicyVersion);
        Add(insert, "$decision", evaluation.Decision);
        Add(insert, "$reasons", System.Text.Json.JsonSerializer.Serialize(reasons));
        Add(insert, "$policySnapshot", policySnapshot);
        Add(insert, "$resultSnapshot", resultSnapshot);
        Add(insert, "$actor", userId.Trim());
        insert.ExecuteNonQuery();
    }

    /// <summary>
    /// G16/G17/G18 settlement of an ordinary sales return against its
    /// origin invoice, inside the return's posting transaction:
    /// 1. A cash/bank refund (PaidAmount &gt; 0) writes a party-ledger
    ///    DEBIT mirror on the return document — the exact mirror the
    ///    POS-return path writes for a refunded settlement — so the
    ///    party's net credit from this return is total − refund,
    ///    matching the GL (Cr cash/bank for the refund, Cr Receivable
    ///    only for the remainder, per BuildGlLines).
    /// 2. The remaining net credit is auto-allocated to the origin
    ///    invoice: a payment_allocations row whose SOURCE is the credit
    ///    note's own party-ledger entry (the G17 model — the same row
    ///    PayRecWin can later allocate to other invoices), capped at
    ///    the origin's open amount, and the origin's paid_amount rises
    ///    by the allocated amount in the same transaction. Document
    ///    position and party-ledger position therefore agree.
    /// </summary>
    private static void SettleSalesReturnAgainstOriginal(
        DbConnection connection, DbTransaction tx, string companyGuidKey,
        InvDoc returnDoc, long creditNoteLedgerId,
        long originDocId, long partyId, decimal effectiveRate, string userId)
    {
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var notDeleted = "is_deleted = 0";

        string originCompanyKey;
        string originDocNo;
        decimal originTotal, originPaid;
        using (var origin = connection.CreateCommand())
        {
            origin.Transaction = tx;
            origin.CommandText = $"""
                SELECT CAST(company_id AS TEXT), doc_no, grand_total, paid_amount
                FROM sales_documents
                WHERE doc_id = $id AND (company_id = $company OR company_id = $guid)
                  AND status = 'Posted' AND {notDeleted}
                {(provider == "PostgreSQL" ? "FOR UPDATE" : string.Empty)}
                """;
            Add(origin, "$id", originDocId);
            Add(origin, "$company", Company);
            Add(origin, "$guid", companyGuidKey);
            using var reader = origin.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("The origin invoice was not found as posted in the current company; the return was rolled back.");
            originCompanyKey = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? Company;
            originDocNo = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
            originTotal = Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture);
            originPaid = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture);
        }

        var refund = Math.Min(Math.Max(returnDoc.PaidAmount, 0m), returnDoc.PostingTotal);
        if (refund > 0m)
        {
            PartyLedger.WriteEntry(
                connection, tx, provider,
                Company, "C", partyId,
                returnDoc.KindCode, returnDoc.DocId, returnDoc.DocNo,
                returnDoc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                refund, 0m, returnDoc.CurrencyCode,
                "Sales return refund paid to customer",
                exchangeRate: effectiveRate);
        }

        var netCredit = returnDoc.PostingTotal - refund;
        var openAmount = Math.Max(0m, originTotal - originPaid);
        var allocate = Math.Min(netCredit, openAmount);
        if (allocate <= 0m) return;

        var hasDocumentCompany = PartyLedger.ColumnExists(
            connection, tx, provider, "payment_allocations", "document_company_id");
        using (var alloc = connection.CreateCommand())
        {
            alloc.Transaction = tx;
            alloc.CommandText = hasDocumentCompany
                ? """
                  INSERT INTO payment_allocations
                      (allocation_id, company_id, document_company_id, party_kind, party_id, payment_ledger_id, doc_table, doc_id, doc_no, amount, allocated_by, note)
                  VALUES
                      ($id, $company, $documentCompany, 'C', $party, $payment, 'SALES', $did, $dno, $amount, $user, $note);
                  """
                : """
                  INSERT INTO payment_allocations
                      (allocation_id, company_id, party_kind, party_id, payment_ledger_id, doc_table, doc_id, doc_no, amount, allocated_by, note)
                  VALUES
                      ($id, $company, 'C', $party, $payment, 'SALES', $did, $dno, $amount, $user, $note);
                  """;
            Add(alloc, "$id", Guid.NewGuid().ToString("D"));
            Add(alloc, "$company", Company);
            if (hasDocumentCompany)
                Add(alloc, "$documentCompany", originCompanyKey);
            Add(alloc, "$party", partyId);
            Add(alloc, "$payment", creditNoteLedgerId);
            Add(alloc, "$did", originDocId);
            Add(alloc, "$dno", originDocNo);
            Add(alloc, "$amount", allocate);
            Add(alloc, "$user", userId);
            Add(alloc, "$note", $"Credit note {returnDoc.DocNo} auto-allocated to origin invoice");
            alloc.ExecuteNonQuery();
        }

        using (var settle = connection.CreateCommand())
        {
            settle.Transaction = tx;
            settle.CommandText = $"""
                UPDATE sales_documents
                SET paid_amount = paid_amount + $amount
                WHERE doc_id = $id AND CAST(company_id AS TEXT) = $documentCompany AND {notDeleted};
                """;
            Add(settle, "$amount", allocate);
            Add(settle, "$id", originDocId);
            Add(settle, "$documentCompany", originCompanyKey);
            if (settle.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The origin invoice could not be settled by the credit note; the return was rolled back.");
        }
    }

    // ---------------------------------------------------------------
    // Build POS 066: session / tender gate + tender writes
    // ---------------------------------------------------------------

    /// <summary>
    /// Mirrors only the settlement created when the original POS sale was
    /// posted. The refund, mirrored party-ledger entry, original paid amount
    /// and the exact originating allocation are updated under the caller's
    /// document transaction. External receipt allocations are deliberately
    /// preserved.
    /// </summary>
    private static void UnsettleOriginalOnPosReturn(
        DbConnection connection, DbTransaction tx, string companyGuidKey,
        long originalDocId, long partyId, InvDoc returnDoc,
        decimal refundCollected)
    {
        if (refundCollected <= 0m) return;

        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var notDeleted = "is_deleted = 0";
        decimal originalPaid;
        using (var original = connection.CreateCommand())
        {
            original.Transaction = tx;
            original.CommandText = provider == "PostgreSQL"
                ? $"""
                   SELECT paid_amount
                   FROM sales_documents
                   WHERE doc_id=$id AND (company_id=$company OR company_id=$guid)
                     AND status='Posted' AND {notDeleted}
                   FOR UPDATE;
                   """
                : $"""
                   SELECT paid_amount
                   FROM sales_documents
                   WHERE doc_id=$id AND (company_id=$company OR company_id=$guid)
                     AND status='Posted' AND {notDeleted};
                   """;
            Add(original, "$id", originalDocId);
            Add(original, "$company", Company);
            Add(original, "$guid", companyGuidKey);
            var value = original.ExecuteScalar();
            if (value is null or DBNull)
                throw new InvalidOperationException("The original POS sale is not posted in the current company.");
            originalPaid = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
        }

        if (refundCollected > originalPaid)
            throw new InvalidOperationException(
                $"The POS refund {refundCollected} exceeds the original sale's remaining collected amount {originalPaid}.");

        var hasBase = PartyLedger.ColumnExists(connection, tx, provider, "party_ledger", "base_debit");
        var select = $"""
            SELECT ledger_id, debit, credit, currency_code{(hasBase ? ", base_debit, base_credit, exchange_rate" : string.Empty)}
            FROM party_ledger
            WHERE company_id=$company AND party_id=$party AND doc_id=$original
              AND doc_kind='RCV'
            ORDER BY ledger_id;
            """;
        var settlements = new List<(long LedgerId, decimal Debit, decimal Credit, string Currency,
            decimal? BaseDebit, decimal? BaseCredit, decimal Rate)>();
        using (var find = connection.CreateCommand())
        {
            find.Transaction = tx;
            find.CommandText = select;
            Add(find, "$company", Company);
            Add(find, "$party", partyId);
            Add(find, "$original", originalDocId);
            using var reader = find.ExecuteReader();
            while (reader.Read())
            {
                settlements.Add((
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture),
                    reader.IsDBNull(3) ? returnDoc.CurrencyCode : reader.GetString(3),
                    hasBase && !reader.IsDBNull(4) ? Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture) : null,
                    hasBase && !reader.IsDBNull(5) ? Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture) : null,
                    hasBase && !reader.IsDBNull(6) ? Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture) : returnDoc.ExchangeRate));
            }
        }

        var remaining = refundCollected;
        foreach (var settlement in settlements)
        {
            if (remaining <= 0m) break;
            var settledAmount = Math.Max(settlement.Debit, settlement.Credit);
            var mirrorAmount = Math.Min(settledAmount, remaining);
            if (mirrorAmount <= 0m) continue;

            var (mirrorDebit, mirrorCredit) = settlement.Credit >= settlement.Debit
                ? (mirrorAmount, 0m)
                : (0m, mirrorAmount);

            if (settlement.BaseDebit.HasValue && settlement.BaseCredit.HasValue)
            {
                // A PARTIAL refund mirrors only its share of the
                // settlement's stored base amounts (mirror / settled):
                // copying the full base swapped left the party ledger's
                // base balance overstated by the un-refunded remainder
                // even though the transaction amounts netted correctly.
                // A full refund keeps the exact stored base (ratio 1).
                var baseDebit = decimal.Round(
                    settlement.BaseCredit.Value * mirrorAmount / settledAmount,
                    4, MidpointRounding.AwayFromZero);
                var baseCredit = decimal.Round(
                    settlement.BaseDebit.Value * mirrorAmount / settledAmount,
                    4, MidpointRounding.AwayFromZero);
                PartyLedger.WriteEntry(
                    connection, tx, provider, Company, "C", partyId,
                    returnDoc.KindCode, returnDoc.DocId, returnDoc.DocNo,
                    returnDoc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    mirrorDebit, mirrorCredit, settlement.Currency,
                    $"POS return refund of settlement collected at posting for {returnDoc.OriginalDocNo}",
                    exchangeRate: settlement.Rate,
                    baseDebit: baseDebit,
                    baseCredit: baseCredit);
            }
            else
            {
                PartyLedger.WriteEntry(
                    connection, tx, provider, Company, "C", partyId,
                    returnDoc.KindCode, returnDoc.DocId, returnDoc.DocNo,
                    returnDoc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    mirrorDebit, mirrorCredit, settlement.Currency,
                    $"POS return refund of settlement collected at posting for {returnDoc.OriginalDocNo}",
                    exchangeRate: settlement.Rate);
            }

            // Only reduce the allocation created by this exact settlement
            // ledger row. Allocations from later cash-receipt vouchers must
            // not be consumed by a POS refund. A fully consumed allocation
            // is deleted outright: payment_allocations.amount carries a
            // CHECK (amount > 0), so updating it to zero would fail.
            int allocationRows;
            using (var consume = connection.CreateCommand())
            {
                consume.Transaction = tx;
                consume.CommandText = """
                    DELETE FROM payment_allocations
                    WHERE company_id=$company AND doc_id=$original
                      AND doc_table='SALES' AND payment_ledger_id=$payment
                      AND amount = $refund;
                    """;
                Add(consume, "$refund", mirrorAmount);
                Add(consume, "$company", Company);
                Add(consume, "$original", originalDocId);
                Add(consume, "$payment", settlement.LedgerId);
                allocationRows = consume.ExecuteNonQuery();
            }
            if (allocationRows == 0)
            {
                using var allocation = connection.CreateCommand();
                allocation.Transaction = tx;
                allocation.CommandText = """
                    UPDATE payment_allocations
                    SET amount = amount - $refund
                    WHERE company_id=$company AND doc_id=$original
                      AND doc_table='SALES' AND payment_ledger_id=$payment
                      AND amount > $refund;
                    """;
                Add(allocation, "$refund", mirrorAmount);
                Add(allocation, "$company", Company);
                Add(allocation, "$original", originalDocId);
                Add(allocation, "$payment", settlement.LedgerId);
                allocationRows = allocation.ExecuteNonQuery();
            }
            if (allocationRows == 0)
                throw new InvalidOperationException(
                    "The original POS settlement allocation is missing or smaller than the refund; the return was rolled back.");

            remaining -= mirrorAmount;
        }

        if (remaining > 0m)
            throw new InvalidOperationException(
                $"The original POS sale has no matching at-posting settlement for refund remainder {remaining}; the return was rolled back.");

        using (var updateOriginal = connection.CreateCommand())
        {
            updateOriginal.Transaction = tx;
            updateOriginal.CommandText = """
                UPDATE sales_documents
                SET paid_amount = paid_amount - $refund
                WHERE doc_id=$id AND (company_id=$company OR company_id=$guid)
                  AND status='Posted' AND paid_amount >= $refund;
                """;
            Add(updateOriginal, "$refund", refundCollected);
            Add(updateOriginal, "$id", originalDocId);
            Add(updateOriginal, "$company", Company);
            Add(updateOriginal, "$guid", companyGuidKey);
            if (updateOriginal.ExecuteNonQuery() != 1)
                throw new InvalidOperationException(
                    "The original POS sale settlement changed during refund posting; the return was rolled back.");
        }
    }

    /// <summary>Validates the POS context inside the posting
    /// transaction: the session must exist and be Open for this
    /// company (or session-less mode must be explicitly enabled), and
    /// the tenders must settle the document's STORED total exactly.
    /// Also stamps the transient split onto the loaded document so
    /// BuildGlLines posts the cash/card settlement legs honestly.</summary>
    private static void ValidatePosContext(DbConnection connection, DbTransaction tx, InvDoc doc, PosPostingContext pos, string userId)
    {
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = false" : "is_deleted = 0";
        if (pos.SessionId is Guid sessionId)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT status FROM pos_sessions WHERE company_id=$company AND id=$id AND {notDeleted};";
            Add(cmd, "$company", Company);
            Add(cmd, "$id", sessionId.ToString("D"));
            var status = cmd.ExecuteScalar();
            if (status is null or DBNull)
                throw new AppError(ErrorCodes.PosNoOpenSession,
                    "The POS session for this sale was not found for the current company.", sessionId.ToString("D"));
            if (!string.Equals(Convert.ToString(status, CultureInfo.InvariantCulture), "Open", StringComparison.Ordinal))
                throw new AppError(ErrorCodes.PosNoOpenSession,
                    "The POS session for this sale is not open; no sale can post outside an open session.", sessionId.ToString("D"));
        }
        else
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT allow_sessionless FROM pos_settings WHERE company_id=$company;";
            Add(cmd, "$company", Company);
            var allowed = cmd.ExecuteScalar();
            var isAllowed = allowed is not null and not DBNull && Convert.ToBoolean(allowed, CultureInfo.InvariantCulture);
            if (!isAllowed)
                throw new AppError(ErrorCodes.PosNoOpenSession,
                    "No POS session is open and this company has not enabled session-less selling.");
        }

        var decimals = ShouTech.Domain.Entities.PosTenderMath.DecimalsForCurrency(doc.CurrencyCode);
        if (doc.Kind == InvDocKind.PosSale)
        {
            ShouTech.Domain.Entities.PosTenderMath.ValidateSaleTenders(doc.PostingTotal, pos.Tenders, doc.PartyId is not null, pos.ExchangeCredit, decimals);
            var collected = ShouTech.Domain.Entities.PosTenderMath.CollectedAmount(pos.Tenders);
            if (ShouTech.Domain.Entities.PosTenderMath.Round(doc.PaidAmount, decimals) != ShouTech.Domain.Entities.PosTenderMath.Round(collected, decimals))
                throw new AppError(ErrorCodes.PosTenderMismatch,
                    $"The document paid_amount {doc.PaidAmount} does not equal the collected tenders {collected} (cash + card + points).");
            doc.PosCashApplied = ShouTech.Domain.Entities.PosTenderMath.CashApplied(pos.Tenders);
            doc.PosCardApplied = ShouTech.Domain.Entities.PosTenderMath.CardApplied(pos.Tenders);
            doc.PosPointsApplied = ShouTech.Domain.Entities.PosTenderMath.PointsApplied(pos.Tenders);
            var settings = ReadPosSettings(connection, tx);
            ResolvePosTenderMethods(connection, tx, doc, pos, isReturn: false);
            ApplyPosLoyaltySale(connection, tx, doc, pos, settings, userId);
        }
        else if (doc.Kind == InvDocKind.SalesReturn)
        {
            // Refund rows carry NEGATIVE amounts; their magnitudes must
            // settle the return total, and the collected refund must
            // equal the return document's paid_amount (its GL mirror).
            foreach (var tender in pos.Tenders)
                if (tender.Amount > 0)
                    throw new AppError(ErrorCodes.PosTenderInvalid,
                        "A POS return tender is a refund and must carry a negative amount.");
            var total = -pos.Tenders.Sum(t => t.Amount);
            var collected = -(ShouTech.Domain.Entities.PosTenderMath.CashApplied(pos.Tenders)
                + ShouTech.Domain.Entities.PosTenderMath.CardApplied(pos.Tenders)
                + ShouTech.Domain.Entities.PosTenderMath.PointsApplied(pos.Tenders));
            if (ShouTech.Domain.Entities.PosTenderMath.Round(total, decimals) != ShouTech.Domain.Entities.PosTenderMath.Round(doc.PostingTotal, decimals))
                throw new AppError(ErrorCodes.PosTenderMismatch,
                    $"Refund tenders {total} do not settle the return total {doc.PostingTotal}.");
            if (ShouTech.Domain.Entities.PosTenderMath.Round(collected, decimals) != ShouTech.Domain.Entities.PosTenderMath.Round(doc.PaidAmount, decimals))
                throw new AppError(ErrorCodes.PosTenderMismatch,
                    $"The return paid_amount {doc.PaidAmount} does not equal the refunded cash + card + points {collected}.");
            doc.PosCashApplied = -ShouTech.Domain.Entities.PosTenderMath.CashApplied(pos.Tenders);
            doc.PosCardApplied = -ShouTech.Domain.Entities.PosTenderMath.CardApplied(pos.Tenders);
            doc.PosPointsApplied = -ShouTech.Domain.Entities.PosTenderMath.PointsApplied(pos.Tenders);
            var settings = ReadPosSettings(connection, tx);
            ResolvePosTenderMethods(connection, tx, doc, pos, isReturn: true);
            ApplyPosLoyaltyReturn(connection, tx, doc, pos, settings, userId);
        }
    }

    private static bool PosBool(object? value)
        => value is not null and not DBNull && Convert.ToBoolean(value, CultureInfo.InvariantCulture);

    private static decimal PosDec(object? value)
        => value is null or DBNull ? 0m : Convert.ToDecimal(value, CultureInfo.InvariantCulture);

    private static PosSettings ReadPosSettings(DbConnection connection, DbTransaction tx)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = """
            SELECT allow_sessionless, default_terminal_code, default_warehouse_id, held_bills_limit,
                   returns_window_days, auto_print_receipt, receipt_width_mm, receipt_margin_right_mm,
                   receipt_margin_left_mm, receipt_margin_top_mm, receipt_header_text, receipt_footer_text,
                   loyalty_enabled, loyalty_earn_pct, loyalty_redeem_pct, loyalty_min_points
            FROM pos_settings WHERE company_id=$company;
            """;
        Add(cmd, "$company", Company);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return new PosSettings();
        return new PosSettings
        {
            AllowSessionless = PosBool(reader.GetValue(0)),
            DefaultTerminalCode = reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture),
            DefaultWarehouseId = reader.IsDBNull(2) ? null : Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture),
            HeldBillsLimit = reader.IsDBNull(3) ? 3 : Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture),
            ReturnsWindowDays = reader.IsDBNull(4) ? 0 : Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture),
            AutoPrintReceipt = reader.IsDBNull(5) || PosBool(reader.GetValue(5)),
            ReceiptWidthMm = reader.IsDBNull(6) ? 80 : Convert.ToInt32(reader.GetValue(6), CultureInfo.InvariantCulture),
            ReceiptMarginRightMm = reader.IsDBNull(7) ? 5 : Convert.ToInt32(reader.GetValue(7), CultureInfo.InvariantCulture),
            ReceiptMarginLeftMm = reader.IsDBNull(8) ? 5 : Convert.ToInt32(reader.GetValue(8), CultureInfo.InvariantCulture),
            ReceiptMarginTopMm = reader.IsDBNull(9) ? 0 : Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture),
            ReceiptHeaderText = reader.IsDBNull(10) ? null : Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture),
            ReceiptFooterText = reader.IsDBNull(11) ? null : Convert.ToString(reader.GetValue(11), CultureInfo.InvariantCulture),
            LoyaltyEnabled = PosBool(reader.GetValue(12)),
            LoyaltyEarnPct = PosDec(reader.GetValue(13)),
            LoyaltyRedeemPct = PosDec(reader.GetValue(14)),
            LoyaltyMinPoints = PosDec(reader.GetValue(15))
        };
    }

    private static List<PosPaymentMethod> ReadPosPaymentMethods(DbConnection connection, DbTransaction tx)
        => ReadPaymentMethods(connection, tx, posOnly: true);

    /// <summary>payment_methods resolved for the company (company rows
    /// override the global defaults by code). POS reads only
    /// POS-enabled rows (its historical behaviour); invoice payment
    /// allocations read every ACTIVE method, POS-enabled or not —
    /// a bank-transfer or cheque method need not be a till button to
    /// settle an invoice.</summary>
    private static List<PosPaymentMethod> ReadPaymentMethods(
        DbConnection connection, DbTransaction? tx, bool posOnly)
    {
        var isPg = DatabaseRuntime.IsPostgreSql();
        var boolTrue = isPg ? "true" : "1";
        var notDeleted = isPg ? "is_deleted = false" : "is_deleted = 0";
        var scope = posOnly ? $"is_pos_enabled = {boolTrue}" : $"is_active = {boolTrue}";
        var byCode = new Dictionary<string, PosPaymentMethod>(StringComparer.OrdinalIgnoreCase);
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT code, name_en, name_ar, kind, gl_account_code, settlement_bank_code,
                   commission_pct, commission_cap, commission_account_code, requires_reference, commission_fixed,
                   shortcut, pos_sort_order
            FROM payment_methods
            WHERE (company_id = '' OR company_id = $company) AND {scope}
              AND COALESCE(is_active, {boolTrue}) = {boolTrue} AND {notDeleted}
            ORDER BY CASE WHEN company_id = '' THEN 0 ELSE 1 END, pos_sort_order, code;
            """;
        Add(cmd, "$company", Company);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var method = new PosPaymentMethod
            {
                Code = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                NameEn = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                NameAr = reader.IsDBNull(2) ? null : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture),
                Kind = Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "Other",
                GlAccountCode = reader.IsDBNull(4) ? null : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture),
                SettlementBankCode = reader.IsDBNull(5) ? null : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture),
                CommissionPct = PosDec(reader.GetValue(6)),
                CommissionCap = PosDec(reader.GetValue(7)),
                CommissionAccountCode = reader.IsDBNull(8) ? null : Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture),
                RequiresReference = PosBool(reader.GetValue(9)),
                CommissionFixed = PosDec(reader.GetValue(10)),
                Shortcut = reader.IsDBNull(11) ? null : Convert.ToString(reader.GetValue(11), CultureInfo.InvariantCulture),
                SortOrder = reader.IsDBNull(12) ? 0 : Convert.ToInt32(reader.GetValue(12), CultureInfo.InvariantCulture)
            };
            if (method.Code.Length > 0) byCode[method.Code] = method;
        }
        return byCode.Values.OrderBy(m => m.SortOrder).ThenBy(m => m.Code, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---- Invoice payment-method allocations (migration 189) ----------
    // The invoice counterpart of the POS tenders above: the split the
    // user allocates in the payment-methods window beside the payment
    // amount field. Same payment_methods definitions, same commission
    // math (PosPaymentMethodMath.CommissionFor — the single point the
    // Tools definition's fixed/percent fields will feed), same
    // snapshot discipline; only the document kinds and the GL sides
    // differ (sales/purchase invoices and returns).

    private static bool HasAllocTable(DbConnection connection, DbTransaction? tx)
        => PartyLedger.TableExists(connection, tx, Provider, "invoice_payment_allocations");

    /// <summary>Loads a document's stored allocations (empty when the
    /// table is absent on a pre-189 database or none were allocated).</summary>
    private static List<InvPayAlloc> ReadAllocations(
        DbConnection connection, DbTransaction? tx, long docId, InvDocKind kind)
    {
        var allocs = new List<InvPayAlloc>();
        if (docId <= 0 || !HasAllocTable(connection, tx)) return allocs;
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = false" : "is_deleted = 0";
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT method_code, method_kind, amount, reference,
                   gl_account_code, commission_amount, commission_account_code
            FROM invoice_payment_allocations
            WHERE company_id = $company AND doc_id = $id AND doc_kind = $kind AND {notDeleted}
            ORDER BY line_no;
            """;
        Add(cmd, "$company", Company);
        Add(cmd, "$id", docId);
        Add(cmd, "$kind", new InvDoc { Kind = kind }.KindCode);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            allocs.Add(new InvPayAlloc
            {
                MethodCode = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                MethodKind = reader.IsDBNull(1) ? string.Empty
                    : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                Amount = PosDec(reader.GetValue(2)),
                Reference = reader.IsDBNull(3) ? null
                    : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture),
                GlAccountCode = reader.IsDBNull(4) ? null
                    : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture),
                CommissionAmount = PosDec(reader.GetValue(5)),
                CommissionAccountCode = reader.IsDBNull(6) ? null
                    : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture)
            });
        }
        return allocs;
    }

    /// <summary>Replaces a draft's stored allocations inside the save
    /// transaction. Snapshots ride as carried on the document (null on
    /// a fresh allocation; a generated reversal's copied rows keep the
    /// original posting's snapshots so its GL mirrors exactly).</summary>
    private static void WriteAllocations(
        DbConnection connection, DbTransaction tx, InvDoc doc, long docId, string? actor)
    {
        if (!HasAllocTable(connection, tx))
        {
            if (doc.PaymentAllocations.Count > 0)
                throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                    "Payment-method allocations need migration 189; this database has not applied it yet.");
            return;
        }
        using (var del = connection.CreateCommand())
        {
            del.Transaction = tx;
            del.CommandText = """
                DELETE FROM invoice_payment_allocations
                WHERE company_id = $company AND doc_id = $id AND doc_kind = $kind;
                """;
            Add(del, "$company", Company);
            Add(del, "$id", docId);
            Add(del, "$kind", doc.KindCode);
            del.ExecuteNonQuery();
        }
        var lineNo = 0;
        foreach (var alloc in doc.PaymentAllocations)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO invoice_payment_allocations
                    (id, company_id, doc_id, doc_kind, line_no, method_code, method_kind,
                     amount, reference, gl_account_code, commission_amount,
                     commission_account_code, is_deleted, created_by)
                VALUES ($id, $company, $doc, $kind, $line, $method, $mkind,
                        $amount, $ref, $gl, $comm, $commAcc, FALSE, $user);
                """;
            Add(cmd, "$id", Guid.NewGuid().ToString("D"));
            Add(cmd, "$company", Company);
            Add(cmd, "$doc", docId);
            Add(cmd, "$kind", doc.KindCode);
            Add(cmd, "$line", ++lineNo);
            Add(cmd, "$method", alloc.MethodCode.Trim());
            Add(cmd, "$mkind", alloc.MethodKind ?? string.Empty);
            Add(cmd, "$amount", alloc.Amount);
            Add(cmd, "$ref", string.IsNullOrWhiteSpace(alloc.Reference) ? null : alloc.Reference.Trim());
            Add(cmd, "$gl", string.IsNullOrWhiteSpace(alloc.GlAccountCode) ? null : alloc.GlAccountCode.Trim());
            Add(cmd, "$comm", alloc.CommissionAmount);
            Add(cmd, "$commAcc", string.IsNullOrWhiteSpace(alloc.CommissionAccountCode)
                ? null : alloc.CommissionAccountCode.Trim());
            Add(cmd, "$user", string.IsNullOrWhiteSpace(actor)
                ? AppState.CurrentUser?.Username ?? Environment.UserName : actor.Trim());
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>Validates the document's allocations against the
    /// payment_methods definitions and stamps each row's kind, GL
    /// account and commission. Settlement account chain: the method's
    /// own GL account, else its deposit bank's GL account
    /// (settlement_bank_code → banks.gl_account_code), else the
    /// canonical cash box (Cash kind) / bank (every other collected
    /// kind). CREDIT stamps no account — BuildGlLines leaves that
    /// remainder on Receivable/Payable. A row already carrying a
    /// posted snapshot (generated reversal) keeps it verbatim.
    /// Commission uses the one shared math; a method charging
    /// commission without a commission account refuses (INV-6033),
    /// never silently drops it.</summary>
    private static void ResolveAllocations(DbConnection connection, DbTransaction tx, InvDoc doc, decimal total)
    {
        if (doc.PaymentAllocations.Count == 0) return;
        InvPayAllocMath.Validate(doc.Kind, total, doc.PaidAmount, doc.PaymentAllocations);
        if (doc.Kind == InvDocKind.SalesReturn &&
            string.Equals(doc.ReturnSourceKind, "DLV", StringComparison.OrdinalIgnoreCase))
            throw new AppError(ErrorCodes.InvoicePaymentAllocationInvalid,
                "A delivery-sourced return has no payment leg to allocate; its only GL is the stock-delivered relief.");
        var methods = ReadPaymentMethods(connection, tx, posOnly: false)
            .ToDictionary(m => m.Code, StringComparer.OrdinalIgnoreCase);
        foreach (var alloc in doc.PaymentAllocations)
        {
            if (!methods.TryGetValue(alloc.MethodCode.Trim(), out var method))
                throw new AppError(ErrorCodes.InvoicePaymentMethodInvalid,
                    $"Payment method '{alloc.MethodCode}' is not an active payment method for this company.",
                    alloc.MethodCode);
            alloc.MethodCode = method.Code;
            alloc.MethodKind = method.Kind;
            if (method.RequiresReference && string.IsNullOrWhiteSpace(alloc.Reference))
                throw new AppError(ErrorCodes.InvoicePaymentMethodInvalid,
                    $"Payment method '{method.Code}' requires a reference for this allocation.", method.Code);
            if (alloc.IsCredit)
            {
                alloc.GlAccountCode = null;
                alloc.CommissionAmount = 0m;
                alloc.CommissionAccountCode = null;
                continue;
            }
            var hasSnapshot = !string.IsNullOrWhiteSpace(alloc.GlAccountCode);
            if (!hasSnapshot)
            {
                var gl = string.IsNullOrWhiteSpace(method.GlAccountCode)
                    ? ResolveDepositBankAccount(connection, tx, method.SettlementBankCode)
                    : method.GlAccountCode!.Trim();
                alloc.GlAccountCode = gl ?? (string.Equals(method.Kind, "Cash", StringComparison.OrdinalIgnoreCase)
                    ? GlAccounts.Cash : GlAccounts.Bank);
                alloc.CommissionAmount = PosPaymentMethodMath.CommissionFor(method, alloc.Amount,
                    PosTenderMath.DecimalsForCurrency(doc.CurrencyCode));
                alloc.CommissionAccountCode = string.IsNullOrWhiteSpace(method.CommissionAccountCode)
                    ? null : method.CommissionAccountCode.Trim();
            }
            if (alloc.CommissionAmount > 0m && string.IsNullOrWhiteSpace(alloc.CommissionAccountCode))
                throw new AppError(ErrorCodes.InvoicePaymentMethodInvalid,
                    $"Payment method '{method.Code}' charges commission but has no commission expense account.",
                    method.Code);
            if (alloc.CommissionAmount > alloc.Amount)
                throw new AppError(ErrorCodes.InvoicePaymentMethodInvalid,
                    $"The {method.Code} commission cannot exceed its allocation.", method.Code);
        }
    }

    /// <summary>The GL account of a payment method's deposit bank
    /// (settlement_bank_code → banks.code), or null when the method
    /// names no bank or the bank carries no GL account.</summary>
    private static string? ResolveDepositBankAccount(
        DbConnection connection, DbTransaction tx, string? bankCode)
    {
        if (string.IsNullOrWhiteSpace(bankCode)) return null;
        if (!PartyLedger.TableExists(connection, tx, Provider, "banks")) return null;
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = false" : "is_deleted = 0";
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT gl_account_code FROM banks
            WHERE company_id = $company AND code = $code AND {notDeleted};
            """;
        Add(cmd, "$company", Company);
        Add(cmd, "$code", bankCode.Trim());
        var value = cmd.ExecuteScalar();
        var account = value is null or DBNull
            ? null : Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim();
        return string.IsNullOrWhiteSpace(account) ? null : account;
    }

    /// <summary>Stamps the resolved snapshots back onto the stored
    /// rows at posting, in the posting transaction.</summary>
    private static void StampAllocations(DbConnection connection, DbTransaction tx, InvDoc doc)
    {
        if (doc.PaymentAllocations.Count == 0 || !HasAllocTable(connection, tx)) return;
        var lineNo = 0;
        foreach (var alloc in doc.PaymentAllocations)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                UPDATE invoice_payment_allocations
                SET method_kind = $mkind, gl_account_code = $gl,
                    commission_amount = $comm, commission_account_code = $commAcc
                WHERE company_id = $company AND doc_id = $id AND doc_kind = $kind
                  AND line_no = $line;
                """;
            Add(cmd, "$mkind", alloc.MethodKind ?? string.Empty);
            Add(cmd, "$gl", alloc.GlAccountCode);
            Add(cmd, "$comm", alloc.CommissionAmount);
            Add(cmd, "$commAcc", alloc.CommissionAccountCode);
            Add(cmd, "$company", Company);
            Add(cmd, "$id", doc.DocId);
            Add(cmd, "$kind", doc.KindCode);
            Add(cmd, "$line", ++lineNo);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>The configured drawer accounts of the terminal this
    /// posting belongs to: the session's terminal, or — session-less
    /// selling — the POS settings' default terminal. Either account
    /// is null when the terminal (or the column, pre-119) configures
    /// none; callers then use the canonical Cash/Bank fallback.</summary>
    private static (string? Cash, string? Bank) ResolveTerminalAccounts(
        DbConnection connection, DbTransaction tx, PosPostingContext pos)
    {
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.TableExists(connection, tx, provider, "pos_terminals"))
            return (null, null);
        string? terminalCode = null;
        if (pos.SessionId is Guid sessionId)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT terminal_code FROM pos_sessions WHERE company_id=$company AND id=$id;";
            Add(cmd, "$company", Company);
            Add(cmd, "$id", sessionId.ToString("D"));
            var value = cmd.ExecuteScalar();
            terminalCode = value is null or DBNull
                ? null : Convert.ToString(value, CultureInfo.InvariantCulture);
        }
        if (string.IsNullOrWhiteSpace(terminalCode))
            terminalCode = ReadPosSettings(connection, tx).DefaultTerminalCode;
        if (string.IsNullOrWhiteSpace(terminalCode))
            return (null, null);
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = false" : "is_deleted = 0";
        var bankColumn = PartyLedger.ColumnExists(connection, tx, provider, "pos_terminals", "bank_account_code")
            ? "bank_account_code" : "NULL";
        using var term = connection.CreateCommand();
        term.Transaction = tx;
        term.CommandText = $"""
            SELECT cash_account_code, {bankColumn} FROM pos_terminals
            WHERE company_id=$company AND code=$terminal AND {notDeleted};
            """;
        Add(term, "$company", Company);
        Add(term, "$terminal", terminalCode.Trim());
        using var reader = term.ExecuteReader();
        if (!reader.Read()) return (null, null);
        string? Clean(int i)
        {
            if (reader.IsDBNull(i)) return null;
            var text = Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture)?.Trim();
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }
        return (Clean(0), Clean(1));
    }

    /// <summary>L7 method resolution inside the posting transaction:
    /// every method tender must name a POS-enabled payment method of
    /// the matching tender type; the method's GL account and capped
    /// commission stamp onto the tender and the document's GL legs.
    /// A tender whose method names no GL account (the seeded CASH /
    /// card methods name none) settles through the session terminal's
    /// configured cash/bank account, and only a terminal configuring
    /// none falls back to the canonical Cash 131 / Bank 132 — the
    /// same account the shift close then reconciles, so the drawer
    /// and its GL leg can never sit in different accounts. Commission
    /// debits the method's commission account, else the BANK_CHARGES
    /// role / Bank Charges 508; a chart with none fails the posting —
    /// commission is never silently dropped.</summary>
    private static void ResolvePosTenderMethods(DbConnection connection, DbTransaction tx, InvDoc doc, PosPostingContext pos, bool isReturn)
    {
        var (terminalCash, terminalBank) = ResolveTerminalAccounts(connection, tx, pos);
        doc.PosCashAccountCode = terminalCash;
        doc.PosBankAccountCode = terminalBank;
        var methods = ReadPosPaymentMethods(connection, tx)
            .ToDictionary(m => m.Code, StringComparer.OrdinalIgnoreCase);
        var legs = new List<PosGlLeg>();
        foreach (var tender in pos.Tenders)
        {
            var amountAbs = Math.Abs(tender.Amount);
            if (tender.TenderType == PosTenderTypes.Points)
            {
                if (!string.IsNullOrWhiteSpace(tender.PaymentMethodCode) &&
                    !string.Equals(tender.PaymentMethodCode.Trim(), "POINTS", StringComparison.OrdinalIgnoreCase))
                    throw new AppError(ErrorCodes.PosPaymentMethodInvalid,
                        $"Payment method '{tender.PaymentMethodCode}' cannot settle a points tender.", tender.PaymentMethodCode);
                tender.PaymentMethodCode = "POINTS";
                tender.GlAccountCode = GlAccounts.SalesDiscounts;
                tender.CommissionAmount = 0m;
                tender.PointsAmount = tender.Amount;
                if (amountAbs > 0)
                    legs.Add(new PosGlLeg(tender.TenderType, GlAccounts.SalesDiscounts, amountAbs, null, 0m));
                continue;
            }

            tender.PointsAmount = 0m;
            PosPaymentMethod? method = null;
            if (!string.IsNullOrWhiteSpace(tender.PaymentMethodCode))
            {
                if (!methods.TryGetValue(tender.PaymentMethodCode.Trim(), out method))
                    throw new AppError(ErrorCodes.PosPaymentMethodInvalid,
                        $"Payment method '{tender.PaymentMethodCode}' is not a POS-enabled payment method for this company.", tender.PaymentMethodCode);
                if (!string.Equals(method.TenderType, tender.TenderType, StringComparison.OrdinalIgnoreCase))
                    throw new AppError(ErrorCodes.PosPaymentMethodInvalid,
                        $"Payment method '{method.Code}' settles as {method.TenderType}, not {tender.TenderType}.", method.Code);
                if (method.RequiresReference && amountAbs > 0 && string.IsNullOrWhiteSpace(tender.CardRef))
                    throw new AppError(ErrorCodes.PosPaymentMethodInvalid,
                        $"Payment method '{method.Code}' requires a reference for this tender.", method.Code);
                tender.PaymentMethodCode = method.Code;
            }

            var fallback = tender.TenderType switch
            {
                PosTenderTypes.Cash => terminalCash ?? GlAccounts.Cash,
                PosTenderTypes.Card => terminalBank ?? GlAccounts.Bank,
                _ => GlAccounts.Receivable
            };
            var gl = string.IsNullOrWhiteSpace(method?.GlAccountCode) ? fallback : method!.GlAccountCode!.Trim();
            tender.GlAccountCode = gl;

            // Commission account: the method's configured account
            // wins; unconfigured, the BANK_CHARGES role account (else
            // canonical Bank Charges 508) carries it — acquirer
            // commission is a selling expense, revenue stays gross.
            // Only a chart with neither refuses, so commission is
            // never silently dropped or posted to a missing account.
            var commissionAccount = string.IsNullOrWhiteSpace(method?.CommissionAccountCode)
                ? null : method!.CommissionAccountCode!.Trim();
            if (commissionAccount is null
                && ((method is not null && (method.CommissionPct > 0 || method.CommissionFixed > 0)) || tender.CommissionAmount != 0m)
                && amountAbs > 0)
            {
                var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
                var companyGuid = ResolveCompanyGuid(connection, tx);
                commissionAccount = GlPosting.TryResolveAccountCodeByRole(
                        connection, tx, provider, companyGuid, GlPosting.Roles.BankCharges)
                    ?? (GlPosting.TryResolveAccount(connection, tx, provider, companyGuid,
                            GlAccounts.BankCharges) is not null
                        ? GlAccounts.BankCharges : null);
            }
            if (method is not null && (method.CommissionPct > 0 || method.CommissionFixed > 0) && amountAbs > 0)
            {
                if (commissionAccount is null)
                    throw new AppError(ErrorCodes.PosCommissionConfigInvalid,
                        $"Payment method '{method.Code}' charges commission ({method.CommissionFixed} fixed + {method.CommissionPct}%) but has no commission account and the chart has no Bank Charges (508) account.", method.Code);
                // A return tender may carry the exact original
                // commission reversal (PosPosting builds it); keep it,
                // otherwise compute the reversal from the method.
                if (!isReturn || tender.CommissionAmount == 0m)
                    tender.CommissionAmount = PosPaymentMethodMath.CommissionFor(method, tender.Amount,
                        PosTenderMath.DecimalsForCurrency(doc.CurrencyCode));
            }
            else if (tender.CommissionAmount != 0m && commissionAccount is null)
            {
                throw new AppError(ErrorCodes.PosCommissionConfigInvalid,
                    "A tender carries commission but its payment method has no commission account and the chart has no Bank Charges (508) account.");
            }
            if (Math.Abs(tender.CommissionAmount) > amountAbs && amountAbs > 0)
                throw new AppError(ErrorCodes.PosCommissionConfigInvalid,
                    "Tender commission cannot exceed the tender amount.");

            if (amountAbs > 0)
                legs.Add(new PosGlLeg(tender.TenderType, gl, amountAbs,
                    commissionAccount, Math.Abs(tender.CommissionAmount)));
        }
        doc.PosTenderLegs = legs;
    }

    private static string EnsureLoyaltyAccount(DbConnection connection, DbTransaction tx, string partyCode, string userId)
    {
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = false" : "is_deleted = 0";
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"SELECT id FROM loyalty_accounts WHERE company_id=$company AND party_code=$party AND {notDeleted};";
            Add(cmd, "$company", Company);
            Add(cmd, "$party", partyCode);
            var existing = cmd.ExecuteScalar();
            if (existing is not null and not DBNull)
                return Convert.ToString(existing, CultureInfo.InvariantCulture) ?? string.Empty;
        }
        var id = Guid.NewGuid().ToString("D");
        using var insert = connection.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = """
            INSERT INTO loyalty_accounts (id, company_id, party_code, points_balance, created_by)
            VALUES ($id, $company, $party, 0, $user);
            """;
        Add(insert, "$id", id);
        Add(insert, "$company", Company);
        Add(insert, "$party", partyCode);
        Add(insert, "$user", userId);
        insert.ExecuteNonQuery();
        return id;
    }

    private static decimal LoyaltyBalance(DbConnection connection, DbTransaction tx, string accountId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT points_balance FROM loyalty_accounts WHERE id=$id AND company_id=$company;";
        Add(cmd, "$id", accountId);
        Add(cmd, "$company", Company);
        return PosDec(cmd.ExecuteScalar());
    }

    /// <summary>Writes one POS loyalty movement idempotently: the
    /// (company, account, source document, kind) unique index plus
    /// this existence check mean a re-driven posting can never
    /// double-credit or double-debit. Returns true when a new entry
    /// (and balance change) was written.</summary>
    private static bool WriteLoyaltyMovement(DbConnection connection, DbTransaction tx, string accountId,
        string entryKind, decimal points, InvDoc doc, string userId)
    {
        if (points == 0m) return false;
        using (var check = connection.CreateCommand())
        {
            check.Transaction = tx;
            check.CommandText = """
                SELECT COUNT(*) FROM loyalty_entries
                WHERE company_id=$company AND account_id=$account AND source_doc_kind=$kind
                  AND source_doc_id=$doc AND entry_kind=$entry;
                """;
            Add(check, "$company", Company);
            Add(check, "$account", accountId);
            Add(check, "$kind", doc.KindCode);
            Add(check, "$doc", doc.DocId);
            Add(check, "$entry", entryKind);
            if (Convert.ToInt64(check.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                return false;
        }
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = tx;
            insert.CommandText = """
                INSERT INTO loyalty_entries
                    (id, company_id, account_id, entry_date, points, doc_ref, notes, created_by,
                     entry_kind, source_doc_id, source_doc_kind)
                VALUES ($id, $company, $account, $date, $points, $ref, $notes, $user, $entry, $doc, $kind);
                """;
            Add(insert, "$id", Guid.NewGuid().ToString("D"));
            Add(insert, "$company", Company);
            Add(insert, "$account", accountId);
            Add(insert, "$date", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(insert, "$points", points);
            Add(insert, "$ref", doc.DocNo);
            Add(insert, "$notes", entryKind switch
            {
                "PosEarn" => "POS loyalty earn",
                "PosRedeem" => "POS loyalty redeem",
                "PosEarnReversal" => "POS loyalty earn reversal",
                _ => "POS loyalty redeem restore"
            });
            Add(insert, "$user", userId);
            Add(insert, "$entry", entryKind);
            Add(insert, "$doc", doc.DocId);
            Add(insert, "$kind", doc.KindCode);
            insert.ExecuteNonQuery();
        }
        using var update = connection.CreateCommand();
        update.Transaction = tx;
        update.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "UPDATE loyalty_accounts SET points_balance = points_balance + $points, updated_by=$user, updated_at=now() WHERE id=$id AND company_id=$company;"
            : "UPDATE loyalty_accounts SET points_balance = points_balance + $points, updated_by=$user, updated_at=datetime('now') WHERE id=$id AND company_id=$company;";
        Add(update, "$points", points);
        Add(update, "$user", userId);
        Add(update, "$id", accountId);
        Add(update, "$company", Company);
        update.ExecuteNonQuery();
        return true;
    }

    /// <summary>L5 at the till: redeem validates against the live
    /// balance and the redeem cap inside the posting transaction,
    /// then earn credits the posted sale — both idempotent per
    /// document. A walk-in (no party code) earns and redeems
    /// nothing; a points tender without a party already failed
    /// tender validation.</summary>
    private static void ApplyPosLoyaltySale(DbConnection connection, DbTransaction tx, InvDoc doc, PosPostingContext pos, PosSettings settings, string userId)
    {
        var redeem = PosTenderMath.PointsApplied(pos.Tenders);
        var decimals = PosTenderMath.DecimalsForCurrency(doc.CurrencyCode);
        var earn = PosLoyaltyMath.EarnFor(doc.PostingTotal, settings, decimals);
        if (redeem <= 0 && earn <= 0) return;
        var partyCode = (doc.PartyCode ?? string.Empty).Trim();
        if (partyCode.Length == 0)
        {
            if (redeem > 0)
                throw new AppError(ErrorCodes.PosLoyaltyInvalid, "Loyalty points cannot be redeemed without an identified customer.");
            return;
        }
        var accountId = EnsureLoyaltyAccount(connection, tx, partyCode, userId);
        if (redeem > 0)
        {
            PosLoyaltyMath.ValidateRedeem(redeem, doc.PostingTotal, LoyaltyBalance(connection, tx, accountId), settings, decimals);
            WriteLoyaltyMovement(connection, tx, accountId, "PosRedeem", -PosTenderMath.Round(redeem, decimals), doc, userId);
        }
        if (earn > 0)
            WriteLoyaltyMovement(connection, tx, accountId, "PosEarn", earn, doc, userId);
    }

    /// <summary>L5 return reversal + the L4 returns-window re-check,
    /// inside the posting transaction: the original earn reverses
    /// pro-rata (the final return reverses the exact remainder) and
    /// redeemed points restore by the return's points tender, each
    /// capped at what the original document still has outstanding.</summary>
    private static void ApplyPosLoyaltyReturn(DbConnection connection, DbTransaction tx, InvDoc doc, PosPostingContext pos, PosSettings settings, string userId)
    {
        if (doc.OriginalDocId is not long originalId) return;
        string? originalParty;
        decimal originalGrand;
        string? originalDate;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT party_code, grand_total, CAST(doc_date AS TEXT) FROM sales_documents WHERE doc_id=$id AND company_id=$company;";
            Add(cmd, "$id", originalId);
            Add(cmd, "$company", Company);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read())
                throw new AppError(ErrorCodes.PosReturnOriginalInvalid, "The original POS bill for this return was not found.", originalId.ToString(CultureInfo.InvariantCulture));
            originalParty = reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
            originalGrand = PosDec(reader.GetValue(1));
            originalDate = reader.IsDBNull(2) ? null : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture);
        }
        if (settings.ReturnsWindowDays > 0 && originalDate is not null &&
            DateTime.TryParse(originalDate, CultureInfo.InvariantCulture, DateTimeStyles.None, out var docDate) &&
            (AppClock.Today - docDate.Date).Days > settings.ReturnsWindowDays)
            throw new AppError(ErrorCodes.PosReturnWindowExpired,
                $"The original bill is outside the {settings.ReturnsWindowDays}-day POS returns window.",
                settings.ReturnsWindowDays.ToString(CultureInfo.InvariantCulture));

        decimal SumLoyalty(string sql, params (string, object)[] args)
        {
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            foreach (var (name, value) in args) Add(cmd, name, value);
            return PosDec(cmd.ExecuteScalar());
        }

        var originalEarn = SumLoyalty(
            "SELECT COALESCE(SUM(points),0) FROM loyalty_entries WHERE company_id=$company AND source_doc_id=$orig AND entry_kind='PosEarn';",
            ("$company", Company), ("$orig", originalId));
        var alreadyReversed = -SumLoyalty("""
            SELECT COALESCE(SUM(e.points),0) FROM loyalty_entries e
            JOIN sales_documents d ON d.doc_id = e.source_doc_id
            WHERE e.company_id=$company AND d.original_doc_id=$orig AND e.entry_kind='PosEarnReversal';
            """, ("$company", Company), ("$orig", originalId));
        var originalRedeemed = -SumLoyalty(
            "SELECT COALESCE(SUM(points),0) FROM loyalty_entries WHERE company_id=$company AND source_doc_id=$orig AND entry_kind='PosRedeem';",
            ("$company", Company), ("$orig", originalId));
        var alreadyRestored = SumLoyalty("""
            SELECT COALESCE(SUM(e.points),0) FROM loyalty_entries e
            JOIN sales_documents d ON d.doc_id = e.source_doc_id
            WHERE e.company_id=$company AND d.original_doc_id=$orig AND e.entry_kind='PosRedeemRestore';
            """, ("$company", Company), ("$orig", originalId));

        var decimals = PosTenderMath.DecimalsForCurrency(doc.CurrencyCode);
        var pointsRefunded = -PosTenderMath.PointsApplied(pos.Tenders);
        if (pointsRefunded > 0 && PosTenderMath.Round(pointsRefunded, decimals) > PosTenderMath.Round(originalRedeemed - alreadyRestored, decimals))
            throw new AppError(ErrorCodes.PosLoyaltyInvalid,
                "The points restored by this return exceed the points redeemed on the original bill that have not already been restored.");

        var earnReversal = 0m;
        if (originalEarn > 0 && originalGrand > 0)
        {
            var returnedBefore = SumLoyalty("""
                SELECT COALESCE(SUM(grand_total),0) FROM sales_documents
                WHERE company_id=$company AND original_doc_id=$orig AND doc_kind='SRT' AND status='Posted';
                """, ("$company", Company), ("$orig", originalId));
            var remaining = PosTenderMath.Round(originalEarn - alreadyReversed, decimals);
            earnReversal = returnedBefore + doc.PostingTotal >= originalGrand - 0.005m
                ? remaining
                : Math.Min(remaining, PosTenderMath.Round(originalEarn * doc.PostingTotal / originalGrand, decimals));
        }
        if (earnReversal <= 0 && pointsRefunded <= 0) return;
        var partyCode = (originalParty ?? doc.PartyCode ?? string.Empty).Trim();
        if (partyCode.Length == 0)
            throw new AppError(ErrorCodes.PosLoyaltyInvalid, "Loyalty reversal needs the original bill's customer.");
        var accountId = EnsureLoyaltyAccount(connection, tx, partyCode, userId);
        if (earnReversal > 0)
            WriteLoyaltyMovement(connection, tx, accountId, "PosEarnReversal", -earnReversal, doc, userId);
        if (pointsRefunded > 0)
            WriteLoyaltyMovement(connection, tx, accountId, "PosRedeemRestore", PosTenderMath.Round(pointsRefunded, decimals), doc, userId);
    }

    /// <summary>Writes the context's tender rows and the document's
    /// session link inside the posting transaction (the PosRepository
    /// INSERT shape — one shape, two writers, indistinguishable rows).</summary>
    private static void WritePosTenders(DbConnection connection, DbTransaction tx, InvDoc doc, PosPostingContext pos, string userId)
    {
        foreach (var tender in pos.Tenders)
        {
            if (tender.Amount == 0m && tender.TenderType != ShouTech.Domain.Entities.PosTenderTypes.Cash) continue;
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = """
                INSERT INTO pos_sale_tenders
                    (id, company_id, session_id, doc_id, doc_no, doc_kind, tender_type,
                     amount, tendered_amount, change_amount, card_ref, payment_method_code,
                     gl_account_code, commission_amount, points_amount, created_by)
                VALUES ($id, $company, $session, $doc, $docno, $kind, $type,
                        $amount, $tendered, $change, $ref, $method, $gl, $commission, $points, $user);
                """;
            Add(cmd, "$id", Guid.NewGuid().ToString("D"));
            Add(cmd, "$company", Company);
            Add(cmd, "$session", pos.SessionId?.ToString("D"));
            Add(cmd, "$doc", doc.DocId);
            Add(cmd, "$docno", doc.DocNo);
            Add(cmd, "$kind", doc.KindCode);
            Add(cmd, "$type", tender.TenderType);
            Add(cmd, "$amount", tender.Amount);
            Add(cmd, "$tendered", tender.TenderedAmount);
            Add(cmd, "$change", tender.ChangeAmount);
            Add(cmd, "$ref", string.IsNullOrWhiteSpace(tender.CardRef) ? null : tender.CardRef.Trim());
            Add(cmd, "$method", string.IsNullOrWhiteSpace(tender.PaymentMethodCode) ? null : tender.PaymentMethodCode.Trim());
            Add(cmd, "$gl", string.IsNullOrWhiteSpace(tender.GlAccountCode) ? null : tender.GlAccountCode.Trim());
            Add(cmd, "$commission", tender.CommissionAmount);
            Add(cmd, "$points", tender.PointsAmount);
            Add(cmd, "$user", userId);
            cmd.ExecuteNonQuery();
        }
        if (pos.SessionId is Guid sessionId)
        {
            using var link = connection.CreateCommand();
            link.Transaction = tx;
            link.CommandText = """
                UPDATE sales_documents SET pos_session_id=$session
                WHERE doc_id=$id AND (company_id=$company OR company_id=$guid);
                """;
            Add(link, "$session", sessionId.ToString("D"));
            Add(link, "$id", doc.DocId);
            Add(link, "$company", Company);
            Add(link, "$guid", ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company);
            link.ExecuteNonQuery();
        }
    }

    // ---------------------------------------------------------------
    // Step 9: dedicated-engine posting for StockTransfer / InventoryCount
    // ---------------------------------------------------------------

    /// <summary>
    /// Posts a StockTransfer or InventoryCount document through its
    /// dedicated engine (StkPost.PostTransfer / StkPost.PostCount).
    /// The engines own their connection + transaction and take no
    /// document id, so the document's status flip cannot share their
    /// transaction; it follows the claim → post → compensate pattern
    /// Step 8 established for cheque lifecycle events:
    ///   1. CLAIM: the draft flips to Posted (guarded on Draft). A
    ///      second post attempt now fails honestly instead of moving
    ///      stock twice.
    ///   2. ENGINE: the transfer/count posts. Its transaction is
    ///      atomic — a failure moves no stock at all.
    ///   3. COMPENSATE: if the engine failed, the claim is reverted to
    ///      Draft so the user can correct and retry; if the revert
    ///      itself fails, an explicit stranded-state error is thrown
    ///      rather than swallowing either failure.
    /// Transfers carry no GL and no party effect (stock value is
    /// conserved inside the inventory account); counts adjust stock
    /// only — exactly the effects InvPostingPolicy records for them.
    /// </summary>
    private static void PostDedicatedEngineDocument(long docId, InvDocKind kind, string userId,
        IReadOnlyDictionary<int, LineBatchSerialCapture>? batchSerialByLine = null)
    {
        var doc = Load(docId, kind)
            ?? throw new InvalidOperationException("Document not found.");
        if (doc.Status == InvDocStatus.Posted)
            throw new InvalidOperationException("Document is already posted.");
        if (doc.Status is not (InvDocStatus.Draft or InvDocStatus.Posting))
            throw new InvalidOperationException("Only Draft or recoverable Posting documents can be posted.");
        if (doc.Lines.Count == 0)
            throw new InvalidOperationException("The document has no lines to post.");
        if (batchSerialByLine is not null)
        {
            foreach (var line in doc.Lines)
            {
                if (batchSerialByLine.TryGetValue(line.LineNo, out var capture))
                {
                    line.BatchAllocations = capture.Batches;
                    line.Serials = capture.Serials;
                    line.AllowExpiredBatchIssue = capture.AllowExpiredBatchIssue;
                }
            }
        }

        var operationKey = $"INV:{kind}:{docId.ToString(CultureInfo.InvariantCulture)}";
        var wasAlreadyClaimed = doc.Status == InvDocStatus.Posting;
        if (wasAlreadyClaimed && !HasDedicatedPostClaim(docId, kind, operationKey))
            throw new InvalidOperationException(
                $"Document '{doc.DocNo}' is in Posting without a matching durable recovery key. It may have been posted by an earlier application version; reconcile its stock movements before retrying.");
        if (!wasAlreadyClaimed)
            ClaimDedicatedPost(docId, kind, userId, operationKey);

        string engineDocNo;
        try
        {
            if (kind == InvDocKind.StockTransfer)
            {
                engineDocNo = PostTransferForDocument(doc, operationKey);
            }
            else
            {
                PostCountForDocument(doc, operationKey);
                engineDocNo = string.Empty;
            }
        }
        catch (Exception engineFailure)
        {
            var operationType = kind == InvDocKind.StockTransfer ? "StockTransfer" : "InventoryCount";
            if (StkPost.IsOperationCompleted(operationKey, operationType))
                throw new InvalidOperationException(
                    $"Stock effects for document '{doc.DocNo}' were committed, but posting recovery could not continue. The document remains Posting; do not retry manually. Reconcile it before further processing.",
                    engineFailure);

            try
            {
                RevertDedicatedClaim(docId, kind);
            }
            catch (Exception revertFailure)
            {
                throw new InvalidOperationException(
                    $"Posting document '{doc.DocNo}' failed ({engineFailure.Message}) and its Posting claim could not be reverted to Draft. Reconcile the document before retrying.",
                    revertFailure);
            }
            throw;
        }

        // The stock engine has committed its own transaction. Never revert
        // to Draft after this point: doing so would allow a retry to duplicate
        // stock. If finalization fails or the process stops here, the durable
        // Posting state exposes the reconciliation requirement instead of
        // falsely presenting the document as Posted or Draft.
        try
        {
            CompleteDedicatedPost(docId, kind, userId);
        }
        catch (Exception finalizeFailure)
        {
            throw new InvalidOperationException(
                $"Stock effects for document '{doc.DocNo}' were committed, but its posting state could not be finalized. The document remains Posting; do not retry. Reconcile it before further processing.",
                finalizeFailure);
        }

        if (!string.IsNullOrEmpty(engineDocNo))
            LinkEngineDocumentNo(docId, kind, engineDocNo);
    }

    private static string PostTransferForDocument(InvDoc doc, string operationKey)
    {
        if (doc.WarehouseId is not int sourceId)
            throw new StkPost.StockTransferException("INV-TRF-001", "A source warehouse is required for a stock transfer.");
        if (doc.TargetWarehouseId is not int targetId)
            throw new StkPost.StockTransferException("INV-TRF-001", "A destination warehouse is required for a stock transfer. Set the destination warehouse on the document and save it before posting.");
        var reason = string.IsNullOrWhiteSpace(doc.Notes) ? doc.DocNo : doc.Notes.Trim();

        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        var lines = new List<StkPost.StockTransferLine>();
        using (var connection = Open(cs))
        using (var tx = connection.BeginTransaction())
        {
            foreach (var line in doc.Lines)
            {
                if (line.Qty == 0) continue;
                var itemId = ResolveLineItemId(connection, tx, line);
                var (baseQty, _) = StkPost.ToBaseUnits(connection, tx, itemId, line.Unit, line.Qty, line.UnitPrice);
                if (baseQty <= 0)
                    throw new StkPost.StockTransferException("INV-TRF-001", $"Enter a valid positive quantity for '{line.ItemCode}'.");
                // Captured batches/serials (BatchSerialCaptureSvc at
                // the source warehouse) travel with the line; batch
                // slices restate per base unit like the quantity.
                IReadOnlyList<ShouTech.Infrastructure.BatchAllocationRequest>? transferBatches = null;
                if (line.BatchAllocations.Count > 0)
                {
                    var converted = new List<ShouTech.Infrastructure.BatchAllocationRequest>();
                    foreach (var b in line.BatchAllocations)
                    {
                        var (bBase, _) = StkPost.ToBaseUnits(connection, tx, itemId, line.Unit, b.Qty, 0m);
                        converted.Add(new ShouTech.Infrastructure.BatchAllocationRequest(
                            b.BatchNo, bBase, b.ExpiryDate, b.MfgDate, b.SupplierBatchNo));
                    }
                    transferBatches = converted;
                }
                lines.Add(new StkPost.StockTransferLine(itemId, line.ItemCode, baseQty,
                    transferBatches,
                    line.Serials.Count > 0 ? line.Serials : null,
                    line.AllowExpiredBatchIssue));
            }
        }
        if (lines.Count == 0)
            throw new StkPost.StockTransferException("INV-TRF-001", "Add at least one item quantity to transfer.");

        return StkPost.PostTransfer(sourceId, targetId, doc.DocDate, reason, lines, operationKey);
    }

    private static void PostCountForDocument(InvDoc doc, string operationKey)
    {
        if (doc.WarehouseId is not int warehouseId)
            throw new InvalidOperationException("A warehouse is required for an inventory count document.");
        var reason = string.IsNullOrWhiteSpace(doc.Notes) ? doc.DocNo : doc.Notes.Trim();

        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        var lines = new List<StkPost.StockCountLine>();
        using (var connection = Open(cs))
        using (var tx = connection.BeginTransaction())
        {
            foreach (var line in doc.Lines)
            {
                // A counted quantity of zero is a real count (the shelf
                // is empty) — it posts the negative delta through
                // PostCount like any other line; only lines with no
                // item identity at all are unusable.
                var itemId = ResolveLineItemId(connection, tx, line);
                var (baseQty, baseUnitCost) = StkPost.ToBaseUnits(connection, tx, itemId, line.Unit, line.Qty, line.UnitPrice);
                // Batch capture (054) restated per base unit like the
                // counted quantity itself.
                IReadOnlyList<ShouTech.Infrastructure.BatchAllocationRequest>? countBatches = null;
                if (line.BatchAllocations.Count > 0)
                {
                    var converted = new List<ShouTech.Infrastructure.BatchAllocationRequest>();
                    foreach (var b in line.BatchAllocations)
                    {
                        var (bBase, _) = StkPost.ToBaseUnits(connection, tx, itemId, line.Unit, b.Qty, 0m);
                        converted.Add(new ShouTech.Infrastructure.BatchAllocationRequest(
                            b.BatchNo, bBase, b.ExpiryDate, b.MfgDate, b.SupplierBatchNo));
                    }
                    countBatches = converted;
                }
                lines.Add(new StkPost.StockCountLine(itemId, line.ItemCode, baseQty, baseUnitCost,
                    countBatches,
                    line.Serials.Count > 0 ? line.Serials : null));
            }
        }
        if (lines.Count == 0)
            throw new InvalidOperationException("The document has no lines to post.");

        StkPost.PostCount(warehouseId, doc.DocDate, reason, lines, operationKey);
    }

    /// <summary>The item id for a document line: the stored id when
    /// present, else resolved from the typed code in the current company
    /// (the same resolution StkPost.ApplyDocument performs). An
    /// unresolvable line fails the post honestly instead of moving the
    /// wrong stock.</summary>
    private static long ResolveLineItemId(DbConnection connection, DbTransaction tx, InvLine line)
    {
        if (line.ItemId is long id && id > 0) return id;
        if (string.IsNullOrWhiteSpace(line.ItemCode))
            throw new InvalidOperationException("A document line does not identify a item.");
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT item_id FROM items WHERE company_id=$c AND code=$code AND is_deleted=FALSE LIMIT 1;"
            : "SELECT item_id FROM items WHERE company_id=$c AND code=$code AND is_deleted=0 LIMIT 1;";
        Add(cmd, "$c", Company);
        Add(cmd, "$code", line.ItemCode.Trim());
        var value = cmd.ExecuteScalar();
        if (value is null or DBNull)
            throw new InvalidOperationException($"Item '{line.ItemCode}' does not exist in the current company.");
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    private static bool HasDedicatedPostClaim(long docId, InvDocKind kind, string operationKey)
    {
        var headerTable = kind.IsSales() ? "sales_documents" : "purchase_documents";
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        var guidKey = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT posting_operation_key
            FROM {headerTable}
            WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND status='Posting';
            """;
        Add(command, "$id", docId);
        Add(command, "$company", Company);
        Add(command, "$guid", guidKey);
        var value = command.ExecuteScalar();
        return value is not null and not DBNull
            && string.Equals(Convert.ToString(value, CultureInfo.InvariantCulture),
                operationKey, StringComparison.Ordinal);
    }

    private static void ClaimDedicatedPost(long docId, InvDocKind kind, string userId, string operationKey)
        => SetDedicatedStatus(docId, kind, from: "Draft", to: "Posting", userId: null,
            operationKey: operationKey,
            failureMessage: "The document is not a Draft or another posting operation has already claimed it.");

    private static void RevertDedicatedClaim(long docId, InvDocKind kind)
        => SetDedicatedStatus(docId, kind, from: "Posting", to: "Draft", userId: null,
            operationKey: null,
            failureMessage: "The document posting claim could not be reverted to Draft.");

    private static void CompleteDedicatedPost(long docId, InvDocKind kind, string userId)
        => SetDedicatedStatus(docId, kind, from: "Posting", to: "Posted", userId: userId,
            operationKey: null,
            failureMessage: "Stock effects were committed, but the document could not be finalized as Posted. Reconcile before retrying.");

    private static void SetDedicatedStatus(long docId, InvDocKind kind, string from, string to,
        string? userId, string? operationKey, string failureMessage)
    {
        var headerTable = kind.IsSales() ? "sales_documents" : "purchase_documents";
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var cmd = connection.CreateCommand();
        var guidKey = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? $"""
               UPDATE {headerTable}
               SET status=$to,
                   posting_operation_key=CASE WHEN $to='Posting' THEN $operationKey WHEN $to='Draft' THEN NULL ELSE posting_operation_key END,
                   posted_by=CASE WHEN $to='Posted' THEN $user ELSE posted_by END,
                   posted_at=CASE WHEN $to='Posted' THEN NOW() ELSE posted_at END
               WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND status=$from;
               """
            : $"""
               UPDATE {headerTable}
               SET status=$to,
                   posting_operation_key=CASE WHEN $to='Posting' THEN $operationKey WHEN $to='Draft' THEN NULL ELSE posting_operation_key END,
                   posted_by=CASE WHEN $to='Posted' THEN $user ELSE posted_by END,
                   posted_at=CASE WHEN $to='Posted' THEN datetime('now') ELSE posted_at END
               WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND status=$from;
               """;
        Add(cmd, "$to", to);
        Add(cmd, "$operationKey", operationKey);
        Add(cmd, "$user", to == "Posted" ? userId : null);
        Add(cmd, "$id", docId);
        Add(cmd, "$company", Company);
        Add(cmd, "$guid", guidKey);
        Add(cmd, "$from", from);
        if (cmd.ExecuteNonQuery() == 0)
            throw new InvalidOperationException(failureMessage);
    }

    /// <summary>Records the transfer engine's own document number on the
    /// posted transfer document (its journal_doc_no slot — the trace
    /// from the document to its TRANSFER_OUT / TRANSFER_IN movements).
    /// The stock already committed inside the engine's transaction, so
    /// a failure here is reported centrally but does not un-post the
    /// transfer.</summary>
    private static void LinkEngineDocumentNo(long docId, InvDocKind kind, string engineDocNo)
    {
        try
        {
            var headerTable = kind.IsSales() ? "sales_documents" : "purchase_documents";
            var cs = DatabaseRuntime.GetConnectionString()
                ?? throw new InvalidOperationException("No database connection.");
            using var connection = Open(cs);
            using var cmd = connection.CreateCommand();
            var guidKey = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
            cmd.CommandText = $"""
                UPDATE {headerTable}
                SET journal_doc_no=$jrn
                WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND status='Posted';
                """;
            Add(cmd, "$jrn", engineDocNo);
            Add(cmd, "$id", docId);
            Add(cmd, "$company", Company);
            Add(cmd, "$guid", guidKey);
            cmd.ExecuteNonQuery();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "InvRepo.LinkEngineDocumentNo");
        }
    }

    /// <summary>
    /// Step 9: the current company's Guid key for the document tables,
    /// or null when it cannot be resolved. The tables carry two company
    /// keys — InvRepo's own company CODE and the order/chain family's
    /// Guid (steps 4–8) — and a document read must accept either of the
    /// CURRENT company's keys, or DocSearch-opened documents (converted
    /// invoices, chain quotations: Guid-keyed) load as "not found" and
    /// the window falls back to a blank new document. Resolution
    /// failure is reported centrally and degrades to the code key only.
    /// </summary>
    private static Guid? ResolveCompanyGuidOrNull(DbConnection connection, DbTransaction? tx)
    {
        try
        {
            using var cmd = connection.CreateCommand();
            if (tx is not null) cmd.Transaction = tx;
            cmd.CommandText = "SELECT company_id FROM companies WHERE company_code=$company;";
            Add(cmd, "$company", Company);
            var value = cmd.ExecuteScalar();
            if (value is null or DBNull) return null;
            return Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var guid) && guid != Guid.Empty
                ? guid
                : null;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "InvRepo.ResolveCompanyGuidOrNull");
            return null;
        }
    }

    public static long? FindAdjacentDocumentId(long currentDocId, InvDocKind kind, int offset)
    {
        if (offset is not (int.MinValue or int.MaxValue or -10 or -1 or 1 or 10))
            throw new ArgumentOutOfRangeException(nameof(offset), "Navigation command must be first, last, -10, -1, 1, or 10.");

        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString))
            throw new InvalidOperationException("No database connection.");

        var table = kind.IsSales() ? "sales_documents" : "purchase_documents";
        var first = offset == int.MinValue;
        var last = offset == int.MaxValue;
        var order = (last || (offset < 0 && !first)) ? "DESC" : "ASC";
        var comparison = offset < 0 ? "<" : ">";
        var skip = first || last ? 0 : Math.Abs(offset) - 1;
        var notDeleted = "is_deleted = 0";
        using var connection = Open(connectionString);
        var companyGuid = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = !first && !last && currentDocId > 0
            ? $"""
                SELECT doc_id FROM {table}
                WHERE (company_id=$company OR company_id=$guid)
                  AND doc_kind=$kind AND {notDeleted} AND doc_id {comparison} $current
                ORDER BY doc_id {order} LIMIT 1 OFFSET $skip;
                """
            : $"""
                SELECT doc_id FROM {table}
                WHERE (company_id=$company OR company_id=$guid)
                  AND doc_kind=$kind AND {notDeleted}
                ORDER BY doc_id {order} LIMIT 1;
                """;
        Add(cmd, "$company", Company);
        Add(cmd, "$guid", companyGuid);
        Add(cmd, "$kind", new InvDoc { Kind = kind }.KindCode);
        if (currentDocId > 0)
        {
            Add(cmd, "$current", currentDocId);
            Add(cmd, "$skip", skip);
        }
        var value = cmd.ExecuteScalar();
        if ((value is null or DBNull) && !first && !last && currentDocId > 0 && Math.Abs(offset) == 10)
        {
            // Step-10 clamp: fewer than ten documents lie in that
            // direction, so land on the farthest existing one instead
            // of nowhere.
            using var clamp = connection.CreateCommand();
            // The farthest in the step direction is the last row of
            // the ordered walk: order against the walk direction.
            clamp.CommandText = $"""
                SELECT doc_id FROM {table}
                WHERE (company_id=$company OR company_id=$guid)
                  AND doc_kind=$kind AND {notDeleted} AND doc_id {comparison} $current
                ORDER BY doc_id {(offset < 0 ? "ASC" : "DESC")} LIMIT 1;
                """;
            Add(clamp, "$company", Company);
            Add(clamp, "$guid", companyGuid);
            Add(clamp, "$kind", new InvDoc { Kind = kind }.KindCode);
            Add(clamp, "$current", currentDocId);
            value = clamp.ExecuteScalar();
        }
        return value is null or DBNull ? null : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Serial-search lookup for the invoice window: exact document
    /// number first, then the numeric suffix (typing 5 finds SAL-5),
    /// then the internal document id. Draft and posted documents of
    /// the same kind are fetchable; deleted documents are not.
    /// </summary>
    public static long? FindDocumentIdByNumber(string typed, InvDocKind kind)
    {
        if (string.IsNullOrWhiteSpace(typed)) return null;
        DocSchema.Ensure();
        var table = kind.IsSales() ? "sales_documents" : "purchase_documents";
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        var needle = typed.Trim();
        var suffixPattern = "%-" + needle
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);
        long.TryParse(needle, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var numericId);

        using var connection = Open(connectionString);
        var guidKey = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
        using var command = connection.CreateCommand();
        var notDeleted = "is_deleted = 0";
        command.CommandText = $"""
            SELECT doc_id
            FROM {table}
            WHERE (company_id = $company OR company_id = $guid)
              AND doc_kind = $kind AND {notDeleted}
              AND (doc_no = $docNo OR doc_no LIKE $suffix ESCAPE '\'
                   OR ($numericId > 0 AND doc_id = $numericId))
            ORDER BY CASE
                WHEN doc_no = $docNo THEN 0
                WHEN doc_no LIKE $suffix ESCAPE '\' THEN 1
                ELSE 2
            END, doc_id DESC
            LIMIT 1
            """;
        Add(command, "$company", Company);
        Add(command, "$guid", guidKey);
        Add(command, "$kind", new InvDoc { Kind = kind }.KindCode);
        Add(command, "$docNo", needle);
        Add(command, "$suffix", suffixPattern);
        Add(command, "$numericId", numericId);
        var value = command.ExecuteScalar();
        return value is null or DBNull
            ? null
            : Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    public static InvDoc? LoadByNumber(string docNo, InvDocKind kind)
    {
        if (string.IsNullOrWhiteSpace(docNo)) return null;
        DocSchema.Ensure();
        var table = kind.IsSales() ? "sales_documents" : "purchase_documents";
        var connectionString = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(connectionString)) return null;

        long? docId = null;
        using (var connection = Open(connectionString))
        {
            var guidKey = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
            using var command = connection.CreateCommand();
            var notDeleted = "is_deleted = 0";
            command.CommandText = $"""
                SELECT doc_id
                FROM {table}
                WHERE (company_id = $company OR company_id = $guid)
                  AND doc_kind = $kind AND doc_no = $docNo
                  AND status = 'Posted' AND {notDeleted}
                ORDER BY doc_id DESC
                LIMIT 1
                """;
            Add(command, "$company", Company);
            Add(command, "$guid", guidKey);
            Add(command, "$kind", new InvDoc { Kind = kind }.KindCode);
            Add(command, "$docNo", docNo.Trim());
            var value = command.ExecuteScalar();
            if (value is not null and not DBNull)
                docId = Convert.ToInt64(value, CultureInfo.InvariantCulture);
        }

        return docId is long id ? Load(id, kind) : null;
    }

    public static IReadOnlyDictionary<int, decimal> GetAlreadyReturnedQuantities(
        long originalDocId, InvDocKind originalKind)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(originalDocId);
        if (originalKind is not (InvDocKind.SalesInvoice or InvDocKind.PosSale))
            throw new ArgumentOutOfRangeException(nameof(originalKind));

        var connectionString = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(connectionString);
        var guidKey = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
        var notDeleted = "header.is_deleted = 0";
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT line.line_no, COALESCE(SUM(line.qty), 0)
            FROM sales_documents header
            INNER JOIN sales_document_lines line ON line.doc_id = header.doc_id
            WHERE (header.company_id = $company OR header.company_id = $guid)
              AND header.doc_kind = 'SRT'
              AND header.original_doc_id = $originalId
              AND header.original_doc_kind = $originalKind
              AND header.status = 'Posted'
              AND {notDeleted}
              {NotReversedSalesReturn(connection, null, "header")}
            GROUP BY line.line_no
            """;
        Add(command, "$company", Company);
        Add(command, "$guid", guidKey);
        Add(command, "$originalId", originalDocId);
        Add(command, "$originalKind", originalKind.ToString());

        var result = new Dictionary<int, decimal>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        return result;
    }

    public static IReadOnlyDictionary<int, decimal> GetAlreadyReturnedPurchaseQuantities(long originalDocId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(originalDocId);
        var connectionString = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(connectionString);
        var guidKey = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
        var notDeleted = "returned.is_deleted = 0";
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT source.line_no, COALESCE(SUM(allocation.returned_qty), 0)
            FROM purchase_return_line_allocations allocation
            INNER JOIN purchase_document_lines source
                ON source.line_id = allocation.original_line_id
               AND source.doc_id = allocation.original_doc_id
            INNER JOIN purchase_documents returned
                ON returned.doc_id = allocation.return_doc_id
               AND CAST(returned.company_id AS TEXT) = allocation.company_id
            WHERE allocation.company_id IN ($company, $guid)
              AND allocation.original_doc_id = $originalId
              AND returned.doc_kind = 'PRT'
              AND returned.status = 'Posted'
              AND {notDeleted}
            GROUP BY source.line_no
            """;
        Add(command, "$company", Company);
        Add(command, "$guid", guidKey);
        Add(command, "$originalId", originalDocId);
        var result = new Dictionary<int, decimal>();
        using var reader = command.ExecuteReader();
        while (reader.Read())
            result[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        return result;
    }

    public static void RestoreSalesReturnLineNumbers(long returnDocId, IReadOnlyList<int> originalLineNumbers)
        => RestoreReturnLineNumbers(returnDocId, InvDocKind.SalesReturn, originalLineNumbers);

    /// <summary>
    /// Restores source line identities on a saved return document. The
    /// document side determines the fixed table pair; no identifier comes
    /// from user input. This supports both sales and purchase reversals.
    /// </summary>
    public static void RestoreReturnLineNumbers(
        long returnDocId,
        InvDocKind returnKind,
        IReadOnlyList<int> originalLineNumbers)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(returnDocId);
        ArgumentNullException.ThrowIfNull(originalLineNumbers);
        if (returnKind is not (InvDocKind.SalesReturn or InvDocKind.PurchaseReturn))
            throw new ArgumentException("Only sales and purchase return documents can restore source line numbers.", nameof(returnKind));

        var headerTable = returnKind.IsSales() ? "sales_documents" : "purchase_documents";
        var lineTable = returnKind.IsSales() ? "sales_document_lines" : "purchase_document_lines";
        var notDeleted = "is_deleted = 0";
        var connectionString = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(connectionString);
        using var transaction = connection.BeginTransaction();

        using (var verify = connection.CreateCommand())
        {
            verify.Transaction = transaction;
            verify.CommandText = $"SELECT COUNT(*) FROM {headerTable} WHERE doc_id = $doc AND doc_kind = $kind AND {notDeleted};";
            Add(verify, "$doc", returnDocId);
            Add(verify, "$kind", returnKind == InvDocKind.SalesReturn ? "SRT" : "PRT");
            if (Convert.ToInt64(verify.ExecuteScalar(), CultureInfo.InvariantCulture) != 1)
                throw new InvalidOperationException("The saved return document could not be verified.");
        }

        var lineIds = new List<long>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = $"SELECT line_id FROM {lineTable} WHERE doc_id = $doc ORDER BY line_id;";
            Add(read, "$doc", returnDocId);
            using var reader = read.ExecuteReader();
            while (reader.Read())
                lineIds.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
        }
        if (lineIds.Count != originalLineNumbers.Count)
            throw new InvalidOperationException("The saved return lines no longer match the original invoice lines.");
        if (originalLineNumbers.Distinct().Count() != originalLineNumbers.Count || originalLineNumbers.Any(n => n <= 0))
            throw new InvalidOperationException("Original invoice line numbers must be unique positive values.");

        using (var temporary = connection.CreateCommand())
        {
            temporary.Transaction = transaction;
            temporary.CommandText = $"UPDATE {lineTable} SET line_no = line_no + (SELECT COALESCE(MAX(line_no), 0) + 1000000 FROM {lineTable} WHERE doc_id = $doc) WHERE doc_id = $doc;";
            Add(temporary, "$doc", returnDocId);
            temporary.ExecuteNonQuery();
        }
        for (var index = 0; index < lineIds.Count; index++)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = $"UPDATE {lineTable} SET line_no = $lineNo WHERE doc_id = $doc AND line_id = $lineId;";
            Add(update, "$lineNo", originalLineNumbers[index]);
            Add(update, "$doc", returnDocId);
            Add(update, "$lineId", lineIds[index]);
            if (update.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("A saved return line could not be linked to its original invoice line.");
        }
        transaction.Commit();
    }

    /// <summary>The fixed audit-mark keys (migration 201); any
    /// other value stores as unmarked, never as free text.</summary>
    public static string? NormalizeMarkColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;
        var key = value.Trim().ToLowerInvariant();
        return key is "yellow" or "green" or "red" or "blue"
            or "orange" or "purple" ? key : null;
    }

    /// <summary>Writes an audit mark straight to a stored document
    /// line (Man 2026-12-24). Marking is audit annotation, not a
    /// document edit: it works on posted documents, changes no
    /// amount/stock/GL, and records a Modified document event
    /// naming the line and colour in the same transaction.
    /// Returns false when the line/column does not exist yet
    /// (unsaved draft, pre-201 database) so the caller keeps the
    /// mark on the model for Save.</summary>
    public static bool SetLineMark(InvDocKind kind, long docId, int lineNo,
        string? color, string actor)
    {
        if (docId <= 0 || lineNo <= 0)
            return false;
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            return false;
        var isSales = kind.IsSales();
        var headerTable = isSales ? "sales_documents" : "purchase_documents";
        var lineTable = isSales ? "sales_document_lines" : "purchase_document_lines";
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        if (!PartyLedger.ColumnExists(connection, tx, provider, lineTable, "mark_color"))
            return false;
        string? docNo;
        using (var header = connection.CreateCommand())
        {
            header.Transaction = tx;
            header.CommandText = $"SELECT doc_no FROM {headerTable} WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND is_deleted=0;";
            Add(header, "$id", docId);
            Add(header, "$company", Company);
            Add(header, "$guid", ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company);
            docNo = Convert.ToString(header.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (docNo == null)
                return false;
        }
        int changed;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = $"UPDATE {lineTable} SET mark_color=$mark WHERE doc_id=$id AND line_no=$line;";
            Add(cmd, "$mark", NormalizeMarkColor(color));
            Add(cmd, "$id", docId);
            Add(cmd, "$line", lineNo);
            changed = cmd.ExecuteNonQuery();
        }
        if (changed != 1)
            return false;
        DocEvents.Write(connection, tx, provider,
            ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company,
            isSales ? "SALES" : "PURCHASE", new InvDoc { Kind = kind }.KindCode,
            docId, docNo, DocEventTypes.Modified, actor,
            $"line_mark line={lineNo.ToString(CultureInfo.InvariantCulture)} color={NormalizeMarkColor(color) ?? "none"}");
        tx.Commit();
        return true;
    }

    /// <summary>P0-3 print counter: every real print increments
    /// print_count (migration 222) and returns the new count.</summary>
    public static int RegisterPrint(long docId, InvDocKind kind)
    {
        var table = kind.IsSales() ? "sales_documents" : "purchase_documents";
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs) || docId <= 0) return 0;
        using var connection = Open(cs);
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.ColumnExists(connection, null, provider, table, "print_count")) return 0;
        using var cmd = connection.CreateCommand();
        cmd.CommandText = $"UPDATE {table} SET print_count = print_count + 1 WHERE doc_id=$id; SELECT print_count FROM {table} WHERE doc_id=$id;";
        Add(cmd, "$id", docId);
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
    }

    public static InvDoc? Load(long docId, InvDocKind kind)
    {
        DocSchema.Ensure();
        var isSales = kind.IsSales();
        var headerTable = isSales ? "sales_documents" : "purchase_documents";
        var lineTable = isSales ? "sales_document_lines" : "purchase_document_lines";
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return null;

        using var connection = Open(cs);
        // Step 9: accept either of the current company's keys (code or
        // Guid) — see ResolveCompanyGuidOrNull. Without this, a
        // Guid-keyed document (order-converted invoice, chain
        // quotation) opened from DocSearch loaded as "not found" and
        // InvoiceWin silently presented a blank new document instead.
        var guidKey = ResolveCompanyGuidOrNull(connection, null)?.ToString("D") ?? Company;
        // W6 (migration 100): workflow columns load when present.
        var loadProvider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var hasW6Header = PartyLedger.ColumnExists(connection, null, loadProvider, headerTable, "return_reason_code");
        var hasW6Lines = PartyLedger.ColumnExists(connection, null, loadProvider, lineTable, "return_condition");
        var hasLineNotes = PartyLedger.ColumnExists(connection, null, loadProvider, lineTable, "notes");
        var hasMarkColor = PartyLedger.ColumnExists(connection, null, loadProvider, lineTable, "mark_color");
        // W5 (migration 102): export header fields, sales table only.
        var hasExportHeader = isSales && PartyLedger.ColumnExists(connection, null, loadProvider, headerTable, "is_export");
        var hasTaxProgram = PartyLedger.ColumnExists(connection, null, loadProvider, headerTable, "tax_program_code");
        // POS idempotency key (migration 159), sales header only.
        var hasPosKey = isSales && PartyLedger.ColumnExists(connection, null, loadProvider, headerTable, "pos_idempotency_key");
        var hasHomed = PartyLedger.ColumnExists(connection, null, loadProvider, headerTable, "doc_uuid");
        InvDoc doc;
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT doc_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id,
                       warehouse_name, currency_code, exchange_rate, status, tax_code, tax_rate, notes,
                       subtotal, tax_amount, grand_total,
                       discount_amount, extra_amount, paid_amount, payment_method, receipt_no, reference_no,
                       branch_name, sales_rep_name, cost_center, party_account_name, goods_account_name,
                       original_doc_id, original_doc_kind, original_doc_no, journal_doc_no,
                       target_warehouse_id, target_warehouse_name, valid_till{(isSales ? "" : ", due_date, supplier_credit_note_ref")}
                       {(hasW6Header ? ", return_reason_code, return_source_kind, no_invoice, inspection_status, approval_status" : string.Empty)}
                       {(hasExportHeader ? ", is_export, incoterm, port_of_loading, port_of_discharge, country_of_origin, customs_ref, vessel_flight, gross_weight, net_weight" : string.Empty)}
                       {(hasTaxProgram ? ", tax_program_code" : string.Empty)}
                       {(hasPosKey ? ", pos_idempotency_key" : string.Empty)}
                       {(hasHomed ? ", insurance_amount, print_count, doc_uuid" : string.Empty)}
                       , posted_by, posted_at
                FROM {headerTable}
                WHERE doc_id=$id AND (company_id=$company OR company_id=$guid) AND is_deleted=0;
                """;
            Add(cmd, "$id", docId);
            Add(cmd, "$company", Company);
            Add(cmd, "$guid", guidKey);
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return null;
            var storedKind = reader.GetString(reader.GetOrdinal("doc_kind"));
            var expectedKind = new InvDoc { Kind = kind }.KindCode;
            if (!string.Equals(storedKind, expectedKind, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Document kind mismatch. The stored document is '{storedKind}', not '{expectedKind}'.");
            doc = new InvDoc
            {
                DocId = docId,
                Kind = kind,
                DocNo = reader.GetString(reader.GetOrdinal("doc_no")),
                DocDate = DateTime.Parse(reader.GetString(reader.GetOrdinal("doc_date")), CultureInfo.InvariantCulture),
                PartyId = reader.IsDBNull(reader.GetOrdinal("party_id")) ? null : Convert.ToInt64(reader.GetValue(reader.GetOrdinal("party_id")), CultureInfo.InvariantCulture),
                PartyCode = ReadString(reader, "party_code"),
                PartyName = reader.IsDBNull(reader.GetOrdinal("party_name")) ? "" : reader.GetString(reader.GetOrdinal("party_name")),
                WarehouseId = reader.IsDBNull(reader.GetOrdinal("warehouse_id")) ? null : Convert.ToInt32(reader.GetValue(reader.GetOrdinal("warehouse_id")), CultureInfo.InvariantCulture),
                WarehouseName = ReadString(reader, "warehouse_name"),
                CurrencyCode = reader.GetString(reader.GetOrdinal("currency_code")),
                ExchangeRate = Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("exchange_rate")), CultureInfo.InvariantCulture),
                Status = reader.GetString(reader.GetOrdinal("status")).ToUpperInvariant() switch
                {
                    "POSTED" => InvDocStatus.Posted,
                    "POSTING" => InvDocStatus.Posting,
                    "CANCELLED" => InvDocStatus.Cancelled,
                    _ => InvDocStatus.Draft
                },
                TaxCode = reader.IsDBNull(reader.GetOrdinal("tax_code")) ? null : reader.GetString(reader.GetOrdinal("tax_code")),
                TaxProgramCode = hasTaxProgram ? ReadString(reader, "tax_program_code") : string.Empty,
                DefaultTaxRate = Convert.ToDecimal(reader.GetValue(reader.GetOrdinal("tax_rate")), CultureInfo.InvariantCulture),
                Notes = reader.IsDBNull(reader.GetOrdinal("notes")) ? null : reader.GetString(reader.GetOrdinal("notes")),
                LinesDiscountAmount = ReadDecimal(reader, "discount_amount"),
                LinesExtraAmount = ReadDecimal(reader, "extra_amount"),
                StoredSubtotal = ReadDecimal(reader, "subtotal"),
                StoredTaxAmount = ReadDecimal(reader, "tax_amount"),
                StoredGrandTotal = ReadDecimal(reader, "grand_total"),
                PaidAmount = ReadDecimal(reader, "paid_amount"),
                PaymentMethod = ParsePaymentMethod(ReadString(reader, "payment_method")),
                ReceiptNo = ReadString(reader, "receipt_no"),
                Reference = ReadString(reader, "reference_no"),
                SupplierCreditNoteRef = isSales ? string.Empty : ReadString(reader, "supplier_credit_note_ref"),
                BranchName = ReadString(reader, "branch_name"),
                SalesRepName = ReadString(reader, "sales_rep_name"),
                CostCenter = ReadString(reader, "cost_center"),
                PartyAccountName = ReadString(reader, "party_account_name"),
                GoodsAccountName = ReadString(reader, "goods_account_name"),
                OriginalDocId = ReadLongNullable(reader, "original_doc_id"),
                OriginalDocKind = ParseDocKind(ReadString(reader, "original_doc_kind")),
                OriginalDocNo = ReadString(reader, "original_doc_no"),
                JournalDocNo = ReadString(reader, "journal_doc_no"),
                PostedBy = ReadString(reader, "posted_by"),
                PostedAt = ReadString(reader, "posted_at"),
                TargetWarehouseId = (int?)ReadLongNullable(reader, "target_warehouse_id"),
                TargetWarehouseName = ReadString(reader, "target_warehouse_name"),
                ValidTill = ParseValidTill(reader),
                DueDate = isSales ? null : ReadDateNullable(reader, "due_date"),
            };
            if (hasW6Header)
            {
                doc.ReturnReasonCode = ReadString(reader, "return_reason_code");
                doc.ReturnSourceKind = ReadString(reader, "return_source_kind");
                var noInvoiceValue = reader.GetValue(reader.GetOrdinal("no_invoice"));
                doc.NoInvoice = noInvoiceValue is bool nb ? nb : Convert.ToInt32(noInvoiceValue, CultureInfo.InvariantCulture) != 0;
                doc.InspectionStatus = string.IsNullOrWhiteSpace(ReadString(reader, "inspection_status")) ? "NotRequired" : ReadString(reader, "inspection_status");
                doc.ApprovalStatus = string.IsNullOrWhiteSpace(ReadString(reader, "approval_status")) ? "NotRequired" : ReadString(reader, "approval_status");
            }
            if (hasHomed)
            {
                doc.InsuranceAmount = ReadDecimal(reader, "insurance_amount");
                doc.PrintCount = Convert.ToInt32(reader.GetValue(reader.GetOrdinal("print_count")), CultureInfo.InvariantCulture);
                doc.DocUuid = ReadString(reader, "doc_uuid");
            }
            if (hasPosKey)
                doc.PosIdempotencyKey = ReadString(reader, "pos_idempotency_key") is { Length: > 0 } posKey ? posKey : null;
            if (hasExportHeader)
            {
                var isExportValue = reader.GetValue(reader.GetOrdinal("is_export"));
                doc.IsExport = isExportValue is bool eb ? eb : Convert.ToInt32(isExportValue, CultureInfo.InvariantCulture) != 0;
                doc.Incoterm = ReadString(reader, "incoterm");
                doc.PortOfLoading = ReadString(reader, "port_of_loading");
                doc.PortOfDischarge = ReadString(reader, "port_of_discharge");
                doc.CountryOfOrigin = ReadString(reader, "country_of_origin");
                doc.CustomsRef = ReadString(reader, "customs_ref");
                doc.VesselFlight = ReadString(reader, "vessel_flight");
                doc.GrossWeight = ReadDecimalNullable(reader, "gross_weight");
                doc.NetWeight = ReadDecimalNullable(reader, "net_weight");
            }
        }

        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT line_no, item_id, item_code, description, unit, qty, unit_price,
                       discount_pct, tax_code, tax_rate, tax_calculation_mode, warehouse_id, warehouse_name
                       {(hasW6Lines ? ", return_condition, return_reason_code" : string.Empty)}{(hasLineNotes ? ", notes" : string.Empty)}{(hasMarkColor ? ", mark_color" : string.Empty)}
                FROM {lineTable} WHERE doc_id=$id ORDER BY line_no;
                """;
            Add(cmd, "$id", docId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                doc.Lines.Add(new InvLine
                {
                    LineNo = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    ItemId = reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    ItemCode = reader.IsDBNull(2) ? "" : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? "",
                    Description = Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? "",
                    Unit = reader.IsDBNull(4) ? "" : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? "",
                    Qty = Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    UnitPrice = Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                    DiscountPct = Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                    TaxCode = reader.IsDBNull(8) ? string.Empty : Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture) ?? string.Empty,
                    TaxRate = Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture),
                    TaxCalculationMode = reader.IsDBNull(10) ? "Exclusive" : Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture) ?? "Exclusive",
                    WarehouseId = reader.IsDBNull(11) ? null : Convert.ToInt32(reader.GetValue(11), CultureInfo.InvariantCulture),
                    WarehouseName = reader.FieldCount > 12 && !reader.IsDBNull(12)
                        ? Convert.ToString(reader.GetValue(12), CultureInfo.InvariantCulture) ?? ""
                        : "",
                    ReturnCondition = hasW6Lines && reader.FieldCount > 13 && !reader.IsDBNull(13)
                        ? Convert.ToString(reader.GetValue(13), CultureInfo.InvariantCulture) ?? "Good"
                        : "Good",
                    ReturnReasonCode = hasW6Lines && reader.FieldCount > 14 && !reader.IsDBNull(14)
                        ? Convert.ToString(reader.GetValue(14), CultureInfo.InvariantCulture)
                        : null,
                    Notes = hasLineNotes && reader.FieldCount > (hasW6Lines ? 15 : 13) && !reader.IsDBNull(hasW6Lines ? 15 : 13)
                        ? Convert.ToString(reader.GetValue(hasW6Lines ? 15 : 13), CultureInfo.InvariantCulture)
                        : null,
                    MarkColor = hasMarkColor
                        ? NormalizeMarkColor(Convert.ToString(
                            reader.GetValue(13 + (hasW6Lines ? 2 : 0) + (hasLineNotes ? 1 : 0)),
                            CultureInfo.InvariantCulture))
                        : null,
                });
            }
        }
        // Payment-method split (migration 189) round-trips with the
        // document; posted rows carry their GL/commission snapshots.
        doc.PaymentAllocations = ReadAllocations(connection, null, docId, kind);
        return doc;
    }


    /// <summary>Creates a linked credit/return document for a posted invoice without deleting the source.</summary>
    public static long ReversePostedInvoice(long originalDocId, InvDocKind originalKind, string reason, string userId,
        Func<string, bool>? hasPermission = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(originalDocId);
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A reversal reason is required.", nameof(reason));
        reason = reason.Trim();
        if (reason.Length > 1000) throw new ArgumentException("The reversal reason cannot exceed 1000 characters.", nameof(reason));

        // Stock documents (ENT/EXT/OPN/TRN/CNT) reverse through their
        // own one-transaction compensating-document workflow below;
        // this entry point stays the single reversal door for
        // InvoiceWin and DocSearchWin. The session permission
        // predicate travels with the call so the service layer, not
        // only the window, enforces the stock posting key.
        if (originalKind is InvDocKind.StockIn or InvDocKind.StockOut or InvDocKind.OpeningStock
            or InvDocKind.StockTransfer or InvDocKind.InventoryCount)
            return ReverseStockDocument(originalDocId, originalKind, reason, userId, hasPermission);

        // A posted POS bill is never corrected by this generic
        // reversal: it would leave the session tenders/drawer
        // settlement uncorrected. The manager correction route is
        // the POS return/exchange flow (PosPosting.CreatePosReturn
        // with managerCorrection, POS.INVOICE.CORRECT + mandatory
        // reason), exactly as the recycle bin already excludes POS.
        if (originalKind == InvDocKind.PosSale)
            throw new InvalidOperationException(
                "A posted POS invoice is corrected inside the POS return/exchange flow (manager correction with a reason), not by generic invoice reversal.");

        var reversalKind = originalKind switch
        {
            InvDocKind.SalesInvoice => InvDocKind.SalesReturn,
            // A posted sales return reverses into a re-invoice: stock
            // issues back out and the GL/party-ledger credit nets
            // against the return (docs/REVERSAL_MATRIX.md). Guarded
            // cases (POS/DLV/no-invoice source, damaged/quarantine,
            // batch/serial) are refused in
            // ValidateSalesReturnReversal before any reservation.
            InvDocKind.SalesReturn => InvDocKind.SalesInvoice,
            InvDocKind.PurchaseInvoice => InvDocKind.PurchaseReturn,
            InvDocKind.PurchaseReturn => InvDocKind.PurchaseInvoice,
            _ => throw new InvalidOperationException("Only posted sales and purchase invoices or returns can be reversed through this workflow.")
        };

        DocSchema.Ensure();
        EnsureReversalSchema();
        var company = Company;
        if (string.IsNullOrWhiteSpace(company)) throw new InvalidOperationException("No current company is selected.");
        var original = Load(originalDocId, originalKind)
            ?? throw new InvalidOperationException("The original invoice was not found in the current company.");
        if (original.Status != InvDocStatus.Posted) throw new InvalidOperationException("Only posted invoices can be reversed.");
        // Service-layer correction authority (not UI only): when the
        // caller supplies the session predicate — every window does —
        // the kind's reversal key is enforced here, with an
        // AccessDenied audit row on refusal. Null remains the trusted
        // internal/test-host path (ReverseStockDocument pattern).
        if (hasPermission is not null)
        {
            var required = originalKind switch
            {
                InvDocKind.SalesInvoice or InvDocKind.SalesReturn => PermCat.Sales.InvoiceReverse,
                InvDocKind.PurchaseInvoice => PermCat.Purchasing.InvoicePost,
                InvDocKind.PurchaseReturn => PermCat.Purchasing.ReturnPost,
                _ => PermCat.Sales.InvoiceReverse
            };
            if (!hasPermission(required))
            {
                RecordDenialAudit(originalDocId, original.DocNo, userId, required, original.KindCode);
                throw new AppError(ErrorCodes.PermissionDenied,
                    $"Reversing this invoice requires the '{required}' permission.", required);
            }
        }
        GuardLegalHold(originalKind, originalDocId);
        GuardAdvancedInstallmentPlan(
            originalKind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn ? "SALES" : "PURCHASE",
            originalDocId);
        if (original.Lines.Count == 0) throw new InvalidOperationException("The invoice has no lines to reverse.");
        if (HasCompletedReversal(originalDocId, originalKind))
            throw new InvalidOperationException("This invoice has already been reversed.");
        // SRT guards run BEFORE the reservation below: a refused
        // reversal must not leave a Failed reservation that locks the
        // document against a later, corrected attempt.
        if (originalKind == InvDocKind.SalesReturn)
            ValidateSalesReturnReversal(original);

        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");

        // Resumable saga: a Pending reservation from a crashed attempt
        // AND a Failed reservation from a refused post/finalize are
        // both resumed, never locked forever. NULL draft -> create (or
        // adopt the orphan below); Draft -> post it; Posted ->
        // finalize only. The finalize transaction is atomic, so
        // re-running it after a crash between Post and finalize
        // cannot double-apply settlement/allocation transfer.
        long resumeDraftId = 0;
        var resumePosted = false;
        string? resumeStatus = null;
        using (var probe = Open(cs))
        using (var cmd = probe.CreateCommand())
        {
            cmd.CommandText = """
                SELECT status, reversal_doc_id FROM document_reversals
                WHERE company_id=$company AND original_doc_kind=$kind
                  AND original_doc_id=$id AND status IN ('Pending','Failed')
                """;
            Add(cmd, "$company", company);
            Add(cmd, "$kind", originalKind.ToString());
            Add(cmd, "$id", originalDocId);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                resumeStatus = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture);
                if (!reader.IsDBNull(1))
                    resumeDraftId = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
            }
        }
        if (resumeStatus is not null && resumeDraftId == 0)
        {
            // Crash window between SaveDraft and linking the draft to
            // its reservation: the generated draft exists but the
            // reservation still says NULL. Adopt it only when exactly
            // one Draft carries this workflow's own generated-reversal
            // note for this original; a manual return draft (different
            // note) is never adopted, and ambiguity creates a fresh
            // draft rather than guessing.
            var table = reversalKind.IsSales() ? "sales_documents" : "purchase_documents";
            var reversalCode = new InvDoc { Kind = reversalKind }.KindCode;
            using var probe = Open(cs);
            using var cmd = probe.CreateCommand();
            cmd.CommandText = $"""
                SELECT doc_id FROM {table}
                WHERE doc_kind=$code AND status='Draft'
                  AND original_doc_id=$id AND original_doc_kind=$kind
                  AND substr(COALESCE(notes,''), 1, length($note)) = $note
                """;
            Add(cmd, "$code", reversalCode);
            Add(cmd, "$id", originalDocId);
            Add(cmd, "$kind", originalKind.ToString());
            Add(cmd, "$note", $"Automatic reversal of {original.DocNo} (ID {original.DocId}).");
            var orphans = new List<long>();
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                orphans.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
            if (orphans.Count == 1)
                resumeDraftId = orphans[0];
        }
        InvDoc? resumeDoc = null;
        if (resumeDraftId > 0)
        {
            resumeDoc = Load(resumeDraftId, reversalKind)
                ?? throw new InvalidOperationException("Pending reversal draft is missing; reconcile before retrying.");
            // Never post/finalize a document the reservation merely
            // points at: it must be this original's reversal.
            if (resumeDoc.OriginalDocId != originalDocId || resumeDoc.OriginalDocKind != originalKind)
                throw new InvalidOperationException(
                    "The recorded reversal document does not belong to this invoice; reconcile before retrying.");
            resumePosted = resumeDoc.Status == InvDocStatus.Posted;
            if (!resumePosted && resumeDoc.Status != InvDocStatus.Draft)
                throw new InvalidOperationException("Pending reversal document is in an unexpected state; reconcile before retrying.");
        }
        var hasPendingReservation = resumeStatus is not null;

        if (hasPendingReservation)
        {
            // Re-arm the reservation (Failed -> Pending, link an
            // adopted orphan) and record the resuming actor/reason.
            using var connection = Open(cs);
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE document_reversals
                SET status='Pending', reversal_doc_kind=$reversalKind, reason=$reason,
                    actor=$actor,
                    reversal_doc_id=CASE WHEN reversal_doc_id IS NULL AND $draftId > 0
                                         THEN $draftId ELSE reversal_doc_id END
                WHERE company_id=$company AND original_doc_kind=$originalKind
                  AND original_doc_id=$originalId AND status IN ('Pending','Failed');
                """;
            Add(cmd, "$reversalKind", reversalKind.ToString());
            Add(cmd, "$reason", reason);
            Add(cmd, "$actor", string.IsNullOrWhiteSpace(userId) ? Environment.UserName : userId.Trim());
            Add(cmd, "$draftId", resumeDraftId);
            Add(cmd, "$company", company);
            Add(cmd, "$originalKind", originalKind.ToString());
            Add(cmd, "$originalId", originalDocId);
            if (cmd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException(
                    "The reversal reservation changed while resuming; check reversal history before retrying.");
        }
        else
        using (var connection = Open(cs))
        using (var tx = connection.BeginTransaction())
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            Add(cmd, "$company", company);
            Add(cmd, "$originalKind", originalKind.ToString());
            Add(cmd, "$originalId", originalDocId);
            Add(cmd, "$reversalKind", reversalKind.ToString());
            Add(cmd, "$reason", reason);
            Add(cmd, "$actor", string.IsNullOrWhiteSpace(userId) ? Environment.UserName : userId.Trim());
            Add(cmd, "$createdAt", AppClock.UtcNow.ToString("O", CultureInfo.InvariantCulture));

            cmd.CommandText = """
                UPDATE document_reversals
                SET status='Pending', reversal_doc_kind=$reversalKind, reason=$reason,
                    actor=$actor, created_at=$createdAt
                WHERE company_id=$company AND original_doc_kind=$originalKind
                  AND original_doc_id=$originalId AND status='Failed' AND reversal_doc_id IS NULL;
                """;
            var recovered = cmd.ExecuteNonQuery();
            if (recovered == 0)
            {
                cmd.Parameters.Clear();
                cmd.CommandText = """
                    INSERT INTO document_reversals
                    (reversal_id, company_id, original_doc_kind, original_doc_id, reversal_doc_kind,
                     reversal_doc_id, reason, actor, created_at, status)
                    VALUES ($rid, $company, $originalKind, $originalId, $reversalKind,
                            NULL, $reason, $actor, $createdAt, 'Pending');
                    """;
                Add(cmd, "$rid", Guid.NewGuid().ToString("N"));
                Add(cmd, "$company", company);
                Add(cmd, "$originalKind", originalKind.ToString());
                Add(cmd, "$originalId", originalDocId);
                Add(cmd, "$reversalKind", reversalKind.ToString());
                Add(cmd, "$reason", reason);
                Add(cmd, "$actor", string.IsNullOrWhiteSpace(userId) ? Environment.UserName : userId.Trim());
                Add(cmd, "$createdAt", AppClock.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                try { cmd.ExecuteNonQuery(); }
                catch (DbException ex)
                {
                    throw new InvalidOperationException("A reversal is already in progress or has already been recorded for this invoice. Check reversal history before retrying.", ex);
                }
            }
            tx.Commit();
        }

        long reversalId = 0;
        long reversalDraftId = 0;
        try
        {
            var reversal = new InvDoc
            {
                Kind = reversalKind,
                DocNo = NextDocNo(reversalKind),
                DocDate = AppClock.Today,
                PartyId = original.PartyId,
                PartyCode = original.PartyCode,
                PartyName = original.PartyName,
                WarehouseId = original.WarehouseId,
                WarehouseName = original.WarehouseName,
                CurrencyCode = original.CurrencyCode,
                ExchangeRate = original.ExchangeRate,
                TaxCode = original.TaxCode,
                TaxProgramCode = original.TaxProgramCode,
                DefaultTaxRate = original.DefaultTaxRate,
                // Step 5 (sweep §2 reversal BLOCKER): the reversal copies
                // the original's header MONEY and context fields in full.
                // Before, LinesDiscountAmount / LinesExtraAmount /
                // PaidAmount / PaymentMethod and the context fields were
                // left at defaults, so the reversal's stored grand_total
                // excluded the discount/extra the original included and
                // stored totals netted to the discount/extra amount
                // instead of zero — and its GL carried no settlement leg
                // to mirror the original's collected-at-posting cash.
                LinesDiscountAmount = original.LinesDiscountAmount,
                LinesExtraAmount = original.LinesExtraAmount,
                PaidAmount = original.PaidAmount,
                PaymentMethod = original.PaymentMethod,
                // The split mirrors with its posted snapshots
                // (migration 189), so the reversal's settlement legs
                // net the original's per method — commission included
                // — even if a method definition changed since.
                PaymentAllocations = original.PaymentAllocations.Select(a => a.Clone()).ToList(),
                ReceiptNo = original.ReceiptNo,
                Reference = original.Reference,
                BranchName = original.BranchName,
                SalesRepName = original.SalesRepName,
                CostCenter = original.CostCenter,
                PartyAccountName = original.PartyAccountName,
                GoodsAccountName = original.GoodsAccountName,
                // Phenix "original": return documents point at the original invoice.
                OriginalDocId = original.DocId,
                OriginalDocKind = original.Kind,
                OriginalDocNo = original.DocNo,
                // W6: a generated reversal is a system return; its
                // mandatory reversal reason (above) is the reason of
                // record, and the master reason is stamped OTHER. The
                // re-invoice reversing a sales return is not a return
                // and carries no return fields.
                ReturnReasonCode = reversalKind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn
                    ? "OTHER" : string.Empty,
                ReturnSourceKind = reversalKind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn
                    ? "INV" : string.Empty,
                Notes = $"Automatic reversal of {original.DocNo} (ID {original.DocId}). Reason: {reason}",
                Lines = original.Lines.Select(line => new InvLine
                {
                    ItemId = line.ItemId,
                    ItemCode = line.ItemCode,
                    Description = line.Description,
                    Unit = line.Unit,
                    Qty = line.Qty,
                    UnitPrice = line.UnitPrice,
                    DiscountPct = line.DiscountPct,
                    TaxCode = line.TaxCode,
                    TaxRate = line.TaxRate,
                    TaxCalculationMode = line.TaxCalculationMode,
                    WarehouseId = line.WarehouseId,
                    WarehouseName = line.WarehouseName
                }).ToList()
            };

            if (resumeDoc is not null)
            {
                reversal = resumeDoc;
                reversalDraftId = resumeDraftId;
            }
            else
            {
            SaveDraft(reversal);
            reversalDraftId = reversal.DocId;
            if (reversalKind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn)
                RestoreReturnLineNumbers(
                    reversalDraftId, reversalKind, original.Lines.Select(line => line.LineNo).ToArray());

            // Persist the draft ID before posting so a failure cannot leave an orphan
            // draft while deleting the only record that prevents a duplicate reversal.
            using (var linkConnection = Open(cs))
            using (var link = linkConnection.CreateCommand())
            {
                link.CommandText = """
                    UPDATE document_reversals
                    SET reversal_doc_id=$draftId
                    WHERE company_id=$company AND original_doc_kind=$originalKind
                      AND original_doc_id=$originalId AND status='Pending'
                      AND reversal_doc_id IS NULL;
                    """;
                Add(link, "$draftId", reversalDraftId);
                Add(link, "$company", company);
                Add(link, "$originalKind", originalKind.ToString());
                Add(link, "$originalId", originalDocId);
                if (link.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("The reversal draft was saved but could not be linked to its reservation. Reconcile before retrying.");
            }

            }
            if (!resumePosted)
                Post(reversalDraftId, reversal.Kind, userId);
            reversalId = reversalDraftId;

            using var connection = Open(cs);
            using var tx = connection.BeginTransaction();
            using var update = connection.CreateCommand();
            update.Transaction = tx;
            update.CommandText = """
                UPDATE document_reversals
                SET reversal_doc_id=$reversalId, status='Completed'
                WHERE company_id=$company AND original_doc_kind=$originalKind
                  AND original_doc_id=$originalId AND status='Pending';
                """;
            Add(update, "$reversalId", reversalId);
            Add(update, "$company", company);
            Add(update, "$originalKind", originalKind.ToString());
            Add(update, "$originalId", originalDocId);
            if (update.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The reversal posted, but its audit link could not be finalized. Do not retry; ask an administrator to reconcile the pending reversal.");

            // A purchase-return reversal restores the exact receipt/invoice
            // match quantities and removes the reversed return from PO progress.
            // Keep both changes in the same transaction as the reversal audit link.
            if (originalKind == InvDocKind.PurchaseReturn)
            {
                RewindPurchaseReturnMatches(connection, tx, originalDocId, userId);
                using var cancelReturn = connection.CreateCommand();
                cancelReturn.Transaction = tx;
                cancelReturn.CommandText = """
                    UPDATE purchase_documents
                    SET status='Cancelled'
                    WHERE doc_id=$id AND (company_id=$company OR company_id=$guid)
                      AND doc_kind='PRT' AND status='Posted';
                    """;
                Add(cancelReturn, "$id", originalDocId);
                Add(cancelReturn, "$company", company);
                Add(cancelReturn, "$guid",
                    ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? company);
                if (cancelReturn.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException("The posted purchase return could not be moved to its reversed state.");
            }

            // A sales-return reversal transfers the credit note's
            // allocations to the re-invoice and reopens their targets,
            // in this same finalize transaction as the Completed mark.
            // The SRT itself stays Posted (the SAL/PUR convention:
            // original + compensating document net in reports);
            // document_reversals is its reversed marker.
            if (originalKind == InvDocKind.SalesReturn)
                TransferCreditNoteAllocations(connection, tx, original, reversal, userId);
            // Full audit for every corrected kind, in the finalize
            // transaction: actor, linked compensating document and
            // the mandatory reason (document_reversals holds the same
            // link; this is the unified per-document history).
            DocEvents.Write(connection, tx,
                DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite",
                ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? company,
                original.IsSalesSide ? "SALES" : "PURCHASE",
                original.KindCode, original.DocId, original.DocNo,
                DocEventTypes.Reversed, userId,
                $"Reversed by {reversal.KindCode} {reversal.DocNo} (ID {reversalDraftId}). Reason: {reason}");

            // Step 5 settlement symmetry (Step 4 owner flag 3): mirror
            // the original invoice's own posting-time settlement entries.
            UnsettleOriginalOnReversal(connection, tx, original, reversal, userId);
            tx.Commit();
            return reversalId;
        }
        catch (Exception ex)
        {
            if (reversalId == 0)
            {
                try
                {
                    using var connection = Open(cs);
                    using var cleanup = connection.CreateCommand();
                    cleanup.CommandText = """
                        UPDATE document_reversals
                        SET status='Failed',
                            reversal_doc_id=CASE
                                WHEN reversal_doc_id IS NULL THEN $draftId
                                ELSE reversal_doc_id
                            END
                        WHERE company_id=$company AND original_doc_kind=$kind
                          AND original_doc_id=$id AND status='Pending';
                        """;
                    object draftIdValue = reversalDraftId > 0 ? reversalDraftId : DBNull.Value;
                    Add(cleanup, "$draftId", draftIdValue);
                    Add(cleanup, "$company", company);
                    Add(cleanup, "$kind", originalKind.ToString());
                    Add(cleanup, "$id", originalDocId);
                    cleanup.ExecuteNonQuery();
                }
                catch (Exception exL626)
                {
                    AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL626, "InvRepo.ReversePostedInvoice");
                }
            }
            throw new InvalidOperationException("Invoice reversal did not complete successfully. Verify the invoice and reversal history before retrying.", ex);
        }
    }

    /// <summary>
    /// Reverses a posted stock document (ENT stock in / EXT stock out /
    /// OPN opening stock / TRN stock transfer / CNT inventory count)
    /// as a linked compensating document in ONE transaction — gap 1
    /// of docs/REVERSAL_MATRIX.md. These kinds are inventory-only by
    /// the owner rule (no journal voucher, no party ledger), so the
    /// reversal is inventory-only too:
    /// - ENT/OPN reverse into a posted EXT, EXT into a posted ENT,
    ///   TRN into a posted TRN with source/destination swapped, CNT
    ///   into a posted CNT carrying the original counted lines. The
    ///   compensating document copies header context and lines and
    ///   points back through original_doc_*; the original stays
    ///   Posted and the pair nets in movement history and reports.
    ///   A CNT reversal never re-runs the count engine (that would
    ///   wipe downstream movements back to the pre-count quantity):
    ///   it mirrors the count's own delta movements exactly.
    /// - Stock is mirrored PER ORIGINAL MOVEMENT (item, warehouse,
    ///   base quantity), never re-derived from the lines, so a QC
    ///   quarantine diversion or a quarantine draw reverses from the
    ///   warehouse the stock actually sits in. TRN/CNT movements live
    ///   under the dedicated engine's document number, resolved from
    ///   the durable stock_posting_operations receipt written at
    ///   posting (journal_doc_no fallback for TRN); a document whose
    ///   engine movements cannot be identified is refused rather
    ///   than guessed at. The reversal movement carries the original
    ///   movement's exact cost_amount (ReceiptCostAmount on the way
    ///   in, IssueCostAmount on the way out), so the pair's stock
    ///   value nets to zero instead of revaluing at today's average.
    ///   The compensating TRN/CNT records its own engine document
    ///   number (journal_doc_no + stock_posting_operations), exactly
    ///   like an originally posted one.
    /// - Batch/serial allocations mirror the original movement's own
    ///   allocation rows (explicit slices + OriginalDocumentNo), so
    ///   consumed batches/serials block through the allocator
    ///   (INV-6006/6007) instead of silently substituting others.
    /// - document_reversals (Completed, mandatory reason/actor) is the
    ///   audit record and the double-reversal lock; a Reversed
    ///   document event is written in the same transaction.
    /// Guards (INV-6021 not reversible / INV-6022 blocked, all before
    /// any write unless noted): not Posted, no lines, already reversed
    /// or a reversal in progress, reversing a generated reversal,
    /// a linked QC inspection (quarantine/inspection state cannot be
    /// unwound here — the RCV rule), incomplete/inconsistent movement
    /// history for the stockable lines (TRN: both legs cover every
    /// line at the header warehouses with equal leg costs; CNT: at
    /// most one delta movement per counted item at the count
    /// warehouse), an inactive TRN/CNT warehouse, a closed period
    /// covering the reversal date (today, like the invoice
    /// reversal). Downstream consumption blocks through the
    /// valuation engine: insufficient or reserved stock at the
    /// warehouse the reversal issues from, consumed batches/serials,
    /// and an exact-cost issue that would strand residual value at
    /// zero quantity (INV-6022 from the engine) all roll the whole
    /// reversal back.
    /// </summary>
    /// <param name="hasPermission">Session permission predicate from
    /// the composition root (AppHost.Permissions.Has); when supplied,
    /// the kind's stock posting key (INV.STOCK.TRANSFER for TRN,
    /// INV.STOCK.ADJUST otherwise) is enforced here in the service
    /// layer, not only in the window. Null only for trusted
    /// internal/test hosts.</param>
    public static long ReverseStockDocument(long originalDocId, InvDocKind originalKind, string reason, string userId,
        Func<string, bool>? hasPermission = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(originalDocId);
        if (string.IsNullOrWhiteSpace(reason)) throw new ArgumentException("A reversal reason is required.", nameof(reason));
        reason = reason.Trim();
        if (reason.Length > 1000) throw new ArgumentException("The reversal reason cannot exceed 1000 characters.", nameof(reason));
        var reversalKind = originalKind switch
        {
            InvDocKind.StockIn or InvDocKind.OpeningStock => InvDocKind.StockOut,
            InvDocKind.StockOut => InvDocKind.StockIn,
            InvDocKind.StockTransfer => InvDocKind.StockTransfer,
            InvDocKind.InventoryCount => InvDocKind.InventoryCount,
            _ => throw new AppError(ErrorCodes.StockDocumentNotReversible,
                $"Only a posted stock entry (ENT), stock exit (EXT), opening stock (OPN), stock transfer (TRN) or inventory count (CNT) document can be reversed through this workflow; '{originalKind}' cannot.",
                originalKind.ToString())
        };
        var requiredPermission = originalKind == InvDocKind.StockTransfer
            ? PermCat.Inventory.StockTransfer
            : PermCat.Inventory.StockAdjust;
        if (hasPermission is not null && !hasPermission(requiredPermission))
            throw new AppError(ErrorCodes.PermissionDenied,
                $"Reversing this stock document requires the '{requiredPermission}' permission.",
                requiredPermission);
        var actor = string.IsNullOrWhiteSpace(userId) ? Environment.UserName : userId.Trim();

        DocSchema.Ensure();
        EnsureReversalSchema();
        var company = Company;
        if (string.IsNullOrWhiteSpace(company)) throw new InvalidOperationException("No current company is selected.");
        var original = Load(originalDocId, originalKind)
            ?? throw new AppError(ErrorCodes.StockDocumentNotReversible,
                "The original stock document was not found in the current company.",
                originalDocId.ToString(CultureInfo.InvariantCulture));
        if (original.Status != InvDocStatus.Posted)
            throw new AppError(ErrorCodes.StockDocumentNotReversible,
                $"Only a posted stock document can be reversed; '{original.DocNo}' is {original.Status}.",
                original.DocNo);
        if (original.Lines.Count == 0)
            throw new AppError(ErrorCodes.StockDocumentNotReversible,
                $"Stock document '{original.DocNo}' has no lines to reverse.", original.DocNo);

        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var isPg = DatabaseRuntime.IsPostgreSql();
        var notDeleted = isPg ? "is_deleted = FALSE" : "is_deleted = 0";
        var docNotDeleted = "is_deleted = 0";
        var originalCode = original.KindCode;
        var reversalCode = new InvDoc { Kind = reversalKind }.KindCode;
        var isReceiptOriginal = originalKind is InvDocKind.StockIn or InvDocKind.OpeningStock;

        using var connection = Open(cs);
        using var tx = connection is SqliteConnection sqliteConnection
            ? sqliteConnection.BeginTransaction(deferred: false)
            : connection.BeginTransaction();
        try
        {
            var guidKey = ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? company;
            GuardLegalHold(connection, tx, originalKind, originalDocId);

            long Count(string sql, params (string Name, object? Value)[] parameters)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                foreach (var (name, value) in parameters) Add(cmd, name, value);
                return Convert.ToInt64(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture);
            }

            // Revalidate under the transaction (row lock on PostgreSQL;
            // SQLite serializes writers), so a status change between
            // Load and here cannot slip a second reversal through.
            if (Count($"""
                    SELECT COUNT(*) FROM purchase_documents
                    WHERE doc_id=$id AND (company_id=$company OR company_id=$guid)
                      AND doc_kind=$code AND status='Posted' AND {docNotDeleted}
                    """,
                    ("$id", originalDocId), ("$company", company),
                    ("$guid", guidKey), ("$code", originalCode)) != 1)
                throw new AppError(ErrorCodes.StockDocumentNotReversible,
                    $"Stock document '{original.DocNo}' is no longer posted and cannot be reversed.",
                    original.DocNo);

            // Double-reversal lock: any recorded reversal (either kind
            // spelling, either company key) refuses a second attempt.
            if (Count("""
                    SELECT COUNT(*) FROM document_reversals
                    WHERE company_id IN ($company, $guid)
                      AND original_doc_kind IN ($kind, $code)
                      AND original_doc_id=$id
                    """,
                    ("$company", company), ("$guid", guidKey),
                    ("$kind", originalKind.ToString()), ("$code", originalCode),
                    ("$id", originalDocId)) > 0)
                throw new AppError(ErrorCodes.StockDocumentNotReversible,
                    $"Stock document '{original.DocNo}' has already been reversed.",
                    original.DocNo);

            // A generated reversal is terminal: reversing it would
            // re-instate the original while its reversal record stands.
            // Create a fresh stock document instead (the SRT rule).
            if (Count("""
                    SELECT COUNT(*) FROM document_reversals
                    WHERE company_id IN ($company, $guid)
                      AND reversal_doc_kind IN ($kind, $code)
                      AND reversal_doc_id=$id AND status='Completed'
                    """,
                    ("$company", company), ("$guid", guidKey),
                    ("$kind", originalKind.ToString()), ("$code", originalCode),
                    ("$id", originalDocId)) > 0)
                throw new AppError(ErrorCodes.StockDocumentReversalBlocked,
                    $"Stock document '{original.DocNo}' was generated by reversing another stock document and cannot itself be reversed; create a new stock document instead.",
                    original.DocNo);

            // QC: a linked inspection means stock sits in quarantine or
            // was released/consumed by inspection state this reversal
            // cannot unwind (the purchase-receipt reversal rule).
            if (PartyLedger.TableExists(connection, tx, provider, "quality_inspections")
                && Count($"""
                    SELECT COUNT(*) FROM quality_inspections
                    WHERE company_id=$company AND ref_doc_kind=$code AND ref_doc_no=$docNo
                      AND {notDeleted}
                    """,
                    ("$company", company), ("$code", originalCode),
                    ("$docNo", original.DocNo)) > 0)
                throw new AppError(ErrorCodes.StockDocumentReversalBlocked,
                    $"Stock document '{original.DocNo}' cannot be reversed: a quality inspection is linked to it and its stock sits in quarantine or was released by inspection.",
                    original.DocNo);

            // TRN/CNT post through dedicated engines whose movements
            // carry the engine's own document number, not the
            // document's. The durable operation receipt written in
            // the posting transaction is the authoritative link;
            // TRN also stamps it on journal_doc_no as a fallback. A
            // document with neither link (posted before the receipt
            // existed) cannot have its movements identified safely —
            // refuse instead of mirroring some other document's.
            var isDedicated = originalKind is InvDocKind.StockTransfer or InvDocKind.InventoryCount;
            string? originalEngineDocNo = null;
            if (isDedicated)
            {
                if (PartyLedger.TableExists(connection, tx, provider, "stock_posting_operations"))
                {
                    using var op = connection.CreateCommand();
                    op.Transaction = tx;
                    op.CommandText = """
                        SELECT document_no FROM stock_posting_operations
                        WHERE company_id=$company AND operation_key=$key
                          AND operation_type=$type;
                        """;
                    Add(op, "$company", company);
                    Add(op, "$key",
                        $"INV:{originalKind}:{originalDocId.ToString(CultureInfo.InvariantCulture)}");
                    Add(op, "$type",
                        originalKind == InvDocKind.StockTransfer ? "StockTransfer" : "InventoryCount");
                    var value = op.ExecuteScalar();
                    if (value is not null and not DBNull)
                        originalEngineDocNo = Convert.ToString(value, CultureInfo.InvariantCulture);
                }
                if (string.IsNullOrWhiteSpace(originalEngineDocNo)
                    && originalKind == InvDocKind.StockTransfer
                    && original.JournalDocNo.StartsWith("TRF-", StringComparison.Ordinal))
                    originalEngineDocNo = original.JournalDocNo;
                if (string.IsNullOrWhiteSpace(originalEngineDocNo))
                    throw new AppError(ErrorCodes.StockDocumentNotReversible,
                        $"Stock document '{original.DocNo}' cannot be reversed: its posting-engine movements cannot be identified (no durable posting receipt). Reconcile its stock movements manually.",
                        original.DocNo);
            }

            // Original movements (bin mirrors excluded: a binned and
            // restored document carries BIN: neutralize/reinstate pairs
            // under the same number; only the posting movements are
            // the document's own).
            var movements = new List<(long Id, long ItemId, long WarehouseId,
                decimal QtyIn, decimal QtyOut, decimal Cost, string Type)>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                var movementDocNo = isDedicated ? originalEngineDocNo! : original.DocNo;
                var typeFilter = originalKind switch
                {
                    InvDocKind.StockTransfer => "movement_type IN ('TRANSFER_OUT', 'TRANSFER_IN')",
                    InvDocKind.InventoryCount => "movement_type = 'COUNT_CLOSE'",
                    _ => "movement_type = $code"
                };
                cmd.CommandText = $"""
                    SELECT stock_movement_id, item_id, warehouse_id,
                           qty_in, qty_out,
                           COALESCE(cost_amount,
                               unit_cost * CASE WHEN qty_in > 0 THEN qty_in ELSE qty_out END, 0),
                           movement_type
                    FROM item_stock_movements
                    WHERE company_id=$company AND document_no=$docNo
                      AND {typeFilter} AND {notDeleted}
                      AND (note IS NULL OR note NOT LIKE 'BIN:%')
                    ORDER BY stock_movement_id;
                    """;
                Add(cmd, "$company", company);
                Add(cmd, "$docNo", movementDocNo);
                if (!isDedicated) Add(cmd, "$code", originalCode);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    var qtyIn = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture);
                    var qtyOut = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture);
                    // Exactly one direction per movement, and for the
                    // single-direction kinds it must be the kind's own.
                    var directionOk = (qtyIn > 0m) != (qtyOut > 0m)
                        && (originalKind switch
                        {
                            InvDocKind.StockIn or InvDocKind.OpeningStock => qtyIn > 0m,
                            InvDocKind.StockOut => qtyOut > 0m,
                            _ => true
                        });
                    if (!directionOk)
                        throw new AppError(ErrorCodes.StockDocumentNotReversible,
                            $"Stock document '{original.DocNo}' cannot be reversed: its stock movement history is inconsistent with its kind.",
                            original.DocNo);
                    movements.Add((
                        Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                        Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                        Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                        qtyIn, qtyOut,
                        Math.Abs(Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture)),
                        Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? string.Empty));
                }
            }

            // Movement history must cover every stockable line exactly
            // (per item, base units): a legacy document without
            // movements would strand stock while its compensating
            // document claims the reversal happened. Service /
            // non-stock lines never moved stock and expect none. A
            // CNT line's quantity is the COUNTED quantity (zero is a
            // real count), so it names the items that may carry
            // a delta movement rather than an expected movement qty.
            var expectedByItem = new Dictionary<long, decimal>();
            foreach (var line in original.Lines)
            {
                if (originalKind == InvDocKind.InventoryCount ? line.Qty < 0m : line.Qty <= 0m)
                    continue;
                var itemId = line.ItemId is > 0
                    ? line.ItemId.Value
                    : StkPost.ResolveItemId(connection, tx, company, line.ItemCode)
                      ?? throw new AppError(ErrorCodes.StockDocumentNotReversible,
                          $"Stock document '{original.DocNo}' cannot be reversed: item '{line.ItemCode}' does not exist in the current company.",
                          original.DocNo);
                if (!StkPost.TryGetStockableItem(connection, tx, company, itemId, line.ItemCode, out _))
                    continue;
                var equivalent = StkPost.ResolveUnitEquivalent(connection, tx, company, itemId, line.Unit);
                expectedByItem[itemId] =
                    expectedByItem.GetValueOrDefault(itemId) + line.Qty * equivalent;
            }
            if (movements.Any(m => !expectedByItem.ContainsKey(m.ItemId)))
                throw new AppError(ErrorCodes.StockDocumentNotReversible,
                    $"Stock document '{original.DocNo}' cannot be reversed: its stock movement history does not cover its stockable lines.",
                    original.DocNo);

            if (originalKind == InvDocKind.StockTransfer)
            {
                if (original.WarehouseId is not int sourceId
                    || original.TargetWarehouseId is not int targetId
                    || sourceId == targetId)
                    throw new AppError(ErrorCodes.StockDocumentNotReversible,
                        $"Stock transfer '{original.DocNo}' cannot be reversed: its source/destination warehouses are missing or identical.",
                        original.DocNo);
                foreach (var (itemId, expected) in expectedByItem)
                {
                    var outLegs = movements.Where(m =>
                        m.ItemId == itemId && m.Type == "TRANSFER_OUT").ToList();
                    var inLegs = movements.Where(m =>
                        m.ItemId == itemId && m.Type == "TRANSFER_IN").ToList();
                    // Both legs cover the line exactly, at the header
                    // warehouses, and the value that left the source
                    // is the value that entered the destination —
                    // anything else is not the transfer this document
                    // posted, and mirroring it would invent stock.
                    if (Math.Abs(outLegs.Sum(m => m.QtyOut) - expected) > 0.000001m
                        || Math.Abs(inLegs.Sum(m => m.QtyIn) - expected) > 0.000001m
                        || outLegs.Any(m => m.WarehouseId != sourceId || m.QtyIn > 0m)
                        || inLegs.Any(m => m.WarehouseId != targetId || m.QtyOut > 0m)
                        || Math.Abs(outLegs.Sum(m => m.Cost) - inLegs.Sum(m => m.Cost)) > 0.000001m)
                        throw new AppError(ErrorCodes.StockDocumentNotReversible,
                            $"Stock transfer '{original.DocNo}' cannot be reversed: its transfer legs do not cover its lines at the header warehouses.",
                            original.DocNo);
                }
            }
            else if (originalKind == InvDocKind.InventoryCount)
            {
                if (original.WarehouseId is not int countWarehouseId)
                    throw new AppError(ErrorCodes.StockDocumentNotReversible,
                        $"Inventory count '{original.DocNo}' cannot be reversed: its warehouse is missing.",
                        original.DocNo);
                // The count engine writes at most one delta movement
                // per item, at the count warehouse. A zero-delta
                // line legitimately has none.
                if (movements.Any(m => m.WarehouseId != countWarehouseId)
                    || movements.GroupBy(m => m.ItemId).Any(g => g.Count() > 1))
                    throw new AppError(ErrorCodes.StockDocumentNotReversible,
                        $"Inventory count '{original.DocNo}' cannot be reversed: its count movements are inconsistent with its lines and warehouse.",
                        original.DocNo);
            }
            else
            {
                foreach (var (itemId, expected) in expectedByItem)
                {
                    var moved = movements.Where(m => m.ItemId == itemId)
                        .Sum(m => isReceiptOriginal ? m.QtyIn : m.QtyOut);
                    if (Math.Abs(moved - expected) > 0.000001m)
                        throw new AppError(ErrorCodes.StockDocumentNotReversible,
                            $"Stock document '{original.DocNo}' cannot be reversed: its stock movement history does not cover its stockable lines.",
                            original.DocNo);
                }
            }

            // A TRN/CNT reversal moves stock through both of its
            // warehouses today; a warehouse deactivated since posting
            // blocks it (the posting engines refuse inactive
            // warehouses the same way).
            if (isDedicated)
            {
                foreach (var warehouseId in new[]
                         {
                             original.WarehouseId, original.TargetWarehouseId
                         }.Where(id => id is not null).Select(id => id!.Value).Distinct())
                {
                    if (Count($"""
                            SELECT COUNT(*) FROM warehouses
                            WHERE company_id=$company AND warehouse_id=$wh
                              AND {docNotDeleted} AND is_active = 1
                            """,
                            ("$company", company), ("$wh", warehouseId)) != 1)
                        throw new AppError(ErrorCodes.StockDocumentReversalBlocked,
                            $"Stock document '{original.DocNo}' cannot be reversed: warehouse {warehouseId.ToString(CultureInfo.InvariantCulture)} is unavailable or inactive.",
                            original.DocNo);
                }
            }

            var reversalDate = AppClock.Today;
            StkPost.EnsurePeriodOpenForStock(connection, tx, reversalDate);

            // Compensating document: same header context and lines,
            // posted, no paid amount (stock documents settle nothing),
            // pointing back at the original. A TRN reversal swaps
            // source/destination; a TRN/CNT reversal carries its own
            // engine document number in journal_doc_no, like the
            // original posting did.
            var reversalEngineDocNo = originalKind switch
            {
                InvDocKind.StockTransfer => string.Create(CultureInfo.InvariantCulture,
                    $"TRF-{reversalDate:yyyyMMdd}-{Guid.NewGuid():N}"),
                InvDocKind.InventoryCount => string.Create(CultureInfo.InvariantCulture,
                    $"CNT-{reversalDate:yyyyMMdd}-{Guid.NewGuid():N}"),
                _ => string.Empty
            };
            var reversal = new InvDoc
            {
                Kind = reversalKind,
                DocNo = AllocateDocNo(connection, tx, reversalKind),
                DocDate = reversalDate,
                PartyId = original.PartyId,
                PartyCode = original.PartyCode,
                PartyName = original.PartyName,
                WarehouseId = originalKind == InvDocKind.StockTransfer
                    ? original.TargetWarehouseId : original.WarehouseId,
                WarehouseName = originalKind == InvDocKind.StockTransfer
                    ? original.TargetWarehouseName : original.WarehouseName,
                TargetWarehouseId = originalKind == InvDocKind.StockTransfer
                    ? original.WarehouseId : original.TargetWarehouseId,
                TargetWarehouseName = originalKind == InvDocKind.StockTransfer
                    ? original.WarehouseName : original.TargetWarehouseName,
                JournalDocNo = reversalEngineDocNo,
                CurrencyCode = original.CurrencyCode,
                ExchangeRate = original.ExchangeRate,
                TaxCode = original.TaxCode,
                TaxProgramCode = original.TaxProgramCode,
                DefaultTaxRate = original.DefaultTaxRate,
                LinesDiscountAmount = original.LinesDiscountAmount,
                LinesExtraAmount = original.LinesExtraAmount,
                PaidAmount = 0m,
                PaymentMethod = original.PaymentMethod,
                Reference = original.Reference,
                BranchName = original.BranchName,
                SalesRepName = original.SalesRepName,
                CostCenter = original.CostCenter,
                PartyAccountName = original.PartyAccountName,
                GoodsAccountName = original.GoodsAccountName,
                OriginalDocId = original.DocId,
                OriginalDocKind = original.Kind,
                OriginalDocNo = original.DocNo,
                Notes = $"Automatic reversal of {original.DocNo} (ID {original.DocId}). Reason: {reason}",
                Lines = original.Lines.Select(line => new InvLine
                {
                    LineNo = line.LineNo,
                    ItemId = line.ItemId,
                    ItemCode = line.ItemCode,
                    Description = line.Description,
                    Unit = line.Unit,
                    Qty = line.Qty,
                    UnitPrice = line.UnitPrice,
                    DiscountPct = line.DiscountPct,
                    TaxCode = line.TaxCode,
                    TaxRate = line.TaxRate,
                    TaxCalculationMode = line.TaxCalculationMode,
                    WarehouseId = originalKind == InvDocKind.StockTransfer
                        ? original.TargetWarehouseId : line.WarehouseId,
                    WarehouseName = originalKind == InvDocKind.StockTransfer
                        ? original.TargetWarehouseName : line.WarehouseName,
                    Notes = line.Notes
                }).ToList()
            };

            var hasW6Header = PartyLedger.ColumnExists(connection, tx, provider, "purchase_documents", "return_reason_code");
            var hasW6Lines = PartyLedger.ColumnExists(connection, tx, provider, "purchase_document_lines", "return_condition");
            var hasLineNotes = PartyLedger.ColumnExists(connection, tx, provider, "purchase_document_lines", "notes");
            var hasTaxProgram = PartyLedger.ColumnExists(connection, tx, provider, "purchase_documents", "tax_program_code");

            long reversalId;
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                var w6Columns = hasW6Header
                    ? ", return_reason_code, return_source_kind, no_invoice, inspection_status, approval_status"
                    : string.Empty;
                var w6Values = hasW6Header
                    ? ", $rreason, $rsource, $noinv, $insp, $appr"
                    : string.Empty;
                var taxProgramColumns = hasTaxProgram ? ", tax_program_code" : string.Empty;
                var taxProgramValues = hasTaxProgram ? ", $tprog" : string.Empty;
                cmd.CommandText = $"""
                    INSERT INTO purchase_documents
                    (company_id, doc_kind, doc_no, doc_date, party_id, party_code, party_name, warehouse_id,
                     warehouse_name, currency_code, exchange_rate, subtotal, discount_amount, extra_amount,
                     tax_amount, grand_total, paid_amount, status, tax_code, tax_rate, notes,
                     payment_method, receipt_no, reference_no, supplier_credit_note_ref, branch_name, sales_rep_name, cost_center,
                     party_account_name, goods_account_name,
                     original_doc_id, original_doc_kind, original_doc_no, journal_doc_no,
                     target_warehouse_id, target_warehouse_name, valid_till,
                     created_by, posted_by, posted_at, is_deleted{w6Columns}{taxProgramColumns})
                    VALUES
                    ($company, $kind, $no, $date, $party, $pcode, $pname, $wh,
                     $whname, $cur, $fx, $sub, $disc, $extra,
                     $tax, $grand, $paid, 'Posted', $tcode, $trate, $notes,
                     $pay, $receipt, $ref, $cnref, $branch, $rep, $cc,
                     $pacc, $gacc,
                     $origId, $origKind, $origNo, $jrn,
                     $twh, $twhname, $validTill,
                     $user, $user, {(isPg ? "NOW()" : "datetime('now')")}, 0{w6Values}{taxProgramValues})
                    {(isPg ? "RETURNING doc_id" : "; SELECT last_insert_rowid();")};
                    """;
                BindHeader(cmd, reversal);
                // BindHeader stamps the session user; the reversal actor
                // of record is the caller-supplied userId.
                foreach (DbParameter parameter in cmd.Parameters)
                    if (parameter.ParameterName == "$user") parameter.Value = actor;
                if (hasW6Header) BindW6Header(cmd, reversal);
                reversalId = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            reversal.DocId = reversalId;

            foreach (var line in reversal.Lines)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    INSERT INTO purchase_document_lines
                    (doc_id, line_no, item_id, item_code, description, unit, qty, unit_price,
                     discount_pct, tax_code, tax_rate, tax_calculation_mode, line_subtotal, line_tax, line_total, warehouse_id, warehouse_name
                     {(hasW6Lines ? ", return_condition, return_reason_code" : string.Empty)}{(hasLineNotes ? ", notes" : string.Empty)})
                    VALUES
                    ($doc, $no, $mid, $mcode, $desc, $unit, $qty, $price,
                     $disc, $tcode, $trate, $taxMode, $sub, $ltax, $ltot, $wh, $whname
                     {(hasW6Lines ? ", $rcond, $rreason" : string.Empty)}{(hasLineNotes ? ", $notes" : string.Empty)});
                    """;
                if (hasW6Lines)
                {
                    Add(cmd, "$rcond", "Good");
                    Add(cmd, "$rreason", null);
                }
                if (hasLineNotes)
                    Add(cmd, "$notes", line.Notes);
                Add(cmd, "$doc", reversalId);
                Add(cmd, "$no", line.LineNo);
                Add(cmd, "$mid", line.ItemId);
                Add(cmd, "$mcode", line.ItemCode);
                Add(cmd, "$desc", line.Description);
                Add(cmd, "$unit", line.Unit);
                Add(cmd, "$qty", line.Qty);
                Add(cmd, "$price", line.UnitPrice);
                Add(cmd, "$disc", line.DiscountPct);
                Add(cmd, "$tcode", line.TaxCode ?? string.Empty);
                Add(cmd, "$trate", line.TaxRate);
                Add(cmd, "$taxMode", line.TaxCalculationMode);
                Add(cmd, "$sub", line.LineSubtotal);
                Add(cmd, "$ltax", line.LineTax);
                Add(cmd, "$ltot", line.LineTotal);
                Add(cmd, "$wh", line.WarehouseId ?? reversal.WarehouseId);
                Add(cmd, "$whname", string.IsNullOrWhiteSpace(line.WarehouseName) ? reversal.WarehouseName : line.WarehouseName);
                cmd.ExecuteNonQuery();
            }

            // Mirror each original movement at its exact cost, with its
            // own batch/serial allocations pinned explicitly. Issue
            // legs go first (for TRN: out of the destination before
            // back into the source), so downstream consumption of the
            // transferred/counted stock blocks before any receipt leg
            // lands — the transaction would roll back either way.
            foreach (var movement in movements.OrderBy(m => m.QtyIn > 0m ? 0 : 1))
            {
                var batchAllocs = new List<BatchAllocationRequest>();
                var serials = new List<SerialSelection>();
                if (PartyLedger.TableExists(connection, tx, provider, "stock_movement_allocations"))
                {
                    using var alloc = connection.CreateCommand();
                    alloc.Transaction = tx;
                    alloc.CommandText = """
                        SELECT b.batch_no, b.expiry_date, s.serial_no, a.qty,
                               a.batch_id, a.serial_id
                        FROM stock_movement_allocations a
                        LEFT JOIN stock_batches b ON b.batch_id = a.batch_id
                        LEFT JOIN stock_serials s ON s.serial_id = a.serial_id
                        WHERE a.stock_movement_id=$mid
                        ORDER BY a.allocation_id;
                        """;
                    Add(alloc, "$mid", movement.Id);
                    using var reader = alloc.ExecuteReader();
                    while (reader.Read())
                    {
                        var allocQty = Math.Abs(Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture));
                        if (!reader.IsDBNull(5))
                        {
                            if (!reader.IsDBNull(2))
                                serials.Add(new SerialSelection(
                                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture)!,
                                    reader.IsDBNull(0) ? null : Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)));
                        }
                        else if (!reader.IsDBNull(4) && !reader.IsDBNull(0))
                        {
                            batchAllocs.Add(new BatchAllocationRequest(
                                Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!,
                                allocQty,
                                reader.IsDBNull(1) ? null : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture)));
                        }
                    }
                }

                var mirrorType = originalKind switch
                {
                    InvDocKind.StockTransfer => movement.Type == "TRANSFER_IN"
                        ? "TRANSFER_OUT" : "TRANSFER_IN",
                    InvDocKind.InventoryCount => "COUNT_CLOSE",
                    _ => reversalCode
                };
                StockValuationEngine.Apply(connection, tx, provider,
                    new StockMovementRequest(
                        company, movement.WarehouseId, movement.ItemId,
                        reversalDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        mirrorType,
                        isDedicated ? reversalEngineDocNo : reversal.DocNo,
                        QtyIn: movement.QtyOut,
                        QtyOut: movement.QtyIn,
                        ReceiptCostAmount: movement.QtyOut > 0m ? movement.Cost : null,
                        Note: $"Reversal of {originalCode} {original.DocNo}: {reason}",
                        BatchAllocations: batchAllocs.Count > 0 ? batchAllocs : null,
                        Serials: serials.Count > 0 ? serials : null,
                        OriginalDocumentNo: originalEngineDocNo ?? original.DocNo,
                        // Removing expired stock by reversal must not be
                        // refused for the expiry the receipt recorded.
                        AllowExpiredBatchIssue: true,
                        PartyId: original.PartyId,
                        Actor: actor,
                        IssueCostAmount: movement.QtyIn > 0m ? movement.Cost : null));
            }

            // Legacy opening inventory posted before 2026-12-26
            // carried a journal voucher, so reversing such a
            // document reverses that voucher too: debit the opening
            // counterpart, credit each item's inventory account,
            // in this same transaction. A legacy opening document
            // posted before the voucher existed has no journal
            // number and nothing to reverse in the GL.
            if (originalKind == InvDocKind.OpeningStock
                && !string.IsNullOrWhiteSpace(original.JournalDocNo))
            {
                var companyGuid = ResolveCompanyGuid(connection, tx);
                var headerCounterpart = GlPosting.ResolveHeaderAccount(
                    connection, tx, provider, companyGuid, original.GoodsAccountName);
                var counterpart = headerCounterpart
                    ?? GlPosting.ResolveOpeningBalanceEquity(
                        connection, tx, provider, companyGuid);
                var glLines = new List<ShouTech.Domain.Entities.GlLineRequest>();
                var cc = string.IsNullOrWhiteSpace(original.CostCenter)
                    ? null : original.CostCenter.Trim();
                foreach (var line in original.Lines)
                {
                    var info = LoadItemGl(connection, tx, line, original.WarehouseId);
                    var amount = decimal.Round(line.LineSubtotal, 4,
                        MidpointRounding.AwayFromZero);
                    if (amount != 0m)
                        glLines.Add(new ShouTech.Domain.Entities.GlLineRequest(
                            CodeOr(info.AccInventory, GlAccounts.Inventory),
                            0m, amount, cc));
                }
                var total = glLines.Sum(l => l.Credit);
                if (total != 0m)
                {
                    glLines.Add(new ShouTech.Domain.Entities.GlLineRequest(
                        counterpart, total, 0m, cc));
                    var fxRate = original.ExchangeRate > 0m ? original.ExchangeRate : 1m;
                    var glResult = GlPosting.PostInTransaction(connection, tx, provider,
                        new ShouTech.Domain.Entities.GlDocumentRequest(
                            companyGuid,
                            DateOnly.FromDateTime(reversalDate),
                            $"EXT {reversal.DocNo} - reversal of OPN {original.DocNo}",
                            reversalCode,
                            reversalId.ToString(CultureInfo.InvariantCulture),
                            reversal.DocNo ?? reversalId.ToString(CultureInfo.InvariantCulture),
                            original.CurrencyCode,
                            fxRate,
                            glLines),
                        actor);
                    using var upd = connection.CreateCommand();
                    upd.Transaction = tx;
                    upd.CommandText =
                        "UPDATE purchase_documents SET journal_doc_no=$jrn WHERE doc_id=$id;";
                    Add(upd, "$jrn", glResult.DocumentNumber);
                    Add(upd, "$id", reversalId);
                    upd.ExecuteNonQuery();
                }
            }

            // The compensating TRN/CNT is a posted dedicated-engine
            // document in its own right: record the same durable
            // operation receipt an original posting records, so its
            // movements stay traceable (and a re-post attempt finds
            // the operation already completed).
            if (isDedicated
                && PartyLedger.TableExists(connection, tx, provider, "stock_posting_operations"))
            {
                using var op = connection.CreateCommand();
                op.Transaction = tx;
                op.CommandText = """
                    INSERT INTO stock_posting_operations
                        (company_id, operation_key, operation_type, document_no, movement_count, created_at)
                    VALUES ($company, $key, $type, $documentNo, $count, CURRENT_TIMESTAMP);
                    """;
                Add(op, "$company", company);
                Add(op, "$key",
                    $"INV:{reversalKind}:{reversalId.ToString(CultureInfo.InvariantCulture)}");
                Add(op, "$type",
                    reversalKind == InvDocKind.StockTransfer ? "StockTransfer" : "InventoryCount");
                Add(op, "$documentNo", reversalEngineDocNo);
                Add(op, "$count", movements.Count);
                op.ExecuteNonQuery();
            }

            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT INTO document_reversals
                    (reversal_id, company_id, original_doc_kind, original_doc_id, reversal_doc_kind,
                     reversal_doc_id, reason, actor, created_at, status)
                    VALUES ($rid, $company, $originalKind, $originalId, $reversalKind,
                            $reversalId, $reason, $actor, $createdAt, 'Completed');
                    """;
                Add(cmd, "$rid", Guid.NewGuid().ToString("N"));
                Add(cmd, "$company", company);
                Add(cmd, "$originalKind", originalKind.ToString());
                Add(cmd, "$originalId", originalDocId);
                Add(cmd, "$reversalKind", reversalKind.ToString());
                Add(cmd, "$reversalId", reversalId);
                Add(cmd, "$reason", reason);
                Add(cmd, "$actor", actor);
                Add(cmd, "$createdAt", AppClock.UtcNow.ToString("O", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }

            DocEvents.Write(connection, tx, provider,
                guidKey, "PURCHASE", originalCode, original.DocId, original.DocNo,
                DocEventTypes.Reversed, actor,
                $"Reversed by {reversalCode} {reversal.DocNo} (ID {reversalId}). Reason: {reason}");

            tx.Commit();
            return reversalId;
        }
        catch (AppError)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "Stock document reversal did not complete successfully. Verify the document and reversal history before retrying.", ex);
        }
    }

    private sealed record CreditNoteAllocation(
        string Id, long TargetDocId, string? TargetDocNo, string TargetCompany,
        decimal Amount, decimal Discount, decimal Fx, decimal? DocAmount,
        string SourceKind, string? Note, string? TargetStatus, bool TargetDeleted);

    /// <summary>Allocations whose SOURCE is the sales return's credit
    /// note party-ledger entry (auto-allocation to the origin invoice
    /// plus any later PayRecWin allocation), with their targets' state.</summary>
    private static List<CreditNoteAllocation> LoadCreditNoteAllocations(
        DbConnection connection, DbTransaction? tx, InvDoc original)
    {
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var result = new List<CreditNoteAllocation>();
        if (!PartyLedger.TableExists(connection, tx, provider, "payment_allocations")
            || !PartyLedger.TableExists(connection, tx, provider, "party_ledger"))
            return result;
        string Col(string name, string fallback) =>
            PartyLedger.ColumnExists(connection, tx, provider, "payment_allocations", name)
                ? $"a.{name}" : fallback;
        var documentCompany = PartyLedger.ColumnExists(
                connection, tx, provider, "payment_allocations", "document_company_id")
            ? "COALESCE(a.document_company_id, a.company_id)" : "a.company_id";
        var notDeleted = "d.is_deleted = 0";
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = $"""
            SELECT CAST(a.allocation_id AS TEXT), a.doc_id, a.doc_no, {documentCompany},
                   a.amount, {Col("discount_amount", "0")}, {Col("fx_amount", "0")},
                   {Col("doc_amount", "NULL")}, {Col("source_kind", "'PAYMENT'")}, a.note,
                   d.status, CASE WHEN d.doc_id IS NULL THEN 1
                                  WHEN {notDeleted} THEN 0 ELSE 1 END
            FROM payment_allocations a
            INNER JOIN party_ledger l ON l.ledger_id = a.payment_ledger_id
            LEFT JOIN sales_documents d
              ON d.doc_id = a.doc_id AND CAST(d.company_id AS TEXT) = {documentCompany}
            WHERE a.company_id = $company AND a.doc_table = 'SALES'
              AND l.company_id = $company AND l.doc_kind = 'SRT'
              AND l.doc_id = $orig AND l.credit > 0
            ORDER BY a.allocation_id;
            """;
        Add(cmd, "$company", Company);
        Add(cmd, "$orig", original.DocId);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result.Add(new CreditNoteAllocation(
                Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                reader.IsDBNull(2) ? null : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? Company,
                Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                reader.IsDBNull(7) ? null : Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture) ?? "PAYMENT",
                reader.IsDBNull(9) ? null : Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture),
                reader.IsDBNull(10) ? null : Convert.ToString(reader.GetValue(10), CultureInfo.InvariantCulture),
                Convert.ToInt32(reader.GetValue(11), CultureInfo.InvariantCulture) != 0));
        }
        return result;
    }

    private static void RequireTransferableCreditAllocations(
        InvDoc original, IReadOnlyList<CreditNoteAllocation> allocations)
    {
        var refund = Math.Min(Math.Max(original.PaidAmount, 0m), original.PostingTotal);
        var netCredit = original.PostingTotal - refund;
        var total = allocations.Sum(a => a.Amount);
        if (total > netCredit + 0.005m)
            throw new InvalidOperationException(
                $"Credit-note allocations ({total}) exceed the sales return's net credit ({netCredit}); reconcile the return's settlement before reversing it.");
        foreach (var allocation in allocations)
        {
            if (allocation.Discount != 0m || allocation.Fx != 0m
                || (allocation.DocAmount is decimal docAmount && docAmount != allocation.Amount)
                || !string.Equals(allocation.SourceKind, "PAYMENT", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    "A credit-note allocation carries a settlement discount, FX difference or non-payment source and cannot be transferred by sales-return reversal; unallocate it first.");
            if (allocation.TargetDeleted
                || !string.Equals(allocation.TargetStatus, "Posted", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Credit-note allocation target '{allocation.TargetDocNo}' is not a posted document; reconcile it before reversing the sales return.");
        }
    }

    /// <summary>
    /// Guards for reversing a posted sales return into a re-invoice
    /// (docs/REVERSAL_MATRIX.md). Runs before the reversal reservation
    /// so a refusal never locks the document. Only an invoice-sourced,
    /// good-condition, untracked-item return whose credit-note
    /// allocations are plain same-currency rows can be mirrored
    /// exactly by a re-invoice; every other shape is refused with the
    /// reason instead of being approximated.
    /// </summary>
    private static void ValidateSalesReturnReversal(InvDoc original)
    {
        if (original.NoInvoice
            || string.Equals(original.ReturnSourceKind, "NONE", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "A no-invoice sales return cannot be reversed into an invoice; there is no origin sale to restore.");
        if (string.Equals(original.ReturnSourceKind, "DLV", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "A delivery-sourced sales return cannot be reversed into an invoice; nothing was billed. Reverse the delivery note instead.");
        if (original.OriginalDocKind == InvDocKind.PosSale)
            throw new InvalidOperationException(
                "A POS sales return cannot be reversed from the invoice window; its tenders and session settlement must be corrected inside POS.");
        if (original.OriginalDocKind != InvDocKind.SalesInvoice || original.OriginalDocId is not > 0)
            throw new InvalidOperationException(
                "Only a sales return against a posted sales invoice can be reversed through this workflow.");
        foreach (var line in original.Lines)
        {
            if (!string.IsNullOrWhiteSpace(line.ReturnCondition)
                && !string.Equals(line.ReturnCondition, "Good", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Sales return line {line.LineNo} was received as '{line.ReturnCondition}', not into sellable stock, and cannot be reversed by re-issuing it.");
        }

        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        // A return generated by reversing an invoice unsettled that
        // invoice (paid_amount zeroed, allocations released) without
        // allocating its credit note to it; re-invoicing it here
        // would leave the origin invoice and the re-invoice both
        // open for the same sale. Issue a fresh invoice instead.
        if (PartyLedger.TableExists(connection, null, provider, "document_reversals"))
        {
            using var generated = connection.CreateCommand();
            generated.CommandText = """
                SELECT COUNT(*) FROM document_reversals
                WHERE company_id = $company AND reversal_doc_kind = 'SalesReturn'
                  AND reversal_doc_id = $id AND status = 'Completed';
                """;
            Add(generated, "$company", Company);
            Add(generated, "$id", original.DocId);
            if (Convert.ToInt64(generated.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) > 0)
                throw new InvalidOperationException(
                    "This sales return was generated by reversing its invoice and cannot itself be reversed; issue a new sales invoice instead.");
        }
        var notDeleted = provider == "PostgreSQL" ? "is_deleted = FALSE" : "is_deleted = 0";
        foreach (var line in original.Lines)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = $"""
                SELECT code FROM items
                WHERE company_id = $company AND {notDeleted}
                  AND is_stocked = {(provider == "PostgreSQL" ? "TRUE" : "1")}
                  AND is_service = {(provider == "PostgreSQL" ? "FALSE" : "0")}
                  AND (has_batch = {(provider == "PostgreSQL" ? "TRUE" : "1")}
                       OR has_lot = {(provider == "PostgreSQL" ? "TRUE" : "1")}
                       OR has_serial = {(provider == "PostgreSQL" ? "TRUE" : "1")})
                  AND (($id IS NOT NULL AND item_id = $id) OR code = $code)
                LIMIT 1;
                """;
            Add(cmd, "$company", Company);
            Add(cmd, "$id", line.ItemId is > 0 ? (object)line.ItemId.Value : DBNull.Value);
            Add(cmd, "$code", line.ItemCode ?? string.Empty);
            if (cmd.ExecuteScalar() is string tracked)
                throw new InvalidOperationException(
                    $"Item '{tracked}' is batch/lot/serial tracked; reversing its sales return needs batch/serial capture, which this workflow does not offer.");
        }
        var allocations = LoadCreditNoteAllocations(connection, null, original);
        RequireTransferableCreditAllocations(original, allocations);
        var refund = Math.Min(Math.Max(original.PaidAmount, 0m), original.PostingTotal);
        if (original.PostingTotal - refund - allocations.Sum(a => a.Amount) > 0.005m)
        {
            // The remainder must be allocatable to the re-invoice in
            // the finalize transaction; refuse now if its source
            // credit entry does not exist.
            if (original.PartyId is not long partyId)
                throw new InvalidOperationException(
                    "The sales return has no customer for its unallocated credit remainder.");
            using var find = connection.CreateCommand();
            find.CommandText = """
                SELECT COUNT(*) FROM party_ledger
                WHERE company_id = $company AND party_kind = 'C' AND party_id = $party
                  AND doc_kind = 'SRT' AND doc_id = $orig AND credit > 0;
                """;
            Add(find, "$company", Company);
            Add(find, "$party", partyId);
            Add(find, "$orig", original.DocId);
            if (Convert.ToInt64(find.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) == 0)
                throw new InvalidOperationException(
                    "The credit note ledger entry could not be found for its unallocated remainder.");
        }
    }

    /// <summary>
    /// Transfers every credit-note allocation sourced from the reversed
    /// sales return to the re-invoice, inside the finalize transaction:
    /// each target invoice reopens by the allocated amount, the
    /// credit note's still-unallocated remainder is allocated to the
    /// re-invoice, and the re-invoice's paid_amount rises by the whole
    /// net credit, so document open amounts return to their pre-return
    /// position. The allocation rows keep the credit note as their
    /// source (its ledger credit is thereby consumed exactly once) and
    /// are annotated with the transfer.
    /// </summary>
    private static void TransferCreditNoteAllocations(
        DbConnection connection, DbTransaction tx, InvDoc original, InvDoc reversal, string userId)
    {
        var allocations = LoadCreditNoteAllocations(connection, tx, original);
        RequireTransferableCreditAllocations(original, allocations);
        var refund = Math.Min(Math.Max(original.PaidAmount, 0m), original.PostingTotal);
        var remainder = original.PostingTotal - refund - allocations.Sum(a => a.Amount);
        if (allocations.Count == 0 && remainder <= 0.005m)
            return;
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var notDeleted = "is_deleted = 0";
        var hasDocumentCompany = PartyLedger.ColumnExists(
            connection, tx, provider, "payment_allocations", "document_company_id");

        string reversalCompany;
        using (var header = connection.CreateCommand())
        {
            header.Transaction = tx;
            header.CommandText = "SELECT CAST(company_id AS TEXT) FROM sales_documents WHERE doc_id = $id;";
            Add(header, "$id", reversal.DocId);
            reversalCompany = Convert.ToString(header.ExecuteScalar(), CultureInfo.InvariantCulture)
                ?? Company;
        }

        foreach (var allocation in allocations)
        {
            using (var reopen = connection.CreateCommand())
            {
                reopen.Transaction = tx;
                reopen.CommandText = $"""
                    UPDATE sales_documents
                    SET paid_amount = paid_amount - $amount
                    WHERE doc_id = $id AND CAST(company_id AS TEXT) = $documentCompany
                      AND status = 'Posted' AND {notDeleted}
                      AND paid_amount + 0.005 >= CAST($amount AS NUMERIC);
                    """;
                Add(reopen, "$amount", allocation.Amount);
                Add(reopen, "$id", allocation.TargetDocId);
                Add(reopen, "$documentCompany", allocation.TargetCompany);
                if (reopen.ExecuteNonQuery() != 1)
                    throw new InvalidOperationException(
                        $"Credit-note allocation target '{allocation.TargetDocNo}' changed while the sales return was being reversed.");
            }
            using var move = connection.CreateCommand();
            move.Transaction = tx;
            move.CommandText = hasDocumentCompany
                ? """
                  UPDATE payment_allocations
                  SET doc_id = $reversalId, doc_no = $reversalNo,
                      document_company_id = $documentCompany, note = $note
                  WHERE allocation_id = $id AND company_id = $company;
                  """
                : """
                  UPDATE payment_allocations
                  SET doc_id = $reversalId, doc_no = $reversalNo, note = $note
                  WHERE allocation_id = $id AND company_id = $company;
                  """;
            Add(move, "$reversalId", reversal.DocId);
            Add(move, "$reversalNo", reversal.DocNo);
            if (hasDocumentCompany)
                Add(move, "$documentCompany", reversalCompany);
            var note = string.IsNullOrWhiteSpace(allocation.Note)
                ? $"Credit note {original.DocNo} allocation transferred to re-invoice {reversal.DocNo} by sales-return reversal"
                : $"{allocation.Note} [transferred to re-invoice {reversal.DocNo} by sales-return reversal]";
            Add(move, "$note", note.Length > 500 ? note[..500] : note);
            Add(move, "$id", provider == "PostgreSQL"
                ? Guid.Parse(allocation.Id) : allocation.Id);
            Add(move, "$company", Company);
            if (move.ExecuteNonQuery() != 1)
                throw new InvalidOperationException(
                    "A credit-note allocation changed while the sales return was being reversed.");
        }

        if (remainder > 0.005m)
        {
            // The unallocated part of the credit was money owed back
            // to the customer; against the re-invoice it is exactly
            // the settlement that keeps aggregate open amount at its
            // pre-return figure.
            if (original.PartyId is not long partyId)
                throw new InvalidOperationException(
                    "The sales return has no customer for its unallocated credit remainder.");
            long creditLedgerId;
            using (var find = connection.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = """
                    SELECT ledger_id FROM party_ledger
                    WHERE company_id = $company AND party_kind = 'C' AND party_id = $party
                      AND doc_kind = 'SRT' AND doc_id = $orig AND credit > 0
                    ORDER BY ledger_id LIMIT 1;
                    """;
                Add(find, "$company", Company);
                Add(find, "$party", partyId);
                Add(find, "$orig", original.DocId);
                var value = find.ExecuteScalar();
                if (value is null or DBNull)
                    throw new InvalidOperationException(
                        "The credit note ledger entry could not be found for its unallocated remainder.");
                creditLedgerId = Convert.ToInt64(value, CultureInfo.InvariantCulture);
            }
            using var insert = connection.CreateCommand();
            insert.Transaction = tx;
            insert.CommandText = hasDocumentCompany
                ? """
                  INSERT INTO payment_allocations
                      (allocation_id, company_id, document_company_id, party_kind, party_id,
                       payment_ledger_id, doc_table, doc_id, doc_no, amount, allocated_by, note)
                  VALUES
                      ($id, $company, $documentCompany, 'C', $party,
                       $payment, 'SALES', $doc, $docNo, $amount, $user, $note);
                  """
                : """
                  INSERT INTO payment_allocations
                      (allocation_id, company_id, party_kind, party_id,
                       payment_ledger_id, doc_table, doc_id, doc_no, amount, allocated_by, note)
                  VALUES
                      ($id, $company, 'C', $party,
                       $payment, 'SALES', $doc, $docNo, $amount, $user, $note);
                  """;
            var allocationId = Guid.NewGuid();
            Add(insert, "$id", provider == "PostgreSQL" ? allocationId : allocationId.ToString("D"));
            Add(insert, "$company", Company);
            if (hasDocumentCompany)
                Add(insert, "$documentCompany", reversalCompany);
            Add(insert, "$party", partyId);
            Add(insert, "$payment", creditLedgerId);
            Add(insert, "$doc", reversal.DocId);
            Add(insert, "$docNo", reversal.DocNo);
            Add(insert, "$amount", remainder);
            Add(insert, "$user", string.IsNullOrWhiteSpace(userId) ? Environment.UserName : userId.Trim());
            Add(insert, "$note",
                $"Unallocated credit note {original.DocNo} remainder allocated to re-invoice {reversal.DocNo} by sales-return reversal");
            insert.ExecuteNonQuery();
        }

        using var settle = connection.CreateCommand();
        settle.Transaction = tx;
        settle.CommandText = $"""
            UPDATE sales_documents
            SET paid_amount = paid_amount + $amount
            WHERE doc_id = $id AND CAST(company_id AS TEXT) = $documentCompany
              AND status = 'Posted' AND {notDeleted};
            """;
        Add(settle, "$amount", allocations.Sum(a => a.Amount) + Math.Max(remainder, 0m));
        Add(settle, "$id", reversal.DocId);
        Add(settle, "$documentCompany", reversalCompany);
        if (settle.ExecuteNonQuery() != 1)
            throw new InvalidOperationException(
                "The re-invoice could not be settled by the transferred credit-note allocations.");
    }

    /// <summary>
    /// Step 5: makes a full reversal of a posted invoice symmetric with
    /// its settlement state, inside the caller's transaction:
    /// 1. Every settlement entry written AT the original's posting
    ///    (party_ledger rows with doc_kind RCV/PAY and doc_id = the
    ///    original — the shape only InvRepo.Post writes; cash-voucher
    ///    settlements carry doc_id NULL and installment collections use
    ///    INS, so neither can be mistaken for one) is MIRRORED with
    ///    debit/credit swapped, pointing at the reversal document. The
    ///    ledger stays append-only; the settlement's net effect becomes
    ///    zero, exactly as the GL mirror does for journal settlements.
    /// 2. Every payment_allocations row against the original is
    ///    deleted. Allocations of EXTERNAL payments (receipt/payment
    ///    vouchers) simply free that payment again — the voucher's own
    ///    ledger row stands, because the money really was received; the
    ///    party keeps the resulting credit balance, which is the
    ///    correct post-reversal position (a refund is owed / credit on
    ///    account). This is a FULL reversal (all lines, full quantity),
    ///    so no allocation against the original may survive it.
    /// 3. The original's paid_amount returns to 0 — its settled state is
    ///    exactly as if it had never been posted or paid.
    /// </summary>
    private static void UnsettleOriginalOnReversal(
        DbConnection connection, DbTransaction tx, InvDoc original, InvDoc reversal, string userId)
    {
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var headerTable = original.IsSalesSide ? "sales_documents" : "purchase_documents";
        // userId is part of the call contract (the reversal row itself
        // records the actor; allocation rows carry no per-row actor on
        // delete), kept explicit so future audit columns have it.

        if (original.PartyId is long partyId
            && PartyLedger.TableExists(connection, tx, provider, "party_ledger"))
        {
            var partyKind = original.IsSalesSide ? "C" : "S";
            var hasBase = PartyLedger.ColumnExists(connection, tx, provider, "party_ledger", "base_debit");
            var settlements = new List<(decimal Debit, decimal Credit, string Currency, decimal? BaseDebit, decimal? BaseCredit, decimal Rate)>();
            using (var find = connection.CreateCommand())
            {
                find.Transaction = tx;
                find.CommandText = $"""
                    SELECT debit, credit, currency_code{(hasBase ? ", base_debit, base_credit, exchange_rate" : string.Empty)}
                    FROM party_ledger
                    WHERE company_id=$company AND party_id=$pid AND doc_id=$orig
                      AND doc_kind IN ('RCV', 'PAY');
                    """;
                Add(find, "$company", Company);
                Add(find, "$pid", partyId);
                Add(find, "$orig", original.DocId);
                using var reader = find.ExecuteReader();
                while (reader.Read())
                {
                    settlements.Add((
                        Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture),
                        Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
                        reader.IsDBNull(2) ? original.CurrencyCode : reader.GetString(2),
                        hasBase && !reader.IsDBNull(3) ? Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture) : null,
                        hasBase && !reader.IsDBNull(4) ? Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture) : null,
                        hasBase && !reader.IsDBNull(5) ? Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture) : 0m));
                }
            }

            foreach (var (debit, credit, currency, baseDebit, baseCredit, rate) in settlements)
            {
                // Step 7: mirror swaps the STORED base amounts, so the
                // settlement nets to zero in base exactly (rate moves
                // since the original posting do not leak in).
                PartyLedger.WriteEntry(
                    connection, tx, provider,
                    Company, partyKind, partyId,
                    reversal.KindCode, reversal.DocId, reversal.DocNo,
                    AppClock.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    credit, debit, currency,
                    $"Reversal of settlement collected at posting for {original.DocNo}",
                    exchangeRate: rate,
                    baseDebit: baseCredit,
                    baseCredit: baseDebit);
            }
        }

        if (PartyLedger.TableExists(connection, tx, provider, "payment_allocations"))
        {
            var documentTable = original.IsSalesSide ? "SALES" : "PURCHASE";
            var hasDocumentCompany = PartyLedger.ColumnExists(
                connection, tx, provider, "payment_allocations", "document_company_id");
            var documentCompanyExpression = hasDocumentCompany
                ? "COALESCE(document_company_id, company_id)"
                : "company_id";
            var allocations = new List<(string Id, long PaymentLedgerId, string DocumentCompany,
                decimal Amount, string? AllocatedBy, string? Note)>();
            using (var load = connection.CreateCommand())
            {
                load.Transaction = tx;
                load.CommandText = $"""
                    SELECT allocation_id, payment_ledger_id, {documentCompanyExpression},
                           amount, allocated_by, note
                    FROM payment_allocations
                    WHERE company_id=$company AND doc_table=$table AND doc_id=$orig
                    ORDER BY allocation_id;
                    """;
                Add(load, "$company", Company);
                Add(load, "$table", documentTable);
                Add(load, "$orig", original.DocId);
                using var reader = load.ExecuteReader();
                while (reader.Read())
                {
                    allocations.Add((
                        Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                        Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? Company,
                        Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                        reader.IsDBNull(4) ? null : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture),
                        reader.IsDBNull(5) ? null : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture)));
                }
            }

            if (allocations.Count > 0)
            {
                if (!PartyLedger.TableExists(connection, tx, provider, "payment_allocation_reversal_audit"))
                    throw new InvalidOperationException(
                        "Payment-allocation reversal audit schema is missing. Apply the provider migrations before reversing this invoice.");

                // The audit must identify the actual posted journal of the
                // return document, not merely its document number or ID.
                var companyGuid = ResolveCompanyGuid(connection, tx);
                Guid reversalJournalId;
                using (var journal = connection.CreateCommand())
                {
                    journal.Transaction = tx;
                    journal.CommandText = """
                        SELECT journal_entry_id
                        FROM journal_entries
                        WHERE company_id=$companyGuid AND source_doc_type=$sourceType
                          AND source_doc_id=$sourceId AND status=1
                        ORDER BY posted_at DESC
                        LIMIT 1;
                        """;
                    Add(journal, "$companyGuid", DatabaseRuntime.IsPostgreSql()
                        ? companyGuid
                        : companyGuid.ToString("D", CultureInfo.InvariantCulture));
                    Add(journal, "$sourceType", reversal.KindCode);
                    Add(journal, "$sourceId", reversal.DocId.ToString(CultureInfo.InvariantCulture));
                    var journalValue = journal.ExecuteScalar();
                    if (journalValue is null or DBNull
                        || !Guid.TryParse(Convert.ToString(journalValue, CultureInfo.InvariantCulture), out reversalJournalId))
                        throw new InvalidOperationException(
                            "The posted return journal could not be found; payment allocations were not released.");
                }

                foreach (var allocation in allocations)
                {
                    using var audit = connection.CreateCommand();
                    audit.Transaction = tx;
                    audit.CommandText = """
                        INSERT INTO payment_allocation_reversal_audit
                            (audit_id, company_id, allocation_id, payment_ledger_id, doc_table, doc_id,
                             document_company_id, amount, allocated_by, note, released_by, reversal_journal_id)
                        VALUES
                            ($audit, $company, $allocation, $payment, $table, $doc,
                             $documentCompany, $amount, $allocatedBy, $note, $releasedBy, $reversalJournal);
                        """;
                    var auditId = Guid.NewGuid();
                    Add(audit, "$audit", DatabaseRuntime.IsPostgreSql() ? auditId : auditId.ToString("D"));
                    Add(audit, "$company", Company);
                    Add(audit, "$allocation", DatabaseRuntime.IsPostgreSql()
                        ? Guid.Parse(allocation.Id)
                        : allocation.Id);
                    Add(audit, "$payment", allocation.PaymentLedgerId);
                    Add(audit, "$table", documentTable);
                    Add(audit, "$doc", original.DocId);
                    Add(audit, "$documentCompany", allocation.DocumentCompany);
                    Add(audit, "$amount", allocation.Amount);
                    Add(audit, "$allocatedBy", (object?)allocation.AllocatedBy ?? DBNull.Value);
                    Add(audit, "$note", (object?)allocation.Note ?? DBNull.Value);
                    Add(audit, "$releasedBy", userId);
                    Add(audit, "$reversalJournal", DatabaseRuntime.IsPostgreSql()
                        ? reversalJournalId
                        : reversalJournalId.ToString("D"));
                    audit.ExecuteNonQuery();
                }

                using var del = connection.CreateCommand();
                del.Transaction = tx;
                del.CommandText = """
                    DELETE FROM payment_allocations
                    WHERE company_id=$company AND doc_table=$table AND doc_id=$orig;
                    """;
                Add(del, "$company", Company);
                Add(del, "$table", documentTable);
                Add(del, "$orig", original.DocId);
                del.ExecuteNonQuery();
            }
        }

        // A sales return's paid_amount is the cash refund handed back,
        // not a settled amount: zeroing it would rewrite the return's
        // own history (and its net-credit arithmetic). The re-invoice
        // already mirrors the refund as its collected amount.
        if (original.Kind == InvDocKind.SalesReturn)
            return;
        using (var upd = connection.CreateCommand())
        {
            upd.Transaction = tx;
            upd.CommandText = $"""
                UPDATE {headerTable} SET paid_amount=0
                WHERE doc_id=$id AND company_id=$company AND is_deleted=0;
                """;
            Add(upd, "$id", original.DocId);
            Add(upd, "$company", Company);
            upd.ExecuteNonQuery();
        }
    }

    /// <summary>SQL clause excluding sales returns that have themselves
    /// been reversed (Completed document_reversals row): a reversed SRT
    /// stays Posted for report netting, but it no longer consumes
    /// returnable quantity or refundable paid amount. Callers must bind
    /// $company and $guid. Empty when the reversal schema is absent.</summary>
    private static string NotReversedSalesReturn(
        DbConnection connection, DbTransaction? tx, string headerAlias)
    {
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.TableExists(connection, tx, provider, "document_reversals"))
            return string.Empty;
        return $"""
            AND NOT EXISTS (
                SELECT 1 FROM document_reversals dr
                WHERE dr.company_id IN ($company, $guid)
                  AND dr.original_doc_kind = 'SalesReturn'
                  AND dr.original_doc_id = {headerAlias}.doc_id
                  AND dr.status = 'Completed')
            """;
    }

    public static bool HasCompletedReversal(long originalDocId, InvDocKind originalKind)
    {
        EnsureReversalSchema();
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs)) return false;
        using var connection = Open(cs);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(1) FROM document_reversals
            WHERE company_id=$company AND original_doc_kind=$kind
              AND original_doc_id=$id AND status='Completed';
            """;
        Add(cmd, "$company", Company);
        Add(cmd, "$kind", originalKind.ToString());
        Add(cmd, "$id", originalDocId);
        return Convert.ToInt32(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) > 0;
    }

    private static void EnsureReversalSchema()
    {
        var cs = DatabaseRuntime.GetConnectionString();
        if (string.IsNullOrWhiteSpace(cs))
            throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = DatabaseRuntime.IsPostgreSql()
            ? "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = current_schema() AND table_name = 'document_reversals';"
            : "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'document_reversals';";
        if (Convert.ToInt32(cmd.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) != 1)
            throw new InvalidOperationException("Reversal schema is missing. Apply the provider migrations under dba/mig.");
    }

    // ------------------------------------------------------------------
    // Step 3 GL mapping (J-2). Account codes are the canonical chart
    // codes of the seeded templates (GlAccounts); a item's acc_*
    // columns override the revenue / purchases / COGS / inventory legs
    // when they hold a code. Tax is split to the VAT accounts ONLY when
    // the company configured them postable (the seeded templates carry
    // 1205/2205 as non-postable groups); otherwise tax stays inside the
    // revenue / purchase leg so the entry still balances on the totals
    // the document layer produced. Full table: docs/FIX_PHASE_STEP1.md.
    // ------------------------------------------------------------------

    private sealed record ItemGlInfo(
        string? AccSales, string? AccSalesReturn, string? AccCogs,
        string? AccPurchase, string? AccPurchaseReturn, string? AccInventory,
        string? TaxAccount, bool Stockable, decimal AvgCost, long? ItemId = null);

    private static Guid ResolveCompanyGuid(DbConnection connection, DbTransaction tx)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT company_id FROM companies WHERE company_code=$company;";
        Add(cmd, "$company", Company);
        var value = cmd.ExecuteScalar();
        if (value is null or DBNull || !Guid.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out var guid) || guid == Guid.Empty)
            throw new InvalidOperationException($"Company '{Company}' could not be resolved for GL posting.");
        return guid;
    }

    private static ItemGlInfo LoadItemGl(DbConnection connection, DbTransaction tx, InvLine line, int? docWarehouseId)
    {
        var itemId = line.ItemId;
        if ((itemId is null or 0) && !string.IsNullOrWhiteSpace(line.ItemCode))
        {
            using var find = connection.CreateCommand();
            find.Transaction = tx;
            find.CommandText = "SELECT item_id FROM items WHERE company_id=$c AND code=$code AND is_deleted=0 LIMIT 1;";
            if (DatabaseRuntime.IsPostgreSql())
                find.CommandText = "SELECT item_id FROM items WHERE company_id=$c AND code=$code AND is_deleted=FALSE LIMIT 1;";
            Add(find, "$c", Company);
            Add(find, "$code", line.ItemCode.Trim());
            var found = find.ExecuteScalar();
            itemId = found is null or DBNull ? null : Convert.ToInt64(found, CultureInfo.InvariantCulture);
        }
        if (itemId is null or 0)
            return new ItemGlInfo(null, null, null, null, null, null, null, false, 0m, null);

        string? accSales = null, accSalesReturn = null, accCogs = null, accPurchase = null,
            accPurchaseReturn = null, accInventory = null, taxAccount = null;
        var stockable = false;
        decimal avgCost = 0m;
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT acc_sales, acc_sales_return, acc_cogs, acc_purchase, acc_purchase_return,
                       acc_inventory, tax_account, is_stocked, is_service, item_type, avg_cost, cost
                FROM items WHERE company_id=$c AND item_id=$m AND is_deleted=0;
                """;
            if (DatabaseRuntime.IsPostgreSql())
                cmd.CommandText = """
                    SELECT acc_sales, acc_sales_return, acc_cogs, acc_purchase, acc_purchase_return,
                           acc_inventory, tax_account, is_stocked, is_service, item_type, avg_cost, cost
                    FROM items WHERE company_id=$c AND item_id=$m AND is_deleted=FALSE;
                    """;
            Add(cmd, "$c", Company);
            Add(cmd, "$m", itemId.Value);
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                string? Text(int i) => reader.IsDBNull(i) ? null : Convert.ToString(reader.GetValue(i), CultureInfo.InvariantCulture);
                accSales = Text(0); accSalesReturn = Text(1); accCogs = Text(2);
                accPurchase = Text(3); accPurchaseReturn = Text(4); accInventory = Text(5);
                taxAccount = Text(6);
                var itemType = Text(9);
                stockable = ItemStockRule.IsStockable(
                    Convert.ToBoolean(reader.GetValue(7), CultureInfo.InvariantCulture),
                    Convert.ToBoolean(reader.GetValue(8), CultureInfo.InvariantCulture),
                    itemType);
                avgCost = reader.IsDBNull(10) ? 0m : Convert.ToDecimal(reader.GetValue(10), CultureInfo.InvariantCulture);
                if (avgCost == 0 && !reader.IsDBNull(11))
                    avgCost = Convert.ToDecimal(reader.GetValue(11), CultureInfo.InvariantCulture);
            }
        }

        // Prefer the live balance average for the line's warehouse (the
        // stock layer's current cost figure — Step 6 owns costing method
        // unification); fall back to the item card average above.
        var warehouseId = line.WarehouseId ?? docWarehouseId;
        if (warehouseId is not null && itemId is not null)
        {
            using var bal = connection.CreateCommand();
            bal.Transaction = tx;
            bal.CommandText = "SELECT average_cost FROM item_stock_balances WHERE company_id=$c AND warehouse_id=$w AND item_id=$m AND is_deleted=0 LIMIT 1;";
            if (DatabaseRuntime.IsPostgreSql())
                bal.CommandText = "SELECT average_cost FROM item_stock_balances WHERE company_id=$c AND warehouse_id=$w AND item_id=$m AND is_deleted=FALSE LIMIT 1;";
            Add(bal, "$c", Company);
            Add(bal, "$w", warehouseId.Value);
            Add(bal, "$m", itemId.Value);
            var value = bal.ExecuteScalar();
            if (value is not null and not DBNull)
            {
                var balanceAvg = Convert.ToDecimal(value, CultureInfo.InvariantCulture);
                if (balanceAvg > 0) avgCost = balanceAvg;
            }
        }
        return new ItemGlInfo(accSales, accSalesReturn, accCogs, accPurchase, accPurchaseReturn, accInventory, taxAccount, stockable, avgCost, itemId);
    }

    private static string CodeOr(string? configured, string fallback)
        => string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();

    private static bool IsGeneratedFullReversal(DbConnection connection, DbTransaction tx, InvDoc document)
    {
        if (document.DocId <= 0 || document.OriginalDocId is not > 0)
            return false;

        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.TableExists(connection, tx, provider, "document_reversals"))
            return false;

        using var command = connection.CreateCommand();
        command.Transaction = tx;
        command.CommandText = """
            SELECT COUNT(*)
            FROM document_reversals
            WHERE company_id = $company
              AND reversal_doc_kind = $kind
              AND reversal_doc_id = $document
            """;
        Add(command, "$company", Company);
        Add(command, "$kind", document.Kind.ToString());
        Add(command, "$document", document.DocId);
        return Convert.ToInt32(command.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) == 1;
    }

    /// <summary>
    /// Per-line NON-recoverable input tax for a manual purchase, using
    /// the same tax-rule resolution BuildGlLines applies to the GL
    /// split (chosen tax program, else the company's tax country;
    /// a line with no tax code, or no configured system, is
    /// recoverable by default). Stock is posted BEFORE the GL legs
    /// are built, so the receipt cost needs this split up front:
    /// non-recoverable tax capitalizes into stock value exactly as
    /// it capitalizes into the Inventory GL debit, while recoverable
    /// tax stays an Input VAT asset in both.
    /// </summary>
    private static decimal[] NonRecoverableTaxByLine(
        DbConnection connection, DbTransaction tx, InvDoc doc)
    {
        var result = new decimal[doc.Lines.Count];
        if (!doc.Lines.Any(line => line.LineTax != 0m))
            return result;

        string taxCountry;
        using (var taxSettings = connection.CreateCommand())
        {
            taxSettings.Transaction = tx;
            taxSettings.CommandText = "SELECT country_code FROM company_tax_settings WHERE company_code=$company AND tax_enabled = " +
                (DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1") + " LIMIT 1;";
            Add(taxSettings, "$company", Company);
            taxCountry = Convert.ToString(taxSettings.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        if (string.IsNullOrWhiteSpace(taxCountry) && string.IsNullOrWhiteSpace(doc.TaxProgramCode))
            return result;

        foreach (var group in doc.Lines
                     .Select((line, index) => (line, index))
                     .Where(x => x.line.LineTax != 0m && !string.IsNullOrWhiteSpace(x.line.TaxCode))
                     .GroupBy(x => x.line.TaxCode!, StringComparer.OrdinalIgnoreCase))
        {
            var activeValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
            var dateExpression = DatabaseRuntime.IsPostgreSql()
                ? "CAST($documentDate AS date)" : "$documentDate";
            using var rule = connection.CreateCommand();
            rule.Transaction = tx;
            rule.CommandText = $"""
                SELECT is_recoverable
                FROM company_tax_rules
                WHERE company_code=$company
                  AND (($program = '' AND country_code=$country)
                       OR ($program <> '' AND UPPER(COALESCE(program_code, 'DEFAULT')) = $program))
                  AND tax_code=$taxCode AND is_active={activeValue}
                  AND effective_from <= {dateExpression}
                  AND (effective_to IS NULL OR effective_to >= {dateExpression})
                ORDER BY effective_from DESC
                LIMIT 1;
                """;
            Add(rule, "$company", Company);
            Add(rule, "$country", taxCountry);
            Add(rule, "$program", (doc.TaxProgramCode ?? string.Empty).Trim().ToUpperInvariant());
            Add(rule, "$taxCode", group.Key);
            Add(rule, "$documentDate", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            var value = rule.ExecuteScalar();
            var recoverable = value is null or DBNull
                || (value is bool flag
                    ? flag
                    : Convert.ToInt32(value, CultureInfo.InvariantCulture) == 1);
            if (!recoverable)
                foreach (var (line, index) in group)
                    result[index] += line.LineTax;
        }
        return result;
    }

    private static List<ShouTech.Domain.Entities.GlLineRequest> BuildGlLines(DbConnection connection, DbTransaction tx, InvDoc doc, decimal effectiveRate = 1m,
        ShouTech.Infrastructure.WithholdingTax.Outcome? withholding = null,
        (decimal Amount, string? Account, string? Code, decimal Rate, decimal Base) reversalWithholding = default,
        (decimal ReceiptBase, decimal InvoiceBase) unwoundChain = default)
    {
        var lines = new List<ShouTech.Domain.Entities.GlLineRequest>();
        if (doc.Kind is InvDocKind.Quotation or InvDocKind.StockTransfer or InvDocKind.InventoryCount)
            return lines; // no GL for these kinds (see Step 3 doc)

        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        var cc = string.IsNullOrWhiteSpace(doc.CostCenter) ? null : doc.CostCenter.Trim();
        // Step 5: every GL amount derives from the STORED totals, exactly
        // like party_ledger and the credit guard — one figure everywhere.
        var grand = doc.PostingTotal;
        var tax = doc.PostingTaxAmount;

        var infos = doc.Lines.Select(l => LoadItemGl(connection, tx, l, doc.WarehouseId)).ToList();

        // Tax is split by legal treatment. Output tax is always a liability;
        // recoverable input tax is an asset; non-recoverable input tax remains
        // part of the purchase/stock cost instead of being posted as a receivable.
        var isSalesDocument = doc.Kind.IsSales() || doc.Kind == InvDocKind.PosSale;
        // The chosen tax system governs the GL split: rule account,
        // then program account, then the generic VAT account. A
        // item card's tax_account never overrides the system.
        var taxAccountCode = isSalesDocument ? GlAccounts.OutputVat : GlAccounts.InputVat;
        var companyGuid = ResolveCompanyGuid(connection, tx);
        var taxAccountGroups = new List<(string Account, decimal Amount)>();
        var nonRecoverableTaxByLine = new decimal[doc.Lines.Count];
        var canSplitTax = tax > 0m && doc.Kind != InvDocKind.OpeningStock;
        var taxCountry = string.Empty;
        decimal taxAmountRequiringAccount = 0m;
        if (canSplitTax)
        {
            using var taxSettings = connection.CreateCommand();
            taxSettings.Transaction = tx;
            taxSettings.CommandText = "SELECT country_code FROM company_tax_settings WHERE company_code=$company AND tax_enabled = " +
                (DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1") + " LIMIT 1;";
            InvRepo.Add(taxSettings, "$company", Company);
            taxCountry = Convert.ToString(taxSettings.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;

            var hasTaxLineGroups = doc.Lines.Any(line => line.LineTax != 0m);
            foreach (var group in doc.Lines.Where(line => line.LineTax != 0m)
                         .GroupBy(line => line.TaxCode ?? string.Empty, StringComparer.OrdinalIgnoreCase))
            {
                var account = taxAccountCode;
                var recoverable = true;
                if (!string.IsNullOrWhiteSpace(group.Key) &&
                    (!string.IsNullOrWhiteSpace(taxCountry) || !string.IsNullOrWhiteSpace(doc.TaxProgramCode)))
                {
                    using var rule = connection.CreateCommand();
                    rule.Transaction = tx;
                    var activeValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
                    var dateExpression = DatabaseRuntime.IsPostgreSql()
                        ? "CAST($documentDate AS date)" : "$documentDate";
                    var accountColumn = isSalesDocument ? "output_account_code" : "input_account_code";
                    rule.CommandText = $"""
                        SELECT COALESCE({accountColumn}, ''), is_recoverable,
                               COALESCE((SELECT CASE WHEN $isSales = {activeValue}
                                                     THEN COALESCE(p.liability_account_code, '')
                                                     ELSE COALESCE(p.recoverable_account_code, '') END
                                         FROM tax_programs p
                                         WHERE p.company_code = company_tax_rules.company_code
                                           AND p.program_code = COALESCE(company_tax_rules.program_code, 'DEFAULT')), '')
                        FROM company_tax_rules
                        WHERE company_code=$company
                          AND (($program = '' AND country_code=$country)
                               OR ($program <> '' AND UPPER(COALESCE(program_code, 'DEFAULT')) = $program))
                          AND tax_code=$taxCode AND is_active={activeValue}
                          AND effective_from <= {dateExpression}
                          AND (effective_to IS NULL OR effective_to >= {dateExpression})
                        ORDER BY effective_from DESC
                        LIMIT 1;
                        """;
                    InvRepo.Add(rule, "$company", Company);
                    InvRepo.Add(rule, "$country", taxCountry);
                    InvRepo.Add(rule, "$program", (doc.TaxProgramCode ?? string.Empty).Trim().ToUpperInvariant());
                    InvRepo.Add(rule, "$taxCode", group.Key);
                    InvRepo.Add(rule, "$isSales", isSalesDocument);
                    InvRepo.Add(rule, "$documentDate", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    using var ruleReader = rule.ExecuteReader();
                    if (ruleReader.Read())
                    {
                        var configuredAccount = Convert.ToString(ruleReader.GetValue(0), CultureInfo.InvariantCulture);
                        recoverable = isSalesDocument || (ruleReader.GetValue(1) is bool flag
                            ? flag
                            : Convert.ToInt32(ruleReader.GetValue(1), CultureInfo.InvariantCulture) == 1);
                        if (!string.IsNullOrWhiteSpace(configuredAccount))
                            account = configuredAccount.Trim();
                        else
                        {
                            var programAccount = Convert.ToString(ruleReader.GetValue(2), CultureInfo.InvariantCulture);
                            if (!string.IsNullOrWhiteSpace(programAccount))
                                account = programAccount.Trim();
                        }
                    }
                }

                var groupAmount = group.Sum(line => line.LineTax);
                if (!isSalesDocument && !recoverable)
                {
                    foreach (var line in group)
                    {
                        var lineIndex = doc.Lines.IndexOf(line);
                        if (lineIndex >= 0)
                            nonRecoverableTaxByLine[lineIndex] += line.LineTax;
                    }
                    continue;
                }

                taxAmountRequiringAccount += groupAmount;
                if (GlPosting.TryResolveAccount(connection, tx, provider, companyGuid, account) is null)
                {
                    canSplitTax = false;
                    taxAccountGroups.Clear();
                    break;
                }
                taxAccountGroups.Add((account, groupAmount));
            }

            if (!hasTaxLineGroups)
            {
                taxAmountRequiringAccount = tax;
                canSplitTax = GlPosting.TryResolveAccount(connection, tx, provider, companyGuid, taxAccountCode) is not null;
                if (canSplitTax) taxAccountGroups.Add((taxAccountCode, tax));
            }
            else if (canSplitTax)
            {
                var allocatedTax = taxAccountGroups.Sum(group => group.Amount) + nonRecoverableTaxByLine.Sum();
                var residual = tax - allocatedTax;
                if (residual != 0m)
                {
                    if (taxAccountGroups.Count > 0)
                    {
                        var last = taxAccountGroups[^1];
                        taxAccountGroups[^1] = (last.Account, last.Amount + residual);
                    }
                    else if (nonRecoverableTaxByLine.Length > 0)
                    {
                        nonRecoverableTaxByLine[^1] += residual;
                    }
                }
            }
        }
        var splitTax = canSplitTax && taxAccountGroups.Count > 0;
        if (taxAmountRequiringAccount > 0m && !splitTax)
            throw new InvalidOperationException(
                "The enabled tax system has no valid posting account for recoverable/output tax. Configure the tax account in the chart of accounts before posting.");
        var taxLeg = splitTax ? taxAccountGroups.Sum(group => group.Amount) : 0m;

        // Per-line revenue / purchase / returns leg amounts, adjusted so
        // their sum is EXACTLY (stored grand − tax leg). Before Step 5
        // the legs were the raw line subtotals (+ tax when unsplit), so
        // any header discount/extra made the entry unbalanced against
        // the control leg (which carries the grand total) and GlPosting
        // rejected it with ACC-5001. The header adjustment
        // (− discount + extra, plus any stored-vs-lines residue) is a
        // revenue/purchase adjustment in accounting terms: it is
        // allocated across the lines in proportion to |line subtotal|,
        // with the rounding residue on the largest line, so per-item
        // account overrides (acc_sales / acc_purchase / …) still carry
        // their share and the aggregated entry balances on the stored
        // total to the last 0.0001.
        var leg = new decimal[doc.Lines.Count];
        {
            var bases = doc.Lines
                .Select((line, index) => decimal.Round(
                    line.LineSubtotal + (isSalesDocument || doc.Kind == InvDocKind.OpeningStock ? 0m :
                        (splitTax ? nonRecoverableTaxByLine[index] : line.LineTax)),
                    4, MidpointRounding.AwayFromZero))
                .ToArray();
            var adjustment = (grand - taxLeg) - bases.Sum();
            if (adjustment != 0m && bases.Length > 0)
            {
                var weights = doc.Lines.Select(l => Math.Abs(l.LineSubtotal)).ToArray();
                var weightSum = weights.Sum();
                decimal allocated = 0m;
                var largest = 0;
                for (var i = 0; i < bases.Length; i++)
                {
                    if (weights[i] > weights[largest]) largest = i;
                    var share = weightSum == 0m
                        ? (i == 0 ? adjustment : 0m)
                        : decimal.Round(adjustment * weights[i] / weightSum, 4, MidpointRounding.AwayFromZero);
                    leg[i] = share;
                    allocated += share;
                }
                leg[largest] += adjustment - allocated;
            }
            for (var i = 0; i < bases.Length; i++)
                leg[i] += bases[i];
        }

        void Add(string code, decimal debit, decimal credit, string? costCenter = null)
        {
            if (debit == 0 && credit == 0) return;
            lines.Add(new ShouTech.Domain.Entities.GlLineRequest(code, debit, credit, costCenter));
        }

        // COGS from the valuation engine (Step 6): StkPost applied this
        // document's stock effects earlier in THIS transaction, so the
        // movements' cost_amount IS the COGS — valued per item
        // cost_method, in base units, at the moment of posting. (Before
        // Step 6 this read the balance average_cost before posting and
        // multiplied the raw line quantity, understating cost for
        // non-base units and disagreeing with FIFO stock entirely.)
        // The pre-posting average remains only as a defensive fallback
        // for a stockable line the engine wrote no movement for.
        void AddCogs(bool reverse)
        {
            var moveType = doc.Kind switch
            {
                InvDocKind.SalesReturn => "SRT",
                InvDocKind.PosSale => "POS",
                _ => "SAL"
            };
            var byItem = new Dictionary<long, decimal>();
            using (var mc = connection.CreateCommand())
            {
                mc.Transaction = tx;
                mc.CommandText = DatabaseRuntime.IsPostgreSql()
                    ? "SELECT item_id, COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id=$c AND document_no=$doc AND movement_type=$t AND is_deleted=FALSE GROUP BY item_id;"
                    : "SELECT item_id, COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id=$c AND document_no=$doc AND movement_type=$t AND is_deleted=0 GROUP BY item_id;";
                // NB: the static Add(DbCommand, ...) helper is shadowed
                // by BuildGlLines' local Add(string, ...) GL helper.
                foreach (var (name, value) in new (string, object)[]
                         { ("$c", Company), ("$doc", doc.DocNo ?? string.Empty), ("$t", moveType) })
                {
                    var param = mc.CreateParameter();
                    param.ParameterName = name;
                    param.Value = value;
                    mc.Parameters.Add(param);
                }
                using var mr = mc.ExecuteReader();
                while (mr.Read())
                {
                    var mat = Convert.ToInt64(mr.GetValue(0), CultureInfo.InvariantCulture);
                    byItem[mat] = Convert.ToDecimal(mr.GetValue(1), CultureInfo.InvariantCulture);
                }
            }

            // Step 7: the engine's cost_amount is denominated in
            // BASE currency (stock values are base-currency, Step 6),
            // while GlLineRequest amounts are TRANSACTION currency —
            // GlPosting converts every line back to base at the
            // document's effective rate. Dividing the base cost by
            // the rate here makes the COGS leg's base amount land
            // EXACTLY on the engine's cost (rate 1 documents are
            // unchanged), instead of inflating COGS by the rate.
            void EmitCost(ItemGlInfo info, decimal cost)
            {
                if (cost <= 0) return;
                if (effectiveRate != 1m)
                {
                    // Retain precision in this bridge conversion. GlPosting
                    // converts the line back to base currency at 4dp; a
                    // 4dp intermediate can create a one-unit rounding loss
                    // (for example 80 / 3.75 * 3.75 = 79.9999).
                    cost = decimal.Round(cost / effectiveRate, 8, MidpointRounding.AwayFromZero);
                    if (cost <= 0) return;
                }
                var cogs = CodeOr(info.AccCogs, GlAccounts.Cogs);
                var inventory = CodeOr(info.AccInventory, GlAccounts.Inventory);
                if (reverse) { Add(inventory, cost, 0); Add(cogs, 0, cost); }
                else { Add(cogs, cost, 0); Add(inventory, 0, cost); }
            }

            // Every item's grouped movement cost is consumed
            // EXACTLY ONCE across the document's lines for that
            // item, for sales / POS exactly as for sales returns.
            // The grouped SUM above already contains every duplicate
            // line's movement (and any split across warehouses, e.g. a
            // quarantine draw or a quarantine-routed return), so
            // emitting it per line — the old native SAL/POS path —
            // multiplied COGS by the number of duplicate lines. The
            // total is shared across the item's eligible lines by
            // BASE quantity (line qty x unit equivalent, the quantity
            // StkPost actually moved), rounding residue on the last
            // line, so the shares sum to the movement cost exactly.
            // W6 condition routing (migration 100): a DAMAGED return
            // line wrote no movement and posts NO cost leg — the
            // original sale's COGS stands as the write-off loss.
            decimal BaseQty(int index)
                => doc.Lines[index].Qty * (infos[index].ItemId is long itemId
                    ? StkPost.ResolveUnitEquivalent(
                        connection, tx, Company, itemId, doc.Lines[index].Unit)
                    : 1m);

            var eligibleByItem = doc.Lines
                .Select((line, index) => (line, index))
                .Where(x => infos[x.index].Stockable && x.line.Qty != 0
                    && infos[x.index].ItemId is not null
                    && !(reverse && x.line.ReturnCondition == "Damaged"))
                .GroupBy(x => infos[x.index].ItemId!.Value);
            foreach (var group in eligibleByItem)
            {
                var members = group.Select(x => x.index).ToList();
                if (!byItem.TryGetValue(group.Key, out var moved))
                {
                    // No movement for this item at all (legacy
                    // rows): the average-cost fallback, on the BASE
                    // quantity the line represents — avg cost is per
                    // base unit, so the raw line qty understated cost
                    // for non-base units.
                    foreach (var index in members)
                        if (infos[index].AvgCost > 0)
                            EmitCost(infos[index], decimal.Round(
                                BaseQty(index) * infos[index].AvgCost,
                                4, MidpointRounding.AwayFromZero));
                    continue;
                }
                // Issue movements carry a negative cost_amount, return
                // receipts a positive one; the GL leg is the magnitude.
                var totalCost = reverse ? moved : -moved;
                var weights = members.Select(index => Math.Abs(BaseQty(index))).ToList();
                var totalWeight = weights.Sum();
                var allocated = 0m;
                for (var k = 0; k < members.Count; k++)
                {
                    var share = k == members.Count - 1
                        ? totalCost - allocated
                        : totalWeight == 0m
                            ? 0m
                            : decimal.Round(totalCost * weights[k] / totalWeight,
                                4, MidpointRounding.AwayFromZero);
                    allocated += share;
                    EmitCost(infos[members[k]], share);
                }
            }
        }

        // Header accounts (owner header spec 2026-12-01): the account
        // and goods-account fields are honored when they resolve to a
        // real chart account. The settlement leg uses the header
        // account for cash/bank documents; the goods legs use the
        // header goods account as the fallback behind each item's
        // own account. Unresolved legacy free text keeps the previous
        // constant behavior, so old documents post exactly as before.
        var usesHeaderSettlement = doc.PaymentMethod == InvPaymentMethod.Cash ||
            doc.PaymentMethod == InvPaymentMethod.Checks ||
            doc.PaymentMethod == InvPaymentMethod.Bank;
        var headerSettleAccount = usesHeaderSettlement
            ? GlPosting.ResolveHeaderAccount(connection, tx, provider, companyGuid, doc.PartyAccountName)
            : null;
        var headerGoodsAccount = GlPosting.ResolveHeaderAccount(
            connection, tx, provider, companyGuid, doc.GoodsAccountName);
        // Cash and bank documents carry a chart account in this field;
        // credit documents carry the selected party ledger account.
        if (doc.Kind != InvDocKind.OpeningStock && usesHeaderSettlement && doc.PaymentAllocations.Count == 0 &&
            !string.IsNullOrWhiteSpace(doc.PartyAccountName) && headerSettleAccount is null)
            throw new InvalidOperationException($"The party account '{doc.PartyAccountName.Trim()}' does not match exactly one postable chart account.");
        // Legacy compatibility only: older opening inventory
        // drafts may still carry the former default caption. New
        // opening inventory documents leave this optional field blank,
        // and their posting policy never creates a journal voucher.
        var openingLegacyDefault = doc.Kind == InvDocKind.OpeningStock &&
            (string.IsNullOrWhiteSpace(doc.GoodsAccountName)
                || string.Equals(doc.GoodsAccountName.Trim(), "Opening Inventory Account",
                    StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(doc.GoodsAccountName) && headerGoodsAccount is null
            && !openingLegacyDefault)
            throw new InvalidOperationException($"The goods account '{doc.GoodsAccountName.Trim()}' does not match exactly one postable chart account.");

        // Stage 2: the unpaid remainder of a sales invoice / return
        // rides on the customer's own settlement account when their card
        // configures one (parties.gl_account_code), else the 1201
        // control account; a configured but non-postable account refuses
        // with SAL-7031. POS tender legs keep the control account (the
        // tender record's own GL fallback), so POS is untouched here.
        var customerAccount = doc.Kind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn
            ? GlPosting.ResolveCustomerAccount(connection, tx, provider, companyGuid, Company, doc.PartyId, doc.PartyCode)
            : GlAccounts.Receivable;
        var supplierAccount = doc.Kind is InvDocKind.PurchaseInvoice or InvDocKind.PurchaseReturn
            ? GlPosting.ResolveSupplierAccount(connection, tx, provider, companyGuid, Company, doc.PartyId, doc.PartyCode)
            : GlAccounts.Payable;

        // Settlement account for any amount paid at the document: cash
        // box for Cash, bank for Bank/legacy cheque/Card; a credit document is never
        // paid at posting, so its paid portion is 0 and this is unused.
        // A POS document's single paid leg settles through its
        // terminal's configured cash/bank account when stamped
        // (canonical Cash 131 / Bank 132 fallback), like its tender
        // legs; non-POS documents never carry those stamps.
        var settleAccount = doc.PaymentMethod switch
        {
            InvPaymentMethod.Checks or InvPaymentMethod.Bank => headerSettleAccount ?? doc.PosBankAccountCode ?? GlAccounts.Bank,
            InvPaymentMethod.Card => doc.PosBankAccountCode ?? GlAccounts.Bank,
            _ => headerSettleAccount ?? doc.PosCashAccountCode ?? GlAccounts.Cash
        };

        // Manual purchase legs follow the chain receipt's split
        // (OrdDcR): a STOCKABLE line (is_stocked, not a service, not
        // typed Service — LoadItemGl's Stockable) debits Inventory
        // (the item's acc_inventory, else 1203), because the same
        // posting raises stock and a later sale credits Inventory
        // through COGS; debiting Purchases 402 instead left Inventory
        // GL permanently short of stock value. Only service /
        // non-stock lines expense to Purchases (or, on a normal
        // return, credit Purchase Returns; a generated full reversal
        // mirrors the original Purchases account). The return branch
        // credits the same account the invoice debited, so invoice +
        // return net to zero per account.
        string PurchaseLegAccount(int index, bool mirrorOriginal)
            => infos[index].Stockable
                ? CodeOr(infos[index].AccInventory, GlAccounts.Inventory)
                : mirrorOriginal
                    ? CodeOr(infos[index].AccPurchase, headerGoodsAccount ?? GlAccounts.Purchases)
                    : CodeOr(infos[index].AccPurchaseReturn, headerGoodsAccount ?? GlAccounts.PurchaseReturns);

        switch (doc.Kind)
        {
            case InvDocKind.SalesInvoice:
            case InvDocKind.PosSale:
            {
                var paid = Math.Min(Math.Max(doc.PaidAmount, 0m), grand);
                if (doc.Kind == InvDocKind.SalesInvoice && paid > 0m && doc.PaymentAllocations.Count == 0 &&
                    (doc.PaymentMethod == InvPaymentMethod.Cash || doc.PaymentMethod == InvPaymentMethod.Checks ||
                     doc.PaymentMethod == InvPaymentMethod.Bank) &&
                    headerSettleAccount is null)
                    throw new InvalidOperationException("Select a valid cash or bank account from the chart of accounts before posting the paid amount.");
                if (doc.Kind == InvDocKind.SalesInvoice && doc.PaymentAllocations.Count > 0)
                {
                    // Payment-method split (migration 189): each
                    // collected method debits its cashbox/bank NET of
                    // commission, the commission debits its expense
                    // account, and only the CREDIT remainder rides on
                    // the customer's account — the POS tender shape,
                    // on the invoice's own settlement accounts.
                    var collectedGross = 0m;
                    foreach (var alloc in doc.PaymentAllocations.Where(a => !a.IsCredit))
                    {
                        Add(alloc.GlAccountCode ?? GlAccounts.Bank, alloc.Amount - alloc.CommissionAmount, 0);
                        if (alloc.CommissionAmount > 0 && alloc.CommissionAccountCode is not null)
                            Add(alloc.CommissionAccountCode, alloc.CommissionAmount, 0);
                        collectedGross += alloc.Amount;
                    }
                    Add(customerAccount, grand - collectedGross, 0);
                }
                else if (doc.Kind == InvDocKind.PosSale && doc.PosTenderLegs is { } tenderLegs)
                {
                    // Method tenders (migration 136): each collected
                    // tender settles through its payment method's GL
                    // account NET of commission, the commission debits
                    // the method's commission account, redeemed points
                    // debit Sales Discounts 305, and only the
                    // on-account remainder rides on Receivable.
                    var collectedGross = 0m;
                    foreach (var tenderLeg in tenderLegs.Where(l => l.TenderType != PosTenderTypes.OnAccount))
                    {
                        Add(tenderLeg.AccountCode, tenderLeg.Amount - tenderLeg.CommissionAmount, 0);
                        if (tenderLeg.CommissionAmount > 0 && tenderLeg.CommissionAccountCode is not null)
                            Add(tenderLeg.CommissionAccountCode, tenderLeg.CommissionAmount, 0);
                        collectedGross += tenderLeg.Amount;
                    }
                    Add(GlAccounts.Receivable, grand - collectedGross, 0);
                }
                else if (doc.Kind == InvDocKind.PosSale
                    && doc.PosCashApplied is decimal splitCash && doc.PosCardApplied is decimal splitCard)
                {
                    // Split tender (Build POS 066): the collected part
                    // settles through the terminal's configured cash
                    // account for the cash tender and its bank account
                    // for the card tender (canonical Cash 131 / Bank
                    // 132 only when the terminal configures none);
                    // only the on-account remainder rides on
                    // Receivable — the same total the single-tender
                    // leg below carries, split honestly.
                    var cashLeg = Math.Min(Math.Max(splitCash, 0m), grand);
                    var cardLeg = Math.Min(Math.Max(splitCard, 0m), grand - cashLeg);
                    Add(doc.PosCashAccountCode ?? GlAccounts.Cash, cashLeg, 0);
                    Add(doc.PosBankAccountCode ?? GlAccounts.Bank, cardLeg, 0);
                    Add(GlAccounts.Receivable, grand - cashLeg - cardLeg, 0);
                }
                else if (doc.Kind == InvDocKind.PosSale || paid > 0)
                {
                    Add(settleAccount, paid, 0);
                    Add(doc.Kind == InvDocKind.PosSale ? GlAccounts.Receivable : customerAccount, grand - paid, 0);
                }
                else Add(customerAccount, grand, 0);
                for (var i = 0; i < doc.Lines.Count; i++)
                    Add(CodeOr(infos[i].AccSales, headerGoodsAccount ?? GlAccounts.SalesRevenue), 0, leg[i], cc);
                if (splitTax) foreach (var taxGroup in taxAccountGroups) Add(taxGroup.Account, 0, taxGroup.Amount);
                AddCogs(reverse: false);
                break;
            }
            case InvDocKind.SalesReturn:
            {
                if (string.Equals(doc.ReturnSourceKind, "DLV", StringComparison.OrdinalIgnoreCase))
                {
                    // W6 delivery-sourced return: the goods came back
                    // from a posted delivery that was never invoiced,
                    // so there is NO revenue / tax / receivable effect
                    // to reverse — the only GL is the relief of Stock
                    // Delivered But Not Billed: Dr Inventory / Cr 1215
                    // at the ORIGINAL DELIVERY cost, read from this
                    // return's own stock movements (StkPost re-entered
                    // the goods at the delivery's issue rate, so the
                    // movement cost IS that cost; damaged lines wrote
                    // no movement and relieve nothing — their 1215
                    // share stays parked until disposition, exactly
                    // like their COGS treatment). Charts without a
                    // postable 1215 fall back to Inventory (1203), the
                    // B4 delivery pattern; when the fallback makes both
                    // legs the same account the entry is a wash that
                    // keeps the audit trail uniform. Per-item
                    // inventory overrides (acc_inventory) still win for
                    // the debit leg, aggregated by account.
                    var deliveredAccount = GlPosting.TryResolveAccount(connection, tx, provider, companyGuid,
                        GlAccounts.StockDeliveredNotBilled) is not null
                            ? GlAccounts.StockDeliveredNotBilled
                            : GlAccounts.Inventory;
                    var reliefByAccount = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
                    using (var mc = connection.CreateCommand())
                    {
                        mc.Transaction = tx;
                        mc.CommandText = DatabaseRuntime.IsPostgreSql()
                            ? "SELECT item_id, COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id=$c AND document_no=$doc AND movement_type='SRT' AND is_deleted=FALSE GROUP BY item_id;"
                            : "SELECT item_id, COALESCE(SUM(cost_amount), 0) FROM item_stock_movements WHERE company_id=$c AND document_no=$doc AND movement_type='SRT' AND is_deleted=0 GROUP BY item_id;";
                        foreach (var (name, value) in new (string, object)[]
                                 { ("$c", Company), ("$doc", doc.DocNo ?? string.Empty) })
                        {
                            var p = mc.CreateParameter();
                            p.ParameterName = name;
                            p.Value = value;
                            mc.Parameters.Add(p);
                        }
                        using var mr = mc.ExecuteReader();
                        while (mr.Read())
                        {
                            var mat = Convert.ToInt64(mr.GetValue(0), CultureInfo.InvariantCulture);
                            var amount = Convert.ToDecimal(mr.GetValue(1), CultureInfo.InvariantCulture);
                            if (amount <= 0) continue;
                            var info = infos.FirstOrDefault(x => x.ItemId == mat);
                            var inventoryAccount = CodeOr(info?.AccInventory, GlAccounts.Inventory);
                            reliefByAccount[inventoryAccount] = reliefByAccount.GetValueOrDefault(inventoryAccount) + amount;
                        }
                    }
                    var reliefTotal = 0m;
                    foreach (var (account, amount) in reliefByAccount)
                    {
                        var amountTxn = effectiveRate != 1m
                            ? decimal.Round(amount / effectiveRate, 8, MidpointRounding.AwayFromZero)
                            : amount;
                        Add(account, amountTxn, 0);
                        reliefTotal += amountTxn;
                    }
                    Add(deliveredAccount, 0, reliefTotal);
                    break;
                }
                // A generated full reversal must mirror the original revenue
                // account exactly. A customer-initiated commercial return
                // remains classified in the contra-revenue account.
                var mirrorsOriginalSales = IsGeneratedFullReversal(connection, tx, doc)
                    && doc.OriginalDocKind is InvDocKind.SalesInvoice or InvDocKind.PosSale;
                for (var i = 0; i < doc.Lines.Count; i++)
                {
                    var revenueAccount = mirrorsOriginalSales
                        ? CodeOr(infos[i].AccSales, GlAccounts.SalesRevenue)
                        : CodeOr(infos[i].AccSalesReturn, headerGoodsAccount ?? GlAccounts.SalesReturns);
                    Add(revenueAccount, leg[i], 0, cc);
                }
                if (splitTax) foreach (var taxGroup in taxAccountGroups) Add(taxGroup.Account, taxGroup.Amount, 0);
                // Step 5 reversal symmetry: a return of a document that was
                // collected at posting mirrors its settlement leg too —
                // credit the settlement account for the paid part and only
                // the unpaid remainder to Receivable — so invoice + return
                // net to zero on EVERY account, cash/bank included.
                var paid = Math.Min(Math.Max(doc.PaidAmount, 0m), grand);
                // POS returns carry their own tender legs (method
                // accounts / cash-card split below) and need no
                // header settlement account; only a plain collected
                // return settling through the header does.
                if (paid > 0m && doc.PaymentAllocations.Count == 0 &&
                    (doc.PaymentMethod == InvPaymentMethod.Cash || doc.PaymentMethod == InvPaymentMethod.Checks ||
                     doc.PaymentMethod == InvPaymentMethod.Bank) &&
                    headerSettleAccount is null &&
                    doc.PosTenderLegs is null &&
                    !(doc.PosCashApplied is decimal && doc.PosCardApplied is decimal))
                    throw new InvalidOperationException("Select a valid cash or bank account from the chart of accounts before posting the refund.");
                if (doc.PaymentAllocations.Count > 0)
                {
                    // Payment-method refund (migration 189): money
                    // goes back through the same method accounts it
                    // came in — settlement credited net of the
                    // commission reversal, commission expense credited
                    // back, CREDIT remainder off the customer account.
                    var refundedGross = 0m;
                    foreach (var alloc in doc.PaymentAllocations.Where(a => !a.IsCredit))
                    {
                        Add(alloc.GlAccountCode ?? GlAccounts.Bank, 0, alloc.Amount - alloc.CommissionAmount);
                        if (alloc.CommissionAmount > 0 && alloc.CommissionAccountCode is not null)
                            Add(alloc.CommissionAccountCode, 0, alloc.CommissionAmount);
                        refundedGross += alloc.Amount;
                    }
                    Add(customerAccount, 0, grand - refundedGross);
                }
                else if (doc.PosTenderLegs is { } refundLegs)
                {
                    // Method refund (migration 136): money goes back
                    // through the same method accounts it came in —
                    // settlement credited net of the commission
                    // reversal, the commission expense credited back,
                    // restored points credit Sales Discounts 305, and
                    // the on-account part off Receivable.
                    var refundedGross = 0m;
                    foreach (var refundLeg in refundLegs.Where(l => l.TenderType != PosTenderTypes.OnAccount))
                    {
                        Add(refundLeg.AccountCode, 0, refundLeg.Amount - refundLeg.CommissionAmount);
                        if (refundLeg.CommissionAmount > 0 && refundLeg.CommissionAccountCode is not null)
                            Add(refundLeg.CommissionAccountCode, 0, refundLeg.CommissionAmount);
                        refundedGross += refundLeg.Amount;
                    }
                    Add(GlAccounts.Receivable, 0, grand - refundedGross);
                }
                else if (doc.PosCashApplied is decimal refundCash && doc.PosCardApplied is decimal refundCard)
                {
                    // POS return split refund (Build POS 066): money
                    // goes back out through the same accounts it came
                    // in — cash refunds credit the terminal's cash
                    // account, card refunds its bank account (canonical
                    // Cash 131 / Bank 132 fallback), the on-account
                    // part off Receivable.
                    var cashLeg = Math.Min(Math.Max(refundCash, 0m), grand);
                    var cardLeg = Math.Min(Math.Max(refundCard, 0m), grand - cashLeg);
                    Add(doc.PosCashAccountCode ?? GlAccounts.Cash, 0, cashLeg);
                    Add(doc.PosBankAccountCode ?? GlAccounts.Bank, 0, cardLeg);
                    Add(GlAccounts.Receivable, 0, grand - cashLeg - cardLeg);
                }
                else
                {
                    Add(settleAccount, 0, paid);
                    Add(customerAccount, 0, grand - paid);
                }
                AddCogs(reverse: true);
                break;
            }
            case InvDocKind.PurchaseInvoice:
            {
                for (var i = 0; i < doc.Lines.Count; i++)
                    Add(PurchaseLegAccount(i, mirrorOriginal: true), leg[i], 0, cc);
                if (splitTax) foreach (var taxGroup in taxAccountGroups) Add(taxGroup.Account, taxGroup.Amount, 0);
                var paid = Math.Min(Math.Max(doc.PaidAmount, 0m), grand);
                if (doc.PaymentAllocations.Count > 0)
                {
                    // Payment-method split (migration 189), paying
                    // side: the bank/cashbox is credited the amount
                    // PLUS its commission (the supplier receives the
                    // gross, the fee is our expense), and only the
                    // CREDIT remainder rides on Payable.
                    var paidGross = 0m;
                    foreach (var alloc in doc.PaymentAllocations.Where(a => !a.IsCredit))
                    {
                        Add(alloc.GlAccountCode ?? GlAccounts.Bank, 0, alloc.Amount + alloc.CommissionAmount);
                        if (alloc.CommissionAmount > 0 && alloc.CommissionAccountCode is not null)
                            Add(alloc.CommissionAccountCode, alloc.CommissionAmount, 0);
                        paidGross += alloc.Amount;
                    }
                    Add(supplierAccount, 0, grand - paidGross);
                }
                else
                {
                    Add(settleAccount, 0, paid);
                    Add(supplierAccount, 0, grand - paid);
                }
                // Withholding (W1): AP was credited GROSS above; the
                // deduction leg moves the withheld part out of AP into
                // the withholding payable account, so the AP balance is
                // NET while the gross credit stays visible in the entry.
                if (withholding is { Amount: > 0m } wht && wht.AccountCode is not null)
                {
                    Add(supplierAccount, wht.Amount, 0);
                    Add(wht.AccountCode, 0, wht.Amount);
                }
                break;
            }
            case InvDocKind.PurchaseReturn:
            {
                // Mirror of the purchase settlement leg (Step 5, as
                // SalesReturn above): the paid part comes back through
                // the settlement account, the unpaid part off Payable.
                var paid = Math.Min(Math.Max(doc.PaidAmount, 0m), grand);
                if (doc.PaymentAllocations.Count > 0)
                {
                    // Payment-method refund (migration 189): the
                    // supplier's money comes back through the same
                    // method accounts GROSS plus the commission
                    // reversal credited back to its expense account —
                    // the exact mirror of the purchase leg above
                    // (bank credited amount + commission there), so a
                    // generated reversal nets every method leg to
                    // zero; the CREDIT remainder comes off Payable.
                    var refundedGross = 0m;
                    foreach (var alloc in doc.PaymentAllocations.Where(a => !a.IsCredit))
                    {
                        Add(alloc.GlAccountCode ?? GlAccounts.Bank, alloc.Amount + alloc.CommissionAmount, 0);
                        if (alloc.CommissionAmount > 0 && alloc.CommissionAccountCode is not null)
                            Add(alloc.CommissionAccountCode, 0, alloc.CommissionAmount);
                        refundedGross += alloc.Amount;
                    }
                    Add(supplierAccount, grand - refundedGross, 0);
                }
                else
                {
                    Add(supplierAccount, grand - paid, 0);
                    Add(settleAccount, paid, 0);
                }
                // A generated full reversal mirrors the original purchase
                // account. A normal supplier return remains classified in
                // the purchase-return contra account. Stockable lines
                // credit Inventory either way (PurchaseLegAccount).
                var mirrorsOriginalPurchase = IsGeneratedFullReversal(connection, tx, doc)
                    && doc.OriginalDocKind == InvDocKind.PurchaseInvoice;
                for (var i = 0; i < doc.Lines.Count; i++)
                {
                    var purchaseAccount = PurchaseLegAccount(i, mirrorsOriginalPurchase);
                    Add(purchaseAccount, 0, leg[i], cc);
                }
                // I4 GRNI mirror: when this return unwound mig-078
                // matches, the original chain invoice had cleared the
                // GRNI accrual at receipt value with the difference in
                // PPV. Mirror that clearing for the unwound portion —
                // reclass it out of the purchase credits above into
                // Cr GRNI (receipt base) and Cr/Dr PPV (invoice base −
                // receipt base) — so the accrual revives by exactly the
                // unwound receipt base: the period-end GRNI
                // reconciliation (match-ledger received-not-invoiced vs
                // GL 2203) stays exact across the return, and a later
                // re-invoice clears the accrual instead of
                // double-clearing it. Match base amounts are
                // base-currency; the /rate bridge matches AddCogs.
                if (unwoundChain.ReceiptBase != 0m || unwoundChain.InvoiceBase != 0m)
                {
                    var invoiceTxn = effectiveRate == 1m ? unwoundChain.InvoiceBase
                        : decimal.Round(unwoundChain.InvoiceBase / effectiveRate, 8, MidpointRounding.AwayFromZero);
                    var receiptTxn = effectiveRate == 1m ? unwoundChain.ReceiptBase
                        : decimal.Round(unwoundChain.ReceiptBase / effectiveRate, 8, MidpointRounding.AwayFromZero);
                    var legTotal = leg.Sum();
                    if (legTotal != 0m && invoiceTxn != 0m)
                    {
                        decimal allocatedBack = 0m;
                        for (var i = 0; i < doc.Lines.Count; i++)
                        {
                            var purchaseAccount = PurchaseLegAccount(i, mirrorsOriginalPurchase);
                            var share = i == doc.Lines.Count - 1
                                ? invoiceTxn - allocatedBack
                                : decimal.Round(invoiceTxn * leg[i] / legTotal, 4, MidpointRounding.AwayFromZero);
                            allocatedBack += share;
                            Add(purchaseAccount, share, 0, cc);
                        }
                    }
                    Add(GlAccounts.GoodsReceivedNotInvoiced, 0, receiptTxn, cc);
                    var varianceTxn = invoiceTxn - receiptTxn;
                    if (varianceTxn > 0m) Add(GlAccounts.PurchasePriceVariance, 0, varianceTxn, cc);
                    else if (varianceTxn < 0m) Add(GlAccounts.PurchasePriceVariance, -varianceTxn, 0, cc);
                }
                if (splitTax) foreach (var taxGroup in taxAccountGroups) Add(taxGroup.Account, 0, taxGroup.Amount);
                // Withholding mirror (W1): a return reversing a withheld
                // invoice debits the withholding payable back and credits
                // AP for the withheld part, exactly mirroring the
                // original deduction leg (the Dr AP grand above already
                // carries the gross, so AP nets to zero with the
                // original's net balance).
                if (reversalWithholding.Amount > 0m && reversalWithholding.Account is not null)
                {
                    Add(reversalWithholding.Account, reversalWithholding.Amount, 0);
                    Add(supplierAccount, 0, reversalWithholding.Amount);
                }
                break;
            }
            // OpeningStock has NO case here on purpose (Man
            // 2026-12-26): opening goods are a stock document at
            // cost; inventory has no account of its own in the
            // opening journal, where the inventory balance already
            // sits among every account balance. A voucher here
            // would double-count it. InvPostingPolicy withholds
            // the GL effect, so this builder is never called.
            // StockIn / StockOut have NO case here on purpose: the
            // owner rule (2026-11-24) makes them inventory-only, and
            // InvPostingPolicy already withholds the GL effect, so this
            // builder is never called for them.
        }
        return lines;
    }


    /// <summary>
    /// Writes an immutable, line-level tax snapshot for a posted document.
    /// The snapshot is transactionally coupled to the GL posting and records
    /// the exact effective rule used at the document date.
    /// </summary>
    private static void WriteTaxTransactions(
        DbConnection connection, DbTransaction tx, InvDoc doc,
        string journalNo, string userId, decimal exchangeRate)
    {
        var enabledValue = DatabaseRuntime.IsPostgreSql() ? "TRUE" : "1";
        string countryCode;
        using (var settings = connection.CreateCommand())
        {
            settings.Transaction = tx;
            settings.CommandText = $"""
                SELECT country_code
                FROM company_tax_settings
                WHERE company_code = $company AND tax_enabled = {enabledValue}
                LIMIT 1;
                """;
            Add(settings, "$company", Company);
            countryCode = Convert.ToString(settings.ExecuteScalar(), CultureInfo.InvariantCulture) ?? string.Empty;
        }

        if (string.IsNullOrWhiteSpace(countryCode))
        {
            if (doc.PostingTaxAmount != 0m || doc.Lines.Any(line => line.TaxRate != 0m))
                throw new InvalidOperationException(
                    "Tax is present on this document, but the company's tax system is not enabled. Enable the correct tax system or remove tax before posting.");
            return;
        }

        var isSalesTax = doc.Kind.IsSales() || doc.Kind == InvDocKind.PosSale;
        var direction = isSalesTax ? "OUTPUT" : "INPUT";
        var isReturn = doc.Kind is InvDocKind.SalesReturn or InvDocKind.PurchaseReturn;
        decimal registeredTax = 0m;

        foreach (var line in doc.Lines)
        {
            if (string.IsNullOrWhiteSpace(line.TaxCode))
            {
                if (line.TaxRate != 0m || line.LineTax != 0m)
                    throw new InvalidOperationException(
                        $"Invoice line {line.LineNo} has a tax rate but no tax code. Select a valid tax system code before posting.");
                continue;
            }

            string taxType;
            string treatment;
            string accountCode;
            string programAccountCode;
            bool recoverable;
            decimal approvedRate;
            string dataStatus;
            string programCode;
            string ruleCountry;
            using (var rule = connection.CreateCommand())
            {
                rule.Transaction = tx;
                var documentDateExpression = DatabaseRuntime.IsPostgreSql()
                    ? "CAST($documentDate AS date)" : "$documentDate";
                rule.CommandText = $"""
                    SELECT tax_type, tax_treatment, rate, is_recoverable,
                           CASE WHEN $direction = 'OUTPUT' THEN COALESCE(output_account_code, '')
                                ELSE COALESCE(input_account_code, '') END,
                           COALESCE(data_status, 'USER_CONFIGURED'),
                           COALESCE(program_code, 'DEFAULT'),
                           COALESCE(country_code, $country),
                           COALESCE((SELECT CASE WHEN $direction = 'OUTPUT'
                                                  THEN COALESCE(p.liability_account_code, '')
                                                  ELSE COALESCE(p.recoverable_account_code, '') END
                                     FROM tax_programs p
                                     WHERE p.company_code = company_tax_rules.company_code
                                       AND p.program_code = COALESCE(company_tax_rules.program_code, 'DEFAULT')), '')
                    FROM company_tax_rules
                    WHERE company_code = $company
                      AND (($program = '' AND country_code = $country)
                           OR ($program <> '' AND UPPER(COALESCE(program_code, 'DEFAULT')) = $program))
                      AND tax_code = $code
                      AND is_active = {enabledValue}
                      AND effective_from <= {documentDateExpression}
                      AND (effective_to IS NULL OR effective_to >= {documentDateExpression})
                    ORDER BY effective_from DESC
                    LIMIT 1;
                    """;
                Add(rule, "$company", Company);
                Add(rule, "$country", countryCode);
                Add(rule, "$program", (doc.TaxProgramCode ?? string.Empty).Trim().ToUpperInvariant());
                Add(rule, "$code", line.TaxCode.Trim());
                Add(rule, "$direction", direction);
                Add(rule, "$documentDate", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                using var reader = rule.ExecuteReader();
                if (!reader.Read())
                    throw new InvalidOperationException(string.IsNullOrWhiteSpace(doc.TaxProgramCode)
                        ? $"Tax code '{line.TaxCode}' on invoice line {line.LineNo} has no active rule for {countryCode} on {doc.DocDate:yyyy-MM-dd}."
                        : $"Tax code '{line.TaxCode}' on invoice line {line.LineNo} has no active rule in tax system '{doc.TaxProgramCode}' on {doc.DocDate:yyyy-MM-dd}. Choose a code from the selected tax system before posting.");
                taxType = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
                treatment = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? "Standard";
                approvedRate = Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture);
                recoverable = reader.GetValue(3) is bool flag
                    ? flag
                    : Convert.ToInt32(reader.GetValue(3), CultureInfo.InvariantCulture) == 1;
                accountCode = Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? string.Empty;
                dataStatus = Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? "USER_CONFIGURED";
                programCode = Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? "DEFAULT";
                ruleCountry = Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture) ?? countryCode;
                programAccountCode = Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture) ?? string.Empty;
            }

            if (!string.IsNullOrWhiteSpace(doc.TaxProgramCode) &&
                !string.Equals(programCode, doc.TaxProgramCode.Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Tax code '{line.TaxCode}' on invoice line {line.LineNo} belongs to tax system '{programCode}', not the invoice tax system '{doc.TaxProgramCode}'. Choose a code from the selected tax system before posting.");

            if (string.Equals(dataStatus, "BASELINE_REVIEW_REQUIRED", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Tax rule '{line.TaxCode}' is a starter rule and has not been reviewed. Open Tax Configuration, review the effective rate and account mapping, then save the rule before posting.");

            // Same account chain as BuildGlLines (rule, then program,
            // then generic) so the register row's account always
            // matches the journal line the tax reports join on.
            if (string.IsNullOrWhiteSpace(accountCode))
                accountCode = !string.IsNullOrWhiteSpace(programAccountCode)
                    ? programAccountCode.Trim()
                    : direction == "OUTPUT" ? GlAccounts.OutputVat : GlAccounts.InputVat;

            if (Math.Abs(line.TaxRate - approvedRate) > 0.000001m)
                throw new InvalidOperationException(
                    $"Tax rate on invoice line {line.LineNo} does not match the approved effective rate for '{line.TaxCode}'. Reload the tax code and recalculate the invoice.");

            var amount = isReturn ? -line.LineTax : line.LineTax;
            registeredTax += amount;
            using var insert = connection.CreateCommand();
            insert.Transaction = tx;
            var insertDocumentDateExpression = DatabaseRuntime.IsPostgreSql()
                ? "CAST($docDate AS date)" : "$docDate";
            insert.CommandText = $"""
                INSERT INTO tax_transactions
                    (company_code, country_code, source_doc_kind, source_doc_id, source_doc_no,
                     line_no, tax_code, tax_type, tax_treatment, tax_rate, taxable_amount,
                     tax_amount, is_recoverable, tax_direction, tax_account_code, currency_code,
                     exchange_rate, base_tax_amount, journal_doc_no, created_by, document_date, program_code)
                VALUES
                    ($company, $country, $kind, $docId, $docNo,
                     $lineNo, $taxCode, $taxType, $treatment, $rate, $taxable,
                     $tax, $recoverable, $direction, $account, $currency,
                     $exchangeRate, $baseTax, $journal, $user, {insertDocumentDateExpression}, $programCode)
                ON CONFLICT (company_code, source_doc_kind, source_doc_id, line_no, tax_code) DO NOTHING;
                """;
            Add(insert, "$docDate", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            Add(insert, "$company", Company);
            Add(insert, "$country", ruleCountry);
            Add(insert, "$kind", doc.KindCode);
            Add(insert, "$docId", doc.DocId);
            Add(insert, "$docNo", doc.DocNo);
            Add(insert, "$lineNo", line.LineNo);
            Add(insert, "$taxCode", line.TaxCode.Trim());
            Add(insert, "$taxType", taxType);
            Add(insert, "$treatment", treatment);
            Add(insert, "$rate", approvedRate);
            Add(insert, "$taxable", isReturn ? -line.LineSubtotal : line.LineSubtotal);
            Add(insert, "$tax", amount);
            Add(insert, "$recoverable", recoverable);
            Add(insert, "$direction", direction);
            Add(insert, "$account", accountCode);
            Add(insert, "$currency", doc.CurrencyCode);
            Add(insert, "$exchangeRate", exchangeRate);
            Add(insert, "$baseTax", decimal.Round(amount * exchangeRate, 6, MidpointRounding.AwayFromZero));
            Add(insert, "$journal", journalNo);
            Add(insert, "$user", userId);
            Add(insert, "$programCode", programCode);
            insert.ExecuteNonQuery();
        }

        if (Math.Abs(registeredTax - (isReturn ? -doc.PostingTaxAmount : doc.PostingTaxAmount)) > 0.0001m)
            throw new InvalidOperationException(
                "The invoice tax lines do not reconcile with the stored document tax total. Recalculate the invoice before posting.");
    }

    /// <summary>
    /// I4 (migration 113): decrements the mig-078 receipt↔invoice
    /// matched quantities for every line this purchase return allocates
    /// against its original invoice, recording the exact decrement per
    /// match row in purchase_return_match_unwinds so a later reversal
    /// re-winds precisely. Runs inside the posting transaction, after
    /// ValidateAndAllocatePurchaseReturnAgainstOriginal has written the
    /// mig-080 allocations under the original invoice's lock — the same
    /// lock discipline, so concurrent returns cannot unwind the same
    /// matched quantity twice. Fully-consumed match rows are deleted
    /// (matched_qty has a &gt; 0 CHECK); the re-wind re-creates them
    /// from the receipt/invoice documents. Returns the base amounts
    /// that left the matches (receipt base / invoice base) so
    /// BuildGlLines can mirror the original invoice's GRNI clearing
    /// for exactly the unwound portion.
    /// </summary>
    private static (decimal ReceiptBase, decimal InvoiceBase) UnwindPurchaseReturnMatches(
        DbConnection connection, DbTransaction transaction, string guidKey, InvDoc returnDoc, string userId)
    {
        if (returnDoc.OriginalDocId is not long originalDocId || originalDocId <= 0)
            return (0m, 0m);
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.TableExists(connection, transaction, provider, "purchase_receipt_invoice_matches") ||
            !PartyLedger.TableExists(connection, transaction, provider, "purchase_return_match_unwinds"))
            return (0m, 0m);

        var allocations = new List<(long OriginalLineId, decimal ReturnedQty)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = """
                SELECT original_line_id, returned_qty
                FROM purchase_return_line_allocations
                WHERE return_doc_id = $ret AND company_id = $company
                ORDER BY original_line_id;
                """;
            Add(cmd, "$ret", returnDoc.DocId);
            Add(cmd, "$company", Company);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                allocations.Add((Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture)));
        }

        var affectedOrders = new HashSet<long>();
        decimal unwoundReceiptBase = 0m, unwoundInvoiceBase = 0m;
        foreach (var (originalLineId, returnedQty) in allocations)
        {
            var remaining = returnedQty;
            var matches = new List<(string MatchId, string CompanyId, long PoId, long ReceiptDocId, long ReceiptLineId, decimal MatchedQty, decimal ReceiptBaseAmount, decimal InvoiceBaseAmount)>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    SELECT match_id, company_id, purchase_order_id, receipt_doc_id, receipt_line_id, matched_qty,
                           receipt_base_amount, invoice_base_amount
                    FROM purchase_receipt_invoice_matches
                    WHERE invoice_doc_id = $inv AND invoice_line_id = $line
                    ORDER BY receipt_doc_id, receipt_line_id;
                    """;
                Add(cmd, "$inv", originalDocId);
                Add(cmd, "$line", originalLineId);
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                    matches.Add((
                        Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty,
                        Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                        Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                        Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture),
                        Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                        Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                        Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture)));
            }

            foreach (var match in matches)
            {
                if (remaining <= 0m) break;
                var take = Math.Min(remaining, match.MatchedQty);
                if (take <= 0m) continue;
                remaining -= take;
                affectedOrders.Add(match.PoId);

                // The base amounts leaving the match with this take —
                // the complement of the scaling the UPDATE below applies,
                // so unwound + remaining == the original stored amounts.
                if (take >= match.MatchedQty)
                {
                    unwoundReceiptBase += match.ReceiptBaseAmount;
                    unwoundInvoiceBase += match.InvoiceBaseAmount;
                }
                else
                {
                    var keepFactor = (match.MatchedQty - take) / match.MatchedQty;
                    unwoundReceiptBase += match.ReceiptBaseAmount - match.ReceiptBaseAmount * keepFactor;
                    unwoundInvoiceBase += match.InvoiceBaseAmount - match.InvoiceBaseAmount * keepFactor;
                }

                using (var upd = connection.CreateCommand())
                {
                    upd.Transaction = transaction;
                    if (take >= match.MatchedQty)
                    {
                        upd.CommandText = "DELETE FROM purchase_receipt_invoice_matches WHERE match_id = $match;";
                    }
                    else
                    {
                        var factor = (match.MatchedQty - take) / match.MatchedQty;
                        upd.CommandText = """
                            UPDATE purchase_receipt_invoice_matches
                            SET matched_qty = matched_qty - $take,
                                receipt_base_amount = receipt_base_amount * $factor,
                                invoice_base_amount = invoice_base_amount * $factor,
                                variance_base_amount = (invoice_base_amount * $factor) - (receipt_base_amount * $factor)
                            WHERE match_id = $match;
                            """;
                        Add(upd, "$factor", factor);
                    }
                    Add(upd, "$take", take);
                    Add(upd, "$match", match.MatchId);
                    upd.ExecuteNonQuery();
                }

                using var ins = connection.CreateCommand();
                ins.Transaction = transaction;
                ins.CommandText = """
                    INSERT INTO purchase_return_match_unwinds
                        (company_id, return_doc_id, invoice_doc_id, match_id, receipt_doc_id,
                         receipt_line_id, invoice_line_id, unwound_qty, created_by)
                    VALUES ($company, $ret, $inv, $match, $receiptDoc, $receiptLine, $invLine, $qty, $actor);
                    """;
                Add(ins, "$company", match.CompanyId);
                Add(ins, "$ret", returnDoc.DocId);
                Add(ins, "$inv", originalDocId);
                Add(ins, "$match", match.MatchId);
                Add(ins, "$receiptDoc", match.ReceiptDocId);
                Add(ins, "$receiptLine", match.ReceiptLineId);
                Add(ins, "$invLine", originalLineId);
                Add(ins, "$qty", take);
                Add(ins, "$actor", userId);
                ins.ExecuteNonQuery();
            }
        }

        foreach (var poId in affectedOrders)
            RefreshPoStoredPerBilled(connection, transaction, guidKey, poId, inFlightReturnDocId: returnDoc.DocId);
        return (unwoundReceiptBase, unwoundInvoiceBase);
    }

    /// <summary>
    /// I4 re-wind: replays the stored unwind rows of a purchase return
    /// exactly (the L3 stored-split rule) — matched quantities and base
    /// amounts are restored, fully-unwound match rows are re-created
    /// from the receipt/invoice documents, the unwind rows are consumed,
    /// and the PO's stored per_billed is refreshed. Called when a posted
    /// PRT is reversed; the PRT document itself is never edited here.
    /// </summary>
    public static void RewindPurchaseReturnMatches(long returnDocId, string userId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(returnDocId);
        DocSchema.Ensure();
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        RewindPurchaseReturnMatches(connection, tx, returnDocId, userId);
        tx.Commit();
    }

    private static void RewindPurchaseReturnMatches(
        DbConnection connection, DbTransaction tx, long returnDocId, string userId)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(returnDocId);
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.TableExists(connection, tx, provider, "purchase_return_match_unwinds"))
            return;
        var guidKey = ResolveCompanyGuidOrNull(connection, tx)?.ToString("D") ?? Company;

        var unwinds = new List<(long Id, long InvoiceDocId, string MatchId, long ReceiptDocId, long ReceiptLineId, long InvoiceLineId, decimal Qty)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = tx;
            cmd.CommandText = """
                SELECT unwind_id, invoice_doc_id, match_id, receipt_doc_id, receipt_line_id, invoice_line_id, unwound_qty
                FROM purchase_return_match_unwinds WHERE return_doc_id = $ret ORDER BY unwind_id;
                """;
            Add(cmd, "$ret", returnDocId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                unwinds.Add((
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture)));
        }

        var affectedOrders = new HashSet<long>();
        foreach (var unwind in unwinds)
        {
            decimal existingQty = 0m;
            long poId = 0;
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT matched_qty, purchase_order_id FROM purchase_receipt_invoice_matches WHERE match_id = $match;";
                Add(cmd, "$match", unwind.MatchId);
                using var reader = cmd.ExecuteReader();
                if (reader.Read())
                {
                    existingQty = Convert.ToDecimal(reader.GetValue(0), CultureInfo.InvariantCulture);
                    poId = Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture);
                }
            }

            if (existingQty > 0m)
            {
                var factor = (existingQty + unwind.Qty) / existingQty;
                using var upd = connection.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = """
                    UPDATE purchase_receipt_invoice_matches
                    SET matched_qty = matched_qty + $qty,
                        receipt_base_amount = receipt_base_amount * $factor,
                        invoice_base_amount = invoice_base_amount * $factor,
                        variance_base_amount = (invoice_base_amount * $factor) - (receipt_base_amount * $factor)
                    WHERE match_id = $match;
                    """;
                Add(upd, "$qty", unwind.Qty);
                Add(upd, "$factor", factor);
                Add(upd, "$match", unwind.MatchId);
                upd.ExecuteNonQuery();
            }
            else
            {
                // Re-create the fully-unwound row from the documents:
                // receipt line cost/rate and invoice line cost/rate are
                // the same snapshots MatchPurchaseInvoiceToReceipts
                // originally stored.
                long itemId = 0;
                decimal receiptCost = 0m, receiptRate = 1m, invoiceCost = 0m, invoiceRate = 1m;
                using (var cmd = connection.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        SELECT rl.item_id, rl.unit_price * (1 - rl.discount_pct / 100), rd.exchange_rate,
                               il.unit_price * (1 - il.discount_pct / 100), idoc.exchange_rate, dl.source_doc_id
                        FROM purchase_document_lines rl
                        JOIN purchase_documents rd ON rd.doc_id = rl.doc_id
                        JOIN purchase_document_lines il ON il.line_id = $invLine
                        JOIN purchase_documents idoc ON idoc.doc_id = il.doc_id
                        LEFT JOIN document_links dl
                          ON dl.target_doc_kind = 'PUR' AND dl.target_doc_id = idoc.doc_id AND dl.source_doc_kind = 'PO'
                        WHERE rl.line_id = $receiptLine;
                        """;
                    Add(cmd, "$invLine", unwind.InvoiceLineId);
                    Add(cmd, "$receiptLine", unwind.ReceiptLineId);
                    using var reader = cmd.ExecuteReader();
                    if (!reader.Read())
                        throw new InvalidOperationException("The original receipt/invoice lines for a match re-wind were not found.");
                    itemId = Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture);
                    receiptCost = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
                    receiptRate = Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture);
                    invoiceCost = Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture);
                    invoiceRate = Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture);
                    poId = reader.IsDBNull(5) ? 0 : Convert.ToInt64(reader.GetValue(5), CultureInfo.InvariantCulture);
                }
                var receiptBase = decimal.Round(unwind.Qty * receiptCost * receiptRate, 6, MidpointRounding.AwayFromZero);
                var invoiceBase = decimal.Round(unwind.Qty * invoiceCost * invoiceRate, 6, MidpointRounding.AwayFromZero);
                using var ins = connection.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO purchase_receipt_invoice_matches
                        (match_id, company_id, purchase_order_id, receipt_doc_id, receipt_line_id,
                         invoice_doc_id, invoice_line_id, item_id, matched_qty, receipt_unit_cost,
                         receipt_exchange_rate, invoice_unit_cost, invoice_exchange_rate,
                         receipt_base_amount, invoice_base_amount, variance_base_amount, created_by)
                    VALUES ($match, $company, $po, $receiptDoc, $receiptLine, $inv, $invLine, $item, $qty,
                            $receiptCost, $receiptRate, $invoiceCost, $invoiceRate,
                            $receiptBase, $invoiceBase, $variance, $actor);
                    """;
                Add(ins, "$match", unwind.MatchId);
                Add(ins, "$company", guidKey);
                Add(ins, "$po", poId);
                Add(ins, "$receiptDoc", unwind.ReceiptDocId);
                Add(ins, "$receiptLine", unwind.ReceiptLineId);
                Add(ins, "$inv", unwind.InvoiceDocId);
                Add(ins, "$invLine", unwind.InvoiceLineId);
                Add(ins, "$item", itemId);
                Add(ins, "$qty", unwind.Qty);
                Add(ins, "$receiptCost", receiptCost);
                Add(ins, "$receiptRate", receiptRate <= 0m ? 1m : receiptRate);
                Add(ins, "$invoiceCost", invoiceCost);
                Add(ins, "$invoiceRate", invoiceRate <= 0m ? 1m : invoiceRate);
                Add(ins, "$receiptBase", receiptBase);
                Add(ins, "$invoiceBase", invoiceBase);
                Add(ins, "$variance", invoiceBase - receiptBase);
                Add(ins, "$actor", userId);
                ins.ExecuteNonQuery();
            }
            if (poId > 0) affectedOrders.Add(poId);

            using var del = connection.CreateCommand();
            del.Transaction = tx;
            del.CommandText = "DELETE FROM purchase_return_match_unwinds WHERE unwind_id = $id;";
            Add(del, "$id", unwind.Id);
            del.ExecuteNonQuery();
        }

        foreach (var poId in affectedOrders)
            RefreshPoStoredPerBilled(connection, tx, guidKey, poId, excludeReturnDocId: returnDocId);

    }

    /// <summary>
    /// I4/P5: recomputes one purchase order's STORED per_billed inside
    /// the caller's transaction, from posted chain invoices net of
    /// posted purchase-return allocations — the same semantics as
    /// OrderDocumentRepository's stored-progress maintenance.
    /// <paramref name="inFlightReturnDocId"/> names the return whose
    /// posting is running this refresh: its header is still 'Draft'
    /// (the status flip happens later in Post), so without it the
    /// refresh would miss the very return that triggered it and store
    /// the pre-return value. <paramref name="excludeReturnDocId"/>
    /// names the return being rewound: its allocations must stop
    /// netting even before its reversal flips the header status.
    /// </summary>
    private static void RefreshPoStoredPerBilled(DbConnection connection, DbTransaction transaction, string guidKey, long purchaseOrderId,
        long inFlightReturnDocId = 0, long excludeReturnDocId = 0)
    {
        var lines = new List<(int LineNo, decimal Qty)>();
        using (var cmd = connection.CreateCommand())
        {
            cmd.Transaction = transaction;
            cmd.CommandText = "SELECT line_no, qty FROM purchase_document_lines WHERE doc_id = $po ORDER BY line_no;";
            Add(cmd, "$po", purchaseOrderId);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
                lines.Add((Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture)));
        }
        if (lines.Count == 0) return;

        decimal totalOrdered = 0m, totalBilled = 0m;
        foreach (var (lineNo, qty) in lines)
        {
            totalOrdered += qty;
            decimal billed = 0m;
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    SELECT COALESCE(SUM(il.qty), 0)
                    FROM document_links dl
                    JOIN purchase_documents inv
                      ON inv.doc_id = dl.target_doc_id AND inv.doc_kind = 'PUR' AND inv.status = 'Posted'
                     AND CAST(inv.is_deleted AS TEXT) IN ('0', 'false')
                    JOIN purchase_document_lines il ON il.doc_id = inv.doc_id AND il.line_no = $lineNo
                    WHERE dl.source_doc_kind = 'PO' AND dl.source_doc_id = $po AND dl.target_doc_kind = 'PUR';
                    """;
                Add(cmd, "$lineNo", lineNo);
                Add(cmd, "$po", purchaseOrderId);
                billed = Convert.ToDecimal(cmd.ExecuteScalar() ?? 0m, CultureInfo.InvariantCulture);
            }
            using (var cmd = connection.CreateCommand())
            {
                cmd.Transaction = transaction;
                cmd.CommandText = """
                    SELECT COALESCE(SUM(a.returned_qty), 0)
                    FROM purchase_return_line_allocations a
                    JOIN purchase_documents prt
                      ON prt.doc_id = a.return_doc_id AND prt.doc_kind = 'PRT'
                     AND (prt.status = 'Posted' OR prt.doc_id = $inFlight)
                     AND prt.doc_id <> $exclude
                     AND CAST(prt.is_deleted AS TEXT) IN ('0', 'false')
                    JOIN purchase_document_lines il ON il.line_id = a.original_line_id
                    JOIN document_links dl
                      ON dl.target_doc_kind = 'PUR' AND dl.target_doc_id = a.original_doc_id
                     AND dl.source_doc_kind = 'PO' AND dl.source_doc_id = $po
                    WHERE il.line_no = $lineNo;
                    """;
                Add(cmd, "$lineNo", lineNo);
                Add(cmd, "$po", purchaseOrderId);
                Add(cmd, "$inFlight", inFlightReturnDocId);
                Add(cmd, "$exclude", excludeReturnDocId);
                billed -= Convert.ToDecimal(cmd.ExecuteScalar() ?? 0m, CultureInfo.InvariantCulture);
            }
            totalBilled += Math.Min(qty, Math.Max(0m, billed));
        }
        var perBilled = totalOrdered <= 0m ? 0m : decimal.Round(100m * totalBilled / totalOrdered, 2);
        using var upd = connection.CreateCommand();
        upd.Transaction = transaction;
        upd.CommandText = "UPDATE purchase_documents SET per_billed = $per WHERE doc_id = $po AND (company_id = $company OR company_id = $guid);";
        Add(upd, "$per", perBilled);
        Add(upd, "$po", purchaseOrderId);
        Add(upd, "$company", Company);
        Add(upd, "$guid", guidKey);
        upd.ExecuteNonQuery();
    }

    private static void EnsureSingleOpeningStockDocument(
        DbConnection connection, DbTransaction transaction, long currentDocId)
    {
        var guidKey = ResolveCompanyGuidOrNull(connection, transaction)?.ToString("D") ?? Company;
        if (DatabaseRuntime.IsPostgreSql())
        {
            using var openingLock = connection.CreateCommand();
            openingLock.Transaction = transaction;
            openingLock.CommandText = "SELECT pg_advisory_xact_lock(hashtext($lock_key)::bigint);";
            Add(openingLock, "$lock_key", Company + ":OPENING_STOCK");
            openingLock.ExecuteNonQuery();
        }
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0";
        command.CommandText = $"""
            SELECT doc_no
            FROM purchase_documents
            WHERE (company_id=$company OR company_id=$guid)
              AND doc_kind='OPN'
              AND is_deleted={notDeleted}
              AND doc_id<>$current
            ORDER BY doc_id
            LIMIT 1;
            """;
        Add(command, "$company", Company);
        Add(command, "$guid", guidKey);
        Add(command, "$current", currentDocId);
        var existing = command.ExecuteScalar();
        if (existing is not null and not DBNull)
            throw new InvalidOperationException(
                $"Opening inventory has already been entered as document '{Convert.ToString(existing, CultureInfo.InvariantCulture)}'. Only one opening inventory document is allowed for this company.");
    }

    private static void EnsureUniqueSupplierInvoiceReference(DbConnection connection, DbTransaction transaction, InvDoc doc)
    {
        if (doc.Kind != InvDocKind.PurchaseInvoice ||
            doc.PartyId is not long supplierId || supplierId <= 0 ||
            string.IsNullOrWhiteSpace(doc.Reference))
            return;

        var guidKey = ResolveCompanyGuidOrNull(connection, transaction)?.ToString("D") ?? Company;
        var normalizedReference = doc.Reference.Trim().ToUpperInvariant();

        // The partial unique index protects a single stored company key. Older
        // documents may carry the company code while newer order-chain rows use
        // the company GUID, so serialize application writes on the canonical
        // company/supplier/reference tuple before checking both aliases.
        if (DatabaseRuntime.IsPostgreSql())
        {
            using var lockCommand = connection.CreateCommand();
            lockCommand.Transaction = transaction;
            lockCommand.CommandText = """
                SELECT pg_advisory_xact_lock(
                    hashtextextended($lock_key, 0));
                """;
            Add(lockCommand, "$lock_key",
                $"{guidKey}|{supplierId.ToString(CultureInfo.InvariantCulture)}|{normalizedReference}");
            lockCommand.ExecuteNonQuery();
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT doc_no
            FROM purchase_documents
            WHERE (company_id = $company OR company_id = $guid)
              AND doc_kind = 'PUR'
              AND party_id = $supplier
              AND lower(trim(reference_no)) = lower(trim($reference))
              AND is_deleted = 0
              AND ($current IS NULL OR doc_id <> $current)
            LIMIT 1;
            """;
        Add(command, "$company", Company);
        Add(command, "$guid", guidKey);
        Add(command, "$supplier", supplierId);
        Add(command, "$reference", normalizedReference);
        Add(command, "$current", doc.DocId > 0 ? doc.DocId : null);

        var existingDocNo = command.ExecuteScalar();
        if (existingDocNo is not null and not DBNull)
            // I1: the SAME catalogued error the chain path raises
            // (PUR-1011) — one code for one rule on both paths.
            throw new AppError(ErrorCodes.SupplierBillReferenceDuplicate,
                $"Supplier bill '{doc.Reference.Trim()}' already exists for this supplier.",
                doc.Reference.Trim(),
                Convert.ToString(existingDocNo, CultureInfo.InvariantCulture) ?? string.Empty);
    }

    /// <summary>
    /// Y3 (migration 109): stamp purchase_documents.due_date for a purchase
    /// invoice inside the SaveDraft transaction. An explicit due date on the
    /// document wins; otherwise the supplier's payment terms
    /// (parties.credit_days, resolved by the canonical ledger_id the header
    /// carries) are added to the document date; with no resolvable terms the
    /// due date is the document date. The effective value is written back to
    /// the in-memory document so the window shows what was persisted.
    /// </summary>
    private static void StampPurchaseDueDate(DbConnection connection, DbTransaction tx, long docId, InvDoc doc)
    {
        var dueDate = doc.DueDate?.Date ?? doc.DocDate.Date;
        if (doc.DueDate is null && doc.PartyId is long supplierLedgerId)
        {
            using var lookup = connection.CreateCommand();
            lookup.Transaction = tx;
            lookup.CommandText = "SELECT credit_days FROM parties WHERE ledger_id = $party AND kind = 'S' AND is_deleted = "
                + (DatabaseRuntime.IsPostgreSql() ? "FALSE" : "0");
            Add(lookup, "$party", supplierLedgerId);
            var terms = lookup.ExecuteScalar();
            if (terms is not null and not DBNull)
            {
                var creditDays = Convert.ToInt32(terms, CultureInfo.InvariantCulture);
                if (creditDays > 0)
                    dueDate = doc.DocDate.Date.AddDays(creditDays);
            }
        }

        doc.DueDate = dueDate;
        using var update = connection.CreateCommand();
        update.Transaction = tx;
        update.CommandText = "UPDATE purchase_documents SET due_date = $due WHERE doc_id = $id;";
        Add(update, "$due", dueDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(update, "$id", docId);
        update.ExecuteNonQuery();
    }

    private static void BindHeader(DbCommand cmd, InvDoc doc)
    {
        Add(cmd, "$company", Company);
        Add(cmd, "$kind", doc.KindCode);
        Add(cmd, "$no", doc.DocNo);
        Add(cmd, "$date", doc.DocDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(cmd, "$party", doc.PartyId);
        Add(cmd, "$pcode", doc.PartyCode);
        Add(cmd, "$pname", doc.PartyName);
        Add(cmd, "$wh", doc.WarehouseId);
        Add(cmd, "$whname", doc.WarehouseName);
        Add(cmd, "$cur", doc.CurrencyCode);
        Add(cmd, "$fx", doc.ExchangeRate);
        Add(cmd, "$sub", doc.Subtotal);
        Add(cmd, "$disc", doc.LinesDiscountAmount);
        Add(cmd, "$extra", doc.LinesExtraAmount);
        Add(cmd, "$tax", doc.TaxAmount);
        Add(cmd, "$grand", doc.InvoiceValue);
        Add(cmd, "$paid", doc.PaidAmount);
        Add(cmd, "$tcode", doc.TaxCode);
        Add(cmd, "$tprog", doc.TaxProgramCode ?? string.Empty);
        Add(cmd, "$trate", doc.DefaultTaxRate);
        Add(cmd, "$notes", doc.Notes);
        Add(cmd, "$pay", doc.PaymentMethod.ToString());
        Add(cmd, "$receipt", doc.ReceiptNo);
        Add(cmd, "$ref", doc.Reference);
        Add(cmd, "$cnref", string.IsNullOrWhiteSpace(doc.SupplierCreditNoteRef) ? null : doc.SupplierCreditNoteRef.Trim());
        Add(cmd, "$branch", doc.BranchName);
        Add(cmd, "$rep", doc.SalesRepName);
        Add(cmd, "$cc", doc.CostCenter);
        Add(cmd, "$pacc", doc.PartyAccountName);
        Add(cmd, "$gacc", doc.GoodsAccountName);
        Add(cmd, "$origId", doc.OriginalDocId);
        Add(cmd, "$origKind", doc.OriginalDocKind?.ToString());
        Add(cmd, "$origNo", doc.OriginalDocNo);
        Add(cmd, "$jrn", doc.JournalDocNo);
        Add(cmd, "$twh", doc.TargetWarehouseId);
        Add(cmd, "$twhname", doc.TargetWarehouseName);
        Add(cmd, "$validTill", doc.ValidTill?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Add(cmd, "$user", AppState.CurrentUser?.Username ?? Environment.UserName);
    }

    /// <summary>W6 (migration 100) header bindings, kept apart from
    /// BindHeader because the columns exist only once migration 100
    /// has been applied; SaveDraft binds them under the same
    /// ColumnExists condition that extends its SQL.</summary>
    private static void BindHomedHeader(DbCommand cmd, InvDoc doc)
    {
        Add(cmd, "$insur", doc.InsuranceAmount);
        Add(cmd, "$prcnt", doc.PrintCount);
        Add(cmd, "$duuid", string.IsNullOrWhiteSpace(doc.DocUuid) ? null : doc.DocUuid);
    }

    private static void BindW6Header(DbCommand cmd, InvDoc doc)
    {
        Add(cmd, "$rreason", string.IsNullOrWhiteSpace(doc.ReturnReasonCode) ? null : doc.ReturnReasonCode.Trim());
        Add(cmd, "$rsource", string.IsNullOrWhiteSpace(doc.ReturnSourceKind) ? null : doc.ReturnSourceKind.Trim());
        Add(cmd, "$noinv", DatabaseRuntime.IsPostgreSql() ? (object)doc.NoInvoice : (doc.NoInvoice ? 1 : 0));
        Add(cmd, "$insp", string.IsNullOrWhiteSpace(doc.InspectionStatus) ? "NotRequired" : doc.InspectionStatus);
        Add(cmd, "$appr", string.IsNullOrWhiteSpace(doc.ApprovalStatus) ? "NotRequired" : doc.ApprovalStatus);
    }

    /// <summary>W5 (migration 102) export header bindings, kept apart
    /// from BindHeader because the columns exist only on the sales
    /// header table once migration 102 has been applied; SaveDraft
    /// binds them under the same ColumnExists condition that extends
    /// its SQL. Empty text fields persist as NULL, matching the chain
    /// repository's export columns.</summary>
    private static void BindExportHeader(DbCommand cmd, InvDoc doc)
    {
        static string? Clean(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        Add(cmd, "$isexp", DatabaseRuntime.IsPostgreSql() ? (object)doc.IsExport : (doc.IsExport ? 1 : 0));
        Add(cmd, "$incoterm", Clean(doc.Incoterm));
        Add(cmd, "$pload", Clean(doc.PortOfLoading));
        Add(cmd, "$pdisch", Clean(doc.PortOfDischarge));
        Add(cmd, "$origin", Clean(doc.CountryOfOrigin));
        Add(cmd, "$customs", Clean(doc.CustomsRef));
        Add(cmd, "$vessel", Clean(doc.VesselFlight));
        Add(cmd, "$grossw", doc.GrossWeight);
        Add(cmd, "$netw", doc.NetWeight);
    }

    private static DbConnection Open(string connectionString)
    {
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new GuardedPgConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    private static void Add(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }

    private static string ReadString(DbDataReader reader, string column)
    {
        try
        {
            var ord = reader.GetOrdinal(column);
            return reader.IsDBNull(ord) ? "" : reader.GetString(ord);
        }
        catch (Exception exL725)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL725, "InvRepo.ReadString");
            return "";
        }
    }

    private static decimal ReadDecimal(DbDataReader reader, string column)
    {
        try
        {
            var ord = reader.GetOrdinal(column);
            return reader.IsDBNull(ord) ? 0m : Convert.ToDecimal(reader.GetValue(ord), CultureInfo.InvariantCulture);
        }
        catch (Exception exL738)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL738, "InvRepo.ReadDecimal");
            return 0m;
        }
    }

    private static InvPaymentMethod ParsePaymentMethod(string? value)
    {
        if (string.Equals(value, "Credit", StringComparison.OrdinalIgnoreCase))
            return InvPaymentMethod.Credit;
        if (string.Equals(value, "Checks", StringComparison.OrdinalIgnoreCase))
            return InvPaymentMethod.Checks;
        if (string.Equals(value, "Bank", StringComparison.OrdinalIgnoreCase))
            return InvPaymentMethod.Bank;
        if (string.Equals(value, "Card", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "K-Net", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "Visa", StringComparison.OrdinalIgnoreCase))
            return InvPaymentMethod.Card;
        return InvPaymentMethod.Cash;
    }

    private static long? ReadLongNullable(DbDataReader reader, string column)
    {
        try
        {
            var ord = reader.GetOrdinal(column);
            return reader.IsDBNull(ord) ? null : Convert.ToInt64(reader.GetValue(ord), CultureInfo.InvariantCulture);
        }
        catch (Exception exL760)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, exL760, "InvRepo.ReadLongNullable");
            return null;
        }
    }

    /// <summary>W5: nullable decimal reader (export weights), following
    /// the ReadLongNullable fail-soft pattern.</summary>
    private static decimal? ReadDecimalNullable(DbDataReader reader, string column)
    {
        try
        {
            var ord = reader.GetOrdinal(column);
            return reader.IsDBNull(ord) ? null : Convert.ToDecimal(reader.GetValue(ord), CultureInfo.InvariantCulture);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "InvRepo.ReadDecimalNullable");
            return null;
        }
    }

    private static DateTime? ReadDateNullable(DbDataReader reader, string column)
    {
        try
        {
            var ord = reader.GetOrdinal(column);
            if (reader.IsDBNull(ord)) return null;
            var raw = Convert.ToString(reader.GetValue(ord), CultureInfo.InvariantCulture);
            return DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                ? parsed.Date
                : null;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "InvRepo.ReadDateNullable");
            return null;
        }
    }

    private static void ValidateAndAllocatePurchaseReturnAgainstOriginal(
        DbConnection connection,
        DbTransaction transaction,
        string guidKey,
        InvDoc returnDoc,
        string userId)
    {
        if (returnDoc.OriginalDocId is not long originalDocId || originalDocId <= 0 ||
            returnDoc.OriginalDocKind != InvDocKind.PurchaseInvoice)
            throw new InvalidOperationException("A purchase debit note must reference a posted supplier invoice.");

        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.TableExists(connection, transaction, provider, "purchase_return_line_allocations"))
            throw new InvalidOperationException("Purchase-return lineage schema is missing. Apply database migration 080 before posting a purchase return.");

        var notDeleted = "is_deleted = 0";
        string sourceCompany;
        string originalDocNo;
        long? originalPartyId;
        string originalPartyCode;
        string originalCurrency;
        decimal originalExchangeRate;
        decimal originalDiscountAmount;
        decimal originalExtraAmount;

        // Serialize concurrent returns against the same supplier invoice.
        // PostgreSQL locks the source row in the SELECT below; SQLite takes
        // its write reservation with this no-op update before reading prior
        // allocations, so two partial returns cannot both consume the same
        // remaining quantity.
        if (provider == "SQLite")
        {
            using var sourceLock = connection.CreateCommand();
            sourceLock.Transaction = transaction;
            sourceLock.CommandText = """
                UPDATE purchase_documents
                SET doc_no = doc_no
                WHERE doc_id = $originalId
                  AND (company_id = $company OR company_id = $guid)
                  AND is_deleted = 0
                """;
            Add(sourceLock, "$originalId", originalDocId);
            Add(sourceLock, "$company", Company);
            Add(sourceLock, "$guid", guidKey);
            if (sourceLock.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("The original supplier invoice could not be locked for return processing.");
        }

        using (var original = connection.CreateCommand())
        {
            original.Transaction = transaction;
            original.CommandText = $"""
                SELECT CAST(company_id AS TEXT), doc_no, doc_kind, status, party_id, party_code,
                       currency_code, exchange_rate, discount_amount, extra_amount
                FROM purchase_documents
                WHERE doc_id = $originalId
                  AND (company_id = $company OR company_id = $guid)
                  AND {notDeleted}
                {(provider == "PostgreSQL" ? "FOR UPDATE" : string.Empty)}
                """;
            Add(original, "$originalId", originalDocId);
            Add(original, "$company", Company);
            Add(original, "$guid", guidKey);
            using var reader = original.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("The original supplier invoice was not found in the current company.");
            sourceCompany = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? Company;
            originalDocNo = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
            if (!string.Equals(Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture), "PUR", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture), "Posted", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only a posted supplier invoice can be returned.");
            originalPartyId = reader.IsDBNull(4) ? null : Convert.ToInt64(reader.GetValue(4), CultureInfo.InvariantCulture);
            originalPartyCode = reader.IsDBNull(5) ? string.Empty : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture) ?? string.Empty;
            originalCurrency = CoCcy.Pick(reader.IsDBNull(6) ? null : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture));
            originalExchangeRate = reader.IsDBNull(7) ? 1m : Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture);
            originalDiscountAmount = reader.IsDBNull(8) ? 0m : Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture);
            originalExtraAmount = reader.IsDBNull(9) ? 0m : Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture);
        }

        if (string.IsNullOrWhiteSpace(sourceCompany))
            throw new InvalidOperationException("The original supplier invoice has no company key.");
        if (returnDoc.PartyId != originalPartyId ||
            !string.Equals(returnDoc.PartyCode ?? string.Empty, originalPartyCode, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(returnDoc.CurrencyCode, originalCurrency, StringComparison.OrdinalIgnoreCase) ||
            returnDoc.ExchangeRate != originalExchangeRate)
            throw new InvalidOperationException("The purchase return must use the original supplier and invoice currency.");
        if (!string.IsNullOrWhiteSpace(returnDoc.OriginalDocNo) &&
            !string.Equals(returnDoc.OriginalDocNo.Trim(), originalDocNo, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The original supplier invoice number does not match its document id.");
        if (returnDoc.PaidAmount < 0m || returnDoc.PaidAmount > returnDoc.GrandTotal)
            throw new InvalidOperationException("The supplier refund cannot exceed the purchase debit note total.");

        var sourceLines = new Dictionary<int, (long LineId, long? ItemId, string Unit, decimal Qty,
            decimal UnitPrice, decimal DiscountPct, string TaxCode, decimal TaxRate, string TaxMode, int? WarehouseId)>();
        using (var lines = connection.CreateCommand())
        {
            lines.Transaction = transaction;
            lines.CommandText = """
                SELECT line_id, line_no, item_id, unit, qty, unit_price, discount_pct,
                       tax_code, tax_rate, tax_calculation_mode, warehouse_id
                FROM purchase_document_lines
                WHERE doc_id = $originalId
                ORDER BY line_no
                """;
            Add(lines, "$originalId", originalDocId);
            using var reader = lines.ExecuteReader();
            while (reader.Read())
            {
                var lineNo = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                sourceLines[lineNo] = (
                    Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture),
                    reader.IsDBNull(2) ? null : Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture),
                    reader.IsDBNull(3) ? string.Empty : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture),
                    reader.IsDBNull(7) ? string.Empty : Convert.ToString(reader.GetValue(7), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture),
                    reader.IsDBNull(9) ? "Exclusive" : Convert.ToString(reader.GetValue(9), CultureInfo.InvariantCulture) ?? "Exclusive",
                    reader.IsDBNull(10) ? null : Convert.ToInt32(reader.GetValue(10), CultureInfo.InvariantCulture));
            }
        }
        if (sourceLines.Count == 0)
            throw new InvalidOperationException("The original supplier invoice has no returnable lines.");
        if (returnDoc.Lines.Count == 0)
            throw new InvalidOperationException("A purchase return requires at least one original invoice line.");
        if (returnDoc.Lines.GroupBy(line => line.LineNo).Any(group => group.Count() > 1))
            throw new InvalidOperationException("A purchase return can contain each original invoice line only once.");

        var previouslyReturned = new Dictionary<long, decimal>();
        using (var returned = connection.CreateCommand())
        {
            returned.Transaction = transaction;
            returned.CommandText = """
                SELECT original_line_id, COALESCE(SUM(returned_qty), 0)
                FROM purchase_return_line_allocations
                WHERE company_id = $allocationCompany AND original_doc_id = $originalId
                GROUP BY original_line_id
                """;
            Add(returned, "$allocationCompany", Company);
            Add(returned, "$originalId", originalDocId);
            using var reader = returned.ExecuteReader();
            while (reader.Read())
                previouslyReturned[Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        }

        var originalLinesSubtotal = sourceLines.Values.Sum(source =>
            CalculateSalesReturnLineSubtotal(source.Qty, source.UnitPrice, source.DiscountPct, source.TaxRate, source.TaxMode));
        var returnLinesSubtotal = returnDoc.Lines.Sum(line =>
            CalculateSalesReturnLineSubtotal(line.Qty, line.UnitPrice, line.DiscountPct, line.TaxRate, line.TaxCalculationMode));
        var expectedDiscount = originalLinesSubtotal == 0m ? 0m :
            decimal.Round(originalDiscountAmount * returnLinesSubtotal / originalLinesSubtotal, 4, MidpointRounding.AwayFromZero);
        var expectedExtra = originalLinesSubtotal == 0m ? 0m :
            decimal.Round(originalExtraAmount * returnLinesSubtotal / originalLinesSubtotal, 4, MidpointRounding.AwayFromZero);
        if (returnDoc.LinesDiscountAmount != expectedDiscount || returnDoc.LinesExtraAmount != expectedExtra)
            throw new InvalidOperationException("The purchase return must allocate the original invoice discount and extra charges proportionally.");

        var allocations = new List<(long ReturnLineId, long OriginalLineId, long ItemId, decimal Quantity)>();
        foreach (var line in returnDoc.Lines)
        {
            if (!sourceLines.TryGetValue(line.LineNo, out var source))
                throw new InvalidOperationException($"Return line {line.LineNo} does not exist on original supplier invoice '{originalDocNo}'.");
            if (source.ItemId is not long itemId)
                throw new InvalidOperationException("Purchase return lineage requires a item or service card on every returned invoice line.");
            if (line.ItemId != source.ItemId ||
                !string.Equals(line.Unit ?? string.Empty, source.Unit, StringComparison.OrdinalIgnoreCase) ||
                line.UnitPrice != source.UnitPrice ||
                line.DiscountPct != source.DiscountPct ||
                !string.Equals(line.TaxCode ?? string.Empty, source.TaxCode, StringComparison.OrdinalIgnoreCase) ||
                line.TaxRate != source.TaxRate ||
                !string.Equals(line.TaxCalculationMode ?? "Exclusive", source.TaxMode, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"Return line {line.LineNo} must retain the original item, unit, price, discount and tax settings.");
            if (line.Qty <= 0m ||
                previouslyReturned.GetValueOrDefault(source.LineId) + line.Qty > source.Qty)
                throw new InvalidOperationException(
                    $"Return quantity for original line {line.LineNo} exceeds the remaining returnable quantity on supplier invoice '{originalDocNo}'.");

            using var returnLine = connection.CreateCommand();
            returnLine.Transaction = transaction;
            returnLine.CommandText = "SELECT line_id FROM purchase_document_lines WHERE doc_id = $returnId AND line_no = $lineNo";
            Add(returnLine, "$returnId", returnDoc.DocId);
            Add(returnLine, "$lineNo", line.LineNo);
            var returnLineValue = returnLine.ExecuteScalar();
            if (returnLineValue is null or DBNull)
                throw new InvalidOperationException($"Saved purchase return line {line.LineNo} could not be found for lineage allocation.");
            allocations.Add((Convert.ToInt64(returnLineValue, CultureInfo.InvariantCulture),
                source.LineId, itemId, line.Qty));
        }

        foreach (var allocation in allocations)
        {
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO purchase_return_line_allocations
                    (allocation_id, company_id, return_doc_id, return_line_id, original_doc_id,
                     original_line_id, item_id, returned_qty, created_by, created_at)
                VALUES
                    ($id, $company, $returnDoc, $returnLine, $originalDoc,
                     $originalLine, $item, $quantity, $actor, $createdAt)
                """;
            Add(insert, "$id", Guid.NewGuid().ToString("D"));
            Add(insert, "$company", Company);
            Add(insert, "$returnDoc", returnDoc.DocId);
            Add(insert, "$returnLine", allocation.ReturnLineId);
            Add(insert, "$originalDoc", originalDocId);
            Add(insert, "$originalLine", allocation.OriginalLineId);
            Add(insert, "$item", allocation.ItemId);
            Add(insert, "$quantity", allocation.Quantity);
            Add(insert, "$actor", string.IsNullOrWhiteSpace(userId) ? Environment.UserName : userId.Trim());
            Add(insert, "$createdAt", AppClock.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            insert.ExecuteNonQuery();
        }
    }

    private static void ValidateSalesReturnAgainstOriginal(
        DbConnection connection,
        DbTransaction transaction,
        string guidKey,
        InvDoc returnDoc)
    {
        if (returnDoc.OriginalDocId is not long originalDocId || originalDocId <= 0 ||
            returnDoc.OriginalDocKind is not (InvDocKind.SalesInvoice or InvDocKind.PosSale))
            throw new InvalidOperationException("A sales return must reference a posted sales invoice or POS sale.");

        var originalKind = returnDoc.OriginalDocKind.Value;
        var originalKindCode = originalKind switch
        {
            InvDocKind.SalesInvoice => "SAL",
            InvDocKind.PosSale => "POS",
            _ => throw new InvalidOperationException("Unsupported sales-return source document kind.")
        };
        var notDeleted = "is_deleted = 0";

        string originalDocNo;
        long? originalPartyId;
        string originalPartyCode;
        string originalCurrency;
        decimal originalExchangeRate;
        decimal originalDiscountAmount;
        decimal originalExtraAmount;
        decimal originalPaidAmount;
        using (var original = connection.CreateCommand())
        {
            original.Transaction = transaction;
            original.CommandText = $"""
                SELECT doc_no, doc_kind, status, party_id, party_code, currency_code, exchange_rate, discount_amount, extra_amount, paid_amount
                FROM sales_documents
                WHERE doc_id = $originalId
                  AND (company_id = $company OR company_id = $guid)
                  AND {notDeleted}
                {(DatabaseRuntime.IsPostgreSql() ? "FOR UPDATE" : string.Empty)}
                """;
            Add(original, "$originalId", originalDocId);
            Add(original, "$company", Company);
            Add(original, "$guid", guidKey);
            using var reader = original.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("The original sales invoice was not found in the current company.");
            originalDocNo = reader.GetString(0);
            if (!string.Equals(reader.GetString(1), originalKindCode, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(reader.GetString(2), "Posted", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only a posted original sales invoice can be returned.");
            originalPartyId = reader.IsDBNull(3) ? null : Convert.ToInt64(reader.GetValue(3), CultureInfo.InvariantCulture);
            originalPartyCode = reader.IsDBNull(4) ? string.Empty : Convert.ToString(reader.GetValue(4), CultureInfo.InvariantCulture) ?? string.Empty;
            originalCurrency = CoCcy.Pick(reader.IsDBNull(5) ? null : Convert.ToString(reader.GetValue(5), CultureInfo.InvariantCulture));
            originalExchangeRate = reader.IsDBNull(6) ? 1m : Convert.ToDecimal(reader.GetValue(6), CultureInfo.InvariantCulture);
            originalDiscountAmount = reader.IsDBNull(7) ? 0m : Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture);
            originalExtraAmount = reader.IsDBNull(8) ? 0m : Convert.ToDecimal(reader.GetValue(8), CultureInfo.InvariantCulture);
            originalPaidAmount = reader.IsDBNull(9) ? 0m : Convert.ToDecimal(reader.GetValue(9), CultureInfo.InvariantCulture);
        }

        if (returnDoc.PartyId != originalPartyId ||
            !string.Equals(returnDoc.PartyCode ?? string.Empty, originalPartyCode, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(returnDoc.CurrencyCode, originalCurrency, StringComparison.OrdinalIgnoreCase) ||
            returnDoc.ExchangeRate != originalExchangeRate)
            throw new InvalidOperationException("The sales return must use the original invoice customer and currency.");

        if (!string.IsNullOrWhiteSpace(returnDoc.OriginalDocNo) &&
            !string.Equals(returnDoc.OriginalDocNo.Trim(), originalDocNo, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("The original sales invoice number does not match its document id.");

        var sourceLines = new Dictionary<int, (long? ItemId, string Unit, decimal Qty,
            decimal UnitPrice, decimal DiscountPct, string TaxCode, decimal TaxRate, string TaxMode, int? WarehouseId)>();
        using (var lines = connection.CreateCommand())
        {
            lines.Transaction = transaction;
            lines.CommandText = """
                SELECT line_no, item_id, unit, qty, unit_price, discount_pct,
                       tax_code, tax_rate, tax_calculation_mode, warehouse_id
                FROM sales_document_lines
                WHERE doc_id = $originalId
                ORDER BY line_no
                """;
            Add(lines, "$originalId", originalDocId);
            using var reader = lines.ExecuteReader();
            while (reader.Read())
            {
                var lineNo = Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture);
                sourceLines[lineNo] = (
                    reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    reader.IsDBNull(2) ? string.Empty : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                    Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture),
                    reader.IsDBNull(6) ? string.Empty : Convert.ToString(reader.GetValue(6), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(7), CultureInfo.InvariantCulture),
                    reader.IsDBNull(8) ? "Exclusive" : Convert.ToString(reader.GetValue(8), CultureInfo.InvariantCulture) ?? "Exclusive",
                    reader.IsDBNull(9) ? null : Convert.ToInt32(reader.GetValue(9), CultureInfo.InvariantCulture));
            }
        }

        if (sourceLines.Count == 0)
            throw new InvalidOperationException("The original sales invoice has no returnable lines.");

        var previouslyReturned = new Dictionary<int, decimal>();
        using (var returned = connection.CreateCommand())
        {
            returned.Transaction = transaction;
            returned.CommandText = $"""
                SELECT line.line_no, COALESCE(SUM(line.qty), 0)
                FROM sales_documents header
                INNER JOIN sales_document_lines line ON line.doc_id = header.doc_id
                WHERE (header.company_id = $company OR header.company_id = $guid)
                  AND header.doc_kind = 'SRT'
                  AND header.original_doc_id = $originalId
                  AND header.original_doc_kind = $originalKind
                  AND header.status = 'Posted'
                  AND {notDeleted.Replace("is_deleted", "header.is_deleted", StringComparison.Ordinal)}
                  AND header.doc_id <> $returnId
                  {NotReversedSalesReturn(connection, transaction, "header")}
                GROUP BY line.line_no
                """;
            Add(returned, "$company", Company);
            Add(returned, "$guid", guidKey);
            Add(returned, "$originalId", originalDocId);
            Add(returned, "$originalKind", originalKind.ToString());
            Add(returned, "$returnId", returnDoc.DocId);
            using var reader = returned.ExecuteReader();
            while (reader.Read())
                previouslyReturned[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        }

        if (returnDoc.Lines.Count == 0)
            throw new InvalidOperationException("A sales return requires at least one original invoice line.");
        if (returnDoc.Lines.GroupBy(line => line.LineNo).Any(group => group.Count() > 1))
            throw new InvalidOperationException("A sales return can contain each original invoice line only once.");

        var originalLinesSubtotal = sourceLines.Values.Sum(source =>
            CalculateSalesReturnLineSubtotal(
                source.Qty, source.UnitPrice, source.DiscountPct, source.TaxRate, source.TaxMode));
        var returnLinesSubtotal = returnDoc.Lines.Sum(line =>
            CalculateSalesReturnLineSubtotal(
                line.Qty, line.UnitPrice, line.DiscountPct, line.TaxRate, line.TaxCalculationMode));
        var expectedDiscount = originalLinesSubtotal == 0m ? 0m :
            decimal.Round(originalDiscountAmount * returnLinesSubtotal / originalLinesSubtotal, 4, MidpointRounding.AwayFromZero);
        var expectedExtra = originalLinesSubtotal == 0m ? 0m :
            decimal.Round(originalExtraAmount * returnLinesSubtotal / originalLinesSubtotal, 4, MidpointRounding.AwayFromZero);
        if (returnDoc.LinesDiscountAmount != expectedDiscount ||
            returnDoc.LinesExtraAmount != expectedExtra)
            throw new InvalidOperationException("The sales return must allocate the original invoice discount and extra charges proportionally.");
        if (returnDoc.PaidAmount < 0m || returnDoc.PaidAmount > returnDoc.GrandTotal)
            throw new InvalidOperationException("The sales return refund cannot exceed its credit note total.");

        // G18 (SAL-7010): a cash refund can only hand back money the
        // customer actually PAID toward the original invoice — real-money
        // allocations (RCV/PAY/INS sources) against it, less refunds
        // already paid out by earlier posted returns. Credit-note
        // allocations (SRT sources) are not cash and never raise the
        // refundable amount. When the invoice carries no allocations at
        // all (legacy rows), its stored paid_amount is the evidence.
        if (returnDoc.PaidAmount > 0m)
        {
            var refundableBase = originalPaidAmount;
            var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
            if (PartyLedger.TableExists(connection, transaction, provider, "payment_allocations")
                && PartyLedger.TableExists(connection, transaction, provider, "party_ledger"))
            {
                using var paidCmd = connection.CreateCommand();
                paidCmd.Transaction = transaction;
                paidCmd.CommandText = """
                    SELECT COUNT(*), COALESCE(SUM(a.amount), 0)
                    FROM payment_allocations a
                    INNER JOIN party_ledger l ON l.ledger_id = a.payment_ledger_id
                    WHERE a.company_id IN ($company, $guid) AND a.doc_table = 'SALES'
                      AND a.doc_id = $originalId AND l.doc_kind IN ('RCV', 'PAY', 'INS')
                    """;
                Add(paidCmd, "$company", Company);
                Add(paidCmd, "$guid", guidKey);
                Add(paidCmd, "$originalId", originalDocId);
                using var paidReader = paidCmd.ExecuteReader();
                if (paidReader.Read() && Convert.ToInt64(paidReader.GetValue(0), CultureInfo.InvariantCulture) > 0)
                    refundableBase = Convert.ToDecimal(paidReader.GetValue(1), CultureInfo.InvariantCulture);
            }

            decimal priorRefunds;
            using (var refunds = connection.CreateCommand())
            {
                refunds.Transaction = transaction;
                refunds.CommandText = $"""
                    SELECT COALESCE(SUM(paid_amount), 0)
                    FROM sales_documents
                    WHERE (company_id = $company OR company_id = $guid)
                      AND doc_kind = 'SRT' AND original_doc_id = $originalId
                      AND status = 'Posted' AND {notDeleted}
                      AND doc_id <> $returnId
                      {NotReversedSalesReturn(connection, transaction, "sales_documents")}
                    """;
                Add(refunds, "$company", Company);
                Add(refunds, "$guid", guidKey);
                Add(refunds, "$originalId", originalDocId);
                Add(refunds, "$returnId", returnDoc.DocId);
                priorRefunds = Convert.ToDecimal(refunds.ExecuteScalar(), CultureInfo.InvariantCulture);
            }

            var refundable = Math.Max(0m, refundableBase - priorRefunds);
            var refundCap = Math.Min(returnDoc.PostingTotal, refundable);
            if (returnDoc.PaidAmount > refundCap + 0.005m)
                throw new AppError(
                    ErrorCodes.AllocationExceedsOpenAmount,
                    $"The sales return refund {returnDoc.PaidAmount} exceeds the amount the customer paid toward invoice '{originalDocNo}' that has not already been refunded ({refundable}).",
                    returnDoc.PaidAmount.ToString(CultureInfo.InvariantCulture),
                    refundable.ToString(CultureInfo.InvariantCulture));
        }

        foreach (var line in returnDoc.Lines)
        {
            if (!sourceLines.TryGetValue(line.LineNo, out var source))
                throw new InvalidOperationException($"Return line {line.LineNo} does not exist on original invoice '{originalDocNo}'.");
            if (line.ItemId != source.ItemId ||
                !string.Equals(line.Unit ?? string.Empty, source.Unit, StringComparison.OrdinalIgnoreCase) ||
                line.UnitPrice != source.UnitPrice ||
                line.DiscountPct != source.DiscountPct ||
                !string.Equals(line.TaxCode ?? string.Empty, source.TaxCode, StringComparison.OrdinalIgnoreCase) ||
                line.TaxRate != source.TaxRate ||
                !string.Equals(line.TaxCalculationMode ?? "Exclusive", source.TaxMode, StringComparison.OrdinalIgnoreCase) ||
                line.WarehouseId != source.WarehouseId)
                throw new InvalidOperationException($"Return line {line.LineNo} must retain the original item, unit, price, discount and tax settings.");
            if (line.Qty <= 0m)
                throw new InvalidOperationException(
                    $"Return quantity for original line {line.LineNo} must be positive.");
            if (line.ReturnCondition is not ("Good" or "Quarantine" or "Damaged"))
                throw new InvalidOperationException($"Return line {line.LineNo} carries an unknown condition '{line.ReturnCondition}'.");
            // W6 (item 7): the cumulative cap — this return plus every
            // previously posted return against the same source line —
            // raises the cataloged SAL-7021, not a plain message.
            if (previouslyReturned.GetValueOrDefault(line.LineNo) + line.Qty > source.Qty)
                throw new AppError(
                    ErrorCodes.ReturnQuantityExceeded,
                    "The returned quantity exceeds the remaining returnable quantity on the source document line.",
                    line.LineNo.ToString(CultureInfo.InvariantCulture), originalDocNo);
        }
    }

    /// <summary>
    /// W6: shape validation for an authorized no-invoice (walk-in)
    /// return. There is no source document to validate against: the
    /// return must name the party it credits, carry at least one
    /// positive line, and be a pure credit note (no cash refund —
    /// there is no collected payment to hand back, and no invoice for
    /// the Part I settlement machinery to settle). Stock re-enters at
    /// the CURRENT valuation rate (StkPost finds no original document,
    /// so the engine's unlinked-receipt rule applies) and the GL takes
    /// the standard returns path (Dr Sales Returns / Cr Receivable).
    /// The SALES.RETURN.APPROVE authorization itself is enforced at
    /// creation (SrtRepo.CreateNoInvoiceReturn).
    /// </summary>
    private static void ValidateNoInvoiceSalesReturn(InvDoc returnDoc)
    {
        if (returnDoc.OriginalDocId is not null || returnDoc.OriginalDocKind is not null)
            throw new InvalidOperationException("A no-invoice return must not reference a source document; use the invoice return path instead.");
        if (returnDoc.PartyId is null or <= 0)
            throw new InvalidOperationException("A no-invoice return requires the customer it credits.");
        if (returnDoc.PaidAmount != 0m)
            throw new InvalidOperationException("A no-invoice return is a credit note only; it cannot carry a cash refund.");
        if (returnDoc.Lines.Count == 0)
            throw new InvalidOperationException("A no-invoice return requires at least one line.");
        foreach (var line in returnDoc.Lines)
        {
            if (line.Qty <= 0m)
                throw new InvalidOperationException($"Return line {line.LineNo} must have a positive quantity.");
            if (line.ReturnCondition is not ("Good" or "Quarantine" or "Damaged"))
                throw new InvalidOperationException($"Return line {line.LineNo} carries an unknown condition '{line.ReturnCondition}'.");
        }
    }

    /// <summary>
    /// W6: validation for a return sourced from a posted delivery note
    /// that has NOT been invoiced yet. The delivery is the source of
    /// truth for party / currency / lines; cumulative returned
    /// quantity per delivery line is capped exactly like the invoice
    /// path (SAL-7021). A delivery that has since been invoiced is
    /// refused here — its returns belong to the invoice (returning
    /// against the delivery as well would double-relieve 1215).
    /// Delivery returns carry no tax (nothing was billed) and no
    /// header discount/extra allocation.
    /// </summary>
    private static void ValidateDeliverySalesReturn(
        DbConnection connection,
        DbTransaction transaction,
        string guidKey,
        InvDoc returnDoc)
    {
        if (returnDoc.OriginalDocId is not long deliveryId || deliveryId <= 0)
            throw new InvalidOperationException("A delivery-sourced return must reference its source delivery.");
        var notDeleted = "is_deleted = 0";

        string deliveryDocNo;
        long? deliveryPartyId;
        string deliveryCurrency;
        decimal deliveryExchangeRate;
        using (var delivery = connection.CreateCommand())
        {
            delivery.Transaction = transaction;
            delivery.CommandText = $"""
                SELECT doc_no, status, party_id, currency_code, exchange_rate
                FROM sales_documents
                WHERE doc_id = $deliveryId AND doc_kind = 'DLV'
                  AND (company_id = $company OR company_id = $guid)
                  AND {notDeleted}
                {(DatabaseRuntime.IsPostgreSql() ? "FOR UPDATE" : string.Empty)}
                """;
            Add(delivery, "$deliveryId", deliveryId);
            Add(delivery, "$company", Company);
            Add(delivery, "$guid", guidKey);
            using var reader = delivery.ExecuteReader();
            if (!reader.Read())
                throw new InvalidOperationException("The source delivery was not found in the current company.");
            deliveryDocNo = reader.GetString(0);
            if (!string.Equals(reader.GetString(1), "Posted", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Only a posted delivery can be returned.");
            deliveryPartyId = reader.IsDBNull(2) ? null : Convert.ToInt64(reader.GetValue(2), CultureInfo.InvariantCulture);
            deliveryCurrency = CoCcy.Pick(reader.IsDBNull(3) ? null : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture));
            deliveryExchangeRate = reader.IsDBNull(4) ? 1m : Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture);
        }

        // Invoiced since delivery? A posted SAL whose document_links
        // name this delivery as source means the goods are billed —
        // returns must go against that invoice instead.
        using (var billed = connection.CreateCommand())
        {
            billed.Transaction = transaction;
            billed.CommandText = """
                SELECT COUNT(*)
                FROM document_links link
                INNER JOIN sales_documents invoice
                    ON invoice.doc_id = link.target_doc_id AND invoice.doc_kind = 'SAL'
                WHERE link.source_doc_id = $deliveryId AND link.source_doc_kind = 'DLV'
                  AND link.target_doc_kind = 'SAL' AND invoice.status = 'Posted'
                """;
            Add(billed, "$deliveryId", deliveryId);
            if (Convert.ToInt64(billed.ExecuteScalar() ?? 0, CultureInfo.InvariantCulture) > 0)
                throw new InvalidOperationException(
                    $"Delivery '{deliveryDocNo}' has already been invoiced; return the goods against the invoice instead.");
        }

        if (returnDoc.PartyId != deliveryPartyId ||
            !string.Equals(returnDoc.CurrencyCode, deliveryCurrency, StringComparison.OrdinalIgnoreCase) ||
            returnDoc.ExchangeRate != deliveryExchangeRate)
            throw new InvalidOperationException("The delivery return must use the delivery's customer and currency.");
        if (returnDoc.PaidAmount != 0m)
            throw new InvalidOperationException("A delivery return cannot carry a cash refund; nothing was collected against the delivery.");
        if (returnDoc.PostingTaxAmount != 0m || returnDoc.Lines.Any(line => line.TaxRate != 0m || line.LineTax != 0m))
            throw new InvalidOperationException("A delivery return carries no tax; the delivery was never billed.");
        if (returnDoc.LinesDiscountAmount != 0m || returnDoc.LinesExtraAmount != 0m)
            throw new InvalidOperationException("A delivery return cannot carry header discount or extra charges.");

        var sourceLines = new Dictionary<int, (long? ItemId, string Unit, decimal Qty, int? WarehouseId)>();
        using (var lines = connection.CreateCommand())
        {
            lines.Transaction = transaction;
            lines.CommandText = """
                SELECT line_no, item_id, unit, qty, warehouse_id
                FROM sales_document_lines
                WHERE doc_id = $deliveryId
                ORDER BY line_no
                """;
            Add(lines, "$deliveryId", deliveryId);
            using var reader = lines.ExecuteReader();
            while (reader.Read())
            {
                sourceLines[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] = (
                    reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1), CultureInfo.InvariantCulture),
                    reader.IsDBNull(2) ? string.Empty : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty,
                    Convert.ToDecimal(reader.GetValue(3), CultureInfo.InvariantCulture),
                    reader.IsDBNull(4) ? null : Convert.ToInt32(reader.GetValue(4), CultureInfo.InvariantCulture));
            }
        }
        if (sourceLines.Count == 0)
            throw new InvalidOperationException("The source delivery has no returnable lines.");

        var previouslyReturned = new Dictionary<int, decimal>();
        using (var returned = connection.CreateCommand())
        {
            returned.Transaction = transaction;
            returned.CommandText = $"""
                SELECT line.line_no, COALESCE(SUM(line.qty), 0)
                FROM sales_documents header
                INNER JOIN sales_document_lines line ON line.doc_id = header.doc_id
                WHERE (header.company_id = $company OR header.company_id = $guid)
                  AND header.doc_kind = 'SRT'
                  AND header.return_source_kind = 'DLV'
                  AND header.original_doc_id = $deliveryId
                  AND header.status = 'Posted'
                  AND {notDeleted.Replace("is_deleted", "header.is_deleted", StringComparison.Ordinal)}
                  AND header.doc_id <> $returnId
                GROUP BY line.line_no
                """;
            Add(returned, "$company", Company);
            Add(returned, "$guid", guidKey);
            Add(returned, "$deliveryId", deliveryId);
            Add(returned, "$returnId", returnDoc.DocId);
            using var reader = returned.ExecuteReader();
            while (reader.Read())
                previouslyReturned[Convert.ToInt32(reader.GetValue(0), CultureInfo.InvariantCulture)] =
                    Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture);
        }

        if (returnDoc.Lines.Count == 0)
            throw new InvalidOperationException("A delivery return requires at least one delivery line.");
        if (returnDoc.Lines.GroupBy(line => line.LineNo).Any(group => group.Count() > 1))
            throw new InvalidOperationException("A delivery return can contain each delivery line only once.");
        foreach (var line in returnDoc.Lines)
        {
            if (!sourceLines.TryGetValue(line.LineNo, out var source))
                throw new InvalidOperationException($"Return line {line.LineNo} does not exist on delivery '{deliveryDocNo}'.");
            if (line.ItemId != source.ItemId ||
                !string.Equals(line.Unit ?? string.Empty, source.Unit, StringComparison.OrdinalIgnoreCase) ||
                line.WarehouseId != source.WarehouseId)
                throw new InvalidOperationException($"Return line {line.LineNo} must retain the original item, unit and warehouse of delivery '{deliveryDocNo}'.");
            if (line.Qty <= 0m)
                throw new InvalidOperationException($"Return quantity for delivery line {line.LineNo} must be positive.");
            if (line.ReturnCondition is not ("Good" or "Quarantine" or "Damaged"))
                throw new InvalidOperationException($"Return line {line.LineNo} carries an unknown condition '{line.ReturnCondition}'.");
            if (previouslyReturned.GetValueOrDefault(line.LineNo) + line.Qty > source.Qty)
                throw new AppError(
                    ErrorCodes.ReturnQuantityExceeded,
                    "The returned quantity exceeds the remaining returnable quantity on the source document line.",
                    line.LineNo.ToString(CultureInfo.InvariantCulture), deliveryDocNo);
        }
    }

    /// <summary>
    /// W6 posting gates for a sales return (skipped for POS-context
    /// returns and generated full reversals by the caller):
    /// inspection — a return with any Quarantine / Damaged line, or at
    /// / over the company amount threshold, must carry a recorded
    /// inspection decision (SAL-7022); approval — when the company
    /// flag (srt_return_settings.approval_required, shared-flag note:
    /// W23's parallel settings work must reuse this same flag rather
    /// than seed a second one) is ON, the return must be Approved by
    /// a SALES.RETURN.APPROVE holder before posting.
    /// </summary>
    private static void EnforceSalesReturnGates(DbConnection connection, DbTransaction tx, InvDoc doc)
    {
        var settings = SrtRepo.ReadSettings(connection, tx);
        var needsInspection = doc.Lines.Any(line => line.ReturnCondition is "Quarantine" or "Damaged")
            || (settings.InspectionAmountThreshold is decimal threshold && doc.PostingTotal >= threshold);
        if (needsInspection && !string.Equals(doc.InspectionStatus, "Inspected", StringComparison.OrdinalIgnoreCase))
            throw new AppError(
                ErrorCodes.ReturnInspectionRequired,
                "This return requires an inspection decision before it can be posted.",
                doc.DocNo);
        if (settings.ApprovalRequired && !string.Equals(doc.ApprovalStatus, "Approved", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"Sales return '{doc.DocNo}' must be approved by a holder of {PermCat.Sales.ReturnApprove} before posting (current approval state: '{doc.ApprovalStatus}').");
    }

    private static decimal CalculateSalesReturnLineSubtotal(
        decimal quantity,
        decimal unitPrice,
        decimal discountPct,
        decimal taxRate,
        string taxCalculationMode)
    {
        var gross = quantity * unitPrice;
        var discounted = decimal.Round(
            gross - gross * (discountPct / 100m),
            4,
            MidpointRounding.AwayFromZero);
        if (taxRate <= 0m ||
            !string.Equals(taxCalculationMode, "Inclusive", StringComparison.OrdinalIgnoreCase))
            return discounted;

        return decimal.Round(
            discounted / (1m + taxRate / 100m),
            4,
            MidpointRounding.AwayFromZero);
    }

    public static bool IsDeliveryLinkedSalesInvoice(long invoiceDocId)
    {
        var connectionString = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(connectionString);
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(1)
            FROM document_links
            WHERE target_doc_id = $invoiceId
              AND target_doc_kind = 'SAL'
              AND source_doc_kind = 'DLV';
            """;
        Add(command, "$invoiceId", invoiceDocId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    private static InvDocKind? ParseDocKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return Enum.TryParse<InvDocKind>(value, ignoreCase: true, out var kind) ? kind : null;
    }

    /// <summary>Reads the valid_till column (migration 032, TEXT date)
    /// selected by Load. A missing/unparseable value is reported through
    /// the error catalog like the other tolerant readers and loads as
    /// null rather than failing the whole document open.</summary>
    private static DateTime? ParseValidTill(DbDataReader reader)
    {
        try
        {
            var ord = reader.GetOrdinal("valid_till");
            if (reader.IsDBNull(ord)) return null;
            var value = reader.GetValue(ord);
            return value switch
            {
                DateTime dt => dt,
                DateOnly d => d.ToDateTime(TimeOnly.MinValue),
                _ => DateTime.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
                    ? parsed
                    : null
            };
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.InventoryOperationFailed, ex, "InvRepo.ParseValidTill");
            return null;
        }
    }
}

internal static class InvDocKindExt
{
    public static bool IsSales(this InvDocKind kind)
        => kind is InvDocKind.SalesInvoice or InvDocKind.SalesReturn or InvDocKind.PosSale or InvDocKind.Quotation;
}

/// <summary>
/// The kind → effects policy for the invoice posting path (Fix Phase
/// Step 5, sweep I-2). ONE definition, enforced inside
/// <see cref="InvRepo.Post"/> at the repository layer, so no caller can
/// post a kind into effects it must not have. The full matrix is in
/// docs/FIX_PHASE_STEP1.md §3.
///
/// - SalesInvoice / PosSale: GL + party ledger (customer debit) + stock
///   out + settlement of money collected at posting + credit guard.
/// - SalesReturn: GL + party ledger (customer credit) + stock in. A
///   return is not a payment: no settlement, and it never blocks on the
///   credit guard (it reduces exposure).
/// - PurchaseInvoice: GL + party ledger (supplier credit) + stock in +
///   settlement + credit guard (supplier exposure, as before Step 5).
/// - PurchaseReturn: mirror of SalesReturn on the supplier side.
/// - StockIn / StockOut: stock ONLY — NO journal voucher and NO party
///   ledger (owner rule, 2026-11-24 16:06: stock entry/exit documents
///   post to INVENTORY ONLY, with no journal voucher). Quantities and stock values
///   still update through StkPost exactly as before; only the GL leg is
///   absent. A stock document is not a receivable/payable either,
///   whatever party text was typed on it (before Step 5 these credited
///   a supplier; until the owner rule they also carried a GL mapping —
///   Dr Inventory/Cr Purchases and Dr COGS/Cr Inventory — now removed).
/// - OpeningStock: stock ONLY at cost (Man 2026-12-26) — NO
///   journal voucher. The inventory value already sits in the
///   opening journal among every account balance; a second
///   voucher would double-count it. No party ledger, no
///   settlement, no tax, and item-card prices never change.
/// - Quotation: NO effects at all. Posting a quotation only advances
///   its status; it must never create a receivable, a GL sales entry,
///   a stock deduction or a settlement (sweep I-2). Quotations/orders
///   of the commercial chain (CommercialDocKinds QUO/SO/PO/…) do not
///   flow through InvRepo at all — CommercialDocumentRepository already
///   guards them the same way (QUO/SO post with no side effects).
/// - StockTransfer / InventoryCount: NO generic effects — Post routes
///   them to their dedicated engines BEFORE the generic flow (Step 9,
///   closing Step 5 flag F-1): StkPost.PostTransfer (two-sided,
///   value-conserving) and StkPost.PostCount (delta-based), the same
///   engines the warehouse windows use. Step 5 blocked them here with
///   ACC-5014 because the generic flow fabricated stock for both (a
///   transfer created qty-in from nothing; a count added the full
///   counted quantity instead of the delta, I-6/I-7); with the route
///   in place the block is gone and the kinds simply have no
///   GL / party-ledger / generic-stock effect of their own.
/// </summary>
/// <summary>
/// The POS context of one posting (Build POS 066): the session the
/// document belongs to (null = an explicitly enabled session-less
/// sale) and the tenders that settle it. Sales carry positive applied
/// amounts summing to the bill total; returns carry NEGATIVE refund
/// amounts summing to the return total. Supplied by PosPosting — the
/// till path — and enforced by InvRepo.Post inside its transaction.
/// </summary>
public sealed record PosPostingContext(
    Guid? SessionId,
    IReadOnlyList<ShouTech.Domain.Entities.PosTender> Tenders,
    // W9 exchange: the part of the sale's on-account tender that is a
    // consumed return credit (the exchange return's own credit leg is
    // its offset), not party credit — see PosTenderMath.
    decimal ExchangeCredit = 0m);

public static class InvPostingPolicy
{
    /// <summary>Behavioral invoice-type matrix (P0-1): every kind
    /// declares its stock direction (+1 in, -1 out, 0 none/move),
    /// GL, party-ledger, tax and settlement effects and its sign
    /// against the party. Posting reads this matrix; no kind is a
    /// name only. See docs/INVOICE_FAMILY.md.</summary>
    public sealed record Effects(
        bool Gl, bool PartyLedger, bool Stock, bool Settlement, bool CreditGuard, bool Blocked,
        int StockDirection = 0, bool Tax = false, int Sign = 0);

    private static readonly Effects None = new(false, false, false, false, false, false);
    private static readonly Effects BlockedHere = new(false, false, false, false, false, true);

    public static Effects For(InvDocKind kind) => kind switch
    {
        InvDocKind.SalesInvoice => new Effects(true, true, true, true, true, false, -1, true, 1),
        InvDocKind.PosSale => new Effects(true, true, true, true, true, false, -1, true, 1),
        InvDocKind.SalesReturn => new Effects(true, true, true, false, false, false, 1, true, -1),
        InvDocKind.PurchaseInvoice => new Effects(true, true, true, true, true, false, 1, true, 1),
        InvDocKind.PurchaseReturn => new Effects(true, true, true, false, false, false, -1, true, -1),
        InvDocKind.StockIn => new Effects(false, false, true, false, false, false, 1),
        InvDocKind.StockOut => new Effects(false, false, true, false, false, false, -1),
        InvDocKind.OpeningStock => new Effects(false, false, true, false, false, false, 1),
        InvDocKind.Quotation => new Effects(false, false, false, false, false, false, 0, true, 0),
        // Routed to the dedicated engines at the top of
        // InvRepo.Post — no generic effects, and NOT blocked.
        InvDocKind.StockTransfer => None,
        InvDocKind.InventoryCount => None,
        _ => BlockedHere
    };

    /// <summary>Matrix guard run before posting: a kind with no tax
    /// effect must carry no tax amount, a kind with no settlement
    /// must carry no payment allocation, and a commercial kind's
    /// total must be positive (Man's cash/credit rule).</summary>
    public static void Validate(InvDoc doc)
    {
        var fx = For(doc.Kind);
        if (fx.Blocked)
            throw new InvalidOperationException($"Document kind {doc.Kind} has no posting behavior.");
        if (!fx.Tax && doc.PostingTaxAmount != 0m)
            throw new InvalidOperationException(
                $"A {doc.Kind} document carries no tax, but tax amount {doc.PostingTaxAmount} is present.");
        if (!fx.Settlement && doc.PaymentAllocations.Count > 0)
            throw new InvalidOperationException(
                $"A {doc.Kind} document has no settlement leg for payment allocations.");
        if (fx.Sign != 0 && doc.PostingTotal <= 0m)
            throw new InvalidOperationException(
                $"A {doc.Kind} document total must be greater than zero.");
        if (doc.InsuranceAmount < 0m)
            throw new InvalidOperationException("Insurance amount cannot be negative.");
    }
}
