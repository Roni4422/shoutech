using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShouTech.App.Reporting;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Free local AI assistant window: natural-language question, computed
/// answer from current-company data, interactive bar dashboard with
/// drill-down values, and Approve/Reject for proposals. Approval only
/// stamps the audit trace; posting stays in the document windows.
/// </summary>
public sealed class AiWin : BaseWin
{
    private readonly TextBox _question = new();
    private readonly ListBox _answer = new();
    private readonly StackPanel _chart = new();
    private readonly TextBlock _status = new();
    private readonly System.Collections.Generic.List<(Button Button, string Key)> _buttons = new();
    private AiSvc.Answer? _last;
    private string _lastQuestion = string.Empty;

    public AiWin()
    {
        Title = T("Ai.Title");
        Width = 760;
        Height = 560;
        MinWidth = 660;
        MinHeight = 360;
        var root = new DockPanel { Margin = new Thickness(10) };

        var top = new StackPanel();
        top.Children.Add(new TextBlock { Text = T("Ai.Hint"), TextWrapping = TextWrapping.Wrap });
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 6) };
        var ask = new Button { Content = T("Ai.Ask"), MinWidth = 90 };
        ask.Click += async (_, _) => await AskAsync();
        _buttons.Add((ask, "Ai.Ask"));
        DockPanel.SetDock(ask, Dock.Right);
        row.Children.Add(ask);
        _question.KeyDown += async (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Enter)
            {
                e.Handled = true; // semantic Enter: ask, don't advance
                await AskAsync();
            }
        };
        row.Children.Add(_question);
        top.Children.Add(row);
        var examples = new WrapPanel();
        foreach (var key in new[] { "Ai.ExDashboard", "Ai.ExCash", "Ai.ExReceivables", "Ai.ExSales", "Ai.ExLowStock" })
        {
            var chip = new Button { Content = T(key), Margin = new Thickness(0, 0, 6, 6) };
            chip.Click += async (_, _) => { _question.Text = T(key); await AskAsync(); };
            _buttons.Add((chip, key));
            examples.Children.Add(chip);
        }
        top.Children.Add(examples);
        DockPanel.SetDock(top, Dock.Top);
        root.Children.Add(top);

        var bottom = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bottom);
        var approve = new Button { Content = T("Ai.Approve"), MinWidth = 110, Margin = new Thickness(6, 6, 0, 0) };
        approve.Click += (_, _) => Decide(true);
        _buttons.Add((approve, "Ai.Approve"));
        var reject = new Button { Content = T("Ai.Reject"), MinWidth = 110, Margin = new Thickness(6, 6, 0, 0) };
        reject.Click += (_, _) => Decide(false);
        _buttons.Add((reject, "Ai.Reject"));
        // Preview/Print of the computed answer (Man 2026-12-25:
        // analysis windows carry Preview/Print/Close).
        var preview = new Button { Content = T("Common.Preview"), MinWidth = 110, Margin = new Thickness(6, 6, 0, 0) };
        preview.Click += (_, _) => XptServ.Preview(this, BuildExportModel());
        _buttons.Add((preview, "Common.Preview"));
        var print = new Button { Content = T("Common.Print"), MinWidth = 110, Margin = new Thickness(6, 6, 0, 0) };
        print.Click += (_, _) => XptServ.Print(this, BuildExportModel());
        _buttons.Add((print, "Common.Print"));
        var close = new Button { Content = T("Buttons.Close"), MinWidth = 110, Margin = new Thickness(6, 6, 0, 0) };
        close.Click += (_, _) => Close();
        _buttons.Add((close, "Buttons.Close"));
        bottom.Children.Add(approve);
        bottom.Children.Add(reject);
        bottom.Children.Add(preview);
        bottom.Children.Add(print);
        bottom.Children.Add(close);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(_status);
        DockPanel.SetDock(_chart, Dock.Bottom);
        root.Children.Add(_chart);
        root.Children.Add(_answer);
        Content = root;
        Loaded += async (_, _) => { _question.Text = T("Ai.ExDashboard"); await AskAsync(); };
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Ai.Title");
        foreach (var (button, key) in _buttons) button.Content = T(key);
    }

    private async System.Threading.Tasks.Task AskAsync()
    {
        try
        {
            _status.Text = T("Ai.Working");
            _lastQuestion = _question.Text.Trim();
            _last = await AiSvc.AskAsync(_lastQuestion, CancellationToken.None);
            _answer.ItemsSource = _last.Lines.ToList();
            DrawChart(_last);
            _status.Text = $"{T("Ai.Source")}: {_last.SourceRef}" +
                (_last.Proposal is null ? string.Empty : $"  |  {T("Ai.ApprovalRequired")}");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "AiWin.Ask");
            _status.Text = ex.Message;
        }
    }

    private XptServ.ExportModel BuildExportModel() => new()
    {
        ReportKey = "Acc.AiAnalysis",
        Title = T("Ai.Title"),
        CompanyName = CurrentCompanyDisplay,
        GeneratedBy = CurrentUserDisplay,
        FilterSummary = _lastQuestion,
        Columns = new RptCol[]
        {
            new() { Key = "Line", HeaderTextKey = "FinAnalysis.Inputs", Width = 700 },
        },
        Rows = (_last?.Lines ?? Enumerable.Empty<string>())
            .Select(l => (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
                { ["Line"] = l }).ToList(),
        Rtl = FlowDirection == FlowDirection.RightToLeft,
        Translate = T,
    };

    private void Decide(bool approved)
    {
        if (_last?.Proposal is null)
        {
            _status.Text = T("Ai.NoProposal");
            return;
        }
        AiSvc.RecordDecision(_lastQuestion, _last, approved);
        _status.Text = approved ? T("Ai.Approved") : T("Ai.Rejected");
    }

    private void DrawChart(AiSvc.Answer answer)
    {
        _chart.Children.Clear();
        if (answer.Chart.Count == 0) return;
        var max = answer.Chart.Max(c => Math.Abs(c.Value));
        if (max == 0) return;
        foreach (var (label, value) in answer.Chart)
        {
            var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            var name = new TextBlock { Text = label, TextTrimming = TextTrimming.CharacterEllipsis };
            var bar = new ProgressBar
            {
                Minimum = 0, Maximum = (double)max, Value = (double)Math.Abs(value),
                Height = 14, ToolTip = $"{label}: {value.ToString("N2", System.Globalization.CultureInfo.CurrentCulture)}"
            };
            var val = new TextBlock
            {
                Text = value.ToString("N0", System.Globalization.CultureInfo.CurrentCulture)
            };
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(val, 2);
            row.Children.Add(name);
            row.Children.Add(bar);
            row.Children.Add(val);
            _chart.Children.Add(row);
        }
    }
}
