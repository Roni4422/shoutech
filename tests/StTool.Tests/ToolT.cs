using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using ShouTech.Tools;
using Xunit;

namespace StTool.Tests;

public sealed class ToolT : IDisposable
{
    private static readonly string[] ExpectedEverywhere =
        { "supp", "fix", "srv", "upd", "act" };
    private static readonly string[] RollbackFiles = { "a.txt", "sub/b.txt" };

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "sttool-" + Guid.NewGuid().ToString("N"));

    public ToolT()
    {
        Directory.CreateDirectory(_root);
        Environment.SetEnvironmentVariable("SHOUTECH_DATA_ROOT", _root);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("SHOUTECH_DATA_ROOT", null);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { /* temp cleanup best effort */ }
    }

    private static (string PrivatePem, string PublicPem) Keys()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (ecdsa.ExportPkcs8PrivateKeyPem(), ecdsa.ExportSubjectPublicKeyInfoPem());
    }

    private static byte[] Png() => new byte[]
    {
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3,
    };

    [Fact]
    public void CatalogClassifiesEveryTool()
    {
        var everywhere = ToolCat.All
            .Where(t => t.Class == ToolClass.Everywhere).Select(t => t.Id).ToArray();
        Assert.Equal(ExpectedEverywhere, everywhere);
        Assert.All(ToolCat.All.Where(t => t.Class == ToolClass.Everywhere),
            t => Assert.EndsWith(".exe", t.ExeName, StringComparison.Ordinal));
        Assert.All(ToolCat.All, t => Assert.NotEmpty(t.FunctionEn));

        var backup = ToolCat.Find("backup")!;
        var (run, openMain, _) = ToolCat.OutsideDecision(backup, _root);
        Assert.False(run);
        Assert.False(openMain); // no main beside it: refuse clearly
        File.WriteAllText(Path.Combine(_root, ToolCat.MainExe), "x");
        (_, openMain, _) = ToolCat.OutsideDecision(backup, _root);
        Assert.True(openMain);
    }

    [Fact]
    public async Task SupportOutboxWaitsAndResendsWithoutDuplication()
    {
        var store = new SupportStore(Path.Combine(_root, "support"));
        var message = store.AddOutgoing("hello",
            new[] { ("shot.png", Png()) });
        Assert.Equal("waiting", message.State);
        Assert.Single(message.Images);

        var server = new MockSupportServer();
        var identity = new Identity("DONGLE-1", "Acme", "A1", "10.6.0", "PC", "ar");
        var sent = await SupportSender.FlushAsync(store, server, identity);
        Assert.Equal(1, sent);
        Assert.Equal(1, server.TicketCount);
        Assert.Equal("DONGLE-1", server.ReceivedIdentities[0].DongleSerial);
        Assert.Equal("sent", store.Messages[0].State);
        Assert.NotEmpty(store.Messages[0].TicketId);

        // Retry of the same message (lost acknowledgement) reuses the
        // idempotency key: still one ticket.
        var retry = await server.SendAsync(identity, message,
            Array.Empty<(SupportImage, byte[])>());
        Assert.Equal(store.Messages[0].TicketId, retry.TicketId);
        Assert.Equal(1, server.TicketCount);

        // History and image survive a restart of the tool.
        var reopened = new SupportStore(Path.Combine(_root, "support"));
        Assert.Single(reopened.Messages);
        Assert.Equal(Png(), reopened.ReadImage(reopened.Messages[0].Images[0]));
    }

    [Fact]
    public async Task SupportStoreEncryptedAtRestAndLogTailAttached()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Data"));
        File.WriteAllText(Path.Combine(_root, "Data", "log.log"), "line-one\nline-two");
        var dir = Path.Combine(_root, "support2");
        var store = new SupportStore(dir);
        store.AddOutgoing("secret text", new[] { ("shot.png", Png()) });
        var index = File.ReadAllBytes(Path.Combine(dir, "sup.stc"));
        Assert.True(ShouTech.Domain.StCont.IsContainer(index));
        Assert.DoesNotContain("secret text",
            System.Text.Encoding.UTF8.GetString(index));
        var imageFile = Directory.GetFiles(dir, "sup-*.stc")
            .Single(f => !f.EndsWith("sup.stc", StringComparison.Ordinal));
        Assert.True(ShouTech.Domain.StCont.IsContainer(File.ReadAllBytes(imageFile)));
        var server = new MockSupportServer();
        await SupportSender.FlushAsync(store, server,
            new Identity("D1", "Acme", "A1", "10.6.0", "PC", "ar"));
        Assert.Contains("line-two", server.ReceivedLogTails[0]);
        var reopened = new SupportStore(dir);
        Assert.Equal(Png(), reopened.ReadImage(reopened.Messages[0].Images[0]));
    }

    [Fact]
    public void ImageRulesRejectNonImagesAndOversize()
    {
        Assert.False(ImageRules.Validate(new byte[] { 1, 2, 3 }).Ok);
        Assert.True(ImageRules.Validate(Png()).Ok);
        var big = new byte[ImageRules.MaxBytes + 1];
        Png().CopyTo(big, 0);
        Assert.False(ImageRules.Validate(big).Ok);
    }

    [Fact]
    public async Task DbFixBacksUpAppliesMissingMigrationsAndReports()
    {
        // Install dir with a two-migration bundle in the real format.
        var install = Path.Combine(_root, "install");
        var migDir = Path.Combine(install, "dba", "mig", "sqlite");
        Directory.CreateDirectory(migDir);
        Directory.CreateDirectory(Path.Combine(install, "dba", "mig"));

        string Segment(string id, string sql)
        {
            var hash = ShouTech.Infrastructure.MigrationBundleReader.ComputeHash(sql + "\n");
            return $"-- @shoutech-migration {id} {hash} {hash}\n{sql}\n";
        }
        var history = "CREATE TABLE IF NOT EXISTS schema_migrations " +
                      "(migration_id TEXT PRIMARY KEY, checksum TEXT NOT NULL);";
        var create = "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT);";
        File.WriteAllText(Path.Combine(migDir, "sys.sql"),
            Segment("000_history.sql", history) + Segment("002_items.sql", create));
        string Entry(string id, string sql)
        {
            var hash = ShouTech.Infrastructure.MigrationBundleReader.ComputeHash(sql + "\n");
            return $"\"{id}\":{{\"accepted\":[\"{hash}\"],\"content\":\"{hash}\",\"id\":\"{id}\"}}";
        }
        File.WriteAllText(Path.Combine(install, "dba", "mig", "checksums.json"),
            "{\"sqlite\":{" + Entry("000_history.sql", history) + "," +
            Entry("002_items.sql", create) + "}}");

        // Company database with data but no migrations applied.
        var dbPath = Path.Combine(_root, "company.db");
        await using (var seed = new SqliteConnection($"Data Source={dbPath}"))
        {
            await seed.OpenAsync();
            await using var cmd = seed.CreateCommand();
            cmd.CommandText = "CREATE TABLE keep (v TEXT); INSERT INTO keep VALUES ('data');";
            await cmd.ExecuteNonQueryAsync();
        }

        var company = new CompanyRef("A1", "Acme", "Acme", "SQLite", dbPath,
            "", 5432, "", "", false, "ar", true);
        var fixer = new DbFixer(install, Path.Combine(_root, "backups"));
        var progress = new List<FixProgress>();
        var reports = await fixer.RunAsync(new[] { company }, progress.Add);

        var report = Assert.Single(reports);
        Assert.True(File.Exists(report.BackupPath));
        Assert.Contains(report.Fixed, f => f.Contains("002_items.sql", StringComparison.Ordinal));
        Assert.Equal(100, progress[^1].Percent);
        Assert.True(progress.All(p => p.Done <= p.Total));

        await using var check = new SqliteConnection($"Data Source={dbPath}");
        await check.OpenAsync();
        await using var query = check.CreateCommand();
        query.CommandText = "SELECT v FROM keep";
        Assert.Equal("data", await query.ExecuteScalarAsync());
        query.CommandText = "SELECT COUNT(*) FROM schema_migrations";
        Assert.Equal(2L, await query.ExecuteScalarAsync());
    }

    [Fact]
    public void UpdateVerifyApplyAndRollback()
    {
        var (privatePem, publicPem) = Keys();
        var install = Path.Combine(_root, "app");
        Directory.CreateDirectory(install);
        File.WriteAllText(Path.Combine(install, "a.txt"), "old");
        var zip = Path.Combine(_root, "update.zip");
        UpdatePack.Create(zip, "10.7.0",
            new Dictionary<string, byte[]>
            {
                ["a.txt"] = "new"u8.ToArray(),
                ["sub/b.txt"] = "added"u8.ToArray(),
            }, privatePem);

        var backup = UpdatePack.Apply(zip, publicPem, install);
        Assert.Equal("new", File.ReadAllText(Path.Combine(install, "a.txt")));
        Assert.True(File.Exists(Path.Combine(install, "sub", "b.txt")));

        UpdatePack.Rollback(install, backup, RollbackFiles);
        Assert.Equal("old", File.ReadAllText(Path.Combine(install, "a.txt")));
        Assert.False(File.Exists(Path.Combine(install, "sub", "b.txt")));

        // Tampered package is refused.
        var badZip = Path.Combine(_root, "bad.zip");
        UpdatePack.Create(badZip, "10.7.0",
            new Dictionary<string, byte[]> { ["a.txt"] = "x"u8.ToArray() },
            Keys().PrivatePem);
        Assert.Throws<InvalidDataException>(() => UpdatePack.Verify(badZip, publicPem));
        Assert.Throws<InvalidDataException>(() => UpdatePack.SafeRelativePath("../evil"));
    }

    [Fact]
    public async Task ActivationFileBindingExpiryAndLockout()
    {
        using var rsa = RSA.Create(2048);
        var privatePem = rsa.ExportPkcs8PrivateKeyPem();
        var publicPem = rsa.ExportSubjectPublicKeyInfoPem();
        var server = new MockActivationServer(
            new Dictionary<string, string> { ["person@example.com"] = "small-pass" },
            privatePem);
        var file = await server.ActivateAsync(
            "person@example.com", "small-pass", "device-1", "DONGLE-1", "10.6.0");
        var now = DateTime.UtcNow;

        // Whole file encrypted: no readable email/company/device/password.
        var asText = System.Text.Encoding.Latin1.GetString(file);
        Assert.DoesNotContain("person@example.com", asText, StringComparison.Ordinal);
        Assert.DoesNotContain("small-pass", asText, StringComparison.Ordinal);
        Assert.DoesNotContain("Mock Company", asText, StringComparison.Ordinal);
        Assert.DoesNotContain("device-1", asText, StringComparison.Ordinal);
        Assert.DoesNotContain("DONGLE-1", asText, StringComparison.Ordinal);

        var (payload, _) = ActivationSign.OpenFile(file,
            "person@example.com", "small-pass", "device-1", "DONGLE-1", publicPem, now);
        Assert.NotNull(payload);
        Assert.Equal("person@example.com", payload!.Email);
        Assert.StartsWith("pbkdf2-sha256$", payload.PasswordVerifier, StringComparison.Ordinal);
        Assert.DoesNotContain("small-pass", payload.PasswordVerifier, StringComparison.Ordinal);

        // Copied to another device or user, wrong password: rejected.
        Assert.Null(ActivationSign.OpenFile(file,
            "person@example.com", "small-pass", "other-device", "DONGLE-1", publicPem, now).Payload);
        Assert.Null(ActivationSign.OpenFile(file,
            "other@example.com", "small-pass", "device-1", "DONGLE-1", publicPem, now).Payload);
        Assert.Null(ActivationSign.OpenFile(file,
            "person@example.com", "wrong", "device-1", "DONGLE-1", publicPem, now).Payload);
        Assert.Null(ActivationSign.OpenFile(file,
            "person@example.com", "small-pass", "device-1", "OTHER", publicPem, now).Payload);
        Assert.Null(ActivationSign.OpenFile(file,
            "person@example.com", "small-pass", "device-1", "DONGLE-1", publicPem,
            now.AddYears(2)).Payload);

        // One flipped byte anywhere rejects the file.
        var tampered = file.ToArray();
        tampered[tampered.Length / 2] ^= 0x01;
        Assert.Null(ActivationSign.OpenFile(tampered,
            "person@example.com", "small-pass", "device-1", "DONGLE-1", publicPem, now).Payload);

        // Foreign signature rejects the file.
        using var foreign = RSA.Create(2048);
        Assert.Null(ActivationSign.OpenFile(file,
            "person@example.com", "small-pass", "device-1", "DONGLE-1",
            foreign.ExportSubjectPublicKeyInfoPem(), now).Payload);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() =>
            server.ActivateAsync("person@example.com", "wrong", "d", "", "10.6.0"));

        var limiter = new AttemptLimiter(Path.Combine(_root, "attempts.json"));
        for (var i = 0; i < AttemptLimiter.MaxAttempts; i++)
            limiter.RecordFailure(now);
        Assert.True(limiter.IsLocked(now));
        Assert.False(limiter.IsLocked(now.AddHours(1)));
        Assert.True(new AttemptLimiter(Path.Combine(_root, "attempts.json")).IsLocked(now));
    }

    [Fact]
    public void DemoFiftyPolicy()
    {
        Assert.True(DemoPolicy.Evaluate(49).Allowed);
        Assert.Equal(1, DemoPolicy.Evaluate(49).Remaining);
        Assert.False(DemoPolicy.Evaluate(50).Allowed);
        Assert.True(DemoPolicy.WindowAllowed("Sales.Invoice"));
        Assert.False(DemoPolicy.WindowAllowed("Tools.Backup"));
        DemoPolicy.StartDemo();
        Assert.True(DemoPolicy.IsDemoActive());
    }

    [Fact]
    public void NoServerConfiguredByDefault()
    {
        var config = ToolConfig.Read(Path.Combine(_root, "missing.json"));
        Assert.False(config.SupportConfigured);
        Assert.False(config.ActivationConfigured);
        Assert.Throws<InvalidOperationException>(
            () => new HttpSupportTransport(""));
        Assert.Throws<InvalidOperationException>(
            () => new HttpActivationTransport("http://insecure.example"));
    }

    [Fact]
    public void ToolStateIsEncryptedAndTamperFailsClosed()
    {
        // Issue 41: *.stc tool state is never readable plaintext.
        var dir = Path.Combine(_root, "support2");
        var store = new SupportStore(dir);
        store.AddOutgoing("secret support text", Array.Empty<(string, byte[])>());
        var raw = File.ReadAllBytes(Path.Combine(dir, "sup.stc"));
        Assert.DoesNotContain("secret support text",
            System.Text.Encoding.UTF8.GetString(raw));
        Assert.Single(new SupportStore(dir).Messages);

        var att = Path.Combine(_root, "att.stc");
        var limiter = new AttemptLimiter(att);
        for (var i = 0; i < AttemptLimiter.MaxAttempts; i++)
            limiter.RecordFailure(DateTime.UtcNow);
        Assert.DoesNotContain("failures",
            File.ReadAllText(att));
        // Tamper one byte: lockout must not reset.
        var bytes = File.ReadAllBytes(att);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(att, bytes);
        Assert.True(new AttemptLimiter(att).IsLocked(DateTime.UtcNow));

        // Legacy plaintext migrates to encrypted in place.
        var legacy = Path.Combine(_root, "legacy.stc");
        File.WriteAllText(legacy, "{\"x\":1}");
        Assert.Equal("{\"x\":1}", ToolState.Read(legacy));
        Assert.DoesNotContain("\"x\"", File.ReadAllText(legacy));
    }
}
