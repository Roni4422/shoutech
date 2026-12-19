using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Product identity and installation information. Values are read from
/// assembly metadata, the active shell context, and the live entitlement snapshot.
/// </summary>
public sealed class AboutWin : BaseWin
{
    private readonly TextBlock _productName = new();
    private readonly TextBlock _tagline = new();
    private readonly TextBlock _description = new();
    private readonly TextBlock _version = new();
    private readonly TextBlock _publisher = new();
    private readonly TextBlock _signatureStatus = new();
    private readonly TextBlock _signaturePublisher = new();
    private readonly TextBlock _copyright = new();
    private readonly TextBlock _company = new();
    private readonly TextBlock _user = new();
    private readonly TextBlock _database = new();
    private readonly TextBlock _provider = new();
    private readonly TextBlock _licenseStatus = new();
    private readonly TextBlock _edition = new();
    private readonly TextBlock _licenseCustomer = new();
    private readonly TextBlock _expiry = new();
    private readonly TextBlock _modules = new();
    private readonly TextBlock _runtime = new();
    private readonly TextBlock _operatingSystem = new();
    private readonly TextBlock _architecture = new();
    private readonly TextBlock _ticker = new();
    private readonly Border _tickerViewport = new();
    private readonly TranslateTransform _tickerTransform = new();
    private readonly Button _copyButton = new();
    private readonly Button _closeButton = new();
    private string _diagnosticText = string.Empty;
    private string _productValue = "ShouTech ERP";
    private string _versionValue = "-";
    private string _publisherValue = "ShouTech Software";
    private bool _tickerStarted;
    private bool _signatureCheckComplete;
    private bool _signatureTrusted;
    private int _signatureStatusCode;
    private string _signaturePublisherName = string.Empty;

    public AboutWin()
    {
        Width = 684;
        Height = 384;
        MinWidth = 600;
        MinHeight = 360;
        ResizeMode = ResizeMode.CanResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        BuildUi();
        LoadInformation();
        Loaded += (_, _) => StartTicker();
        SizeChanged += (_, _) => StartTicker();
        Closed += (_, _) => _tickerTransform.BeginAnimation(TranslateTransform.XProperty, null);
    }

    private void BuildUi()
    {
        var root = new Grid { Margin = new Thickness(12) };
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(150) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var hero = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14),
            Background = new LinearGradientBrush(
                Color.FromRgb(24, 43, 64),
                Color.FromRgb(37, 83, 105),
                0)
        };
        var heroGrid = new Grid();
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });
        heroGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var logo = new Image
        {
            Width = 72,
            Height = 72,
            Stretch = Stretch.Uniform,
            VerticalAlignment = VerticalAlignment.Center,
            Source = new BitmapImage(new Uri("pack://application:,,,/Resources/Ico/logo.png", UriKind.Absolute))
        };
        Grid.SetColumn(logo, 0);
        heroGrid.Children.Add(logo);
        var identity = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _productName.FontSize = 24;
        _productName.FontWeight = FontWeights.Bold;
        _productName.Foreground = Brushes.White;
        _tagline.FontSize = 13;
        _tagline.Foreground = new SolidColorBrush(Color.FromRgb(218, 231, 239));
        _tagline.Margin = new Thickness(0, 4, 0, 0);
        _description.FontSize = 12;
        _description.Foreground = new SolidColorBrush(Color.FromRgb(218, 231, 239));
        _description.TextWrapping = TextWrapping.Wrap;
        _description.Margin = new Thickness(0, 6, 0, 0);
        _version.FontSize = 11;
        _version.Foreground = new SolidColorBrush(Color.FromRgb(218, 231, 239));
        _version.Margin = new Thickness(0, 6, 0, 0);
        identity.Children.Add(_productName);
        identity.Children.Add(_tagline);
        identity.Children.Add(_description);
        identity.Children.Add(_version);
        Grid.SetColumn(identity, 1);
        heroGrid.Children.Add(identity);
        hero.Child = heroGrid;
        Grid.SetRow(hero, 0);
        root.Children.Add(hero);

        var content = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var productCard = CreateCard("About.Section.Product");
        var productPanel = (StackPanel)productCard.Child;
        AddFact(productPanel, "About.Publisher", _publisher);
        AddFact(productPanel, "About.SignatureStatus", _signatureStatus);
        AddFact(productPanel, "About.SignaturePublisher", _signaturePublisher);
        AddFact(productPanel, "About.Company", _company);
        AddFact(productPanel, "About.User", _user);
        AddFact(productPanel, "About.Database", _database);
        AddFact(productPanel, "About.Provider", _provider);
        AddFact(productPanel, "About.Copyright", _copyright);
        Grid.SetColumn(productCard, 0);
        Grid.SetRow(productCard, 0);
        content.Children.Add(productCard);

        var licenseCard = CreateCard("About.Section.License");
        var licensePanel = (StackPanel)licenseCard.Child;
        AddFact(licensePanel, "About.LicenseStatus", _licenseStatus);
        AddFact(licensePanel, "About.Edition", _edition);
        AddFact(licensePanel, "About.LicenseCustomer", _licenseCustomer);
        AddFact(licensePanel, "About.Expiry", _expiry);
        AddFact(licensePanel, "About.Modules", _modules);
        Grid.SetColumn(licenseCard, 1);
        Grid.SetRow(licenseCard, 0);
        content.Children.Add(licenseCard);

        var systemCard = CreateCard("About.Section.System");
        var systemPanel = (StackPanel)systemCard.Child;
        AddFact(systemPanel, "About.Runtime", _runtime);
        AddFact(systemPanel, "About.OS", _operatingSystem);
        AddFact(systemPanel, "About.Architecture", _architecture);
        Grid.SetColumn(systemCard, 0);
        Grid.SetRow(systemCard, 1);
        Grid.SetColumnSpan(systemCard, 2);
        content.Children.Add(systemCard);

        var scroll = new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        var footer = new StackPanel { Margin = new Thickness(0, 4, 0, 0) };
        _tickerViewport.Height = 32;
        _tickerViewport.CornerRadius = new CornerRadius(6);
        _tickerViewport.Padding = new Thickness(10, 0, 10, 0);
        _tickerViewport.ClipToBounds = true;
        _tickerViewport.Background = (Brush?)TryFindResource("SurfaceSecondaryBrush")
            ?? new SolidColorBrush(Color.FromRgb(232, 236, 241));
        _ticker.FontSize = 12;
        _ticker.FontWeight = FontWeights.Medium;
        _ticker.VerticalAlignment = VerticalAlignment.Center;
        _ticker.RenderTransform = _tickerTransform;
        _tickerViewport.Child = _ticker;
        footer.Children.Add(_tickerViewport);

        var actionRow = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 8, 0, 0) };
        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = FlowDirection == System.Windows.FlowDirection.RightToLeft
                ? HorizontalAlignment.Left
                : HorizontalAlignment.Right
        };
        StyleAction(_copyButton, "About.CopySystemInfo");
        StyleAction(_closeButton, "Common.Close");
        _copyButton.Click += CopySystemInfo;
        _closeButton.Click += (_, _) => Close();
        actions.Children.Add(_copyButton);
        actions.Children.Add(_closeButton);
        actionRow.Children.Add(actions);
        footer.Children.Add(actionRow);
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        Content = root;
        ApplyLocalizedText();
    }

    private Border CreateCard(string titleKey)
    {
        var content = new StackPanel();
        var heading = new TextBlock
        {
            Tag = titleKey,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        };
        heading.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        content.Children.Add(heading);
        return new Border
        {
            Margin = new Thickness(0, 0, 8, 10),
            Padding = new Thickness(14),
            CornerRadius = new CornerRadius(8),
            Background = (Brush?)TryFindResource("SurfaceSecondaryBrush")
                ?? new SolidColorBrush(Color.FromRgb(242, 244, 247)),
            BorderBrush = (Brush?)TryFindResource("BorderBrush")
                ?? new SolidColorBrush(Color.FromRgb(220, 224, 229)),
            BorderThickness = new Thickness(1),
            Child = content
        };
    }

    private static void AddFact(Panel panel, string key, TextBlock value)
    {
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var label = new TextBlock
        {
            Tag = key,
            VerticalAlignment = VerticalAlignment.Top,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 8, 0)
        };
        label.SetResourceReference(TextBlock.ForegroundProperty, "SecondaryBrush");
        value.TextWrapping = TextWrapping.Wrap;
        value.VerticalAlignment = VerticalAlignment.Top;
        value.FontWeight = FontWeights.Medium;
        Grid.SetColumn(value, 1);
        row.Children.Add(label);
        row.Children.Add(value);
        panel.Children.Add(row);
    }

    private static void StyleAction(Button button, string key)
    {
        button.Tag = key;
        button.Content = T(key);
        button.MinWidth = 104;
        button.Margin = new Thickness(6, 0, 0, 0);
        button.Padding = new Thickness(12, 6, 12, 6);
    }

    private void LoadInformation()
    {
        var assembly = Assembly.GetEntryAssembly() ?? typeof(AboutWin).Assembly;
        var product = assembly.GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "ShouTech ERP";
        var copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? string.Empty;
        var publisher = assembly.GetCustomAttribute<AssemblyCompanyAttribute>()?.Company ?? "ShouTech Software";
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
                      ?? assembly.GetName().Version?.ToString()
                      ?? "-";
        var company = AppState.CurrentCompanyDisplayName;
        var user = AppState.CurrentUser?.FullName;
        var db = AppState.CurrentDatabaseName;
        var provider = ShellContext.ActiveDatabaseProvider.ToString();
        var entitlement = AppHost.Entitlements?.Current;

        _productValue = product;
        _versionValue = version;
        _publisherValue = publisher;
        _publisher.Text = _publisherValue;
        _signatureCheckComplete = false;
        _signatureTrusted = false;
        _signatureStatusCode = 0;
        _signaturePublisherName = string.Empty;
        ApplySignatureStatusText();
        _productName.Text = _productValue;
        _tagline.Text = T("Shell.Tagline");
        _description.Text = T("About.ProductDescription");
        _version.Text = $"{T("About.Version")}: {_versionValue}";
        _version.FlowDirection = FlowDirection.LeftToRight;
        _version.TextAlignment = TextAlignment.Left;
        _productName.FlowDirection = FlowDirection.LeftToRight;
        _copyright.Text = string.IsNullOrWhiteSpace(copyright) ? "-" : copyright;
        _company.Text = string.IsNullOrWhiteSpace(company) ? "-" : company;
        _user.Text = string.IsNullOrWhiteSpace(user) ? "-" : user;
        _database.Text = string.IsNullOrWhiteSpace(db) ? "-" : db;
        _provider.Text = string.IsNullOrWhiteSpace(provider) ? "-" : provider;
        _licenseStatus.Text = entitlement is null
            ? T("About.Unavailable")
            : T($"About.LicenseStatus.{entitlement.Status}");
        _edition.Text = string.IsNullOrWhiteSpace(entitlement?.Edition) ? "-" : entitlement.Edition;
        _licenseCustomer.Text = string.IsNullOrWhiteSpace(entitlement?.CustomerName) ? "-" : entitlement.CustomerName;
        _expiry.Text = entitlement?.ExpiresAt?.ToString("d", System.Globalization.CultureInfo.CurrentCulture) ?? T("About.NoExpiry");
        _modules.Text = entitlement?.Modules is { Count: > 0 } modules
            ? string.Join(", ", modules.OrderBy(x => x, StringComparer.Ordinal).Select(x => T($"License.Module.{x}")))
            : "-";
        _runtime.Text = RuntimeInformation.FrameworkDescription;
        _operatingSystem.Text = RuntimeInformation.OSDescription;
        _architecture.Text = RuntimeInformation.ProcessArchitecture.ToString();
        foreach (var value in new[] { _database, _provider, _modules, _runtime, _operatingSystem, _architecture, _signaturePublisher })
        {
            value.FlowDirection = FlowDirection.LeftToRight;
            value.TextAlignment = TextAlignment.Left;
        }
        _copyButton.ToolTip = T("About.ReadOnlySnapshot");

        RefreshDiagnosticText();
        _ = LoadSignatureTrustAsync();
    }

    private async System.Threading.Tasks.Task LoadSignatureTrustAsync()
    {
        try
        {
            var result = await System.Threading.Tasks.Task.Run(ExecutableSignatureVerifier.VerifyCurrentInstallation);
            await Dispatcher.InvokeAsync(() =>
            {
                _signatureCheckComplete = true;
                _signatureTrusted = result.IsTrusted;
                _signatureStatusCode = result.StatusCode;
                _signaturePublisherName = result.PublisherName;
                ApplySignatureStatusText();
                RefreshDiagnosticText();
            });
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AboutWin.SignatureCheck");
            await Dispatcher.InvokeAsync(() =>
            {
                _signatureCheckComplete = true;
                _signatureTrusted = false;
                _signatureStatusCode = unchecked((int)0x80004005);
                _signaturePublisherName = string.Empty;
                ApplySignatureStatusText();
                RefreshDiagnosticText();
            });
        }
    }

    private void ApplySignatureStatusText()
    {
        _signatureStatus.Text = !_signatureCheckComplete
            ? T("About.Signature.Checking")
            : _signatureTrusted
                ? T("About.Signature.Trusted")
                : T("About.Signature.NotTrusted");
        _signaturePublisher.Text = _signatureTrusted && !string.IsNullOrWhiteSpace(_signaturePublisherName)
            ? _signaturePublisherName
            : T("About.Signature.Unavailable");
        _signatureStatus.ToolTip = !_signatureCheckComplete
            ? null
            : _signatureTrusted
                ? T("About.Signature.TrustedHint")
                : T("About.Signature.NotTrustedHint").Replace("{0}",
                    _signatureStatusCode.ToString(System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal);
    }

    private void RefreshDiagnosticText()
    {
        _diagnosticText = string.Join(Environment.NewLine,
            $"{T("About.Product")}: {_productValue}",
            $"{T("About.Version")}: {_versionValue}",
            $"{T("About.Publisher")}: {_publisher.Text}",
            $"{T("About.SignatureStatus")}: {_signatureStatus.Text}",
            $"{T("About.SignaturePublisher")}: {_signaturePublisher.Text}",
            $"{T("About.Company")}: {_company.Text}",
            $"{T("About.User")}: {_user.Text}",
            $"{T("About.Database")}: {_database.Text}",
            $"{T("About.Provider")}: {_provider.Text}",
            $"{T("About.LicenseStatus")}: {_licenseStatus.Text}",
            $"{T("About.Edition")}: {_edition.Text}",
            $"{T("About.LicenseCustomer")}: {_licenseCustomer.Text}",
            $"{T("About.Expiry")}: {_expiry.Text}",
            $"{T("About.Modules")}: {_modules.Text}",
            $"{T("About.Runtime")}: {_runtime.Text}",
            $"{T("About.OS")}: {_operatingSystem.Text}",
            $"{T("About.Architecture")}: {_architecture.Text}");
    }

    private void CopySystemInfo(object? sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetText(_diagnosticText);
            _copyButton.ToolTip = T("About.Copied");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "AboutWin.CopySystemInfo");
            _copyButton.ToolTip = T("About.CopyFailed");
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Help.About");
        _productName.Text = _productValue;
        _description.Text = T("About.ProductDescription");
        _ticker.Text = T("About.Ticker") + "     •     " + T("About.Ticker") + "     •     ";
        _ticker.FlowDirection = FlowDirection;
        _ticker.TextAlignment = FlowDirection == System.Windows.FlowDirection.RightToLeft
            ? TextAlignment.Right
            : TextAlignment.Left;
        _version.Text = $"{T("About.Version")}: {_versionValue}";
        foreach (var heading in FindVisualChildren<TextBlock>(this))
            if (heading.Tag is string key && key.StartsWith("About.Section.", StringComparison.Ordinal))
                heading.Text = T(key);
        foreach (var label in FindVisualChildren<TextBlock>(this))
            if (label.Tag is string key && !key.StartsWith("About.Section.", StringComparison.Ordinal))
                label.Text = T(key);
        _copyButton.Content = T("About.CopySystemInfo");
        _closeButton.Content = T("Common.Close");
        _tagline.Text = T("Shell.Tagline");
        ApplySignatureStatusText();
        RefreshDiagnosticText();
        if (_tickerStarted)
            StartTicker();
    }

    private void StartTicker()
    {
        if (!IsLoaded || _tickerViewport.ActualWidth <= 0 || string.IsNullOrWhiteSpace(_ticker.Text))
            return;

        _ticker.FlowDirection = FlowDirection;
        _ticker.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var contentWidth = Math.Max(1, _ticker.DesiredSize.Width);
        _ticker.Width = contentWidth;
        var halfWidth = contentWidth / 2d;
        var viewportWidth = _tickerViewport.ActualWidth - _tickerViewport.Padding.Left - _tickerViewport.Padding.Right;
        if (halfWidth <= 0 || viewportWidth <= 0)
            return;

        var rtl = FlowDirection == System.Windows.FlowDirection.RightToLeft;
        var from = 0d;
        var to = rtl ? halfWidth : -halfWidth;
        var seconds = Math.Max(14, halfWidth / 38d);
        _tickerTransform.BeginAnimation(TranslateTransform.XProperty, null);
        _tickerTransform.X = from;
        var animation = new DoubleAnimation(from, to, TimeSpan.FromSeconds(seconds))
        {
            RepeatBehavior = RepeatBehavior.Forever,
            FillBehavior = FillBehavior.Stop
        };
        _tickerTransform.BeginAnimation(TranslateTransform.XProperty, animation);
        _tickerStarted = true;
    }

    private static System.Collections.Generic.IEnumerable<TControl> FindVisualChildren<TControl>(DependencyObject parent)
        where TControl : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is TControl typed)
                yield return typed;
            foreach (var descendant in FindVisualChildren<TControl>(child))
                yield return descendant;
        }
    }
}
