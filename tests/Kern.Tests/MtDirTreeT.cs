using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class MaterialDirectoryTreeTests
{
    [Fact]
    public void DirectoryParentCode_PrefersSelectedCategoryOverOperationalGroup()
    {
        var item = new MatDirListItem
        {
            Category = "CAT-10",
            GroupCode = "GRP-01"
        };

        Assert.Equal("CAT-10", item.DirectoryParentCode);
    }

    [Fact]
    public void DirectoryParentCode_UsesLegacyGroupWhenCategoryIsMissing()
    {
        var item = new MatDirListItem
        {
            Category = " ",
            GroupCode = "GRP-01"
        };

        Assert.Equal("GRP-01", item.DirectoryParentCode);
    }

    [Fact]
    public void DirectoryParentCode_IsNullWhenNoParentWasAssigned()
    {
        var item = new MatDirListItem
        {
            Category = null,
            GroupCode = null
        };

        Assert.Null(item.DirectoryParentCode);
    }

    [Fact]
    public void MatchesSearch_UsesCodeAndLocalizedNamesWithArabicNormalization()
    {
        var item = new MatDirListItem
        {
            Code = "CAT-20",
            Name = "\u0623\u062D\u0645\u062F",
            NameEn = "Ahmed Trading"
        };

        Assert.True(item.MatchesSearch("CAT-20"));
        Assert.True(item.MatchesSearch("\u0627\u062D\u0645\u062F"));
        Assert.True(item.MatchesSearch("ahmed"));
        Assert.False(item.MatchesSearch("not-present"));
    }
}
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class MaterialDirectoryTreeTests
{
    [Fact]
    public void DirectoryParentCode_PrefersSelectedCategoryOverOperationalGroup()
    {
        var item = new MatDirListItem
        {
            Category = "CAT-10",
            GroupCode = "GRP-01"
        };

        Assert.Equal("CAT-10", item.DirectoryParentCode);
    }

    [Fact]
    public void DirectoryParentCode_UsesLegacyGroupWhenCategoryIsMissing()
    {
        var item = new MatDirListItem
        {
            Category = " ",
            GroupCode = "GRP-01"
        };

        Assert.Equal("GRP-01", item.DirectoryParentCode);
    }

    [Fact]
    public void DirectoryParentCode_IsNullWhenNoParentWasAssigned()
    {
        var item = new MatDirListItem
        {
            Category = null,
            GroupCode = null
        };

        Assert.Null(item.DirectoryParentCode);
    }

    [Fact]
    public void MatchesSearch_UsesCodeAndLocalizedNamesWithArabicNormalization()
    {
        var item = new MatDirListItem
        {
            Code = "CAT-20",
            Name = "\u0623\u062D\u0645\u062F",
            NameEn = "Ahmed Trading"
        };

        Assert.True(item.MatchesSearch("CAT-20"));
        Assert.True(item.MatchesSearch("\u0627\u062D\u0645\u062F"));
        Assert.True(item.MatchesSearch("ahmed"));
        Assert.False(item.MatchesSearch("not-present"));
    }
}
