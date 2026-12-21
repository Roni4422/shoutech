using System;
using System.Collections.Generic;
using System.Linq;

namespace ShouTech.Application.Services;

public sealed record AssetDisposalCalculation(
    decimal GrossProceeds,
    decimal DisposalCosts,
    decimal NetDisposalProceeds,
    decimal AssetCost,
    decimal AccumulatedDepreciation,
    decimal CarryingAmount,
    decimal Gain,
    decimal Loss);

public sealed record AssetDisposalJournalLine(string AccountCode, decimal Debit, decimal Credit);

/// <summary>
/// Calculates the derecognition result for a fixed asset. Disposal gains are
/// not revenue: callers must post them to a dedicated disposal-gain account.
/// </summary>
public static class AssetDisposalCalculator
{
    public static AssetDisposalCalculation Calculate(
        decimal assetCost,
        decimal accumulatedDepreciation,
        decimal grossProceeds,
        decimal disposalCosts)
    {
        if (assetCost < 0m)
            throw new ArgumentOutOfRangeException(nameof(assetCost), "Asset cost cannot be negative.");
        if (accumulatedDepreciation < 0m || accumulatedDepreciation > assetCost)
            throw new ArgumentOutOfRangeException(nameof(accumulatedDepreciation),
                "Accumulated depreciation must be between zero and the asset cost.");
        if (grossProceeds < 0m)
            throw new ArgumentOutOfRangeException(nameof(grossProceeds), "Gross proceeds cannot be negative.");
        if (disposalCosts < 0m)
            throw new ArgumentOutOfRangeException(nameof(disposalCosts), "Disposal costs cannot be negative.");

        var netProceeds = grossProceeds - disposalCosts;
        var carryingAmount = assetCost - accumulatedDepreciation;
        var difference = netProceeds - carryingAmount;
        return new AssetDisposalCalculation(
            grossProceeds,
            disposalCosts,
            netProceeds,
            assetCost,
            accumulatedDepreciation,
            carryingAmount,
            Math.Max(0m, difference),
            Math.Max(0m, -difference));
    }

    /// <summary>
    /// Builds a balanced derecognition journal. Net proceeds are posted to the
    /// selected settlement account; gross proceeds and disposal costs remain
    /// separately available on the calculation for source-document audit.
    /// </summary>
    public static IReadOnlyList<AssetDisposalJournalLine> BuildJournalLines(
        AssetDisposalCalculation calculation,
        string assetCostAccount,
        string accumulatedDepreciationAccount,
        string settlementAccount,
        string disposalGainAccount,
        string disposalLossAccount)
    {
        ArgumentNullException.ThrowIfNull(calculation);
        var accounts = new[]
        {
            assetCostAccount, accumulatedDepreciationAccount, settlementAccount,
            disposalGainAccount, disposalLossAccount
        };
        if (accounts.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("All five fixed-asset disposal accounts must be selected.");

        var lines = new List<AssetDisposalJournalLine>();
        Add(calculation.AccumulatedDepreciation, accumulatedDepreciationAccount, debit: true);
        if (calculation.NetDisposalProceeds >= 0m)
            Add(calculation.NetDisposalProceeds, settlementAccount, debit: true);
        else
            Add(-calculation.NetDisposalProceeds, settlementAccount, debit: false);
        Add(calculation.AssetCost, assetCostAccount, debit: false);
        Add(calculation.Gain, disposalGainAccount, debit: false);
        Add(calculation.Loss, disposalLossAccount, debit: true);

        var totalDebit = lines.Sum(line => line.Debit);
        var totalCredit = lines.Sum(line => line.Credit);
        if (totalDebit != totalCredit)
            throw new InvalidOperationException("The fixed-asset disposal journal is not balanced.");
        return lines;

        void Add(decimal amount, string accountCode, bool debit)
        {
            if (amount <= 0m)
                return;
            lines.Add(new AssetDisposalJournalLine(accountCode.Trim(),
                debit ? amount : 0m,
                debit ? 0m : amount));
        }
    }
}
