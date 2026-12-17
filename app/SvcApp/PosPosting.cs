using System;
using System.Collections.Generic;
using System.Data.Common;
using System.Globalization;
using System.Linq;
using Microsoft.Data.Sqlite;
using Npgsql;
using ShouTech.App.Reporting.Invoices;
using ShouTech.Domain;
using ShouTech.Domain.Entities;
using ShouTech.Infrastructure;

namespace ShouTech.App.Services;

/// <summary>
/// The POS posting orchestrator (Build POS 066, docs/BUILD_POS.md).
/// A POS sale and a POS return post through the SAME verified engine
/// as every other commercial document — InvRepo.Post (real GL step 3,
/// party settlement step 4, stored totals step 5, engine valuation
/// steps 6/11, batch/serial 054) — extended, never forked:
///   * CompleteSale stamps the document's paid_amount from the
///     collected tenders (cash + card), so step 4's settlement writes
///     exactly the collected part and the on-account remainder stays
///     on the party ledger; the tenders and the session link are
///     written by InvRepo inside the posting transaction.
///   * CreatePosReturn builds a SalesReturn linked to the original
///     POS bill (original_doc_id), with header discount/extra and the
///     refund allocated PRO-RATA (the step-5 symmetric shape), posts
///     it through the same path, then partially un-settles the
///     original in one transaction: the at-posting settlement is
///     mirrored for the refunded part, the allocation is reduced,
///     and the original's paid_amount falls by the refund — the
///     partial analogue of ReversePostedInvoice's full un-settle.
/// </summary>
public static class PosPosting
{
    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;

    /// <summary>Service-layer authority for correcting/returning a
    /// posted POS bill. A manager correction (searched invoice found
    /// wrong) requires POS.INVOICE.CORRECT and a non-empty reason;
    /// an ordinary customer return requires POS.INVOICE.REFUND.
    /// Enforced here when the window supplies its session predicate;
    /// a null predicate is the trusted internal/test path. Refusals
    /// are audited (AccessDenied) before throwing.</summary>
    private static void GuardReturnAuthority(
        PosOriginalBill original, string reason, string userId,
        Func<string, bool>? hasPermission, bool managerCorrection)
    {
        if (managerCorrection && string.IsNullOrWhiteSpace(reason))
            throw new AppError(ErrorCodes.PosReturnOriginalInvalid,
                "A manager correction of a POS invoice requires a reason.");
        if (hasPermission is null && !managerCorrection) return;
        var required = managerCorrection
            ? PermCat.Pos.InvoiceCorrect
            : PermCat.Pos.InvoiceRefund;
        if (hasPermission is not null && hasPermission(required)) return;
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (!string.IsNullOrWhiteSpace(cs))
                DocEvents.RecordStandalone(
                    DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite",
                    cs, Company, "SALES", "POS", original.DocId, original.DocNo,
                    DocEventTypes.AccessDenied, userId ?? string.Empty,
                    $"permission={required}");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "PosPosting.GuardReturnAuthority");
        }
        throw new AppError(ErrorCodes.PermissionDenied,
            managerCorrection
                ? $"Correcting a POS invoice requires the manager permission '{required}'."
                : $"Returning a POS invoice requires the '{required}' permission.",
            required);
    }

    /// <summary>Mints the idempotency key for one checkout attempt
    /// (migration 159). The till mints it when a cart starts, the
    /// persisted cart draft carries it across a crash/close, and the
    /// posted sale keeps it — so every retry of that attempt names
    /// the same document.</summary>
    public static string NewIdempotencyKey() => "POS-" + Guid.NewGuid().ToString("N");

    /// <summary>Completes a POS sale: validates the tenders against
    /// the cart total (pure math, POS-1004), saves the draft, captures
    /// batch/serial, and posts with the POS context. Returns the
    /// posted document (with its journal number).
    ///
    /// Idempotent per checkout attempt (migration 159): the attempt's
    /// key (doc.PosIdempotencyKey, minted here when absent) is
    /// stamped on the draft document under a partial unique index.
    /// A retry with the same key returns the already-posted sale
    /// instead of posting a second one, and a retry after a crash
    /// between SaveDraft and Post adopts that same draft document
    /// (same doc id/number) and posts it. A key naming a cancelled
    /// or still-posting document is refused POS-1020 rather than
    /// guessed at.</summary>
    public static InvDoc CompleteSale(
        InvDoc doc, Guid? sessionId, IReadOnlyList<PosTender> tenders,
        string userId, Func<InvDoc, IReadOnlyDictionary<int, LineBatchSerialCapture>?> captureBatchSerial,
        decimal exchangeCredit = 0m)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentNullException.ThrowIfNull(tenders);
        if (doc.Kind is not (InvDocKind.PosSale or InvDocKind.SalesInvoice))
            throw new InvalidOperationException("CompleteSale only posts POS sales (or sales invoices for terminals bound to SAL).");

        var key = string.IsNullOrWhiteSpace(doc.PosIdempotencyKey)
            ? NewIdempotencyKey()
            : doc.PosIdempotencyKey.Trim();
        if (key.Length > 128)
            throw new AppError(ErrorCodes.PosIdempotencyConflict,
                "The checkout attempt key is too long.", key[..32]);
        doc.PosIdempotencyKey = key;

        // Retry resolution BEFORE tender validation: a posted sale
        // is returned as-is even if the retry's tender split was
        // re-entered differently — the original posting is the truth.
        var existing = FindByIdempotencyKey(key);
        if (existing is not null)
        {
            if (existing.Value.Status == InvDocStatus.Posted)
                return LoadExisting(existing.Value, key);
            if (existing.Value.Status != InvDocStatus.Draft)
                throw new AppError(ErrorCodes.PosIdempotencyConflict,
                    $"Checkout attempt {key} already produced document {existing.Value.DocNo} in status {existing.Value.Status}; it cannot be completed again. Clear the cart to start a new sale.",
                    existing.Value.DocNo);
            // Crash/cancel between SaveDraft and Post: adopt the
            // same draft document so the retry posts THAT document,
            // never a twin. The stored kind wins (a terminal rebound
            // POS<->SAL since the crash must not fork the document).
            doc.DocId = existing.Value.DocId;
            doc.DocNo = existing.Value.DocNo;
            doc.Kind = existing.Value.Kind;
            doc.Status = InvDocStatus.Draft;
        }

        PosTenderMath.ValidateSaleTenders(doc.GrandTotal, tenders, doc.PartyId is not null, exchangeCredit,
            PosTenderMath.DecimalsForCurrency(doc.CurrencyCode));
        doc.PaidAmount = PosTenderMath.CollectedAmount(tenders);
        // The document's single PaymentMethod stays meaningful for the
        // legacy readers: Card when any card tender exists, Credit
        // when the whole bill is on account, else Cash. The GL split
        // itself comes from the tenders (InvRepo.ValidatePosContext).
        doc.PaymentMethod = PosTenderMath.CardApplied(tenders) > 0 ? InvPaymentMethod.Card
            : doc.PaidAmount == 0 ? InvPaymentMethod.Credit
            : InvPaymentMethod.Cash;
        InvRepo.SaveDraft(doc);
        var stamped = StampIdempotencyKey(doc, key);
        if (stamped is not null) return stamped; // a concurrent twin won; its posted sale is the result
        var captures = captureBatchSerial(doc);
        if (captures is null) return doc; // capture cancelled by the cashier; draft + key stand for the retry
        try
        {
            InvRepo.Post(doc.DocId, doc.Kind, userId, captures,
                new PosPostingContext(sessionId, tenders, exchangeCredit));
        }
        catch (Exception)
        {
            // Ambiguous failure: if the posting actually committed,
            // the retry contract is to return that sale, not to
            // surface an error that invites a duplicate re-entry.
            var after = FindByIdempotencyKey(key);
            if (after is { Status: InvDocStatus.Posted })
                return LoadExisting(after.Value, key);
            throw;
        }
        var posted = InvRepo.Load(doc.DocId, doc.Kind) ?? doc;
        posted.PosIdempotencyKey = key;
        PosSyncEngine.EnqueuePosted(posted, "POS_SALE");
        _ = PosSyncEngine.ProcessDueAsync();
        return posted;
    }

    private readonly record struct IdempotentDoc(long DocId, InvDocKind Kind, string DocNo, InvDocStatus Status);

    private static InvDoc LoadExisting(IdempotentDoc existing, string key)
    {
        var loaded = InvRepo.Load(existing.DocId, existing.Kind)
            ?? throw new AppError(ErrorCodes.PosIdempotencyConflict,
                $"Checkout attempt {key} produced document {existing.DocNo}, which could not be reloaded.",
                existing.DocNo);
        loaded.PosIdempotencyKey = key;
        return loaded;
    }

    /// <summary>The document a checkout-attempt key already names in
    /// the current company, or null. Null also on a pre-159 database
    /// (column absent): posting then behaves exactly as before, and
    /// the shipped migration is what turns idempotency on.</summary>
    private static IdempotentDoc? FindByIdempotencyKey(string key)
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.ColumnExists(connection, null, provider, "sales_documents", "pos_idempotency_key"))
            return null;
        using var cmd = connection.CreateCommand();
        // Dual company key (code or GUID), the InvRepo pattern.
        cmd.CommandText = """
            SELECT doc_id, doc_kind, doc_no, status FROM sales_documents
            WHERE pos_idempotency_key=$key AND is_deleted=0
              AND company_id IN ($company, (SELECT company_id FROM companies WHERE company_code=$company));
            """;
        Add(cmd, "$key", key);
        Add(cmd, "$company", Company);
        using var reader = cmd.ExecuteReader();
        if (!reader.Read()) return null;
        var kind = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) switch
        {
            "SAL" => InvDocKind.SalesInvoice,
            "SRT" => InvDocKind.SalesReturn,
            _ => InvDocKind.PosSale
        };
        var status = (Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture) ?? string.Empty)
            .ToUpperInvariant() switch
        {
            "POSTED" => InvDocStatus.Posted,
            "POSTING" => InvDocStatus.Posting,
            "CANCELLED" => InvDocStatus.Cancelled,
            _ => InvDocStatus.Draft
        };
        return new IdempotentDoc(
            Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture), kind,
            Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty, status);
    }

    /// <summary>Stamps the attempt key on the saved draft under the
    /// partial unique index. Returns the winner's posted sale when a
    /// concurrent twin attempt stamped first (this attempt's orphan
    /// draft is soft-deleted so no stray draft survives), or null
    /// when this document owns the key and posting may proceed.</summary>
    private static InvDoc? StampIdempotencyKey(InvDoc doc, string key)
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        var provider = DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite";
        if (!PartyLedger.ColumnExists(connection, null, provider, "sales_documents", "pos_idempotency_key"))
            return null; // pre-159 database: legacy behaviour, see FindByIdempotencyKey
        try
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE sales_documents SET pos_idempotency_key=$key
                WHERE doc_id=$id AND is_deleted=0
                  AND (pos_idempotency_key IS NULL OR pos_idempotency_key=$key);
                """;
            Add(cmd, "$key", key);
            Add(cmd, "$id", doc.DocId);
            if (cmd.ExecuteNonQuery() == 1) return null;
        }
        catch (Exception ex) when (IsUniqueViolation(ex))
        {
            // The unique index refused: another document owns the key.
        }
        var winner = FindByIdempotencyKey(key);
        if (winner is null || winner.Value.DocId == doc.DocId)
            throw new AppError(ErrorCodes.PosIdempotencyConflict,
                $"Checkout attempt {key} could not be stamped on document {doc.DocNo}.", doc.DocNo);
        // This attempt's draft is an orphan twin: remove it from the
        // live documents so it can never be posted by hand later.
        using (var del = connection.CreateCommand())
        {
            del.CommandText = "UPDATE sales_documents SET is_deleted=1 WHERE doc_id=$id AND status='Draft';";
            Add(del, "$id", doc.DocId);
            del.ExecuteNonQuery();
        }
        if (winner.Value.Status == InvDocStatus.Posted)
            return LoadExisting(winner.Value, key);
        throw new AppError(ErrorCodes.PosIdempotencyConflict,
            $"Checkout attempt {key} is already in progress as document {winner.Value.DocNo} ({winner.Value.Status}); retry to receive that sale.",
            winner.Value.DocNo);
    }

    private static bool IsUniqueViolation(Exception ex) => ex switch
    {
        SqliteException sqlite => sqlite.SqliteErrorCode == 19, // SQLITE_CONSTRAINT
        PostgresException pg => pg.SqlState == "23505",          // unique_violation
        _ => false
    };

    /// <summary>The two posted documents of one POS exchange (W9).</summary>
    public sealed record PosExchangeResult(InvDoc ReturnDoc, InvDoc SaleDoc, string ExchangeRef, decimal Net);

    /// <summary>
    /// A POS exchange (sales cycle W9): return lines off a completed
    /// bill AND a new sale in one flow, settled on the NET.
    ///
    /// Document model (chosen): an exchange is TWO documents — the
    /// SRT return and the POS sale — each posted through the existing
    /// verified paths (CreatePosReturn / CompleteSale, each in its
    /// own posting transaction; the InvRepo architecture posts one
    /// document per transaction, so a single cross-document
    /// transaction does not exist to reuse). Both documents are
    /// stamped with the same exchange_ref (migration 104) so the
    /// pair is one auditable flow. If the sale leg fails after the
    /// return posted, the return stands as an ordinary POS return —
    /// a true, complete document, never a half-exchange.
    ///
    /// Netting: net = new sale total − return total.
    ///   * The return's refund is ONLY the negative-net excess
    ///     (cashRefund / cardRefund, magnitudes summing to −net when
    ///     net &lt; 0, both zero otherwise); the consumed part of the
    ///     return rides as the return's on-account remainder — the
    ///     existing partial-return shape.
    ///   * The new sale is tendered with an on-account "exchange
    ///     credit" tender equal to the consumed return value, plus
    ///     <paramref name="netTenders"/> settling the positive net.
    ///     The credit is not party credit (PosTenderMath carries it
    ///     as exchangeCredit): its GL receivable leg is offset by
    ///     the return's own credit leg, and for a named party the
    ///     return's ledger credit and the sale's ledger debit net on
    ///     the party ledger. Drawer math nets too: the session's
    ///     cash tenders sum to exactly the net cash movement.
    /// </summary>
    public static PosExchangeResult CompleteExchange(
        PosOriginalBill original, IReadOnlyDictionary<int, decimal> qtyByLineNo,
        InvDoc newSale, IReadOnlyList<PosTender> netTenders,
        decimal cashRefund, decimal cardRefund, Guid? sessionId,
        string reason, string userId,
        Func<InvDoc, IReadOnlyDictionary<int, LineBatchSerialCapture>?> captureBatchSerial,
        decimal pointsRefund = 0m, string? idempotencyKey = null,
        Func<string, bool>? hasPermission = null, bool managerCorrection = false)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(newSale);
        GuardReturnAuthority(original, reason, userId, hasPermission, managerCorrection);
        // Idempotent per exchange attempt: the return and sale legs
        // carry derived keys, so a retry after either leg posted
        // returns those documents instead of posting twins, and the
        // exchange reference is derived from the attempt key.
        var exchangeKey = string.IsNullOrWhiteSpace(idempotencyKey)
            ? NewIdempotencyKey() : idempotencyKey.Trim();
        if (exchangeKey.Length > 120)
            throw new AppError(ErrorCodes.PosIdempotencyConflict,
                "The exchange attempt key is too long.", exchangeKey[..32]);
        if (string.IsNullOrWhiteSpace(newSale.PosIdempotencyKey))
            newSale.PosIdempotencyKey = exchangeKey + "-S";
        ArgumentNullException.ThrowIfNull(netTenders);
        if (newSale.Kind is not (InvDocKind.PosSale or InvDocKind.SalesInvoice))
            throw new InvalidOperationException("An exchange's new document must be a POS sale (or a sales invoice for terminals bound to SAL).");
        if (newSale.Lines.Count == 0)
            throw new AppError(ErrorCodes.PosTenderInvalid, "An exchange needs at least one new sale line; a plain return is not an exchange.");
        // The exchange is with the original bill's customer (or the
        // same walk-in): the sale inherits the original's party.
        newSale.PartyId = original.PartyId;
        newSale.PartyCode = original.PartyCode ?? string.Empty;
        newSale.PartyName = original.PartyName ?? string.Empty;

        // 1) The return leg. Its total decides the net, so it posts
        // first with only the excess refunded (validated below once
        // the real total is known — the refund split the cashier
        // entered is checked against the posted total, and a split
        // that exceeds the excess is refused BEFORE the sale leg).
        var returnDoc = CreatePosReturn(original, qtyByLineNo, cashRefund, cardRefund,
            sessionId, reason, userId, captureBatchSerial, pointsRefund, exchangeKey + "-R",
            hasPermission, managerCorrection);
        if (returnDoc.Status != InvDocStatus.Posted) return new PosExchangeResult(returnDoc, newSale, string.Empty, 0m); // capture cancelled; draft stands

        var returnTotal = returnDoc.GrandTotal;
        var net = PosTenderMath.ExchangeNet(newSale.GrandTotal, returnTotal);
        var refundGiven = PosTenderMath.Round(cashRefund + cardRefund + pointsRefund);
        var expectedRefund = net < 0 ? -net : 0m;
        if (refundGiven != expectedRefund)
        {
            // The return already posted as an ordinary return with
            // the cashier's split; refuse the sale leg rather than
            // pretend the pair netted.
            throw new AppError(ErrorCodes.PosTenderMismatch,
                $"The refunded {refundGiven} does not equal the exchange excess {expectedRefund} (return {returnTotal}, new sale {newSale.GrandTotal}); the return {returnDoc.DocNo} stands as a plain return and no exchange sale was posted.");
        }
        var consumedCredit = PosTenderMath.Round(returnTotal - refundGiven);
        if (consumedCredit > PosTenderMath.Round(newSale.GrandTotal))
            throw new AppError(ErrorCodes.PosTenderMismatch,
                "The consumed return credit exceeds the new sale total; the exchange cannot net.");

        // 2) The sale leg: exchange-credit tender + the net tenders.
        var saleTenders = new List<PosTender>();
        if (consumedCredit > 0)
            saleTenders.Add(new PosTender { TenderType = PosTenderTypes.OnAccount, Amount = consumedCredit });
        saleTenders.AddRange(netTenders);
        var postedSale = CompleteSale(newSale, sessionId, saleTenders, userId, captureBatchSerial, consumedCredit);
        if (postedSale.Status != InvDocStatus.Posted) return new PosExchangeResult(returnDoc, postedSale, string.Empty, net); // capture cancelled

        // 3) Link the pair.
        var exchangeRef = "EXC-" + Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(exchangeKey)))[..12];
        StampExchangeRef(returnDoc.DocId, postedSale.DocId, exchangeRef);
        return new PosExchangeResult(returnDoc, postedSale, exchangeRef, net);
    }

    /// <summary>Stamps the shared exchange_ref on both documents of
    /// an exchange, in one transaction (the RestoreOriginalLineNumbers
    /// pattern).</summary>
    private static void StampExchangeRef(long returnDocId, long saleDocId, string exchangeRef)
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        foreach (var docId in new[] { returnDocId, saleDocId })
        {
            using var upd = connection.CreateCommand();
            upd.Transaction = tx;
            // sales_documents rows carry the company CODE on insert,
            // but legacy rows may carry the company GUID (the InvRepo
            // dual-key pattern) — match either store of the company.
            upd.CommandText = "UPDATE sales_documents SET exchange_ref=$ref WHERE doc_id=$id AND company_id IN ($company, (SELECT company_id FROM companies WHERE company_code=$company));";
            Add(upd, "$ref", exchangeRef);
            Add(upd, "$id", docId);
            Add(upd, "$company", Company);
            if (upd.ExecuteNonQuery() != 1)
                throw new InvalidOperationException($"Document {docId} could not be stamped with the exchange reference.");
        }
        tx.Commit();
    }

    /// <summary>The refund tenders for a return, built from the
    /// cashier's refund split (positive magnitudes in, negative
    /// stored amounts out): cash + card + points refund the collected
    /// part; any remainder of the return total is the on-account
    /// part.</summary>
    public static List<PosTender> BuildRefundTenders(decimal returnTotal, decimal cashRefund, decimal cardRefund)
        => BuildRefundTenders(returnTotal, cashRefund, cardRefund, 0m, Array.Empty<PosTender>(), new Dictionary<string, decimal>());

    /// <summary>Method-preserving refund tenders (migration 136):
    /// each refund type is allocated across the original bill's
    /// tenders of that type by remaining refundable capacity, so the
    /// refund carries the original payment method, reference and
    /// pro-rata commission reversal. A refund type beyond the
    /// original's remaining capacity is refused.</summary>
    public static List<PosTender> BuildRefundTenders(decimal returnTotal, decimal cashRefund, decimal cardRefund,
        decimal pointsRefund, IReadOnlyList<PosTender> originalTenders, IReadOnlyDictionary<string, decimal> alreadyRefundedByKey,
        int decimals = 2)
    {
        if (cashRefund < 0 || cardRefund < 0 || pointsRefund < 0)
            throw new AppError(ErrorCodes.PosTenderInvalid, "A refund amount cannot be negative.");
        if (PosTenderMath.Round(cashRefund + cardRefund + pointsRefund, decimals) > PosTenderMath.Round(returnTotal, decimals))
            throw new AppError(ErrorCodes.PosTenderInvalid,
                "The refunded cash + card + points cannot exceed the return total; the rest is on-account.");
        var tenders = new List<PosTender>();
        tenders.AddRange(AllocateRefund(PosTenderTypes.Cash, cashRefund, originalTenders, alreadyRefundedByKey, decimals));
        tenders.AddRange(AllocateRefund(PosTenderTypes.Card, cardRefund, originalTenders, alreadyRefundedByKey, decimals));
        if (pointsRefund > 0)
            tenders.Add(new PosTender
            {
                TenderType = PosTenderTypes.Points, Amount = -pointsRefund,
                PaymentMethodCode = "POINTS", PointsAmount = -pointsRefund
            });
        var onAccount = PosTenderMath.Round(returnTotal - cashRefund - cardRefund - pointsRefund, decimals);
        tenders.AddRange(AllocateRefund(PosTenderTypes.OnAccount, onAccount, originalTenders, alreadyRefundedByKey, decimals));
        if (tenders.Count == 0 && returnTotal > 0)
            tenders.Add(new PosTender { TenderType = PosTenderTypes.OnAccount, Amount = -returnTotal, PaymentMethodCode = PosPaymentMethodMath.CreditCode });
        return tenders;
    }

    private static string RefundKey(PosTender tender)
        => $"{tender.TenderType}|{(tender.PaymentMethodCode ?? string.Empty).Trim().ToUpperInvariant()}";

    private static List<PosTender> AllocateRefund(string tenderType, decimal refundTotal,
        IReadOnlyList<PosTender> originalTenders, IReadOnlyDictionary<string, decimal> alreadyRefundedByKey, int decimals)
    {
        var result = new List<PosTender>();
        if (refundTotal <= 0) return result;
        var originals = originalTenders.Where(t => t.TenderType == tenderType && t.Amount > 0).ToList();
        if (originals.Count == 0)
        {
            result.Add(new PosTender
            {
                TenderType = tenderType, Amount = -refundTotal,
                PaymentMethodCode = tenderType switch
                {
                    PosTenderTypes.Cash => "CASH",
                    PosTenderTypes.OnAccount => PosPaymentMethodMath.CreditCode,
                    _ => null
                }
            });
            return result;
        }
        var capacities = originals.Select(t =>
        {
            var refunded = alreadyRefundedByKey.GetValueOrDefault(RefundKey(t));
            return Math.Max(0m, PosTenderMath.Round(t.Amount - refunded, decimals));
        }).ToList();
        var capacityTotal = capacities.Sum();
        if (PosTenderMath.Round(refundTotal, decimals) > PosTenderMath.Round(capacityTotal, decimals))
            throw new AppError(ErrorCodes.PosTenderInvalid,
                $"The {tenderType} refund {refundTotal} exceeds the original bill's remaining {tenderType} tenders {capacityTotal}.");
        var allocated = 0m;
        for (var i = 0; i < originals.Count; i++)
        {
            var share = i == originals.Count - 1
                ? PosTenderMath.Round(refundTotal - allocated, decimals)
                : PosTenderMath.Round(refundTotal * capacities[i] / capacityTotal, decimals);
            share = Math.Min(share, capacities[i]);
            if (i == originals.Count - 1 && share < PosTenderMath.Round(refundTotal - allocated, decimals))
            {
                // Rounding pushed the tail over its capacity: spill
                // the remainder onto earlier tenders with room.
                var spill = PosTenderMath.Round(refundTotal - allocated, decimals) - share;
                for (var j = 0; j < result.Count && spill > 0; j++)
                {
                    var room = capacities[j] + result[j].Amount; // Amount is negative
                    var add = Math.Min(room, spill);
                    if (add <= 0) continue;
                    result[j].Amount -= add;
                    result[j].CommissionAmount = -PosTenderMath.Round(
                        Math.Abs(originals[j].CommissionAmount) * -result[j].Amount / originals[j].Amount, decimals);
                    spill -= add;
                }
                if (spill > 0)
                    throw new AppError(ErrorCodes.PosTenderInvalid, "The refund cannot be allocated across the original tenders.");
            }
            if (share <= 0) continue;
            allocated += share;
            result.Add(new PosTender
            {
                TenderType = tenderType, Amount = -share,
                PaymentMethodCode = originals[i].PaymentMethodCode,
                CardRef = originals[i].CardRef,
                CommissionAmount = originals[i].Amount > 0
                    ? -PosTenderMath.Round(Math.Abs(originals[i].CommissionAmount) * share / originals[i].Amount, decimals)
                    : 0m
            });
        }
        return result;
    }

    private static List<PosTender> LoadOriginalTenders(long originalDocId)
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var cmd = connection.CreateCommand();
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "is_deleted = false" : "is_deleted = 0";
        cmd.CommandText = $"""
            SELECT tender_type, amount, card_ref, payment_method_code, commission_amount, points_amount
            FROM pos_sale_tenders
            WHERE company_id=$company AND doc_id=$doc AND doc_kind='POS' AND {notDeleted}
            ORDER BY created_at, tender_type;
            """;
        Add(cmd, "$company", Company);
        Add(cmd, "$doc", originalDocId);
        var tenders = new List<PosTender>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            tenders.Add(new PosTender
            {
                TenderType = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? PosTenderTypes.Cash,
                Amount = Convert.ToDecimal(reader.GetValue(1), CultureInfo.InvariantCulture),
                CardRef = reader.IsDBNull(2) ? null : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture),
                PaymentMethodCode = reader.IsDBNull(3) ? null : Convert.ToString(reader.GetValue(3), CultureInfo.InvariantCulture),
                CommissionAmount = reader.IsDBNull(4) ? 0m : Convert.ToDecimal(reader.GetValue(4), CultureInfo.InvariantCulture),
                PointsAmount = reader.IsDBNull(5) ? 0m : Convert.ToDecimal(reader.GetValue(5), CultureInfo.InvariantCulture)
            });
        return tenders;
    }

    private static Dictionary<string, decimal> LoadAlreadyRefunded(long originalDocId)
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var cmd = connection.CreateCommand();
        var notDeleted = DatabaseRuntime.IsPostgreSql() ? "t.is_deleted = false" : "t.is_deleted = 0";
        cmd.CommandText = $"""
            SELECT t.tender_type, COALESCE(t.payment_method_code, ''), COALESCE(SUM(-t.amount), 0)
            FROM pos_sale_tenders t
            JOIN sales_documents d ON d.doc_id = t.doc_id
            WHERE t.company_id=$company AND d.original_doc_id=$orig AND d.doc_kind='SRT'
              AND d.status='Posted' AND {notDeleted}
            GROUP BY t.tender_type, t.payment_method_code;
            """;
        Add(cmd, "$company", Company);
        Add(cmd, "$orig", originalDocId);
        var map = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var type = Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture) ?? string.Empty;
            var method = Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
            map[$"{type}|{method.Trim().ToUpperInvariant()}"] =
                Convert.ToDecimal(reader.GetValue(2), CultureInfo.InvariantCulture);
        }
        return map;
    }

    /// <summary>Creates and posts a POS return against an original
    /// bill. qtyByLineNo is keyed by the ORIGINAL line numbers (the
    /// return lines keep them, which is what makes the
    /// already-returned accounting in PosRepository exact).
    /// Idempotent per return attempt (migration 159 key, the sale
    /// contract): a retry with the same key returns the already
    /// posted return, a retry after a crash adopts the same draft,
    /// and a key naming another bill's return or a cancelled
    /// document is refused POS-1020.</summary>
    public static InvDoc CreatePosReturn(
        PosOriginalBill original, IReadOnlyDictionary<int, decimal> qtyByLineNo,
        decimal cashRefund, decimal cardRefund, Guid? sessionId,
        string reason, string userId,
        Func<InvDoc, IReadOnlyDictionary<int, LineBatchSerialCapture>?> captureBatchSerial,
        decimal pointsRefund = 0m, string? idempotencyKey = null,
        Func<string, bool>? hasPermission = null, bool managerCorrection = false)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(qtyByLineNo);
        GuardReturnAuthority(original, reason, userId, hasPermission, managerCorrection);
        var key = string.IsNullOrWhiteSpace(idempotencyKey)
            ? NewIdempotencyKey() : idempotencyKey.Trim();
        if (key.Length > 128)
            throw new AppError(ErrorCodes.PosIdempotencyConflict,
                "The return attempt key is too long.", key[..32]);
        var existing = FindByIdempotencyKey(key);
        long? adoptDocId = null;
        string? adoptDocNo = null;
        if (existing is not null)
        {
            if (existing.Value.Kind != InvDocKind.SalesReturn)
                throw new AppError(ErrorCodes.PosIdempotencyConflict,
                    $"Return attempt {key} already produced document {existing.Value.DocNo}, which is not a return.",
                    existing.Value.DocNo);
            if (existing.Value.Status == InvDocStatus.Posted)
            {
                var postedExisting = LoadExisting(existing.Value, key);
                if (postedExisting.OriginalDocId != original.DocId)
                    throw new AppError(ErrorCodes.PosIdempotencyConflict,
                        $"Return attempt {key} already produced return {existing.Value.DocNo} against a different bill.",
                        existing.Value.DocNo);
                return postedExisting;
            }
            if (existing.Value.Status != InvDocStatus.Draft)
                throw new AppError(ErrorCodes.PosIdempotencyConflict,
                    $"Return attempt {key} already produced document {existing.Value.DocNo} in status {existing.Value.Status}; it cannot be completed again.",
                    existing.Value.DocNo);
            adoptDocId = existing.Value.DocId;
            adoptDocNo = existing.Value.DocNo;
        }
        // Quantities validate against what remains returnable; on a
        // retry adopting its own draft the draft has posted nothing,
        // so the same validation holds.
        PosTenderMath.ValidateReturnQuantities(original, qtyByLineNo);

        var lines = new List<InvLine>();
        foreach (var (lineNo, qty) in qtyByLineNo.OrderBy(kv => kv.Key))
        {
            if (qty <= 0) continue;
            var source = original.Lines.Single(l => l.LineNo == lineNo);
            lines.Add(new InvLine
            {
                LineNo = source.LineNo,
                MaterialId = source.MaterialId,
                MaterialCode = source.MaterialCode,
                Description = source.Description,
                Unit = source.Unit ?? string.Empty,
                Qty = qty,
                UnitPrice = source.UnitPrice,
                DiscountPct = source.DiscountPct,
                TaxRate = source.TaxRate,
                TaxCode = source.TaxCode,
                TaxCalculationMode = source.TaxCalculationMode,
                WarehouseId = source.WarehouseId
            });
        }
        if (lines.Count == 0)
            throw new AppError(ErrorCodes.PosReturnOriginalInvalid, "Select at least one line quantity to return.");

        var returnedSubtotal = lines.Sum(l => l.LineSubtotal);
        var returnDoc = new InvDoc
        {
            Kind = InvDocKind.SalesReturn,
            DocNo = InvRepo.NextDocNo(InvDocKind.SalesReturn),
            DocDate = DateTime.Today,
            PartyId = original.PartyId,
            PartyCode = original.PartyCode ?? string.Empty,
            PartyName = original.PartyName ?? string.Empty,
            CurrencyCode = original.CurrencyCode,
            ExchangeRate = original.ExchangeRate,
            TaxProgramCode = original.TaxProgramCode,
            LinesDiscountAmount = PosTenderMath.ProRata(original.DiscountAmount, returnedSubtotal, original.LinesSubtotal),
            LinesExtraAmount = PosTenderMath.ProRata(original.ExtraAmount, returnedSubtotal, original.LinesSubtotal),
            PaidAmount = cashRefund + cardRefund + pointsRefund,
            PaymentMethod = cardRefund > 0 && cashRefund == 0 ? InvPaymentMethod.Card : InvPaymentMethod.Cash,
            OriginalDocId = original.DocId,
            OriginalDocKind = InvDocKind.PosSale,
            OriginalDocNo = original.DocNo,
            // W6: the till collects its reason as free text (Notes);
            // the master reason code is stamped OTHER.
            ReturnReasonCode = "OTHER",
            ReturnSourceKind = "INV",
            Notes = $"POS return of {original.DocNo}. Reason: {reason}".Trim(),
            PosIdempotencyKey = key,
            Lines = lines
        };
        if (adoptDocId is long draftId)
        {
            returnDoc.DocId = draftId;
            returnDoc.DocNo = adoptDocNo ?? returnDoc.DocNo;
            returnDoc.Status = InvDocStatus.Draft;
        }
        // SaveDraft renumbers lines 1..n in original-line ORDER — the
        // return's already-returned accounting needs the ORIGINAL line
        // numbers, so they are captured here and restored in storage
        // after the save (same order, so the mapping is positional).
        var originalLineNos = returnDoc.Lines.Select(l => l.LineNo).ToList();
        InvRepo.SaveDraft(returnDoc);
        RestoreOriginalLineNumbers(returnDoc.DocId, originalLineNos);
        for (var i = 0; i < returnDoc.Lines.Count; i++)
            returnDoc.Lines[i].LineNo = originalLineNos[i];

        var stamped = StampIdempotencyKey(returnDoc, key);
        if (stamped is not null) return stamped; // a concurrent twin won
        var captures = captureBatchSerial(returnDoc);
        if (captures is null) return returnDoc; // capture cancelled; draft + key stand for the retry
        var tenders = BuildRefundTenders(returnDoc.GrandTotal, cashRefund, cardRefund, pointsRefund,
            LoadOriginalTenders(original.DocId), LoadAlreadyRefunded(original.DocId),
            PosTenderMath.DecimalsForCurrency(original.CurrencyCode));
        try
        {
            InvRepo.Post(returnDoc.DocId, returnDoc.Kind, userId, captures,
                new PosPostingContext(sessionId, tenders));
        }
        catch (Exception)
        {
            var after = FindByIdempotencyKey(key);
            if (after is { Status: InvDocStatus.Posted })
                return LoadExisting(after.Value, key);
            throw;
        }
        var postedReturn = InvRepo.Load(returnDoc.DocId, returnDoc.Kind) ?? returnDoc;
        postedReturn.PosIdempotencyKey = key;
        // Unified audit on the ORIGINAL bill: who corrected/returned
        // it, the linked return document and the reason. A write
        // failure is reported centrally, never swallowed; the posted
        // return itself stands (its notes carry the same reason).
        try
        {
            var auditCs = DatabaseRuntime.GetConnectionString();
            if (!string.IsNullOrWhiteSpace(auditCs))
                DocEvents.RecordStandalone(
                    DatabaseRuntime.IsPostgreSql() ? "PostgreSQL" : "SQLite",
                    auditCs, Company, "SALES", "POS", original.DocId, original.DocNo,
                    DocEventTypes.Reversed, userId ?? string.Empty,
                    $"{(managerCorrection ? "Manager correction" : "POS return")} by SRT {postedReturn.DocNo} (ID {postedReturn.DocId}). Reason: {reason}");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.DatabaseQueryFailed, ex, "PosPosting.CreatePosReturn.Audit");
        }
        PosSyncEngine.EnqueuePosted(postedReturn, "POS_RETURN");
        _ = PosSyncEngine.ProcessDueAsync();
        return postedReturn;
    }

    /// <summary>SaveDraft persists lines with LineNo 1..n in order;
    /// this rewrites the stored line_no values to the original bill's
    /// line numbers (same order — the return was built in original
    /// line order), inside one transaction.</summary>
    private static void RestoreOriginalLineNumbers(long docId, List<int> originalLineNos)
    {
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = Open(cs);
        using var tx = connection.BeginTransaction();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = tx;
            read.CommandText = "SELECT line_id FROM sales_document_lines WHERE doc_id=$doc ORDER BY line_id;";
            Add(read, "$doc", docId);
            var ids = new List<long>();
            using var reader = read.ExecuteReader();
            while (reader.Read()) ids.Add(Convert.ToInt64(reader.GetValue(0), CultureInfo.InvariantCulture));
            reader.Close();
            if (ids.Count != originalLineNos.Count)
                throw new InvalidOperationException("The return's stored lines do not match its in-memory lines.");
            for (var i = 0; i < ids.Count; i++)
            {
                using var upd = connection.CreateCommand();
                upd.Transaction = tx;
                upd.CommandText = "UPDATE sales_document_lines SET line_no=$no WHERE line_id=$id;";
                Add(upd, "$no", originalLineNos[i]);
                Add(upd, "$id", ids[i]);
                upd.ExecuteNonQuery();
            }
        }
        tx.Commit();
    }

    /// <summary>The partial analogue of InvRepo's full-reversal
    /// un-settle, in one transaction: (1) the original's at-posting
    /// settlement entries are mirrored — sides swapped, pointing at
    /// the return — for exactly the refunded collected amount;
    /// (2) the at-posting allocation against the original is reduced
    /// by the same amount (deleted at zero); (3) the original's
    /// paid_amount falls by the refund. External voucher allocations
    /// are NOT touched: that money really was received, and freeing
    /// it is the full-reversal rule, not a partial return's.</summary>
    private static DbConnection Open(string connectionString)
    {
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(connectionString)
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
}

/// <summary>An approved supervisor override of the cashier discount
/// limit (migration 104): who approved, the ceiling that was
/// exceeded, and the measured discount it approved. Written to
/// pos_discount_overrides by <see cref="PosDiscountGuard"/> once the
/// sale it approved has posted.</summary>
public sealed record PosDiscountApproval(
    string Cashier, string ApprovedBy, decimal LimitPct,
    PosDiscountMath.Measurement Measurement);

/// <summary>
/// Supervisor-override verification + audit for the numeric cashier
/// discount limit (sales cycle W9, migration 104). A supervisor is a
/// user of the SAME company who (a) authenticates with their own
/// password (PwdHash.Verify — the Auth.cs primitive, no session is
/// touched and no login lockout state is mutated) and (b) holds
/// POS.DISCOUNT.OVERRIDE under the exact Permissions.cs resolution
/// (administrator, role grant, or per-user allow; a per-user deny
/// wins). Verification never reveals which half failed.
/// </summary>
public static class PosDiscountGuard
{
    private static string Company => AppState.CurrentCompanyCode ?? string.Empty;

    /// <summary>True when the named user authenticated AND holds
    /// POS.DISCOUNT.OVERRIDE in the current company.</summary>
    public static bool VerifySupervisor(string username, string password)
    {
        if (string.IsNullOrWhiteSpace(username) || string.IsNullOrEmpty(password)) return false;
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        var pg = DatabaseRuntime.IsPostgreSql();
        var notDeleted = pg ? "is_deleted = FALSE" : "is_deleted = 0";
        var active = pg ? "is_active = TRUE" : "is_active = 1";
        using var connection = OpenConnection(cs);
        object userId;
        string hash, salt;
        using (var cmd = connection.CreateCommand())
        {
            cmd.CommandText = $"""
                SELECT u.user_id, u.password_hash, u.password_salt
                FROM users u JOIN companies c ON c.company_id = u.company_id
                WHERE c.company_code = $company AND u.username = $user
                  AND u.{active} AND u.{notDeleted} AND c.{active} AND c.{notDeleted}
                """;
            AddParam(cmd, "$company", Company);
            AddParam(cmd, "$user", username.Trim());
            using var reader = cmd.ExecuteReader();
            if (!reader.Read()) return false;
            userId = reader.GetValue(0);
            hash = reader.IsDBNull(1) ? string.Empty : Convert.ToString(reader.GetValue(1), CultureInfo.InvariantCulture) ?? string.Empty;
            salt = reader.IsDBNull(2) ? string.Empty : Convert.ToString(reader.GetValue(2), CultureInfo.InvariantCulture) ?? string.Empty;
        }
        if (!PwdHash.Verify(password, hash, salt)) return false;

        var effectTrue = pg ? "TRUE" : "1";
        var effectFalse = pg ? "FALSE" : "0";
        long Count(string sql)
        {
            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            AddParam(cmd, "$uid", userId);
            AddParam(cmd, "$company", Company);
            return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        var isAdmin = Count($"""
            SELECT COUNT(*) FROM user_roles ur JOIN roles r ON r.role_id = ur.role_id
            JOIN companies c ON c.company_id = r.company_id
            WHERE ur.user_id = $uid AND c.company_code = $company
              AND r.role_code = 'ROLE_ADMINISTRATOR' AND r.{active} AND r.{notDeleted}
            """) > 0;
        var granted = isAdmin || Count($"""
            SELECT COUNT(*) FROM role_permissions rp
            JOIN user_roles ur ON ur.role_id = rp.role_id
            JOIN permissions p ON p.permission_id = rp.permission_id
            WHERE ur.user_id = $uid AND p.permission_code = 'POS.DISCOUNT.OVERRIDE' AND p.{active}
            """) > 0 || Count($"""
            SELECT COUNT(*) FROM user_permissions up
            JOIN permissions p ON p.permission_id = up.permission_id
            WHERE up.user_id = $uid AND p.permission_code = 'POS.DISCOUNT.OVERRIDE' AND up.effect = {effectTrue}
            """) > 0;
        if (!granted) return false;
        var denied = Count($"""
            SELECT COUNT(*) FROM user_permissions up
            JOIN permissions p ON p.permission_id = up.permission_id
            WHERE up.user_id = $uid AND p.permission_code = 'POS.DISCOUNT.OVERRIDE' AND up.effect = {effectFalse}
            """) > 0;
        return !denied;
    }

    /// <summary>Writes the override audit row for a posted sale.
    /// Called AFTER the sale posts, so the row always names a real
    /// document; a cancelled checkout writes nothing.</summary>
    public static void RecordOverride(string docKind, string docNo, long docId, PosDiscountApproval approval)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var cs = DatabaseRuntime.GetConnectionString()
            ?? throw new InvalidOperationException("No database connection.");
        using var connection = OpenConnection(cs);
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO pos_discount_overrides
                (id, company_id, doc_kind, doc_no, doc_id, cashier, approved_by,
                 limit_pct, effective_pct, max_line_pct, discount_amount)
            VALUES ($id, $company, $kind, $no, $doc, $cashier, $approver,
                    $limit, $effective, $maxline, $amount);
            """;
        AddParam(cmd, "$id", Guid.NewGuid().ToString("D"));
        AddParam(cmd, "$company", Company);
        AddParam(cmd, "$kind", docKind);
        AddParam(cmd, "$no", docNo);
        AddParam(cmd, "$doc", docId);
        AddParam(cmd, "$cashier", approval.Cashier);
        AddParam(cmd, "$approver", approval.ApprovedBy);
        AddParam(cmd, "$limit", approval.LimitPct);
        AddParam(cmd, "$effective", approval.Measurement.EffectivePct);
        AddParam(cmd, "$maxline", approval.Measurement.MaxLinePct);
        AddParam(cmd, "$amount", approval.Measurement.DiscountAmount);
        cmd.ExecuteNonQuery();
    }

    private static DbConnection OpenConnection(string connectionString)
    {
        DbConnection connection = DatabaseRuntime.IsPostgreSql()
            ? new NpgsqlConnection(connectionString)
            : new SqliteConnection(DatabaseRuntime.NormalizeSqliteConnectionString(connectionString));
        connection.Open();
        return connection;
    }

    private static void AddParam(DbCommand command, string name, object? value)
    {
        var p = command.CreateParameter();
        p.ParameterName = name;
        p.Value = value ?? DBNull.Value;
        command.Parameters.Add(p);
    }
}
