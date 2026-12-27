using System.Net;
using Haukcode.Mdns;

namespace ShouTech.App.Services;

/// <summary>
/// Discovers candidate ShouTech license services on the current local link.
/// Discovery is deliberately not authentication: callers must verify the
/// service TLS identity and signed license response before granting access.
/// </summary>
public static class LicenseNetworkDiscovery
{
    public const string ServiceType = "_shoutech-license._tcp";
    public const string ProductIdentity = "shoutech-erp";
    public const string ServiceIdentity = "license";
    public const string ProtocolVersion = "1";

    public static async Task<IReadOnlyList<LicenseNetworkEndpoint>> DiscoverAsync(
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        var browser = new MdnsBrowser(ServiceType);
        try
        {
            browser.Start();
            await Task.Delay(timeout ?? TimeSpan.FromSeconds(3), cancellationToken)
                .ConfigureAwait(false);

            return browser.CurrentServices()
                .Where(IsSupportedService)
                .SelectMany(ToEndpoints)
                .DistinctBy(endpoint => $"{endpoint.Address}:{endpoint.Port}", StringComparer.OrdinalIgnoreCase)
                .OrderBy(endpoint => endpoint.InstanceName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        finally
        {
            await browser.DisposeAsync().ConfigureAwait(false);
        }
    }

    public static bool IsShouTechServiceMetadata(IReadOnlyDictionary<string, string>? properties)
    {
        if (properties is null)
            return false;

        return TryGet(properties, "product", out var product)
            && string.Equals(product, ProductIdentity, StringComparison.OrdinalIgnoreCase)
            && TryGet(properties, "service", out var service)
            && string.Equals(service, ServiceIdentity, StringComparison.OrdinalIgnoreCase)
            && TryGet(properties, "protocol", out var protocol)
            && string.Equals(protocol, ProtocolVersion, StringComparison.Ordinal);
    }

    private static bool IsSupportedService(ServiceProfile profile)
        => IsShouTechServiceMetadata(profile.Properties)
           && profile.Port is > 0;

    private static IEnumerable<LicenseNetworkEndpoint> ToEndpoints(ServiceProfile profile)
    {
        var addresses = profile.Addresses
            .Where(IsUsableAddress)
            .Distinct()
            .ToArray();

        if (addresses.Length == 0 && profile.Address is { } fallbackAddress && IsUsableAddress(fallbackAddress))
            addresses = [fallbackAddress];

        foreach (var endpointAddress in addresses)
        {
            yield return new LicenseNetworkEndpoint(
                profile.InstanceName,
                profile.Hostname.TrimEnd('.'),
                endpointAddress,
                profile.Port,
                ProtocolVersion);
        }
    }

    internal static bool IsUsableAddress(IPAddress address)
        => !IPAddress.IsLoopback(address)
           && !address.Equals(IPAddress.Any)
           && !address.Equals(IPAddress.IPv6Any)
           && !address.IsIPv6Multicast
           // IPv6 link-local is valid on a LAN only when its interface
           // scope is retained; an unscoped address is ambiguous.
           && (!address.IsIPv6LinkLocal || address.ScopeId > 0);

    private static bool TryGet(
        IReadOnlyDictionary<string, string> properties,
        string key,
        out string value)
    {
        foreach (var pair in properties)
        {
            if (string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value;
                return true;
            }
        }

        value = string.Empty;
        return false;
    }
}

public sealed record LicenseNetworkEndpoint(
    string InstanceName,
    string Hostname,
    IPAddress Address,
    ushort Port,
    string ProtocolVersion)
{
    public string DisplayEndpoint => $"{Address}:{Port}";
}
