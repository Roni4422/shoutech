using System;
using System.Globalization;

namespace ShouTech.Domain;

/// <summary>
/// Central account-total rule for financial invoices. A cash, credit,
/// cheque, card, or POS sales/purchase invoice must have a total greater
/// than zero before it can be saved or posted. Stock entry/exit documents
/// are inventory-only and create no journal voucher, so they are exempt;
/// quotations, orders, deliveries, receipts, and returns are separate
/// document families and are not governed by this invoice rule.
/// </summary>
public static class InvoiceTotalGuard
{
    public static bool RequiresPositiveTotal(string? documentKind)
    {
        var kind = (documentKind ?? string.Empty).Trim();
        return kind.Equals("SAL", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("PUR", StringComparison.OrdinalIgnoreCase)
            || kind.Equals("POS", StringComparison.OrdinalIgnoreCase);
    }

    public static void RequirePositiveTotal(
        string? documentKind,
        decimal total,
        string? documentNumber = null)
    {
        if (!RequiresPositiveTotal(documentKind) || total > 0m)
            return;

        var number = string.IsNullOrWhiteSpace(documentNumber)
            ? "-"
            : documentNumber.Trim();
        var totalText = total.ToString("0.####", CultureInfo.InvariantCulture);
        throw new AppError(
            ErrorCodes.InvoiceTotalNotPositive,
            $"Invoice '{number}' total {totalText} must be greater than zero. " +
            "A cash or credit invoice cannot be saved or posted with a zero or negative account total.",
            number,
            totalText);
    }
}
