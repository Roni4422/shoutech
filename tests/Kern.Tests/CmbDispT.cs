using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using ShouTech.App.Services;
using Xunit;

namespace Kern.Tests;

/// <summary>Combo/list display guards (owner live defect 2026-12-17):
/// the DatWin dataset combo showed the raw record dump
/// "DataExportOption { Key = $FullPackage, ... Policy = Master }"
/// instead of the display name, and its dropdown covered the labels
/// below. Rule: every ComboBox/ListBox/ListView bound to objects
/// must declare DisplayMemberPath or an ItemTemplate, or the item
/// type must override ToString to its display text (the established
/// option-record pattern); plain string items are always fine.
/// The scan resolves the item type from the assignment expression,
/// the bound variable's declaration, or the producing method's
/// return type; undeterminable expressions are left to review.</summary>
public sealed class CmbDispT
{
    [Fact]
    public void DataExportOptionToStringIsDisplayNameOnly()
    {
        var option = new DataExportOption(
            "$FullPackage", "Full database package (.stei)", string.Empty);
        Assert.Equal("Full database package (.stei)", option.ToString());
        Assert.DoesNotContain("Key", option.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("Policy", option.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void DatWinTwoSectionsImportExportCombosCheckAndPreview()
    {
        // Owner design 2026-12-23: two adjacent sections. Visual
        // left in Arabic (Grid.Column=1): Import + Export buttons,
        // each with an Excel/PDF/encrypted combo, the import-file
        // field below them, then the large exportable-data list
        // (display names only). Visual right (Grid.Column=0):
        // small file-check section on top, non-editable attached
        // -file table below. Bottom: New + Close only.
        var xaml = Read("app", "Views", "DatWin.xaml");
        Assert.Contains("x:Name=\"LeftSection\" Grid.Row=\"1\" Grid.Column=\"1\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"RightSection\" Grid.Row=\"1\" Grid.Column=\"0\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ImportButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ImportFormatBox\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ExportButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ExportFormatBox\"", xaml, StringComparison.Ordinal);
        Assert.Equal(2, xaml.Split("Tag=\"xlsx\"").Length - 1);
        Assert.Equal(2, xaml.Split("Tag=\"pdf\"").Length - 1);
        Assert.Equal(2, xaml.Split("Tag=\"stei\"").Length - 1);
        Assert.Contains("x:Name=\"ImportPathBox\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"ExportItemsList\"", xaml, StringComparison.Ordinal);
        Assert.Contains("DisplayMemberPath=\"DisplayName\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"CheckButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"PreviewGrid\"", xaml, StringComparison.Ordinal);
        Assert.Contains("IsReadOnly=\"True\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"NewButton\"", xaml, StringComparison.Ordinal);
        Assert.Contains("x:Name=\"CloseButton\"", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("StartButton", xaml, StringComparison.Ordinal);
        Assert.DoesNotContain("ImportDatasetList", xaml, StringComparison.Ordinal);
        var code = Read("app", "Views", "DatWin.xaml.cs");
        Assert.Contains("PreviewPdfAsync", code, StringComparison.Ordinal);
        Assert.Contains("ImportPdfAsync", code, StringComparison.Ordinal);
        Assert.Contains("CreatePdfPayload", code, StringComparison.Ordinal);
        Assert.Contains("DecodePackageAsync", code, StringComparison.Ordinal);
        Assert.Contains("NewButton_Click", code, StringComparison.Ordinal);
        // Portable across devices: program-bound, not device-bound.
        var cry = Read("app", "SvcApp", "XptCry.cs");
        Assert.Contains("ProgramKey()", cry, StringComparison.Ordinal);
        Assert.Contains("StCont.ProgramKey()", cry, StringComparison.Ordinal);
        var cont = Read("src", "Dom", "StCont.cs");
        Assert.Contains("ShouTech-Data-Exchange-Key-v1", cont, StringComparison.Ordinal);
    }


    [Fact]
    public void PrivateOptionRecordsOverrideToStringWithDisplay()
    {
        // Owner live defect 2026-12-18: Class Card parent field showed
        // «ParentOption { Code = , Display...» although DisplayMemberPath
        // was set — WPF binding cannot reach Display on a private nested
        // record, so the selection box falls back to ToString. Every
        // private option record carrying a Display text must override
        // ToString to that text (established pattern in this codebase).
        var root = FindRepoRoot();
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(
            Path.Combine(root, "app"), "*.cs", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            foreach (Match m in Regex.Matches(text,
                @"private sealed record (\w+)\(([^)]*\bstring Display\b[^)]*)\)\s*(;|\{)"))
            {
                if (m.Groups[3].Value == ";"
                    || !text.AsSpan(m.Index, Math.Min(400, text.Length - m.Index))
                        .Contains("override string ToString", StringComparison.Ordinal))
                    violations.Add(
                        $"{Path.GetRelativePath(root, file)}: {m.Groups[1].Value}");
            }
        }
        Assert.True(violations.Count == 0,
            "Private option records without ToString=>Display:\n"
            + string.Join("\n", violations));
    }

    [Fact]
    public void EveryComboListObjectBindingHasDisplayPathTemplateOrToString()
    {
        var root = FindRepoRoot();
        var csFiles = Directory
            .EnumerateFiles(Path.Combine(root, "app"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(
                Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
            .Concat(Directory.EnumerateFiles(root, "*.cs", SearchOption.TopDirectoryOnly))
            .ToList();
        var texts = csFiles.ToDictionary(
            f => f,
            f => Regex.Replace(File.ReadAllText(f), "//.*", string.Empty),
            StringComparer.Ordinal);

        // Types whose ToString is their display text.
        var toStringTypes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var text in texts.Values)
        {
            var decls = Regex.Matches(text, @"\b(?:class|record|struct)\s+(\w+)")
                .Select(m => (m.Index, Name: m.Groups[1].Value)).ToList();
            foreach (Match m in Regex.Matches(text, @"override\s+string\s+ToString\s*\("))
            {
                var prev = decls.LastOrDefault(d => d.Index < m.Index);
                if (prev.Name is not null)
                    toStringTypes.Add(prev.Name);
            }
        }

        // Producing-method item types: List<T> Foo( / IReadOnlyList<T> Foo(
        var methodItem = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var text in texts.Values)
            foreach (Match m in Regex.Matches(
                text, @"\b(?:List|IReadOnlyList|IEnumerable|ICollection)<(\w+)>\s+(\w+)\s*\("))
                methodItem.TryAdd(m.Groups[2].Value, m.Groups[1].Value);

        // XAML controls by (window, name): type + display declared.
        var xamlControls = new Dictionary<(string, string), (string Type, bool Display)>();
        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(
            Path.Combine(root, "app"), "*.xaml", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(file);
            var window = Path.GetFileNameWithoutExtension(file);
            foreach (Match m in Regex.Matches(
                text, @"<(ComboBox|ListBox|ListView)\b([^>]*?)(/?)>", RegexOptions.Singleline))
            {
                var attrs = m.Groups[2].Value;
                var name = Regex.Match(attrs, "x:Name=\"([^\"]+)\"");
                var segment = string.Empty;
                if (m.Groups[3].Value.Length == 0)
                {
                    var rest = text.AsSpan(m.Index + m.Length);
                    var close = rest.IndexOf(
                        ("</" + m.Groups[1].Value + ">").AsSpan(),
                        StringComparison.Ordinal);
                    segment = (close >= 0 ? rest[..close] : rest).ToString();
                }
                var display = attrs.Contains("DisplayMemberPath", StringComparison.Ordinal)
                    || attrs.Contains("ItemTemplate", StringComparison.Ordinal)
                    || segment.Contains("ItemTemplate", StringComparison.Ordinal);
                if (name.Success)
                    xamlControls[(window, name.Groups[1].Value)] = (m.Groups[1].Value, display);
                if (attrs.Contains("ItemsSource=\"{Binding", StringComparison.Ordinal) && !display)
                    violations.Add(
                        $"{Path.GetRelativePath(root, file)}: {m.Groups[1].Value} " +
                        $"{(name.Success ? name.Groups[1].Value : "?")} binds ItemsSource " +
                        "without DisplayMemberPath/ItemTemplate");
            }
        }

        var safe = new HashSet<string>(StringComparer.Ordinal)
            { "string", "ComboBoxItem", "ListBoxItem", "CheckBox", "object", "Separator" };

        foreach (var (file, text) in texts)
        {
            var window = Path.GetFileName(file)
                .Replace(".xaml.cs", string.Empty, StringComparison.Ordinal)
                .Replace(".cs", string.Empty, StringComparison.Ordinal);
            var declared = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(
                text, @"\b(ComboBox|ListBox|ListView)\s+(_?\w+)\s*[=;,)]"))
                declared[m.Groups[2].Value] = m.Groups[1].Value;
            foreach (Match m in Regex.Matches(
                text, @"\b(_?\w+)\s*=\s*new\s+(ComboBox|ListBox|ListView)\b"))
                declared[m.Groups[1].Value] = m.Groups[2].Value;
            var displayVars = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in Regex.Matches(
                text, @"(\w+)\.(?:DisplayMemberPath|ItemTemplate)\s*=(?!\s*(?:string\.Empty|null))"))
                displayVars.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(
                text,
                @"(\w+)\s*=\s*new\s+(?:ComboBox|ListBox|ListView)\s*\{[^}]*?(?:DisplayMemberPath|ItemTemplate)\s*=",
                RegexOptions.Singleline))
                displayVars.Add(m.Groups[1].Value);

            foreach (Match m in Regex.Matches(text, @"(\w+)\.ItemsSource\s*=\s*([^;]+);"))
            {
                var varName = m.Groups[1].Value;
                var expr = m.Groups[2].Value.Trim();
                var known = xamlControls.TryGetValue((window, varName), out var info);
                if (!declared.ContainsKey(varName) && !known)
                    continue;
                if (expr == "null" || displayVars.Contains(varName) || (known && info.Display))
                    continue;
                var itemType = ItemType(expr, text, methodItem);
                if (itemType is not null
                    && !safe.Contains(itemType)
                    && !toStringTypes.Contains(itemType))
                {
                    var line = text.AsSpan(0, m.Index).Count('\n') + 1;
                    violations.Add(
                        $"{Path.GetRelativePath(root, file)}:{line}: {varName}.ItemsSource " +
                        $"binds {itemType} objects without DisplayMemberPath/ItemTemplate " +
                        "and the type does not override ToString");
                }
            }
        }

        Assert.True(violations.Count == 0,
            "Combo/list display violations:\n" + string.Join("\n", violations));
    }

    private static string? ItemType(
        string expr, string fileText, Dictionary<string, string> methodItem)
    {
        var m = Regex.Match(
            expr, @"(?:List|IReadOnlyList|IEnumerable|Array\.Empty)<(\w+)>");
        if (m.Success)
            return m.Groups[1].Value;
        m = Regex.Match(expr, @"=>\s*new\s+(\w+)\s*\(");
        if (m.Success)
            return m.Groups[1].Value;
        if (Regex.IsMatch(expr, @"^\w+$"))
        {
            m = Regex.Match(fileText,
                @"\b(?:List|IReadOnlyList|IEnumerable|ICollection)<(\w+)>\s+" + expr + @"\b");
            if (m.Success)
                return m.Groups[1].Value;
            m = Regex.Match(fileText,
                @"\bvar\s+" + expr + @"\s*=\s*new\s+(?:List|HashSet)<(\w+)>");
            if (m.Success)
                return m.Groups[1].Value;
            m = Regex.Match(fileText,
                @"\bvar\s+" + expr + @"\s*=[^;]*?=>\s*new\s+(\w+)\s*\(",
                RegexOptions.Singleline);
            if (m.Success)
                return m.Groups[1].Value;
            m = Regex.Match(fileText, @"\b(\w+)\[\]\s+" + expr + @"\b");
            if (m.Success)
                return m.Groups[1].Value;
            return null;
        }
        m = Regex.Match(expr, @"(?:^|\.)(\w+)\s*\([^;]*\)\s*$", RegexOptions.Singleline);
        return m.Success && methodItem.TryGetValue(m.Groups[1].Value, out var item)
            ? item
            : null;
    }

    private static string Read(params string[] parts)
        => File.ReadAllText(Path.Combine(FindRepoRoot(), Path.Combine(parts)));

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null
            && !File.Exists(Path.Combine(dir.FullName, "ShouTech.ERP.csproj")))
            dir = dir.Parent;
        return dir?.FullName
            ?? throw new InvalidOperationException("repo root not found");
    }
}
