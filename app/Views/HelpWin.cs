using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// Help window: renders the shipped English user guide
/// (docs/USER_GUIDE_EN.md, with docs/SHOUTECH_ERP_EN.md as a legacy fallback)
/// as a readable FlowDocument. The section list navigates to headings.
/// If neither manual is present in the deployment, the window reports that
/// accurately instead of showing placeholder content.
///
/// Owner help decision (2026-11-24): this markdown viewer is the
/// INTERIM surface. F1 already arrives here carrying the calling
/// window's topic key (BaseWin.HelpTopicKey / the App class
/// handler): when the manual has no section for the topic yet,
/// the status bar shows the graceful topic-pending note over the
/// full manual — never an error, never a dead key. The commercial
/// phase replaces the markdown source with the encrypted .sthx
/// package + Contents/Index/Search viewer (docs/REDUCE_PLAN.md).
/// </summary>
public sealed class HelpWin : BaseWin, INativeWindowChrome
{
    private readonly ListBox _sections = new();
    private readonly RichTextBox _reader = new();
    private readonly Dictionary<string, Paragraph> _headingParagraphs = new(StringComparer.Ordinal);
    private readonly TextBlock _statusBar = new();
    private readonly Button _closeButton = new();
    private readonly string? _topicKey;

    private static readonly IReadOnlyDictionary<string, string> TopicSectionAliases =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["CoaWin"] = "Chart of accounts design",
            ["AccCard"] = "Chart of accounts design",
            ["AccCdP"] = "Chart of accounts design",
            ["JrnWin"] = "Journals, adjustments and period close",
            ["CloAcW"] = "Journals, adjustments and period close",
            ["PerClW"] = "Journals, adjustments and period close",
            ["RolloverWin"] = "Journals, adjustments and period close",
            ["BankRecWin"] = "Cash, bank and reconciliation",
            ["BnkCard"] = "Cash, bank and reconciliation",
            ["CshWin"] = "Cash, bank and reconciliation",
            ["CashDrawer"] = "Cash, bank and reconciliation",
            ["PayRecWin"] = "Receivables, payables and settlement",
            ["SupAgingWin"] = "Receivables, payables and settlement",
            ["CusRpW"] = "Receivables, payables and settlement",
            ["MatCard"] = "Inventory and cost management",
            ["WhsWin"] = "Inventory and cost management",
            ["MatMoveWin"] = "Inventory and cost management",
            ["InvDesWin"] = "Inventory and cost management",
            ["SerWin"] = "Inventory and cost management",
            ["CatWin"] = "Inventory and cost management",
            ["PurAtW"] = "Purchasing and supplier settlement",
            ["PurLdW"] = "Purchasing and supplier settlement",
            ["PurMtW"] = "Purchasing and supplier settlement",
            ["PurRcR"] = "Purchasing and supplier settlement",
            ["PurRqW"] = "Purchasing and supplier settlement",
            ["PurRtW"] = "Purchasing and supplier settlement",
            ["RepCard"] = "Report quality checklist",
            ["RptBase"] = "Report quality checklist",
            ["FinAnW"] = "Financial analysis",
            ["BkpWin"] = "Safe daily checklist",
            ["HelpWin"] = "Help content governance"
        };

    public HelpWin()
        : this(null)
    {
    }

    public HelpWin(string? topicKey)
    {
        _topicKey = topicKey;
        Width = 1080;
        Height = 680;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Help.View))
        {
            MessageBox.Show(this, T("Help.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        LoadManual();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_closeButton, "Common.Close");
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_closeButton));

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        _sections.Margin = new Thickness(0, 0, 10, 0);
        _sections.SelectionChanged += (_, _) =>
        {
            if (_sections.SelectedItem is string title && _headingParagraphs.TryGetValue(title, out var paragraph))
                paragraph.BringIntoView();
        };
        Grid.SetColumn(_sections, 0);
        content.Children.Add(_sections);

        _reader.IsReadOnly = true;
        _reader.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        Grid.SetColumn(_reader, 1);
        content.Children.Add(_reader);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Help.Title");
        if (_closeButton.Tag is string key)
            _closeButton.Content = T(key);
    }

    private void LoadManual()
    {
        var path = FindManualPath();
        if (path is null)
        {
            _statusBar.Text = T("Help.ManualNotFound");
            _reader.Document = new FlowDocument(new Paragraph(new Run(T("Help.ManualNotFound"))));
            return;
        }

        var document = new FlowDocument();
        var sections = new List<string>();
        _headingParagraphs.Clear();

        foreach (var rawLine in File.ReadLines(path))
        {
            var line = rawLine.TrimEnd();
            if (line.StartsWith("# ", StringComparison.Ordinal) || line.StartsWith("## ", StringComparison.Ordinal) ||
                line.StartsWith("### ", StringComparison.Ordinal))
            {
                var level = line.StartsWith("### ", StringComparison.Ordinal) ? 3 : line.StartsWith("## ", StringComparison.Ordinal) ? 2 : 1;
                var text = line[(level + 1)..].Trim();
                var paragraph = new Paragraph(new Run(text))
                {
                    FontSize = level == 1 ? 20 : level == 2 ? 16 : 13.5,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, level == 1 ? 14 : 10, 0, 4)
                };
                document.Blocks.Add(paragraph);
                if (!_headingParagraphs.ContainsKey(text))
                {
                    _headingParagraphs[text] = paragraph;
                    sections.Add(text);
                }
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                document.Blocks.Add(new Paragraph(new Run("• " + line[2..].Trim()))
                {
                    Margin = new Thickness(14, 0, 0, 2)
                });
            }
            else if (!string.IsNullOrWhiteSpace(line) && !line.StartsWith("```", StringComparison.Ordinal))
            {
                document.Blocks.Add(new Paragraph(new Run(StripInline(line)))
                {
                    Margin = new Thickness(0, 0, 0, 4)
                });
            }
        }

        _reader.Document = document;
        _sections.ItemsSource = sections;
        _statusBar.Text = path;

        // Context-sensitive landing (interim): if a section title
        // names the F1 topic, select it (the list scrolls the
        // reader to the heading); otherwise show the graceful
        // topic-pending note over the full manual.
        if (!string.IsNullOrWhiteSpace(_topicKey))
        {
            var section = ResolveTopicSection(_topicKey, sections);
            if (section is not null)
            {
                _sections.SelectedItem = section;
            }
            else
            {
                _statusBar.Text = Tf("Help.TopicPending", _topicKey);
            }
        }
    }

    private static string? ResolveTopicSection(string topicKey, IReadOnlyCollection<string> sections)
    {
        var direct = sections.FirstOrDefault(section =>
            section.Contains(topicKey, StringComparison.OrdinalIgnoreCase));
        if (direct is not null)
            return direct;

        if (TopicSectionAliases.TryGetValue(topicKey, out var target))
            return sections.FirstOrDefault(section =>
                section.Contains(target, StringComparison.OrdinalIgnoreCase));

        return null;
    }

    private static string StripInline(string line)
        => line.Replace("**", string.Empty).Replace("`", string.Empty).Trim();

    private static string? FindManualPath()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
        for (var depth = 0; depth < 8 && dir is not null; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "USER_GUIDE_EN.md");
            if (File.Exists(candidate))
                return candidate;
            candidate = Path.Combine(dir.FullName, "docs", "SHOUTECH_ERP_EN.md");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }
}
