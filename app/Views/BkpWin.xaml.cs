using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.App.Configuration;
using ShouTech.App.Localization;
using ShouTech.App.ViewModels;
using WpfApp = System.Windows.Application;

using ShouTech.Domain;
namespace ShouTech.App.Views;

/// <summary>
/// Backup window: freezes the main shell, closes secondary windows, creates STB mirror,
/// then restores UI life and rebuilds the dynamic backup index.
/// </summary>
public partial class BkpWin : BaseWin
{
    private readonly ObservableCollection<BkpRow> _items = new();
    private bool _busy;
    private bool _shellFrozenByUs;

    public event EventHandler? BackupSucceeded;

    public BkpWin()
    {
        InitializeComponent();
        VisuId.ApplyWindow(this);
        lstBackups.ItemsSource = _items;
        Loaded += async (_, _) =>
        {
            ApplyLanguage();
            // Dynamic index every time the window opens or is shown again
            await RebuildIndexAsync();
        };
        IsVisibleChanged += async (_, e) =>
        {
            if (IsVisible && e.NewValue is true && !_busy)
                await RebuildIndexAsync();
        };
    }

    private static string CompanyCode => AppState.CurrentCompanyCode?.Trim() ?? string.Empty;

    /// <summary>Localized string from Resources/Lang/*.json under Backup.*</summary>
    private static string L(string key, string fallback = "")
        => AppHost.Localization.GetString(
            "Backup." + key,
            string.IsNullOrEmpty(fallback) ? key : fallback);

    private static string Lf(string key, string fallback, params object[] args)
    {
        var fmt = L(key, fallback);
        try { return string.Format(System.Globalization.CultureInfo.CurrentCulture, fmt, args); }
        catch (Exception exL61) {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL61, "BkpWin.xaml.Lf"); return fmt; }
    }

    protected override void ApplyLocalizedText() => ApplyLanguage();

    private void ApplyLanguage()
    {
        // Direction comes from the central mechanism (VisuId.ApplyWindow in
        // the constructor applies LangDirSv with the current language, the
        // App Loaded class handler re-applies it, and a live language switch
        // sweeps all open windows). This method only refreshes texts.
        Title = L("Title", "Backup");
        txtTitle.Text = Title;
        txtCompany.Text = Lf("CompanyLine", "Company: {0}  |  Code: {1}",
            AppState.CurrentCompanyDisplayName ?? "", CompanyCode);
        txtInfo.Text = L("Info", "Encrypted STB mirror of the current company (database, users, preferences).");
        txtNotesLabel.Text = L("NoteLabel", "Backup note:");
        txtNotes.ToolTip = L("NoteTooltip", "Example: before delete the app");
        btnCreate.Content = L("CreateNow", "Create backup now");
        btnOpenFolder.Content = L("OpenFolder", "Open folder");
        btnRefresh.Content = L("Refresh", "Refresh");
        btnRestore.Content = L("RestoreSelected", "Restore selected");
        btnDrill.Content = L("Drill", "Test restore");
        btnExportKey.Content = L("ExportRecoveryKey", "Export recovery key");
        btnImportKey.Content = L("ImportRecoveryKey", "Import recovery key");
        btnClose.Content = L("Close", "Close");
        txtProvider.Text = Lf("ProviderLine", "Format: STB  |  Provider: {0}", DatabaseRuntime.GetProvider());
        colName.Header = L("ColName", "Backup name");
        colDate.Header = L("ColDate", "Created");
        colSize.Header = L("ColSize", "Size");
        colStatus.Header = L("ColStatus", "Status");
    }

    /// <summary>
    /// Dynamic index: scan backup folder and list all .stb packages for the current company.
    /// </summary>
    private async Task RebuildIndexAsync(string? verifiedFilePath = null)
    {
        if (_busy)
            return;

        if (string.IsNullOrWhiteSpace(CompanyCode))
        {
            _items.Clear();
            txtStatus.Text = L("NoCompany", "No company is currently selected.");
            return;
        }

        try
        {
            SetBusy(true, freezeShell: false);
            txtStatus.Text = L("Indexing", "Indexing backups...");

            await Task.Yield();

            _items.Clear();
            var files = AppHost.Backup.ListBackups(CompanyCode);
            foreach (var item in files)
            {
                var row = new BkpRow(item);
                // Default display status for list (not yet checked this session)
                if (string.IsNullOrWhiteSpace(row.Status) || row.Status == "NotValidated")
                    row.Status = L("StatusNotChecked", "Not checked");

                if (!string.IsNullOrWhiteSpace(verifiedFilePath)
                    && string.Equals(row.FilePath, verifiedFilePath, StringComparison.OrdinalIgnoreCase))
                {
                    row.IsValid = true;
                    row.Status = L("StatusValid", "Valid");
                }

                _items.Add(row);
            }
            LogBackup($"Index rebuilt. Company={CompanyCode}; Count={files.Count}");

            txtStatus.Text = Lf("IndexedCount", "{0} backup(s) indexed", _items.Count);
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogError("BkpWin", "Failed to index backups.", ex);
            txtStatus.Text = L("IndexFailed", "Could not index backups.");
        }
        finally
        {
            SetBusy(false, freezeShell: false);
        }
    }

    private async void Create_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || string.IsNullOrWhiteSpace(CompanyCode))
            return;

        if (!AppHost.Permissions.Has(PermCat.Backup.Create))
        {
            AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "BkpWin.Create_Click");
            MessageBox.Show(this,
                L("PermissionDenied", "You do not have permission to perform this backup operation (BACKUP.CREATE)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var notes = (txtNotes.Text ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(notes))
        {
            notes = L("DefaultNote", "manual backup");
        }

        // Pre-flight: warn that secondary windows will close and main shell will freeze
        if (!ConfirmIsolateForSnapshot(isRestore: false))
        {
            LogBackup($"Create cancelled by user. Company={CompanyCode}");
            return;
        }

        string? createdPath = null;
        var succeeded = false;
        string? errorMessage = null;

        LogBackup(
            "Create started. Company=" +
            CompanyCode +
            "; Notes=" +
            notes +
            "; User=" +
            (AppState.CurrentUser?.Username ?? "-"));

        try
        {
            IsolateForSnapshot();

            LogBackup(
                "Shell isolated: secondary windows closed, main window frozen; " +
                "DB session will be suspended for consistent snapshot.");

            SetBusy(true, freezeShell: true);
            txtStatus.Text = L(
                "Creating",
                "Creating encrypted mirror of company data...");

            // Allow UI to paint freeze state
            await Task.Delay(120);
            await Dispatcher.InvokeAsync(
                () => { },
                System.Windows.Threading.DispatcherPriority.Background);

            createdPath = await AppHost.Backup.CreateBackupAsync(
                CompanyCode,
				notes);

            // Post-verify: file exists and validates as ShouTech STB
            if (string.IsNullOrWhiteSpace(createdPath) ||
                !File.Exists(createdPath))
            {
                errorMessage = L(
                    "FileNotFoundAfterCreate",
                    "Backup file was not found after creation.");
            }
            else
            {
                var valid = await AppHost.Backup.ValidateBackupAsync(
                    createdPath);

                if (!valid)
                {
                    errorMessage = L(
                        "CreateButInvalid",
                        "Backup was written but integrity validation failed.");
                }
                else
                {
                    succeeded = true;

                    LogBackup(
                        $"Create verified OK. Path={createdPath}");
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BkpWin.xaml.Create_Click");
            LogBackupError(
                "Backup creation failed.",
                ex);

            errorMessage = ex.Message;
            succeeded = false;
        }
        finally
        {
            ReleaseIsolation();

            LogBackup(
                "Shell released: main window unfrozen; database session resumed.");

            SetBusy(false, freezeShell: false);
        }

        if (succeeded)
        {
            LogBackup(
                $"Create SUCCESS. Company={CompanyCode}; " +
                $"File={Path.GetFileName(createdPath)}");

            MessageBox.Show(
                L(
                    "CreateSuccess",
                    "Backup completed successfully"),
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            txtNotes.Text = string.Empty;

            // First-backup escrow warning: until a recovery key is
            // exported, every backup depends on this Windows profile.
            if (BackupKeyProvider.RecoveryExportPending
                && DlgSvc.ConfirmWarning(this,
                    L("RecoveryWarn",
                        "Important: backups can only be restored under this Windows user profile until you export the backup recovery key and keep it somewhere safe. Export the recovery key now?"),
                    Title))
            {
                ExportKey_Click(this, new RoutedEventArgs());
            }

            // Notify the exit workflow only after the STB package
            // has been created and integrity-validated successfully.
            BackupSucceeded?.Invoke(this, EventArgs.Empty);
        }
        else
        {
            LogBackup(
                "Create FAILED. Company=" +
                CompanyCode +
                "; Reason=" +
                (errorMessage ?? "unknown"));

            MessageBox.Show(
                Lf(
                    "CreateFailed",
                    "Backup failed.\n\n{0}",
                    errorMessage ??
                    L(
                        "UnknownError",
                        "Unknown error.")),
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        // Window returns to a fresh state with a live index
        await RebuildIndexAsync(
            succeeded ? createdPath : null);

        try
        {
            Activate();
            Focus();
        }
        catch (Exception exL293)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL293, "BkpWin.xaml.Create_Click");
            // Ignore activation failures.
        }
    }


    /// <summary>
    /// Real restore drill for the selected backup: restores it into a
    /// temporary database and compares journal/document control totals
    /// with the package and the live company. Non-destructive — the
    /// shell is not frozen, no windows close, live data is only read —
    /// so the user can prove a backup restorable at any time.
    /// </summary>
    private async void Drill_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (!AppHost.Permissions.Has(PermCat.Backup.Verify))
        {
            AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "BkpWin.Drill_Click");
            MessageBox.Show(this,
                L("PermissionDenied", "You do not have permission to perform this backup operation (BACKUP.VERIFY)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (lstBackups.SelectedItem is not BkpRow row)
        {
            MessageBox.Show(
                L("SelectBackup", "Please select a backup from the list."),
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        LogBackup($"Restore drill started. Company={CompanyCode}; File={row.FileName}");
        try
        {
            SetBusy(true, freezeShell: false);
            txtStatus.Text = L("DrillRunning",
                "Testing restore into a temporary database...");

            var result = await AppHost.Backup.RunRestoreDrillAsync(row.FilePath);

            row.IsValid = result.Success;
            row.Status = result.Success
                ? L("StatusValid", "Valid")
                : L("StatusRejected", "Rejected");
            lstBackups.Items.Refresh();

            var details = Lf("DrillDetails",
                "Journal entries: {0}  |  Journal lines: {1}\nDebit: {2}  |  Credit: {3}\nSales documents: {4}  |  Sales total: {5}\nPurchase documents: {6}  |  Purchase total: {7}\nMatches live company now: {8}",
                result.Restored.JournalEntries,
                result.Restored.JournalLines,
                result.Restored.JournalDebit.ToString("0.00", CultureInfo.InvariantCulture),
                result.Restored.JournalCredit.ToString("0.00", CultureInfo.InvariantCulture),
                result.Restored.SalesDocuments,
                result.Restored.SalesTotal.ToString("0.00", CultureInfo.InvariantCulture),
                result.Restored.PurchaseDocuments,
                result.Restored.PurchaseTotal.ToString("0.00", CultureInfo.InvariantCulture),
                result.RestoredMatchesSource
                    ? L("Yes", "Yes")
                    : L("No", "No"));

            if (result.Success)
            {
                LogBackup($"Restore drill PASSED. File={row.FileName}; {result.Restored}; " +
                          $"matchesSource={result.RestoredMatchesSource}; tempCleanedUp={result.TempCleanedUp}");
                txtStatus.Text = L("DrillSuccess", "Restore test passed.");
                MessageBox.Show(this,
                    Lf("DrillSuccessBody",
                        "Restore test passed.\n\nThe backup was restored into a temporary database, passed integrity checks, and its totals match the backup.\n\n{0}",
                        details),
                    Title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                LogBackup($"Restore drill FAILED. File={row.FileName}; {result.Message}");
                txtStatus.Text = L("DrillFailed", "Restore test failed.");
                MessageBox.Show(this,
                    Lf("DrillFailedBody",
                        "Restore test failed.\n\n{0}\n\nDo not rely on this backup. Current company data was not changed.",
                        result.Message),
                    Title, MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "BkpWin.xaml.Drill_Click");
            LogBackupError("Restore drill failed.", ex);
            txtStatus.Text = L("DrillFailed", "Restore test failed.");
            MessageBox.Show(this,
                Lf("DrillFailedBody",
                    "Restore test failed.\n\n{0}\n\nDo not rely on this backup. Current company data was not changed.",
                    ex.Message),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            SetBusy(false, freezeShell: false);
        }
    }

    private async void Restore_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (!AppHost.Permissions.Has(PermCat.Backup.Restore))
        {
            AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "BkpWin.Restore_Click");
            MessageBox.Show(this,
                L("PermissionDenied", "You do not have permission to perform this backup operation (BACKUP.RESTORE)."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (lstBackups.SelectedItem is not BkpRow row)
        {
            MessageBox.Show(
                L("SelectBackup", "Please select a backup from the list."),
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        if (!ConfirmIsolateForSnapshot(isRestore: true, backupName: row.FileName))
        {
            LogBackup($"Restore cancelled by user. File={row.FileName}");
            return;
        }

        var succeeded = false;
        string? errorMessage = null;

        LogBackup($"Restore started. Company={CompanyCode}; File={row.FileName}; Path={row.FilePath}");
        AppHost.Logging.LogOperation("Restore", "START", $"Company={CompanyCode}; File={row.FileName}");

        try
        {
            IsolateForSnapshot();
            AppHost.Logging.LogOperation("Restore", "ISOLATED", "Secondary windows closed; main shell frozen.");
            LogBackup("Shell isolated for restore: secondary windows closed, main window frozen; DB session will be suspended.");
            SetBusy(true, freezeShell: true);
            txtStatus.Text = L("Validating", "Validating backup identity and integrity...");

            await Task.Delay(120);

            var detailed = await AppHost.Backup.ValidateBackupDetailedAsync(row.FilePath);
            if (!detailed.IsValid)
            {
                row.IsValid = false;
                row.Status = L("StatusRejected", "Rejected");
                lstBackups.Items.Refresh();
                errorMessage = detailed.FailureReason
                    ?? (L("ValidationFailed", "Backup validation failed."));
            }
            else
            {
                row.IsValid = true;
                row.Status = L("StatusValid", "Valid");
                lstBackups.Items.Refresh();

                txtStatus.Text = L("Restoring", "Verified — decrypting and adopting mirror...");

                AppHost.Logging.LogOperation("Restore", "VALIDATED", $"File={row.FileName}");
                await AppHost.Backup.RestoreBackupAsync(row.FilePath);
                succeeded = true;
                AppHost.Logging.LogOperation("Restore", "ADOPTED", $"File={row.FileName}");
                LogBackup($"Restore adopted OK. File={row.FileName}");
            }
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogOperation("Restore", "FAILED", ex.Message);
            LogBackupError("Backup restore failed.", ex);
            errorMessage = ex.Message;
            succeeded = false;
        }
        finally
        {
            // Success hands off to a new login session. Failure deliberately keeps
            // the company session closed and leaves the main shell in recovery mode.
            if (succeeded)
            {
                ReleaseIsolation();
                LogBackup("Restore succeeded: shell isolation released for login handoff.");
            }
            else
            {
                try
                {
                    var main = WpfApp.Current?.Windows.OfType<MWin>().FirstOrDefault();
                    main?.EnterRestoreRecoveryMode();
                }
                catch (Exception ex)
                {
                    AppHost.Logging.LogError("BkpWin", "Failed to enter restore recovery mode.", ex);
                }
                LogBackup("Restore failed: company session remains closed; shell stays in recovery mode.");
            }
            SetBusy(false, freezeShell: false);
        }

        if (succeeded)
        {
            LogBackup($"Restore SUCCESS. Company={CompanyCode}; File={row.FileName} — opening login.");
            MessageBox.Show(
                L("RestoreSuccess", "Restore completed successfully.\n\nThe login window will open for the restored company."),
                Title,
                MessageBoxButton.OK,
                MessageBoxImage.Information);

            OpenLoginAfterRestore();
            return;
        }

        LogBackup("Restore FAILED. Company=" + CompanyCode + "; File=" + row.FileName + "; Reason=" + (errorMessage ?? "unknown"));
        MessageBox.Show(
            Lf("RestoreFailed", "Restore failed.\n\n{0}\n\nCurrent company data was not replaced.", errorMessage ?? L("UnknownError", "Unknown error.")),
            Title,
            MessageBoxButton.OK,
            MessageBoxImage.Error);

        AppHost.Logging.LogOperation("Restore", "RECOVERY_MODE", "Main shell remains open and frozen; restore window stays available for diagnostics.");
        // Keep this window open after failure so the user can inspect the
        // operation status/log and explicitly close it. The main shell remains
        // in RestoreRecoveryMode as required by the restore state machine.
    }

    /// <summary>
    /// Small confirmation window: secondary windows will close and main shell will freeze.
    /// </summary>
    private bool ConfirmIsolateForSnapshot(bool isRestore, string? backupName = null)
    {
        var secondaryCount = CountSecondaryWindows();
        string secondary = secondaryCount > 0
            ? Lf("OpenSecondaryCount", "Open secondary windows: {0}\n\n", secondaryCount)
            : string.Empty;

        string body;
        if (isRestore)
        {
            var nameBlock = string.IsNullOrWhiteSpace(backupName) ? string.Empty : backupName + "\n\n";
            body = Lf("ConfirmRestore",
                "Restore encrypted backup?\n\n{0}To avoid conflicts with open operations:\n• All secondary windows will be closed\n• The main window will be frozen until the operation finishes\n• The current database session will be closed, then reopened after restore\n• The package will be verified as ShouTech, then adopted\n\n{1}Continue?",
                nameBlock, secondary);
        }
        else
        {
            body = Lf("ConfirmCreate",
                "Create a full encrypted company mirror (STB)?\n\nTo avoid conflicts with open operations:\n• All secondary windows will be closed\n• The main window will be frozen until the backup finishes\n• The current database session will be closed for a consistent snapshot, then reopened\n• A verified encrypted package will be written\n\n{0}Continue?",
                secondary);
        }

        return DlgSvc.ConfirmWarning(this, body, Title);
    }

    private static int CountSecondaryWindows()
    {
        try
        {
            return WpfApp.Current?.Windows
                .OfType<Window>()
                .Count(w => w != null
                            && w.IsVisible
                            && w is not MWin
                            && w is not BkpWin
                            && w is not LogWin) ?? 0;
        }
        catch (Exception exL464)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL464, "BkpWin.xaml.CountSecondaryWindows");
            return 0;
        }
    }

    /// <summary>
    /// Close secondary windows and freeze main shell so no concurrent company work runs during snapshot.
    /// </summary>
    private void IsolateForSnapshot()
    {
        CloseSecondaryWindows();
        FreezeMainShell();
    }

    private void ReleaseIsolation()
    {
        UnfreezeMainShell();
    }

    private void CloseSecondaryWindows()
    {
        try
        {
            var windows = WpfApp.Current?.Windows.OfType<Window>().ToList() ?? new System.Collections.Generic.List<Window>();
            foreach (var w in windows)
            {
                if (w == null || ReferenceEquals(w, this))
                    continue;
                if (w is MWin || w is LogWin || w is BkpWin)
                    continue;
                if (!w.IsVisible)
                    continue;
                try
                {
                    w.Close();
                }
                catch (Exception ex)
                {
                    AppHost.Logging.LogError("BkpWin", $"Failed to close secondary window {w.GetType().Name}", ex);
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogError("BkpWin", "CloseSecondaryWindows failed", ex);
        }
    }

    private void FreezeMainShell()
    {
        try
        {
            var main = WpfApp.Current?.Windows.OfType<MWin>().FirstOrDefault(w => w.IsVisible)
                       ?? WpfApp.Current?.MainWindow as MWin;
            if (main == null)
                return;

            if (main.DataContext is MainShVM vm)
            {
                try { vm.FreezeForCompanySwitch(); }
                catch (Exception exL525)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL525, "BkpWin.xaml.FreezeMainShell");
                    try { main.FreezeForCompanySwitch(); } catch (Exception exL527) {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL527, "BkpWin.xaml.FreezeMainShell"); /* ignore */ }
                }
            }
            else
            {
                try { main.FreezeForCompanySwitch(); } catch (Exception exL532) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL532, "BkpWin.xaml.FreezeMainShell"); /* ignore */ }
            }

            main.IsEnabled = false;
            _shellFrozenByUs = true;
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogError("BkpWin", "FreezeMainShell failed", ex);
        }
    }

    private void UnfreezeMainShell()
    {
        if (!_shellFrozenByUs)
            return;

        try
        {
            var main = WpfApp.Current?.Windows.OfType<MWin>().FirstOrDefault()
                       ?? WpfApp.Current?.MainWindow as MWin;
            if (main == null)
            {
                _shellFrozenByUs = false;
                return;
            }

            main.IsEnabled = true;
            if (main.DataContext is MainShVM vm)
            {
                try { vm.UnfreezeAfterCompanyLogin(); }
                catch (Exception exL563)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL563, "BkpWin.xaml.UnfreezeMainShell");
                    try { main.UnfreezeAfterCompanyLogin(); } catch (Exception exL565) {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL565, "BkpWin.xaml.UnfreezeMainShell"); /* ignore */ }
                }
            }
            else
            {
                try { main.UnfreezeAfterCompanyLogin(); } catch (Exception exL570) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL570, "BkpWin.xaml.UnfreezeMainShell"); /* ignore */ }
            }

            try { main.Activate(); } catch (Exception exL573) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL573, "BkpWin.xaml.UnfreezeMainShell"); /* ignore */ }
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogError("BkpWin", "UnfreezeMainShell failed", ex);
        }
        finally
        {
            _shellFrozenByUs = false;
        }
    }

    /// <summary>
    /// Clear session and open company selection / login after successful restore.
    /// </summary>
    private void OpenLoginAfterRestore()
    {
        try
        {
            AppHost.Logging.LogOperation("Restore", "LOGIN_HANDOFF_START", "Preparing fresh login for restored company.");

            AppState.CurrentUser = null;
            var code = AppState.CurrentCompanyCode;
            var name = AppState.CurrentCompanyName;
            var nameEn = AppState.CurrentCompanyNameEn;

            // IMPORTANT: never close the only live shell while ShutdownMode is
            // OnMainWindowClose. Keep the shell alive, frozen, and hand it to
            // LogWin as the inactive main window. This prevents restore from
            // terminating the entire process.
            WpfApp.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var main = WpfApp.Current.Windows.OfType<MWin>().FirstOrDefault(w => w.IsVisible)
                       ?? WpfApp.Current.MainWindow as MWin;
            if (main == null)
                throw new InvalidOperationException("Main shell was not found during restore login handoff.");

            main.IsEnabled = false;
            AppState.InactiveMainWindow = main;

            AppState.SetCompany(code, name, nameEn);
            WpfApp.Current.Properties["SelectedCompany"] = code ?? string.Empty;

            var loginWindow = new LogWin
            {
                Owner = main,
                WindowStartupLocation = WindowStartupLocation.CenterScreen
            };

            // Main shell stays alive. Login owns the handoff; on successful
            // authentication LogWin reactivates the same shell.
            WpfApp.Current.MainWindow = main;
            loginWindow.Show();
            loginWindow.Activate();
            loginWindow.Focus();

            AppHost.Logging.LogOperation("Restore", "LOGIN_HANDOFF_READY", $"Company={code}; LoginWindow={loginWindow.GetType().Name}");
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogOperation("Restore", "LOGIN_HANDOFF_FAILED", ex.Message);
            AppHost.Logging.LogError("BkpWin", "Failed to open login after restore.", ex);
            MessageBox.Show(ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }


    // ── Backup recovery key (escrow) ──────────────────────────────
    // The package key is bound to this Windows profile; the exported
    // recovery key file (password-protected) is how backups restore
    // on a new machine/user. Gated by BACKUP.RESTORE: holding the key
    // is equivalent to being able to restore.

    private bool RequireRecoveryPermission()
    {
        if (AppHost.Permissions.Has(PermCat.Backup.Restore))
            return true;
        AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "BkpWin.RecoveryKey");
        MessageBox.Show(this,
            L("PermissionDenied", "You do not have permission to perform this backup operation (BACKUP.RESTORE)."),
            Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void ExportKey_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !RequireRecoveryPermission())
            return;
        try
        {
            var password = PromptRecoveryPassword(
                L("RecoveryPasswordPrompt",
                    "Choose a recovery password (at least 8 characters)."),
                confirm: true);
            if (password is null)
                return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = L("RecoveryFileFilter",
                    "ShouTech backup recovery key (*.stbk)|*.stbk|All files (*.*)|*.*"),
                FileName = "ShouTech-Backup-Recovery-Key.stbk",
                Title = L("ExportRecoveryKey", "Export recovery key"),
            };
            if (dialog.ShowDialog(this) != true)
                return;
            BackupKeyProvider.ExportRecoveryKey(dialog.FileName, password);
            LogBackup($"Recovery key exported. Fingerprint={BackupKeyProvider.KeyFingerprint()}");
            MessageBox.Show(this,
                Lf("RecoveryExported",
                    "Backup recovery key exported. Key fingerprint: {0}.",
                    BackupKeyProvider.KeyFingerprint()),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.BackupRecoveryKeyInvalid, ex,
                "BkpWin.ExportKey_Click");
            MessageBox.Show(this,
                Lf("RecoveryFailed", "Recovery key operation failed.\n\n{0}", ex.Message),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ImportKey_Click(object sender, RoutedEventArgs e)
    {
        if (_busy || !RequireRecoveryPermission())
            return;
        try
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = L("RecoveryFileFilter",
                    "ShouTech backup recovery key (*.stbk)|*.stbk|All files (*.*)|*.*"),
                Title = L("ImportRecoveryKey", "Import recovery key"),
            };
            if (dialog.ShowDialog(this) != true)
                return;
            var password = PromptRecoveryPassword(
                L("RecoveryEnterPassword",
                    "Enter the recovery password for this recovery key file."),
                confirm: false);
            if (password is null)
                return;
            var imported = BackupKeyProvider.ImportRecoveryKey(
                dialog.FileName, password, replaceDifferentKey: false);
            if (!imported)
            {
                if (!DlgSvc.ConfirmWarning(this,
                        L("RecoveryReplaceConfirm",
                            "A different backup key already exists on this computer. Replace it with the imported recovery key?"),
                        Title))
                    return;
                imported = BackupKeyProvider.ImportRecoveryKey(
                    dialog.FileName, password, replaceDifferentKey: true);
            }
            if (!imported)
                return;
            LogBackup($"Recovery key imported. Fingerprint={BackupKeyProvider.KeyFingerprint()}");
            MessageBox.Show(this,
                Lf("RecoveryImported",
                    "Backup recovery key imported. Key fingerprint: {0}.",
                    BackupKeyProvider.KeyFingerprint()),
                Title, MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.BackupRecoveryKeyInvalid, ex,
                "BkpWin.ImportKey_Click");
            MessageBox.Show(this,
                Lf("RecoveryFailed", "Recovery key operation failed.\n\n{0}", ex.Message),
                Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Small modal password prompt for the recovery key.
    /// Returns null when cancelled. The password is never logged.</summary>
    private string? PromptRecoveryPassword(string prompt, bool confirm)
    {
        var passwordBox = new PasswordBox { Margin = new Thickness(0, 8, 0, 0) };
        var confirmBox = new PasswordBox { Margin = new Thickness(0, 8, 0, 0) };
        var panel = new StackPanel { Margin = new Thickness(14) };
        panel.Children.Add(new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(passwordBox);
        if (confirm)
        {
            panel.Children.Add(new TextBlock
            {
                Text = L("RecoveryPasswordConfirmPrompt", "Repeat the recovery password."),
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 10, 0, 0),
            });
            panel.Children.Add(confirmBox);
        }
        var ok = new Button
        {
            Content = L("Yes", "OK"),
            MinWidth = 88,
            Margin = new Thickness(0, 12, 8, 0),
            IsDefault = true,
        };
        var cancel = new Button
        {
            Content = L("Close", "Cancel"),
            MinWidth = 88,
            Margin = new Thickness(0, 12, 0, 0),
            IsCancel = true,
        };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
        };
        FlowAlign.End(buttons);
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        var window = new Window
        {
            Title = Title,
            Owner = this,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            FlowDirection = FlowDirection,
            Content = panel,
        };
        ok.Click += (_, _) => window.DialogResult = true;
        passwordBox.Focus();
        if (window.ShowDialog() != true)
            return null;
        var password = passwordBox.Password;
        if (confirm && password.Length < BackupKeyStore.MinRecoveryPasswordLength)
        {
            MessageBox.Show(this,
                L("RecoveryPasswordTooShort",
                    "The recovery password must be at least 8 characters."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        if (confirm && password != confirmBox.Password)
        {
            MessageBox.Show(this,
                L("RecoveryPasswordMismatch", "The recovery passwords do not match."),
                Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            return null;
        }
        return password;
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(CompanyCode))
            return;

        try
        {
            var path = AppHost.Backup.GetBackupDirectory(CompanyCode);
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogError("BkpWin", "Failed to open backup directory.", ex);
            MessageBox.Show(ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RebuildIndexAsync();

    private static void LogBackup(string message) =>
        AppHost.Logging.LogInfo("BkpWin", message);

    private static void LogBackupError(string message, Exception? ex = null) =>
        AppHost.Logging.LogError("BkpWin", message, ex);

    private void Close_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
        {
            if (!DlgSvc.ConfirmWarning(this,
                L("CloseWhileBusy", "An operation is running. Close anyway?"), Title))
                return;
        }

        ReleaseIsolation();
        Close();
    }

    private void SetBusy(bool busy, bool freezeShell)
    {
        _busy = busy;
        btnCreate.IsEnabled = !busy;
        btnRefresh.IsEnabled = !busy;
        btnRestore.IsEnabled = !busy;
        btnDrill.IsEnabled = !busy;
        btnOpenFolder.IsEnabled = !busy;
        btnExportKey.IsEnabled = !busy;
        btnImportKey.IsEnabled = !busy;
        btnClose.IsEnabled = !busy;
        txtNotes.IsEnabled = !busy;
        progress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;

        // Keep backup window usable for status while shell is frozen
        if (freezeShell && busy)
            IsEnabled = true;
    }

    // ═══════════════════════════════════════════════════════════════
    //
    //
    // ═══════════════════════════════════════════════════════════════
    protected override void OnClosed(EventArgs e)
    {
        try
        {
            var main = WpfApp.Current?.Windows
                .OfType<MWin>()
                .FirstOrDefault(w => w.IsVisible)
                ?? WpfApp.Current?.MainWindow as MWin;

            if (main != null && !main.IsEnabled)
            {
                main.IsEnabled = true;

                if (main.DataContext is MainShVM vm)
                {
                    try { vm.UnfreezeAfterCompanyLogin(); }
                    catch (Exception exL723)
                    {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL723, "BkpWin.xaml.OnClosed");
                        try { main.UnfreezeAfterCompanyLogin(); } catch (Exception exL725) {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL725, "BkpWin.xaml.OnClosed"); }
                    }
                }
                else
                {
                    try { main.UnfreezeAfterCompanyLogin(); } catch (Exception exL730) {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL730, "BkpWin.xaml.OnClosed"); }
                }

                try { main.Activate(); } catch (Exception exL733) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL733, "BkpWin.xaml.OnClosed"); }
            }
            else
            {
                try { ReleaseIsolation(); } catch (Exception exL737) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL737, "BkpWin.xaml.OnClosed"); }
            }
        }
        catch (Exception ex)
        {
            try { AppHost.Logging.LogError("BkpWin", "OnClosed unfreeze failed", ex); }
            catch (Exception exL743)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL743, "BkpWin.xaml.OnClosed");
            }
        }
        finally
        {
            _shellFrozenByUs = false;
        }

        base.OnClosed(e);
    }


    private async void Backups_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (lstBackups.SelectedItem is not BkpRow row)
        {
            txtDetails.Text = string.Empty;
            return;
        }
        try
        {
            var manifest = await SteiSvc.ReadManifestAsync(row.FilePath);
            var complete = manifest.CompleteBackup;
            txtDetails.Text = Lf("DetailsLine",
                "{0} | Company: {1} ({2}) | Created: {3} | Version: {4} | Provider: {5} | Tables: {6} | Rows: {7} | Attachments: {8} | Files: {9} | Includes: {10} | Excluded: {11}",
                complete ? L("DetailsComplete", "Complete backup (users and permissions included)")
                         : L("DetailsLegacy", "Legacy backup — users/permissions NOT included"),
                manifest.SourceCompanyName, manifest.SourceCompanyCode,
                manifest.ExportedLocal, manifest.ApplicationVersion,
                manifest.SourceDatabaseProvider, manifest.TableCount,
                manifest.RowCount, manifest.AttachmentCount, manifest.FileCount,
                string.Join(", ", manifest.IncludedStores),
                string.Join(", ", manifest.ExcludedStores));
        }
        catch (Exception ex)
        {
            AppHost.Logging.LogError("BkpWin", "Backup manifest could not be read.", ex);
            txtDetails.Text = L("DetailsUnreadable", "Backup details could not be read.");
        }
    }

    private sealed class BkpRow
    {
        private readonly BkpFileInfo _source;
        public BkpRow(BkpFileInfo source) => _source = source;
        public string FilePath => _source.FilePath;
        public string FileName => _source.FileName;
        public bool IsValid { get => _source.IsValid; set => _source.IsValid = value; }
        public string Status { get => _source.Status; set => _source.Status = value; }
        public string LocalDateText => _source.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        public string SizeText => FormatSize(_source.SizeBytes);
        private static string FormatSize(long bytes)
        {
            const double kb = 1024d;
            const double mb = kb * 1024d;
            const double gb = mb * 1024d;
            return bytes >= gb ? $"{bytes / gb:0.##} GB" : bytes >= mb ? $"{bytes / mb:0.##} MB" : bytes >= kb ? $"{bytes / kb:0.##} KB" : $"{bytes} B";
        }
    }
}
/// <summary>
/// Restore Backup window for a backup file double-clicked in
/// Windows Explorer (owner 2026-12-31). Shows the verified backup
/// company/date/version, offers an existing ready company or a
/// NEW company as the receiving shell (restore full-replaces and
/// wipes everything before it), warns explicitly, and only then
/// restores. Never auto-restores, never silently creates a
/// company, never auto-logs in: after success the restored
/// company sits in the Companies window list like the rest and
/// opens with its own username/password.
/// </summary>
public sealed class BkpOpenWin : Window
{
    private readonly string _path;
    private ExternalBackupInfo? _info;
    private List<StoredCoRec> _companies = new();
    private readonly TextBlock _facts = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ListBox _targets = new() { Height = 110 };
    private readonly RadioButton _existing = new();
    private readonly RadioButton _newCompany = new();
    private readonly Button _restore = new() { IsEnabled = false };
    private bool _busy;
    public bool Restored { get; private set; }

    private static string L(string key, string fallback)
        => AppHost.Localization.GetString("Backup." + key, fallback);
    private static string Lf(string key, string fallback, params object[] args)
    {
        try { return string.Format(CultureInfo.CurrentCulture, L(key, fallback), args); }
        catch (FormatException) { return L(key, fallback); }
    }

    public BkpOpenWin(string path)
    {
        _path = path;
        Title = L("OpenRestoreTitle", "Restore backup");
        Width = 560; Height = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = true;
        var panel = new StackPanel { Margin = new Thickness(16) };
        panel.Children.Add(new TextBlock
        {
            Text = System.IO.Path.GetFileName(path),
            FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap
        });
        panel.Children.Add(_facts);
        _existing.Content = L("OpenRestoreExisting", "Restore into an existing company");
        _newCompany.Content = L("OpenRestoreNew",
            "Create a new company to receive this backup (recommended)");
        panel.Children.Add(_existing);
        panel.Children.Add(_targets);
        panel.Children.Add(_newCompany);
        panel.Children.Add(new TextBlock
        {
            Text = L("OpenRestoreWarn",
                "Warning: restoring replaces everything in the target company. Its current data is wiped and replaced by this backup. A safety backup of an existing company is taken first."),
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 10)
        });
        panel.Children.Add(_status);
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        _restore.Content = L("OpenRestoreButton", "Restore");
        _restore.Click += async (_, _) => await RestoreAsync();
        var close = new Button { Content = L("Close", "Close"), Margin = new Thickness(8, 0, 0, 0) };
        close.Click += (_, _) => Close();
        buttons.Children.Add(_restore);
        buttons.Children.Add(close);
        panel.Children.Add(buttons);
        Content = panel;
        VisuId.ApplyWindow(this);
        _existing.Checked += (_, _) => RefreshGate();
        _newCompany.Checked += (_, _) => RefreshGate();
        _targets.SelectionChanged += (_, _) => RefreshGate();
        Loaded += async (_, _) => await InspectAsync();
    }

    private async Task InspectAsync()
    {
        _status.Text = L("Validating", "Validating identity and integrity...");
        try
        {
            _info = await AppHost.Backup.InspectExternalBackupAsync(_path);
            _companies = await CoLocalStore.LoadAsync();
            _facts.Text = Lf("OpenRestoreFacts",
                "Company: {0} ({1})\nBackup date: {2}\nProgram version: {3}\nTables: {4}  Rows: {5}",
                _info.CompanyName, _info.CompanyCode, _info.ExportedLocal,
                _info.ApplicationVersion, _info.Tables, _info.Rows);
            _targets.ItemsSource = _companies
                .Select(c => $"{c.Name} ({c.Code})").ToList();
            var match = _companies.FindIndex(c => string.Equals(
                c.Code, _info.CompanyCode, StringComparison.OrdinalIgnoreCase));
            if (match >= 0)
            {
                _targets.SelectedIndex = match;
                _existing.IsChecked = true;
                _status.Text = L("OpenRestoreReady",
                    "Verified. The matching company is selected.");
            }
            else
            {
                _newCompany.IsChecked = true;
                _status.Text = _companies.Count == 0
                    ? L("OpenRestoreNoCompany",
                        "Verified. No company exists yet: create a new company to receive this backup.")
                    : L("OpenRestoreNoMatch",
                        "Verified. No existing company matches this backup: create a new company to receive it, or choose the matching company.");
            }
        }
        catch (AppError ex)
        {
            _status.Text = $"[{ex.Code}] {ex.Message}";
            _restore.IsEnabled = false;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.BackupFileInvalid, ex, "BkpOpenWin.Inspect");
            _status.Text = $"[{ErrorCodes.BackupFileInvalid}] " +
                L("OpenRestoreInvalid", "This file is not a valid ShouTech backup. Nothing was restored.");
        }
        RefreshGate();
    }

    private StoredCoRec? SelectedTarget()
        => _targets.SelectedIndex >= 0 && _targets.SelectedIndex < _companies.Count
            ? _companies[_targets.SelectedIndex] : null;

    private void RefreshGate()
    {
        if (_info is null || _busy) { _restore.IsEnabled = false; return; }
        if (_newCompany.IsChecked == true)
        {
            // New receiving shell is created for SQLite backups;
            // a PostgreSQL backup needs its matching company first.
            _restore.IsEnabled = DatabaseRuntime.IsSqlite(_info.Provider);
            if (!_restore.IsEnabled)
                _status.Text = L("OpenRestorePgNew",
                    "This is a PostgreSQL backup: create its company first, then restore into that matching company.");
            return;
        }
        var target = SelectedTarget();
        _restore.IsEnabled = target != null && string.Equals(
            target.Code, _info.CompanyCode, StringComparison.OrdinalIgnoreCase);
        if (target != null && !_restore.IsEnabled)
            _status.Text = $"[{ErrorCodes.BackupTargetMismatch}] " + Lf(
                "OpenRestoreMismatch",
                "Company {0} is not the company this backup belongs to ({1}). Restore into it is refused.",
                target.Name, _info.CompanyName);
    }

    private async Task RestoreAsync()
    {
        if (_info is null || _busy) return;
        var isNew = _newCompany.IsChecked == true;
        var targetName = isNew ? _info.CompanyName : SelectedTarget()?.Name ?? "";
        // Explicit warning naming the target: restore wipes it.
        if (!DlgSvc.ConfirmWarning(this, Lf("OpenRestoreConfirm",
                "Restore this backup into company {0}?\n\nEverything currently in {0} will be wiped and replaced by the backup.{1}\n\nContinue?",
                targetName,
                isNew ? "" : "\n" + L("OpenRestoreSafety",
                    "A safety backup of the current company is taken first.")),
            Title))
            return;
        _busy = true; RefreshGate();
        try
        {
            StoredCoRec record;
            if (isNew)
            {
                record = await CreateReceivingShellAsync(_info);
            }
            else
            {
                record = SelectedTarget()
                    ?? throw new AppError(ErrorCodes.BackupTargetMismatch,
                        "No target company was chosen. Nothing was changed.");
            }
            var bound = ComWin.ConfigureRuntimeDatabase(record);
            await SchemaBootstrapper.EnsureSchemaAsync(bound.Provider, bound.ConnectionString);
            AppHost.RebindDatabaseContext();
            AppHost.RequireCompanyScope();
            AppState.SetCompany(record.Code, record.Name, record.NameEn);
            await AppHost.Backup.RestoreExternalBackupAsync(
                _path, userConfirmedWarning: true, isNewCompanyShell: isNew);
            // Registered like every company: it now appears in the
            // Companies window list, selectable, then its own
            // username/password login. No auto-login.
            record.LastOpenedAt = AppClock.UtcNow;
            await CoLocalStore.SaveCompanyAsync(record);
            await CoRegSvc.RebuildCompanyIndexAsync();
            Restored = true;
            _status.Text = L("OpenRestoreDone",
                "Restore completed. The company is now in the Companies list; open it with its username and password.");
            MessageBox.Show(this, _status.Text, Title,
                MessageBoxButton.OK, MessageBoxImage.Information);
            Close();
        }
        catch (AppError ex)
        {
            _status.Text = $"[{ex.Code}] {ex.Message}";
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.BackupFileInvalid, ex, "BkpOpenWin.Restore");
            _status.Text = $"[{ErrorCodes.BackupFileInvalid}] {ex.Message}";
        }
        finally { _busy = false; RefreshGate(); }
    }

    /// <summary>Creates the new receiving company shell the user
    /// explicitly chose: encrypted SQLite database at
    /// Data\&lt;Company&gt;\&lt;Company&gt;.db with the backup's own
    /// code/name, migrated, and registered in coms.stci. The
    /// restore then replaces its (empty) content, users included.</summary>
    private static async Task<StoredCoRec> CreateReceivingShellAsync(
        ExternalBackupInfo info)
    {
        var taken = (await CoLocalStore.LoadAllAsync())
            .Select(c => AppPaths.CompanyFolderName(c.Name, c.Code)).ToList();
        var dbPath = AppPaths.CompanyDbPath(info.CompanyName, info.CompanyCode, taken);
        DbEnc.EnsureEncrypted(dbPath);
        var dir = System.IO.Path.GetDirectoryName(dbPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var record = new StoredCoRec
        {
            Code = info.CompanyCode,
            Name = info.CompanyName,
            NameEn = info.CompanyName,
            DatabaseProvider = "SQLite",
            DbPath = dbPath,
            Enabled = true
        };
        var cs = DatabaseRuntime.NormalizeSqliteConnectionString(dbPath);
        var migration = await SchemaMigrator.ApplyAllAsync("SQLite", cs);
        if (!migration.Success)
            throw new AppError(ErrorCodes.CompanyCreationFailed,
                $"Company creation failed: {migration.Message}");
        await CoLocalStore.SaveCompanyAsync(record);
        return record;
    }
}
