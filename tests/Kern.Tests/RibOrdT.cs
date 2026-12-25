using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Invoices ribbon group order (Man 2026-12-25): Sales first, then
/// Purchases, then the former Invoices group renamed Service
/// invoices, then the remaining groups (General, Other tools).
/// </summary>
public sealed class RibOrdT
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
    public void InvoicesTabGroupsInManOrder()
    {
        var xaml = Read("app", "Views", "MWin.xaml");
        var tab = xaml.IndexOf("TabInvoices", StringComparison.Ordinal);
        Assert.True(tab >= 0);
        var sales = xaml.IndexOf("RibbonGroups.InvoicesSales", tab, StringComparison.Ordinal);
        var purchasing = xaml.IndexOf("RibbonGroups.InvoicesPurchasing", tab, StringComparison.Ordinal);
        var service = xaml.IndexOf("RibbonGroups.InvoicesService", tab, StringComparison.Ordinal);
        var general = xaml.IndexOf("RibbonGroups.InvoicesGeneral", tab, StringComparison.Ordinal);
        var other = xaml.IndexOf("RibbonGroups.InvoicesOtherTools", tab, StringComparison.Ordinal);
        Assert.True(sales > tab && sales < purchasing, "Sales group first");
        Assert.True(purchasing < service, "Purchases second, Service invoices third");
        Assert.True(service < general && general < other, "Remaining groups after");
        Assert.DoesNotContain("RibbonGroups.InvoicesInvoices", xaml);
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.Contains("\"InvoicesService\"", json);
            Assert.DoesNotContain("\"InvoicesInvoices\"", json);
        }
        Assert.Contains("فواتير خدمية", Read("app", "Resources", "Lang", "Ar.json"));
    }
}
