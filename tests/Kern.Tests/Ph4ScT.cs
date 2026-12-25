using System;
using System.Text;
using ShouTech.App;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Svc;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Phase 4 enterprise security tests: password policy, login lockout state
/// machine, SQL identifier safety, and webhook HMAC-SHA256 signing.
/// (Database-backed lockout enforcement is covered by the runtime smoke
/// harness against a migrated SQLite database.)
/// </summary>
public class Phase4SecurityTests
{
    private static PasswordPolicySettings EnterprisePolicy() => new();

    // ---------------------------------------------------------- Backup company isolation

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async System.Threading.Tasks.Task BackupCompanyScope_RequiresAnActiveCompany(string? companyCode)
    {
        var previous = AppState.CurrentCompanyCode;
        try
        {
            AppState.CurrentCompanyCode = companyCode;
            Assert.Null(BkpServ.ResolveActiveCompanyCode());

            var backup = new BkpServ(null!, null!, null!, AppHost.Permissions);
            Assert.False(backup.IsBackupDue());
            Assert.False((await backup.RunOnlineBackupCycleAsync()).Success);

            var result = backup.PerformRotatedBackup();
            Assert.False(result.Success);
            Assert.Contains("No active company", result.Message ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            AppState.CurrentCompanyCode = previous;
        }
    }

    [Fact]
    public void BackupCompanyScope_UsesTheTrimmedActiveCompanyCode()
    {
        var previous = AppState.CurrentCompanyCode;
        try
        {
            AppState.CurrentCompanyCode = "  ACME-02  ";
            Assert.Equal("ACME-02", BkpServ.ResolveActiveCompanyCode());
        }
        finally
        {
            AppState.CurrentCompanyCode = previous;
        }
    }


    [Fact]
    public void BackupPath_NeverOverwritesAnExistingPackage()
    {
        var directory = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "shoutech-backup-path-" + Guid.NewGuid().ToString("N"));
        System.IO.Directory.CreateDirectory(directory);
        try
        {
            const string fileName = "shouteck_backup_08-12-2026_16-05-11_001_manual.stb";
            var first = BkpServ.ResolveUniqueBackupPath(directory, fileName);
            Assert.Equal(System.IO.Path.Combine(directory, fileName), first);

            System.IO.File.WriteAllBytes(first, [1]);
            var second = BkpServ.ResolveUniqueBackupPath(directory, fileName);
            Assert.EndsWith("_2.stb", second, StringComparison.Ordinal);

            System.IO.File.WriteAllBytes(second, [2]);
            var third = BkpServ.ResolveUniqueBackupPath(directory, fileName);
            Assert.EndsWith("_3.stb", third, StringComparison.Ordinal);
        }
        finally
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }
    }

    // ------------------------------------------------------------ PwdPolicy

    [Theory]
    [InlineData("abcd")]
    [InlineData("1234")]
    [InlineData("!@#$")]
    [InlineData("a1!?")]
    [InlineData("A B1")]
    [InlineData("qwerty123")]
    public void Policy_AcceptsAnyUserChosenPasswordComposition(string password)
    {
        var errors = PwdPolicy.Validate(password, EnterprisePolicy(), "alice");
        Assert.Empty(errors);
    }

    [Fact]
    public void Policy_RejectsAnEmptyPasswordAsRequired()
    {
        var errors = PwdPolicy.Validate("", EnterprisePolicy(), "alice");
        Assert.Contains(errors, e => e.Contains("required", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("12")]
    [InlineData("abc")]
    public void Policy_RejectsNonEmptyPasswordsShorterThanFourCharacters(string password)
    {
        var errors = PwdPolicy.Validate(password, EnterprisePolicy(), "alice");
        Assert.Contains(errors, e => e.Contains("at least 4", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Policy_HonorsConfiguredMinimumLength()
    {
        var policy = EnterprisePolicy();
        policy.MinLength = 12;

        Assert.Empty(PwdPolicy.Validate("correct-horse", policy));
        Assert.Contains(PwdPolicy.Validate("short-pass", policy),
            e => e.Contains("at least 12", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Policy_EnforcesOnlyTheConfiguredCharacterClasses()
    {
        var policy = EnterprisePolicy();
        policy.RequireUppercase = true;
        policy.RequireLowercase = true;
        policy.RequireDigit = true;
        policy.RequireSpecialChar = true;

        Assert.Contains(PwdPolicy.Validate("lowercase1!", policy),
            e => e.Contains("uppercase", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(PwdPolicy.Validate("UPPERCASE1!", policy),
            e => e.Contains("lowercase", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(PwdPolicy.Validate("Password!!", policy),
            e => e.Contains("digit", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(PwdPolicy.Validate("Password12", policy),
            e => e.Contains("special character", StringComparison.OrdinalIgnoreCase));
        Assert.Empty(PwdPolicy.Validate("StrongPass1!", policy));
    }

    [Fact]
    public void Policy_ClampsInvalidBoundsToSafeRange()
    {
        var policy = EnterprisePolicy();
        policy.MinLength = 1;
        policy.MaxLength = 2048;

        Assert.Contains(PwdPolicy.Validate("ab", policy),
            e => e.Contains("at least 4", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(PwdPolicy.Validate("abc", policy),
            e => e.Contains("at least 4", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(PwdPolicy.Validate(new string('x', 129), policy),
            e => e.Contains("not exceed 128", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Policy_RejectsOnlyValuesExceedingMaximumLength()
    {
        var policy = EnterprisePolicy();
        var tooLong = new string('x', 129);
        Assert.Contains(PwdPolicy.Validate(tooLong, policy), e => e.Contains("not exceed 128"));
    }

    [Fact]
    public void Policy_DefaultsAllowUserChosenComposition()
    {
        var policy = new PasswordPolicySettings();
        Assert.Equal(4, policy.MinLength);
        Assert.Equal(128, policy.MaxLength);
        Assert.False(policy.RequireUppercase);
        Assert.False(policy.RequireLowercase);
        Assert.False(policy.RequireDigit);
        Assert.False(policy.RequireSpecialChar);
        Assert.Empty(PwdPolicy.Validate("abcd", policy));
        Assert.Contains(PwdPolicy.Validate("abc", policy), e => e.Contains("at least 4", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------- LoginLockout

    [Fact]
    public void Lockout_LocksAtThresholdAndExpires()
    {
        var now = new DateTime(2026, 11, 17, 8, 0, 0, DateTimeKind.Utc);
        var state = LoginLockout.Clean;

        for (var i = 0; i < 4; i++)
            state = LoginLockout.RegisterFailure(state, now, maxAttempts: 5, lockoutMinutes: 15);
        Assert.Equal(4, state.FailedCount);
        Assert.False(LoginLockout.IsLocked(state, now));

        state = LoginLockout.RegisterFailure(state, now, maxAttempts: 5, lockoutMinutes: 15);
        Assert.Equal(5, state.FailedCount);
        Assert.True(LoginLockout.IsLocked(state, now.AddMinutes(14)));
        Assert.False(LoginLockout.IsLocked(state, now.AddMinutes(15).AddTicks(1)));
    }

    [Fact]
    public void Lockout_SuccessResetsToClean()
    {
        var state = new LoginLockout.State(4, null);
        var clean = LoginLockout.RegisterSuccess();
        Assert.Equal(0, clean.FailedCount);
        Assert.Null(clean.LockedUntilUtc);
        Assert.NotEqual(state, clean);
    }

    [Fact]
    public void Lockout_ConfiguredLimitsHaveSaneDefaults()
    {
        var (maxAttempts, lockoutMinutes) = LoginLockout.GetConfiguredLimits();
        Assert.True(maxAttempts >= 1);
        Assert.True(lockoutMinutes >= 1);
    }

    // ---------------------------------------------------------- SqlIdentifier

    [Theory]
    [InlineData("users", true)]
    [InlineData("sales_documents", true)]
    [InlineData("_audit2", true)]
    [InlineData("users; DROP TABLE users", false)]
    [InlineData("user name", false)]
    [InlineData("1users", false)]
    [InlineData("users--", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void SqlIdentifier_ShapeValidation(string? name, bool expected)
        => Assert.Equal(expected, SqlIdentifier.IsSafe(name));

    [Fact]
    public void SqlIdentifier_QuoteRejectsUnsafe()
    {
        Assert.Equal("\"journal_entries\"", SqlIdentifier.Quote("journal_entries"));
        Assert.Throws<ArgumentException>(() => SqlIdentifier.Quote("x\"; DROP TABLE users; --"));
    }

    // ---------------------------------------------------------- WebhookSigner

    [Fact]
    public void WebhookSigner_MatchesRfc4231TestCase2()
    {
        // RFC 4231 Test Case 2: key "Jefe", data "what do ya want for nothing?"
        var body = Encoding.UTF8.GetBytes("what do ya want for nothing?");
        var hex = WebhookSigner.ComputeSignatureHex(body, "Jefe");
        Assert.Equal("5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843", hex);
        Assert.Equal("sha256=" + hex, WebhookSigner.ComputeSignatureHeaderValue(body, "Jefe"));
    }

    [Fact]
    public void WebhookSigner_DifferentBodyDifferentSignature()
    {
        var a = WebhookSigner.ComputeSignatureHex(Encoding.UTF8.GetBytes("{\"a\":1}"), "s3cr3t-key");
        var b = WebhookSigner.ComputeSignatureHex(Encoding.UTF8.GetBytes("{\"a\":2}"), "s3cr3t-key");
        Assert.NotEqual(a, b);
    }

    // ---------------------------------------------------------------- PwdHash

    [Fact]
    public void PwdHash_RoundTrips_AndHonorsStoredIterations()
    {
        var created = PwdHash.Create("Str0ng!Passphrase", iterations: 100_000);
        Assert.True(PwdHash.Verify("Str0ng!Passphrase", created.Hash, created.Salt));
        Assert.False(PwdHash.Verify("wrong-password", created.Hash, created.Salt));
        // Stored at a lower work factor than the current default: flagged for
        // the transparent rehash-on-login upgrade, still verifiable.
        Assert.True(PwdHash.NeedsRehash(created.Hash));
        var current = PwdHash.Create("Str0ng!Passphrase");
        Assert.False(PwdHash.NeedsRehash(current.Hash));
    }
}
