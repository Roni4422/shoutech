using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Role Center: a separate window (the main window landing stays as
/// designed) with a saved job profile, permission-gated live cues,
/// recent documents, and drill-down to scheduled reports.
/// </summary>
public sealed class RoleWin : BaseWin
{
    protected override string? ScheduleTintName => "Silver";

    private static readonly string[] Profiles =
    {
        "RC_ADMIN", "RC_ACCOUNTANT", "RC_SALES",
        "RC_PURCHASE", "RC_WAREHOUSE", "RC_CASHIER"
    };

    private sealed record Cue(string Name, string Value);

    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();
    private readonly ComboBox _profile = new();
    private readonly DataGrid _cues = new();
    private readonly DataGrid _recent = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _saveButton = new();
    private readonly Button _schedulesButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    public RoleWin()
    {
        Width = 900;
        Height = 600;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Reporting.RoleCenterView))
        {
            DlgSvc.Warning(this, T("Role.PermissionDenied"), Title);
            Close();
            return;
        }
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_saveButton, "Role.SaveProfile");
        F2Ui.StyleButton(_schedulesButton, "Reports.ScheduledReports");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _saveButton.Click += async (_, _) => await SaveProfileAsync();
        _schedulesButton.Click += (_, _) =>
            new RptSchWin { Owner = this }.Show();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(
            _saveButton, _schedulesButton, _refreshButton, _closeButton));

        foreach (var profile in Profiles)
            _profile.Items.Add(new ComboBoxItem { Tag = profile, Content = profile });
        _profile.SelectedIndex = 1;
        _profile.SelectionChanged += async (_, _) => await LoadCuesAsync();
        var form = F2Ui.CreateFormGrid(1);
        F2Ui.AddField(_labels, form, 0, 0, "Role.Profile", _profile);
        DockPanel.SetDock(form, Dock.Top);
        root.Children.Add(form);

        F2Ui.ConfigureGrid(_cues);
        _cues.Columns.Add(F2Ui.TextCol(_headers, "Role.Cue", nameof(Cue.Name), 320));
        _cues.Columns.Add(F2Ui.TextCol(_headers, "Role.Value", nameof(Cue.Value), 160, numeric: true));

        F2Ui.ConfigureGrid(_recent);
        _recent.Columns.Add(F2Ui.TextCol(_headers, "Role.DocNo", nameof(RecentDocument.DocumentNumber), 140));
        _recent.Columns.Add(F2Ui.TextCol(_headers, "Role.DocType", nameof(RecentDocument.DocumentType), 160));
        _recent.Columns.Add(F2Ui.TextCol(_headers, "Role.Date", nameof(RecentDocument.Date), 150, center: true));
        _recent.Columns.Add(F2Ui.TextCol(_headers, "Role.Party", nameof(RecentDocument.CustomerName), 220));
        _recent.Columns.Add(F2Ui.TextCol(_headers, "Role.Total", nameof(RecentDocument.TotalAmount), 130, numeric: true));
        _recent.Columns.Add(F2Ui.TextCol(_headers, "Role.Status", nameof(RecentDocument.Status), 120, center: true));

        var tables = new Grid();
        tables.RowDefinitions.Add(new RowDefinition
        {
            Height = new GridLength(2, GridUnitType.Star),
            MinHeight = 110
        });
        tables.RowDefinitions.Add(new RowDefinition
        {
            Height = new GridLength(3, GridUnitType.Star),
            MinHeight = 150
        });
        Grid.SetRow(_cues, 0);
        Grid.SetRow(_recent, 1);
        tables.Children.Add(_cues);
        tables.Children.Add(_recent);
        root.Children.Add(tables);

        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Role.Title");
        F2Ui.ApplyTexts(_labels, _headers,
            new[] { _saveButton, _schedulesButton, _refreshButton, _closeButton }, T);
        foreach (ComboBoxItem item in _profile.Items)
            if (item.Tag is string tag)
                item.Content = T("Role.Profile." + tag);
        _schedulesButton.IsEnabled =
            AppHost.Permissions.Has(PermCat.Reporting.ScheduleView);
    }

    private string ProfileCode
        => (_profile.SelectedItem as ComboBoxItem)?.Tag as string ?? "RC_ACCOUNTANT";

    private async Task RefreshAsync()
    {
        try
        {
            var current = await RptSch.CurrentProfileAsync();
            foreach (ComboBoxItem item in _profile.Items)
                if (string.Equals(item.Tag as string, current, StringComparison.OrdinalIgnoreCase))
                    _profile.SelectedItem = item;
            await LoadCuesAsync();
            _recent.ItemsSource = await AppHost.Data.GetRecentDocumentsAsync(20);
            _statusBar.Text = T("Role.Ready");
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private async Task LoadCuesAsync()
    {
        try
        {
            var cues = new List<Cue>();
            var profile = ProfileCode;
            if (profile is "RC_ADMIN" or "RC_SALES")
                cues.Add(new Cue(T("Role.Customers"),
                    (await AppHost.Data.GetTotalCustomersAsync()).ToString(CultureInfo.CurrentCulture)));
            if (profile is "RC_ADMIN" or "RC_PURCHASE" or "RC_WAREHOUSE")
                cues.Add(new Cue(T("Role.Products"),
                    (await AppHost.Data.GetTotalProductsAsync()).ToString(CultureInfo.CurrentCulture)));
            if (profile is "RC_ADMIN" or "RC_ACCOUNTANT")
                cues.Add(new Cue(T("Role.PendingApprovals"),
                    (await AppHost.Data.GetTotalPendingApprovalsAsync()).ToString(CultureInfo.CurrentCulture)));
            if (AppHost.Permissions.Has(PermCat.Reporting.OutboxView))
                cues.Add(new Cue(T("Role.HeldReports"),
                    (await RptSch.HeldOutboxCountAsync()).ToString(CultureInfo.CurrentCulture)));
            _cues.ItemsSource = cues;
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }

    private async Task SaveProfileAsync()
    {
        try
        {
            var user = AppState.CurrentUser?.Username ?? string.Empty;
            await RptSch.SetProfileAsync(user, ProfileCode);
            _statusBar.Text = T("Role.Saved");
        }
        catch (Exception ex)
        {
            ReportWindowError(ex);
        }
    }
}
