using System.Text.Json;
using ShouTech.Domain;

namespace ShouTech.Tools;

/// <summary>
/// Data locations shared with the main program. Company data lives
/// per Windows user under %LOCALAPPDATA%\ShouTech\ERP with exactly
/// Settings / Database / Backups (AppPaths in the main program);
/// tools read the same places and never invent their own layout.
/// SHOUTECH_DATA_ROOT overrides the root for tests only.
/// </summary>
public static class ToolPaths
{
    public static string Root =>
        Environment.GetEnvironmentVariable("SHOUTECH_DATA_ROOT") is { Length: > 0 } custom
            ? custom
            : Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "ShouTech", "ERP");

    public static string Settings => Path.Combine(Root, "Settings");
    public static string Database => Path.Combine(Root, "Database");
    public static string Backups => Path.Combine(Root, "Backups");
    public static string CompaniesIndex => Path.Combine(Database, "companies.json");
    public static string ConfigFile => Path.Combine(Settings, "sttools.json");
    public static string SupportStore => Path.Combine(Settings, "support");
    public static string ActivationFile => Path.Combine(Settings, "activation.json");
    public static string DemoFile => Path.Combine(Settings, "demo50.json");
    public static string AttemptsFile => Path.Combine(Settings, "act-attempts.json");
    public static string InstallDir => AppContext.BaseDirectory;
}

/// <summary>
/// One company as the tools may see it. Deliberately carries no
/// password, hash, salt or protected blob: the registry record holds
/// secrets and tools must never load them into a payload or report.
/// </summary>
public sealed record CompanyRef(
    string Code,
    string Name,
    string NameEn,
    string Provider,
    string DbPath,
    string PgHost,
    int PgPort,
    string PgDatabase,
    string PgUsername,
    bool PgBundled,
    string LanguageCode,
    bool Enabled)
{
    public bool IsPostgres =>
        Provider.Contains("postgres", StringComparison.OrdinalIgnoreCase) ||
        Provider.Contains("npgsql", StringComparison.OrdinalIgnoreCase);
}

public static class CompanyList
{
    /// <summary>Reads companies.json (StoredCoFile shape) without secrets.</summary>
    public static IReadOnlyList<CompanyRef> Read(string? indexPath = null)
    {
        var path = indexPath ?? ToolPaths.CompaniesIndex;
        if (!File.Exists(path))
            return Array.Empty<CompanyRef>();
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        if (!doc.RootElement.TryGetProperty("Companies", out var companies) ||
            companies.ValueKind != JsonValueKind.Array)
            return Array.Empty<CompanyRef>();

        var list = new List<CompanyRef>();
        foreach (var c in companies.EnumerateArray())
        {
            string S(string name) =>
                c.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? v.GetString() ?? "" : "";
            var port = c.TryGetProperty("PgPort", out var p) && p.TryGetInt32(out var pv) ? pv : 5432;
            var bundled = c.TryGetProperty("PgBundled", out var b) && b.ValueKind == JsonValueKind.True;
            var enabled = !c.TryGetProperty("Enabled", out var e) || e.ValueKind != JsonValueKind.False;
            list.Add(new CompanyRef(
                S("Code"), S("Name"), S("NameEn"),
                S("DatabaseProvider") is { Length: > 0 } provider ? provider : "SQLite",
                S("DbPath"), S("PgHost"), port, S("PgDatabase"), S("PgUsername"),
                bundled, S("LanguageCode"), enabled));
        }
        return list;
    }
}

/// <summary>
/// Identity attached automatically to a support inquiry (stage 14.3,
/// Man 2026-12-30): protection-dongle number and company information
/// go with the inquiry so the company knows the customer, with no
/// notice, preview or special approval for them. Named fields only:
/// never a password, secret or accounting data.
/// </summary>
public sealed record Identity(
    string DongleSerial,
    string CompanyName,
    string CompanyCode,
    string AppVersion,
    string DeviceName,
    string Language);

public static class IdentityRead
{
    public static Identity Read(string installDir, string? language = null)
    {
        var companies = CompanyList.Read();
        var first = companies.FirstOrDefault(c => c.Enabled) ?? (companies.Count > 0 ? companies[0] : null);
        return new Identity(
            DongleSerial: ReadDongleSerial(installDir),
            CompanyName: first?.Name ?? "",
            CompanyCode: first?.Code ?? "",
            AppVersion: ToolCat.OwnVersion.ToString(3),
            DeviceName: Environment.MachineName,
            Language: language ?? first?.LanguageCode ?? "en");
    }

    /// <summary>
    /// Dongle serial from the shipped configuration
    /// (Licensing.DongleInfo.SerialNumber in cfg/appset.json, loose
    /// in dev builds and inside the protected pack in customer
    /// builds), falling back to a stored activation payload.
    /// </summary>
    public static string ReadDongleSerial(string installDir)
    {
        try
        {
            var text = ProtPack.ReadText("cfg/appset.json",
                Path.Combine(installDir, "cfg", "appset.json"));
            if (text is not null)
            {
                using var doc = JsonDocument.Parse(text);
                if (doc.RootElement.TryGetProperty("Licensing", out var lic) &&
                    lic.TryGetProperty("DongleInfo", out var dongle) &&
                    dongle.TryGetProperty("SerialNumber", out var serial) &&
                    serial.ValueKind == JsonValueKind.String &&
                    serial.GetString() is { Length: > 0 } value)
                    return value;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            // Identity is best-effort context, never a reason to block
            // contacting the company when the program is broken.
        }

        var activation = ActivationStore.Read();
        return activation?.DongleSerial ?? "";
    }

    /// <summary>Stable device id for activation binding (device.id).</summary>
    public static string DeviceId()
    {
        var path = Path.Combine(ToolPaths.Settings, "device.id");
        try
        {
            if (File.Exists(path))
            {
                var existing = File.ReadAllText(path).Trim();
                if (existing.Length > 0)
                    return existing;
            }
            Directory.CreateDirectory(ToolPaths.Settings);
            var created = Guid.NewGuid().ToString("N");
            File.WriteAllText(path, created);
            return created;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Environment.MachineName;
        }
    }
}

/// <summary>
/// Endpoint configuration, set when the company and its server exist
/// (Man 2026-12-30: not yet). Empty means not configured: tools say
/// so plainly and keep work local; no fake address is ever shipped.
/// The company public key verifies signed activation results and
/// update packages.
/// </summary>
public sealed record ToolConfig(
    string SupportEndpoint,
    string ActivationEndpoint,
    string UpdateEndpoint,
    string CompanyPublicKeyPem)
{
    public static ToolConfig Empty { get; } = new("", "", "", "");

    public bool SupportConfigured => IsHttps(SupportEndpoint);
    public bool ActivationConfigured => IsHttps(ActivationEndpoint);
    public bool UpdateConfigured => IsHttps(UpdateEndpoint);

    public static bool IsHttps(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) &&
        string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);

    public static ToolConfig Read(string? path = null)
    {
        var file = path ?? ToolPaths.ConfigFile;
        if (!File.Exists(file))
            return Empty;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            string S(string name) =>
                doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
                    ? (v.GetString() ?? "").Trim() : "";
            return new ToolConfig(
                S("SupportEndpoint"), S("ActivationEndpoint"),
                S("UpdateEndpoint"), S("CompanyPublicKeyPem"));
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return Empty;
        }
    }
}
