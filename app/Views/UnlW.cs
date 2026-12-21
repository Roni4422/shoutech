using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Localization;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// The unlicensed startup message: the gate supplies the ACTUAL
/// failure reason (expired/tampered/mismatched/no license — no
/// generic dongle claim). Buttons: Contact us first (license
/// window: activation request / license import), Trial second
/// when a trial can still start, and Open read-only when an
/// existing company can be viewed/exported/backed up without
/// create/edit/post. Plain single-surface window, central
/// styling, full RTL mirroring.
/// </summary>
public sealed class UnlicensedWin : BaseWin
{
    public enum GateChoice
    {
        None,
        ContactUs,
        ContinueTrial,
        OpenReadOnly
    }

    public GateChoice Choice { get; private set; } = GateChoice.None;

    public UnlicensedWin(bool trialExpired)
        : this(
            trialExpired
                ? Loc.Get("License.TrialExpiredMessage", "The trial has ended (15 days or 100 journal vouchers). Your data is preserved. Contact us to activate the program.")
                : Loc.Get("License.UnlicensedMessage", "No usable license was found for this installation. It will run a trial of 15 days or 100 journal vouchers."),
            canStartTrial: !trialExpired,
            canOpenReadOnly: trialExpired)
    {
    }

    public UnlicensedWin(string message, bool canStartTrial, bool canOpenReadOnly) : base(false)
    {
        Width = 480;
        Height = 260;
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

        if (canStartTrial)
        {
            var trialButton = new Button
            {
                Content = Loc.Get("License.TrialButton", "Trial"),
                MinWidth = 110,
                Margin = new Thickness(0, 0, 8, 0)
            };
            trialButton.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            trialButton.Click += (_, _) =>
            {
                Choice = GateChoice.ContinueTrial;
                DialogResult = true;
            };
            buttons.Children.Add(trialButton);
        }

        if (canOpenReadOnly)
        {
            var readOnlyButton = new Button
            {
                Content = Loc.Get("License.OpenReadOnly", "Open read-only"),
                MinWidth = 110,
                Margin = new Thickness(0, 0, 8, 0)
            };
            readOnlyButton.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
            readOnlyButton.Click += (_, _) =>
            {
                Choice = GateChoice.OpenReadOnly;
                DialogResult = true;
            };
            buttons.Children.Add(readOnlyButton);
        }

        var closeButton = new Button
        {
            Content = Loc.Get("Buttons.Cancel", "Cancel"),
            MinWidth = 110,
            IsCancel = true
        };
        closeButton.SetResourceReference(StyleProperty, "SecondaryButtonStyle");
        buttons.Children.Add(closeButton);

        root.Children.Add(buttons);

        var messageBlock = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 13
        };
        root.Children.Add(messageBlock);

        Content = root;
        VisuId.ApplyWindow(this);
        LangDirSv.ApplyToWindow(this, App.CurrentLanguageCode);
    }
}
