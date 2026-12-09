using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class AiSvcTests
{
    [Theory]
    [InlineData("cash position", AiSvc.Intent.Cash)]
    [InlineData("receivables", AiSvc.Intent.Receivables)]
    [InlineData("sales this month", AiSvc.Intent.Sales)]
    [InlineData("dashboard analysis", AiSvc.Intent.Dashboard)]
    [InlineData("categorize rent", AiSvc.Intent.Categorize)]
    [InlineData("reconcile accounts", AiSvc.Intent.Reconcile)]
    [InlineData("invoice for 250", AiSvc.Intent.DraftInvoice)]
    [InlineData("bill from supplier 90", AiSvc.Intent.DraftBill)]
    [InlineData("hello there", AiSvc.Intent.Unknown)]
    public void Parse_DeterministicIntents(string question, AiSvc.Intent expected)
        => Assert.Equal(expected, AiSvc.Parse(question));

    [Fact]
    public void ParseAmount_ExtractsNumber()
    {
        Assert.Equal(250.5m, AiSvc.ParseAmount("invoice for 250.5"));
        Assert.Null(AiSvc.ParseAmount("invoice please"));
    }
}
