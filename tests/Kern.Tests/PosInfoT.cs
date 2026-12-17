using System;
using System.IO;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>TASK E guards (2026-12-17): program-wide Info window
/// z-order by ownership (never Topmost, never modal, re-parents to
/// the requesting window and survives its close), standalone POS
/// confinement (direct entry opens only the POS — shell-escape
/// shortcuts/context items swallowed), password-only direct entry
/// resolution, and the POS side panel pinning totals/checkout.</summary>
public sealed class PosInfoT
{
    [Fact]
    public void PasswordOnlyEntryNeedsOneTerminalAndOnePermittedCashier()
    {
        var one = PosTermRepo.ResolveUniqueEntry(new[] { ("T1", (string?)"cashier1") });
        Assert.NotNull(one);
        Assert.Equal("T1", one.Value.TerminalCode);
        Assert.Equal("cashier1", one.Value.Username);

        // No permitted list, several cashiers, several terminals,
        // or no match all refuse: username sign-in decides instead.
        Assert.Null(PosTermRepo.ResolveUniqueEntry(new[] { ("T1", (string?)null) }));
        Assert.Null(PosTermRepo.ResolveUniqueEntry(new[] { ("T1", (string?)"a,b") }));
        Assert.Null(PosTermRepo.ResolveUniqueEntry(new[]
            { ("T1", (string?)"a"), ("T2", (string?)"b") }));
        Assert.Null(PosTermRepo.ResolveUniqueEntry(
            Array.Empty<(string, string?)>()));
    }

    [Fact]
    public void InfoWindowIsModelessOwnedAndReparents()
    {
        var info = Read("app", "Views", "InfoWin.cs");
        Assert.DoesNotContain("Topmost", info.Replace("never Topmost", string.Empty));
        Assert.DoesNotContain("ShowDialog", info);
        Assert.Contains("AttachTo(owner)", info);
        Assert.Contains("OnAttachedOwnerClosing", info);
        Assert.Contains("WindowState.Minimized", info);
    }

    [Fact]
    public void StandalonePosConfinesShellShortcuts()
    {
        var baseWin = Read("app", "Views", "BaseWin.cs");
        Assert.Contains("ShellShortcutsConfined", baseWin);
        // Confinement is inherited through the owner chain, so
        // modal children of the standalone till stay confined too
        // (POS layout 2026-12-17).
        Assert.Contains("EffectiveShellConfined", baseWin);
        Assert.Contains("!EffectiveShellConfined", baseWin);
        var pos = Read("app", "Views", "PosWin.cs");
        Assert.Contains("ShellShortcutsConfined => _standalone", pos);
        // Bottom zone: only the task-rail note scrolls; totals
        // stay pinned in the fixed bottom row.
        Assert.Contains("noteScroll", pos);
        Assert.DoesNotContain("summary.Child = new ScrollViewer", pos);
        // One hotkey hint line, not the duplicated pair.
        Assert.DoesNotContain("\"F2 Scan   ·   F12 Checkout\"", pos);
    }

    [Fact]
    public void DirectEntryPasswordCollisionGuardsBothDirections()
    {
        var repo = Read("app", "SvcApp", "PosTermRepo.cs");
        Assert.Contains("FindEntryByPasswordOnly", repo);
        Assert.Contains("EntryPasswordMatchesAnyTerminal", repo);
        var auth = Read("app", "SvcApp", "Auth.cs");
        Assert.Contains("FindEntryByPasswordOnly(password)", auth);
        var change = Read("app", "Views", "ChgPwW.cs");
        Assert.Contains("EntryPasswordMatchesAnyTerminal(next)", change);
    }

    private static string Read(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        var root = dir?.FullName ?? throw new InvalidOperationException("repo root not found");
        return File.ReadAllText(Path.Combine(root, Path.Combine(parts)));
    }
}
