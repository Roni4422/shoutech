using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Central dialog service. Every confirmation and notice that goes
/// through here gets the same Windows 11 shape, live shell context
/// (language direction, theme, accent), bottom action buttons, and a
/// safe default: destructive actions are never the Enter/Esc default,
/// so an accidental keypress cannot delete or purge anything.
/// </summary>
public static class DlgSvc
{
    public enum Kind { Info, Warning, Error, Question, Destructive }
    public enum Choice { Yes, No, Cancel }

    public static void Info(Window? owner, string message, string? title = null)
        => Show(owner, message, title ?? T("Common.Info", "Information"), Kind.Info,
            new[] { ("Common.OK", "OK", Choice.Yes, true) });

    public static void Warning(Window? owner, string message, string? title = null)
        => Show(owner, message, title ?? T("Common.Warning", "Warning"), Kind.Warning,
            new[] { ("Common.OK", "OK", Choice.Yes, true) });

    public static void Error(Window? owner, string message, string? title = null)
        => Show(owner, message, title ?? T("Common.Error", "Error"), Kind.Error,
            new[] { ("Common.OK", "OK", Choice.Yes, true) });

    /// <summary>Notice whose severity arrives as a MessageBoxImage
    /// (computed icons); still the central shape/theme/direction.</summary>
    public static void ShowImage(Window? owner, string message, string? title, MessageBoxImage image)
    {
        if (image == MessageBoxImage.Error) Error(owner, message, title);
        else if (image == MessageBoxImage.Warning) Warning(owner, message, title);
        else Info(owner, message, title);
    }

    /// <summary>Non-destructive yes/no question; Yes is the default.</summary>
    public static bool Confirm(Window? owner, string message, string? title = null)
        => Show(owner, message, title ?? T("Common.Confirm", "Confirm"), Kind.Question,
            new[]
            {
                ("Common.Yes", "Yes", Choice.Yes, true),
                ("Common.No", "No", Choice.No, false)
            }) == Choice.Yes;

    /// <summary>Destructive confirmation. The safe button (Cancel) is
    /// focused and is the Esc/close result; the destructive verb is
    /// explicit instead of a bare Yes.</summary>
    public static bool ConfirmDestructive(
        Window? owner, string message, string? title = null,
        string confirmKey = "Common.Delete", string confirmFallback = "Delete")
        => Show(owner, message, title ?? T("Common.Confirm", "Confirm"), Kind.Destructive,
            new[]
            {
                (confirmKey, confirmFallback, Choice.Yes, false),
                ("Common.Cancel", "Cancel", Choice.Cancel, true)
            }) == Choice.Yes;

    /// <summary>Small OK/Cancel question (owner 2026-12-18, item
    /// renumbering per parent class: «هل تريد إعادة ترقيم المادة وفق
    /// الصنف الأب» with OK/Cancel only). OK is the Enter default;
    /// Cancel/Esc keeps the current state unchanged.</summary>
    public static bool ConfirmOkCancel(Window? owner, string message, string? title = null)
        => Show(owner, message, title ?? T("Common.Confirm", "Confirm"), Kind.Question,
            new[]
            {
                ("Common.OK", "OK", Choice.Yes, true),
                ("Common.Cancel", "Cancel", Choice.Cancel, false)
            }) == Choice.Yes;

    /// <summary>Warning confirmation for an override/continue action.
    /// Cancel is the safe default; the verb is Continue, not Delete.</summary>
    public static bool ConfirmWarning(Window? owner, string message, string? title = null)
        => Show(owner, message, title ?? T("Common.Warning", "Warning"), Kind.Warning,
            new[]
            {
                ("Common.Continue", "Continue", Choice.Yes, false),
                ("Common.Cancel", "Cancel", Choice.Cancel, true)
            }) == Choice.Yes;

    public static Choice AskYesNoCancel(
        Window? owner, string message, string? title = null, bool destructive = false)
        => Show(owner, message, title ?? T("Common.Confirm", "Confirm"),
            destructive ? Kind.Destructive : Kind.Question,
            new[]
            {
                ("Common.Yes", "Yes", Choice.Yes, !destructive),
                ("Common.No", "No", Choice.No, false),
                ("Common.Cancel", "Cancel", Choice.Cancel, destructive)
            });

    /// <summary>Single-field text prompt (mandatory-reason inputs
    /// such as fiscal-year reopen). Returns the trimmed text, or
    /// null when cancelled. Follows the owner direction/theme like
    /// every central dialog; OK is the Enter default, Esc cancels.</summary>
    public static string? PromptText(Window? owner, string title, string label)
    {
        var box = new TextBox { Margin = new Thickness(0, 0, 0, 8), MinWidth = 320 };
        var resolvedOwner = ResolveOwner(owner);
        var window = new Window
        {
            Title = title,
            Owner = resolvedOwner,
            // Man 2026-12-30: centred on the screen, not on the owner.
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            SizeToContent = SizeToContent.WidthAndHeight,
            FlowDirection = resolvedOwner?.FlowDirection ?? FlowDirection.LeftToRight
        };
        AutomationProperties.SetName(window, title);
        window.SetResourceReference(Control.BackgroundProperty, "DialogSurfaceBrush");
        window.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        var panel = new StackPanel { Margin = new Thickness(8) };
        panel.Children.Add(new TextBlock { Text = FldLbl.WithColon(label, ShellContext.LanguageCode), Margin = new Thickness(0, 0, 0, FldLbl.FormRowGap), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        Views.FlowAlign.End(buttons);
        var ok = new Button { Content = T("Common.OK", "OK"), MinWidth = 84, Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = T("Common.Cancel", "Cancel"), MinWidth = 84, IsCancel = true };
        ok.Click += (_, _) => window.DialogResult = true;
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        window.Content = panel;
        window.Loaded += (_, _) => { window.Activate(); box.Focus(); };
        return window.ShowDialog() == true ? box.Text.Trim() : null;
    }

    /// <summary>Owner for a modal dialog: the caller's window when
    /// visible, otherwise the active visible window. An ownerless
    /// ShowDialog disables every other window yet can land BEHIND
    /// the window that opened it (Man 2026-12-31: company-created
    /// message behind the wizard, wizard frozen and unclosable).
    /// An owned window can never be covered by its owner, so every
    /// central dialog resolves a real owner here.</summary>
    private static Window? ResolveOwner(Window? owner)
    {
        if (owner is { IsVisible: true })
            return owner;
        var app = System.Windows.Application.Current;
        if (app is null)
            return null;
        Window? fallback = null;
        foreach (Window window in app.Windows)
        {
            if (!window.IsVisible)
                continue;
            if (window.IsActive)
                return window;
            fallback ??= window;
        }
        return app.MainWindow is { IsVisible: true }
            ? app.MainWindow
            : fallback;
    }

    private static string T(string key, string fallback)
    {
        try
        {
            var value = AppHost.Localization.GetString(key);
            return string.IsNullOrWhiteSpace(value) || value == key ? fallback : value;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DlgSvc.T");
            return fallback;
        }
    }

    private static Choice Show(
        Window? owner, string message, string title, Kind kind,
        (string Key, string Fallback, Choice Result, bool IsDefault)[] buttons)
    {
        var result = buttons[^1].Result;
        try
        {
            var resolvedOwner = ResolveOwner(owner);
            var window = new Window
            {
                Title = title,
                Owner = resolvedOwner,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                SizeToContent = SizeToContent.WidthAndHeight,
                MinWidth = 360,
                MaxWidth = 600,
                // Dialog follows the owner's language direction
                // (RTL Arabic mirrors buttons/glyph like Win11).
                FlowDirection = resolvedOwner?.FlowDirection ?? FlowDirection.LeftToRight
            };
            AutomationProperties.SetName(window, title);
            window.SetResourceReference(Control.BackgroundProperty, "DialogSurfaceBrush");
            window.SetResourceReference(Control.ForegroundProperty, "TextBrush");

            var root = new DockPanel { Margin = new Thickness(16) };
            var buttonBar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 16, 0, 0)
            };
            Views.FlowAlign.End(buttonBar);
            DockPanel.SetDock(buttonBar, Dock.Bottom);
            root.Children.Add(buttonBar);

            Button? defaultButton = null;
            foreach (var (key, fallback, choice, isDefault) in buttons)
            {
                var button = new Button
                {
                    Content = T(key, fallback),
                    MinWidth = 88,
                    MinHeight = VisuId.ControlHeight,
                    Margin = new Thickness(8, 0, 0, 0),
                    IsDefault = isDefault,
                    IsCancel = choice == Choice.Cancel ||
                               (buttons.Length == 2 && !isDefault && kind == Kind.Question)
                };
                if (kind == Kind.Destructive && choice == Choice.Yes)
                    button.SetResourceReference(Control.BackgroundProperty, "ErrorBrush");
                button.Click += (_, _) =>
                {
                    result = choice;
                    window.DialogResult = choice == Choice.Yes;
                };
                AutomationProperties.SetName(button, T(key, fallback));
                buttonBar.Children.Add(button);
                if (isDefault) defaultButton = button;
            }

            var body = new Grid();
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var glyph = new TextBlock
            {
                Text = kind switch
                {
                    Kind.Error or Kind.Destructive => "\uE783",
                    Kind.Warning => "\uE7BA",
                    Kind.Question => "\uE9CE",
                    _ => "\uE946"
                },
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 28,
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            glyph.SetResourceReference(TextBlock.ForegroundProperty, kind switch
            {
                Kind.Error or Kind.Destructive => "ErrorBrush",
                Kind.Warning => "WarningBrush",
                _ => "AccentPrimary"
            });
            // Decorative glyph: hidden from UI Automation so screen
            // readers announce the message, not a private-use char.
            glyph.Focusable = false;
            AutomationProperties.SetName(glyph, string.Empty);
            body.Children.Add(glyph);
            var text = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                MaxWidth = 470,
                VerticalAlignment = VerticalAlignment.Center
            };
            text.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
            AutomationProperties.SetName(text, message);
            AutomationProperties.SetLiveSetting(text, AutomationLiveSetting.Assertive);
            Grid.SetColumn(text, 1);
            body.Children.Add(text);
            root.Children.Add(body);
            window.Content = root;

            VisuId.ApplyWindow(window);
            window.Loaded += (_, _) => { window.Activate(); defaultButton?.Focus(); };
            window.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == Key.Escape)
                {
                    result = buttons[^1].Result;
                    window.DialogResult = false;
                    e.Handled = true;
                }
            };
            window.ShowDialog();
            return result;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "DlgSvc.Show");
            // Fail safe: a dialog that cannot open never approves a
            // destructive or affirmative action.
            return buttons[^1].Result;
        }
    }
}
