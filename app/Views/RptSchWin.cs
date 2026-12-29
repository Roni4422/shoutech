using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Scheduled reports window: schedules, run log, and the held outbox.
/// Generation only ever creates a HELD outbox item for preview and
/// approval; nothing is sent externally from this window.
/// </summary>
public sealed class RptSchWin : BaseWin
{
    protected override string? ScheduleTintName => "Silver";
    protected override bool OpenMaximized => true;

    private static readonly string[] PeriodTags = { "MTD", "TODAY", "LAST7", "LAST30", "YTD", "LASTMONTH" };
    private static readonly string[] FormatTags = { "PDF", "XLSX", "BOTH" };
    private static readonly string[] RecurrenceTags = { "DAILY", "WEEKLY", "MONTHLY" };
    private static readonly string[] StatusTags = { "ACTIVE", "PAUSED" };

    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();
    private readonly TabControl _tabs = new();
    private readonly TabItem _schedulesTab = new();
    private readonly TabItem _runsTab = new();
    private readonly TabItem _outboxTab = new();
    private readonly DataGrid _schedules = new();
    private readonly DataGrid _runs = new();
    private readonly DataGrid _outbox = new();
    private readonly TextBlock _statusBar = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _source = new();
    private readonly ComboBox _period = new();
    private readonly ComboBox _format = new();
    private readonly ComboBox _recurrence = new();
    private readonly TextBox _interval = new() { Text = "1" };
    private readonly TextBox _monthDay = new() { Text = "1" };
    private readonly TextBox _runTime = new() { Text = "08:00" };
    private readonly ComboBox _status = new();
    private readonly TextBox _recipients = new();
    private readonly TextBox _rejectReason = new();
    private readonly CheckBox[] _weekdays = new CheckBox[7];
    private readonly Button _saveButton = new();
    private readonly Button _runButton = new();
    private readonly Button _approveButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _moreButton = new();
    private readonly Button _closeButton = new();
    private string? _editingId;

    public RptSchWin()
    {
        Width = 1080;
        Height = 640;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Reporting.ScheduleView))
        {
            DlgSvc.Warning(this, T("RptSch.PermissionDenied"), Title);
            Close();
            return;
        }
        NewSchedule();
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_saveButton, "Common.Save");
        F2Ui.StyleButton(_runButton, "RptSch.RunNow");
        F2Ui.StyleButton(_approveButton, "RptSch.Approve");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_moreButton, "Common.More");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _saveButton.Click += async (_, _) => await SaveAsync();
        _runButton.Click += async (_, _) => await RunNowAsync();
        _approveButton.Click += async (_, _) => await ApproveAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _moreButton.Click += (_, _) => ShowMoreMenu();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(
            _saveButton, _runButton, _approveButton, _refreshButton, _moreButton, _closeButton));

        FillCombo(_source, RptRun.SourceKeys, null);
        FillCombo(_period, PeriodTags, "RptSch.Period.");
        FillCombo(_format, FormatTags, "RptSch.Format.");
        FillCombo(_recurrence, RecurrenceTags, "RptSch.Recurrence.");
        FillCombo(_status, StatusTags, "RptSch.Status.");

        var editor = F2Ui.CreateFormGrid(3);
        F2Ui.AddField(_labels, editor, 0, 0, "RptSch.Name", _name, 2);
        F2Ui.AddField(_labels, editor, 0, 2, "RptSch.Source", _source);
        F2Ui.AddField(_labels, editor, 1, 0, "RptSch.Period", _period);
        F2Ui.AddField(_labels, editor, 1, 1, "RptSch.Format", _format);
        F2Ui.AddField(_labels, editor, 1, 2, "RptSch.Recurrence", _recurrence);
        F2Ui.AddField(_labels, editor, 2, 0, "RptSch.Interval", _interval);
        F2Ui.AddField(_labels, editor, 2, 1, "RptSch.MonthDay", _monthDay);
        F2Ui.AddField(_labels, editor, 2, 2, "RptSch.RunTime", _runTime);
        F2Ui.AddField(_labels, editor, 3, 0, "RptSch.Status", _status);
        F2Ui.AddField(_labels, editor, 3, 1, "RptSch.Recipients", _recipients, 2);
        var weekdayPanel = new StackPanel { Orientation = Orientation.Horizontal };
        for (var i = 0; i < 7; i++)
        {
            _weekdays[i] = new CheckBox { Tag = i, Margin = new Thickness(0, 0, 8, 0) };
            weekdayPanel.Children.Add(_weekdays[i]);
        }
        var weekdayLabel = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        _labels.Add((weekdayLabel, "RptSch.Weekdays"));
        Grid.SetRow(weekdayLabel, 4);
        Grid.SetColumn(weekdayLabel, 0);
        editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        editor.Children.Add(weekdayLabel);
        Grid.SetRow(weekdayPanel, 4);
        Grid.SetColumn(weekdayPanel, 1);
        Grid.SetColumnSpan(weekdayPanel, 5);
        editor.Children.Add(weekdayPanel);
        DockPanel.SetDock(editor, Dock.Top);

        F2Ui.ConfigureGrid(_schedules);
        _schedules.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Name", nameof(RptSch.Schedule.Name), 180));
        _schedules.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Source", nameof(RptSch.Schedule.SourceKey), 150));
        _schedules.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Recurrence", nameof(RptSch.Schedule.Recurrence), 100, center: true));
        _schedules.Columns.Add(F2Ui.TextCol(_headers, "RptSch.RunTime", nameof(RptSch.Schedule.RunTime), 80, center: true));
        _schedules.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Status", nameof(RptSch.Schedule.Status), 90, center: true));
        _schedules.Columns.Add(F2Ui.TextCol(_headers, "RptSch.NextRun", nameof(RptSch.Schedule.NextRunAt), 170, center: true));
        _schedules.Columns.Add(F2Ui.TextCol(_headers, "RptSch.LastRun", nameof(RptSch.Schedule.LastRunAt), 170, center: true));
        _schedules.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Recipients", nameof(RptSch.Schedule.Recipients), 220));
        _schedules.SelectionChanged += (_, _) =>
        {
            if (_schedules.SelectedItem is RptSch.Schedule schedule)
                LoadSchedule(schedule);
        };
        var schedulesPanel = new DockPanel();
        schedulesPanel.Children.Add(editor);
        schedulesPanel.Children.Add(_schedules);
        _schedulesTab.Content = schedulesPanel;

        F2Ui.ConfigureGrid(_runs);
        _runs.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Trigger", nameof(RptSch.Run.TriggerKind), 110, center: true));
        _runs.Columns.Add(F2Ui.TextCol(_headers, "RptSch.ScheduledFor", nameof(RptSch.Run.ScheduledFor), 170, center: true));
        _runs.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Started", nameof(RptSch.Run.StartedAt), 170, center: true));
        _runs.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Finished", nameof(RptSch.Run.FinishedAt), 170, center: true));
        _runs.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Status", nameof(RptSch.Run.Status), 110, center: true));
        _runs.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Rows", nameof(RptSch.Run.RowCount), 80, numeric: true));
        _runs.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Error", nameof(RptSch.Run.ErrorText), 320));
        _runsTab.Content = _runs;

        F2Ui.ConfigureGrid(_outbox);
        _outbox.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Subject", nameof(RptSch.OutboxItem.Subject), 220));
        _outbox.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Status", nameof(RptSch.OutboxItem.Status), 100, center: true));
        _outbox.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Created", nameof(RptSch.OutboxItem.CreatedAt), 170, center: true));
        _outbox.Columns.Add(F2Ui.TextCol(_headers, "RptSch.Files", nameof(RptSch.OutboxItem.Files), 300));
        _outbox.Columns.Add(F2Ui.TextCol(_headers, "RptSch.ApprovedBy", nameof(RptSch.OutboxItem.ApprovedBy), 130));
        _outbox.Columns.Add(F2Ui.TextCol(_headers, "RptSch.RejectedBy", nameof(RptSch.OutboxItem.RejectedBy), 130));
        _outbox.Columns.Add(F2Ui.TextCol(_headers, "RptSch.RejectReason", nameof(RptSch.OutboxItem.RejectReason), 220));
        var outboxPanel = new DockPanel();
        var reasonForm = F2Ui.CreateFormGrid(1);
        F2Ui.AddField(_labels, reasonForm, 0, 0, "RptSch.RejectReason", _rejectReason);
        DockPanel.SetDock(reasonForm, Dock.Bottom);
        outboxPanel.Children.Add(reasonForm);
        outboxPanel.Children.Add(_outbox);
        _outboxTab.Content = outboxPanel;

        _tabs.Items.Add(_schedulesTab);
        _tabs.Items.Add(_runsTab);
        _tabs.Items.Add(_outboxTab);
        root.Children.Add(_tabs);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("RptSch.Title");
        _schedulesTab.Header = T("RptSch.Schedules");
        _runsTab.Header = T("RptSch.Runs");
        _outboxTab.Header = T("RptSch.Outbox");
        F2Ui.ApplyTexts(_labels, _headers,
            new[] { _saveButton, _runButton, _approveButton, _refreshButton, _moreButton, _closeButton }, T);
        foreach (var combo in new[] { _period, _format, _recurrence, _status })
            foreach (ComboBoxItem item in combo.Items)
                if (item.Tag is string tag && item.DataContext is string prefix)
                    item.Content = T(prefix + tag);
        for (var i = 0; i < 7; i++)
            _weekdays[i].Content = T("RptSch.Day." + i.ToString(CultureInfo.InvariantCulture));
        _saveButton.IsEnabled = AppHost.Permissions.Has(PermCat.Reporting.ScheduleManage);
        _runButton.IsEnabled = AppHost.Permissions.Has(PermCat.Reporting.ScheduleRun);
        _approveButton.IsEnabled = AppHost.Permissions.Has(PermCat.Reporting.OutboxApprove);
    }

    private static void FillCombo(ComboBox combo, IEnumerable<string> tags, string? prefix)
    {
        foreach (var tag in tags)
            combo.Items.Add(new ComboBoxItem
            {
                Tag = tag,
                DataContext = prefix,
                Content = prefix is null ? tag : tag
            });
        combo.SelectedIndex = 0;
    }

    private static string SelectedTag(ComboBox combo)
        => (combo.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

    private static void SetCombo(ComboBox combo, string tag)
    {
        foreach (ComboBoxItem item in combo.Items)
            if (string.Equals(item.Tag as string, tag, StringComparison.OrdinalIgnoreCase))
            {
                combo.SelectedItem = item;
                return;
            }
        combo.SelectedIndex = 0;
    }

    private void NewSchedule()
    {
        _editingId = null;
        _name.Text = string.Empty;
        SetCombo(_source, RptRun.SourceKeys[0]);
        SetCombo(_period, "MTD");
        SetCombo(_format, "PDF");
        SetCombo(_recurrence, "DAILY");
        _interval.Text = "1";
        _monthDay.Text = "1";
        _runTime.Text = "08:00";
        SetCombo(_status, "ACTIVE");
        _recipients.Text = string.Empty;
        foreach (var day in _weekdays) day.IsChecked = false;
        _schedules.SelectedItem = null;
    }

    private void LoadSchedule(RptSch.Schedule schedule)
    {
        _editingId = schedule.Id;
        _name.Text = schedule.Name;
        SetCombo(_source, schedule.SourceKey);
        SetCombo(_period, schedule.PeriodMode);
        SetCombo(_format, schedule.Format);
        SetCombo(_recurrence, schedule.Recurrence);
        _interval.Text = schedule.IntervalCount.ToString(CultureInfo.InvariantCulture);
        _monthDay.Text = schedule.MonthDay.ToString(CultureInfo.InvariantCulture);
        _runTime.Text = schedule.RunTime;
        SetCombo(_status, schedule.Status);
        _recipients.Text = schedule.Recipients;
        for (var i = 0; i < 7; i++)
            _weekdays[i].IsChecked = (schedule.WeekdaysMask & (1 << i)) != 0;
    }

    private async Task RefreshAsync()
    {
        try
        {
            _schedules.ItemsSource = await RptSch.ListSchedulesAsync();
            _runs.ItemsSource = await RptSch.ListRunsAsync();
            _outbox.ItemsSource = AppHost.Permissions.Has(PermCat.Reporting.OutboxView)
                ? await RptSch.ListOutboxAsync()
                : Array.Empty<RptSch.OutboxItem>();
            var held = await RptSch.HeldOutboxCountAsync();
            _statusBar.Text = Tf("RptSch.StatusLine", held);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            var mask = 0;
            for (var i = 0; i < 7; i++)
                if (_weekdays[i].IsChecked == true) mask |= 1 << i;
            _editingId = await RptSch.SaveScheduleAsync(
                _editingId, _name.Text, SelectedTag(_source), SelectedTag(_period),
                SelectedTag(_format), SelectedTag(_recurrence),
                ParseInt(_interval.Text, 1), mask, ParseInt(_monthDay.Text, 1),
                _runTime.Text.Trim(), SelectedTag(_status), _recipients.Text);
            await RefreshAsync();
            _statusBar.Text = T("RptSch.Saved");
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private async Task RunNowAsync()
    {
        if (_schedules.SelectedItem is not RptSch.Schedule schedule)
        {
            ShowWarn("Common.SelectRecord");
            return;
        }
        try
        {
            var run = await RptSch.RunScheduleAsync(schedule.Id, "MANUAL");
            await RefreshAsync();
            _tabs.SelectedItem = _outboxTab;
            _statusBar.Text = Tf("RptSch.RunDone", run.RowCount);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
            await RefreshAsync();
        }
    }

    private async Task ApproveAsync()
    {
        if (_outbox.SelectedItem is not RptSch.OutboxItem item)
        {
            ShowWarn("Common.SelectRecord");
            return;
        }
        try
        {
            await RptSch.ApproveOutboxAsync(item.Id);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private async Task RejectAsync()
    {
        if (_outbox.SelectedItem is not RptSch.OutboxItem item)
        {
            ShowWarn("Common.SelectRecord");
            return;
        }
        try
        {
            await RptSch.RejectOutboxAsync(item.Id, _rejectReason.Text);
            _rejectReason.Text = string.Empty;
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private async Task PreviewAsync()
    {
        if (_outbox.SelectedItem is not RptSch.OutboxItem item)
        {
            ShowWarn("Common.SelectRecord");
            return;
        }
        try
        {
            var file = await RptSch.FirstOutboxFileAsync(item.Id);
            if (file is null)
            {
                ShowWarn("RptSch.NoFile");
                return;
            }
            var dialog = new SaveFileDialog { FileName = file.Value.FileName };
            if (dialog.ShowDialog(this) == true)
                await File.WriteAllBytesAsync(dialog.FileName, file.Value.Content);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private async Task DeleteAsync()
    {
        if (_schedules.SelectedItem is not RptSch.Schedule schedule)
        {
            ShowWarn("Common.SelectRecord");
            return;
        }
        if (!DlgSvc.ConfirmDestructive(this, T("RptSch.ConfirmDelete"), Title))
            return;
        try
        {
            await RptSch.DeleteScheduleAsync(schedule.Id);
            NewSchedule();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private void ShowMoreMenu()
    {
        var menu = new ContextMenu { FlowDirection = FlowDirection };
        void Add(string key, Func<Task> action, bool enabled = true)
        {
            var item = new MenuItem { Header = T(key), IsEnabled = enabled };
            item.Click += async (_, _) => await action();
            menu.Items.Add(item);
        }
        var manage = AppHost.Permissions.Has(PermCat.Reporting.ScheduleManage);
        var approve = AppHost.Permissions.Has(PermCat.Reporting.OutboxApprove);
        Add("Common.New", () => { NewSchedule(); _tabs.SelectedItem = _schedulesTab; return Task.CompletedTask; }, manage);
        Add("Common.Delete", DeleteAsync, manage);
        Add("RptSch.Preview", PreviewAsync,
            AppHost.Permissions.Has(PermCat.Reporting.OutboxView));
        Add("RptSch.Reject", RejectAsync, approve);
        menu.PlacementTarget = _moreButton;
        menu.IsOpen = true;
    }

    private static int ParseInt(string text, int fallback)
        => int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : fallback;
}
