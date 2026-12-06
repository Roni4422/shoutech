using System.ComponentModel;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class GridSortBehaviorTests
{
    [Fact]
    public void FirstClick_SortsDescending()
    {
        Assert.Equal(
            ListSortDirection.Descending,
            GridSortBehavior.NextDirection(sameColumn: false, currentDirection: null));
    }

    [Fact]
    public void SecondClickOnSameColumn_SortsAscending()
    {
        Assert.Equal(
            ListSortDirection.Ascending,
            GridSortBehavior.NextDirection(sameColumn: true, currentDirection: ListSortDirection.Descending));
    }

    [Fact]
    public void ThirdClickOnSameColumn_ReturnsToDescending()
    {
        Assert.Equal(
            ListSortDirection.Descending,
            GridSortBehavior.NextDirection(sameColumn: true, currentDirection: ListSortDirection.Ascending));
    }

    [Theory]
    [InlineData(ListSortDirection.Ascending)]
    [InlineData(ListSortDirection.Descending)]
    public void SwitchingColumn_StartsDescendingRegardlessOfPreviousDirection(ListSortDirection previousDirection)
    {
        Assert.Equal(
            ListSortDirection.Descending,
            GridSortBehavior.NextDirection(sameColumn: false, currentDirection: previousDirection));
    }
}
