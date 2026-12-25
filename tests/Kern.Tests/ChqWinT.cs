using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Cheque receipt/payment windows (Man 2026-12-25): header fields
/// were in chaos. Proportional header (portfolio/date/currency,
/// memo full width), serial on its own record bar, lifecycle inputs
/// on their own kind-specific row, irrelevant verbs hidden, verbs
/// enabled only from a legal status, reverse clearance offered,
/// localized status text. Source guards, no WPF.
/// </summary>
public sealed class ChqWinT
{
    [Fact]
    public void HeaderIsProportionalWithSerialOnRecordBar()
    {
        var win = Read("app", "Views", "ChqWin.cs");
        Assert.Contains("CreateRecordNumberBar(_txtDocNo,", win, StringComparison.Ordinal);
        Assert.Contains("CreateFormGrid(1.4, 1.0, 0.55)", win, StringComparison.Ordinal);
        Assert.Contains("AddFormField(headerForm, 0, 0, \"Vouchers.Treasury\", _txtBox)", win, StringComparison.Ordinal);
        Assert.Contains("AddFormField(headerForm, 0, 2, \"Vouchers.Currency\", _txtCur)", win, StringComparison.Ordinal);
        Assert.Contains("AddFormField(headerForm, 1, 0, \"Vouchers.Memo\", _txtMemo, spanPairs: 3)", win, StringComparison.Ordinal);
        // The old chaotic 4-pair header with lifecycle fields mixed in is gone.
        Assert.DoesNotContain("CreateFormGrid(4)", win, StringComparison.Ordinal);
        Assert.DoesNotContain("AddFormField(headerForm, 1, 2, \"Cheques.DepositBankAccount\"", win, StringComparison.Ordinal);
    }

    [Fact]
    public void LifecycleRowIsKindSpecific()
    {
        var win = Read("app", "Views", "ChqWin.cs");
        Assert.Contains("CreateFormGrid(1.2, 1.2, 0.8, 0.6)", win, StringComparison.Ordinal);
        Assert.Contains("AddFormField(lifecycleForm, 0, 3, \"Cheques.BounceFee\", _txtBounceFee)", win, StringComparison.Ordinal);
        Assert.Contains("AddFormField(lifecycleForm, 0, 0, \"Cheques.PayingBankAccount\", _txtDepositBank)", win, StringComparison.Ordinal);
        Assert.Contains("AddFormField(lifecycleForm, 0, 1, \"Cheques.CancelReason\", _txtCancelReason)", win, StringComparison.Ordinal);
        Assert.Contains("_btnDeposit.Visibility = Visibility.Collapsed", win, StringComparison.Ordinal);
        Assert.Contains("_btnCancelChq.Visibility = Visibility.Collapsed", win, StringComparison.Ordinal);
    }

    [Fact]
    public void LifecycleVerbsGateOnLegalStatusAndReverseClearanceExists()
    {
        var win = Read("app", "Views", "ChqWin.cs");
        Assert.Contains("_btnDeposit.IsEnabled = status == ChequeStatuses.InPortfolio", win, StringComparison.Ordinal);
        Assert.Contains("_btnReverseClearance.IsEnabled = status == ChequeStatuses.Cleared", win, StringComparison.Ordinal);
        Assert.Contains("_btnCancelChq.IsEnabled = status == ChequeStatuses.Issued", win, StringComparison.Ordinal);
        Assert.Contains("service.ReverseClearanceAsync", win, StringComparison.Ordinal);
        Assert.Contains("nameof(ChqVm.StatusText)", win, StringComparison.Ordinal);
    }

    [Fact]
    public void StatusAndPayingBankKeysExistInFourLanguages()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            foreach (var key in new[]
                     {
                         "PayingBankAccount", "StatusInPortfolio", "StatusIssued",
                         "StatusDeposited", "StatusCleared", "StatusBounced",
                         "StatusEndorsed", "StatusCancelled"
                     })
                Assert.Contains($"\"{key}\"", json, StringComparison.Ordinal);
        }
    }

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}
