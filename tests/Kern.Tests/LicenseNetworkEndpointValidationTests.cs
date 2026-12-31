using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class LicenseNetworkEndpointValidationTests
{
    [Theory]
    [InlineData("license.local", "", 443, true, "license.local", "license.local")]
    [InlineData("license.local", "10.0.0.8", 8443, true, "license.local", "10.0.0.8")]
    [InlineData("[2001:db8::10]", "[2001:db8::11]", 443, true, "2001:db8::10", "2001:db8::11")]
    [InlineData("10.0.0.10", "10.0.0.11", 443, true, "10.0.0.10", "10.0.0.11")]
    [InlineData("bad host", "10.0.0.8", 443, false, "", "")]
    [InlineData("license.local", "https://license.local", 443, false, "", "")]
    [InlineData("license.local", "", 0, false, "", "")]
    [InlineData("license.local", "", 65536, false, "", "")]
    [InlineData("", "10.0.0.8", 443, false, "", "")]
    public void Network_endpoint_validation_matches_company_creation_rules(
        string hostInput,
        string addressInput,
        int portInput,
        bool expected,
        string expectedHost,
        string expectedAddress)
    {
        var actual = LicenseConnectionSettingsStore.TryNormalizeNetworkEndpoint(
            hostInput,
            addressInput,
            portInput,
            out var host,
            out var address);

        Assert.Equal(expected, actual);
        if (expected)
        {
            Assert.Equal(expectedHost, host);
            Assert.Equal(expectedAddress, address);
        }
    }
}
