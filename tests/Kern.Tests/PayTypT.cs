using System;
using System.IO;
using System.Linq;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Payment Types (Man 2026-12-25): the former "payment patterns"
/// and "define payment patterns" windows merge into one
/// Payment Types window, and the types are predefined in the
/// program by default (cash, bank transfer, cheque, card,
/// on-account, offset) as global payment_methods seeds managed
/// with their GL accounts in PayMethWin. Source guards, no WPF.
/// </summary>
public sealed class PayTypT
{
    [Fact]
    public void OneRibbonButtonOpensThePredefinedTypesWindow()
    {
        var xaml = Read("app", "Views", "MWin.xaml");
        Assert.Contains("Bonds.PaymentTypes", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("DefinePaymentTypes", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("Payment patterns", xaml, StringComparison.Ordinal);
        var nav = Read("app", "SvcApp", "RibbonNav.cs");
        Assert.Contains(
            "case \"Bonds.PaymentTypes\": Show(new PayMethWin(), owner); return true;",
            nav, StringComparison.Ordinal);
        Assert.DoesNotContain("DefinePaymentTypes", nav, StringComparison.Ordinal);
    }

    [Fact]
    public void ArabicNameIsPaymentTypesEverywhere()
    {
        var ar = Read("app", "Resources", "Lang", "Ar.json");
        Assert.Contains("\"PaymentTypes\": \"أنواع الدفعات\"", ar, StringComparison.Ordinal);
        Assert.Contains("\"Set.PaymentMethods\": \"أنواع الدفعات\"", ar, StringComparison.Ordinal);
        Assert.DoesNotContain("أنماط الدفعات", ar, StringComparison.Ordinal);
        Assert.DoesNotContain("DefinePaymentTypes", ar, StringComparison.Ordinal);
    }

    [Fact]
    public void TypesArePredefinedByDefault()
    {
        var sys = Read("dba", "mig", "sqlite", "sys.sql");
        foreach (var code in new[] { "CASH", "BANK", "CHEQUE", "VISA", "MC", "MADA", "AMEX" })
            Assert.Contains($"'{code}'", sys, StringComparison.Ordinal);
        var seed212 = MigrationBundleReader.Load(
                Path.Combine(FindRepoRoot(), "dba", "mig", "sqlite"))
            .Single(m => m.Id == "212_payment_types_seed.sql").Sql;
        Assert.Contains("'OFFSET'", seed212, StringComparison.Ordinal);
        Assert.Contains("مقاصة", seed212, StringComparison.Ordinal);
        var bundle = Read("dba", "mig", "sqlite", "vch.sql");
        Assert.Contains("212_payment_types_seed.sql", bundle, StringComparison.Ordinal);
        var pgBundle = Read("dba", "mig", "postgresql", "vch.sql");
        Assert.Contains("212_payment_types_seed.sql", pgBundle, StringComparison.Ordinal);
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
