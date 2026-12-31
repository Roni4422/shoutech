using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using ShouTech.App.Views.Modules;
using Xunit;

namespace Kern.Tests;

/// <summary>
/// Regression for the 2026-12-10 Windows crash after a successful
/// login: opening the main window threw
/// "Set property 'System.Windows.Setter.Value' threw an exception.
/// Line number '54' and line position '37'" because the ribbon
/// tab-header template used TemplateBinding inside trigger
/// setters, which WPF rejects when the resource dictionary loads.
/// This test actually loads the startup theme dictionaries from
/// the compiled application assembly and applies the header
/// template, so the same load path is exercised in CI.
/// Execution requires Windows (net10.0-windows test host).
/// </summary>
public sealed class MWinResT
{
    [Fact]
    public void Startup_theme_dictionaries_load_and_header_template_applies()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                if (Application.Current == null)
                    _ = new Application();

                var visuId = LoadDictionary("Themes/VisuId.xaml");
                var ribbon = LoadDictionary("Themes/ShRibn.xaml");
                Application.Current!.Resources.MergedDictionaries.Add(visuId);
                Application.Current.Resources.MergedDictionaries.Add(ribbon);

                var style = Assert.IsType<Style>(ribbon["RibbonTabHeaderStyle"]);
                var header = new RibbonTabHeader
                {
                    Style = style,
                    Content = "Menu"
                };
                Assert.True(header.ApplyTemplate());
                header.Measure(new Size(200, 40));
                header.Arrange(new Rect(0, 0, 200, 40));

                var border = Assert.IsType<Border>(
                    header.Template.FindName("PART_OuterBorder", header));
                // Owner metric: 4px padding each side keeps the
                // menu text-to-text gap at 8px (maximum 9px).
                Assert.Equal(4d, border.Padding.Left);
                Assert.Equal(4d, border.Padding.Right);

                // Owner 2026-12-31: the clock is fixed a little
                // below the expanded ribbon. Its offset exists
                // before any menu opens, a shorter menu or hiding
                // the menu never moves it up, and only a taller
                // measured menu may raise the clearance. Daily
                // information and the clock side never move.
                var dashboard = new DashVw();
                var clock = Assert.IsType<StackPanel>(dashboard.FindName("ClockPanel"));
                var facts = Assert.IsType<StackPanel>(dashboard.FindName("FactsPanel"));
                var clockSide = clock.HorizontalAlignment;
                var factsSide = facts.HorizontalAlignment;
                var initial = Assert.IsType<TranslateTransform>(clock.RenderTransform);
                Assert.Equal(DashVw.ClockRibbonClearance, initial.Y);
                Assert.True(initial.Y > 0);
                dashboard.EnsureClockBelowRibbon(80);
                Assert.Equal(DashVw.ClockRibbonClearance,
                    Assert.IsType<TranslateTransform>(clock.RenderTransform).Y);
                dashboard.EnsureClockBelowRibbon(120);
                Assert.Equal(120d,
                    Assert.IsType<TranslateTransform>(clock.RenderTransform).Y);
                // Hiding the ribbon menu reports no clearance;
                // the clock must stay exactly where it was.
                dashboard.EnsureClockBelowRibbon(0);
                Assert.Equal(120d,
                    Assert.IsType<TranslateTransform>(clock.RenderTransform).Y);
                // WPF coerces a null RenderTransform to Identity;
                // the daily-information panel must stay unshifted.
                Assert.True(facts.RenderTransform is null ||
                    facts.RenderTransform.Value.IsIdentity);
                Assert.Equal(clockSide, clock.HorizontalAlignment);
                Assert.Equal(factsSide, facts.HorizontalAlignment);
                // Owner photo 2026-12-31: no shell popup may stay
                // open above another program. The dashboard
                // settings popup must close on outside click /
                // app switch (StaysOpen false), like every other
                // popup in the shell; the ribbon drop-down itself
                // is closed by MWin on deactivation/Esc/command.
                var factsPopup = Assert.IsType<Popup>(
                    dashboard.FindName("FactsSettingsPopup"));
                Assert.False(factsPopup.StaysOpen);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)),
            "Resource load test timed out.");
        if (failure != null)
            throw new InvalidOperationException(
                "Startup/main-window resource load failed: " + failure.Message,
                failure);
    }

    private static ResourceDictionary LoadDictionary(string path)
    {
        return new ResourceDictionary
        {
            Source = new Uri(
                "pack://application:,,,/ShouTech.ERP;component/" + path,
                UriKind.Absolute)
        };
    }
}
