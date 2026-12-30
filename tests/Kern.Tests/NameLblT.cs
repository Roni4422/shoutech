using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Name-label guards (Man 2026-12-25): definition windows (voucher
/// type, currency, cost center, master cards and the rest) label the
/// primary name field simply "Name" — never "Name (Arabic)" — in all
/// four languages. The internal name_ar storage is untouched; only
/// the visible label changed. Windows that pointed at missing
/// *.NameAr keys (customer card, HR, quality, permission template,
/// which showed the raw key) now use their existing *.Name key.
/// </summary>
public sealed class NameLblT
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
    public void NoArabicNameLabelInAnyLanguage()
    {
        foreach (var lang in new[] { "En", "Ar", "Fr", "Tr" })
        {
            var json = Read("app", "Resources", "Lang", lang + ".json");
            Assert.DoesNotContain("الاسم (عربي)", json);
            Assert.DoesNotContain("Name (Arabic)", json);
            Assert.DoesNotContain("Nom (arabe)", json);
            Assert.DoesNotContain("Ad (Arapça)", json);
        }
    }

    [Fact]
    public void MissingNameArKeysRepointedToName()
    {
        Assert.Contains("\"CustCard.Name\"", Read("app", "Views", "CstCard.cs"));
        Assert.Contains("\"Hr.Name\"", Read("app", "Views", "HrEmW.cs"));
        Assert.Contains("\"Hr.Name\"", Read("app", "Views", "HrOrgWins.cs"));
        Assert.Contains("\"Quality.Name\"", Read("app", "Views", "QcTmW.cs"));
        var perm = Read("app", "Views", "PermTplWin.cs");
        Assert.Contains("L(\"PermTpl.Name\", \"Name\")", perm);
        Assert.DoesNotContain("Name (Arabic)", perm);
    }
}
