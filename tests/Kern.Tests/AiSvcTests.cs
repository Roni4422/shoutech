using System;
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

    [Theory]
    [InlineData("invoice for 1,250.50", 1250.50)]
    [InlineData("invoice for 1.250,50", 1250.50)]
    [InlineData("invoice for 1 250,50", 1250.50)]
    [InlineData("bill from supplier 90 in 2026", 90)]
    public void ParseAmount_GroupingAndCues(string question, double expected)
        => Assert.Equal((decimal)expected, AiSvc.ParseAmount(question));

    [Fact]
    public void ParseAmount_RejectsPercentAndDate()
    {
        Assert.Null(AiSvc.ParseAmount("discount 10% please"));
        Assert.Null(AiSvc.ParseAmount("invoice dated 2026-12-09"));
    }

    [Theory]
    [InlineData("create purchase invoice for 90", AiSvc.Intent.DraftBill)]
    [InlineData("overdue receivables", AiSvc.Intent.Overdue)]
    [InlineData("top customers sales", AiSvc.Intent.TopCustomers)]
    public void Parse_Precedence(string question, AiSvc.Intent expected)
        => Assert.Equal(expected, AiSvc.Parse(question));

    [Fact]
    public void ParsePeriod_LastMonthAndSubject()
    {
        var period = AiSvc.ParsePeriod("sales last month", new DateTime(2026, 12, 9));
        Assert.Equal(new DateTime(2026, 11, 1), period.From);
        Assert.Equal(new DateTime(2026, 11, 30), period.To);
        Assert.Equal("office rent", AiSvc.ExtractSubject("categorize: office rent"));
    }
}
