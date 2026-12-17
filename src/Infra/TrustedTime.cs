using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ShouTech.Infrastructure;

public enum TrustedTimeState
{
    Unavailable,
    Synchronized,
    Holdover,
    ClockConflict
}

public sealed record TrustedTimeSample(string Source, DateTimeOffset UtcAtReceive, TimeSpan RoundTrip);

public sealed record TrustedTimeSyncResult(
    TrustedTimeState State,
    DateTimeOffset? UtcNow,
    int RespondingSources,
    int AcceptedSources,
    string Message);

/// <summary>
/// Provides a UTC estimate based on a quorum of independent public time providers.
/// Once synchronized, elapsed time is measured with the monotonic TimeProvider
/// timestamp so later changes to the Windows wall clock do not move this clock.
/// </summary>
public sealed class TrustedTimeService
{
    private static readonly (string Name, string NtpHost, string HttpsUrl)[] DefaultServers =
    [
        ("Cloudflare", "time.cloudflare.com", "https://www.cloudflare.com/cdn-cgi/trace"),
        ("Google", "time.google.com", "https://www.google.com/generate_204"),
        ("Microsoft", "time.windows.com", "https://www.microsoft.com/"),
        ("Apple", "time.apple.com", "https://www.apple.com/library/test/success.html")
    ];

    private static readonly HttpClient Http = new()
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private static readonly TimeSpan SourceAgreement = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan MaximumRoundTrip = TimeSpan.FromSeconds(2.5);
    private readonly TimeProvider _timeProvider;
    private readonly bool _enablePersistence;
    private readonly Func<CancellationToken, Task<IReadOnlyList<TrustedTimeSample>>> _sampleProvider;
    private readonly object _gate = new();
    private Timer? _refreshTimer;
    private Timer? _checkpointTimer;
    private DateTimeOffset? _persistedCheckpointUtc;
    private long _checkpointSequence;
    private string[] _lastAcceptedSources = [];
    private string _checkpointStatus = "No persisted checkpoint has been loaded.";
    private static readonly byte[] CheckpointEntropy = Encoding.UTF8.GetBytes("ShouTech.TrustedTime.Checkpoint.v1");
    private static readonly JsonSerializerOptions CheckpointJson = new(JsonSerializerDefaults.Web);
    private readonly string _checkpointPath;
    private static string DefaultCheckpointPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "ShouTech", "ERP", "Settings", "Security", "trusted-time.dat");

    private sealed record TrustedTimeCheckpoint(
        int Version,
        long Sequence,
        DateTimeOffset LastTrustedUtc,
        DateTimeOffset SavedAtUtc,
        string[] Sources);
    private DateTimeOffset? _anchorUtc;
    private long _anchorTimestamp;
    private TrustedTimeState _state = TrustedTimeState.Unavailable;
    private string _lastMessage = "No trusted time sample has been obtained.";

    public static TrustedTimeService Shared { get; } = new();

    public TrustedTimeService(
        TimeProvider? timeProvider = null,
        Func<CancellationToken, Task<IReadOnlyList<TrustedTimeSample>>>? sampleProvider = null,
        string? checkpointPath = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _sampleProvider = sampleProvider ?? QueryPublicSourcesAsync;
        _checkpointPath = string.IsNullOrWhiteSpace(checkpointPath) ? DefaultCheckpointPath : Path.GetFullPath(checkpointPath);
        _enablePersistence = checkpointPath is not null || (timeProvider is null && sampleProvider is null);
        if (_enablePersistence)
            LoadCheckpoint();
        else
            _checkpointStatus = "Persistence is disabled for an injected test clock or source provider.";
    }

    public TrustedTimeState State
    {
        get { lock (_gate) return _state; }
    }

    public bool IsTrusted
    {
        get
        {
            lock (_gate)
                return _anchorUtc.HasValue && _state is TrustedTimeState.Synchronized or TrustedTimeState.Holdover;
        }
    }

    public string LastMessage
    {
        get { lock (_gate) return _lastMessage; }
    }

    /// <summary>
    /// Describes the encrypted historical anchor. It is deliberately
    /// not treated as a current trusted clock after process restart.
    /// </summary>
    public string CheckpointStatus
    {
        get { lock (_gate) return _checkpointStatus; }
    }

    public DateTimeOffset? LastPersistedTrustedUtc
    {
        get { lock (_gate) return _persistedCheckpointUtc; }
    }

    /// <summary>Starts periodic synchronization so a device that comes online after launch can establish trusted time.</summary>
    public void StartAutoRefresh(TimeSpan? interval = null)
    {
        var period = interval ?? TimeSpan.FromMinutes(10);
        if (period < TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(interval), "The synchronization interval must be at least one minute.");

        lock (_gate)
        {
            _refreshTimer ??= new Timer(_ => _ = SynchronizeAsync(), null, TimeSpan.Zero, period);
            _checkpointTimer ??= new Timer(_ => PersistCurrentAnchor(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }
    }

    /// <summary>
    /// Returns the trusted UTC estimate. False means no network quorum has
    /// been established during this process lifetime; callers must not use
    /// the local Windows clock as proof for security-sensitive time decisions.
    /// </summary>
    public bool TryGetUtcNow(out DateTimeOffset utcNow)
    {
        lock (_gate)
        {
            if (!_anchorUtc.HasValue || _state is not (TrustedTimeState.Synchronized or TrustedTimeState.Holdover))
            {
                utcNow = default;
                return false;
            }

            utcNow = _anchorUtc.Value + _timeProvider.GetElapsedTime(_anchorTimestamp);
            return true;
        }
    }

    public async Task<TrustedTimeSyncResult> SynchronizeAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<TrustedTimeSample> samples;
        try
        {
            samples = await _sampleProvider(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return EnterHoldoverOrUnavailable($"Time-source query failed: {ex.GetType().Name}.");
        }

        var valid = samples
            .Where(s => !string.IsNullOrWhiteSpace(s.Source)
                && s.RoundTrip >= TimeSpan.Zero
                && s.RoundTrip <= MaximumRoundTrip
                && s.UtcAtReceive.Year is >= 2020 and <= 2100)
            .GroupBy(s => s.Source, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(s => s.RoundTrip).First())
            .OrderBy(s => s.UtcAtReceive)
            .ToArray();

        var cluster = SelectQuorum(valid);
        if (cluster.Count < 3)
            return EnterHoldoverOrUnavailable(
                $"Time quorum not reached: {cluster.Count} agreeing sources; at least 3 of 4 are required.",
                samples.Count);

        var selected = Median(cluster.Select(s => s.UtcAtReceive).ToArray());
        lock (_gate)
        {
            if (_anchorUtc.HasValue)
            {
                var current = _anchorUtc.Value + _timeProvider.GetElapsedTime(_anchorTimestamp);
                if (selected < current - SourceAgreement)
                {
                    _state = TrustedTimeState.ClockConflict;
                    _lastMessage = "The new time quorum is earlier than the current trusted timeline.";
                    return new TrustedTimeSyncResult(_state, current, samples.Count, cluster.Count, _lastMessage);
                }
            }

            if (_persistedCheckpointUtc is { } checkpoint && selected < checkpoint - SourceAgreement)
            {
                _state = TrustedTimeState.ClockConflict;
                _lastMessage = "The network time quorum is earlier than the last persisted trusted-time checkpoint.";
                return new TrustedTimeSyncResult(_state, checkpoint, samples.Count, cluster.Count, _lastMessage);
            }

            _anchorUtc = selected;
            _anchorTimestamp = _timeProvider.GetTimestamp();
            _state = TrustedTimeState.Synchronized;
            _lastMessage = $"Synchronized from {cluster.Count} independent time providers.";
            _lastAcceptedSources = cluster.Select(s => s.Source).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            PersistCheckpointLocked(selected, _lastAcceptedSources);
            return new TrustedTimeSyncResult(_state, selected, samples.Count, cluster.Count, _lastMessage);
        }
    }

    private TrustedTimeSyncResult EnterHoldoverOrUnavailable(string message, int responding = 0)
    {
        lock (_gate)
        {
            if (_anchorUtc.HasValue && _state != TrustedTimeState.ClockConflict)
            {
                _state = TrustedTimeState.Holdover;
                _lastMessage = message + " Continuing from the last trusted sample using monotonic elapsed time.";
                var now = _anchorUtc.Value + _timeProvider.GetElapsedTime(_anchorTimestamp);
                return new TrustedTimeSyncResult(_state, now, responding, 0, _lastMessage);
            }

            _state = TrustedTimeState.Unavailable;
            _lastMessage = message;
            return new TrustedTimeSyncResult(_state, null, responding, 0, _lastMessage);
        }
    }

    private static IReadOnlyList<TrustedTimeSample> SelectQuorum(IReadOnlyList<TrustedTimeSample> samples)
    {
        List<TrustedTimeSample> best = [];
        for (var start = 0; start < samples.Count; start++)
        {
            var candidate = new List<TrustedTimeSample>();
            for (var end = start; end < samples.Count; end++)
            {
                if (samples[end].UtcAtReceive - samples[start].UtcAtReceive > SourceAgreement)
                    break;
                candidate.Add(samples[end]);
            }

            if (candidate.Count > best.Count)
                best = candidate;
        }

        return best;
    }

    private static DateTimeOffset Median(DateTimeOffset[] values)
    {
        Array.Sort(values);
        if (values.Length % 2 == 1)
            return values[values.Length / 2];

        var left = values[(values.Length / 2) - 1];
        var right = values[values.Length / 2];
        return left + TimeSpan.FromTicks((right - left).Ticks / 2);
    }

    public void StopAutoRefresh()
    {
        lock (_gate)
        {
            PersistCurrentAnchorLocked();
            _refreshTimer?.Dispose();
            _refreshTimer = null;
            _checkpointTimer?.Dispose();
            _checkpointTimer = null;
        }
    }

    private void PersistCurrentAnchor()
    {
        lock (_gate)
            PersistCurrentAnchorLocked();
    }

    private void PersistCurrentAnchorLocked()
    {
        if (!_anchorUtc.HasValue || _state is not (TrustedTimeState.Synchronized or TrustedTimeState.Holdover))
            return;

        var now = _anchorUtc.Value + _timeProvider.GetElapsedTime(_anchorTimestamp);
        PersistCheckpointLocked(now, _lastAcceptedSources);
    }

    private void PersistCheckpointLocked(DateTimeOffset utc, string[] sources)
    {
        if (!_enablePersistence)
            return;
        if (!OperatingSystem.IsWindows())
        {
            _checkpointStatus = "Persistent trusted-time checkpoints require Windows DPAPI.";
            return;
        }

        var directory = Path.GetDirectoryName(_checkpointPath);
        if (string.IsNullOrWhiteSpace(directory))
            return;

        var checkpoint = new TrustedTimeCheckpoint(
            1,
            ++_checkpointSequence,
            utc.ToUniversalTime(),
            utc.ToUniversalTime(),
            sources);
        var temporaryPath = _checkpointPath + ".tmp";
        try
        {
            Directory.CreateDirectory(directory);
            var json = JsonSerializer.SerializeToUtf8Bytes(checkpoint, CheckpointJson);
            var protectedBytes = ProtectedData.Protect(json, CheckpointEntropy, DataProtectionScope.CurrentUser);
            using (var stream = new FileStream(
                temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None,
                4096, FileOptions.WriteThrough))
            {
                stream.Write(protectedBytes);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _checkpointPath, overwrite: true);
            _persistedCheckpointUtc = checkpoint.LastTrustedUtc;
            _checkpointStatus = "Encrypted checkpoint saved with Windows DPAPI (CurrentUser).";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or CryptographicException or JsonException or PlatformNotSupportedException)
        {
            _checkpointStatus = $"Checkpoint save failed: {ex.GetType().Name}.";
            try
            {
                if (File.Exists(temporaryPath))
                    File.Delete(temporaryPath);
            }
            catch (IOException)
            {
            }
        }
    }

    private void LoadCheckpoint()
    {
        if (!_enablePersistence || !OperatingSystem.IsWindows())
            return;

        try
        {
            if (!File.Exists(_checkpointPath))
            {
                _checkpointStatus = "No persisted checkpoint exists.";
                return;
            }

            var protectedBytes = File.ReadAllBytes(_checkpointPath);
            var json = ProtectedData.Unprotect(protectedBytes, CheckpointEntropy, DataProtectionScope.CurrentUser);
            var checkpoint = JsonSerializer.Deserialize<TrustedTimeCheckpoint>(json, CheckpointJson);
            if (checkpoint is null || checkpoint.Version != 1 || checkpoint.Sequence < 1
                || checkpoint.LastTrustedUtc.Year is < 2020 or > 2100
                || checkpoint.SavedAtUtc.Year is < 2020 or > 2100
                || checkpoint.Sources is null)
            {
                _checkpointStatus = "Persisted checkpoint failed structural validation.";
                return;
            }

            _persistedCheckpointUtc = checkpoint.LastTrustedUtc.ToUniversalTime();
            _checkpointSequence = checkpoint.Sequence;
            _lastAcceptedSources = checkpoint.Sources;
            _checkpointStatus = "Encrypted historical checkpoint loaded; it is not a current clock after restart.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
            or CryptographicException or JsonException or PlatformNotSupportedException)
        {
            _checkpointStatus = $"Persisted checkpoint unavailable: {ex.GetType().Name}.";
            _persistedCheckpointUtc = null;
            _checkpointSequence = 0;
        }
    }

    private static async Task<IReadOnlyList<TrustedTimeSample>> QueryPublicSourcesAsync(CancellationToken cancellationToken)
    {
        var tasks = DefaultServers.Select(source =>
            QueryProviderAsync(source.Name, source.NtpHost, source.HttpsUrl, cancellationToken)).ToArray();
        var results = await Task.WhenAll(tasks).ConfigureAwait(false);
        return results.Where(sample => sample is not null).Cast<TrustedTimeSample>().ToArray();
    }

    private static async Task<TrustedTimeSample?> QueryProviderAsync(
        string name, string ntpHost, string httpsUrl, CancellationToken cancellationToken)
    {
        var ntpTask = QueryServerAsync(ntpHost, cancellationToken);
        var httpsTask = QueryHttpsAsync(httpsUrl, cancellationToken);
        await Task.WhenAll(ntpTask, httpsTask).ConfigureAwait(false);

        var ntp = await ntpTask.ConfigureAwait(false);
        var https = await httpsTask.ConfigureAwait(false);
        if (ntp is not null && https is not null
            && Math.Abs((ntp.UtcAtReceive - https.UtcAtReceive).TotalSeconds) > SourceAgreement.TotalSeconds)
            return null;

        var selected = https ?? ntp;
        return selected is null ? null : selected with { Source = name };
    }

    private static async Task<TrustedTimeSample?> QueryHttpsAsync(string url, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            var stopwatch = Stopwatch.StartNew();
            using var response = await Http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();
            if (!response.IsSuccessStatusCode || response.Headers.Date is not { } serverDate)
                return null;

            var estimate = serverDate + TimeSpan.FromTicks(stopwatch.Elapsed.Ticks / 2);
            return new TrustedTimeSample(url, estimate, stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            return null;
        }
    }

    private static async Task<TrustedTimeSample?> QueryServerAsync(string host, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));

        try
        {
            var addresses = await Dns.GetHostAddressesAsync(host, timeout.Token).ConfigureAwait(false);
            var address = addresses.FirstOrDefault(a => a.AddressFamily is AddressFamily.InterNetwork or AddressFamily.InterNetworkV6);
            if (address is null)
                return null;

            using var udp = new UdpClient(address.AddressFamily);
            udp.Connect(new IPEndPoint(address, 123));

            var request = new byte[48];
            request[0] = 0x23;
            WriteNtpTimestamp(request.AsSpan(40, 8), DateTimeOffset.UtcNow);

            var stopwatch = Stopwatch.StartNew();
            await udp.SendAsync(request, timeout.Token).ConfigureAwait(false);
            var response = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            stopwatch.Stop();

            var packet = response.Buffer;
            if (packet.Length < 48)
                return null;

            var leap = packet[0] >> 6;
            var version = (packet[0] >> 3) & 0x07;
            var mode = packet[0] & 0x07;
            var stratum = packet[1];

            if (leap == 3 || version < 3 || mode != 4 || stratum is 0 or > 15)
                return null;

            if (!packet.AsSpan(24, 8).SequenceEqual(request.AsSpan(40, 8)))
                return null;

            var serverReceive = ReadNtpTimestamp(packet.AsSpan(32, 8));
            var serverTransmit = ReadNtpTimestamp(packet.AsSpan(40, 8));
            var serverProcessing = serverTransmit - serverReceive;
            var networkDelay = stopwatch.Elapsed - serverProcessing;

            if (serverProcessing < TimeSpan.Zero
                || serverProcessing > TimeSpan.FromSeconds(2)
                || networkDelay < TimeSpan.FromMilliseconds(-50)
                || networkDelay > MaximumRoundTrip)
                return null;

            var estimatedAtReceive = serverTransmit + TimeSpan.FromTicks(Math.Max(0, networkDelay.Ticks / 2));
            return new TrustedTimeSample(host, estimatedAtReceive, stopwatch.Elapsed);
        }
        catch (Exception ex) when (ex is SocketException or OperationCanceledException or ArgumentException)
        {
            return null;
        }
    }

    private static void WriteNtpTimestamp(Span<byte> destination, DateTimeOffset utc)
    {
        const long ntpEpochOffset = 2_208_988_800L;
        var seconds = utc.ToUnixTimeSeconds() + ntpEpochOffset;
        var fractionTicks = utc.UtcDateTime.Ticks % TimeSpan.TicksPerSecond;
        var fraction = (uint)((fractionTicks << 32) / TimeSpan.TicksPerSecond);
        BinaryPrimitives.WriteUInt32BigEndian(destination[..4], unchecked((uint)seconds));
        BinaryPrimitives.WriteUInt32BigEndian(destination[4..8], fraction);
    }

    private static DateTimeOffset ReadNtpTimestamp(ReadOnlySpan<byte> source)
    {
        const long ntpEpochOffset = 2_208_988_800L;
        var seconds = BinaryPrimitives.ReadUInt32BigEndian(source[..4]);
        var fraction = BinaryPrimitives.ReadUInt32BigEndian(source[4..8]);
        var unixSeconds = (long)seconds - ntpEpochOffset;
        var ticks = ((long)fraction * TimeSpan.TicksPerSecond) >> 32;
        return DateTimeOffset.FromUnixTimeSeconds(unixSeconds).AddTicks(ticks);
    }
}
