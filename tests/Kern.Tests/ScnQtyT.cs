using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Quantity-prefix scan entry ("3*barcode"): the keyboard-first
/// till technique from POS/ERP training videos, implemented once
/// in TaxSvc.ParseScan so the POS scan box and the invoice grid
/// share it. Pins the strict pure parser: a plain positive number,
/// '*', then the code/name — anything else is left untouched so
/// ordinary codes and names are never mangled.
/// </summary>
public class ScanQuantityPrefixTests
{
    [Theory]
    [InlineData("3*8691234567890", "8691234567890", 3)]
    [InlineData("5*cola 330ml", "cola 330ml", 5)]
    [InlineData(" 12 * ABC-1 ", "ABC-1", 12)]
    [InlineData("1*1001", "1001", 1)]
    public void IntegerPrefix_ExtractsQuantityAndCode(string input, string code, int qty)
    {
        Assert.True(TaxSvc.TryParseQuantityPrefix(input, out var parsedCode, out var parsedQty));
        Assert.Equal(code, parsedCode);
        Assert.Equal(qty, parsedQty);
    }

    [Theory]
    [InlineData("2.5*cheese", "cheese", "2.5")]
    [InlineData("0,750*cheese", "cheese", "0.750")]
    [InlineData("3×1001", "1001", "3")]
    [InlineData("٣*1001", "1001", "3")]
    public void DecimalAndLocalizedPrefix_ExtractsQuantity(string input, string code, string qty)
    {
        Assert.True(TaxSvc.TryParseQuantityPrefix(input, out var parsedCode, out var parsedQty));
        Assert.Equal(code, parsedCode);
        Assert.Equal(decimal.Parse(qty, System.Globalization.CultureInfo.InvariantCulture), parsedQty);
    }

    [Theory]
    [InlineData("8691234567890")]      // plain barcode: no prefix
    [InlineData("cola 330ml")]         // plain name
    [InlineData("*3")]                 // set-quantity command, not a prefix
    [InlineData("3*")]                 // nothing after the asterisk
    [InlineData("0*1001")]             // zero is never a quantity to add
    [InlineData("-2*1001")]            // no negative adds through scan entry
    [InlineData("abc*1001")]           // non-numeric head stays a lookup text
    [InlineData("2.5.1*1001")]         // malformed number
    [InlineData("100001*1001")]        // beyond the sanity ceiling
    [InlineData("")]
    [InlineData(null)]
    public void NonPrefix_IsLeftUntouched(string? input)
    {
        Assert.False(TaxSvc.TryParseQuantityPrefix(input, out var code, out var qty));
        Assert.Equal(string.Empty, code);
        Assert.Equal(0m, qty);
    }

    [Fact]
    public void ParseScan_WithoutTemplate_ReturnsPrefixQuantity()
    {
        var (code, qty, _) = TaxSvc.ParseScan("4*1001");
        Assert.Equal("1001", code);
        Assert.Equal(4m, qty);
    }

    [Fact]
    public void ParseScan_PlainCode_HasNoQuantity()
    {
        var (code, qty, _) = TaxSvc.ParseScan("1001");
        Assert.Equal("1001", code);
        Assert.Null(qty);
    }
}
