using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>EULA phase (2026-12-10): scroll-to-bottom acceptance
/// gate, bilingual draft parity, installer contract, and the
/// compared-program name audit of shipped/user-visible text.</summary>
public sealed class EulaTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "pkg", "EULA.txt")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException(
            "Repository root (pkg/EULA.txt) not found above the test output.");
    }

    private static string ReadRepo(params string[] parts) =>
        File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    // User-visible wording must not fail a guard merely because a
    // text file wraps a line or an installer string is concatenated.
    private static string Flat(string text) =>
        Regex.Replace(text.Replace("'", string.Empty,
            StringComparison.Ordinal).Replace("+", string.Empty,
            StringComparison.Ordinal), @"\s+", " ");

    [Theory]
    [InlineData(0, 100, 1000, false)]     // top of a long agreement
    [InlineData(500, 100, 1000, false)]   // middle
    [InlineData(899, 100, 1000, false)]   // just short of the bottom
    [InlineData(900, 100, 1000, true)]    // exactly at the bottom
    [InlineData(950, 100, 1000, true)]    // past the bottom (rounding)
    [InlineData(0, 1000, 900, true)]      // whole text fits, no scroll
    [InlineData(0, 0, 1000, false)]       // not laid out yet
    [InlineData(0, 100, 0, false)]        // no content measured
    [InlineData(double.NaN, 100, 1000, false)]
    [InlineData(0, double.PositiveInfinity, 1000, false)]
    public void IsAtBottom_GatesAgreeUntilBottom(
        double offset, double viewport, double extent, bool expected) =>
        Assert.Equal(expected, EulaGate.IsAtBottom(offset, viewport, extent));

    [Fact]
    public void OrderForLanguage_ArabicFirstOnlyWhenAsked()
    {
        var text = "ENGLISH" + Environment.NewLine +
                   EulaGate.LanguageSeparator + Environment.NewLine +
                   "ARABIC" + Environment.NewLine;
        Assert.Equal(text, EulaGate.OrderForLanguage(text, arabicFirst: false));
        var reordered = EulaGate.OrderForLanguage(text, arabicFirst: true);
        Assert.StartsWith("ARABIC", reordered, StringComparison.Ordinal);
        Assert.Contains("ENGLISH", reordered, StringComparison.Ordinal);
        Assert.Equal("plain", EulaGate.OrderForLanguage("plain", arabicFirst: true));
    }

    [Fact]
    public void TextHash_IdentifiesExactText()
    {
        Assert.Equal(EulaGate.TextHash("agreement"), EulaGate.TextHash("agreement"));
        Assert.NotEqual(EulaGate.TextHash("agreement"), EulaGate.TextHash("agreement "));
        Assert.Equal(64, EulaGate.TextHash("agreement").Length);
    }

    [Fact]
    public void ShippedEula_BilingualSectionsInParity()
    {
        var text = ReadRepo("pkg", "EULA.txt");
        var halves = text.Split(EulaGate.LanguageSeparator);
        Assert.Equal(2, halves.Length);
        foreach (var half in halves)
        {
            var numbers = Regex.Matches(half, @"(?m)^(\d+)\.\s")
                .Select(m => int.Parse(m.Groups[1].Value,
                    System.Globalization.CultureInfo.InvariantCulture))
                .ToList();
            Assert.Equal(Enumerable.Range(1, 24).ToList(), numbers);
            // Draft decisions stay bracketed so a customer build
            // keeps failing until the lawyer-approved text lands.
            Assert.Contains("[", half, StringComparison.Ordinal);
        }
        // Actual product behavior is stated, not generic filler.
        Assert.Contains("50 journal vouchers or invoices", halves[0],
            StringComparison.Ordinal);
        Assert.Contains("no more than two copies", halves[0],
            StringComparison.Ordinal);
        Assert.Contains("held outbox", halves[0], StringComparison.Ordinal);
        // Demo 50 replaces the old trial (Man 2026-12-30) and the
        // activation/demo record persistence is declared, both halves.
        Assert.DoesNotContain("15 days", text, StringComparison.Ordinal);
        Assert.Contains("activation/demo record", halves[0],
            StringComparison.Ordinal);
        Assert.Contains("remains on the device after uninstall",
            Flat(halves[0]), StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_ScrollGateContractPresent()
    {
        var iss = ReadRepo("pkg", "ShouTech.iss");
        Assert.Contains("LicenseFile=EULA.txt", iss, StringComparison.Ordinal);
        Assert.Contains("LicenseAcceptedRadio.Enabled := False", iss,
            StringComparison.Ordinal);
        Assert.Contains("GetScrollInfo", iss, StringComparison.Ordinal);
        Assert.Contains("CreateCallback(@EulaTimerProc)", iss,
            StringComparison.Ordinal);
        Assert.Contains("KillTimer", iss, StringComparison.Ordinal);
        Assert.Contains("wpLicense", iss, StringComparison.Ordinal);
        Assert.Contains("WizardSilent", iss, StringComparison.Ordinal);
        Assert.Contains("/ACCEPTEULA", iss, StringComparison.Ordinal);
        foreach (var language in new[] { "english", "arabic", "french", "turkish" })
            Assert.Contains($"{language}.EulaScrollHint=", iss,
                StringComparison.Ordinal);
    }


    [Fact]
    public void Installer_DeveloperToolsNeverShip()
    {
        // Owner 2026-12-31: the simple license creator and data
        // decryptor are developer-only; the installer build fails
        // closed if either leaks into the customer package.
        var script = ReadRepo("pkg", "build-installer.ps1");
        foreach (var forbidden in new[]
                 { "'dev'", "'developer-license.dat'", "'LicenseCreator'",
                   "'BkpDec'", "'BkpDec.exe'" })
            Assert.Contains(forbidden, script, StringComparison.Ordinal);
        var iss = ReadRepo("pkg", "ShouTech.iss");
        Assert.DoesNotContain("BkpDec", iss, StringComparison.Ordinal);
        Assert.DoesNotContain("LicenseCreator", iss, StringComparison.Ordinal);
    }

    [Fact]
    public void Installer_DataLayoutAndUninstallContract()
    {
        var iss = ReadRepo("pkg", "ShouTech.iss");
        // Owner layout 2026-12-30: %LOCALAPPDATA%\ShouTech holds
        // exactly Data and Backups. The installer must never again
        // describe the retired ERP\Database/Settings layout.
        Assert.DoesNotContain(@"ShouTech\ERP\Database", iss,
            StringComparison.Ordinal);
        Assert.DoesNotContain(@"ShouTech\ERP\Settings", iss,
            StringComparison.Ordinal);
        Assert.Contains(@"ShouTech\Data\<Company>\<Company>.db", iss,
            StringComparison.Ordinal);
        Assert.Contains(@"ShouTech\Backups", iss, StringComparison.Ordinal);
        // Owner correction 2026-12-31: uninstall removes the
        // program, its tools, and its shortcuts ONLY. Company
        // databases, the company index (coms.stci), Backups, and
        // the opaque containers always remain untouched - a
        // client may uninstall because the program itself has a
        // fault, and the data is the jewel. No delete-data option
        // may exist in any form.
        Assert.DoesNotContain("DeleteCompanyFolders", iss,
            StringComparison.Ordinal);
        Assert.DoesNotContain("DeleteDataOnUninstall", iss,
            StringComparison.Ordinal);
        Assert.DoesNotContain("UninstallKeepDataPrompt", iss,
            StringComparison.Ordinal);
        Assert.DoesNotContain("UninstallDeleteConfirm", iss,
            StringComparison.Ordinal);
        // No uninstall code path may even address the per-user
        // data root, let alone delete under it.
        Assert.DoesNotContain("{localappdata}", iss,
            StringComparison.Ordinal);
        foreach (var language in new[]
                 { "english", "arabic", "french", "turkish" })
            Assert.Contains($"{language}.UninstallDataKept=", iss,
                StringComparison.Ordinal);
        Assert.Contains("coms.stci", iss, StringComparison.Ordinal);
        // Tool icons/verbs exist once, localized, and only when the
        // tool was actually installed: no unconditional English
        // duplicates pointing at a deselected tools component.
        Assert.DoesNotContain("{group}\\Contact company", iss,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ShouTechContact", iss, StringComparison.Ordinal);
        Assert.Contains("Check: ToolInstalled('StAct.exe')", iss,
            StringComparison.Ordinal);
    }


    [Fact]
    public void Installer_BackupAssociationAndNoAutoRestore()
    {
        var iss = ReadRepo("pkg", "ShouTech.iss");
        // Owner 2026-12-31: double-clicking a backup opens
        // ShouTech exclusively - machine ProgId, OpenWithProgids,
        // icon, quoted "%1", removed on uninstall (data never).
        Assert.Contains("ChangesAssociations=yes", iss, StringComparison.Ordinal);
        foreach (var marker in new[]
                 {
                     @"Software\Classes\.stb", "ShouTech.Backup.1",
                     @"Software\Classes\.stei", "ShouTech.Package.1",
                     "OpenWithProgids", "DefaultIcon",
                     @"shell\open\command", "\"\"%1\"\"",
                     "{cm:BackupFileType}", "{cm:PackageFileType}"
                 })
            Assert.Contains(marker, iss, StringComparison.Ordinal);
        foreach (var language in new[] { "english", "arabic", "french", "turkish" })
        {
            Assert.Contains($"{language}.BackupFileType=", iss, StringComparison.Ordinal);
            Assert.Contains($"{language}.PackageFileType=", iss, StringComparison.Ordinal);
        }
        // App side: association opens the Restore Backup window;
        // restore runs only from its button after the warning
        // confirmation, into a matching existing company or an
        // explicitly chosen new shell - never automatically,
        // never silently creating a company, never auto-login.
        var app = ReadRepo("App.xaml.cs");
        Assert.Contains("PendingBackupPath", app, StringComparison.Ordinal);
        Assert.Contains("ShowRestoreBackupWindow", app, StringComparison.Ordinal);
        var win = ReadRepo("app", "Views", "BkpWin.xaml.cs");
        Assert.Contains("class BkpOpenWin", win, StringComparison.Ordinal);
        Assert.Contains("InspectExternalBackupAsync", win, StringComparison.Ordinal);
        Assert.Contains("OpenRestoreWarn", win, StringComparison.Ordinal);
        Assert.Contains("ConfirmWarning", win, StringComparison.Ordinal);
        Assert.Contains("userConfirmedWarning: true", win, StringComparison.Ordinal);
        Assert.Contains("CreateReceivingShellAsync", win, StringComparison.Ordinal);
        Assert.Contains("RebuildCompanyIndexAsync", win, StringComparison.Ordinal);
        var backup = ReadRepo("app", "SvcApp", "Backup.cs");
        Assert.Contains("DATA-4010", ReadRepo("src", "Dom", "ErrorCodes.cs"),
            StringComparison.Ordinal);
        Assert.Contains("BackupTargetMismatch", backup, StringComparison.Ordinal);
        Assert.Contains("CreateSafetyBackupAsync", backup, StringComparison.Ordinal);
    }


    [Fact]
    public void Installer_SimpleProgressBySizeAndRunAfter()
    {
        var iss = ReadRepo("pkg", "ShouTech.iss");
        // Owner 2026-12-31: simple modern installer, strength in
        // simplicity - no old file-by-file listing, one dynamic
        // bottom progress bar by installed size vs total size,
        // and a finish option asking to run the program.
        Assert.Contains("WizardForm.FilenameLabel.Visible := False",
            iss, StringComparison.Ordinal);
        Assert.Contains("CurInstallProgressChanged", iss,
            StringComparison.Ordinal);
        Assert.Contains("CurProgress div 1048576", iss,
            StringComparison.Ordinal);
        Assert.Contains("MaxProgress div 1048576", iss,
            StringComparison.Ordinal);
        Assert.Contains("{cm:RunAfterInstall}", iss,
            StringComparison.Ordinal);
        Assert.Contains("postinstall skipifsilent", iss,
            StringComparison.Ordinal);
        foreach (var language in new[] { "english", "arabic", "french", "turkish" })
        {
            Assert.Contains($"{language}.InstallingSize=", iss,
                StringComparison.Ordinal);
            Assert.Contains($"{language}.RunAfterInstall=", iss,
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Installer_GuidanceContractPresent()
    {
        var iss = ReadRepo("pkg", "ShouTech.iss");
        // Guided wizard: language, welcome/requirements, folder,
        // type/components, database guidance, shortcuts, ready
        // summary, and finish are all shown, never silently skipped.
        foreach (var directive in new[]
                 {
                     "ShowLanguageDialog=yes",
                     "DisableWelcomePage=yes",
                     "DisableDirPage=no",
                     "DisableProgramGroupPage=no",
                     "DisableReadyPage=no",
                     "DisableFinishedPage=no",
                     "WizardResizable=yes",
                     "AlwaysShowDirOnReadyPage=yes",
                     "AlwaysShowGroupOnReadyPage=yes",
                     "ShowComponentSizes=yes",
                     "SetupLogging=yes"
                 })
            Assert.Contains(directive, iss, StringComparison.Ordinal);
        // Types/components: Full (with the bundled server) is the
        // default, SQLite-only is the explicit opt-out, and the
        // program component cannot be deselected.
        Assert.Contains("Name: \"full\"", iss, StringComparison.Ordinal);
        Assert.Contains("Name: \"sqliteonly\"", iss,
            StringComparison.Ordinal);
        Assert.Contains("Name: \"core\"", iss, StringComparison.Ordinal);
        Assert.Contains("Flags: fixed", iss, StringComparison.Ordinal);
        Assert.Contains("Name: \"pgsql\"", iss, StringComparison.Ordinal);
        Assert.Contains("Excludes: \"*.pdb,pgsql\\*,StSupp.*,StFix.*,StSrv.*,StUpd.*,StAct.*\"", iss,
            StringComparison.Ordinal);
        Assert.Contains("Components: pgsql", iss,
            StringComparison.Ordinal);
        // Not every device has BitLocker (owner 2026-12-30): the
        // installer detects BitLocker/Device Encryption and never
        // claims PostgreSQL encrypted without them; encrypted
        // SQLite is the default way back, explicit acceptance only.
        Assert.Contains("BitLocker / Device Encryption was not detected",
            Flat(iss), StringComparison.Ordinal);
        Assert.Contains("use encrypted SQLite (the default)", Flat(iss),
            StringComparison.Ordinal);
        Assert.Contains("never creates an unencrypted PostgreSQL company",
            Flat(iss), StringComparison.Ordinal);
        Assert.DoesNotContain("upgrade to ' +", iss,
            StringComparison.Ordinal);
        // Requirements and database guidance pages, SQLite
        // preselected, checked against the selected components,
        // and repeated in the ready summary.
        // Exact sequence: language window first, then the EULA,
        // then welcome/requirements and the rest. The standard
        // welcome page is disabled so nothing sits between the
        // language window and the EULA; the custom welcome page
        // follows the license page and requirements follow it.
        Assert.Contains("CreateOutputMsgMemoPage(wpLicense", iss,
            StringComparison.Ordinal);
        Assert.Contains("CreateOutputMsgMemoPage(WelcomePage.ID", iss,
            StringComparison.Ordinal);
        // EULA follows the chosen language: Arabic half first for
        // an Arabic setup, English first otherwise, with the
        // explicit French/Turkish handling on the license page.
        Assert.Contains("OrderEulaForLanguage", iss,
            StringComparison.Ordinal);
        Assert.Contains("ActiveLanguage", iss,
            StringComparison.Ordinal);
        Assert.Contains("LicenseLangNote", iss,
            StringComparison.Ordinal);
        // Real installation stages next to the progress bar.
        foreach (var stage in new[]
                 {
                     "StatusCreateDirs", "StatusExtractFiles",
                     "StatusCreateIcons", "StatusSavingUninstall",
                     "StatusRunProgram", "StatusRollback"
                 })
            Assert.Contains(stage, iss, StringComparison.Ordinal);
        // The installer language is recorded as a first-run seed
        // after a successful install, and the program consumes it
        // into the existing per-user preferences only when the
        // user has not already chosen a language.
        Assert.Contains("installer-language.txt", iss,
            StringComparison.Ordinal);
        Assert.Contains("InstallerLanguageCode", iss,
            StringComparison.Ordinal);
        Assert.Contains("ssPostInstall", iss,
            StringComparison.Ordinal);
        var usrPref = ReadRepo("app", "UsrPref.cs");
        Assert.Contains("ApplyInstallerLanguageSeed", usrPref,
            StringComparison.Ordinal);
        Assert.Contains("installer-language.txt", usrPref,
            StringComparison.Ordinal);
        Assert.Contains("if (prefs.LangSet)", usrPref,
            StringComparison.Ordinal);
        Assert.Contains("CreateInputOptionPage(wpSelectComponents", iss,
            StringComparison.Ordinal);
        Assert.Contains("DatabasePage.SelectedValueIndex := 0", iss,
            StringComparison.Ordinal);
        Assert.Contains("WizardIsComponentSelected('pgsql')", iss,
            StringComparison.Ordinal);
        Assert.Contains("function UpdateReadyMemo", iss,
            StringComparison.Ordinal);
        Assert.Contains("function PrepareToInstall", iss,
            StringComparison.Ordinal);
        // Upgrade/repair detection from the uninstall registration.
        Assert.Contains("DetectExistingInstall", iss,
            StringComparison.Ordinal);
        Assert.Contains("_is1", iss, StringComparison.Ordinal);
        // Uninstall always keeps company data and the company
        // index (owner correction 2026-12-31): it only informs
        // the user that data remains; there is no delete choice
        // to confirm, silently or interactively.
        Assert.Contains("UninstallSilent", iss,
            StringComparison.Ordinal);
        Assert.Contains("UninstallDataKept", iss,
            StringComparison.Ordinal);
        Assert.DoesNotContain("UninstallDeleteConfirm", iss,
            StringComparison.Ordinal);
        // Stage 17: modern dynamic light/dark slate style, tools
        // component bound conditionally, right-click verbs, and
        // the data/backup paths page in the ready summary.
        foreach (var marker in new[]
                 {
                     "WizardStyle=modern dynamic windows11",
                     "WizardBackColor=#EDF1F5",
                     "WizardBackColorDynamicDark=#16202B",
                     "Name: \"tools\"",
                     "Components: tools; Flags: ignoreversion skipifsourcedoesntexist",
                     "function ToolInstalled",
                     "Check: ToolInstalled('StSupp.exe')",
                     "Check: ToolInstalled('StAct.exe')",
                     "shell\\ShouTechAct",
                     "CreateOutputMsgMemoPage(DatabasePage.ID",
                     "PathsReadyPrefix"
                 })
            Assert.Contains(marker, iss, StringComparison.Ordinal);
        foreach (var tool in new[]
                     { "StSupp", "StFix", "StSrv", "StUpd", "StAct" })
            Assert.Contains(tool + ".*", iss, StringComparison.Ordinal);
        // Every custom/standard wizard message exists in all four
        // setup languages with the same key set.
        var keysByLanguage = Regex.Matches(iss,
                @"(?m)^(english|arabic|french|turkish)\.(\w+)=")
            .GroupBy(m => m.Groups[1].Value)
            .ToDictionary(
                g => g.Key,
                g => g.Select(m => m.Groups[2].Value)
                    .OrderBy(k => k, StringComparer.Ordinal).ToList());
        Assert.Equal(
            new[] { "arabic", "english", "french", "turkish" },
            keysByLanguage.Keys.OrderBy(k => k, StringComparer.Ordinal)
                .ToArray());
        var englishKeys = keysByLanguage["english"];
        Assert.True(englishKeys.Count >= 30);
        foreach (var language in new[] { "arabic", "french", "turkish" })
            Assert.Equal(englishKeys, keysByLanguage[language]);
    }

    [Fact]
    public void InProgramViewer_ScrollGateContractPresent()
    {
        var win = ReadRepo("app", "Views", "EulaWin.cs");
        Assert.Contains("_agreeButton.IsEnabled = false", win,
            StringComparison.Ordinal);
        Assert.Contains("EulaGate.IsAtBottom", win, StringComparison.Ordinal);
        Assert.Contains("EulaGate.ResolveEulaPath", win, StringComparison.Ordinal);
        Assert.Contains("SecurityAuditLog.EulaAccepted", win,
            StringComparison.Ordinal);
        var about = ReadRepo("app", "Views", "AbtWin.cs");
        Assert.Contains("new EulaWin", about, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedText_NoComparedProgramNames()
    {
        // Owner directive 2026-12-10: compared-program names do not
        // appear in shipped/user-visible text. Interoperability and
        // platform names (spreadsheet format, host OS, official
        // references) and third-party license notices are not in
        // this list: renaming those would falsify attribution.
        var pattern = new Regex(
            @"Alameen|Al-Ameen|Phenix|Sahli|ERPNext|Odoo|QuickBooks|" +
            @"Dynamics|NetSuite|Zoho|Claude|Anthropic|Intuit|" +
            @"\u0627\u0644\u0623\u0645\u064a\u0646|\u0627\u0644\u0627\u0645\u064a\u0646|\u0641\u064a\u0646\u0643\u0633|\u0641\u064a\u0646\u064a\u0643\u0633|\u0633\u0647\u0644\u064a",
            RegexOptions.IgnoreCase);
        var root = RepoRoot();
        var files = new List<string>();
        foreach (var dir in new[]
                 {
                     Path.Combine(root, "app", "Resources", "Lang"),
                     Path.Combine(root, "app", "Resources", "Errors")
                 })
            files.AddRange(Directory.GetFiles(dir, "*.json"));
        files.Add(Path.Combine(root, "cfg", "appset.json"));
        files.Add(Path.Combine(root, "pkg", "EULA.txt"));
        files.Add(Path.Combine(root, "pkg", "ShouTech.iss"));
        files.Add(Path.Combine(root, "docs", "USER_GUIDE_EN.md"));
        files.Add(Path.Combine(root, "docs", "QUICK_START.md"));
        foreach (var file in files)
        {
            var match = pattern.Match(File.ReadAllText(file));
            Assert.False(match.Success,
                $"{Path.GetRelativePath(root, file)} contains '{match.Value}'.");
        }
    }

    [Fact]
    public void RecycleBin_FixedBoundsSurviveCompactButtonPass()
    {
        var xaml = ReadRepo("app", "Views", "MWin.xaml");
        Assert.Contains("RecycleBinCornerButton\" Tag=\"FixedSizeButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("MinWidth=\"96\"", xaml, StringComparison.Ordinal);
        Assert.Contains("MinHeight=\"76\"", xaml, StringComparison.Ordinal);
        var scale = ReadRepo("app", "SvcApp", "UiScaleSvc.cs");
        Assert.Contains("\"FixedSizeButton\"", scale, StringComparison.Ordinal);
        var code = ReadRepo("app", "Views", "MWin.xaml.cs");
        Assert.Contains("RecycleBinCornerButton.Height = 76", code, StringComparison.Ordinal);
        Assert.Contains("Math.Clamp(oldTop, 0, Math.Max(0, height - buttonHeight))", code, StringComparison.Ordinal);
        Assert.Contains("height - buttonHeight - 8", code, StringComparison.Ordinal);
        Assert.Contains("FloatingTopV3", code, StringComparison.Ordinal);
    }
}
