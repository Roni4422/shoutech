using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class GridColumnKeysTests
{
    [Fact]
    public void MakeUnique_PreservesDistinctBindingKeys()
    {
        var keys = GridColumnKeys.MakeUnique(new[] { "Code", "Name", "Quantity" });

        Assert.Equal(new[] { "Code", "Name", "Quantity" }, keys);
    }

    [Fact]
    public void MakeUnique_AddsStableOccurrenceSuffixesForDuplicateBindings()
    {
        var keys = GridColumnKeys.MakeUnique(new[] { "Name", "Code", "Name", "Name" });

        Assert.Equal(new[] { "Name", "Code", "Name#2", "Name#3" }, keys);
    }

    [Fact]
    public void MakeUnique_AvoidsCollisionsWithExistingSuffixedKeys()
    {
        var keys = GridColumnKeys.MakeUnique(new[] { "Name", "Name", "Name#2" });

        Assert.Equal(new[] { "Name", "Name#3", "Name#2" }, keys);
    }

    [Fact]
    public void MakeUnique_UsesFallbackForBlankKeys()
    {
        var keys = GridColumnKeys.MakeUnique(new[] { "", " ", "Column" });

        Assert.Equal(new[] { "Column", "Column#2", "Column#3" }, keys);
    }
}
