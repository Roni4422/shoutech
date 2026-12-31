// ========================================================================
// LicenseCreator — the small vendor program for creating ShouTech
// license files. It lives in dev/ and is deleted before publishing
// to customers; it is never shipped in the customer program.
//
//   genkey <private.pem> <public.pem>
//   issue --key <private.pem> --out <license.dat> --company <name>
//         (--package <code> | --modules <csv|all>) --expires <yyyy-MM-dd>
//         (--request <file.streq> | --device-info <text> |
//          --fingerprint <hashes.json>)
//         --email <user email>   (password: SHOUTECH_ISSUE_PASSWORD
//         environment variable or masked prompt; never an argument,
//         never stored — only its PBKDF2 verifier enters the file)
//         [--max-users N] [--max-companies N] [--grace-days N]
//         [--edition NAME] [--license-id ID] [--developer]
//         [--audit <file>] [--force]
//   verify --pub <public.pem> --file <license.dat>
//
// Security contract: the vendor private key is loaded only from a
// vendor-chosen file outside the repository at issuance time. It is
// never embedded, stored, logged, or copied by this tool, and the
// loaded key item is disposed after use. Outputs are the
// product's encrypted v2 envelopes (AES-256-GCM + RSA-PSS vendor
// signature). Device information is stored as hashes inside the
// file for identification/vendor comparison; the same valid file
// still works on another device. Every issuance appends an audit
// record with no secrets. Invalid keys, requests, or inputs refuse
// issuance and write nothing.
// ========================================================================

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShouTech.App.Services;


namespace LicenseCreator;

internal static class Cli
{
    // Commercial bundle presets. The signed payload still stores the
    // resolved module keys, so runtime authorization never trusts a
    // package name supplied by the customer.
    private static readonly IReadOnlyDictionary<string, string[]> Packages =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["BASIC"] = new[] { "ACC", "INV", "SALES", "PURCH" },
            ["PRO"] = new[] { "ACC", "INV", "SALES", "PURCH", "CRM", "ADV_RPT", "MULTI_CUR" },
            ["HR"] = new[] { "ACC", "INV", "SALES", "PURCH", "HR" },
            ["MFG"] = new[] { "ACC", "INV", "SALES", "PURCH", "MFG" },
            ["POS"] = new[] { "ACC", "INV", "SALES", "PURCH", "POS" },
            ["PRO-HR"] = new[] { "ACC", "INV", "SALES", "PURCH", "CRM", "ADV_RPT", "MULTI_CUR", "HR" },
            ["PRO-MFG"] = new[] { "ACC", "INV", "SALES", "PURCH", "CRM", "ADV_RPT", "MULTI_CUR", "MFG" },
            ["ENTERPRISE"] = new[] { "ACC", "INV", "SALES", "PURCH", "CRM", "HR", "MFG", "POS", "AI", "ADV_RPT", "MULTI_CUR", "WL" }
        };
    /// <summary>GUI entry: the password comes from the window's
    /// password box in memory only — never an argument, never
    /// logged, never written anywhere except as a verifier.</summary>
    public static int Run(string[] args, string? passwordOverride)
    {
        _passwordOverride = passwordOverride;
        try { return Run(args); }
        finally { _passwordOverride = null; }
    }

    private static string? _passwordOverride;

    public static int Run(string[] args)
    {
        if (args.Length == 0)
        {
            Console.Error.WriteLine("Usage: LicenseCreator genkey|list-packages|issue|verify ...");
            return 2;
        }

        try
        {
            return args[0] switch
            {
                "genkey" => GenKey(args),
                "list-packages" => ListPackages(args),
                "issue" => Issue(args),
                "verify" => Verify(args),
                _ => Fail($"Unknown command '{args[0]}'.")
            };
        }
        catch (InvalidOperationException ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or FormatException or CryptographicException or ArgumentException)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            return 1;
        }
    }

private static int ListPackages(string[] argv)
{
    if (argv.Length != 1)
        return Fail("Usage: LicenseCreator list-packages");
    Console.WriteLine("Code         Included modules");
    foreach (var package in Packages.OrderBy(x => x.Key, StringComparer.Ordinal))
        Console.WriteLine($"{package.Key,-12} {string.Join(",", package.Value)}");
    return 0;
}

private static int Fail(string message)
{
    Console.Error.WriteLine($"ERROR: {message}");
    return 2;
}

private static Dictionary<string, string> Options(string[] argv, IReadOnlySet<string> flags, IReadOnlySet<string> valued)
{
    var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 1; i < argv.Length; i++)
    {
        if (!argv[i].StartsWith("--", StringComparison.Ordinal))
            throw new InvalidOperationException($"Expected an option at position {i}: '{argv[i]}'.");
        var name = argv[i][2..];
        if (flags.Contains(name))
        {
            map[name] = "true";
            continue;
        }
        if (!valued.Contains(name))
            throw new InvalidOperationException($"Unknown option --{name}.");
        if (i + 1 >= argv.Length)
            throw new InvalidOperationException($"Option --{name} needs a value.");
        map[name] = argv[++i];
    }
    return map;
}

private static string Need(Dictionary<string, string> options, string name)
    => options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value)
        ? value.Trim()
        : throw new InvalidOperationException($"--{name} is required.");

private static string? FindRepoRoot()
{
    foreach (var start in new[] { Environment.CurrentDirectory, AppContext.BaseDirectory })
    {
        var dir = new DirectoryInfo(start);
        for (var depth = 0; dir is not null && depth < 12; depth++, dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")) ||
                Directory.Exists(Path.Combine(dir.FullName, ".git")))
                return dir.FullName;
        }
    }
    return null;
}

private static bool IsUnder(string path, string root)
{
    var fullPath = Path.GetFullPath(path);
    var fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    return fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
           string.Equals(fullPath, fullRoot, StringComparison.OrdinalIgnoreCase);
}

private static void RefusePrivateKeyInsideRepo(string keyPath)
{
    var repoRoot = FindRepoRoot();
    if (repoRoot is not null && IsUnder(keyPath, repoRoot))
        throw new InvalidOperationException("The vendor private key must be outside the repository. Nothing issued.");
}

private static RSA LoadPrivateKey(string keyPath)
{
    RefusePrivateKeyInsideRepo(keyPath);
    if (!File.Exists(keyPath))
        throw new InvalidOperationException("Vendor private key file was not found. Nothing issued.");

    var keyBytes = File.ReadAllBytes(keyPath);
    RSA? rsa = null;
    try
    {
        rsa = RSA.Create();
        rsa.ImportFromPem(Encoding.UTF8.GetString(keyBytes));
        if (rsa.KeySize < 3072)
            throw new InvalidOperationException("Vendor private key is too small; RSA-3072 or larger is required. Nothing issued.");
        return rsa;
    }
    catch (CryptographicException)
    {
        rsa?.Dispose();
        throw new InvalidOperationException("Vendor private key file is invalid or is not a private key. Nothing issued.");
    }
    catch
    {
        rsa?.Dispose();
        throw;
    }
    finally
    {
        CryptographicOperations.ZeroMemory(keyBytes);
    }
}

private static int GenKey(string[] argv)
{
    if (argv.Length != 3)
        return Fail("Usage: LicenseCreator genkey <private.pem> <public.pem>");

    var privatePath = argv[1];
    var publicPath = argv[2];
    RefusePrivateKeyInsideRepo(privatePath);
    if (File.Exists(privatePath) || File.Exists(publicPath))
        return Fail("Key file already exists; refusing to overwrite.");

    var privateDir = Path.GetDirectoryName(Path.GetFullPath(privatePath));
    if (!string.IsNullOrEmpty(privateDir))
        Directory.CreateDirectory(privateDir);
    var publicDir = Path.GetDirectoryName(Path.GetFullPath(publicPath));
    if (!string.IsNullOrEmpty(publicDir))
        Directory.CreateDirectory(publicDir);

    using var rsa = RSA.Create(4096);
    File.WriteAllText(privatePath, rsa.ExportPkcs8PrivateKeyPem());
    if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        File.SetUnixFileMode(privatePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    File.WriteAllText(publicPath, rsa.ExportSubjectPublicKeyInfoPem());
    Console.WriteLine("Vendor keypair created. Keep the private key offline and outside the repository; embed only the public key in the product.");
    return 0;
}

private static string Sha256Hex(string text)
    => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

private static string FingerprintCanonical(Dictionary<string, string> fingerprint)
    => string.Join(";", fingerprint
        .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
        .Select(kv => $"{kv.Key}={kv.Value}"));

private static string DeviceInfoHash(Dictionary<string, string> fingerprint)
    => Sha256Hex(FingerprintCanonical(fingerprint));

private static bool IsHex(string value, int length)
    => value.Length == length && value.All(Uri.IsHexDigit);

private static void ValidateFingerprint(Dictionary<string, string> fingerprint)
{
    if (fingerprint.Count == 0)
        throw new InvalidOperationException("Device information is required. Nothing issued.");
    foreach (var (name, hash) in fingerprint)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl))
            throw new InvalidOperationException("Device information contains an invalid component name. Nothing issued.");
        if (!IsHex(hash.Trim(), 64))
            throw new InvalidOperationException("Device information must contain SHA-256 hashes only; raw serials are refused. Nothing issued.");
    }
}

private static string ValidateCompany(string company)
{
    var value = company.Trim();
    if (value.Length == 0 || value.Length > 200 || value.Any(char.IsControl))
        throw new InvalidOperationException("Company name is invalid. Nothing issued.");
    return value;
}

private static List<string> ValidateModules(IEnumerable<string> rawModules)
{
    var modules = new List<string>();
    foreach (var raw in rawModules)
    {
        var canonical = ActivationCore.KnownModules.FirstOrDefault(m =>
            string.Equals(m, raw.Trim(), StringComparison.OrdinalIgnoreCase));
        if (canonical is null)
            throw new InvalidOperationException($"Unknown module '{raw}'. Nothing issued.");
        if (!modules.Contains(canonical))
            modules.Add(canonical);
    }
    if (modules.Count == 0)
        throw new InvalidOperationException("At least one module is required. Nothing issued.");
    return modules;
}

private static int ParseIntOption(Dictionary<string, string> options, string name, int fallback, int min, int max)
{
    if (!options.TryGetValue(name, out var raw))
        return fallback;
    if (!int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < min || value > max)
        throw new InvalidOperationException($"--{name} must be a number from {min} to {max}. Nothing issued.");
    return value;
}

private static DateTime ParseExpiry(string raw)
{
    if (!DateTime.TryParseExact(raw.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var parsed))
        throw new InvalidOperationException("--expires must use yyyy-MM-dd. Nothing issued.");
    var expires = DateTime.SpecifyKind(parsed.Date.AddDays(1).AddSeconds(-1), DateTimeKind.Utc);
    if (expires <= DateTime.UtcNow)
        throw new InvalidOperationException("--expires must be in the future. Nothing issued.");
    if (expires > DateTime.UtcNow.AddYears(10))
        throw new InvalidOperationException("--expires must not be more than 10 years ahead. Nothing issued.");
    return expires;
}

private static bool IsSubstantiveFingerprintComponent(string name)
    => name is "MachineGuid" or "BaseBoardSerial" or "BiosSerial" or "DriveVolumeSerial" or "PhysicalDiskSerial" or "NicMac";

private static int Issue(string[] argv)
{
    var flags = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "developer", "force" };
    var valued = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "key", "out", "company", "modules", "package", "max-users", "max-companies", "expires",
        "grace-days", "edition", "license-id", "request", "device-info", "fingerprint",
        "installation-id", "audit", "binding-mode", "dongle-serial", "email"
    };
    var options = Options(argv, flags, valued);
    var keyPath = Need(options, "key");
    var outPath = Need(options, "out");
    var isDeveloper = options.ContainsKey("developer");

    var sources = new[] { "request", "device-info", "fingerprint" }.Count(options.ContainsKey);
    if (sources != 1)
        throw new InvalidOperationException("Provide exactly one device-information source: --request, --device-info, or --fingerprint. Nothing issued.");

    ActivationRequestPayload? request = null;
    Dictionary<string, string> fingerprint;
    string installationId;
    if (options.TryGetValue("request", out var requestPath))
    {
        if (!File.Exists(requestPath))
            throw new InvalidOperationException("Activation request file was not found. Nothing issued.");
        request = ActivationCore.TryVerifyRequest(File.ReadAllText(requestPath));
        if (request is null)
            throw new InvalidOperationException("Activation request does not verify. Nothing issued.");
        fingerprint = new Dictionary<string, string>(request.Fingerprint, StringComparer.OrdinalIgnoreCase);
        installationId = request.InstallationId.Trim().ToLowerInvariant();
        if (!IsHex(installationId, 64))
            throw new InvalidOperationException("Activation request installation id is invalid. Nothing issued.");
    }
    else if (options.TryGetValue("device-info", out var deviceInfo))
    {
        var typed = deviceInfo.Trim();
        if (typed.Length == 0 || typed.Length > 500 || typed.Any(char.IsControl))
            throw new InvalidOperationException("Typed device information is invalid. Nothing issued.");
        var hash = Sha256Hex(typed);
        fingerprint = new Dictionary<string, string> { ["TypedDeviceInfo"] = hash };
        installationId = Sha256Hex("typed:" + hash);
    }
    else
    {
        var fingerprintPath = Need(options, "fingerprint");
        if (!File.Exists(fingerprintPath))
            throw new InvalidOperationException("Fingerprint file was not found. Nothing issued.");
        fingerprint = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(fingerprintPath))
            ?? throw new InvalidOperationException("Fingerprint file did not contain a component map. Nothing issued.");
        fingerprint = new Dictionary<string, string>(fingerprint, StringComparer.OrdinalIgnoreCase);
        installationId = options.TryGetValue("installation-id", out var suppliedId)
            ? suppliedId.Trim().ToLowerInvariant()
            : Sha256Hex(FingerprintCanonical(fingerprint));
        if (!IsHex(installationId, 64))
            throw new InvalidOperationException("--installation-id must be a SHA-256 hex value. Nothing issued.");
    }
    ValidateFingerprint(fingerprint);

    var bindingMode = isDeveloper
        ? "Legacy"
        : options.GetValueOrDefault("binding-mode")?.Trim() is { Length: > 0 } suppliedMode
            ? suppliedMode
            : "Hardware";
    if (!bindingMode.Equals("Dongle", StringComparison.OrdinalIgnoreCase) &&
        !bindingMode.Equals("Hardware", StringComparison.OrdinalIgnoreCase) &&
        !bindingMode.Equals("Legacy", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("--binding-mode must be Dongle or Hardware. Nothing issued.");
    if (!isDeveloper && bindingMode.Equals("Legacy", StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Legacy binding is reserved for developer and migration licenses. Nothing issued.");

    var dongleSerial = options.GetValueOrDefault("dongle-serial")?.Trim();
    if (bindingMode.Equals("Dongle", StringComparison.OrdinalIgnoreCase))
    {
        if (string.IsNullOrWhiteSpace(dongleSerial) || dongleSerial.Length > 128 || dongleSerial.Any(char.IsControl))
            throw new InvalidOperationException("Dongle binding requires a valid --dongle-serial. Nothing issued.");
    }
    else if (!string.IsNullOrWhiteSpace(dongleSerial))
    {
        throw new InvalidOperationException("--dongle-serial is only valid with Dongle binding. Nothing issued.");
    }

    if (bindingMode.Equals("Hardware", StringComparison.OrdinalIgnoreCase))
    {
        var comparable = fingerprint.Keys.Count(IsSubstantiveFingerprintComponent);
        if (comparable < 3)
            throw new InvalidOperationException("Hardware binding requires at least three substantive device components. Nothing issued.");
    }

    var company = ValidateCompany(options.TryGetValue("company", out var suppliedCompany)
        ? suppliedCompany
        : request is not null
            ? (string.IsNullOrWhiteSpace(request.CompanyName) ? request.CompanyCode : request.CompanyName)
            : Need(options, "company"));

    List<string> modules;
    var hasPackage = options.TryGetValue("package", out var packageRaw);
    var hasModules = options.ContainsKey("modules");
    if (hasPackage && hasModules)
        throw new InvalidOperationException("Use either --package or --modules, not both. Nothing issued.");
    if (hasPackage)
    {
        var packageCode = packageRaw!.Trim().ToUpperInvariant();
        if (!Packages.TryGetValue(packageCode, out var packageModules))
            throw new InvalidOperationException($"Unknown package '{packageCode}'. Use 'list-packages' to inspect the catalog. Nothing issued.");
        modules = ValidateModules(packageModules);
    }
    else if (hasModules && options.TryGetValue("modules", out var modulesRaw))
    {
        modules = string.Equals(modulesRaw.Trim(), "all", StringComparison.OrdinalIgnoreCase)
            ? ActivationCore.KnownModules.ToList()
            : ValidateModules(modulesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }
    else if (isDeveloper)
    {
        modules = ActivationCore.KnownModules.ToList();
    }
    else if (request is not null)
    {
        modules = ValidateModules(request.RequestedModules);
    }
    else
    {
        throw new InvalidOperationException("--package or --modules is required. Nothing issued.");
    }

    var maxUsers = ParseIntOption(options, "max-users", request?.RequestedMaxUsers ?? 1, 1, 10000);
    var maxCompanies = ParseIntOption(options, "max-companies", request?.RequestedMaxCompanies ?? 1, 1, 1000);
    var graceDays = ParseIntOption(options, "grace-days", 14, 0, 90);
    var expires = ParseExpiry(Need(options, "expires"));
    var edition = options.GetValueOrDefault("edition")?.Trim() is { Length: > 0 } suppliedEdition
        ? suppliedEdition
        : isDeveloper ? "Developer" : hasPackage ? packageRaw!.Trim().ToUpperInvariant() : "Custom";
    if (edition.Length > 50 || edition.Any(char.IsControl))
        throw new InvalidOperationException("--edition is invalid. Nothing issued.");
    var licenseId = options.GetValueOrDefault("license-id")?.Trim() is { Length: > 0 } suppliedId2
        ? suppliedId2
        : $"LIC-{DateTime.UtcNow:yyyyMMdd}-{Guid.NewGuid().ToString("N")[..8].ToUpperInvariant()}";
    if (licenseId.Length > 80 || licenseId.Any(char.IsControl))
        throw new InvalidOperationException("--license-id is invalid. Nothing issued.");

    if (File.Exists(outPath) && !options.ContainsKey("force"))
        throw new InvalidOperationException("Output license file already exists; refusing to overwrite without --force. Nothing issued.");

    // Per-user binding (owner 2026-12-31): every customer license
    // is issued to one person's email with the small password the
    // company issued for that email. Only the PBKDF2 verifier
    // enters the file. Developer licenses stay unbound.
    var userEmail = ActivationCore.NormalizeEmail(options.GetValueOrDefault("email"));
    string? passwordVerifier = null;
    if (!isDeveloper)
    {
        if (!ActivationCore.IsValidEmail(userEmail))
            throw new InvalidOperationException("--email must be the user's valid email. Nothing issued.");
        var password = _passwordOverride
            ?? Environment.GetEnvironmentVariable("SHOUTECH_ISSUE_PASSWORD")
            ?? PromptPassword();
        if (password is null || password.Length < 4 || password.Length > 128)
            throw new InvalidOperationException("The user's small password (4-128 characters) is required. Nothing issued.");
        passwordVerifier = ActivationCore.CreatePasswordVerifier(password);
    }
    else if (userEmail.Length > 0)
    {
        throw new InvalidOperationException("--email is not used for developer licenses. Nothing issued.");
    }

    var issuedAt = DateTime.UtcNow;
    var payloadJson = ActivationCore.BuildLicensePayloadJsonDirect(
        licenseId, company, edition, modules, maxUsers, maxCompanies,
        issuedAt, expires, graceDays, fingerprint, isDeveloper, bindingMode, dongleSerial,
        userEmail: userEmail, passwordVerifier: passwordVerifier);

    string envelope;
    string keyFingerprint;
    using (var rsa = LoadPrivateKey(keyPath))
    {
        envelope = ActivationCore.EncryptLicense(payloadJson, rsa, installationId, fingerprint);
        keyFingerprint = Sha256Hex(rsa.ExportSubjectPublicKeyInfoPem());
        using var publicKey = RSA.Create();
        publicKey.ImportFromPem(rsa.ExportSubjectPublicKeyInfoPem());
        var reopened = ActivationCore.TryOpenEncrypted(envelope, publicKey, out _);
        if (!string.Equals(reopened, payloadJson, StringComparison.Ordinal))
            throw new InvalidOperationException("Issued license failed self-verification. Nothing issued.");
    }

    var outFullPath = Path.GetFullPath(outPath);
    var outDir = Path.GetDirectoryName(outFullPath);
    if (!string.IsNullOrEmpty(outDir))
        Directory.CreateDirectory(outDir);
    var auditPath = options.TryGetValue("audit", out var suppliedAudit)
        ? Path.GetFullPath(suppliedAudit)
        : Path.Combine(outDir ?? Environment.CurrentDirectory, "issuance-audit.jsonl");
    var auditDir = Path.GetDirectoryName(auditPath);
    if (!string.IsNullOrEmpty(auditDir))
        Directory.CreateDirectory(auditDir);

    var tempPath = outFullPath + ".tmp-" + Guid.NewGuid().ToString("N");
    try
    {
        File.WriteAllText(tempPath, envelope);
        var audit = JsonSerializer.Serialize(new
        {
            issuedAtUtc = issuedAt,
            licenseId,
            company,
            edition,
            modules,
            maxUsers,
            maxCompanies,
            expiresAtUtc = expires,
            graceDays,
            isDeveloper,
            userEmail,
            bindingMode,
            dongleBound = bindingMode.Equals("Dongle", StringComparison.OrdinalIgnoreCase),
            deviceInfoHash = DeviceInfoHash(fingerprint),
            keyFingerprint,
            outputFile = Path.GetFileName(outFullPath)
        });
        File.AppendAllText(auditPath, audit + Environment.NewLine);
        File.Move(tempPath, outFullPath, options.ContainsKey("force"));
    }
    catch
    {
        if (File.Exists(tempPath))
            File.Delete(tempPath);
        throw;
    }

    Console.WriteLine($"License written: {outPath}");
    Console.WriteLine($"License {licenseId} for {company}; binding {bindingMode}; modules {string.Join(",", modules)}; expires {expires:yyyy-MM-dd}.");
    return 0;
}

private static string? PromptPassword()
{
    if (Console.IsInputRedirected)
        return null;
    Console.Write("User's small password: ");
    var builder = new StringBuilder();
    while (true)
    {
        var key = Console.ReadKey(intercept: true);
        if (key.Key == ConsoleKey.Enter)
            break;
        if (key.Key == ConsoleKey.Backspace && builder.Length > 0)
            builder.Length--;
        else if (!char.IsControl(key.KeyChar))
            builder.Append(key.KeyChar);
    }
    Console.WriteLine();
    return builder.ToString();
}

private static int Verify(string[] argv)
{
    var options = Options(argv, new HashSet<string>(), new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "pub", "file" });
    var pubPath = Need(options, "pub");
    var filePath = Need(options, "file");
    if (!File.Exists(pubPath) || !File.Exists(filePath))
        return Fail("Public key or license file was not found.");

    using var rsa = RSA.Create();
    rsa.ImportFromPem(File.ReadAllText(pubPath));
    var payloadJson = ActivationCore.TryOpenEncrypted(File.ReadAllText(filePath), rsa, out _);
    if (payloadJson is null)
        return Fail("License file does not verify.");

    using var doc = JsonDocument.Parse(payloadJson);
    var root = doc.RootElement;
    string GetString(string name) => root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String ? el.GetString() ?? string.Empty : string.Empty;
    var modules = root.TryGetProperty("modules", out var modulesEl) && modulesEl.ValueKind == JsonValueKind.Array
        ? string.Join(",", modulesEl.EnumerateArray().Select(e => e.GetString() ?? string.Empty))
        : string.Empty;
    Dictionary<string, string>? fingerprint = null;
    if (root.TryGetProperty("fingerprint", out var fpEl) && fpEl.ValueKind == JsonValueKind.Object)
        fingerprint = JsonSerializer.Deserialize<Dictionary<string, string>>(fpEl.GetRawText());
    Console.WriteLine("License verifies.");
    Console.WriteLine($"License: {GetString("licenseId")}");
    Console.WriteLine($"Company: {GetString("customer")}");
    if (GetString("userEmail").Length > 0)
        Console.WriteLine($"User email: {GetString("userEmail")} (password verifier bound)");
    Console.WriteLine($"Edition: {GetString("edition")}");
    Console.WriteLine($"Modules: {modules}");
    Console.WriteLine($"Expires: {GetString("expiresAtUtc")}");
    Console.WriteLine($"Binding: {GetString("bindingMode")}");
    Console.WriteLine($"Developer: {(root.TryGetProperty("isDeveloper", out var devEl) && devEl.ValueKind == JsonValueKind.True ? "yes" : "no")}");
    if (fingerprint is not null)
        Console.WriteLine($"Device-info hash: {DeviceInfoHash(fingerprint)}");
    return 0;
}
}
