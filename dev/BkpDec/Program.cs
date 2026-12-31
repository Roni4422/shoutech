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

using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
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
        var pem = File.ReadAllText(path);
        var rsa = RSA.Create();
        // Encrypted PEM is the expected custody form; a plain
        // PEM is accepted only because the owner may hold the
        // key that way — either way it is read once, never
        // stored or logged by this tool.
        if (pem.Contains("ENCRYPTED", StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(passphrase))
                throw new CryptographicException(
                    "This key file is encrypted; enter its passphrase.");
            rsa.ImportFromEncryptedPem(pem, passphrase);
        }
        else
        {
            rsa.ImportFromPem(pem);
        }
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
    /// <summary>Simple window on double-click (owner
    /// 2026-12-31: simple programs); with arguments the same
    /// commands run on the console. One logic path either way.</summary>
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length > 0)
        {
            AllocConsole();
            return RunCli(args);
        }
        var app = new Application();
        return app.Run(new DecryptWindow());
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool AllocConsole();

    /// <summary>Verify-only summary shown before decrypting:
    /// whose copy this is, from the signed manifest.</summary>
    internal static string InspectSummary(string zipPath)
    {
        var (manifest, _) = VndBkp.Inspect(File.ReadAllBytes(zipPath));
        return $"Company: {manifest.Meta.CompanyName} " +
               $"({manifest.Meta.CompanyCode}) <{manifest.Meta.Email}>\n" +
               $"Package: {manifest.Meta.PackageId}  " +
               $"Date: {manifest.Meta.CreatedUtc}\n" +
               $"Inner SHA-256: {manifest.InnerSha256}";
    }

    /// <summary>The one decrypt path, shared by window and CLI:
    /// verify manifest/signature/company/date inside Open before
    /// unwrapping, write one restore-ready package, append the
    /// audit line. Key and passphrase are never stored/logged.</summary>
    internal static string Decrypt(
        string zipPath, string keyPath, string passphrase,
        string outPath, string requestId, string verifiedBy,
        string auditPath)
    {
        var zipBytes = File.ReadAllBytes(zipPath);
        var (manifest, _) = VndBkp.Inspect(zipBytes);
        using var privateKey =
            new EncryptedFileKeyProvider(keyPath, passphrase).LoadPrivateKey();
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
        return $"Restore package written: {outPath} " +
               $"({package.Length} bytes, SHA-256 {packageHash})\n" +
               $"Audit appended: {auditPath}";
    }

    private static int RunCli(string[] args)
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

            Console.WriteLine(InspectSummary(zipPath));

            if (options.TryGetValue("pkcs11", out var module))
            {
                var pin = Environment.GetEnvironmentVariable(
                    "SHOUTECH_BKPDEC_PIN") ?? PromptSecret("HSM PIN: ");
                // Fails closed until a token is proven (see provider).
                using var hsmKey = new Pkcs11KeyProvider(
                    module, options.GetValueOrDefault("slot", "0"), pin)
                    .LoadPrivateKey();
            }
            var passphrase = Environment.GetEnvironmentVariable(
                "SHOUTECH_BKPDEC_PASSPHRASE")
                ?? PromptSecret("Key passphrase (empty for plain key): ");
            Console.WriteLine(Decrypt(
                zipPath, Required("key"), passphrase, outPath,
                requestId, verifiedBy, auditPath));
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

/// <summary>
/// The simple decrypt window (owner 2026-12-31): choose the ZIP
/// copy, choose the private key file, see company/email/date
/// after verification, press Decrypt, get one restore-ready
/// package and an audit line. Nothing else. Built in code so the
/// tool stays one file; all logic is Program.Decrypt above.
/// </summary>
internal sealed class DecryptWindow : Window
{
    private readonly TextBox _zip = new();
    private readonly TextBox _key = new();
    private readonly PasswordBox _passphrase = new();
    private readonly TextBox _request = new();
    private readonly TextBox _verifiedBy = new();
    private readonly TextBox _output = new() { Text = "restore.stb" };
    private readonly TextBox _status = new()
    {
        IsReadOnly = true,
        TextWrapping = TextWrapping.Wrap,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Text = "Choose the backup ZIP, then Inspect to see whose copy it is."
    };

    public DecryptWindow()
    {
        Title = "ShouTech Backup Decryptor (developer only)";
        Width = 560;
        Height = 520;
        MinWidth = 480;
        MinHeight = 440;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        FontSize = 12;

        var grid = new Grid { Margin = new Thickness(12) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        for (var i = 0; i < 8; i++)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition
            { Height = new GridLength(1, GridUnitType.Star) });

        void Row(int row, string label, Control field, string? browse = null)
        {
            var text = new TextBlock
                { Text = label, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(text, row);
            Grid.SetColumn(text, 0);
            grid.Children.Add(text);
            field.Margin = new Thickness(0, 2, 0, 2);
            Grid.SetRow(field, row);
            Grid.SetColumn(field, 1);
            grid.Children.Add(field);
            if (browse is null || field is not TextBox box)
                return;
            var button = new Button
                { Content = "Browse…", Margin = new Thickness(6, 2, 0, 2) };
            button.Click += (_, _) =>
            {
                var dialog = browse == "save"
                    ? (FileDialog)new SaveFileDialog
                        { Filter = "Restore package (*.stb)|*.stb|All files (*.*)|*.*",
                          FileName = "restore.stb" }
                    : new OpenFileDialog { Filter = browse };
                if (dialog.ShowDialog(this) == true)
                    box.Text = dialog.FileName;
            };
            Grid.SetRow(button, row);
            Grid.SetColumn(button, 2);
            grid.Children.Add(button);
        }

        Row(0, "Backup ZIP", _zip, "Backup copies (*.zip)|*.zip|All files (*.*)|*.*");
        Row(1, "Private key file", _key, "PEM key files (*.pem)|*.pem|All files (*.*)|*.*");
        Row(2, "Key passphrase", _passphrase);
        Row(3, "Customer request", _request);
        Row(4, "Identity verified by", _verifiedBy);
        Row(5, "Output package", _output, "save");

        var inspect = new Button { Content = "Inspect", Width = 140, Height = 30 };
        inspect.Click += (_, _) => Run(() =>
            Program.InspectSummary(_zip.Text.Trim()));
        var decrypt = new Button
            { Content = "Decrypt", Width = 180, Height = 30,
              Margin = new Thickness(8, 0, 0, 0) };
        decrypt.Click += (_, _) => Run(() =>
        {
            if (_request.Text.Trim().Length == 0 ||
                _verifiedBy.Text.Trim().Length == 0)
                throw new ArgumentException(
                    "Customer request and identity verifier are required for the audit line.");
            var result = Program.Decrypt(
                _zip.Text.Trim(), _key.Text.Trim(), _passphrase.Password,
                _output.Text.Trim(), _request.Text.Trim(),
                _verifiedBy.Text.Trim(), "bkpdec-audit.log");
            _passphrase.Clear();
            return result;
        });
        var buttons = new StackPanel
            { Orientation = Orientation.Horizontal,
              Margin = new Thickness(0, 8, 0, 4) };
        buttons.Children.Add(inspect);
        buttons.Children.Add(decrypt);
        Grid.SetRow(buttons, 6);
        Grid.SetColumnSpan(buttons, 3);
        grid.Children.Add(buttons);

        var note = new TextBlock
        {
            Text = "Developer only. The key is read once and never stored or logged; " +
                   "decryption writes one restore-ready package, never scattered data.",
            TextWrapping = TextWrapping.Wrap,
            Foreground = System.Windows.Media.Brushes.Gray,
            Margin = new Thickness(0, 2, 0, 2)
        };
        Grid.SetRow(note, 7);
        Grid.SetColumnSpan(note, 3);
        grid.Children.Add(note);

        _status.Margin = new Thickness(0, 6, 0, 0);
        Grid.SetRow(_status, 8);
        Grid.SetColumnSpan(_status, 3);
        grid.Children.Add(_status);
        Content = grid;
    }

    private void Run(Func<string> action)
    {
        try
        {
            _status.Text = action();
        }
        catch (Exception ex) when (ex is ArgumentException
            or InvalidDataException or CryptographicException
            or NotSupportedException or IOException)
        {
            _status.Text = "Refused: " + ex.Message;
        }
    }
}
