using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using ShouTech.LicenseServer;
using Xunit;

namespace Kern.Tests;

public sealed class LicenseSeatLedgerTests
{
    [Fact]
    public async Task ConcurrentClaims_NeverExceedSingleSeat()
    {
        var path = NewDatabasePath();
        var ledger = new LicenseSeatLedger(path);
        await ledger.InitializeAsync();
        var now = DateTimeOffset.UtcNow;

        var attempts = Enumerable.Range(0, 24).Select(index =>
            ledger.ClaimAsync(
                "lic-001", "ERP_CORE", $"client-{index}", $"request-{index}",
                1, now, cancellationToken: CancellationToken.None));

        var results = await Task.WhenAll(attempts);

        Assert.Single(results, result => result.Status == SeatOperationStatus.Granted);
        Assert.Equal(23, results.Count(result => result.Status == SeatOperationStatus.CapacityReached));
        Assert.Equal(1, await ledger.GetActiveSeatCountAsync("lic-001", "ERP_CORE", now));
    }

    [Fact]
    public async Task ClaimIsIdempotentForSameClientAndRequestKey()
    {
        var ledger = new LicenseSeatLedger(NewDatabasePath());
        await ledger.InitializeAsync();
        var now = DateTimeOffset.UtcNow;

        var first = await ledger.ClaimAsync("lic-001", "POS", "install-1", "req-1", 2, now);
        var retry = await ledger.ClaimAsync("lic-001", "POS", "install-1", "req-1", 2, now.AddSeconds(1));

        Assert.Equal(SeatOperationStatus.Granted, first.Status);
        Assert.Equal(SeatOperationStatus.Granted, retry.Status);
        Assert.Equal(first.Lease!.LeaseId, retry.Lease!.LeaseId);
        Assert.Equal(1, await ledger.GetActiveSeatCountAsync("lic-001", "POS", now));
    }

    [Fact]
    public async Task IdempotencyKeyCannotBeReusedByAnotherClient()
    {
        var ledger = new LicenseSeatLedger(NewDatabasePath());
        await ledger.InitializeAsync();
        var now = DateTimeOffset.UtcNow;

        await ledger.ClaimAsync("lic-001", "POS", "install-1", "req-1", 2, now);
        var result = await ledger.ClaimAsync("lic-001", "POS", "install-2", "req-1", 2, now);

        Assert.Equal(SeatOperationStatus.DuplicateRequest, result.Status);
    }

    [Fact]
    public async Task LeaseSurvivesLedgerRestartAndCanRenewAndRelease()
    {
        var path = NewDatabasePath();
        var now = DateTimeOffset.UtcNow;
        var firstLedger = new LicenseSeatLedger(path);
        await firstLedger.InitializeAsync();
        var claimed = await firstLedger.ClaimAsync("lic-001", "MFG", "install-1", "req-1", 1, now);
        Assert.NotNull(claimed.Lease);

        var restartedLedger = new LicenseSeatLedger(path);
        await restartedLedger.InitializeAsync();
        var renewed = await restartedLedger.RenewAsync(
            claimed.Lease!.LeaseId, "install-1", now.AddMinutes(1));
        Assert.Equal(SeatOperationStatus.Renewed, renewed.Status);
        Assert.Equal(now.AddMinutes(1), renewed.Lease!.IssuedAtUtc);
        Assert.True(renewed.Lease.ExpiresAtUtc > claimed.Lease.ExpiresAtUtc);
        Assert.True(renewed.Lease.ExpiresAtUtc - renewed.Lease.IssuedAtUtc <= LicenseSeatLedger.MaximumLeaseDuration);

        var released = await restartedLedger.ReleaseAsync(
            claimed.Lease.LeaseId, "install-1", now.AddMinutes(2));
        Assert.Equal(SeatOperationStatus.Released, released.Status);
        Assert.Equal(0, await restartedLedger.GetActiveSeatCountAsync("lic-001", "MFG", now.AddMinutes(2)));
    }

    [Fact]
    public async Task ExpiredLeaseDoesNotOccupyCapacity()
    {
        var ledger = new LicenseSeatLedger(NewDatabasePath());
        await ledger.InitializeAsync();
        var now = DateTimeOffset.UtcNow;
        var first = await ledger.ClaimAsync(
            "lic-001", "ERP_CORE", "install-1", "req-1", 1, now,
            TimeSpan.FromMinutes(2));
        Assert.Equal(SeatOperationStatus.Granted, first.Status);

        var second = await ledger.ClaimAsync(
            "lic-001", "ERP_CORE", "install-2", "req-2", 1,
            now.AddMinutes(3));

        Assert.Equal(SeatOperationStatus.Granted, second.Status);
        Assert.Equal(1, second.ActiveSeats);
    }

    [Fact]
    public async Task RenewalCannotBeUsedByDifferentClient()
    {
        var ledger = new LicenseSeatLedger(NewDatabasePath());
        await ledger.InitializeAsync();
        var now = DateTimeOffset.UtcNow;
        var claimed = await ledger.ClaimAsync("lic-001", "POS", "install-1", "req-1", 1, now);

        var result = await ledger.RenewAsync(claimed.Lease!.LeaseId, "install-2", now);

        Assert.Equal(SeatOperationStatus.NotFound, result.Status);
    }

    [Fact]
    public async Task LeaseDurationCannotExceedFifteenMinutes()
    {
        var ledger = new LicenseSeatLedger(NewDatabasePath());
        await ledger.InitializeAsync();

        var result = await ledger.ClaimAsync(
            "lic-001", "POS", "install-1", "req-1", 1,
            DateTimeOffset.UtcNow, TimeSpan.FromMinutes(16));

        Assert.Equal(SeatOperationStatus.InvalidRequest, result.Status);
    }

    [Fact]
    public async Task ActiveLeaseInventory_IsScopedToLicenseAndExcludesExpiredRows()
    {
        var path = NewDatabasePath();
        var ledger = new LicenseSeatLedger(path);
        await ledger.InitializeAsync();
        var now = DateTimeOffset.UtcNow;
        await ledger.ClaimAsync("lic-a", "ACC", "client-a", "req-a", 3, now);
        await ledger.ClaimAsync("lic-a", "INV", "client-b", "req-b", 3, now);
        await ledger.ClaimAsync("lic-b", "ACC", "client-c", "req-c", 3, now);

        var active = await ledger.GetActiveLeasesAsync("lic-a", now.AddMinutes(1));

        Assert.Equal(2, active.Count);
        Assert.Equal(new[] { "ACC", "INV" }, active.Select(x => x.FeatureCode).OrderBy(x => x).ToArray());
        Assert.All(active, lease => Assert.Equal("lic-a", lease.LicenseId));
    }

    private static string NewDatabasePath()
        => Path.Combine(Path.GetTempPath(), $"shoutech-license-ledger-{Guid.NewGuid():N}.db");
}
