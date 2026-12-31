using System;
using System.IO;
using Xunit;

namespace Kern.Tests;

public sealed class WinRibbonPopupT
{
    [Fact]
    public void RibbonDropdownClosesBeforeWindowActivationAndShow()
    {
        var root = FindRepoRoot();
        var activator = File.ReadAllText(
            Path.Combine(root, "app", "SvcApp", "WinAct.cs"));
        var close = activator.IndexOf(
            "public static void CloseShellRibbonPopups", StringComparison.Ordinal);
        var show = activator.IndexOf("window.Show();", StringComparison.Ordinal);
        var existing = activator.IndexOf("existing.Activate();", StringComparison.Ordinal);
        var closeBeforeShow = activator.LastIndexOf(
            "CloseShellRibbonPopups();", show, StringComparison.Ordinal);
        var closeBeforeExisting = activator.LastIndexOf(
            "CloseShellRibbonPopups();", existing, StringComparison.Ordinal);

        Assert.True(close >= 0);
        Assert.True(show > closeBeforeShow);
        Assert.True(existing > closeBeforeExisting);
        Assert.True(closeBeforeShow >= 0);
        Assert.True(closeBeforeExisting >= 0);

        var shell = File.ReadAllText(
            Path.Combine(root, "app", "Views", "MWin.xaml.cs"));
        var dispatch = shell.IndexOf(
            "private void OnRibbonButtonClickCore", StringComparison.Ordinal);
        var closeInDispatch = shell.IndexOf(
            "WindowActivator.CloseShellRibbonPopups();", dispatch, StringComparison.Ordinal);
        var recent = shell.IndexOf(
            "RecordRecentCommand(LocProps.GetKey(button));", dispatch, StringComparison.Ordinal);
        Assert.True(closeInDispatch >= dispatch);
        Assert.True(recent > closeInDispatch);
    }

    private static string FindRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null &&
               !File.Exists(Path.Combine(directory.FullName, "ShouTech.ERP.csproj")))
            directory = directory.Parent;

        Assert.NotNull(directory);
        return directory!.FullName;
    }
}
