using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShouTech.Tools;

/// <summary>
/// Signed update package: a zip holding manifest.json, manifest.sig
/// and the program files. The manifest lists every file with its
/// SHA-256 and is ECDSA-signed by the company key. Applying backs up
/// replaced files first and rolls back on any failure, so a failed
/// update leaves the previous program intact (stage 16.4). With no
/// update server yet, packages arrive as local files only.
/// </summary>
public sealed record UpdateManifest(
    string Version,
    IReadOnlyDictionary<string, string> Files);

public static class UpdatePack
{
    public static byte[] Canonical(UpdateManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        var builder = new StringBuilder();
        builder.Append(manifest.Version).Append('\n');
        foreach (var pair in manifest.Files.OrderBy(p => p.Key, StringComparer.Ordinal))
            builder.Append(pair.Key).Append('=').Append(pair.Value).Append('\n');
        return Encoding.UTF8.GetBytes(builder.ToString());
    }

    /// <summary>Builds a signed package (company side and tests).</summary>
    public static void Create(
        string zipPath, string version,
        IReadOnlyDictionary<string, byte[]> files, string privateKeyPem)
    {
        ArgumentNullException.ThrowIfNull(files);
        var hashes = files.ToDictionary(
            p => p.Key,
            p => Convert.ToHexString(SHA256.HashData(p.Value)),
            StringComparer.Ordinal);
        var manifest = new UpdateManifest(version, hashes);
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(privateKeyPem);
        var signature = ecdsa.SignData(Canonical(manifest), HashAlgorithmName.SHA256);

        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        WriteEntry(zip, "manifest.json", Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(new { version, files = hashes })));
        WriteEntry(zip, "manifest.sig", signature);
        foreach (var pair in files)
            WriteEntry(zip, pair.Key, pair.Value);
    }

    private static void WriteEntry(ZipArchive zip, string name, byte[] data)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        stream.Write(data, 0, data.Length);
    }

    /// <summary>Verifies signature and every file hash; throws on any mismatch.</summary>
    public static UpdateManifest Verify(string zipPath, string publicKeyPem)
    {
        if (string.IsNullOrWhiteSpace(publicKeyPem))
            throw new InvalidOperationException(
                "The company public key is not configured yet; refusing an unverifiable update.");
        using var zip = ZipFile.OpenRead(zipPath);
        var manifestEntry = zip.GetEntry("manifest.json")
            ?? throw new InvalidDataException("Update package has no manifest.");
        var signatureEntry = zip.GetEntry("manifest.sig")
            ?? throw new InvalidDataException("Update package is not signed.");

        UpdateManifest manifest;
        using (var reader = new StreamReader(manifestEntry.Open()))
        using (var doc = JsonDocument.Parse(reader.ReadToEnd()))
        {
            var version = doc.RootElement.GetProperty("version").GetString() ?? "";
            var files = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var pair in doc.RootElement.GetProperty("files").EnumerateObject())
                files[pair.Name] = pair.Value.GetString() ?? "";
            manifest = new UpdateManifest(version, files);
        }

        byte[] signature;
        using (var stream = signatureEntry.Open())
        using (var memory = new MemoryStream())
        {
            stream.CopyTo(memory);
            signature = memory.ToArray();
        }
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportFromPem(publicKeyPem);
        if (!ecdsa.VerifyData(Canonical(manifest), signature, HashAlgorithmName.SHA256))
            throw new InvalidDataException("Update package signature is invalid.");

        foreach (var pair in manifest.Files)
        {
            SafeRelativePath(pair.Key);
            var entry = zip.GetEntry(pair.Key)
                ?? throw new InvalidDataException($"Update package is missing {pair.Key}.");
            using var stream = entry.Open();
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            if (!string.Equals(hash, pair.Value, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Update file {pair.Key} hash mismatch.");
        }
        return manifest;
    }

    /// <summary>Rejects absolute paths and zip-slip traversal.</summary>
    public static string SafeRelativePath(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || Path.IsPathRooted(name) ||
            name.Split('/', '\\').Any(part => part is ".." or ""))
            throw new InvalidDataException($"Unsafe path in update package: {name}");
        return name.Replace('\\', '/');
    }

    /// <summary>
    /// Applies a verified package into the install folder with a
    /// backup of every replaced file; on failure the backup is
    /// restored and the error rethrown. Returns the backup folder.
    /// </summary>
    public static string Apply(string zipPath, string publicKeyPem, string installDir)
    {
        var manifest = Verify(zipPath, publicKeyPem);
        var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss",
            System.Globalization.CultureInfo.InvariantCulture);
        var backupDir = Path.Combine(installDir, ".update-backup", stamp);
        var replaced = new List<string>();
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            foreach (var name in manifest.Files.Keys)
            {
                var relative = SafeRelativePath(name);
                var target = Path.Combine(installDir,
                    relative.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(target))
                {
                    var backup = Path.Combine(backupDir,
                        relative.Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
                    File.Copy(target, backup, overwrite: true);
                }
                replaced.Add(relative);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                var entry = zip.GetEntry(name)!;
                var temp = target + ".new";
                using (var source = entry.Open())
                using (var dest = File.Create(temp))
                    source.CopyTo(dest);
                File.Move(temp, target, overwrite: true);
            }
            return backupDir;
        }
        catch
        {
            Rollback(installDir, backupDir, replaced);
            throw;
        }
    }

    /// <summary>Restores files from an update backup folder.</summary>
    public static void Rollback(
        string installDir, string backupDir, IEnumerable<string>? only = null)
    {
        var names = only?.ToArray() ??
            (Directory.Exists(backupDir)
                ? Directory.GetFiles(backupDir, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(backupDir, f)
                        .Replace(Path.DirectorySeparatorChar, '/'))
                    .ToArray()
                : Array.Empty<string>());
        foreach (var relative in names)
        {
            var backup = Path.Combine(backupDir,
                relative.Replace('/', Path.DirectorySeparatorChar));
            var target = Path.Combine(installDir,
                relative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(backup))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Copy(backup, target, overwrite: true);
            }
            else if (File.Exists(target))
            {
                // The file did not exist before the update; removing
                // the newly added file completes the rollback.
                File.Delete(target);
            }
        }
    }

    /// <summary>
    /// Program repair: compares installed files with a verified
    /// package manifest and restores missing or damaged ones from
    /// the package. Company data is never touched (it lives outside
    /// the install folder). Returns what was restored.
    /// </summary>
    public static IReadOnlyList<string> RepairProgram(
        string zipPath, string publicKeyPem, string installDir)
    {
        var manifest = Verify(zipPath, publicKeyPem);
        var restored = new List<string>();
        using var zip = ZipFile.OpenRead(zipPath);
        foreach (var pair in manifest.Files)
        {
            var relative = SafeRelativePath(pair.Key);
            var target = Path.Combine(installDir,
                relative.Replace('/', Path.DirectorySeparatorChar));
            var damaged = !File.Exists(target) ||
                !string.Equals(
                    Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(target))),
                    pair.Value, StringComparison.OrdinalIgnoreCase);
            if (!damaged)
                continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var entry = zip.GetEntry(pair.Key)!;
            using var source = entry.Open();
            using var dest = File.Create(target);
            source.CopyTo(dest);
            restored.Add(relative);
        }
        return restored;
    }
}
