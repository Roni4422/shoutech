using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using ShouTech.App.Services;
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

    [Fact]
    public void Discovery_AcceptsOnlyExactShouTechServiceIdentity()
    {
        var metadata = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["product"] = "SHOUTECH-ERP",
            ["service"] = "license",
            ["protocol"] = "1"
        };

        Assert.True(LicenseNetworkDiscovery.IsShouTechServiceMetadata(metadata));
        Assert.False(LicenseNetworkDiscovery.IsShouTechServiceMetadata(null));
        Assert.False(LicenseNetworkDiscovery.IsShouTechServiceMetadata(new Dictionary<string, string>
        {
            ["product"] = "other-product",
            ["service"] = "license",
            ["protocol"] = "1"
        }));
        Assert.False(LicenseNetworkDiscovery.IsShouTechServiceMetadata(new Dictionary<string, string>
        {
            ["product"] = "shoutech-erp",
            ["service"] = "license",
            ["protocol"] = "2"
        }));
    }

    [Fact]
    public void Discovery_RejectsUnscopedLinkLocalAndAcceptsScopedLinkLocalIpv6()
    {
        var unscoped = IPAddress.Parse("fe80::10");
        var scoped = IPAddress.Parse("fe80::10%3");

        Assert.False(LicenseNetworkDiscovery.IsUsableAddress(unscoped));
        Assert.True(LicenseNetworkDiscovery.IsUsableAddress(scoped));
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.251")]
    [InlineData("::")]
    [InlineData("ff02::fb")]
    public void Discovery_RejectsLoopbackWildcardAndMulticastAddresses(string value)
    {
        Assert.False(LicenseNetworkDiscovery.IsUsableAddress(IPAddress.Parse(value)));
    }

    [Fact]
    public void Discovery_AcceptsPrivateIpv4AndGlobalIpv6()
    {
        Assert.True(LicenseNetworkDiscovery.IsUsableAddress(IPAddress.Parse("10.40.0.8")));
        Assert.True(LicenseNetworkDiscovery.IsUsableAddress(IPAddress.Parse("2001:db8::8")));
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
