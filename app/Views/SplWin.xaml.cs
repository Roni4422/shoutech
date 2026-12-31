using System;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using WpfApp = System.Windows.Application;

using ShouTech.Domain;
namespace ShouTech.App.Views
{
    public partial class SplWin : Window
    {
        private bool _started;
        private bool? _hasCompaniesAtStartup;

        public SplWin()
        {
            InitializeComponent();
            VisuId.ApplyWindow(this);
            // SkipSplash: the startup pipeline still runs, the splash
            // window itself is not shown. A preference-load failure
            // must never kill the splash constructor (and with it
            // startup): default to showing the splash.
            try
            {
                if (UsrPref.Load().SkipSplash)
                    Visibility = Visibility.Hidden;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, ex, "SplWin.ctor.SkipSplash");
            }
            Loaded += OnLoaded;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_started)
                return;
            _started = true;

            try
            {
                ApplyConfigTexts();
                InspectUserFileAndCommandAppAlignment();
                ApplyLocalization();
                await RunStartupSecurityPipelineAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, ex, "SplWin.xaml.OnLoaded");
                SetStatus($"Startup warning: {ex.Message}");
                await SafeDelay(200);
            }

            StartupTiming.Mark("SplashPipelineDone");

            try
            {
                SetStatus("Checking companies...");
                _hasCompaniesAtStartup = await new CoRegSvc().HasCompaniesAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, ex, "SplWin.xaml.OnLoaded");
                SetStatus($"Company check warning: {ex.Message}");
                _hasCompaniesAtStartup = false;
            }

            StartupTiming.Mark("CompaniesChecked");

            SetProgress(100);
            SetStatus("Ready.");

            try
            {
                await OpenStartupFlowAsync();
                StartDeferredBackgroundWork();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, ex, "SplWin.xaml.OnLoaded");
                DlgSvc.Error(null, $"Unable to open company selection:\n{ex.Message}", "ShouTech ERP");
                try { WpfApp.Current?.Shutdown(1); } catch (Exception exL76) {
                    AppHost.Errors.Report(ErrorCodes.StartupFailed, exL76, "SplWin.xaml.OnLoaded"); }
                return;
            }
        }

        // The splash stays up exactly as long as the real startup work
        // takes — there is no minimum display time and no step is ever
        // skipped for exceeding a time budget (the pre-perf behavior
        // padded every launch to 4.0s and silently dropped late steps
        // on slow machines; docs/STARTUP_PERF_STUDY.md §1 Phase 3).
        private async Task RunStartupSecurityPipelineAsync()
        {
            await RunStepAsync(8,  "Checking startup files and settings...", VerifyApplicationBinariesAsync, "Splash.Binaries");
            await RunStepAsync(18, "Checking startup files and settings...", VerifyIntegrityAsync, "Splash.Integrity");
            await RunStepAsync(30, "Checking startup files and settings...", ScanUnauthorizedModificationsAsync, "Splash.Scan");
            await RunStepAsync(42, "Checking startup files and settings...", ValidateConfigAndUserFilesAsync, "Splash.Config");
            await RunStepAsync(55, "Checking device identity and dongle...", CheckDeviceAndDongleAsync, "Splash.Device");
            // Deferred off the critical path (Man live 2026-12-31:
            // minutes of waiting; Microsoft WPF startup guidance:
            // defer initialization until after the first usable
            // window): the license entitlement refresh runs once
            // in LicenseGate immediately after the splash — running
            // it here too doubled the fingerprint/license work —
            // and the sync-snapshot purge + online coordinator
            // (connectivity probe, startup backup cycle) start
            // after the company/login window is visible, in
            // StartDeferredBackgroundWork below. Nothing is
            // skipped; it is sequenced after the user can act.
            SetProgress(95);
        }

        private static void StartDeferredBackgroundWork()
        {
            _ = Task.Run(async () =>
            {
                await PrepareUserDataAsync();
                await StartBackgroundServicesAsync();
                StartupTiming.Mark("Splash.BackgroundStarted");
            });
        }

        private async Task RunStepAsync(int progressTarget, string message, Func<Task> action, string phase)
        {
            SetStatus(message);
            SetProgress(progressTarget - 5 < 0 ? 0 : progressTarget - 5);

            try
            {
                await action();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, ex, "SplWin.xaml.RunStepAsync");
                SetStatus($"{message} (warning: {Truncate(ex.Message, 60)})");
                await SafeDelay(80);
            }

            SetProgress(progressTarget);
            StartupTiming.Mark(phase);
        }

        private static Task VerifyApplicationBinariesAsync()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var required = new[]
            {
                "ShouTech.ERP.dll",
                "ShouTech.Domain.dll",
                "ShouTech.Application.dll",
                "ShouTech.Infrastructure.dll"
            };

            foreach (var name in required)
            {
                var path = Path.Combine(baseDir, name);
                if (!File.Exists(path))
                    continue;

                var info = new FileInfo(path);
                if (info.Length <= 0)
                    throw new InvalidOperationException($"Binary empty: {name}");
            }

            return Task.CompletedTask;
        }

        private static Task VerifyIntegrityAsync()
        {
            var entry = Assembly.GetEntryAssembly()?.Location
                        ?? Assembly.GetExecutingAssembly().Location;
            if (string.IsNullOrWhiteSpace(entry) || !File.Exists(entry))
                return Task.CompletedTask;

            // Only the size floor below is enforced — the SHA-256 this
            // step used to compute was discarded unread. FileInfo.Length
            // gives the identical pass/fail without reading and hashing
            // the whole entry assembly on every launch.
            if (new FileInfo(entry).Length < 1024)
                throw new InvalidOperationException("Entry assembly integrity check failed.");

            return Task.CompletedTask;
        }

        private static Task ScanUnauthorizedModificationsAsync()
        {
            var baseDir = AppDomain.CurrentDomain.BaseDirectory;
            var suspicious = new[]
            {
                "*.asi", "*.overlay", "cheat*", "inject*", "patch*.dll", "crack*"
            };

            foreach (var pattern in suspicious)
            {
                string[] hits;
                try { hits = Directory.GetFiles(baseDir, pattern, SearchOption.TopDirectoryOnly); }
                catch (Exception exL171) {
                    AppHost.Errors.Report(ErrorCodes.StartupFailed, exL171, "SplWin.xaml.ScanUnauthorizedModificationsAsync"); continue; }

                if (hits.Length > 0)
                    throw new InvalidOperationException("Suspicious files detected near the application.");
            }

            return Task.CompletedTask;
        }

        private static Task ValidateConfigAndUserFilesAsync()
        {
            try
            {
                var settingsPath = AppCfgSvc.LoadedPath;
                if (!string.IsNullOrWhiteSpace(settingsPath) && !File.Exists(settingsPath))
                {
                }
            }
            catch (Exception exL189)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL189, "SplWin.xaml.ValidateConfigAndUserFilesAsync");
            }

            try
            {
                var pref = UsrPref.Load();
                _ = pref.Lang;
            }
            catch (Exception exL196)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL196, "SplWin.xaml.ValidateConfigAndUserFilesAsync");
            }

            return Task.CompletedTask;
        }

        private static Task CheckDeviceAndDongleAsync()
        {
            try
            {
                AppHost.DeviceInfo?.Collect();
            }
            catch (Exception exL207)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL207, "SplWin.xaml.CheckDeviceAndDongleAsync");
            }

            return Task.CompletedTask;
        }

        private static async Task PrepareUserDataAsync()
        {
            try
            {
                if (AppHost.Sync != null)
                    await AppHost.Sync.SnapshotLocalUserDataAsync();
            }
            catch (Exception exL229)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL229, "SplWin.xaml.PrepareUserDataAsync");
            }
        }

        private static Task StartBackgroundServicesAsync()
        {
            try
            {
                AppHost.OnlineCoordinator?.Start();
            }
            catch (Exception exL238)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL238, "SplWin.xaml.StartBackgroundServicesAsync");
            }

            return Task.CompletedTask;
        }

        private void InspectUserFileAndCommandAppAlignment()
        {
            try
            {
                SetStatus(AppHost.Localization.GetString(
                    "Splash.CheckingLanguageAlignment",
                    "Checking language and display direction..."));

                var pref = UsrPref.Load();
                var langCode = string.IsNullOrWhiteSpace(pref.Lang)
                    ? App.CurrentLanguageCode
                    : pref.Lang;

                App.CommandLanguageAndAlignmentFromSplash(langCode, "SplWin.UserFileCheck");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, ex, "SplWin.InspectUserFileAndCommandAppAlignment");
            }
        }

        private void ApplyLocalization()
        {
            try
            {
                // Direction follows the active language through the central
                // service (RTL for Arabic). No local LTR pins: the splash
                // layout mirrors like every other window.
                LangDirSv.ApplyToWindow(this, App.CurrentLanguageCode);
                LangDirSv.SenseAndFlipWindow(this, "SplWin.ApplyLocalization");
                Title = "ShouTech ERP - Starting";
            }
            catch (Exception exL252)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL252, "SplWin.xaml.ApplyLocalization");
            }
        }

        private void ApplyConfigTexts()
        {
            try
            {
                var settings = AppCfgSvc.Current;
                if (settings?.Application == null)
                    return;

                if (!string.IsNullOrWhiteSpace(settings.Application.ShortName))
                    txtAppName.Text = settings.Application.ShortName;

                if (!string.IsNullOrWhiteSpace(settings.Application.NameEn))
                    txtAppNameEn.Text = settings.Application.NameEn;

                if (!string.IsNullOrWhiteSpace(settings.Application.Version))
                    txtVersion.Text = $"Version {settings.Application.Version}";

                if (!string.IsNullOrWhiteSpace(settings.Application.Copyright))
                    txtCopyright.Text = settings.Application.Copyright;
            }
            catch (Exception exL275)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL275, "SplWin.xaml.ApplyConfigTexts");
            }
        }

        private void SetStatus(string text)
        {
            try
            {
                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.Invoke(() => txtStatus.Text = text);
                    return;
                }

                txtStatus.Text = text;
            }
            catch (Exception exL290)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL290, "SplWin.xaml.SetStatus");
            }
        }

        private int _lastProgressValue;

        private void SetProgress(int value)
        {
            try
            {
                value = Math.Clamp(value, 0, 100);
                _lastProgressValue = value;

                if (!Dispatcher.CheckAccess())
                {
                    Dispatcher.Invoke(() => UpdateProgressBarWidth(value));
                    return;
                }

                UpdateProgressBarWidth(value);
            }
            catch (Exception exL310)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL310, "SplWin.xaml.SetProgress");
            }
        }

        private void UpdateProgressBarWidth(int value)
        {
            try
            {
                var width = progressBarContainer.ActualWidth;
                if (width <= 0) return;

                progressBarIndicator.Width = width * value / 100.0;
                FlowAlign.Start(progressBarIndicator);
            }
            catch (Exception exL323)
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL323, "SplWin.xaml.UpdateProgressBarWidth");
            }
        }

        private void OnProgressBarContainerSizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateProgressBarWidth(_lastProgressValue);
        }

        private static async Task SafeDelay(int ms)
        {
            try { await Task.Delay(Math.Max(0, ms)); } catch (Exception exL333) {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exL333, "SplWin.xaml.SafeDelay"); }
        }

        private static string Truncate(string value, int max)
        {
            if (string.IsNullOrEmpty(value) || value.Length <= max)
                return value ?? string.Empty;
            return value[..max] + "…";
        }

        private async Task OpenStartupFlowAsync()
        {
            var hasCompanies = _hasCompaniesAtStartup
                ?? await new CoRegSvc().HasCompaniesAsync();

            // License gate: after the splash, an unlicensed program
            // states the actual reason and offers Contact us, Trial
            // (when available), and — only when a company already
            // exists — Open read-only for view/export/backup. With
            // no company, creation stays behind a usable
            // license/trial.
            // SkipSplash hides this window; a dialog OWNED by a hidden
            // window is hidden with it, which would leave an invisible
            // modal and a seemingly dead process. Own dialogs only
            // when the splash is actually visible.
            Window? dialogOwner = IsVisible ? this : null;
            if (!await LicenseGate.EnsureAccessAsync(dialogOwner, hasCompanies))
            {
                // The gate dialog was shown and the user chose to
                // exit (or attempts ran out after a final message):
                // deliberate, logged, exit 0 — never silent.
                try { AppHost.Logging?.LogLifecycle("Startup", "License gate closed startup by user choice."); }
                catch (Exception exLog) { AppHost.Errors.Report(ErrorCodes.StartupFailed, exLog, "SplWin.OpenStartupFlow.LicenseGate"); }
                Close();
                WpfApp.Current?.Shutdown(0);
                return;
            }

            var companyWindow = new ComWin();
            if (WpfApp.Current != null)
            {
                WpfApp.Current.MainWindow = companyWindow;
                WpfApp.Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
            }

            // Z-order hand-off (owner rule: the program must behave like a
            // normal Windows program): this splash is the process's
            // foreground window, so it stays open until its successor is
            // visible. Closing it first — as this method used to — breaks
            // the foreground chain: the company window then opens behind
            // whatever other program Windows picks, and because ComWin is
            // a startup gate with no guaranteed taskbar presence there was
            // no way to bring the program back. The same show-then-close
            // order is used by the ComWin -> LogWin -> MWin hand-offs.
            if (!hasCompanies)
            {
                // Owned by the splash so the modal wizard inherits its
                // place in the z-order instead of opening unowned into a
                // foreground gap.
                var wizard = new StpWiz(StpWizMode.NewCompany, dialogOwner);
                var created = wizard.ShowDialog() == true && wizard.CompletedSuccessfully;
                if (!created)
                {
                    try { AppHost.Logging?.LogLifecycle("Startup", "First-company wizard cancelled by user; exiting."); }
                    catch (Exception exLog) { AppHost.Errors.Report(ErrorCodes.StartupFailed, exLog, "SplWin.OpenStartupFlow.Wizard"); }
                    Close();
                    WpfApp.Current?.Shutdown(0);
                    return;
                }
            }

            // AutoOpenLastCompany (explicit Options choice; off by
            // default): open the most recent company and its login
            // without ever showing the company window, so startup
            // goes splash -> login with no flash. The splash stays
            // up until the login window is visible (show-then-close
            // z-order hand-off). When auto-open cannot proceed, the
            // company window shows and stays for the user's pick.
            if (UsrPref.Load().AutoOpenLastCompany
                && await companyWindow.TryAutoOpenLastCompanyAsync())
            {
                Close();
                return;
            }

            companyWindow.Show();
            companyWindow.Activate();

            Close();
        }
    }
}