using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Text;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Messaging window (migration 213): provider settings for Email
/// (SMTP), SMS and WhatsApp (HTTP adapters), secret storage
/// (DPAPI-protected on this device — the database holds only
/// references), test send, invoice/voucher send-to-party,
/// installment due alerts, and the outbound queue with retry.
/// Every field saves to msg_settings and has a real consumer in
/// MsgSvc; an unconfigured channel is shown as not configured and
/// enqueue refuses instead of faking success. Permission MSG.VIEW
/// to open, MSG.MANAGE to change settings/secrets, MSG.SEND to send.
/// </summary>
public sealed class MsgWin : BaseWin
{
    protected override string? ScheduleTintName => "Sky";

    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();
    private readonly Dictionary<string, TextBox> _fields = new(StringComparer.Ordinal);
    private readonly PasswordBox _secretValue = new();
    private readonly TextBlock _statusBar = new();
    private readonly TextBlock _configured = new();
    private readonly DataGrid _grid = new();
    private readonly Button _saveButton = new();
    private readonly Button _sendNowButton = new();
    private readonly Button _closeButton = new();
    private readonly Button _secretButton = new();
    private readonly Button _testButton = new();
    private readonly Button _docButton = new();
    private readonly Button _alertsButton = new();
    private readonly Button _retryButton = new();
    private readonly Button _refreshButton = new();

    private static readonly (string Field, string Key)[] SettingFields =
    {
        ("SmtpHost", "Messaging.SmtpHost"), ("SmtpPort", "Messaging.SmtpPort"),
        ("SmtpTls", "Messaging.SmtpTls"), ("SmtpUser", "Messaging.SmtpUser"),
        ("SmtpFrom", "Messaging.SmtpFrom"), ("SmtpSecretRef", "Messaging.SmtpSecretRef"),
        ("SmsEndpoint", "Messaging.SmsEndpoint"), ("SmsSecretRef", "Messaging.SmsSecretRef"),
        ("SmsAuthHeader", "Messaging.SmsAuthHeader"), ("SmsPayload", "Messaging.SmsPayload"),
        ("WaEndpoint", "Messaging.WaEndpoint"), ("WaSecretRef", "Messaging.WaSecretRef"),
        ("WaAuthHeader", "Messaging.WaAuthHeader"), ("WaPayload", "Messaging.WaPayload"),
        ("SupportEmail", "Messaging.SupportEmail"),
        ("AlertChannel", "Messaging.AlertChannel"), ("AlertDays", "Messaging.AlertDays"),
        ("MaxAttempts", "Messaging.MaxAttempts")
    };

    public MsgWin()
    {
        Width = 980;
        Height = 720;
        // Screen-fit cap (verify_screenfit.py): minimum <= 684x384;
        // settings/queue content scrolls (was 680x420, the one
        // Windows CI screen-fit failure, run 51842305687).
        MinWidth = 660;
        MinHeight = 380;
        BuildUi();
        Loaded += OnLoaded;
    }

    private TextBox Field(string name)
    {
        if (!_fields.TryGetValue(name, out var box))
        {
            box = new TextBox();
            _fields[name] = box;
        }
        return box;
    }

    private string Get(string name) => Field(name).Text.Trim();
    private void Set(string name, string? value) => Field(name).Text = value ?? string.Empty;

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_saveButton, "Messaging.SaveSettings");
        F2Ui.StyleButton(_sendNowButton, "Messaging.SendNow");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _saveButton.Click += async (_, _) => await SaveAsync();
        _sendNowButton.Click += async (_, _) => await SendNowAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_saveButton, _sendNowButton, _closeButton));

        var content = new StackPanel();
        _configured.TextWrapping = TextWrapping.Wrap;
        _configured.Margin = new Thickness(0, 0, 0, 8);
        content.Children.Add(_configured);

        var settings = F2Ui.CreateFormGrid(2);
        for (var i = 0; i < SettingFields.Length; i++)
            F2Ui.AddField(_labels, settings, i / 2, i % 2,
                SettingFields[i].Key, Field(SettingFields[i].Field));
        content.Children.Add(settings);

        var hint = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
        hint.Tag = "Messaging.PayloadHint";
        _labels.Add((hint, "Messaging.PayloadHint"));
        content.Children.Add(hint);

        var secret = F2Ui.CreateFormGrid(2);
        F2Ui.AddField(_labels, secret, 0, 0, "Messaging.SecretRef", Field("SecretRef"));
        F2Ui.AddField(_labels, secret, 0, 1, "Messaging.SecretValue", _secretValue);
        content.Children.Add(secret);
        F2Ui.StyleButton(_secretButton, "Messaging.SaveSettings");
        _secretButton.Click += (_, _) => SaveSecret();
        content.Children.Add(ButtonRow(_secretButton));

        var actions = F2Ui.CreateFormGrid(2);
        F2Ui.AddField(_labels, actions, 0, 0, "Messaging.TestChannel", Field("TestChannel"));
        F2Ui.AddField(_labels, actions, 0, 1, "Messaging.TestRecipient", Field("TestRecipient"));
        F2Ui.AddField(_labels, actions, 1, 0, "Messaging.DocKind", Field("DocKind"));
        F2Ui.AddField(_labels, actions, 1, 1, "Messaging.DocNo", Field("DocNo"));
        content.Children.Add(actions);

        F2Ui.StyleButton(_testButton, "Messaging.TestSend");
        F2Ui.StyleButton(_docButton, "Messaging.SendDocument");
        F2Ui.StyleButton(_alertsButton, "Messaging.SendDueAlerts");
        F2Ui.StyleButton(_retryButton, "Messaging.RetryFailed");
        F2Ui.StyleButton(_refreshButton, "Common.Refresh");
        _testButton.Click += async (_, _) => await TestAsync();
        _docButton.Click += async (_, _) => await SendDocumentAsync();
        _alertsButton.Click += async (_, _) => await AlertsAsync();
        _retryButton.Click += async (_, _) => await RetryAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        content.Children.Add(ButtonRow(
            _testButton, _docButton, _alertsButton, _retryButton, _refreshButton));

        F2Ui.ConfigureGrid(_grid);
        _grid.MinHeight = 160;
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Messaging.Channel",
            nameof(MsgSvc.QueueRow.Channel), 90, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Messaging.Recipient",
            nameof(MsgSvc.QueueRow.Recipient), 190));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Messaging.Subject",
            nameof(MsgSvc.QueueRow.Subject), 220));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Messaging.Status",
            nameof(MsgSvc.QueueRow.Status), 90, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Messaging.Attempts",
            nameof(MsgSvc.QueueRow.Attempts), 70, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Messaging.Created",
            nameof(MsgSvc.QueueRow.CreatedAt), 150, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Messaging.Source",
            nameof(MsgSvc.QueueRow.SourceKind), 110, center: true));
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Messaging.LastError",
            nameof(MsgSvc.QueueRow.LastError), 2));
        content.Children.Add(_grid);

        root.Children.Add(new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        });
        Content = root;
        Set("TestChannel", MsgSvc.ChannelEmail);
        Set("DocKind", "SAL");
        ApplyLocalizedText();
    }

    private static WrapPanel ButtonRow(params Button[] buttons)
    {
        var row = new WrapPanel { Margin = new Thickness(0, 6, 0, 10) };
        FlowAlign.End(row);
        foreach (var button in buttons) row.Children.Add(button);
        return row;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Messaging.Title");
        F2Ui.ApplyTexts(_labels, _headers, new[]
        {
            _saveButton, _sendNowButton, _closeButton, _secretButton, _testButton,
            _docButton, _alertsButton, _retryButton, _refreshButton
        }, T);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!MsgSvc.CanView(AppHost.Permissions.Has))
        {
            MessageBox.Show(this, T("Messaging.PermissionDenied"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        var canManage = MsgSvc.CanManage(AppHost.Permissions.Has);
        _saveButton.IsEnabled = canManage;
        _secretButton.IsEnabled = canManage;
        var canSend = MsgSvc.CanSend(AppHost.Permissions.Has);
        _sendNowButton.IsEnabled = canSend;
        _testButton.IsEnabled = canSend;
        _docButton.IsEnabled = canSend;
        _alertsButton.IsEnabled = canSend;
        _retryButton.IsEnabled = canSend;
        await LoadAsync();
    }

    private async Task LoadAsync()
    {
        try
        {
            var s = await MsgSvc.LoadSettingsAsync();
            Set("SmtpHost", s.SmtpHost);
            Set("SmtpPort", s.SmtpPort.ToString(CultureInfo.InvariantCulture));
            Set("SmtpTls", s.SmtpTls);
            Set("SmtpUser", s.SmtpUser);
            Set("SmtpFrom", s.SmtpFrom);
            Set("SmtpSecretRef", s.SmtpSecretRef);
            Set("SmsEndpoint", s.SmsEndpoint);
            Set("SmsSecretRef", s.SmsSecretRef);
            Set("SmsAuthHeader", s.SmsAuthHeader);
            Set("SmsPayload", s.SmsPayload ?? MsgSvc.DefaultPayload);
            Set("WaEndpoint", s.WaEndpoint);
            Set("WaSecretRef", s.WaSecretRef);
            Set("WaAuthHeader", s.WaAuthHeader);
            Set("WaPayload", s.WaPayload ?? MsgSvc.DefaultPayload);
            Set("SupportEmail", s.SupportEmail);
            Set("AlertChannel", s.AlertChannel);
            Set("AlertDays", s.AlertDaysBefore.ToString(CultureInfo.InvariantCulture));
            Set("MaxAttempts", s.MaxAttempts.ToString(CultureInfo.InvariantCulture));
            ShowConfigured(s);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void ShowConfigured(MsgSvc.Settings settings)
    {
        var lines = new List<string>();
        foreach (var channel in MsgSvc.Channels)
            lines.Add(Fmt(MsgSvc.IsConfigured(channel, settings, MsgSvc.SecretExists)
                ? "Messaging.Configured" : "Messaging.NotConfigured", channel));
        _configured.Text = string.Join("\n", lines);
    }

    private MsgSvc.Settings ReadSettings() => new(
        NullIfBlank(Get("SmtpHost")), ParseInt(Get("SmtpPort"), 587), Get("SmtpTls"),
        NullIfBlank(Get("SmtpUser")), NullIfBlank(Get("SmtpFrom")),
        NullIfBlank(Get("SmtpSecretRef")),
        NullIfBlank(Get("SmsEndpoint")), NullIfBlank(Get("SmsSecretRef")),
        Get("SmsAuthHeader"), NullIfBlank(Get("SmsPayload")),
        NullIfBlank(Get("WaEndpoint")), NullIfBlank(Get("WaSecretRef")),
        Get("WaAuthHeader"), NullIfBlank(Get("WaPayload")),
        NullIfBlank(Get("SupportEmail")), Get("AlertChannel").ToUpperInvariant(),
        ParseInt(Get("AlertDays"), 3), ParseInt(Get("MaxAttempts"), 6));

    private async Task SaveAsync()
    {
        try
        {
            var settings = ReadSettings();
            await MsgSvc.SaveSettingsAsync(settings);
            ShowConfigured(settings);
            _statusBar.Text = T("Messaging.SettingsSaved");
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private void SaveSecret()
    {
        try
        {
            MsgSvc.SaveSecret(Get("SecretRef"), _secretValue.Password);
            _secretValue.Clear();
            _statusBar.Text = T("Messaging.SecretSaved");
            _ = LoadAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private async Task TestAsync()
    {
        try
        {
            var channel = Get("TestChannel").ToUpperInvariant();
            var id = await MsgSvc.EnqueueTemplateAsync(channel, Get("TestRecipient"), "Test",
                new Dictionary<string, string>
                {
                    ["company"] = AppState.CurrentCompanyDisplayName
                }, sourceKind: "TEST");
            _statusBar.Text = Fmt("Messaging.Queued", id, channel, Get("TestRecipient"));
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private async Task SendDocumentAsync()
    {
        try
        {
            var (channel, recipient) = await MsgSvc.QueueDocumentAsync(Get("DocKind"), Get("DocNo"));
            _statusBar.Text = Fmt("Messaging.Queued", "-", channel, recipient);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private async Task AlertsAsync()
    {
        try
        {
            var count = await MsgSvc.QueueInstallmentAlertsAsync();
            _statusBar.Text = Fmt("Messaging.AlertsQueued", count);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private async Task SendNowAsync()
    {
        try
        {
            var (sent, failed) = await MsgSvc.DispatchNowAsync();
            _statusBar.Text = Fmt("Messaging.SendResult", sent, failed);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private async Task RetryAsync()
    {
        try
        {
            await MsgSvc.RetryFailedAsync();
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Warning);
        }
    }

    private async Task RefreshAsync()
    {
        try
        {
            _grid.ItemsSource = await MsgSvc.ListQueueAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    // CA1863: cached CompositeFormat for localized patterns.
    private static readonly ConcurrentDictionary<string, CompositeFormat> Formats =
        new(StringComparer.Ordinal);

    private static string Fmt(string key, params object?[] args)
        => string.Format(CultureInfo.CurrentCulture,
            Formats.GetOrAdd(T(key), static v => CompositeFormat.Parse(v)), args);

    private static int ParseInt(string text, int fallback)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value : fallback;

    private static string? NullIfBlank(string value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
