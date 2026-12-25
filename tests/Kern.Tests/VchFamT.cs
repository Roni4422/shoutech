using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Voucher family (Man 2026-12-25): سند قيد عام first, then
/// سند قيد يومية (renamed from سند يومي) right after it, then
/// receipt and payment. Each window its own table tint;
/// receipt/payment header account is cash/bank only; the daily
/// voucher carries its own DJV series. Source guards, no WPF.
/// </summary>
public sealed class VchFamT
{
    [Fact]
    public void RibbonOrderGeneralDailyReceiptPayment()
    {
        var xaml = Read("app", "Views", "MWin.xaml");
        var general = xaml.IndexOf("Bonds.JournalVoucher", StringComparison.Ordinal);
        var daily = xaml.IndexOf("Bonds.DailyVoucher", StringComparison.Ordinal);
        var receipt = xaml.IndexOf("Bonds.ReceiptVoucher", StringComparison.Ordinal);
        var payment = xaml.IndexOf("Bonds.PaymentVoucher", StringComparison.Ordinal);
        Assert.True(general >= 0 && general < daily && daily < receipt
            && receipt < payment,
            "Ribbon order must be general, daily, receipt, payment");
    }

    [Fact]
    public void ArabicNamesAreGeneralAndDailyJournal()
    {
        var ar = Read("app", "Resources", "Lang", "Ar.json");
        Assert.Contains("\"JournalVoucher\": \"سند قيد عام\"", ar, StringComparison.Ordinal);
        Assert.Contains("\"DailyVoucher\": \"سند قيد يومية\"", ar, StringComparison.Ordinal);
        Assert.DoesNotContain("\"DailyVoucher\": \"سند يومي\"", ar, StringComparison.Ordinal);
        Assert.Contains("\"DailyJournalTitle\": \"سند قيد يومية\"", ar, StringComparison.Ordinal);
        Assert.Contains("\"Post\": \"ترحيل\"", ar, StringComparison.Ordinal);
    }

    [Fact]
    public void EachVoucherWindowHasItsOwnTableTint()
    {
        var engine = Read("app", "SvcApp", "GridEngine.cs");
        Assert.Contains("\"ReceiptVoucher\" => \"DocReceiptRowBrush\"", engine, StringComparison.Ordinal);
        Assert.Contains("\"PaymentVoucher\" => \"DocPaymentRowBrush\"", engine, StringComparison.Ordinal);
        Assert.Contains("\"DailyJournal\" => \"DocDailyJournalRowBrush\"", engine, StringComparison.Ordinal);
        var theme = Read("app", "Themes", "VisuId.xaml");
        Assert.Contains("DocReceiptRowBrush", theme, StringComparison.Ordinal);
        Assert.Contains("DocPaymentRowBrush", theme, StringComparison.Ordinal);
        Assert.Contains("DocDailyJournalRowBrush", theme, StringComparison.Ordinal);
    }

    [Fact]
    public void DailyVoucherHasOwnSeriesAndReceiptPaymentCashBankOnly()
    {
        var jrn = Read("app", "Views", "JrnWin.cs");
        Assert.Contains("JrnKind.Daily ? \"DJV\" : \"JV\"", jrn, StringComparison.Ordinal);
        var seq = Read("src", "Infra", "SeqAl.cs");
        Assert.Contains("\"JV\" or \"DJV\" or \"RCV\" or \"PAY\"", seq, StringComparison.Ordinal);
        var csh = Read("app", "Views", "CshWin.cs");
        Assert.Contains("AccRepo.IsCashOrBank(boxAccount)", csh, StringComparison.Ordinal);
        Assert.Contains("CashVoucher.BoxCashBankOnly", csh, StringComparison.Ordinal);
        // Own series even without a party link (no JV fallback).
        Assert.Contains("sourceSeries: _kind == CshKind.Receipt ? \"RCV\" : \"PAY\"",
            csh, StringComparison.Ordinal);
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
