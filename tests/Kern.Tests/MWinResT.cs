using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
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
        var stage = "thread startup";
        var thread = new Thread(() =>
        {
            try
            {
                stage = "application initialization";
                if (Application.Current == null)
                    _ = new Application();

                stage = "visual identity dictionary load";
                var visuId = LoadDictionary("Themes/VisuId.xaml");
                stage = "ribbon dictionary load";
                var ribbon = LoadDictionary("Themes/ShRibn.xaml");
                Application.Current!.Resources.MergedDictionaries.Add(visuId);
                Application.Current.Resources.MergedDictionaries.Add(ribbon);

                stage = "report filter combo box template";
                var combo = new ComboBox
                {
                    Style = Assert.IsType<Style>(visuId["VisuComboBoxStyle"]),
                    IsEditable = true
                };
                Assert.True(combo.ApplyTemplate());
                var comboToggle = Assert.IsAssignableFrom<FrameworkElement>(
                    combo.Template.FindName("ToggleButton", combo));
                var editableText = Assert.IsType<TextBox>(
                    combo.Template.FindName("PART_EditableTextBox", combo));
                Assert.Equal(2, Grid.GetColumnSpan(comboToggle));
                Assert.Equal(26d, editableText.Margin.Right);

                stage = "ribbon header style lookup";
                var style = Assert.IsType<Style>(ribbon["RibbonTabHeaderStyle"]);
                var header = new RibbonTabHeader
                {
                    Style = style,
                    Content = "Menu"
                };
                stage = "ribbon header template application";
                Assert.True(header.ApplyTemplate());
                header.Measure(new Size(200, 40));
                header.Arrange(new Rect(0, 0, 200, 40));

                stage = "ribbon header template metrics";
                var border = Assert.IsType<Border>(
                    header.Template.FindName("PART_OuterBorder", header));
                // Owner metric: 4px padding each side keeps the
                // menu text-to-text gap at 8px (maximum 9px).
                Assert.Equal(4d, border.Padding.Left);
                Assert.Equal(4d, border.Padding.Right);

                // Opened ribbon menu must not cover the clock:
                // only the clock shifts below it; daily
                // information and the clock side do not move.
                stage = "dashboard construction and named elements";
                var dashboard = new DashVw();
                var clock = Assert.IsType<StackPanel>(dashboard.FindName("ClockPanel"));
                var facts = Assert.IsType<StackPanel>(dashboard.FindName("FactsPanel"));
                var clockSide = clock.HorizontalAlignment;
                var factsSide = facts.HorizontalAlignment;
                stage = "dashboard ribbon dropdown offset";
                dashboard.SetRibbonDropDownOffset(80);
                var transform = Assert.IsType<TranslateTransform>(clock.RenderTransform);
                Assert.Equal(80d, transform.Y);
                Assert.True(facts.RenderTransform?.Value.IsIdentity == true);
                Assert.Equal(clockSide, clock.HorizontalAlignment);
                Assert.Equal(factsSide, facts.HorizontalAlignment);
                stage = "dashboard ribbon dropdown reset";
                dashboard.SetRibbonDropDownOffset(0);
                Assert.True(clock.RenderTransform == null || clock.RenderTransform.Value.IsIdentity);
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
                "Startup/main-window resource load failed during " + stage + ": " + failure,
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
