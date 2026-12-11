using System;
using System.IO;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

public sealed class PosSyncT
{
    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 4)]
    [InlineData(6, 32)]
    [InlineData(9, 60)]
    public void BackoffDoublesAndCaps(int attempt, int minutes) =>
        Assert.Equal(minutes, PosSyncEngine.BackoffMinutes(attempt));

    [Fact]
    public void EngineIsWiredProducerAndDrain()
    {
        var root = FindRepoRoot();
        var posting = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PosPosting.cs"));
        Assert.Contains("PosSyncEngine.EnqueuePosted(posted, \"POS_SALE\")", posting);
        Assert.Contains("PosSyncEngine.EnqueuePosted(postedReturn, \"POS_RETURN\")", posting);
        var engine = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "PosSync.cs"));
        Assert.Contains("Idempotency-Key", engine);
        Assert.Contains("status = 'SENDING'", engine);
        Assert.Contains("UriSchemeHttps", engine);
        var win = File.ReadAllText(Path.Combine(root, "app", "Views", "PosSyncWin.cs"));
        Assert.Contains("PosSyncEngine.ProcessDueAsync()", win);
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }
}
