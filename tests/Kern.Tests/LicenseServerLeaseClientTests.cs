using System;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class LicenseServerLeaseClientTests
{
    [Theory]
    [InlineData("license.example.com", 443, true)]
    [InlineData("10.20.30.40", 8443, true)]
    [InlineData("https://license.example.com", 443, true)]
    [InlineData("http://license.example.com", 443, false)]
    [InlineData("https://user:secret@license.example.com", 443, false)]
    [InlineData("https://license.example.com/admin", 443, false)]
    [InlineData("https://license.example.com?redirect=other", 443, false)]
    [InlineData("//license.example.com", 443, false)]
    [InlineData("license.example.com/path", 443, false)]
    [InlineData("license.example.com", 0, false)]
    [InlineData("license.example.com", 65536, false)]
    public void EndpointValidation_RejectsInsecureOrAmbiguousEndpoints(
        string host,
        int port,
        bool expected)
    {
        var valid = LicenseServerLeaseClient.TryBuildBaseUri(host, port, out var uri);

        Assert.Equal(expected, valid);
        if (expected)
        {
            Assert.Equal(Uri.UriSchemeHttps, uri.Scheme);
            Assert.Equal("/", uri.AbsolutePath);
        }
    }
}
