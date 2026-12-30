using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>General journal voucher naming + origin rule
/// (Man 2026-12-25): the Bonds-tab journal voucher is
/// «سند قيد عام» / General Journal Voucher in every language,
/// never «سند يومية», and a voucher created by another window
/// loads there view-only — edited, deleted, or reversed only
/// in its origin window.</summary>
public sealed class JrnNameT
{
    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray()));
    }

    [Fact]
    public void JournalVoucherIsGeneralJournalVoucherInAllLanguages()
    {
        var ar = Read("app", "Resources", "Lang", "Ar.json");
        Assert.Contains("\"JournalVoucher\": \"سند قيد عام\"", ar);
        Assert.Contains("\"JournalTitle\": \"سند قيد عام\"", ar);
        Assert.DoesNotContain("سند يومية", ar);
        Assert.Contains("General Journal Voucher",
            Read("app", "Resources", "Lang", "En.json"));
        Assert.Contains("Pièce de journal général",
            Read("app", "Resources", "Lang", "Fr.json"));
        Assert.Contains("Genel Yevmiye Fişi",
            Read("app", "Resources", "Lang", "Tr.json"));
        foreach (var lang in new[] { "Ar", "En", "Fr", "Tr" })
            Assert.Contains("\"OriginOnly\"",
                Read("app", "Resources", "Lang", lang + ".json"));
    }

    [Fact]
    public void ForeignOriginVoucherIsViewOnlyAndGuardedInRepository()
    {
        var win = Read("app", "Views", "JrnWin.cs");
        Assert.Contains("_foreignOrigin = !snapshot.IsGeneralJournalVoucher", win);
        Assert.Contains("Vouchers.OriginOnly", win);
        var repo = Read("src", "Infra", "JrnRp.cs");
        Assert.Contains("edit it there", repo);
        Assert.Contains("reverse it there", repo);
        var snapshot = Read("src", "Dom", "Entty", "JournalEntry.cs");
        Assert.Contains("IsGeneralJournalVoucher", snapshot);
    }
}
