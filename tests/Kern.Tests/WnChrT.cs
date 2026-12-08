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
    public void Main_window_chrome_uses_readable_consistent_metrics()
    {
        var root = FindRepositoryRoot();
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";

        var visual = XDocument.Load(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        Assert.Equal("Segoe UI Symbol", visual.Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "WindowChromeSymbolFontFamily").Value);
        Assert.Equal(48d, ResourceDouble(visual, x, "ChromeHeight"));
        Assert.Equal(60d, ResourceDouble(visual, x, "ChromeButtonWidth"));
        Assert.Equal(48d, ResourceDouble(visual, x, "ChromeRowHeight"));
        Assert.Equal(60d, ResourceDouble(visual, x, "ChromeButtonColumnWidth"));
        Assert.Equal(48d, ResourceDouble(visual, x, "WindowChromeButtonHeight"));
        Assert.Equal(24d, ResourceDouble(visual, x, "WindowChromeButtonFontSize"));

        var mainWindow = XDocument.Load(Path.Combine(root, "app", "Views", "MWin.xaml"));
        var chromeBar = mainWindow.Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "WindowChromeBar");
        Assert.Equal(48d, ParseDouble((string?)chromeBar.Attribute("Height")));

        var firstShellRow = mainWindow.Descendants()
            .First(element => element.Name.LocalName == "RowDefinition");
        Assert.Equal(48d, ParseDouble((string?)firstShellRow.Attribute("Height")));

        Assert.Equal("─", MainButtonContent(mainWindow, x, "MinimizeButton"));
        Assert.Equal("□", MainButtonContent(mainWindow, x, "MaximizeButton"));
        Assert.Equal("×", MainButtonContent(mainWindow, x, "CloseButton"));

        var appXaml = XDocument.Load(Path.Combine(root, "App.xaml"));
        var mainChromeStyle = appXaml.Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "WindowChromeBarStyle");
        Assert.Contains(mainChromeStyle.Descendants(), element =>
            element.Name.LocalName == "DataTrigger" &&
            (string?)element.Attribute("Value") == "False");
        Assert.Contains(mainChromeStyle.Descendants(), element =>
            element.Name.LocalName == "Setter" &&
            (string?)element.Attribute("Property") == "Opacity" &&
            (string?)element.Attribute("Value") == "0.72");

        Assert.Equal("{StaticResource WindowChromeBarStyle}", (string?)chromeBar.Attribute("Style"));

        var visualText = File.ReadAllText(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        Assert.Contains("&#x2500;", visualText, StringComparison.Ordinal);
        Assert.Contains("&#x25A1;", visualText, StringComparison.Ordinal);
        Assert.Contains("&#x2750;", visualText, StringComparison.Ordinal);
        Assert.Contains("&#x00D7;", visualText, StringComparison.Ordinal);
    }

    private static string MainButtonContent(XDocument document, XNamespace x, string name)
    {
        var button = document.Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == name);
        return (string?)button.Attribute("Content")
            ?? throw new InvalidOperationException($"The {name} glyph is missing.");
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
            DirectoryInfo? directory = new DirectoryInfo(start);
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
