using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using ShouTech.Infrastructure;
using Xunit;

namespace Kern.Tests;

public sealed class TrustedTimeTests
{
    [Fact]
    public async Task PersistedCheckpoint_RoundTripsAndRejectsAnOlderNetworkQuorum()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var path = Path.Combine(Path.GetTempPath(), $"shoutech-time-{Guid.NewGuid():N}.dat");
        var expected = new DateTimeOffset(2030, 4, 5, 12, 0, 0, TimeSpan.Zero);
        var samples = new[]
        {
            Sample("cloudflare", expected),
            Sample("google", expected.AddMilliseconds(100)),
            Sample("microsoft", expected.AddMilliseconds(200))
        };

        try
        {
            var first = new TrustedTimeService(
                new FakeTimeProvider(),
                _ => Task.FromResult<IReadOnlyList<TrustedTimeSample>>(samples),
                path);

            var firstResult = await first.SynchronizeAsync();

            Assert.Equal(TrustedTimeState.Synchronized, firstResult.State);
            Assert.True(File.Exists(path));
            Assert.False(File.Exists(path + ".tmp"));

            var restored = new TrustedTimeService(
                new FakeTimeProvider(),
                _ => Task.FromResult<IReadOnlyList<TrustedTimeSample>>(
                    new[]
                    {
                        Sample("cloudflare", expected.AddDays(-1)),
                        Sample("google", expected.AddDays(-1).AddMilliseconds(100)),
                        Sample("microsoft", expected.AddDays(-1).AddMilliseconds(200))
                    }),
                path);

            Assert.Equal(expected.AddMilliseconds(100), restored.LastPersistedTrustedUtc);
            Assert.Contains("historical checkpoint", restored.CheckpointStatus);

            var result = await restored.SynchronizeAsync();

            Assert.Equal(TrustedTimeState.ClockConflict, result.State);
            Assert.False(restored.TryGetUtcNow(out _));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
            if (File.Exists(path + ".tmp"))
                File.Delete(path + ".tmp");
        }
    }

    [Fact]
    public void PersistedCheckpoint_CorruptionDoesNotCrashServiceOrBlockOfflineStartup()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var path = Path.Combine(Path.GetTempPath(), $"shoutech-time-{Guid.NewGuid():N}.dat");
        try
        {
            File.WriteAllBytes(path, [1, 2, 3, 4, 5]);

            var service = new TrustedTimeService(
                new FakeTimeProvider(),
                _ => Task.FromResult<IReadOnlyList<TrustedTimeSample>>(Array.Empty<TrustedTimeSample>()),
                path);

            Assert.Null(service.LastPersistedTrustedUtc);
            Assert.Contains("unavailable", service.CheckpointStatus, StringComparison.OrdinalIgnoreCase);
            Assert.False(service.TryGetUtcNow(out _));
        }
        finally
        {
            if (File.Exists(path))
                File.Delete(path);
        }
    }

    [Fact]
    public async Task SynchronizeAsync_RequiresThreeAgreeingIndependentSources()
    {
        var expected = new DateTimeOffset(2030, 4, 5, 12, 0, 0, TimeSpan.Zero);
        var samples = new[]
        {
            Sample("cloudflare", expected),
            Sample("google", expected.AddMilliseconds(150)),
            Sample("microsoft", expected.AddMilliseconds(300)),
            Sample("apple", expected.AddSeconds(20))
        };
        var clock = new FakeTimeProvider();
        var service = new TrustedTimeService(clock, _ => Task.FromResult<IReadOnlyList<TrustedTimeSample>>(samples));

        var result = await service.SynchronizeAsync();

        Assert.Equal(TrustedTimeState.Synchronized, result.State);
        Assert.Equal(3, result.AcceptedSources);
        Assert.True(service.TryGetUtcNow(out var trustedNow));
        Assert.InRange(Math.Abs((trustedNow - expected.AddMilliseconds(150)).TotalMilliseconds), 0, 1);
    }

    [Fact]
    public async Task SynchronizeAsync_DoesNotTrustTwoSources()
    {
        var expected = new DateTimeOffset(2030, 4, 5, 12, 0, 0, TimeSpan.Zero);
        var samples = new[] { Sample("cloudflare", expected), Sample("google", expected.AddMilliseconds(100)) };
        var service = new TrustedTimeService(new FakeTimeProvider(),
            _ => Task.FromResult<IReadOnlyList<TrustedTimeSample>>(samples));

        var result = await service.SynchronizeAsync();

        Assert.Equal(TrustedTimeState.Unavailable, result.State);
        Assert.False(service.TryGetUtcNow(out _));
    }

    [Fact]
    public async Task TrustedTimeline_UsesMonotonicElapsedTimeWhenWallClockChanges()
    {
        var expected = new DateTimeOffset(2030, 4, 5, 12, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider();
        var service = new TrustedTimeService(clock,
            _ => Task.FromResult<IReadOnlyList<TrustedTimeSample>>(
                new[] { Sample("cloudflare", expected), Sample("google", expected), Sample("microsoft", expected) }));

        await service.SynchronizeAsync();
        clock.Advance(TimeSpan.FromSeconds(30));
        clock.SetWallClock(new DateTimeOffset(2010, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.True(service.TryGetUtcNow(out var trustedNow));
        Assert.Equal(expected.AddSeconds(30), trustedNow);
    }

    [Fact]
    public async Task SynchronizeAsync_KeepsMonotonicHoldoverWhenSourcesDisappear()
    {
        var expected = new DateTimeOffset(2030, 4, 5, 12, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider();
        var online = true;
        var service = new TrustedTimeService(clock, _ =>
            Task.FromResult<IReadOnlyList<TrustedTimeSample>>(online
                ? new[] { Sample("cloudflare", expected), Sample("google", expected), Sample("microsoft", expected) }
                : Array.Empty<TrustedTimeSample>()));

        await service.SynchronizeAsync();
        clock.Advance(TimeSpan.FromMinutes(4));
        online = false;

        var result = await service.SynchronizeAsync();

        Assert.Equal(TrustedTimeState.Holdover, result.State);
        Assert.True(service.TryGetUtcNow(out var trustedNow));
        Assert.Equal(expected.AddMinutes(4), trustedNow);
    }

    [Fact]
    public async Task SynchronizeAsync_RejectsBackwardTrustedTimeline()
    {
        var expected = new DateTimeOffset(2030, 4, 5, 12, 0, 0, TimeSpan.Zero);
        var clock = new FakeTimeProvider();
        var sampleSet = new[] { Sample("cloudflare", expected), Sample("google", expected), Sample("microsoft", expected) };
        var service = new TrustedTimeService(clock,
            _ => Task.FromResult<IReadOnlyList<TrustedTimeSample>>(sampleSet));

        await service.SynchronizeAsync();
        sampleSet = new[] {
            Sample("cloudflare", expected.AddDays(-1)),
            Sample("google", expected.AddDays(-1)),
            Sample("microsoft", expected.AddDays(-1))
        };

        var result = await service.SynchronizeAsync();

        Assert.Equal(TrustedTimeState.ClockConflict, result.State);
        Assert.False(service.TryGetUtcNow(out _));
    }

    private static TrustedTimeSample Sample(string source, DateTimeOffset utc)
        => new(source, utc, TimeSpan.FromMilliseconds(80));

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _wallClock = new(2026, 12, 17, 0, 0, 0, TimeSpan.Zero);
        private long _timestamp;

        public override DateTimeOffset GetUtcNow() => _wallClock;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;

        public void Advance(TimeSpan elapsed)
        {
            _wallClock = _wallClock.Add(elapsed);
            _timestamp += elapsed.Ticks;
        }

        public void SetWallClock(DateTimeOffset value) => _wallClock = value;
    }
}
