using System.Text;
using System.Text.RegularExpressions;
using ShouTech.Domain;

// Build-time protection for the customer publish folder
// (docs/PROTECTION.md). Commands:
//   ProtPack pack   <publishDir>  encrypt app-owned data files into
//                                 ShouTech.stpk, delete the plaintext,
//                                 strip symbols/source/dev artifacts,
//                                 then audit (fail closed).
//   ProtPack verify <publishDir>  decrypt every pack entry and check
//                                 the required resources are present.
//   ProtPack audit  <publishDir>  fail if plaintext app data, secrets,
//                                 symbols, source, or dev files remain.
// Exit code 0 = clean, 1 = protection failure, 2 = usage error.
// This tool is never shipped to customers.

var command = args.Length > 0 ? args[0].ToLowerInvariant() : string.Empty;
var root = args.Length > 1 ? Path.GetFullPath(args[1]) : string.Empty;
if (command is not ("pack" or "verify" or "audit") || !Directory.Exists(root))
{
    Console.Error.WriteLine("Usage: ProtPack <pack|verify|audit> <publishDir>");
    return 2;
}

try
{
    return command switch
    {
        "pack" => Pack(root),
        "verify" => Verify(root),
        _ => Audit(root)
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"PROTECTION FAILED: {ex.Message}");
    return 1;
}

static int Pack(string root)
{
    var files = Enumerate(root).ToList();

    // Strip what must never ship, before anything is packed.
    var stripped = new List<string>();
    foreach (var relative in files.Where(IsForbidden).ToList())
    {
        File.Delete(Full(root, relative));
        stripped.Add(relative);
        files.Remove(relative);
    }
    foreach (var relative in stripped)
        Console.WriteLine($"stripped (never ships): {relative}");

    var protectable = files.Where(IsProtectable).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    var missing = RequiredEntries().Where(r => !protectable.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
    if (missing.Count > 0)
        throw new InvalidDataException(
            "Publish output is missing required program resources, refusing to pack an incomplete program: "
            + string.Join(", ", missing));

    var entries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
    foreach (var relative in protectable)
    {
        var bytes = File.ReadAllBytes(Full(root, relative));
        ScanForSecrets(relative, bytes);
        entries[relative] = bytes;
    }

    var pack = ProtPack.Create(entries);

    // Prove the pack round-trips byte-for-byte before any plaintext
    // is deleted; a pack the program cannot read must never replace
    // working files.
    foreach (var (relative, bytes) in entries)
    {
        var roundTrip = ProtPack.ReadFrom(pack, relative);
        if (!roundTrip.AsSpan().SequenceEqual(bytes))
            throw new InvalidDataException($"Pack round-trip mismatch for {relative}; plaintext kept.");
    }

    var packPath = Path.Combine(root, ProtPack.PackFileName);
    var tempPath = packPath + ".tmp";
    File.WriteAllBytes(tempPath, pack);
    File.Move(tempPath, packPath, overwrite: true);

    foreach (var relative in protectable)
    {
        File.Delete(Full(root, relative));
        Console.WriteLine($"encrypted into {ProtPack.PackFileName}: {relative}");
    }
    RemoveEmptyDirectories(root);

    Console.WriteLine(
        $"Packed {entries.Count} program data files ({entries.Values.Sum(b => (long)b.Length)} bytes plaintext) "
        + $"into {ProtPack.PackFileName} ({pack.Length} bytes, AES-256-GCM).");
    return Audit(root);
}

static int Verify(string root)
{
    var packPath = Path.Combine(root, ProtPack.PackFileName);
    if (!File.Exists(packPath))
        throw new InvalidDataException($"{ProtPack.PackFileName} is missing from {root}.");
    var pack = File.ReadAllBytes(packPath);
    var paths = ProtPack.ParsePaths(pack);
    foreach (var path in paths)
        _ = ProtPack.ReadFrom(pack, path); // authenticates every entry
    var missing = RequiredEntries().Where(r => !paths.Contains(r, StringComparer.OrdinalIgnoreCase)).ToList();
    if (missing.Count > 0)
        throw new InvalidDataException("Pack is missing required entries: " + string.Join(", ", missing));
    Console.WriteLine($"Pack verified: {paths.Count} entries decrypt and authenticate.");
    return 0;
}

static int Audit(string root)
{
    var problems = new List<string>();
    var files = Enumerate(root).ToList();

    foreach (var relative in files)
    {
        if (IsForbidden(relative))
            problems.Add($"forbidden file ships: {relative}");
        else if (IsProtectable(relative))
            problems.Add($"plaintext program data ships (must be in {ProtPack.PackFileName}): {relative}");
        else if (Classify(relative) == "other readable file")
            // Fail closed: a file type nobody classified (a loose
            // .tsv/.png/.dat added tomorrow) must not ship readable
            // just because the pack list did not know its extension.
            // Classify it in Classify/IsProtectable first.
            problems.Add($"unclassified readable file ships: {relative}");
        else if (IsReadableText(relative))
            ScanForSecrets(relative, File.ReadAllBytes(Full(root, relative)), problems);
    }

    if (!files.Contains(ProtPack.PackFileName, StringComparer.OrdinalIgnoreCase))
        problems.Add($"{ProtPack.PackFileName} is missing; program data would be absent or plaintext.");
    else if (VerifyQuiet(root) is { } verifyProblem)
        problems.Add(verifyProblem);

    // Inventory of what remains readable, with the reason each class
    // cannot or must not be encrypted (docs/PROTECTION.md).
    var remaining = files
        .GroupBy(Classify, StringComparer.Ordinal)
        .OrderBy(g => g.Key, StringComparer.Ordinal);
    foreach (var group in remaining)
        Console.WriteLine($"installed readable [{group.Key}]: {group.Count()} file(s)");

    if (problems.Count > 0)
    {
        foreach (var problem in problems)
            Console.Error.WriteLine("AUDIT: " + problem);
        return 1;
    }
    Console.WriteLine("Protection audit clean: no plaintext program data, secrets, symbols, source, or dev files.");
    return 0;
}

static string? VerifyQuiet(string root)
{
    try
    {
        var pack = File.ReadAllBytes(Path.Combine(root, ProtPack.PackFileName));
        foreach (var path in ProtPack.ParsePaths(pack))
            _ = ProtPack.ReadFrom(pack, path);
        return null;
    }
    catch (Exception ex)
    {
        return $"pack does not verify: {ex.Message}";
    }
}

// ------------------------------------------------------------ classify

// Resources the program cannot start or work without; packing an
// incomplete publish folder would ship a broken program.
static string[] RequiredEntries() => new[]
{
    "cfg/appset.json",
    "Resources/Lang/En.json", "Resources/Lang/Ar.json",
    "Resources/Lang/Fr.json", "Resources/Lang/Tr.json",
    "Resources/Errors/En.json", "Resources/Errors/Ar.json",
    "Resources/Errors/Fr.json", "Resources/Errors/Tr.json",
    "dba/mig/checksums.json",
    "dba/mig/sqlite/sys.sql", "dba/mig/postgresql/sys.sql",
    "docs/USER_GUIDE_EN.md"
};

// Files that must stay readable: the .NET host reads deps/runtimeconfig
// before any app code runs; the EULA and third-party notices must be
// readable as legal text; the bundled database server reads its own
// share files. Everything else app-owned is packed.
static bool IsProtectable(string relative)
{
    if (relative.StartsWith("pgsql/", StringComparison.OrdinalIgnoreCase))
        return false;
    var name = Path.GetFileName(relative);
    if (name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase)
        || name.Equals("EULA.txt", StringComparison.OrdinalIgnoreCase)
        || name.Equals("THIRD-PARTY-NOTICES.txt", StringComparison.OrdinalIgnoreCase)
        || name.Equals("installer-language.txt", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("COPYING", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("NOTICE", StringComparison.OrdinalIgnoreCase))
        return false;
    var extension = Path.GetExtension(relative).ToLowerInvariant();
    return extension is ".json" or ".sql" or ".md" or ".shc" or ".xml"
        or ".ini" or ".cfg" or ".yaml" or ".yml" or ".toml" or ".txt";
}

static bool IsForbidden(string relative)
{
    var name = Path.GetFileName(relative);
    var extension = Path.GetExtension(relative).ToLowerInvariant();
    if (extension is ".pdb" or ".cs" or ".xaml" or ".csproj" or ".sln"
        or ".map" or ".snk" or ".pfx" or ".p12" or ".key" or ".pem"
        or ".user" or ".suo" or ".orig" or ".rej" or ".bak")
        return true;
    if (name.Equals("developer-license.dat", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("LicenseCreator", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("secrets", StringComparison.OrdinalIgnoreCase)
        || relative.StartsWith("dev/", StringComparison.OrdinalIgnoreCase)
        || relative.Contains("/dev/", StringComparison.OrdinalIgnoreCase))
        return true;
    // Native libraries for other operating systems/architectures are
    // dead weight in a win-x64 package and widen the audit surface.
    if (relative.StartsWith("runtimes/", StringComparison.OrdinalIgnoreCase)
        && !relative.StartsWith("runtimes/win-x64/", StringComparison.OrdinalIgnoreCase)
        && !relative.StartsWith("runtimes/win/", StringComparison.OrdinalIgnoreCase))
        return true;
    return false;
}

static bool IsReadableText(string relative)
{
    var extension = Path.GetExtension(relative).ToLowerInvariant();
    return extension is ".json" or ".txt" or ".md" or ".xml" or ".ini" or ".cfg";
}

static string Classify(string relative)
{
    if (relative.Equals(ProtPack.PackFileName, StringComparison.OrdinalIgnoreCase))
        return "encrypted program data pack";
    if (relative.StartsWith("pgsql/", StringComparison.OrdinalIgnoreCase))
        return "bundled database server (third-party, reads its own files)";
    var extension = Path.GetExtension(relative).ToLowerInvariant();
    var name = Path.GetFileName(relative);
    if (extension is ".exe" or ".dll")
        return "executable code (must load as-is; signed + obfuscated, see docs/PROTECTION.md)";
    if (name.EndsWith(".deps.json", StringComparison.OrdinalIgnoreCase)
        || name.EndsWith(".runtimeconfig.json", StringComparison.OrdinalIgnoreCase))
        return ".NET host manifest (read before app code runs)";
    if (name.Equals("EULA.txt", StringComparison.OrdinalIgnoreCase)
        || name.Contains("NOTICE", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("LICENSE", StringComparison.OrdinalIgnoreCase))
        return "legal text (must stay readable)";
    return "other readable file";
}

// ------------------------------------------------------------ secrets

// A real secret must never ship at all — not even inside the pack,
// whose key ships with the program. Empty placeholders are fine.
static void ScanForSecrets(string relative, byte[] bytes, List<string>? problems = null)
{
    string text;
    try { text = Encoding.UTF8.GetString(bytes); }
    catch { return; }

    void Flag(string what)
    {
        var message = $"possible plaintext secret in {relative} ({what}); remove it before packaging — secrets never ship, encrypted or not.";
        if (problems is null)
            throw new InvalidDataException(message);
        problems.Add(message);
    }

    if (text.Contains("-----BEGIN", StringComparison.Ordinal)
        && text.Contains("PRIVATE KEY-----", StringComparison.Ordinal))
        Flag("private key block");

    // JSON-style "Password": "value" / "ApiKey": "value" with a
    // non-empty value that is not an obvious placeholder. The key
    // must be a credential field name itself (not a localization key
    // such as ChangePassword) and the value must look like a secret
    // token, not a label or sentence (no spaces).
    // Localization/error catalogs are UI text by construction
    // ("Password": "Password"); credential fields live in config.
    var isCatalog = relative.Contains("/Lang/", StringComparison.OrdinalIgnoreCase)
                    || relative.Contains("/Errors/", StringComparison.OrdinalIgnoreCase);
    foreach (Match match in isCatalog
                 ? Enumerable.Empty<Match>()
                 : Regex.Matches(text,
                     "\"(?<k>password|passwd|pwd|smtppassword|certificatepassword|secret|clientsecret|webhooksecret|apikey|api_key|apisecret|accesstoken|privatekey|encryptionkey|backupencryptionkey|serverkey)\"\\s*:\\s*\"(?<v>[^\"]+)\"",
                     RegexOptions.IgnoreCase))
    {
        var value = match.Groups["v"].Value.Trim();
        if (value.Length >= 4
            && !value.Any(char.IsWhiteSpace)
            && !value.StartsWith("{", StringComparison.Ordinal)
            && !value.Contains("example", StringComparison.OrdinalIgnoreCase)
            && !value.Contains("placeholder", StringComparison.OrdinalIgnoreCase)
            && !value.Contains("change", StringComparison.OrdinalIgnoreCase))
            Flag($"non-empty {match.Groups["k"].Value}");
    }

    if (Regex.IsMatch(text, @"(?i)(password|pwd)\s*=\s*[^;\s""']{4,}"))
        Flag("connection-string password");
}

// ------------------------------------------------------------ helpers

static IEnumerable<string> Enumerate(string root)
    => Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

static string Full(string root, string relative)
    => Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

static void RemoveEmptyDirectories(string root)
{
    foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                 .OrderByDescending(d => d.Length))
    {
        // Keep the migration folders: directory resolution and repair
        // tooling expect the layout even though the SQL is packed.
        var relative = Path.GetRelativePath(root, directory).Replace('\\', '/');
        if (relative.StartsWith("dba", StringComparison.OrdinalIgnoreCase)
            || relative.StartsWith("pgsql", StringComparison.OrdinalIgnoreCase))
            continue;
        if (!Directory.EnumerateFileSystemEntries(directory).Any())
            Directory.Delete(directory);
    }
}
