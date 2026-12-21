using System;
using System.Linq;
using ShouTech.Application.Services;
using Xunit;

namespace Kern.Tests;

public sealed class AssetDisposalTests
{
    [Fact]
    public void SaleAboveCarryingAmount_CalculatesCapitalGainAndBalancedJournal()
    {
        var result = AssetDisposalCalculator.Calculate(12000m, 3000m, 10100m, 100m);

        Assert.Equal(9000m, result.CarryingAmount);
        Assert.Equal(10000m, result.NetDisposalProceeds);
        Assert.Equal(1000m, result.Gain);
        Assert.Equal(0m, result.Loss);

        var lines = AssetDisposalCalculator.BuildJournalLines(
            result, "1102", "1190", "132", "132", "3107", "5219");
        Assert.Equal(lines.Sum(x => x.Debit), lines.Sum(x => x.Credit));
        Assert.Contains(lines, x => x.AccountCode == "132" && x.Debit == 10100m);
        Assert.Contains(lines, x => x.AccountCode == "132" && x.Credit == 100m);
        Assert.Contains(lines, x => x.AccountCode == "3107" && x.Credit == 1000m);
        Assert.DoesNotContain(lines, x => x.AccountCode == "301");
    }

    [Fact]
    public void SaleBelowCarryingAmount_CalculatesLossWithoutCapitalGain()
    {
        var result = AssetDisposalCalculator.Calculate(12000m, 3000m, 8100m, 100m);

        Assert.Equal(8000m, result.NetDisposalProceeds);
        Assert.Equal(0m, result.Gain);
        Assert.Equal(1000m, result.Loss);

        var lines = AssetDisposalCalculator.BuildJournalLines(
            result, "1102", "1190", "132", "132", "3107", "5219");
        Assert.Contains(lines, x => x.AccountCode == "5219" && x.Debit == 1000m);
        Assert.Equal(lines.Sum(x => x.Debit), lines.Sum(x => x.Credit));
    }

    [Fact]
    public void ScrapOfFullyDepreciatedAsset_HasNoGainOrLoss()
    {
        var result = AssetDisposalCalculator.Calculate(12000m, 12000m, 0m, 0m);

        Assert.Equal(0m, result.CarryingAmount);
        Assert.Equal(0m, result.Gain);
        Assert.Equal(0m, result.Loss);
        var lines = AssetDisposalCalculator.BuildJournalLines(
            result, "1102", "1190", "132", "132", "3107", "5219");
        Assert.Equal(12000m, lines.Single(x => x.AccountCode == "1190").Debit);
        Assert.Equal(12000m, lines.Single(x => x.AccountCode == "1102").Credit);
    }

    [Fact]
    public void DisposalCostsCanExceedProceeds_AndRemainBalanced()
    {
        var result = AssetDisposalCalculator.Calculate(1000m, 600m, 100m, 150m);

        Assert.Equal(-50m, result.NetDisposalProceeds);
        Assert.Equal(450m, result.Loss);
        var lines = AssetDisposalCalculator.BuildJournalLines(
            result, "1102", "1190", "132", "132", "3107", "5219");
        Assert.Contains(lines, x => x.AccountCode == "132" && x.Debit == 100m);
        Assert.Contains(lines, x => x.AccountCode == "132" && x.Credit == 150m);
        Assert.Equal(lines.Sum(x => x.Debit), lines.Sum(x => x.Credit));
    }

    [Theory]
    [InlineData(-1, 0, 0, 0)]
    [InlineData(100, 101, 0, 0)]
    [InlineData(100, 0, -1, 0)]
    [InlineData(100, 0, 0, -1)]
    public void InvalidDisposalInputs_AreRejected(decimal cost, decimal accumulated, decimal proceeds, decimal costs)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            AssetDisposalCalculator.Calculate(cost, accumulated, proceeds, costs));
    }
}
