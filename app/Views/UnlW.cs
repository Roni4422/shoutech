using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Localization;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// The unlicensed startup message (owner directive 2026-12-02,
/// confirmed 2026-12-08): after the splash, the program says it
/// found neither the dongle nor a license file and will run a
/// trial of 15 days or 100 journal vouchers, with two buttons —
/// Contact us first, Trial second. Contact us opens the license
/// window (activation request / license import, the vendor
/// contact path). An expired trial offers Contact us or Close
/// with the data preserved. Plain single-surface window, central
/// styling, full RTL mirroring.
/// </summary>
public sealed class UnlicensedWin : Window
{
    public enum GateChoice
    {
        None,
        ContactUs,
        ContinueTrial
    }

    public GateChoice Choice { get; private set; } = GateChoice.None;

    public UnlicensedWin(bool trialExpired)
    {
        Width = 440;
        Height = 220;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ResizeMode = ResizeMode.NoResize;
        Title = Loc.Get("License.UnlicensedTitle", "Program unlicensed");
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        SetResourceReference(ForegroundProperty, "TextBrush");
        SetResourceReference(FontFamilyProperty, "ApplicationFontFamily");

        var root = new DockPanel { Margin = new Thickness(16) };

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        DockPanel.SetDock(buttons, Dock.Bottom);

        var contactButton = new Button
        {
            Content = Loc.Get("License.ContactUs", "Contact us"),
            MinWidth = 110,
            Margin = new Thickness(0, 0, 8, 0),
            IsDefault = true
        };
        contactButton.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        contactButton.Click += (_, _) =>
        {
            Choice = GateChoice.ContactUs;
            DialogResult = true;
        };
        buttons.Children.Add(contactButton);

        if (trialExpired)
        {
            var closeButton = new Button
            {
                Content = Loc.Get("Buttons.Cancel", "Cancel"),
                MinWidth = 110,
                IsCancel = true
            };
            closeButton.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            buttons.Children.Add(closeButton);
        }
        else
        {
            var trialButton = new Button
            {
                Content = Loc.Get("License.TrialButton", "Trial"),
                MinWidth = 110
            };
            trialButton.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            trialButton.Click += (_, _) =>
            {
                Choice = GateChoice.ContinueTrial;
                DialogResult = true;
            };
            buttons.Children.Add(trialButton);
        }

        root.Children.Add(buttons);

        var message = new TextBlock
        {
            Text = trialExpired
                ? Loc.Get("License.TrialExpiredMessage", "The trial has ended (15 days or 100 journal vouchers). Your data is preserved. Contact us to activate the program.")
                : Loc.Get("License.UnlicensedMessage", "The program found neither the dongle nor a license file. It will run a trial of 15 days or 100 journal vouchers."),
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        root.Children.Add(message);

        Content = root;
        VisuId.ApplyWindow(this);
        LangDirSv.ApplyToWindow(this, App.CurrentLanguageCode);
    }
}
