using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;

namespace ShouTech.Tools.Ui;

internal static class WinBase
{
    public static void Apply(Window window, string titleKey, double w = 760, double h = 560)
    {
        var template = Ui.Win(titleKey, w, h);
        window.Title = template.Title;
        window.Width = template.Width;
        window.Height = template.Height;
        window.WindowStartupLocation = template.WindowStartupLocation;
        window.FlowDirection = template.FlowDirection;
        window.FontFamily = template.FontFamily;
        window.FontSize = template.FontSize;
    }
}

/// <summary>
/// Database repair window (stage 15): black like CMD in ShouTech
/// identity, companies on the left with one/all choice, Check and
/// Close at the bottom, real progress, and closing refused while
/// work runs with Man's message.
/// </summary>
public sealed class FixWin : Window
{
    private readonly string _installDir;
    private readonly ListBox _companies = new();
    private readonly CheckBox _all = new();
    private readonly TextBox _log = new()
    {
        IsReadOnly = true,
        AcceptsReturn = true,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
        Background = Brushes.Black,
        Foreground = Brushes.WhiteSmoke,
        FontFamily = new FontFamily("Consolas"),
    };
    private readonly ProgressBar _progress = new() { Height = 22, Minimum = 0, Maximum = 100 };
    private readonly TextBlock _percent = Ui.Label("0%");
    private bool _running;

    public FixWin(string installDir)
    {
        _installDir = installDir;
        WinBase.Apply(this, "fix.title", 900, 620);
        Background = Brushes.Black;
        Foreground = Brushes.WhiteSmoke;
        Closing += OnClosing;

        foreach (var company in CompanyList.Read())
            _companies.Items.Add(company);
        _companies.DisplayMemberPath = nameof(CompanyRef.Name);
        _companies.Background = Brushes.Black;
        _companies.Foreground = Brushes.WhiteSmoke;
        if (_companies.Items.Count > 0)
            _companies.SelectedIndex = 0;
        _all.Content = Loc.T("all");
        _all.Foreground = Brushes.WhiteSmoke;
        _all.Margin = new Thickness(4);

        var left = new DockPanel { Width = 260 };
        DockPanel.SetDock(_all, Dock.Bottom);
        left.Children.Add(_all);
        left.Children.Add(_companies);

        var bottom = new DockPanel();
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Btn("check", OnCheck));
        buttons.Children.Add(Ui.Btn("close", (_, _) => Close()));
        DockPanel.SetDock(buttons, Dock.Right);
        bottom.Children.Add(buttons);
        var progressRow = new DockPanel();
        DockPanel.SetDock(_percent, Dock.Right);
        progressRow.Children.Add(_percent);
        progressRow.Children.Add(_progress);
        bottom.Children.Add(progressRow);

        var layout = new DockPanel { Margin = new Thickness(8) };
        DockPanel.SetDock(bottom, Dock.Bottom);
        layout.Children.Add(bottom);
        DockPanel.SetDock(left, Dock.Left);
        layout.Children.Add(left);
        layout.Children.Add(_log);
        Content = layout;
        Log(Loc.T("fix.pick"));
    }

    private void Log(string line) =>
        _log.AppendText(line + Environment.NewLine);

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (!_running)
            return;
        e.Cancel = true;
        MessageBox.Show(this, Loc.T("fix.cannotclose"), Title,
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void OnCheck(object sender, RoutedEventArgs e)
    {
        if (_running)
            return;
        var selected = _all.IsChecked == true
            ? CompanyList.Read()
            : _companies.SelectedItem is CompanyRef one
                ? new[] { one }
                : Array.Empty<CompanyRef>();
        if (selected.Count == 0)
        {
            Log(Loc.T("fix.pick"));
            return;
        }
        _running = true;
        try
        {
            var fixer = new DbFixer(_installDir);
            var reports = await fixer.RunAsync(selected, progress =>
                Dispatcher.Invoke(() =>
                {
                    _progress.Value = progress.Percent;
                    _percent.Text = $"{progress.Percent}% {progress.Label}";
                }));
            foreach (var report in reports)
            {
                Log($"=== {report.CompanyName} ({report.Provider}) ===");
                foreach (var line in report.Found)
                    Log("FOUND: " + line);
                foreach (var line in report.Fixed)
                    Log("FIXED: " + line);
                foreach (var line in report.Unresolved)
                    Log("UNRESOLVED: " + line);
            }
            Log(Loc.T("fix.done"));
        }
        catch (Exception ex)
        {
            Log("ERROR: " + ex.Message);
        }
        finally
        {
            _running = false;
        }
    }
}

/// <summary>Server and installation information (stage 16).</summary>
public sealed class SrvWin : Window
{
    public SrvWin(string installDir)
    {
        WinBase.Apply(this, "srv.title", 680, 520);
        var rows = ServerInfo.Gather(installDir);
        var list = new ListBox();
        foreach (var (key, value) in rows)
            list.Items.Add($"{key}: {value}");
        var layout = new DockPanel { Margin = new Thickness(8) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Btn("copy", (_, _) =>
            Clipboard.SetText(string.Join(Environment.NewLine,
                rows.Select(r => $"{r.Key}: {r.Value}")))));
        buttons.Children.Add(Ui.Btn("close", (_, _) => Close()));
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        layout.Children.Add(list);
        Content = layout;
    }
}

/// <summary>Safe signed update and program repair (stage 16.4).</summary>
public sealed class UpdWin : Window
{
    private readonly string _installDir;
    private readonly TextBlock _status = Ui.Label("");
    private string _package = "";

    public UpdWin(string installDir)
    {
        _installDir = installDir;
        WinBase.Apply(this, "upd.title", 680, 420);
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(Ui.Label(Loc.T("upd.noserver")));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Btn("upd.pick", OnPick));
        buttons.Children.Add(Ui.Btn("upd.apply", OnApply));
        buttons.Children.Add(Ui.Btn("upd.repair", OnRepair));
        buttons.Children.Add(Ui.Btn("close", (_, _) => Close()));
        panel.Children.Add(buttons);
        panel.Children.Add(_status);
        Content = panel;
    }

    private void OnPick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = "Update package|*.zip" };
        if (dialog.ShowDialog(this) == true)
        {
            _package = dialog.FileName;
            _status.Text = _package;
        }
    }

    private void OnApply(object sender, RoutedEventArgs e)
    {
        try
        {
            var config = ToolConfig.Read();
            var backup = UpdatePack.Apply(_package, config.CompanyPublicKeyPem, _installDir);
            _status.Text = $"OK. Backup: {backup}";
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex);
        }
    }

    private void OnRepair(object sender, RoutedEventArgs e)
    {
        try
        {
            var config = ToolConfig.Read();
            var restored = UpdatePack.RepairProgram(
                _package, config.CompanyPublicKeyPem, _installDir);
            _status.Text = restored.Count == 0
                ? "OK"
                : string.Join(Environment.NewLine, restored);
        }
        catch (Exception ex)
        {
            Ui.Error(this, ex);
        }
    }
}

/// <summary>
/// Re-activation (Man 2026-12-30): online with the person's email
/// and the small password sent to that email, or a signed file bound
/// to this device and protection dongle. Limited attempts with
/// lockout. Demo (50) is offered here and deletes nothing later.
/// </summary>
public sealed class ActWin : Window
{
    private readonly string _installDir;
    private readonly TextBox _email = new();
    private readonly PasswordBox _password = new();
    private readonly TextBlock _status = Ui.Label("");
    private readonly AttemptLimiter _limiter = new();

    public ActWin(string installDir)
    {
        _installDir = installDir;
        WinBase.Apply(this, "act.title", 640, 480);
        var panel = new StackPanel { Margin = new Thickness(12) };
        panel.Children.Add(Ui.Label(Loc.T("act.email")));
        panel.Children.Add(_email);
        panel.Children.Add(Ui.Label(Loc.T("act.pass")));
        panel.Children.Add(_password);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        buttons.Children.Add(Ui.Btn("act.online", OnOnline));
        buttons.Children.Add(Ui.Btn("act.file", OnFile));
        buttons.Children.Add(Ui.Btn("act.demo", OnDemo));
        buttons.Children.Add(Ui.Btn("close", (_, _) => Close()));
        panel.Children.Add(buttons);
        panel.Children.Add(Ui.Label(Loc.T("demo.note")));
        panel.Children.Add(_status);
        Content = panel;
        if (!ToolConfig.Read().ActivationConfigured)
            _status.Text = Loc.T("act.noserver");
    }

    private bool Locked()
    {
        if (!_limiter.IsLocked(DateTime.UtcNow))
            return false;
        _status.Text = Loc.F("act.locked",
            _limiter.LockedUntilUtc.ToLocalTime().ToString("HH:mm",
                System.Globalization.CultureInfo.CurrentCulture));
        return true;
    }

    private void AcceptFile(byte[] fileBytes)
    {
        var config = ToolConfig.Read();
        var (payload, reason) = ActivationSign.OpenFile(
            fileBytes, _email.Text.Trim(), _password.Password,
            IdentityRead.DeviceId(),
            IdentityRead.ReadDongleSerial(_installDir),
            config.CompanyPublicKeyPem, DateTime.UtcNow);
        if (payload is null)
        {
            _limiter.RecordFailure(DateTime.UtcNow);
            _status.Text = reason;
            return;
        }
        ActivationStore.Save(payload);
        _limiter.RecordSuccess();
        _status.Text = Loc.T("act.ok");
    }

    private async void OnOnline(object sender, RoutedEventArgs e)
    {
        if (Locked())
            return;
        var config = ToolConfig.Read();
        if (!config.ActivationConfigured)
        {
            _status.Text = Loc.T("act.noserver");
            return;
        }
        try
        {
            var transport = new HttpActivationTransport(config.ActivationEndpoint);
            var fileBytes = await transport.ActivateAsync(
                _email.Text.Trim(), _password.Password,
                IdentityRead.DeviceId(),
                IdentityRead.ReadDongleSerial(_installDir),
                ToolCat.OwnVersion.ToString(3));
            AcceptFile(fileBytes);
        }
        catch (Exception ex)
        {
            _limiter.RecordFailure(DateTime.UtcNow);
            _status.Text = ex.Message;
        }
        finally
        {
            _password.Clear();
        }
    }

    private void OnFile(object sender, RoutedEventArgs e)
    {
        if (Locked())
            return;
        var dialog = new OpenFileDialog { Filter = "Activation file|*.stact;*.json" };
        if (dialog.ShowDialog(this) != true)
            return;
        try
        {
            AcceptFile(File.ReadAllBytes(dialog.FileName));
        }
        catch (Exception ex)
        {
            _limiter.RecordFailure(DateTime.UtcNow);
            Ui.Error(this, ex);
        }
        finally
        {
            _password.Clear();
        }
    }

    private void OnDemo(object sender, RoutedEventArgs e)
    {
        DemoPolicy.StartDemo();
        _status.Text = Loc.T("demo.note");
    }
}
