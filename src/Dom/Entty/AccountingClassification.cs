namespace ShouTech.Domain.Entities;

public enum AccountingSourceKind
{
    SalesInvoice,
    SalesReturn,
    PurchaseInvoice,
    PurchaseReturn,
    CustomerReceipt,
    SupplierPayment,
    CustomerRefund,
    CashReceipt,
    CashPayment,
    JournalVoucher,
    FixedAssetAcquisition,
    FixedAssetDisposal,
    Depreciation,
    ForeignExchangeRevaluation,
    BankInterestReceipt,
    InternalTransfer
}

public enum AccountingTransactionNature
{
    Sale,
    Purchase,
    CustomerSettlement,
    SupplierSettlement,
    OtherIncome,
    OtherExpense,
    InterestIncome,
    ForeignExchangeGain,
    ForeignExchangeLoss,
    AssetAcquisition,
    AssetDisposal,
    Depreciation,
    InternalTransfer,
    Adjustment
}

public enum AccountingReportClass
{
    Sales,
    Purchases,
    OtherIncome,
    OtherExpenses,
    InterestIncome,
    ForeignExchangeGain,
    ForeignExchangeLoss,
    FixedAssetAcquisition,
    FixedAssetDisposal,
    Depreciation,
    Settlement,
    BalanceSheetOnly,
    Adjustment
}

public sealed record AccountingClassificationRequest(
    AccountingSourceKind SourceKind,
    AccountingTransactionNature? DeclaredNature = null,
    string? SettlementSourceType = null,
    string? SettlementSourceId = null,
    string? SettlementSourceNumber = null);

public sealed record AccountingClassificationResult(
    AccountingSourceKind SourceKind,
    AccountingTransactionNature Nature,
    AccountingReportClass ReportClass,
    bool AffectsProfitOrLoss,
    bool IncludedInSalesReport,
    bool IncludedInPurchasesReport,
    bool IsSettlement,
    string? SettlementSourceType,
    string? SettlementSourceId,
    string? SettlementSourceNumber);

/// <summary>
/// Central source-aware classification policy. It deliberately does not infer
/// business nature from debit/credit direction or account names.
/// </summary>
public static class AccountingTransactionClassifier
{
    public static AccountingClassificationResult Classify(AccountingClassificationRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var hasSettlementReference =
            !string.IsNullOrWhiteSpace(request.SettlementSourceType) ||
            !string.IsNullOrWhiteSpace(request.SettlementSourceId) ||
            !string.IsNullOrWhiteSpace(request.SettlementSourceNumber);

        if (hasSettlementReference &&
            (string.IsNullOrWhiteSpace(request.SettlementSourceType) ||
             string.IsNullOrWhiteSpace(request.SettlementSourceId)))
            throw new ArgumentException("A settlement reference requires both source type and source ID.", nameof(request));
        if (request.SettlementSourceType?.Trim().Length is > 48 ||
            request.SettlementSourceNumber?.Trim().Length is > 100)
            throw new ArgumentException("Settlement source type or number exceeds the supported storage length.", nameof(request));

        if (request.SourceKind is AccountingSourceKind.SalesInvoice or AccountingSourceKind.SalesReturn)
            return Result(AccountingTransactionNature.Sale, AccountingReportClass.Sales, true, true, false, false);

        if (request.SourceKind is AccountingSourceKind.PurchaseInvoice or AccountingSourceKind.PurchaseReturn)
            return Result(AccountingTransactionNature.Purchase, AccountingReportClass.Purchases, false, false, true, false);

        if (request.SourceKind == AccountingSourceKind.FixedAssetDisposal)
            return Result(AccountingTransactionNature.AssetDisposal, AccountingReportClass.FixedAssetDisposal, true, false, false, false);

        if (request.SourceKind == AccountingSourceKind.FixedAssetAcquisition)
            return Result(AccountingTransactionNature.AssetAcquisition, AccountingReportClass.FixedAssetAcquisition, false, false, false, false);

        if (request.SourceKind == AccountingSourceKind.Depreciation)
            return Result(AccountingTransactionNature.Depreciation, AccountingReportClass.Depreciation, true, false, false, false);

        if (request.SourceKind == AccountingSourceKind.ForeignExchangeRevaluation)
        {
            var fxNature = RequireDeclared(request, AccountingTransactionNature.ForeignExchangeGain, AccountingTransactionNature.ForeignExchangeLoss);
            return Result(fxNature, fxNature == AccountingTransactionNature.ForeignExchangeGain
                ? AccountingReportClass.ForeignExchangeGain : AccountingReportClass.ForeignExchangeLoss, true, false, false, false);
        }

        if (request.SourceKind == AccountingSourceKind.BankInterestReceipt)
            return Result(AccountingTransactionNature.InterestIncome, AccountingReportClass.InterestIncome, true, false, false, false);

        if (request.SourceKind == AccountingSourceKind.InternalTransfer ||
            request.SourceKind == AccountingSourceKind.JournalVoucher &&
            request.DeclaredNature == AccountingTransactionNature.InternalTransfer)
            return Result(AccountingTransactionNature.InternalTransfer, AccountingReportClass.BalanceSheetOnly, false, false, false, false);

        if ((request.SourceKind is AccountingSourceKind.CustomerReceipt or AccountingSourceKind.CashReceipt) &&
            (hasSettlementReference || request.DeclaredNature == AccountingTransactionNature.CustomerSettlement))
            return Result(AccountingTransactionNature.CustomerSettlement, AccountingReportClass.Settlement, false, false, false, true);

        if ((request.SourceKind is AccountingSourceKind.SupplierPayment or AccountingSourceKind.CashPayment) &&
            (hasSettlementReference || request.DeclaredNature == AccountingTransactionNature.SupplierSettlement))
            return Result(AccountingTransactionNature.SupplierSettlement, AccountingReportClass.Settlement, false, false, false, true);

        if (request.SourceKind == AccountingSourceKind.CustomerRefund &&
            (hasSettlementReference || request.DeclaredNature == AccountingTransactionNature.CustomerSettlement))
            return Result(AccountingTransactionNature.CustomerSettlement, AccountingReportClass.Settlement, false, false, false, true);

        var nature = request.DeclaredNature
            ?? throw new InvalidOperationException("A direct cashbook or journal transaction must have an explicit business nature.");

        return nature switch
        {
            AccountingTransactionNature.Sale when request.SourceKind is AccountingSourceKind.CashReceipt or AccountingSourceKind.CustomerReceipt or AccountingSourceKind.JournalVoucher
                => Result(nature, AccountingReportClass.Sales, true, true, false, false),
            AccountingTransactionNature.Purchase when request.SourceKind is AccountingSourceKind.CashPayment or AccountingSourceKind.SupplierPayment or AccountingSourceKind.JournalVoucher
                => Result(nature, AccountingReportClass.Purchases, false, false, true, false),
            AccountingTransactionNature.OtherIncome when request.SourceKind is AccountingSourceKind.CashReceipt or AccountingSourceKind.CustomerReceipt or AccountingSourceKind.JournalVoucher
                => Result(nature, AccountingReportClass.OtherIncome, true, false, false, false),
            AccountingTransactionNature.OtherExpense when request.SourceKind is AccountingSourceKind.CashPayment or AccountingSourceKind.SupplierPayment or AccountingSourceKind.JournalVoucher
                => Result(nature, AccountingReportClass.OtherExpenses, true, false, false, false),
            AccountingTransactionNature.InterestIncome when request.SourceKind is AccountingSourceKind.CashReceipt or AccountingSourceKind.CustomerReceipt or AccountingSourceKind.JournalVoucher
                => Result(nature, AccountingReportClass.InterestIncome, true, false, false, false),
            AccountingTransactionNature.ForeignExchangeGain when request.SourceKind is AccountingSourceKind.CashReceipt or AccountingSourceKind.CustomerReceipt or AccountingSourceKind.JournalVoucher
                => Result(nature, AccountingReportClass.ForeignExchangeGain, true, false, false, false),
            AccountingTransactionNature.ForeignExchangeLoss when request.SourceKind is AccountingSourceKind.CashPayment or AccountingSourceKind.SupplierPayment or AccountingSourceKind.JournalVoucher
                => Result(nature, AccountingReportClass.ForeignExchangeLoss, true, false, false, false),
            AccountingTransactionNature.Adjustment when request.SourceKind == AccountingSourceKind.JournalVoucher
                => Result(nature, AccountingReportClass.Adjustment, true, false, false, false),
            _ => throw new InvalidOperationException($"Transaction nature '{nature}' is not valid for source kind '{request.SourceKind}'.")
        };

        AccountingTransactionNature RequireDeclared(AccountingClassificationRequest value, params AccountingTransactionNature[] allowed)
        {
            if (value.DeclaredNature is { } declared && allowed.Contains(declared))
                return declared;
            throw new InvalidOperationException($"Source kind '{value.SourceKind}' requires an explicit foreign-exchange gain or loss classification.");
        }

        AccountingClassificationResult Result(
            AccountingTransactionNature transactionNature,
            AccountingReportClass reportClass,
            bool affectsProfitOrLoss,
            bool sales,
            bool purchases,
            bool settlement)
            => new(request.SourceKind, transactionNature, reportClass, affectsProfitOrLoss, sales, purchases, settlement,
                settlement ? request.SettlementSourceType?.Trim() : null,
                settlement ? request.SettlementSourceId?.Trim() : null,
                settlement ? request.SettlementSourceNumber?.Trim() : null);
    }
}
