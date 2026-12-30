using System;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// In-program license agreement viewer (owner directive
/// 2026-12-10): shows the same shipped EULA.txt the installer
/// license page shows, Arabic half first in an Arabic UI. The
/// Agree button stays disabled until the reader scrolls to the
/// bottom of the agreement (or the whole text fits without
/// scrolling); once reached it latches enabled. Agreeing records
/// the SHA-256 of the exact text plus the time in user preferences
/// and a security-audit event — an acknowledgement record, not a
/// new license grant. A missing file keeps Agree disabled and
/// shows the localized repair message instead of placeholder text.
/// </summary>
public sealed class EulaWin : BaseWin
{
    private readonly RichTextBox _reader = new();
    private readonly TextBlock _hint = new();
    private readonly Button _agreeButton = new();
    private readonly Button _closeButton = new();
    private ScrollViewer? _scroller;
    private string _text = string.Empty;
    private bool _loaded;
    private bool _reachedBottom;

    public EulaWin()
    {
        Width = 780;
        Height = 640;
        MinWidth = 480;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        LoadText();
        BuildUi();
        ApplyLocalizedText();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => UpdateGate();
    }

    protected override bool PersistGeometry => false;

    /// <summary>True after the user scrolled to the bottom and agreed.</summary>
    public bool Accepted { get; private set; }

    private void LoadText()
    {
        try
        {
            var path = EulaGate.ResolveEulaPath(AppContext.BaseDirectory);
            if (path is null)
                return;
            _text = File.ReadAllText(path);
            _loaded = _text.Trim().Length > 0;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "EulaWin.Load");
            _text = string.Empty;
            _loaded = false;
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(16, 14, 16, 14) };

        // Bottom action bar: hint at the start side, Agree and Close
        // at the end side. The grid mirrors with the window direction.
        var bar = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _hint.VerticalAlignment = VerticalAlignment.Center;
        _hint.TextWrapping = TextWrapping.Wrap;
        _hint.Margin = new Thickness(0, 0, 12, 0);
        _hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        Grid.SetColumn(_hint, 0);
        bar.Children.Add(_hint);
        _agreeButton.MinWidth = 120;
        _agreeButton.Height = 30;
        _agreeButton.IsEnabled = false;
        _agreeButton.Click += OnAgreeClicked;
        Grid.SetColumn(_agreeButton, 1);
        bar.Children.Add(_agreeButton);
        _closeButton.MinWidth = 96;
        _closeButton.Height = 30;
        _closeButton.Margin = new Thickness(8, 0, 0, 0);
        _closeButton.IsCancel = true;
        _closeButton.Click += (_, _) => Close();
        Grid.SetColumn(_closeButton, 2);
        bar.Children.Add(_closeButton);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);

        _reader.IsReadOnly = true;
        _reader.IsDocumentEnabled = false;
        _reader.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _reader.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
        _reader.FontSize = 12;
        _reader.PreviewKeyDown += OnReaderPreviewKeyDown;
        root.Children.Add(_reader);

        Content = root;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("About.Eula");
        _hint.Text = T("About.EulaScrollHint");
        _agreeButton.Content = T("About.EulaAgree");
        AutomationProperties.SetName(_agreeButton, T("About.EulaAgree"));
        AutomationProperties.SetHelpText(_agreeButton, T("About.EulaScrollHint"));
        _closeButton.Content = T("Common.Close");
        AutomationProperties.SetName(_closeButton, T("Common.Close"));
        AutomationProperties.SetName(_reader, T("About.Eula"));
        AutomationProperties.SetHelpText(_reader, T("About.EulaScrollHint"));

        var arabic = string.Equals(
            LangDirSv.GetEffectiveLanguageCode(), "ar", StringComparison.OrdinalIgnoreCase);
        var shown = _loaded
            ? EulaGate.OrderForLanguage(_text, arabic)
            : T("About.EulaMissing");
        var paragraph = new Paragraph(new Run(shown))
        {
            TextAlignment = FlowDirection == FlowDirection.RightToLeft
                ? TextAlignment.Right
                : TextAlignment.Left
        };
        _reader.Document = new FlowDocument(paragraph)
        {
            PagePadding = new Thickness(14, 10, 14, 10),
            FlowDirection = FlowDirection
        };
        // A language switch re-renders the same agreement; the latch
        // stands, but a fresh render starts at the top.
        Dispatcher.BeginInvoke(UpdateGate);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        AttachScroller();
        _reader.Focus();
        Keyboard.Focus(_reader);
        UpdateGate();
    }

    private void AttachScroller()
    {
        if (_scroller is not null)
            return;
        _scroller = FindScrollViewer(_reader);
        if (_scroller is not null)
            _scroller.ScrollChanged += (_, _) => UpdateGate();
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer scroller)
                return scroller;
            var nested = FindScrollViewer(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }

    /// <summary>
    /// Enables Agree only after the bottom is reached. Latched:
    /// scrolling back up, resizing or switching language does not
    /// disable it again. A missing/unreadable agreement never
    /// enables Agree.
    /// </summary>
    private void UpdateGate()
    {
        if (!_loaded)
        {
            _agreeButton.IsEnabled = false;
            return;
        }
        if (!_reachedBottom)
        {
            AttachScroller();
            if (_scroller is not null &&
                EulaGate.IsAtBottom(
                    _scroller.VerticalOffset,
                    _scroller.ViewportHeight,
                    _scroller.ExtentHeight))
                _reachedBottom = true;
        }
        _agreeButton.IsEnabled = _reachedBottom;
    }

    private void OnReaderPreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Explicit keyboard route to the bottom/top for readers who
        // do not use a mouse or touch; PageUp/PageDown and arrows
        // keep their native caret/scroll behavior.
        if (_scroller is null)
            AttachScroller();
        if (_scroller is null)
            return;
        if (e.Key == Key.End)
        {
            _scroller.ScrollToEnd();
            e.Handled = true;
            UpdateGate();
        }
        else if (e.Key == Key.Home)
        {
            _scroller.ScrollToHome();
            e.Handled = true;
        }
    }

    private void OnAgreeClicked(object sender, RoutedEventArgs e)
    {
        // No bypass: a click that somehow arrives before the bottom
        // was reached records nothing.
        if (!_loaded || !_reachedBottom)
            return;
        try
        {
            var hash = EulaGate.TextHash(_text);
            var pref = UsrPref.Load();
            pref.EulaAcceptedHash = hash;
            pref.EulaAcceptedAtUtc = AppClock.UtcNow;
            pref.Save();
            SecurityAuditLog.Write(
                AppState.CurrentCompanyCode,
                AppState.CurrentUser?.Id,
                AppState.CurrentUser?.Username ?? Environment.UserName,
                SecurityAuditLog.EulaAccepted,
                $"sha256={hash}");
            Accepted = true;
            Close();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "EulaWin.Agree");
            DlgSvc.Warning(this, T("About.EulaMissing"), T("About.Eula"));
        }
    }
}
