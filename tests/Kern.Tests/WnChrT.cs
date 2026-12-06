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
        Assert.Equal("Segoe MDL2 Assets", visual.Descendants()
            .Single(element => (string?)element.Attribute(x + "Key") == "WindowChromeSymbolFontFamily").Value);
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

        Assert.Equal("\uE921", MainButtonContent(mainWindow, x, "MinimizeButton"));
        Assert.Equal("\uE922", MainButtonContent(mainWindow, x, "MaximizeButton"));
        Assert.Equal("\uE8BB", MainButtonContent(mainWindow, x, "CloseButton"));

        var mainCode = File.ReadAllText(Path.Combine(root, "app", "Views", "MWin.xaml.cs"));
        Assert.Contains("\\uE923", mainCode, StringComparison.Ordinal);
        Assert.Contains("\\uE922", mainCode, StringComparison.Ordinal);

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

        var mainChromeBar = mainWindow.Descendants()
            .Single(element => (string?)element.Attribute(x + "Name") == "WindowChromeBar");
        Assert.Equal("{StaticResource WindowChromeBarStyle}", (string?)mainChromeBar.Attribute("Style"));

        var inactiveWindowTrigger = visual.Descendants()
            .Single(element => element.Name.LocalName == "Trigger" &&
                (string?)element.Attribute("Property") == "IsActive" &&
                (string?)element.Attribute("Value") == "False");
        Assert.Contains(inactiveWindowTrigger.Elements(), element =>
            element.Name.LocalName == "Setter" &&
            (string?)element.Attribute("TargetName") == "PART_TitleBarSurface" &&
            (string?)element.Attribute("Property") == "Opacity" &&
            (string?)element.Attribute("Value") == "0.72");

        var visualText = File.ReadAllText(Path.Combine(root, "app", "Themes", "VisuId.xaml"));
        Assert.Contains("&#xE921;", visualText, StringComparison.Ordinal);
        Assert.Contains("&#xE922;", visualText, StringComparison.Ordinal);
        Assert.Contains("&#xE923;", visualText, StringComparison.Ordinal);
        Assert.Contains("&#xE8BB;", visualText, StringComparison.Ordinal);

        var visualService = File.ReadAllText(Path.Combine(root, "app", "SvcApp", "VisuId.cs"));
        Assert.Contains("Segoe Fluent Icons", visualService, StringComparison.Ordinal);
        Assert.Contains("Segoe MDL2 Assets", visualService, StringComparison.Ordinal);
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
