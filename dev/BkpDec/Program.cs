// BkpDec — developer-only vendor backup decryptor (stage 5).
//
// Opens the plain outer ZIP (no password, by design), verifies the
// manifest fingerprint and sender signature, company and date
// BEFORE decrypting, unwraps the data key with the vendor private
// key, and writes one restore-ready ShouTech package (.stb) — never
// scattered plaintext data. The private key comes from an encrypted
// PEM file outside this repository (passphrase from the environment
// or an interactive prompt, never stored or logged) or, when the
// owner's HSM is present, a PKCS#11 module with PIN. HSM use is an
// interface here and an owner-machine proof gap: no HSM exists on
// the build machine, so only the encrypted-file path is tested.
// Every run appends an audit line naming the customer request and
// who verified the customer's identity; keys and passphrases are
// never written to the audit log, and key material is zeroed.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShouTech.App.Services;

internal interface IVndKeyProvider
{
    RSA LoadPrivateKey();
}

/// <summary>Encrypted PEM private key file outside the project,
/// unlocked by a passphrase that is never stored or logged.</summary>
internal sealed class EncryptedFileKeyProvider(string path, string passphrase)
    : IVndKeyProvider
{
    public RSA LoadPrivateKey()
    {
        var rsa = RSA.Create();
        rsa.ImportFromEncryptedPem(File.ReadAllText(path), passphrase);
        return rsa;
    }
}

/// <summary>PKCS#11/HSM key provider interface. The module path,
/// slot and PIN come from the operator at run time; the private key
/// never leaves the token. Implementation against a real token is
/// owner-machine proof still owed — this build fails closed with a
/// clear message instead of pretending HSM support.</summary>
internal sealed class Pkcs11KeyProvider(string modulePath, string slot, string pin)
    : IVndKeyProvider
{
    public RSA LoadPrivateKey() =>
        throw new NotSupportedException(
            $"PKCS#11 module '{modulePath}' slot '{slot}' was requested, " +
            "but no HSM has been proven with this tool yet (owner-machine " +
            "gap). Use the encrypted key file path, or prove the token " +
            "first. The PIN was not stored or logged (length " +
            pin.Length + ").");
}

internal static class Program
{
    private static int Main(string[] args)
    {
        var options = Parse(args);
        string Required(string name) => options.TryGetValue(name, out var v)
            ? v : throw new ArgumentException(
                $"Missing --{name}. Usage: BkpDec --zip <copy.zip> " +
                "--key <encrypted-private.pem> --out <restore.stb> " +
                "--request <customer-request-id> --verified-by <name> " +
                "[--audit <audit.log>] [--pkcs11 <module> --slot <n>]");
        try
        {
            var zipPath = Required("zip");
            var outPath = Required("out");
            var requestId = Required("request");
            var verifiedBy = Required("verified-by");
            var auditPath = options.GetValueOrDefault("audit", "bkpdec-audit.log");

            var zipBytes = File.ReadAllBytes(zipPath);
            // Verify before decrypt: manifest, company, date, hash,
            // signature are checked inside Open before unwrapping;
            // Inspect first so the operator sees whose copy this is.
            var (manifest, _) = VndBkp.Inspect(zipBytes);
            Console.WriteLine(
                $"Company: {manifest.Meta.CompanyName} " +
                $"({manifest.Meta.CompanyCode}) <{manifest.Meta.Email}>");
            Console.WriteLine(
                $"Package: {manifest.Meta.PackageId}  " +
                $"Date: {manifest.Meta.CreatedUtc}");
            Console.WriteLine($"Inner SHA-256: {manifest.InnerSha256}");

            IVndKeyProvider provider;
            if (options.TryGetValue("pkcs11", out var module))
            {
                var pin = Environment.GetEnvironmentVariable(
                    "SHOUTECH_BKPDEC_PIN") ?? PromptSecret("HSM PIN: ");
                provider = new Pkcs11KeyProvider(
                    module, options.GetValueOrDefault("slot", "0"), pin);
            }
            else
            {
                var passphrase = Environment.GetEnvironmentVariable(
                    "SHOUTECH_BKPDEC_PASSPHRASE")
                    ?? PromptSecret("Key passphrase: ");
                provider = new EncryptedFileKeyProvider(
                    Required("key"), passphrase);
            }

            using var privateKey = provider.LoadPrivateKey();
            var (meta, package) = VndBkp.Open(zipBytes, privateKey);
            var temp = outPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllBytes(temp, package);
            File.Move(temp, outPath, overwrite: false);
            var packageHash = Convert.ToHexString(SHA256.HashData(package))
                .ToLowerInvariant();
            AppendAudit(auditPath, new
            {
                atUtc = DateTime.UtcNow.ToString("o"),
                requestId,
                verifiedBy,
                companyCode = meta.CompanyCode,
                companyName = meta.CompanyName,
                email = meta.Email,
                packageId = meta.PackageId,
                backupDateUtc = meta.CreatedUtc,
                innerSha256 = manifest.InnerSha256,
                restoredPackageSha256 = packageHash,
                restoredBytes = package.Length,
                result = "decrypted"
            });
            Console.WriteLine(
                $"Restore package written: {outPath} " +
                $"({package.Length} bytes, SHA-256 {packageHash})");
            Console.WriteLine($"Audit appended: {auditPath}");
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException
            or InvalidDataException or CryptographicException
            or NotSupportedException or IOException)
        {
            // Refusals name the reason; no key material is printed.
            Console.Error.WriteLine("BkpDec refused: " + ex.Message);
            return 2;
        }
    }

    private static void AppendAudit(string path, object entry)
    {
        var line = JsonSerializer.Serialize(entry) + "\n";
        File.AppendAllText(path, line, Encoding.UTF8);
    }

    private static string PromptSecret(string label)
    {
        Console.Write(label);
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

    private static Dictionary<string, string> Parse(string[] args)
    {
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < args.Length; i += 2)
            if (args[i].StartsWith("--", StringComparison.Ordinal))
                options[args[i][2..]] = args[i + 1];
        return options;
    }
}
