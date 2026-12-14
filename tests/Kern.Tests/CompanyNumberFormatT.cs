using System.Globalization;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class CompanyNumberFormatT
{
    [Theory]
    [InlineData("5.2", "5.200", 3)]
    [InlineData("12", "12.000", 3)]
    [InlineData("4197.1496", "4,197.150", 3)]
    [InlineData("5.2", "5.20", 2)]
    [InlineData("5.2", "5", 0)]
    public void FormatMoney_UsesRequestedFixedDecimalPlaces(
        string input, string expected, int decimalPlaces)
    {
        var value = decimal.Parse(input, CultureInfo.InvariantCulture);

        var actual = CompanyNumberFormat.FormatMoney(
            value, decimalPlaces, CultureInfo.GetCultureInfo("en-US"));

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void FormatMoney_ClampsPrecisionToSixPlaces()
    {
        var actual = CompanyNumberFormat.FormatMoney(
            1.12345678m, 9, CultureInfo.GetCultureInfo("en-US"));

        Assert.Equal("1.123457", actual);
    }
}
