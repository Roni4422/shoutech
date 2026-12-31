using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ShouTech.Domain;

namespace ShouTech.Tools;

/// <summary>Image rules for the support chat (stage 14.4).</summary>
public static class ImageRules
{
    /// <summary>Clear size limit shown to the user, after compression.</summary>
    public const int MaxBytes = 5 * 1024 * 1024;
    public const int MaxPerMessage = 6;

    /// <summary>Sniffs PNG/JPEG/GIF/WebP/BMP by magic bytes, never by name.</summary>
    public static string? SniffMime(ReadOnlySpan<byte> data)
    {
        if (data.Length >= 8 && data[0] == 0x89 && data[1] == 0x50 && data[2] == 0x4E && data[3] == 0x47)
            return "image/png";
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
            return "image/jpeg";
        if (data.Length >= 6 && data[0] == (byte)'G' && data[1] == (byte)'I' && data[2] == (byte)'F')
            return "image/gif";
        if (data.Length >= 12 && data[0] == (byte)'R' && data[1] == (byte)'I' &&
            data[8] == (byte)'W' && data[9] == (byte)'E')
            return "image/webp";
        if (data.Length >= 2 && data[0] == (byte)'B' && data[1] == (byte)'M')
            return "image/bmp";
        return null;
    }

    public static (bool Ok, string Reason) Validate(byte[] data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0)
            return (false, "The image is empty.");
        if (data.Length > MaxBytes)
            return (false, $"The image is larger than {MaxBytes / (1024 * 1024)} MB after compression.");
        return SniffMime(data) is null
            ? (false, "Only PNG, JPEG, GIF, WebP or BMP images can be attached.")
            : (true, "");
    }
}

public sealed record SupportImage(string FileName, string Mime, string Sha256, long Bytes);

public sealed record SupportMessage(
    string Id,
    string IdempotencyKey,
    string TicketId,
    string Direction,
    string Text,
    IReadOnlyList<SupportImage> Images,
    DateTime CreatedUtc,
    string State);

/// <summary>
/// Local support history and outbox. Messages and their images stay
/// on this device in the record whether or not a server exists yet;
/// unsent messages wait and resend with the same idempotency key, so
/// a reconnect can never duplicate a ticket (stage 14.4).
/// </summary>
public sealed class SupportStore
{
    private readonly string _dir;
    private readonly List<SupportMessage> _messages = new();

    public SupportStore(string? dir = null)
    {
        _dir = dir ?? ToolPaths.SupportStore;
        Directory.CreateDirectory(_dir);
        Load();
    }

    public IReadOnlyList<SupportMessage> Messages => _messages;

    private string IndexFile => Path.Combine(_dir, "sup.stc");

    public SupportMessage AddOutgoing(string text, IReadOnlyList<(string Name, byte[] Data)> images)
    {
        ArgumentNullException.ThrowIfNull(images);
        if (images.Count > ImageRules.MaxPerMessage)
            throw new InvalidOperationException(
                $"At most {ImageRules.MaxPerMessage} images per message.");
        var id = Guid.NewGuid().ToString("N");
        var stored = new List<SupportImage>();
        foreach (var (name, data) in images)
        {
            var (ok, reason) = ImageRules.Validate(data);
            if (!ok)
                throw new InvalidOperationException(reason);
            var hash = Convert.ToHexString(SHA256.HashData(data));
            var file = $"sup-{id}-{hash[..12]}.stc";
            File.WriteAllBytes(Path.Combine(_dir, file),
                StCont.Encrypt(data, StCont.KindLocalState));
            stored.Add(new SupportImage(file, ImageRules.SniffMime(data)!, hash, data.Length));
            _ = name;
        }
        var message = new SupportMessage(
            id, Guid.NewGuid().ToString("N"),
            _messages.FirstOrDefault(m => m.TicketId.Length > 0)?.TicketId ?? "",
            "out", text ?? "", stored, DateTime.UtcNow, "waiting");
        _messages.Add(message);
        Save();
        return message;
    }

    public byte[] ReadImage(SupportImage image)
    {
        var bytes = File.ReadAllBytes(Path.Combine(_dir, image.FileName));
        // Legacy plaintext .img reads once; new writes are encrypted.
        return StCont.IsContainer(bytes)
            ? StCont.Decrypt(bytes, StCont.KindLocalState) : bytes;
    }

    public void MarkSent(string messageId, string ticketId)
    {
        Replace(messageId, m => m with { State = "sent", TicketId = ticketId });
    }

    public void AddIncoming(string ticketId, string text)
    {
        _messages.Add(new SupportMessage(
            Guid.NewGuid().ToString("N"), "", ticketId, "in", text,
            Array.Empty<SupportImage>(), DateTime.UtcNow, "received"));
        Save();
    }

    private void Replace(string id, Func<SupportMessage, SupportMessage> change)
    {
        for (var i = 0; i < _messages.Count; i++)
            if (_messages[i].Id == id)
                _messages[i] = change(_messages[i]);
        Save();
    }

    private void Load()
    {
        if (!File.Exists(IndexFile))
            return;
        try
        {
            var text = ToolState.Read(IndexFile);
            var loaded = text is null ? null : JsonSerializer.Deserialize<List<SupportMessage>>(text);
            if (loaded is not null)
                _messages.AddRange(loaded);
        }
        catch (Exception ex) when (ex is JsonException or IOException or StCont.StContException)
        {
            // A damaged local index must not lose the image files or
            // block the tool; history starts empty and files remain.
        }
    }

    private void Save() =>
        ToolState.Write(IndexFile, JsonSerializer.Serialize(_messages));
}

/// <summary>Documented support contract; see docs/ULTIMATE_TOOLS_RESEARCH.md.</summary>
public interface ISupportTransport
{
    Task<(string TicketId, string MessageId)> SendAsync(
        Identity identity, SupportMessage message,
        IReadOnlyList<(SupportImage Image, byte[] Data)> images,
        CancellationToken ct = default);
}

/// <summary>
/// HTTPS transport used only when the company endpoint is configured.
/// With no server yet this is never constructed with a fake address.
/// </summary>
/// <summary>Last bytes of the readable log.log, attached
/// automatically with every support message (Man: images and log).
/// Bounded so a huge log never blocks sending; missing log is empty.</summary>
public static class SupportLog
{
    public const int MaxBytes = 64 * 1024;
    public static string Tail(string? dataDir = null)
    {
        var path = Path.Combine(dataDir ?? ToolPaths.Data, "log.log");
        try
        {
            if (!File.Exists(path)) return "";
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            var start = Math.Max(0, fs.Length - MaxBytes);
            fs.Seek(start, SeekOrigin.Begin);
            var buf = new byte[fs.Length - start];
            _ = fs.Read(buf, 0, buf.Length);
            return Encoding.UTF8.GetString(buf);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { return ""; }
    }
}

public sealed class HttpSupportTransport : ISupportTransport
{
    private readonly string _endpoint;
    private readonly HttpClient _http;

    public HttpSupportTransport(string endpoint, HttpClient? http = null)
    {
        if (!ToolConfig.IsHttps(endpoint))
            throw new InvalidOperationException("Support endpoint is not configured.");
        _endpoint = endpoint.TrimEnd('/');
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    public async Task<(string TicketId, string MessageId)> SendAsync(
        Identity identity, SupportMessage message,
        IReadOnlyList<(SupportImage Image, byte[] Data)> images,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(message);
        ArgumentNullException.ThrowIfNull(images);
        var payload = new
        {
            identity.DongleSerial,
            identity.CompanyName,
            identity.CompanyCode,
            identity.AppVersion,
            identity.DeviceName,
            identity.Language,
            message.Text,
            LogTail = SupportLog.Tail(),
            Images = images.Select(i => new
            {
                i.Image.Mime,
                i.Image.Sha256,
                DataBase64 = Convert.ToBase64String(i.Data),
            }).ToArray(),
        };
        var url = message.TicketId.Length > 0
            ? $"{_endpoint}/tickets/{Uri.EscapeDataString(message.TicketId)}/messages"
            : $"{_endpoint}/tickets";
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", message.IdempotencyKey);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var ticket = doc.RootElement.TryGetProperty("ticketId", out var t)
            ? t.GetString() ?? "" : message.TicketId;
        var messageId = doc.RootElement.TryGetProperty("messageId", out var m)
            ? m.GetString() ?? "" : "";
        return (ticket, messageId);
    }
}

/// <summary>
/// Local simulation server for tests only. Deduplicates by
/// idempotency key exactly as the documented contract requires, so
/// an offline retry produces one ticket, never two.
/// </summary>
public sealed class MockSupportServer : ISupportTransport
{
    private readonly Dictionary<string, (string Ticket, string Message)> _seen = new();
    private int _tickets;

    public int TicketCount => _tickets;
    public List<Identity> ReceivedIdentities { get; } = new();
    public List<string> ReceivedLogTails { get; } = new();

    public Task<(string TicketId, string MessageId)> SendAsync(
        Identity identity, SupportMessage message,
        IReadOnlyList<(SupportImage Image, byte[] Data)> images,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (_seen.TryGetValue(message.IdempotencyKey, out var prior))
            return Task.FromResult(prior);
        ReceivedIdentities.Add(identity);
        ReceivedLogTails.Add(SupportLog.Tail());
        var ticket = message.TicketId.Length > 0
            ? message.TicketId
            : $"T-{++_tickets}";
        var result = (ticket, Guid.NewGuid().ToString("N"));
        _seen[message.IdempotencyKey] = result;
        return Task.FromResult(result);
    }
}

/// <summary>Sends every waiting message in order; stops at first failure.</summary>
public static class SupportSender
{
    public static async Task<int> FlushAsync(
        SupportStore store, ISupportTransport transport, Identity identity,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(transport);
        var sent = 0;
        foreach (var message in store.Messages.Where(m => m.State == "waiting").ToArray())
        {
            var images = message.Images
                .Select(i => (i, store.ReadImage(i))).ToArray();
            var (ticket, _) = await transport
                .SendAsync(identity, message, images, ct).ConfigureAwait(false);
            store.MarkSent(message.Id, ticket);
            sent++;
        }
        return sent;
    }
}
