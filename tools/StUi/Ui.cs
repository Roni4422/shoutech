using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ShouTech.Tools.Ui;

/// <summary>Tool strings from embedded Lang/*.json (en/ar/fr/tr).</summary>
public static class Loc
{
    private static Dictionary<string, string> _strings = new();
    public static bool IsRtl { get; private set; }

    public static void Load(string? language)
    {
        var code = (language ?? "en").Trim().ToLowerInvariant();
        var name = code.StartsWith("ar", StringComparison.Ordinal) ? "Ar"
            : code.StartsWith("fr", StringComparison.Ordinal) ? "Fr"
            : code.StartsWith("tr", StringComparison.Ordinal) ? "Tr" : "En";
        IsRtl = name == "Ar";
        var assembly = Assembly.GetExecutingAssembly();
        var resource = assembly.GetManifestResourceNames()
            .FirstOrDefault(r => r.EndsWith($".{name}.json", StringComparison.Ordinal));
        _strings = new Dictionary<string, string>();
        if (resource is null)
            return;
        using var stream = assembly.GetManifestResourceStream(resource)!;
        using var doc = JsonDocument.Parse(stream);
        foreach (var pair in doc.RootElement.EnumerateObject())
            _strings[pair.Name] = pair.Value.GetString() ?? pair.Name;
    }

    public static string T(string key) =>
        _strings.TryGetValue(key, out var value) ? value : key;

    public static string F(string key, params object[] args) =>
        string.Format(CultureInfo.CurrentCulture, T(key), args);
}

internal static class Ui
{
    public static Window Win(string titleKey, double width = 760, double height = 560)
    {
        return new Window
        {
            Title = Loc.T(titleKey),
            Width = width,
            Height = height,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = Loc.IsRtl ? FlowDirection.RightToLeft : FlowDirection.LeftToRight,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
        };
    }

    public static Button Btn(string key, RoutedEventHandler click)
    {
        var button = new Button
        {
            Content = Loc.T(key),
            Padding = new Thickness(14, 5, 14, 5),
            Margin = new Thickness(4),
            MinWidth = 90,
        };
        button.Click += click;
        return button;
    }

    public static TextBlock Label(string text) => new()
    {
        Text = text,
        Margin = new Thickness(4),
        TextWrapping = TextWrapping.Wrap,
    };

    public static void Error(Window owner, Exception ex) =>
        MessageBox.Show(owner, ex.Message, Loc.T("error"),
            MessageBoxButton.OK, MessageBoxImage.Warning);
}

/// <summary>Entry point shared by every root tool exe.</summary>
public static class ToolApp
{
    [STAThread]
    public static int Run(string toolId)
    {
        var installDir = AppContext.BaseDirectory;
        var companies = CompanyList.Read();
        Loc.Load(companies.Count > 0 ? companies[0].LanguageCode : null);

        var (ok, reason) = ToolCat.VersionCompat(installDir, ToolCat.OwnVersion);
        var app = new Application { ShutdownMode = ShutdownMode.OnMainWindowClose };
        if (!ok)
        {
            MessageBox.Show(reason, "ShouTech ERP",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return 2;
        }

        Window window = toolId switch
        {
            "supp" => new SuppWin(installDir),
            "fix" => new FixWin(installDir),
            "srv" => new SrvWin(installDir),
            "upd" => new UpdWin(installDir),
            "act" => new ActWin(installDir),
            _ => throw new ArgumentException($"Unknown tool {toolId}", nameof(toolId)),
        };
        return app.Run(window);
    }
}
