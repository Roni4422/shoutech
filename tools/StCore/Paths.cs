using System.Text.Json;
using ShouTech.Domain;

namespace ShouTech.Tools;

/// <summary>
/// Data locations shared with the main program. Company data lives
/// per Windows user under %LOCALAPPDATA%\ShouTech with exactly
/// Data / Backups (owner layout 2026-12-30; AppPaths in the main program);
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
                "ShouTech");

    public static string Data => Path.Combine(Root, "Data");
    public static string Settings => Data;
    public static string Database => Data;
    public static string Backups => Path.Combine(Root, "Backups");
    public static string CompaniesIndex => Path.Combine(Data, "coms.stci");
    public static string ConfigFile => Path.Combine(Data, "tol.stc");
    public static string SupportStore => Data;
    public static string ActivationFile => Path.Combine(Data, "act.stc");
    public static string DemoFile => Path.Combine(Data, "demo.stc");
    public static string AttemptsFile => Path.Combine(Data, "att.stc");
    public static string InstallDir => AppContext.BaseDirectory;
}


/// <summary>
/// Opaque encrypted local state for the tools (issue 41): every
/// *.stc state file is an AES-256-GCM StCont container
/// (KindLocalState), never plaintext JSON a customer can read or
/// edit to reset a lockout. A legacy plaintext file is read once
/// and rewritten encrypted in place. Tampered containers fail
/// closed (null), never silently reset to defaults that grant
/// access. Research: docs/SECURITY_THREAT_MODEL.md.
/// </summary>
public static class ToolState
{
    public static string? Read(string path)
    {
        if (!File.Exists(path)) return null;
        var bytes = File.ReadAllBytes(path);
        if (StCont.IsContainer(bytes))
        {
            try
            {
                return System.Text.Encoding.UTF8.GetString(
                    StCont.Decrypt(bytes, StCont.KindLocalState));
            }
            catch (StCont.StContException) { return null; }
        }
        var legacy = System.Text.Encoding.UTF8.GetString(bytes);
        Write(path, legacy);
        return legacy;
    }

    public static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        // Atomic replace so a crash cannot truncate the container.
        var tmp = path + ".tmp";
        File.WriteAllBytes(tmp, StCont.Encrypt(
            System.Text.Encoding.UTF8.GetBytes(text),
            StCont.KindLocalState));
        File.Move(tmp, path, overwrite: true);
    }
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
    /// <summary>Reads the encrypted company index coms.stci
    /// (StoredCoFile shape) without secrets, through the shared
    /// StCont decryptor the main program writes it with. A legacy
    /// plaintext index still reads; a tampered container fails
    /// closed to an empty list, never a crash in a repair tool.</summary>
    public static IReadOnlyList<CompanyRef> Read(string? indexPath = null)
    {
        var path = indexPath ?? ToolPaths.CompaniesIndex;
        if (!File.Exists(path))
            return Array.Empty<CompanyRef>();
        var bytes = File.ReadAllBytes(path);
        string json;
        try
        {
            json = StCont.IsContainer(bytes)
                ? System.Text.Encoding.UTF8.GetString(
                    StCont.Decrypt(bytes, StCont.KindCompanyIndex))
                : System.Text.Encoding.UTF8.GetString(bytes);
        }
        catch (StCont.StContException)
        {
            return Array.Empty<CompanyRef>();
        }
        using var doc = JsonDocument.Parse(json);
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
        var path = Path.Combine(ToolPaths.Data, "did.stc");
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
            var text = ToolState.Read(file);
            if (text is null) return Empty;
            using var doc = JsonDocument.Parse(text);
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
