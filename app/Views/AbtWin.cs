using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// About window (Stage 11 owner rule + modern-About addition):
/// treated like the startup windows — native Windows caption with
/// the close button only, no minimize/maximize, title on the
/// opposite side, buttons opposite the language direction.
/// Enforced centrally in VisuId.ApplyNativeCaption (AbtWin is in
/// the close-only list); nothing here draws chrome.
///
/// Layout follows the modern About pattern (Microsoft Office /
/// Windows Settings / VS Code): product identity hero, then calm
/// information cards — license, company &amp; session, support,
/// system — with a copy-information action for support calls.
/// Every value is real: assembly version, the live entitlement
/// snapshot, the open company/database/user, the configured
/// support contacts, and this machine's OS/runtime. Rows with no
/// real value are omitted; nothing is invented or placeholder.
/// Original ShouTech design on the central blue-gray tokens.
/// </summary>
public sealed class AbtWin : BaseWin
{
    private readonly Image _logo = new();
    private readonly TextBlock _name = new();
    private readonly TextBlock _subtitle = new();
    private readonly TextBlock _versionChip = new();
    private readonly StackPanel _sections = new();
    private readonly TextBlock _copyright = new();
    private readonly Button _copyButton = new();
    private readonly Button _eulaButton = new();
    private readonly Button _closeButton = new();
    private string _plainText = string.Empty;

    public AbtWin()
    {
        Width = 580;
        Height = 560;
        MinWidth = 480;
        MinHeight = 360;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        BuildUi();
        ApplyLocalizedText();
    }

    protected override bool PersistGeometry => false;

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 14) };

        // Bottom action bar: copy-information at the start side,
        // Close (the essential action) at the end side. The grid
        // mirrors with the window direction.
        var bar = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _copyButton.MinWidth = 132;
        _copyButton.Height = 30;
        _copyButton.Click += OnCopyClicked;
        Grid.SetColumn(_copyButton, 0);
        bar.Children.Add(_copyButton);
        _eulaButton.MinWidth = 132;
        _eulaButton.Height = 30;
        _eulaButton.Margin = new Thickness(8, 0, 0, 0);
        _eulaButton.Click += OnEulaClicked;
        Grid.SetColumn(_eulaButton, 1);
        bar.Children.Add(_eulaButton);
        _closeButton.MinWidth = 96;
        _closeButton.Height = 30;
        _closeButton.IsDefault = true;
        _closeButton.IsCancel = true;
        _closeButton.Click += (_, _) => Close();
        Grid.SetColumn(_closeButton, 3);
        bar.Children.Add(_closeButton);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);

        _copyright.Margin = new Thickness(0, 10, 0, 0);
        _copyright.FontSize = 11;
        _copyright.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        DockPanel.SetDock(_copyright, Dock.Bottom);
        root.Children.Add(_copyright);

        // Identity hero: logo tile + product name, tagline and a
        // version chip (the modern About header).
        var hero = new Grid();
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        hero.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _logo.Width = 64;
        _logo.Height = 64;
        _logo.Stretch = Stretch.Uniform;
        try
        {
            _logo.Source = new BitmapImage(
                new Uri("pack://application:,,,/Resources/Ico/logo.png"));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AbtWin.Logo");
        }
        var tile = new Border
        {
            CornerRadius = new CornerRadius(16),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            VerticalAlignment = VerticalAlignment.Center
        };
        tile.SetResourceReference(Border.BackgroundProperty, "SurfaceCardBrush");
        tile.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        tile.Child = _logo;
        Grid.SetColumn(tile, 0);
        hero.Children.Add(tile);

        var identity = new StackPanel
        {
            Margin = new Thickness(16, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        _name.FontSize = 24;
        _name.FontWeight = FontWeights.SemiBold;
        identity.Children.Add(_name);
        _subtitle.Margin = new Thickness(0, 2, 0, 0);
        _subtitle.FontSize = 12;
        _subtitle.TextWrapping = TextWrapping.Wrap;
        _subtitle.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        identity.Children.Add(_subtitle);
        _versionChip.FontSize = 11;
        _versionChip.FontWeight = FontWeights.SemiBold;
        FlowAlign.SetLtrContent(_versionChip, true);
        _versionChip.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        var chip = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(10, 3, 10, 3),
            Margin = new Thickness(0, 8, 0, 0),
            Child = _versionChip
        };
        FlowAlign.SetAlignStart(chip, true);
        chip.SetResourceReference(Border.BackgroundProperty, "AccentSubtleBrush");
        identity.Children.Add(chip);
        Grid.SetColumn(identity, 1);
        hero.Children.Add(identity);
        DockPanel.SetDock(hero, Dock.Top);
        root.Children.Add(hero);

        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 4, 0, 0)
        };
        scroll.Content = _sections;
        root.Children.Add(scroll);

        Content = root;
    }

    private sealed record Row(string LabelKey, string Value, bool Ltr = false, string? Link = null);
    private sealed record Section(string TitleKey, List<Row> Rows);

    protected override void ApplyLocalizedText()
    {
        Title = T("Help.About");
        _name.Text = T("Application.Title");
        _subtitle.Text = T("Application.Subtitle");
        AutomationProperties.SetName(_logo, T("Application.Title"));
        _versionChip.Text = $"{T("About.Version")} {ProductVersion()}";
        _copyButton.Content = T("About.CopyInfo");
        AutomationProperties.SetName(_copyButton, T("About.CopyInfo"));
        _eulaButton.Content = T("About.Eula");
        AutomationProperties.SetName(_eulaButton, T("About.Eula"));
        _closeButton.Content = T("Common.Close");
        AutomationProperties.SetName(_closeButton, T("Common.Close"));

        var settings = SafeSettings();
        _copyright.Text = settings?.Copyright?.Trim() ?? string.Empty;
        _copyright.Visibility = _copyright.Text.Length == 0
            ? Visibility.Collapsed
            : Visibility.Visible;

        var sections = CollectSections(settings);
        _sections.Children.Clear();
        foreach (var section in sections)
            _sections.Children.Add(BuildCard(section));
        _plainText = BuildPlainText(sections);
    }

    private static List<Section> CollectSections(ApplicationSettings? settings)
    {
        var sections = new List<Section>();

        // ---- License: the live entitlement snapshot only ----
        var licenseRows = new List<Row>();
        try
        {
            var snapshot = AppHost.Entitlements?.Current;
            if (snapshot is not null)
            {
                var status = snapshot.IsTrial || snapshot.Source == EntitlementSource.Trial
                    ? T("About.StatusTrial")
                    : T($"About.Status{snapshot.Status}");
                if (AppHost.Entitlements?.IsDemoMode == true && !snapshot.IsUsable)
                    status = $"{status} · {T("About.StatusViewOnly")}";
                licenseRows.Add(new Row("About.Status", status));
                AddIfPresent(licenseRows, "About.Edition", snapshot.Edition);
                AddIfPresent(licenseRows, "About.LicensedTo", snapshot.CustomerName);
                licenseRows.Add(new Row("About.Source", T($"About.Source{snapshot.Source}")));
                if (snapshot.ExpiresAt is { } expiry)
                    licenseRows.Add(new Row("About.Expiry",
                        expiry.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.CurrentCulture), Ltr: true));
                if (snapshot.IsTrial || snapshot.Source == EntitlementSource.Trial)
                {
                    var trial = AppHost.Entitlements?.EvaluateTrial();
                    if (trial is not null)
                    {
                        var days = T("License.TrialDaysLeft").Replace("{0}",
                            trial.DaysRemaining.ToString(CultureInfo.CurrentCulture),
                            StringComparison.Ordinal);
                        var vouchers = T("License.TrialVouchersUsed")
                            .Replace("{0}", trial.JournalVouchersUsed.ToString(CultureInfo.CurrentCulture),
                                StringComparison.Ordinal)
                            .Replace("{1}", TrialStore.TrialJournalVoucherLimit.ToString(CultureInfo.CurrentCulture),
                                StringComparison.Ordinal);
                        licenseRows.Add(new Row("About.Trial", $"{days} {vouchers}"));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AbtWin.License");
        }
        if (licenseRows.Count > 0)
            sections.Add(new Section("About.License", licenseRows));

        // ---- Company & session: the open company only ----
        var companyRows = new List<Row>();
        AddIfPresent(companyRows, "About.Company", AppState.CurrentCompanyDisplayName);
        var database = AppState.CurrentDatabaseName?.Trim();
        var provider = ProviderDisplayName();
        if (!string.IsNullOrWhiteSpace(database))
            companyRows.Add(new Row("About.Database",
                provider.Length == 0 ? database : $"{database} · {provider}", Ltr: true));
        var user = AppState.CurrentUser;
        AddIfPresent(companyRows, "About.User",
            string.IsNullOrWhiteSpace(user?.FullName) ? user?.Username : user.FullName);
        if (companyRows.Count > 0)
            sections.Add(new Section("About.CompanySession", companyRows));

        // ---- Support: configured contacts only ----
        var supportRows = new List<Row>();
        var website = settings?.Website?.Trim();
        if (!string.IsNullOrWhiteSpace(website) &&
            Uri.TryCreate(website, UriKind.Absolute, out var site) &&
            (site.Scheme == Uri.UriSchemeHttp || site.Scheme == Uri.UriSchemeHttps))
            supportRows.Add(new Row("About.Website", website, Ltr: true, Link: website));
        var email = settings?.SupportEmail?.Trim();
        if (!string.IsNullOrWhiteSpace(email) && email.Contains('@'))
            supportRows.Add(new Row("About.SupportEmail", email, Ltr: true, Link: $"mailto:{email}"));
        if (supportRows.Count > 0)
            sections.Add(new Section("About.Support", supportRows));

        // ---- System: this machine, as it is ----
        var systemRows = new List<Row>
        {
            new("About.Version", ProductVersion(), Ltr: true),
        };
        var build = typeof(AbtWin).Assembly.GetName().Version?.ToString();
        if (!string.IsNullOrWhiteSpace(build) && build != ProductVersion())
            systemRows.Add(new Row("About.Build", build, Ltr: true));
        systemRows.Add(new Row("About.OperatingSystem", RuntimeInformation.OSDescription.Trim(), Ltr: true));
        systemRows.Add(new Row("About.Runtime", RuntimeInformation.FrameworkDescription.Trim(), Ltr: true));
        systemRows.Add(new Row("About.Architecture",
            $"{RuntimeInformation.OSArchitecture} / {RuntimeInformation.ProcessArchitecture}", Ltr: true));
        AddIfPresent(systemRows, "About.Device", Environment.MachineName, ltr: true);
        var languageCode = LangDirSv.GetEffectiveLanguageCode();
        var languageName = LanguageDisplayName(languageCode);
        systemRows.Add(new Row("About.Language",
            languageName.Length == 0 ? languageCode : $"{languageName} ({languageCode})"));
        sections.Add(new Section("About.System", systemRows));

        return sections;
    }

    private Border BuildCard(Section section)
    {
        var panel = new StackPanel();
        var title = new TextBlock
        {
            Text = T(section.TitleKey),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 6)
        };
        panel.Children.Add(title);

        foreach (var row in section.Rows)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(168) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var label = new TextBlock
            {
                Text = T(row.LabelKey),
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top
            };
            label.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
            Grid.SetColumn(label, 0);
            grid.Children.Add(label);

            var value = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top
            };
            if (row.Link is { } link)
            {
                var hyperlink = new Hyperlink(new Run(row.Value)) { NavigateUri = new Uri(link) };
                hyperlink.RequestNavigate += OnLinkNavigate;
                value.Inlines.Add(hyperlink);
            }
            else
            {
                value.Text = row.Value;
            }
            if (row.Ltr)
                FlowAlign.SetLtrContent(value, true);
            Grid.SetColumn(value, 1);
            grid.Children.Add(value);
            panel.Children.Add(grid);
        }

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 10, 14, 10),
            Margin = new Thickness(0, 10, 0, 0),
            Child = panel
        };
        card.SetResourceReference(Border.BackgroundProperty, "SurfaceCardBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "BorderSubtleBrush");
        return card;
    }

    private string BuildPlainText(List<Section> sections)
    {
        var text = new StringBuilder();
        text.AppendLine(CultureInfo.CurrentCulture,
            $"{T("Application.Title")} — {T("About.Version")} {ProductVersion()}");
        foreach (var section in sections)
        {
            text.AppendLine();
            text.AppendLine(T(section.TitleKey));
            foreach (var row in section.Rows)
                text.AppendLine(CultureInfo.CurrentCulture, $"{T(row.LabelKey)}: {row.Value}");
        }
        if (_copyright.Text.Length > 0)
        {
            text.AppendLine();
            text.AppendLine(_copyright.Text);
        }
        return text.ToString().TrimEnd();
    }

    private void OnCopyClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_plainText);
            _copyButton.Content = T("About.Copied");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AbtWin.CopyInfo");
        }
    }

    private void OnEulaClicked(object sender, RoutedEventArgs e)
    {
        try
        {
            // Internal scroll-gated viewer over the same shipped
            // EULA.txt the installer shows; Agree enables only
            // after scrolling to the bottom (EulaWin).
            ShouTech.App.Services.WindowActivator.ShowModeless(new EulaWin(), this);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AbtWin.OpenEula");
            DlgSvc.Warning(this, T("About.EulaMissing"), T("About.Eula"));
        }
    }

    private void OnLinkNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AbtWin.OpenLink");
        }
        e.Handled = true;
    }

    private static void AddIfPresent(List<Row> rows, string labelKey, string? value, bool ltr = false)
    {
        if (!string.IsNullOrWhiteSpace(value))
            rows.Add(new Row(labelKey, value.Trim(), ltr));
    }

    private static string ProductVersion()
    {
        var assembly = typeof(AbtWin).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion?.Trim();
        if (!string.IsNullOrWhiteSpace(informational))
            return informational;
        return assembly.GetName().Version?.ToString() ?? string.Empty;
    }

    private static ApplicationSettings? SafeSettings()
    {
        try
        {
            return AppCfgSvc.Current?.Application;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ConfigurationLoadFailed, ex, "AbtWin.Settings");
            return null;
        }
    }

    private static string ProviderDisplayName()
    {
        try
        {
            return DatabaseRuntime.GetProvider() switch
            {
                "sqlite" => "SQLite",
                "postgresql" => "PostgreSQL",
                var other => other
            };
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AbtWin.Provider");
            return string.Empty;
        }
    }

    private static string LanguageDisplayName(string languageCode)
    {
        try
        {
            return CultureInfo.GetCultureInfo(languageCode).NativeName;
        }
        catch (CultureNotFoundException ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AbtWin.Language");
            return string.Empty;
        }
    }
}
