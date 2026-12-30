using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using ShouTech.App.Services;
using ShouTech.Domain;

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
public sealed class HelpWin : BaseWin
{
    private readonly ListBox _sections = new();
    private readonly TextBox _searchBox = new();
    private readonly Button _searchButton = new();
    private readonly Dictionary<string, string> _sectionTexts = new(StringComparer.Ordinal);
    private readonly RichTextBox _reader = new();
    private readonly Dictionary<string, Paragraph> _headingParagraphs = new(StringComparer.Ordinal);
    private readonly TextBlock _statusBar = new();
    private readonly Button _closeButton = new();
    private readonly string? _topicKey;

    private static readonly Dictionary<string, string> TopicSectionAliases =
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
            ["CusRpW"] = "Receivables, payables and settlement",
            ["MatCard"] = "Inventory and cost management",
            ["WhsWin"] = "Inventory and cost management",
            ["MatMoveWin"] = "Inventory and cost management",
            ["SerWin"] = "Inventory and cost management",
            ["ClsWin"] = "Inventory and cost management",
            ["PurAtW"] = "Purchasing and supplier settlement",
            ["PurLdW"] = "Purchasing and supplier settlement",
            ["PurMtW"] = "Purchasing and supplier settlement",
            ["PurRcR"] = "Purchasing and supplier settlement",
            ["PurRqW"] = "Purchasing and supplier settlement",
            ["PurRtW"] = "Purchasing and supplier settlement",
            ["PurBySupWin"] = "Reports in detail",
            ["PurByMatWin"] = "Reports in detail",
            ["PurPeriodWin"] = "Reports in detail",
            ["PurByWhWin"] = "Reports in detail",
            ["PurByGroupWin"] = "Reports in detail",
            ["PurReturnsWin"] = "Reports in detail",
            ["GrniWin"] = "Purchasing and supplier settlement",
            ["GrniCloseWin"] = "Purchasing and supplier settlement",
            ["SalByMatWin"] = "Reports in detail",
            ["RepCard"] = "Representatives, commissions, loyalty, attachments, and custom fields",
            ["CommWin"] = "Representatives, commissions, loyalty, attachments, and custom fields",
            ["LoyaltyWin"] = "Representatives, commissions, loyalty, attachments, and custom fields",
            ["DefMgW"] = "Representatives, commissions, loyalty, attachments, and custom fields",
            ["RptBase"] = "Report quality checklist",
            ["FinAnW"] = "Financial analysis",
            ["BkpWin"] = "Safe daily checklist",
            ["HelpWin"] = "Help content governance",
            ["GlossaryWin"] = "Glossary",
            ["InvoiceWin"] = "Sales cycle in detail",
            ["OrdWin"] = "Sales cycle in detail",
            ["SalesDeliveryWin"] = "Sales cycle in detail",
            ["SalesReturnWin"] = "Sales cycle in detail",
            ["DeliveryDeskWin"] = "Sales cycle in detail",
            ["PackingListWin"] = "Sales cycle in detail",
            ["PosWin"] = "Point of sale in detail",
            ["PosSalesWin"] = "Point of sale in detail",
            ["PosCheckoutWin"] = "Point of sale in detail",
            ["PosReturnWin"] = "Point of sale in detail",
            ["PosSessionWin"] = "Point of sale in detail",
            ["PosTermWin"] = "Point of sale in detail",
            ["PosSyncWin"] = "Point of sale in detail",
            ["PosCashRptWin"] = "Point of sale in detail",
            ["PosPerfRptWin"] = "Point of sale in detail",
            ["PosZReportWin"] = "Point of sale in detail",
            ["MfgWin"] = "Manufacturing in detail",
            ["BomWin"] = "Manufacturing in detail",
            ["MfgListWin"] = "Manufacturing in detail",
            ["MfgOpsRptWin"] = "Manufacturing in detail",
            ["MfgCostsWin"] = "Manufacturing in detail",
            ["MfgVarianceWin"] = "Manufacturing in detail",
            ["MfgFeasibilityWin"] = "Manufacturing in detail",
            ["JobCardWin"] = "Manufacturing in detail",
            ["HrEmployeeWin"] = "Human resources and payroll in detail",
            ["HrAttendanceWin"] = "Human resources and payroll in detail",
            ["HrAttendanceSummaryWin"] = "Human resources and payroll in detail",
            ["HrLeaveWin"] = "Human resources and payroll in detail",
            ["HrLeaveBalanceWin"] = "Human resources and payroll in detail",
            ["HrLoanWin"] = "Human resources and payroll in detail",
            ["HrEosWin"] = "Human resources and payroll in detail",
            ["HrPayrollWin"] = "Human resources and payroll in detail",
            ["HrPayrollSummaryWin"] = "Human resources and payroll in detail",
            ["HrPayslipWin"] = "Human resources and payroll in detail",
            ["HrDeptWin"] = "Human resources and payroll in detail",
            ["HrDesigWin"] = "Human resources and payroll in detail",
            ["HrStructureWin"] = "Human resources and payroll in detail",
            ["CrmLeadWin"] = "Customers, follow-up, and service in detail",
            ["CrmOppWin"] = "Customers, follow-up, and service in detail",
            ["CrmActivitiesWin"] = "Customers, follow-up, and service in detail",
            ["CrmCampaignWin"] = "Customers, follow-up, and service in detail",
            ["CrmFunnelWin"] = "Customers, follow-up, and service in detail",
            ["CrmPipelineWin"] = "Customers, follow-up, and service in detail",
            ["CrmSvcWin"] = "Customers, follow-up, and service in detail",
            ["WarrantyWin"] = "Customers, follow-up, and service in detail",
            ["RmaWin"] = "Customers, follow-up, and service in detail",
            ["ContractWin"] = "Customers, follow-up, and service in detail",
            ["ContractFulWin"] = "Customers, follow-up, and service in detail",
            ["AssetWin"] = "Assets, projects, and budgets",
            ["ProjWin"] = "Assets, projects, and budgets",
            ["BudgetWin"] = "Assets, projects, and budgets",
            ["BudgetVarWin"] = "Assets, projects, and budgets",
            ["CustomReportsWin"] = "Designing your own report",
            ["PrnDesWin"] = "Printing and print design in detail",
            ["InvDesWin"] = "Printing and print design in detail",
            ["BcdDesWin"] = "Barcode and label design",
            ["BcdGenWin"] = "Barcode and label design",
            ["BarWin"] = "Barcode and label design",
            ["OptWin"] = "Options, tools, and security in detail",
            ["ToolsWin"] = "Options, tools, and security in detail",
            ["DatWin"] = "Options, tools, and security in detail",
            ["BinWin"] = "Options, tools, and security in detail",
            ["ActivityLogWin"] = "Options, tools, and security in detail",
            ["LicenseWin"] = "Options, tools, and security in detail",
            ["UnlicensedWin"] = "Options, tools, and security in detail",
            ["TaxSetupWin"] = "Tax settings",
            ["TaxReportWin"] = "Reports in detail",
            ["TrialBalanceWin"] = "Reports in detail",
            ["BalSheetWin"] = "Reports in detail",
            ["IncStmtWin"] = "Reports in detail",
            ["CashFlowWin"] = "Reports in detail",
            ["AccStmtWin"] = "Reports in detail",
            ["CustAgingWin"] = "Reports in detail",
            ["SupAgingWin"] = "Reports in detail",
            ["StkBalWin"] = "Reports in detail",
            ["ShortListWin"] = "Reports in detail",
            ["ChqWin"] = "Cash, bank and reconciliation",
            ["ChqListWin"] = "Cash, bank and reconciliation",
            ["BankImportWin"] = "Cash, bank and reconciliation",
            ["ComWin"] = "Company and working context",
            ["LogWin"] = "First sign-in",
            ["MWin"] = "Understanding the main window",
            ["InfoWin"] = "Window index",
            ["DocSearchWin"] = "Reports and search",
            ["PartySearchWin"] = "Reports and search",
            ["RptSchWin"] = "Scheduled reports and held outbox",
            ["RoleWin"] = "Role Center",
            ["AiWin"] = "AI assistant (free, local)",
            ["OptWinTheme"] = "Appearance, dialogs, and accessibility"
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

        var side = new DockPanel { Margin = new Thickness(0, 0, 10, 0) };
        var searchRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
        F2Ui.StyleButton(_searchButton, "Help.Search");
        _searchButton.Click += (_, _) => SearchManual();
        _searchBox.KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true;
                SearchManual();
            }
        };
        DockPanel.SetDock(_searchButton, Dock.Right);
        searchRow.Children.Add(_searchButton);
        searchRow.Children.Add(_searchBox);
        DockPanel.SetDock(searchRow, Dock.Top);
        side.Children.Add(searchRow);
        side.Children.Add(_sections);
        Grid.SetColumn(side, 0);
        content.Children.Add(side);
        _sections.Margin = new Thickness(0);
        _sections.SelectionChanged += (_, _) =>
        {
            if (_sections.SelectedItem is string title && _headingParagraphs.TryGetValue(title, out var paragraph))
                paragraph.BringIntoView();
        };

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
        if (_searchButton.Tag is string searchKey)
            _searchButton.Content = T(searchKey);
    }

    private void LoadManual()
    {
        // Customer installations read the guide from the encrypted
        // resource pack; developer builds read the loose markdown.
        var manualText = ProtPack.ReadText("docs/USER_GUIDE_EN.md")
                         ?? ProtPack.ReadText("docs/QUICK_START.md");
        var path = manualText is null ? FindManualPath() : null;
        if (manualText is null && path is null)
        {
            _statusBar.Text = T("Help.ManualNotFound");
            _reader.Document = new FlowDocument(new Paragraph(new Run(T("Help.ManualNotFound"))));
            return;
        }

        var document = new FlowDocument();
        var sections = new List<string>();
        _headingParagraphs.Clear();
        _sectionTexts.Clear();
        string? currentSection = null;

        var manualLines = manualText is not null
            ? manualText.Split('\n')
            : File.ReadLines(path!);
        foreach (var rawLine in manualLines)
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
                    _sectionTexts[text] = text;
                }
                currentSection = text;
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal))
            {
                if (currentSection is not null)
                    _sectionTexts[currentSection] += "\n" + line;
                document.Blocks.Add(new Paragraph(new Run("• " + line[2..].Trim()))
                {
                    Margin = new Thickness(14, 0, 0, 2)
                });
            }
            else if (!string.IsNullOrWhiteSpace(line) && !line.StartsWith("```", StringComparison.Ordinal))
            {
                if (currentSection is not null)
                    _sectionTexts[currentSection] += "\n" + line;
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

    private void SearchManual()
    {
        var term = _searchBox.Text.Trim();
        if (term.Length == 0)
            return;
        var matches = _sectionTexts
            .Where(pair => pair.Value.Contains(term, StringComparison.OrdinalIgnoreCase))
            .Select(pair => pair.Key)
            .ToList();
        if (matches.Count == 0)
        {
            _statusBar.Text = T("Help.SearchNoResults");
            return;
        }
        _statusBar.Text = Tf("Help.SearchResults", matches.Count);
        // Repeated searches step through the matching sections.
        var current = _sections.SelectedItem as string;
        var next = matches.FirstOrDefault(m => m != current) ?? matches[0];
        if (current is not null && matches.Contains(current))
        {
            var index = matches.IndexOf(current);
            next = matches[(index + 1) % matches.Count];
        }
        _sections.SelectedItem = next;
        if (_headingParagraphs.TryGetValue(next, out var paragraph))
            paragraph.BringIntoView();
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
