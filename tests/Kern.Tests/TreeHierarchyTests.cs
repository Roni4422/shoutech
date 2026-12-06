using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class TreeHierarchyTests
{
    [Fact]
    public void GetNestedCodes_RecognizesNormalParentChildLinks()
    {
        var nested = TreeHierarchy.GetNestedCodes(new[]
        {
            (Code: "100", ParentCode: (string?)null),
            (Code: "101", ParentCode: "100"),
            (Code: "10101", ParentCode: "101"),
            (Code: "200", ParentCode: (string?)null)
        });

        Assert.Equal(2, nested.Count);
        Assert.Contains("101", nested);
        Assert.Contains("10101", nested);
        Assert.DoesNotContain("100", nested);
        Assert.DoesNotContain("200", nested);
    }

    [Fact]
    public void GetNestedCodes_LeavesMissingAndSelfParentsAtRoot()
    {
        var nested = TreeHierarchy.GetNestedCodes(new[]
        {
            (Code: "100", ParentCode: "MISSING"),
            (Code: "200", ParentCode: "200"),
            (Code: "300", ParentCode: (string?)null)
        });

        Assert.Empty(nested);
    }

    [Fact]
    public void GetNestedCodes_BreaksCyclesWithoutHidingAnyGroup()
    {
        var groups = new[]
        {
            (Code: "A", ParentCode: (string?)"B"),
            (Code: "B", ParentCode: "C"),
            (Code: "C", ParentCode: "A"),
            (Code: "D", ParentCode: "A")
        };

        var nested = TreeHierarchy.GetNestedCodes(groups);

        Assert.Equal(3, nested.Count);
        Assert.Contains("A", nested);
        Assert.Contains("B", nested);
        Assert.Contains("D", nested);
        Assert.DoesNotContain("C", nested);
    }

    [Fact]
    public void GetNestedCodes_IsIndependentOfInputOrder()
    {
        var groups = new[]
        {
            (Code: "A", ParentCode: (string?)"B"),
            (Code: "B", ParentCode: "C"),
            (Code: "C", ParentCode: "A")
        };

        var forward = TreeHierarchy.GetNestedCodes(groups);
        var reverse = TreeHierarchy.GetNestedCodes(groups.Reverse());

        Assert.Equal(forward.OrderBy(x => x), reverse.OrderBy(x => x));
    }
}
using System.Linq;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class TreeHierarchyTests
{
    [Fact]
    public void GetNestedCodes_RecognizesNormalParentChildLinks()
    {
        var nested = TreeHierarchy.GetNestedCodes(new[]
        {
            (Code: "100", ParentCode: (string?)null),
            (Code: "101", ParentCode: "100"),
            (Code: "10101", ParentCode: "101"),
            (Code: "200", ParentCode: (string?)null)
        });

        Assert.Equal(2, nested.Count);
        Assert.Contains("101", nested);
        Assert.Contains("10101", nested);
        Assert.DoesNotContain("100", nested);
        Assert.DoesNotContain("200", nested);
    }

    [Fact]
    public void GetNestedCodes_LeavesMissingAndSelfParentsAtRoot()
    {
        var nested = TreeHierarchy.GetNestedCodes(new[]
        {
            (Code: "100", ParentCode: "MISSING"),
            (Code: "200", ParentCode: "200"),
            (Code: "300", ParentCode: (string?)null)
        });

        Assert.Empty(nested);
    }

    [Fact]
    public void GetNestedCodes_BreaksCyclesWithoutHidingAnyGroup()
    {
        var groups = new[]
        {
            (Code: "A", ParentCode: (string?)"B"),
            (Code: "B", ParentCode: "C"),
            (Code: "C", ParentCode: "A"),
            (Code: "D", ParentCode: "A")
        };

        var nested = TreeHierarchy.GetNestedCodes(groups);

        Assert.Equal(3, nested.Count);
        Assert.Contains("A", nested);
        Assert.Contains("B", nested);
        Assert.Contains("D", nested);
        Assert.DoesNotContain("C", nested);
    }

    [Fact]
    public void GetNestedCodes_IsIndependentOfInputOrder()
    {
        var groups = new[]
        {
            (Code: "A", ParentCode: (string?)"B"),
            (Code: "B", ParentCode: "C"),
            (Code: "C", ParentCode: "A")
        };

        var forward = TreeHierarchy.GetNestedCodes(groups);
        var reverse = TreeHierarchy.GetNestedCodes(groups.Reverse());

        Assert.Equal(forward.OrderBy(x => x), reverse.OrderBy(x => x));
    }
}
