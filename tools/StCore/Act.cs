using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShouTech.Tools;

/// <summary>
/// Signed activation result. Issued by the company after the person
/// enters the small password sent to their own email, or delivered
/// as a signed file. Bound to device and protection dongle, time
/// limited, nonce-bearing. There is no general password for all
/// customers: the password only authenticates the person to the
/// company, the signed payload is what activates.
/// </summary>
public sealed record ActivationPayload(
    string Email,
    string DeviceId,
    string DongleSerial,
    string Edition,
    DateTime IssuedUtc,
    DateTime ExpiresUtc,
    string Nonce,
    string CompanyName = "",
    string Modules = "",
    int MaxUsers = 0,
    int MaxCompanies = 0,
    // PBKDF2 verifier of the person's own password, never the
    // password itself: pbkdf2-sha256$iterations$salt$hash.
    string PasswordVerifier = "",
    // Hash of the device fingerprint, never raw hardware numbers.
    string DeviceFingerprintHash = "");

/// <summary>
/// Per-user activation file (Man 2026-12-30): each user has their
/// own file carrying their email, a strong PBKDF2 password verifier
/// (never the plain password), hashed device fingerprint, company
/// name, dongle number, modules, limits and expiry. The whole file
/// is encrypted with AES-256-GCM under a key derived per file by
/// PBKDF2-HMAC-SHA256 (600k iterations, random salt) from the
/// person's password bound to the device id — no fixed key in the
/// program — and signed RSA-PSS by the company private key; only
/// the company public key ships in the program. Nothing readable
/// remains except a minimal header (magic, version, algorithm id,
/// salt, nonce). Flipping one byte, a foreign signature, a wrong
/// password, or copying the file to another device/user rejects it.
/// </summary>
public static class ActivationSign
{
    private static readonly byte[] Magic = "STACT1"u8.ToArray();
    private const int Iterations = 600_000;

    public static string PasswordVerifier(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            password, salt, Iterations, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256${Iterations}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool CheckPassword(string password, string verifier)
    {
        var parts = verifier.Split('$');
        if (parts.Length != 4 || parts[0] != "pbkdf2-sha256" ||
            !int.TryParse(parts[1], out var iterations))
            return false;
        try
        {
            var salt = Convert.FromBase64String(parts[2]);
            var expected = Convert.FromBase64String(parts[3]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(
                password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static byte[] FileKey(string password, string deviceId, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(
            password + "|" + deviceId.Trim().ToLowerInvariant(),
            salt, Iterations, HashAlgorithmName.SHA256, 32);

    /// <summary>Company-side file creation (tests and future server).</summary>
    public static byte[] CreateFile(
        ActivationPayload payload, string password, string rsaPrivateKeyPem)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var plain = JsonSerializer.SerializeToUtf8Bytes(new
        {
            payload.Email, payload.DeviceId, payload.DongleSerial,
            payload.Edition, payload.IssuedUtc, payload.ExpiresUtc,
            payload.Nonce, payload.CompanyName, payload.Modules,
            payload.MaxUsers, payload.MaxCompanies,
            payload.PasswordVerifier, payload.DeviceFingerprintHash,
        });
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(FileKey(password, payload.DeviceId, salt), 16))
            aes.Encrypt(nonce, plain, cipher, tag);

        using var body = new MemoryStream();
        body.Write(Magic);
        body.WriteByte(1); // format version
        body.WriteByte(1); // algorithm: AES-256-GCM + PBKDF2 + RSA-PSS
        body.Write(salt);
        body.Write(nonce);
        body.Write(tag);
        body.Write(cipher);
        var bodyBytes = body.ToArray();

        using var rsa = RSA.Create();
        rsa.ImportFromPem(rsaPrivateKeyPem);
        var signature = rsa.SignData(bodyBytes, HashAlgorithmName.SHA256,
            RSASignaturePadding.Pss);
        using var file = new MemoryStream();
        file.Write(bodyBytes);
        file.Write(signature);
        file.Write(BitConverter.GetBytes(signature.Length));
        return file.ToArray();
    }

    /// <summary>
    /// Opens an activation file: verifies the RSA-PSS signature
    /// first, then decrypts with the person's password bound to
    /// this device, then checks email, password verifier, device
    /// and expiry. Any failure rejects the whole file.
    /// </summary>
    public static (ActivationPayload? Payload, string Reason) OpenFile(
        byte[] fileBytes, string email, string password, string deviceId,
        string dongleSerial, string rsaPublicKeyPem, DateTime nowUtc)
    {
        ArgumentNullException.ThrowIfNull(fileBytes);
        if (string.IsNullOrWhiteSpace(rsaPublicKeyPem))
            return (null, "The company public key is not configured yet.");
        var headerLen = Magic.Length + 2 + 16 + 12 + 16;
        if (fileBytes.Length < headerLen + 4 ||
            !fileBytes.AsSpan(0, Magic.Length).SequenceEqual(Magic) ||
            fileBytes[Magic.Length] != 1 || fileBytes[Magic.Length + 1] != 1)
            return (null, "This is not a ShouTech activation file.");
        var sigLen = BitConverter.ToInt32(fileBytes, fileBytes.Length - 4);
        if (sigLen <= 0 || fileBytes.Length < headerLen + 4 + sigLen)
            return (null, "The activation file is damaged.");
        var body = fileBytes[..^(4 + sigLen)];
        var signature = fileBytes[^(4 + sigLen)..^4];
        try
        {
            using var rsa = RSA.Create();
            rsa.ImportFromPem(rsaPublicKeyPem);
            if (!rsa.VerifyData(body, signature, HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pss))
                return (null, "The activation signature is invalid.");
        }
        catch (Exception ex) when (ex is CryptographicException or ArgumentException)
        {
            return (null, "The activation signature could not be verified.");
        }

        var offset = Magic.Length + 2;
        var salt = fileBytes[offset..(offset + 16)]; offset += 16;
        var nonce = fileBytes[offset..(offset + 12)]; offset += 12;
        var tag = fileBytes[offset..(offset + 16)]; offset += 16;
        var cipher = body[offset..];
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(FileKey(password, deviceId, salt), 16);
            aes.Decrypt(nonce, cipher, tag, plain);
        }
        catch (CryptographicException)
        {
            return (null,
                "Email, password or device does not match this activation file.");
        }

        ActivationPayload payload;
        try
        {
            payload = JsonSerializer.Deserialize<ActivationPayload>(plain)
                ?? throw new JsonException("empty");
        }
        catch (JsonException)
        {
            return (null, "The activation file is damaged.");
        }
        if (!string.Equals(payload.Email.Trim(), email.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return (null, "This activation file belongs to a different user.");
        if (payload.PasswordVerifier.Length > 0 &&
            !CheckPassword(password, payload.PasswordVerifier))
            return (null, "Email or password is incorrect.");
        if (!string.Equals(payload.DeviceId.Trim(), deviceId.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return (null, "This activation belongs to a different device.");
        if (payload.DongleSerial.Length > 0 && dongleSerial.Length > 0 &&
            !string.Equals(payload.DongleSerial.Trim(), dongleSerial.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return (null, "This activation belongs to a different protection dongle.");
        if (nowUtc > payload.ExpiresUtc)
            return (null, "This activation has expired.");
        if (payload.IssuedUtc > nowUtc.AddMinutes(10))
            return (null, "This activation is not valid yet.");
        return (payload, "");
    }

}

/// <summary>
/// Stored activation state on this device: only expiry, edition and
/// dongle number — never the email or password.
/// </summary>
public static class ActivationStore
{
    public static void Save(ActivationPayload payload, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var file = path ?? ToolPaths.ActivationFile;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(new
        {
            payload.ExpiresUtc,
            payload.Edition,
            payload.DongleSerial,
        }));
        // Activating never deletes data; it only ends demo mode.
        if (File.Exists(ToolPaths.DemoFile))
            File.Delete(ToolPaths.DemoFile);
    }

    public static ActivationPayload? Read(string? path = null)
    {
        var file = path ?? ToolPaths.ActivationFile;
        if (!File.Exists(file))
            return null;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var expires = doc.RootElement.TryGetProperty("ExpiresUtc", out var e) &&
                          e.TryGetDateTime(out var d) ? d : DateTime.MinValue;
            var edition = doc.RootElement.TryGetProperty("Edition", out var ed)
                ? ed.GetString() ?? "" : "";
            var dongle = doc.RootElement.TryGetProperty("DongleSerial", out var dg)
                ? dg.GetString() ?? "" : "";
            return new ActivationPayload("", "", dongle, edition,
                DateTime.MinValue, expires, "");
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    public static bool IsActivated(DateTime nowUtc)
    {
        var payload = Read();
        return payload is not null && nowUtc <= payload.ExpiresUtc;
    }
}

/// <summary>
/// Limited activation attempts with escalating lockout, persisted so
/// restarting the tool does not reset the count.
/// </summary>
public sealed class AttemptLimiter
{
    public const int MaxAttempts = 5;
    private readonly string _path;
    private int _failures;
    private DateTime _lockedUntilUtc = DateTime.MinValue;

    public AttemptLimiter(string? path = null)
    {
        _path = path ?? ToolPaths.AttemptsFile;
        Load();
    }

    public bool IsLocked(DateTime nowUtc) => nowUtc < _lockedUntilUtc;
    public DateTime LockedUntilUtc => _lockedUntilUtc;
    public int Failures => _failures;

    public void RecordFailure(DateTime nowUtc)
    {
        _failures++;
        if (_failures >= MaxAttempts)
        {
            // 15 minutes, doubling per further block of failures.
            var blocks = _failures / MaxAttempts;
            _lockedUntilUtc = nowUtc.AddMinutes(15 * Math.Pow(2, blocks - 1));
        }
        Save();
    }

    public void RecordSuccess()
    {
        _failures = 0;
        _lockedUntilUtc = DateTime.MinValue;
        Save();
    }

    private void Load()
    {
        if (!File.Exists(_path))
            return;
        try
        {
            var text = ToolState.Read(_path);
            if (text is null) { _failures = MaxAttempts; _lockedUntilUtc = DateTime.UtcNow.AddMinutes(15); return; }
            using var doc = JsonDocument.Parse(text);
            if (doc.RootElement.TryGetProperty("failures", out var f))
                _failures = f.GetInt32();
            if (doc.RootElement.TryGetProperty("lockedUntilUtc", out var l) &&
                DateTime.TryParse(l.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.AdjustToUniversal, out var until))
                _lockedUntilUtc = until;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            // Damaged/tampered state fails closed, never resets.
            _failures = MaxAttempts;
            _lockedUntilUtc = DateTime.UtcNow.AddMinutes(15);
        }
    }

    private void Save()
    {
        ToolState.Write(_path, JsonSerializer.Serialize(new
        {
            failures = _failures,
            lockedUntilUtc = _lockedUntilUtc.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
        }));
    }
}

/// <summary>Documented online activation contract (no server yet).</summary>
public interface IActivationTransport
{
    Task<byte[]> ActivateAsync(
        string email, string password, string deviceId, string dongleSerial,
        string appVersion, CancellationToken ct = default);
}

/// <summary>HTTPS activation, only when the endpoint is configured.</summary>
public sealed class HttpActivationTransport : IActivationTransport
{
    private readonly string _endpoint;
    private readonly HttpClient _http;

    public HttpActivationTransport(string endpoint, HttpClient? http = null)
    {
        if (!ToolConfig.IsHttps(endpoint))
            throw new InvalidOperationException("Activation endpoint is not configured.");
        _endpoint = endpoint.TrimEnd('/');
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task<byte[]> ActivateAsync(
        string email, string password, string deviceId, string dongleSerial,
        string appVersion, CancellationToken ct = default)
    {
        // The password is sent once over HTTPS and never stored or logged.
        var body = JsonSerializer.Serialize(new
        {
            email, password, deviceId, dongleSerial, appVersion,
        });
        using var response = await _http.PostAsync(
            $"{_endpoint}/activate",
            new StringContent(body, Encoding.UTF8, "application/json"), ct)
            .ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        // The server returns the same encrypted, RSA-PSS-signed
        // per-user activation file as the file path.
        return await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
    }
}

/// <summary>
/// Local simulation for tests only: a per-person password (never a
/// general one) exchanged for a signed, device-bound payload.
/// </summary>
public sealed class MockActivationServer : IActivationTransport
{
    private readonly Dictionary<string, string> _passwords;
    private readonly string _privateKeyPem;

    public MockActivationServer(Dictionary<string, string> passwords, string privateKeyPem)
    {
        _passwords = passwords;
        _privateKeyPem = privateKeyPem;
    }

    public Task<byte[]> ActivateAsync(
        string email, string password, string deviceId, string dongleSerial,
        string appVersion, CancellationToken ct = default)
    {
        if (!_passwords.TryGetValue(email.Trim().ToLowerInvariant(), out var expected) ||
            !string.Equals(expected, password, StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Email or password is incorrect.");
        var now = DateTime.UtcNow;
        var payload = new ActivationPayload(
            email.Trim().ToLowerInvariant(), deviceId, dongleSerial, "full",
            now, now.AddYears(1), Guid.NewGuid().ToString("N"),
            CompanyName: "Mock Company", Modules: "all",
            MaxUsers: 5, MaxCompanies: 2,
            PasswordVerifier: ActivationSign.PasswordVerifier(password),
            DeviceFingerprintHash: Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(deviceId))));
        return Task.FromResult(
            ActivationSign.CreateFile(payload, password, _privateKeyPem));
    }
}

/// <summary>
/// Demo without activation (Man 2026-12-30): display only, a clear
/// badge in the main window, 50 entries or invoices in total, most
/// windows and operations disabled by this explicit list. Activating
/// later deletes nothing. Man decided 2026-12-30 that demo 50
/// REPLACES the former 15-day/100-journal-voucher trial entirely;
/// that path is removed from the main program. Anti-reset: a
/// signed encrypted record duplicated in ProgramData, HKLM/HKCU
/// registry, AppData Local/Roaming, DPAPI store and the company
/// database, bound to a hashed device fingerprint with a
/// high-water timestamp and a monotonic counter; reinstall on the
/// same device is detected and stops work until activation. The
/// company server, when it exists, knows device/email and never
/// re-grants; a present dongle carries the counter. Honest limit:
/// a fully offline device with every trace deleted, or a fresh
/// Windows, cannot be prevented absolutely without server/dongle.
/// </summary>
public static class DemoPolicy
{
    public const int DocumentLimit = 50;

    /// <summary>Ribbon keys allowed in demo: display and entry basics.</summary>
    public static IReadOnlySet<string> AllowedWindows { get; } =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Tools.Home", "Tools.Calculator", "Tools.Options",
            "Sales.Invoice", "Purchases.Invoice", "Accounting.Journal",
            "Warehouse.Items", "Accounts.Chart", "Reports.Balance",
            "Tools.ContactCompany", "Tools.Activate", "Tools.ServerInfo",
        };

    public static bool WindowAllowed(string ribbonKey) =>
        AllowedWindows.Contains(ribbonKey);

    public static (bool Allowed, int Remaining) Evaluate(int entriesAndInvoices) =>
        (entriesAndInvoices < DocumentLimit,
         Math.Max(0, DocumentLimit - entriesAndInvoices));

    public static bool IsDemoActive() => File.Exists(ToolPaths.DemoFile);

    public static void StartDemo()
    {
        ToolState.Write(ToolPaths.DemoFile, JsonSerializer.Serialize(new
        {
            startedUtc = DateTime.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            limit = DocumentLimit,
        }));
    }
}
