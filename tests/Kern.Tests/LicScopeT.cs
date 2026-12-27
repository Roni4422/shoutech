using System.Reflection;
using ShouTech.App.Views;
using Xunit;

namespace Kern.Tests;

public sealed class LicScopeT
{
    [Theory]
    [InlineData("licensing.shoutech.local", "licensing.shoutech.local", 443)]
    [InlineData("10.40.0.8:9443", "10.40.0.8", 9443)]
    [InlineData("[2001:db8::8]", "2001:db8::8", 443)]
    [InlineData("[2001:db8::8]:9443", "2001:db8::8", 9443)]
    public void LicenseServerAddress_ParsesHostAndPort(string value, string expectedHost, int expectedPort)
    {
        var parsed = Parse(value);

        Assert.True(parsed.Valid);
        Assert.Equal(expectedHost, parsed.Host);
        Assert.Equal(expectedPort, parsed.Port);
    }

    [Theory]
    [InlineData("")]
    [InlineData("license server")]
    [InlineData(":443")]
    [InlineData("license.example:0")]
    [InlineData("license.example:65536")]
    [InlineData("[2001:db8::8")]
    [InlineData("license.example:abc")]
    [InlineData("license.example:1:2")]
    public void LicenseServerAddress_RejectsInvalidValues(string value)
    {
        var parsed = Parse(value);

        Assert.False(parsed.Valid);
    }

    [Theory]
    [InlineData("2001:db8::8", 443, "[2001:db8::8]:443")]
    [InlineData("licensing.shoutech.local", 443, "licensing.shoutech.local:443")]
    [InlineData("10.40.0.8", 9443, "10.40.0.8:9443")]
    public void LicenseServerAddress_FormatRoundTrips(string host, int port, string expected)
    {
        var formatted = Format(host, port);
        var parsed = Parse(formatted);

        Assert.Equal(expected, formatted);
        Assert.True(parsed.Valid);
        Assert.Equal(host, parsed.Host);
        Assert.Equal(port, parsed.Port);
    }

    private static string Format(string host, int port)
    {
        var method = typeof(PgServerDetailsWin).GetMethod(
            "FormatLicenseServerAddress",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(method);
        return (string)method!.Invoke(null, [host, port])!;
    }

    private static (bool Valid, string Host, int Port) Parse(string value)
    {
        var method = typeof(PgServerDetailsWin).GetMethod(
            "TryParseLicenseServerAddress",
            BindingFlags.Static | BindingFlags.NonPublic);

        Assert.NotNull(method);
        object?[] arguments = [value, null, 0];
        var valid = (bool)method!.Invoke(null, arguments)!;
        return (valid, (string?)arguments[1] ?? string.Empty, (int)arguments[2]!);
    }
}
