using System;
using System.Reflection;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class BaseWinGridFillT
{
    [Theory]
    [InlineData(180d, 520d, 180d)]
    [InlineData(180d, 80d, 80d)]
    [InlineData(240d, 110d, 110d)]
    [InlineData(40d, 500d, 60d)]
    [InlineData(60d, 0d, 60d)]
    public void Responsive_grid_minimum_shrinks_and_restores_without_ratchet(
        double designedMinimum, double availableShare, double expected)
    {
        var method = typeof(BaseWin).GetMethod(
            "ResolveGridFillMinWidth",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(method);
        var actual = Assert.IsType<double>(
            method!.Invoke(null, new object[] { designedMinimum, availableShare }));
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void Responsive_grid_minimum_restores_original_width_after_narrow_pass()
    {
        var resolve = typeof(BaseWin).GetMethod(
            "ResolveGridFillMinWidth",
            BindingFlags.NonPublic | BindingFlags.Static);

        Assert.NotNull(resolve);
        var narrow = Assert.IsType<double>(
            resolve!.Invoke(null, new object[] { 180d, 72d }));
        var wide = Assert.IsType<double>(
            resolve.Invoke(null, new object[] { 180d, 640d }));

        Assert.Equal(72d, narrow);
        Assert.Equal(180d, wide);
    }
}
