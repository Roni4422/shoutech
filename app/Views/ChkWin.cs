using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// Plain result window for the application self-check: one row
/// per checked component (app files, log files, company data,
/// database integrity, backups, operations) with its verdict.
/// Read-only — it reports and never repairs.
/// </summary>
public sealed class ChkWin : BaseWin
{
    private readonly SelfChk.Report _report;
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _closeButton = new();
    private readonly List<(SelfChk.Item Item, TextBlock Label, TextBlock State, TextBlock Message)> _rows = new();

    protected override bool PersistGeometry => false;

    public ChkWin(SelfChk.Report report)
    {
        _report = report;
        Width = 640;
        Height = 520;
        MinWidth = 480;
        MinHeight = 360;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(16) };

        F2Ui.StyleButton(_closeButton, "Common.Close");
        _closeButton.Click += (_, _) => Close();
        var commands = F2Ui.BottomBar(_closeButton);
        DockPanel.SetDock(commands, Dock.Bottom);
        root.Children.Add(commands);

        _summary.Margin = new Thickness(0, 0, 0, 10);
        _summary.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(_summary, Dock.Top);
        root.Children.Add(_summary);

        var rows = new StackPanel { Orientation = Orientation.Vertical };
        foreach (var item in _report.Items)
        {
            var label = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
            var state = new TextBlock { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap };

            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(label, 0);
            Grid.SetColumn(state, 1);
            Grid.SetColumn(message, 2);
            row.Children.Add(label);
            row.Children.Add(state);
            row.Children.Add(message);
            rows.Children.Add(row);
            _rows.Add((item, label, state, message));
        }

        root.Children.Add(new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = rows
        });

        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("ToolsWin.SelfCheckTitle");
        _summary.Text = T(_report.HasFailures
            ? "ToolsWin.SelfCheckSummaryProblems"
            : _report.HasWarnings
                ? "ToolsWin.SelfCheckSummaryWarnings"
                : "ToolsWin.SelfCheckSummaryOk");
        foreach (var (item, label, state, message) in _rows)
        {
            label.Text = T(item.LabelKey);
            state.Text = T(item.Status switch
            {
                SelfChk.Status.Pass => "ToolsWin.SelfCheckStatusPass",
                SelfChk.Status.Warn => "ToolsWin.SelfCheckStatusWarn",
                SelfChk.Status.Fail => "ToolsWin.SelfCheckStatusFail",
                _ => "ToolsWin.SelfCheckStatusInfo"
            });
            message.Text = Tf(item.MessageKey, item.Args);
        }
        F2Ui.ApplyTexts(new List<(TextBlock Label, string Key)>(),
            new List<(DataGridColumn, string)>(), new[] { _closeButton }, T);
    }
}
