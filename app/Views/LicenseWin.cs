using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.App.Navigation;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// License window: the installation's real license surface.
/// Top section: the legacy online-activation service (AppHost.License,
/// ILicenSvc — key, hardware id, expiry, online validation).
/// Licensing build: the entitlement section below it is the live
/// gate's snapshot (AppHost.Entitlements — status, edition, source,
/// modules, dongle binding, device fingerprint, expiry/grace, demo
/// state) and the Import button installs a vendor-signed license
/// file: the file is verified BEFORE it may replace the current one,
/// and a file that does not verify is refused with LIC-8007.
/// </summary>
public sealed class LicenseWin : BaseWin
{
    protected override string? ScheduleTintName => "Jasper";
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly ListBox _info = new();
    private readonly TextBlock _renewNote = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _validateButton = new();
    private readonly Button _renewButton = new();
    private readonly Button _checkInButton = new();
    private readonly Button _uploadButton = new();
    private readonly Button _verdictButton = new();
    private readonly Button _closeButton = new();
    private readonly Button _activationButton = new();
    private readonly GroupBox _moduleRequestGroup = new();
    private readonly TextBlock _moduleRequestHint = new();
    private readonly List<(string ModuleKey, CheckBox Control)> _moduleChoices = new();

    public LicenseWin()
    {
        Width = 720;
        Height = 520;
        MinWidth = 600;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Before login (the startup license gate) there is no
        // session to permission-check; activation must stay
        // reachable or the gate would strand the user.
        if (AppState.CurrentUser is not null && !AppHost.Permissions.Has(PermCat.Licensing.View))
        {
            MessageBox.Show(this, T("License.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        _renewButton.IsEnabled = true;
        InitializeModuleChoices();
        ShowInfo();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_validateButton, "License.ValidateOnline");
        F2Ui.StyleButton(_renewButton, "License.Import");
        F2Ui.StyleButton(_checkInButton, "License.CheckInNow");
        F2Ui.StyleButton(_uploadButton, "License.UploadNow");
        F2Ui.StyleButton(_verdictButton, "License.CheckVerdict");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        F2Ui.StyleButton(_activationButton, "License.ActivationRequest");
        _validateButton.Click += async (_, _) => await ValidateOnlineAsync();
        _renewButton.Click += async (_, _) => await ImportLicenseAsync();
        _checkInButton.Click += async (_, _) => { await CheckInSvc.Shared.RunPostLoginCycleAsync(force: true); ShowInfo(); };
        _uploadButton.Click += async (_, _) => await UploadBackupNowAsync();
        _verdictButton.Click += async (_, _) => { await CheckInSvc.Shared.FetchVerdictNowAsync(); ShowInfo(); };
        _closeButton.Click += (_, _) => Close();
        _activationButton.Click += async (_, _) => await ActivationRequestAsync();
        root.Children.Add(F2Ui.BottomBar(_validateButton, _renewButton, _activationButton, _checkInButton, _uploadButton, _verdictButton, _closeButton));

        var content = new DockPanel();
        _renewNote.TextWrapping = TextWrapping.Wrap;
        _renewNote.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_renewNote, Dock.Top);
        content.Children.Add(_renewNote);

        var modulePanel = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        _moduleRequestHint.TextWrapping = TextWrapping.Wrap;
        _moduleRequestHint.Margin = new Thickness(0, 0, 0, 6);
        modulePanel.Children.Add(_moduleRequestHint);
        var moduleOptions = new WrapPanel();
        foreach (var moduleKey in ModuleMap.PurchasableAddOnModules)
        {
            var choice = new CheckBox
            {
                Tag = moduleKey,
                Margin = new Thickness(0, 0, 14, 6),
                VerticalAlignment = VerticalAlignment.Center
            };
            _moduleChoices.Add((moduleKey, choice));
            moduleOptions.Children.Add(choice);
        }
        modulePanel.Children.Add(moduleOptions);
        _moduleRequestGroup.Content = modulePanel;
        _moduleRequestGroup.Padding = new Thickness(8, 4, 8, 2);
        DockPanel.SetDock(_moduleRequestGroup, Dock.Top);
        content.Children.Add(_moduleRequestGroup);

        content.Children.Add(_info);
        root.Children.Add(content);

        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("License.Title");
        _moduleRequestGroup.Header = T("License.CustomPackage");
        _moduleRequestHint.Text = T("License.CustomPackageHint");
        foreach (var (moduleKey, control) in _moduleChoices)
            control.Content = T($"License.Module.{moduleKey}");
        foreach (var b in new[] { _validateButton, _renewButton, _activationButton, _checkInButton, _uploadButton, _verdictButton, _closeButton })
            if (b.Tag is string key)
                b.Content = T(key);
    }

    private void ShowInfo()
    {
        _info.Items.Clear();
        var license = AppHost.License;
        if (license is null)
        {
            _info.Items.Add(T("License.ServiceUnavailable"));
            return;
        }
        var info = license.Current;
        var device = AppHost.DeviceInfo?.Current;
        _info.Items.Add($"{T("License.Status")}: {info.Status}");
        _info.Items.Add($"{T("License.IsValid")}: {license.IsValid}");
        _info.Items.Add($"{T("License.Key")}: {MaskKey(info.LicenseKey)}");
        _info.Items.Add($"{T("License.HardwareId")}: {info.HardwareId}");
        _info.Items.Add($"{T("License.Expiry")}: {(info.ExpiryDate == DateTime.MaxValue ? "-" : info.ExpiryDate.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture))}");
        _info.Items.Add($"{T("License.ActivatedAt")}: {(info.ActivatedAt?.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) ?? "-")}");
        _info.Items.Add($"{T("License.LastCheck")}: {(info.LastOnlineCheck?.ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) ?? "-")}");
        _info.Items.Add($"{T("License.OfflineMode")}: {info.IsOfflineMode}");
        _info.Items.Add($"{T("License.AllowsOffline")}: {license.AllowsOfflineOperation}");
        if (device is not null)
        {
            _info.Items.Add($"{T("License.Device")}: {device.MachineName} ({device.DeviceId})");
            _info.Items.Add($"{T("License.AppVersion")}: {device.AppVersion}");
        }

        // ---- Licensing build: the live entitlement snapshot ----
        var entitlements = AppHost.Entitlements;
        if (entitlements is not null)
        {
            var snapshot = entitlements.Current;
            _info.Items.Add("—");
            _info.Items.Add($"{T("License.Entitlements")}: {snapshot.Status}");
            _info.Items.Add($"{T("License.Edition")}: {(string.IsNullOrWhiteSpace(snapshot.Edition) ? "-" : snapshot.Edition)}");
            _info.Items.Add($"{T("License.Source")}: {snapshot.Source}");
            _info.Items.Add($"{T("License.Customer")}: {snapshot.CustomerName ?? "-"}");
            _info.Items.Add($"{T("License.LicenseId")}: {snapshot.LicenseId ?? "-"}");
            _info.Items.Add($"{T("License.Modules")}: {(snapshot.Modules.Count == 0 ? "-" : string.Join(", ", snapshot.Modules.OrderBy(m => m, StringComparer.Ordinal)))}");
            _info.Items.Add($"{T("License.Dongle")}: {snapshot.DongleSerial ?? "-"}");
            _info.Items.Add($"{T("LicenseBinding")}: {snapshot.BindingMode}");
            _info.Items.Add($"{T("License.Fingerprint")}: {CollectFingerprintShortId()}");
            _info.Items.Add($"{T("License.Expiry")}: {(snapshot.ExpiresAt?.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture) ?? "-")}");
            _info.Items.Add($"{T("License.GraceEnds")}: {(snapshot.GraceEndsAt?.ToString("yyyy-MM-dd", CultureInfo.CurrentCulture) ?? "-")}");
            _info.Items.Add($"{T("License.MaxUsers")}: {(snapshot.MaxUsers?.ToString(CultureInfo.CurrentCulture) ?? "-")} · {T("License.MaxCompanies")}: {(snapshot.MaxCompanies?.ToString(CultureInfo.CurrentCulture) ?? "-")}");

            // ---- Demo state: 50 entries or invoices, no time limit ----
            if (snapshot.Source == EntitlementSource.Trial)
            {
                var trialEval = AppHost.Entitlements?.EvaluateTrial();
                _info.Items.Add(T("License.TrialVouchersUsed")
                    .Replace("{0}", (trialEval?.DocumentsUsed ?? 0).ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal)
                    .Replace("{1}", TrialStore.DemoDocumentLimit.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal));
            }

            // ---- Licensing build: check-in / server state (study §8) ----
            var checkIn = new CheckInStateStore().Read();
            var configured = SignedTransport.IsConfigured;
            _checkInButton.IsEnabled = configured;
            _uploadButton.IsEnabled = configured;
            _verdictButton.IsEnabled = configured;
            _info.Items.Add("—");
            _info.Items.Add($"{T("License.CheckIn")}: {(configured ? SignedTransport.BaseUrl : T("License.NotConfigured"))}");
            _info.Items.Add($"{T("License.LastReport")}: {(checkIn.LastReportUtc is { } lr ? lr.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) : T("License.Never"))}");
            _info.Items.Add($"{T("License.LastUpload")}: {(checkIn.LastUploadUtc is { } lu ? lu.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture) : T("License.Never"))}");
            _info.Items.Add($"{T("License.ServerCopies")}: {checkIn.ServerCopies.Count}" +
                (checkIn.ServerCopies.Count > 0
                    ? " (" + string.Join(", ", checkIn.ServerCopies.Select(c => c.BackupDateUtc)) + ")"
                    : string.Empty));
            _info.Items.Add($"{T("License.Enforcement")}: {(string.IsNullOrWhiteSpace(checkIn.LastVerdict) ? T("License.NoVerdict") : $"{checkIn.LastVerdict}{(string.IsNullOrWhiteSpace(checkIn.LastVerdictReason) ? string.Empty : " · " + checkIn.LastVerdictReason)}")}");

            _renewNote.Text = entitlements.IsDemoMode ? T("License.ViewOnly") : string.Empty;
            _statusBar.Text = entitlements.IsDemoMode
                ? $"{snapshot.Status} · {T("License.DemoActive")}"
                : snapshot.Status.ToString();
            return;
        }

        _statusBar.Text = info.Status.ToString();
    }

    private static string CollectFingerprintShortId()
    {
        try
        {
            return new FingerprintSvc().Collect().ShortId;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "LicenseWin.Fingerprint");
            return "-";
        }
    }

    private async Task ImportLicenseAsync()
    {
        try
        {
            if (AppState.CurrentUser is not null && !AppHost.Permissions.Has(PermCat.Licensing.Renew))
                throw new InvalidOperationException(T("License.PermissionDenied"));
            if (AppHost.Entitlements is null)
                throw new InvalidOperationException(T("License.ServiceUnavailable"));

            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "ShouTech license (*.dat)|*.dat|All files (*.*)|*.*",
                CheckFileExists = true
            };
            if (dialog.ShowDialog(this) != true)
                return;

            // Per-user license (owner 2026-12-31): ask for the
            // email and small password it was issued to. The
            // service checks them against the file's verifier
            // before accepting; cancelling imports nothing.
            if (!AskCredentials(out var email, out var password))
                return;

            _renewButton.IsEnabled = false;
            try
            {
                await AppHost.Entitlements.ImportLicenseFileAsync(
                    dialog.FileName, email, password);
            }
            finally
            {
                _renewButton.IsEnabled = true;
            }

            ShowInfo();
            _statusBar.Text = T("License.ImportDone");
        }
        catch (AppError appError)
        {
            // Cataloged refusal (e.g. LIC-8007 signature invalid):
            // show the catalog's localized message for the code.
            var info = AppHost.Errors.Resolve(appError.Code);
            MessageBox.Show(this, info.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.LicenseCheckFailed, ex, "LicenseWin.ImportLicense");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Small modal asking the license owner's email
    /// and the small password the company issued for it. Both
    /// may be left empty for an unbound legacy/developer file;
    /// a credential-bound file then refuses in the service.</summary>
    private bool AskCredentials(out string email, out string password)
    {
        email = string.Empty;
        password = string.Empty;
        var emailBox = new TextBox { Margin = new Thickness(0, 2, 0, 8) };
        var passwordBox = new PasswordBox { Margin = new Thickness(0, 2, 0, 8) };
        var ok = new Button { Content = T("Common.Ok"), MinWidth = 90, IsDefault = true };
        var cancel = new Button
        {
            Content = T("Common.Cancel"), MinWidth = 90,
            Margin = new Thickness(8, 0, 0, 0), IsCancel = true
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock
        {
            Text = T("License.CredentialsHint"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 10)
        });
        panel.Children.Add(new TextBlock { Text = T("License.Email") });
        panel.Children.Add(emailBox);
        panel.Children.Add(new TextBlock { Text = T("License.Password") });
        panel.Children.Add(passwordBox);
        panel.Children.Add(buttons);
        var dialog = new Window
        {
            Title = T("License.CredentialsTitle"),
            Owner = this,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = panel
        };
        ok.Click += (_, _) => dialog.DialogResult = true;
        if (dialog.ShowDialog() != true)
            return false;
        email = emailBox.Text.Trim();
        password = passwordBox.Password;
        passwordBox.Clear();
        return true;
    }

    /// <summary>Activation-file flow beside the dongle: build the
    /// signed activation request (fingerprint hashes + company +
    /// requested scope only). With a server configured the user
    /// may send it directly and the signed activation returns
    /// through the verified import; otherwise the request is saved
    /// as a file for the supplier, whose activation file is
    /// imported with the Import button above.</summary>
    private void InitializeModuleChoices()
    {
        var snapshot = AppHost.Entitlements?.Current;
        var licensed = snapshot?.Modules;
        var isTrial = snapshot?.IsTrial == true;
        foreach (var (moduleKey, control) in _moduleChoices)
        {
            var alreadyLicensed = licensed?.Contains(moduleKey) ?? false;
            control.IsChecked = alreadyLicensed;
            control.IsEnabled = isTrial || !alreadyLicensed;
        }
    }

    private async Task ActivationRequestAsync()
    {
        try
        {
            var requestedAddOns = _moduleChoices
                .Where(choice => choice.Control.IsChecked == true)
                .Select(choice => choice.ModuleKey)
                .ToArray();

            if (AppState.CurrentUser is not null && !AppHost.Permissions.Has(PermCat.Licensing.Renew))
                throw new InvalidOperationException(T("License.PermissionDenied"));
            if (AppHost.Entitlements is null)
                throw new InvalidOperationException(T("License.ServiceUnavailable"));

            var activation = new ActivationSvc(
                new InstallationKeyStore(), new FingerprintSvc(), AppHost.Logging);

            if (activation.ServerConfigured)
            {
                var send = DlgSvc.AskYesNoCancel(this, T("License.ActivationRequestAskOnline"), Title);
                if (send == DlgSvc.Choice.Cancel)
                    return;
                if (send == DlgSvc.Choice.Yes)
                {
                    var snapshot = await activation.SendRequestOnlineAsync(AppHost.Entitlements, requestedAddOns);
                    ShowInfo();
                    if (snapshot is not null)
                        _statusBar.Text = T("License.ActivationRequestSent");
                    return;
                }
            }

            var requestJson = await activation.BuildRequestAsync(requestedAddOns);
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "ShouTech activation request (*.streq)|*.streq|All files (*.*)|*.*",
                FileName = "activation-request.streq"
            };
            if (dialog.ShowDialog(this) != true)
                return;
            await System.IO.File.WriteAllTextAsync(dialog.FileName, requestJson);
            _statusBar.Text = T("License.ActivationRequestSaved");
        }
        catch (AppError appError)
        {
            var info = AppHost.Errors.Resolve(appError.Code);
            MessageBox.Show(this, info.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.ActivationRequestInvalid, ex, "LicenseWin.ActivationRequest");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async Task UploadBackupNowAsync()
    {
        try
        {
            var companyCode = AppState.CurrentCompanyCode;
            if (string.IsNullOrWhiteSpace(companyCode))
                return;
            var today = AppClock.LocalNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            await CheckInSvc.Shared.Uploads.UploadTodaysBackupAsync(companyCode, today);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.BackupUploadFailed, ex, "LicenseWin.UploadBackupNow");
        }
        ShowInfo();
    }

    private async Task ValidateOnlineAsync()
    {
        try
        {
            if (AppHost.License is null)
                throw new InvalidOperationException(T("License.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Licensing.Renew) && !AppHost.Permissions.Has(PermCat.Licensing.View))
                throw new InvalidOperationException(T("License.PermissionDenied"));
            _validateButton.IsEnabled = false;
            try
            {
                var status = await AppHost.License.TryOnlineValidationAsync();
                _statusBar.Text = status.ToString();
            }
            finally
            {
                _validateButton.IsEnabled = true;
            }
            ShowInfo();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string MaskKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
            return "-";
        var trimmed = key.Trim();
        return trimmed.Length <= 8
            ? "****"
            : trimmed[..4] + "-****-****-" + trimmed[^4..];
    }
}
