using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using Xunit;

namespace Kern.Tests;

public sealed class WindowChromeMetricsT
{
    [Fact]
    public void Main_and_secondary_window_chrome_use_readable_consistent_metrics()
    {
        var root = FindRepositoryRoot();
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var visual = XDocument.Load(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        Assert.Equal(40d, ResourceDouble(visual, x, "ChromeHeight"));
        Assert.Equal(52d, ResourceDouble(visual, x, "ChromeButtonWidth"));
        Assert.Equal(40d, ResourceDouble(visual, x, "ChromeRowHeight"));
        Assert.Equal(52d, ResourceDouble(visual, x, "ChromeButtonColumnWidth"));
        Assert.Equal(40d, ResourceDouble(visual, x, "WindowChromeButtonHeight"));
        Assert.Equal(20d, ResourceDouble(visual, x, "WindowChromeButtonFontSize"));

        var mainWindow = XDocument.Load(Path.Combine(root, "app", "Views", "MWin.xaml"));
        var chromeBar = mainWindow.Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "WindowChromeBar");
        Assert.Equal(40d, ParseDouble((string?)chromeBar.Attribute("Height")));

        var firstShellRow = mainWindow.Descendants()
            .First(element => element.Name.LocalName == "RowDefinition");
        Assert.Equal(40d, ParseDouble((string?)firstShellRow.Attribute("Height")));
    }

    private static double ResourceDouble(XDocument document, XNamespace x, string key)
    {
        var resource = document.Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == key);
        return ParseDouble(resource.Value);
    }

    private static double ParseDouble(string? value) =>
        double.Parse(value ?? throw new InvalidOperationException("A required chrome metric is missing."),
            CultureInfo.InvariantCulture);

    private static string FindRepositoryRoot()
    {
        var starts = new[] { AppContext.BaseDirectory, Environment.CurrentDirectory };
        foreach (var start in starts)
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "ShouTech.ERP.csproj")) &&
                    File.Exists(Path.Combine(directory.FullName, "App.xaml")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }

        throw new DirectoryNotFoundException("Could not locate the ShouTech repository root.");
    }
}
