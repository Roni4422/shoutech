using System;
using ShouTech.Domain.Entities;
using Xunit;

namespace Kern.Tests;

public sealed class AccountingTransactionClassifierTests
{
    [Theory]
    [InlineData(AccountingSourceKind.SalesInvoice, AccountingReportClass.Sales)]
    [InlineData(AccountingSourceKind.SalesReturn, AccountingReportClass.Sales)]
    [InlineData(AccountingSourceKind.PurchaseInvoice, AccountingReportClass.Purchases)]
    [InlineData(AccountingSourceKind.PurchaseReturn, AccountingReportClass.Purchases)]
    public void Invoice_sources_have_forced_commercial_classification(
        AccountingSourceKind source, AccountingReportClass expected)
    {
        var result = AccountingTransactionClassifier.Classify(new(source));
        Assert.Equal(expected, result.ReportClass);
    }

    [Fact]
    public void Customer_receipt_allocated_to_invoice_is_settlement_not_sales()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CustomerReceipt,
            AccountingTransactionNature.Sale,
            "SAL",
            "invoice-123",
            "SAL-123"));

        Assert.True(result.IsSettlement);
        Assert.False(result.AffectsProfitOrLoss);
        Assert.False(result.IncludedInSalesReport);
        Assert.Equal(AccountingReportClass.Settlement, result.ReportClass);
        Assert.Equal("SAL-123", result.SettlementSourceNumber);
    }

    [Fact]
    public void Customer_receipt_without_invoice_allocation_is_still_not_new_sales()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CustomerReceipt,
            AccountingTransactionNature.CustomerSettlement));

        Assert.Equal(AccountingTransactionNature.CustomerSettlement, result.Nature);
        Assert.False(result.AffectsProfitOrLoss);
        Assert.False(result.IncludedInSalesReport);
    }

    [Fact]
    public void Supplier_payment_allocated_to_purchase_invoice_is_supplier_settlement()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.SupplierPayment,
            AccountingTransactionNature.Purchase,
            "PUR",
            "purchase-456",
            "PUR-456"));

        Assert.True(result.IsSettlement);
        Assert.False(result.AffectsProfitOrLoss);
        Assert.False(result.IncludedInPurchasesReport);
        Assert.Equal(AccountingTransactionNature.SupplierSettlement, result.Nature);
    }

    [Fact]
    public void Installment_paid_checkbox_distinguishes_due_partial_and_paid_balances()
    {
        var row = new InstallmentScheduleRow { Amount = 10m, PaidAmount = 0m };
        Assert.False(row.IsPaid);
        Assert.Equal(false, row.PaidCheckState);
        Assert.True(row.CanCollect);

        row.PaidAmount = 5m;
        Assert.False(row.IsPaid);
        Assert.Null(row.PaidCheckState);
        Assert.True(row.CanCollect);

        row.PaidAmount = 10m;
        Assert.True(row.IsPaid);
        Assert.Equal(true, row.PaidCheckState);
        Assert.False(row.CanCollect);
    }

    [Fact]
    public void Customer_refund_payment_is_a_balance_sheet_settlement_not_an_expense()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CustomerRefund,
            AccountingTransactionNature.CustomerSettlement));

        Assert.Equal(AccountingTransactionNature.CustomerSettlement, result.Nature);
        Assert.Equal(AccountingReportClass.Settlement, result.ReportClass);
        Assert.True(result.IsSettlement);
        Assert.False(result.AffectsProfitOrLoss);
        Assert.False(result.IncludedInPurchasesReport);
        Assert.False(result.IncludedInSalesReport);
    }

    [Fact]
    public void Direct_cash_sale_on_receipt_voucher_is_classified_as_sales()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CustomerReceipt,
            AccountingTransactionNature.Sale));

        Assert.True(result.IncludedInSalesReport);
        Assert.False(result.IsSettlement);
        Assert.Equal(AccountingReportClass.Sales, result.ReportClass);
    }

    [Fact]
    public void Direct_cash_sale_requires_explicit_nature_and_enters_sales_only()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CashReceipt,
            AccountingTransactionNature.Sale));

        Assert.True(result.IncludedInSalesReport);
        Assert.False(result.IncludedInPurchasesReport);
        Assert.Equal(AccountingReportClass.Sales, result.ReportClass);
    }

    [Fact]
    public void Customer_receipt_without_party_allocation_can_be_a_direct_sale()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CustomerReceipt,
            AccountingTransactionNature.Sale));

        Assert.Equal(AccountingReportClass.Sales, result.ReportClass);
        Assert.True(result.IncludedInSalesReport);
        Assert.False(result.IsSettlement);
    }

    [Fact]
    public void Incidental_cash_receipt_is_other_income_not_sales()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CashReceipt,
            AccountingTransactionNature.OtherIncome));

        Assert.Equal(AccountingReportClass.OtherIncome, result.ReportClass);
        Assert.False(result.IncludedInSalesReport);
    }

    [Fact]
    public void Direct_cash_purchase_is_not_an_expense_classification()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CashPayment,
            AccountingTransactionNature.Purchase));

        Assert.True(result.IncludedInPurchasesReport);
        Assert.False(result.AffectsProfitOrLoss);
        Assert.Equal(AccountingReportClass.Purchases, result.ReportClass);
    }

    [Fact]
    public void Purchase_invoice_is_reported_as_purchases_without_immediate_profit_loss()
    {
        var result = AccountingTransactionClassifier.Classify(new(AccountingSourceKind.PurchaseInvoice));

        Assert.Equal(AccountingReportClass.Purchases, result.ReportClass);
        Assert.True(result.IncludedInPurchasesReport);
        Assert.False(result.AffectsProfitOrLoss);
    }

    [Fact]
    public void Fixed_asset_acquisition_never_enters_purchases_report()
    {
        var result = AccountingTransactionClassifier.Classify(new(AccountingSourceKind.FixedAssetAcquisition));

        Assert.Equal(AccountingReportClass.FixedAssetAcquisition, result.ReportClass);
        Assert.False(result.IncludedInPurchasesReport);
        Assert.False(result.AffectsProfitOrLoss);
    }

    [Fact]
    public void Foreign_exchange_revaluation_requires_explicit_gain_or_loss()
    {
        Assert.Throws<InvalidOperationException>(() =>
            AccountingTransactionClassifier.Classify(new(AccountingSourceKind.ForeignExchangeRevaluation)));

        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.ForeignExchangeRevaluation,
            AccountingTransactionNature.ForeignExchangeGain));

        Assert.Equal(AccountingReportClass.ForeignExchangeGain, result.ReportClass);
    }

    [Fact]
    public void Fixed_asset_disposal_never_enters_sales_report()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.FixedAssetDisposal,
            AccountingTransactionNature.Sale));

        Assert.Equal(AccountingReportClass.FixedAssetDisposal, result.ReportClass);
        Assert.False(result.IncludedInSalesReport);
    }

    [Fact]
    public void Unclassified_cash_receipt_is_rejected()
    {
        Assert.Throws<InvalidOperationException>(() =>
            AccountingTransactionClassifier.Classify(new(AccountingSourceKind.CashReceipt)));
    }

    [Fact]
    public void Manual_journal_direct_sale_is_classified_as_sales()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.JournalVoucher,
            AccountingTransactionNature.Sale));

        Assert.True(result.IncludedInSalesReport);
        Assert.False(result.IsSettlement);
        Assert.Equal(AccountingSourceKind.JournalVoucher, result.SourceKind);
    }

    [Fact]
    public void Manual_journal_internal_transfer_does_not_affect_profit_or_loss()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.JournalVoucher,
            AccountingTransactionNature.InternalTransfer));

        Assert.Equal(AccountingReportClass.BalanceSheetOnly, result.ReportClass);
        Assert.False(result.AffectsProfitOrLoss);
    }

    [Fact]
    public void Bank_interest_source_has_its_own_report_class()
    {
        var result = AccountingTransactionClassifier.Classify(new(AccountingSourceKind.BankInterestReceipt));

        Assert.Equal(AccountingReportClass.InterestIncome, result.ReportClass);
        Assert.False(result.IncludedInSalesReport);
    }

    [Fact]
    public void Settlement_reference_overrides_conflicting_sale_nature()
    {
        var result = AccountingTransactionClassifier.Classify(new(
            AccountingSourceKind.CustomerReceipt,
            AccountingTransactionNature.Sale,
            "SAL",
            "invoice-789",
            "SAL-789"));

        Assert.Equal(AccountingTransactionNature.CustomerSettlement, result.Nature);
        Assert.False(result.IncludedInSalesReport);
        Assert.False(result.AffectsProfitOrLoss);
    }

    [Fact]
    public void Settlement_reference_fields_obey_storage_limits()
    {
        Assert.Throws<ArgumentException>(() =>
            AccountingTransactionClassifier.Classify(new(
                AccountingSourceKind.CustomerReceipt,
                AccountingTransactionNature.CustomerSettlement,
                new string('T', 49),
                "invoice-1")));
    }

    [Fact]
    public void Partial_settlement_reference_is_rejected()
    {
        Assert.Throws<ArgumentException>(() =>
            AccountingTransactionClassifier.Classify(new(
                AccountingSourceKind.CustomerReceipt,
                SettlementSourceType: "SAL")));
    }
}
