using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;

namespace ShouTech.App.Views;

/// <summary>
/// About window (Stage 11 owner rule): treated like the startup
/// windows — native Windows caption with the close button only, no
/// minimize/maximize, title on the opposite side, buttons following
/// the language direction. Enforced centrally in
/// VisuId.ApplyNativeCaption (AbtWin is in the close-only list).
/// </summary>
public sealed class AbtWin : BaseWin
{
    private readonly TextBlock _name = new();
    private readonly TextBlock _subtitle = new();
    private readonly TextBlock _version = new();
    private readonly Button _closeButton = new();

    public AbtWin()
    {
        Width = 420;
        Height = 240;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        BuildUi();
        ApplyLocalizedText();
    }

    protected override bool PersistGeometry => false;

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };

        _closeButton.MinWidth = 84;
        _closeButton.Height = 28;
        _closeButton.IsDefault = true;
        _closeButton.IsCancel = true;
        _closeButton.Click += (_, _) => Close();
        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.SetAlignEnd(bar, true);
        bar.Children.Add(_closeButton);
        DockPanel.SetDock(bar, Dock.Bottom);
        root.Children.Add(bar);

        var body = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        _name.FontSize = 20;
        _name.FontWeight = FontWeights.SemiBold;
        _name.TextAlignment = TextAlignment.Center;
        _subtitle.TextAlignment = TextAlignment.Center;
        _subtitle.Margin = new Thickness(0, 4, 0, 0);
        _version.TextAlignment = TextAlignment.Center;
        _version.Margin = new Thickness(0, 8, 0, 0);
        body.Children.Add(_name);
        body.Children.Add(_subtitle);
        body.Children.Add(_version);
        root.Children.Add(body);

        Content = root;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Help.About");
        _name.Text = T("Application.Title");
        _subtitle.Text = T("Application.Subtitle");
        var version = typeof(AbtWin).Assembly.GetName().Version?.ToString() ?? string.Empty;
        _version.Text = $"{T("Application.Version")} {version}".Trim();
        _closeButton.Content = T("Common.Close");
        AutomationProperties.SetName(_closeButton, T("Common.Close"));
    }
}
