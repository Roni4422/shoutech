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

    private static string NormalizeScope(string? scope)
        => scope?.Trim().ToLowerInvariant() switch
        {
            "localnetwork" => "LocalNetwork",
            "server" => "Server",
            _ => "ThisDevice"
        };
}
