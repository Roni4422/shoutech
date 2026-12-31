using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace ShouTech.App.Services;

public sealed record LicenseConnectionSettings(
    string Scope,
    string NetworkName,
    string NetworkHost,
    string NetworkAddress,
    int NetworkPort,
    string NetworkPassword,
    string ServerHost,
    int ServerPort,
    string ServerUsername,
    string ServerPassword);

/// <summary>
/// Reads the per-company license connection preferences from the local
/// company registry. Secrets are unprotected only for the caller and
/// must never be logged or copied into ordinary configuration files.
/// </summary>
public static class LicenseConnectionSettingsStore
{
    public static async Task<LicenseConnectionSettings?> LoadAsync(
        string companyCode,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(companyCode))
            return null;

        cancellationToken.ThrowIfCancellationRequested();
        var companies = await CoLocalStore.LoadAllAsync().ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();

        var company = companies.FirstOrDefault(item =>
            string.Equals(item.Code, companyCode.Trim(), StringComparison.OrdinalIgnoreCase));
        if (company is null)
            return null;

        return new LicenseConnectionSettings(
            NormalizeScope(company.LicenseScope),
            company.LicenseNetworkName ?? string.Empty,
            company.LicenseNetworkHost ?? string.Empty,
            company.LicenseNetworkAddress ?? string.Empty,
            company.LicenseNetworkPort is >= 1 and <= 65535 ? company.LicenseNetworkPort : 443,
            PgConn.UnprotectPassword(company.LicenseNetworkPasswordProtected),
            company.LicenseServerHost ?? string.Empty,
            company.LicenseServerPort is >= 1 and <= 65535 ? company.LicenseServerPort : 443,
            company.LicenseServerUsername ?? string.Empty,
            PgConn.UnprotectPassword(company.LicenseServerPasswordProtected));
    }

    public static bool TryNormalizeNetworkEndpoint(
        string? hostValue, string? addressValue, int portValue,
        out string host, out string address)
    {
        host = NormalizeHost(hostValue);
        address = NormalizeHost(addressValue);
        if (portValue is < 1 or > 65535 || !IsValidHost(host))
            return false;

        if (address.Length == 0)
            address = host;

        return IsValidHost(address);
    }

    private static string NormalizeHost(string? value)
    {
        var host = value?.Trim() ?? string.Empty;
        return host.Length > 2 && host[0] == '[' && host[^1] == ']'
            ? host[1..^1]
            : host;
    }

    private static bool IsValidHost(string value)
        => value.Length > 0
           && !value.Any(char.IsWhiteSpace)
           && Uri.CheckHostName(value) is UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6;

    private static string NormalizeScope(string? scope)
        => scope?.Trim().ToLowerInvariant() switch
        {
            "localnetwork" => "LocalNetwork",
            "server" => "Server",
            _ => "ThisDevice"
        };
}
