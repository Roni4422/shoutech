using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Shell;
using Npgsql;
using ShouTech.App.Configuration;
using ShouTech.App.Common;
using ShouTech.App.Localization;
using ShouTech.Domain.Interfaces;
using ShouTech.App.Services;
using WpfApp = System.Windows.Application;

using ShouTech.Domain;
namespace ShouTech.App.Views
{
    public enum ComWinMode
    {
        Startup,
        Management
    }

    public partial class ComWin : Window, INotifyPropertyChanged, IWindowMode
    {
        private readonly ComWinMode _mode;

        /// <summary>The mode this window was opened in (Step 11 router
        /// identity: Startup company picker vs Management — the two are
        /// different surfaces and must never reactivate each other).</summary>
        public ComWinMode Mode => _mode;
        public string ModeKey => _mode.ToString();

        private ObservableCollection<CompanyItem> _companies = new();
        private CompanyItem? _selectedCompany;
        private StoredCoRec? _editingCompanyRecord;

        private const int GWL_STYLE = -16;
        private const int WS_CAPTION = 0x00C00000;
        private const int WS_THICKFRAME = 0x00040000;
        private const int WS_SYSMENU = 0x00080000;

        private const uint SWP_NOMOVE = 0x0002;
        private const uint SWP_NOSIZE = 0x0001;
        private const uint SWP_NOZORDER = 0x0004;
        private const uint SWP_FRAMECHANGED = 0x0020;

        [DllImport("user32.dll", EntryPoint = "GetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr GetWindowLongPtr64(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "GetWindowLong", SetLastError = true)]
        private static extern int GetWindowLong32(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll", EntryPoint = "SetWindowLongPtr", SetLastError = true)]
        private static extern IntPtr SetWindowLongPtr64(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

        [DllImport("user32.dll", EntryPoint = "SetWindowLong", SetLastError = true)]
        private static extern int SetWindowLong32(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SetWindowPos(
            IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        public ObservableCollection<CompanyItem> Companies
        {
            get => _companies;
            set { _companies = value; OnPropertyChanged(); }
        }

        public CompanyItem? SelectedCompany
        {
            get => _selectedCompany;
            set { _selectedCompany = value; OnPropertyChanged(); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public ComWin() : this(ComWinMode.Startup) { }

        public ComWin(ComWinMode mode)
        {
            _mode = mode;
            InitializeComponent();
            VisuId.ApplyWindow(this);
            ConfigureWindowChromeForMode();
            Resources["PreferCenterScreen"] = true;
            DataContext = this;
            ApplyWindowDirection();
            ApplyLayoutForMode();
            ApplyButtonOrder();
            ApplyLocalizedMgmtLabels();

            // Taskbar presence follows ownership (z-order policy): while
            // this window is the program's unowned front door (startup,
            // before any shell exists) it MUST have a taskbar button, so
            // the program can always be brought back if the user switches
            // to another application — without one, the window sinks
            // behind every other program with no way to recover it. When
            // an opener owns the window (e.g. Switch Company from the
            // shell), the owner carries it and no button is needed. The
            // decision is made at SourceInitialized because openers assign
            // Owner after construction, before Show.
            SourceInitialized += (_, _) => ShowInTaskbar = Owner == null;

            PreviewKeyDown += OnPreviewKeyDown;
            Loaded += (_, _) =>
            {
                ApplyWindowDirection();
                ApplyLayoutForMode();
                ApplyButtonOrder();
                ApplyLocalizedMgmtLabels();
                UiLoczr.ApplyToWindow(this);
            };
            Loaded += async (_, _) => await LoadCompaniesAsync();
            AppServiceHost.Localization.LanguageChanged += OnLanguageChanged;
            Closed += (_, _) => AppServiceHost.Localization.LanguageChanged -= OnLanguageChanged;
        }

        private void ConfigureWindowChromeForMode()
        {
            if (_mode == ComWinMode.Startup)
            {
                WindowStyle = WindowStyle.None;
                ResizeMode = ResizeMode.NoResize;
                AllowsTransparency = false;
                // ShowInTaskbar is NOT forced here: it follows ownership,
                // decided at SourceInitialized in the constructor.

                var chrome = WindowChrome.GetWindowChrome(this);
                if (chrome == null)
                {
                    chrome = new WindowChrome();
                    WindowChrome.SetWindowChrome(this, chrome);
                }
                chrome.CaptionHeight = 0;
                chrome.ResizeBorderThickness = new Thickness(0);
                chrome.GlassFrameThickness = new Thickness(0);
                chrome.UseAeroCaptionButtons = false;
                chrome.NonClientFrameEdges = NonClientFrameEdges.None;

                SourceInitialized += (_, _) => StripNativeCaption();

                if (TryFindResource("SurfaceBrush") is System.Windows.Media.Brush surface)
                {
                    Background = surface;
                    rootSurfaceGrid.Background = surface;
                }

                return;
            }

            Style = null;
            WindowChrome.SetWindowChrome(this, null);
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            AllowsTransparency = false;
            Width = 980;
            Height = 680;
           

            if (TryFindResource("SurfaceBrush") is System.Windows.Media.Brush surfaceMgmt)
            {
                Background = surfaceMgmt;
                rootSurfaceGrid.Background = surfaceMgmt;
            }
        }

        private void StripNativeCaption()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero)
                    return;

                long style;
                if (IntPtr.Size == 8)
                    style = GetWindowLongPtr64(hwnd, GWL_STYLE).ToInt64();
                else
                    style = GetWindowLong32(hwnd, GWL_STYLE);

                style &= ~WS_CAPTION;
                style &= ~WS_THICKFRAME;
                style &= ~WS_SYSMENU;

                bool applied;
				if (IntPtr.Size == 8)
				{
					var previous = SetWindowLongPtr64(hwnd, GWL_STYLE, new IntPtr(style));
					applied = previous != IntPtr.Zero || Marshal.GetLastWin32Error() == 0;
				}
				else
				{
					var previous = SetWindowLong32(hwnd, GWL_STYLE, (int)style);
					applied = previous != 0 || Marshal.GetLastWin32Error() == 0;
				}

				if (!applied)
				{
					System.Diagnostics.Debug.WriteLine(
						$"ComWin: SetWindowLong failed. Win32Error={Marshal.GetLastWin32Error()}");
					return;
				}

				SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
					SWP_NOMOVE | SWP_NOSIZE | SWP_NOZORDER | SWP_FRAMECHANGED);
            }
            catch (Exception exL197)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL197, "ComWin.xaml.StripNativeCaption");
            }
        }

        private void ApplyLayoutForMode()
        {
            var isMgmt = _mode == ComWinMode.Management;
            mgmtPanel.Visibility = isMgmt ? Visibility.Visible : Visibility.Collapsed;
            btnBar.Visibility = isMgmt ? Visibility.Collapsed : Visibility.Visible;

            if (!isMgmt)
            {
                mgmtPanel.Visibility = Visibility.Collapsed;
                editBtnBar.Visibility = editPanel.Visibility == Visibility.Visible
                    ? Visibility.Visible
                    : Visibility.Collapsed;
                return;
            }

            editBtnBar.Visibility = Visibility.Collapsed;

            // Direction is inherited from the window (central LangDirSv via
            // ApplyWindowDirection / the App class handler). DockPanel mirrors
            // Dock.Left to the visual right under RTL, so the management panel
            // always sits at the reading-start edge without any local
            // FlowDirection pins. Only the physical gap margin differs:
            // the gap must face the content area in both directions.
            DockPanel.SetDock(mgmtPanel, Dock.Left);
            mgmtPanel.Margin = IsArabicUi()
                ? new Thickness(12, 0, 0, 0)
                : new Thickness(0, 0, 12, 0);
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ContextIdle,
                new Action(() =>
                {
                    ApplyWindowDirection();
                    ApplyLayoutForMode();
                    ApplyButtonOrder();
                    ApplyLocalizedMgmtLabels();
                    if (editPanel.Visibility == Visibility.Visible)
                        ApplyEditModeLabels();
                }));
        }

        private void ApplyLocalizedMgmtLabels()
        {
            Title = Loc.Get("CompanySelection.WindowTitle", "Company Selection");

            txtMgmtTitle.Text = Loc.Get("CompanyManagement.Title", "Company Management");
            btnMgmtOpen.Content = Loc.Get("Common.Open", "Open");
            btnMgmtEdit.Content = Loc.Get("Common.Edit", "Edit");
            if (txtDeleteLabel != null)
                txtDeleteLabel.Text = Loc.Get("Common.Delete", "Delete");
            btnMgmtDelete.ToolTip = Loc.Get("CompanyManagement.DeleteOptions", "Delete Options");
            if (miDeleteFromIndex != null)
                miDeleteFromIndex.Header = Loc.Get("CompanyManagement.DeleteFromWindow", "Remove from List");
            if (miDeleteFully != null)
                miDeleteFully.Header = Loc.Get("CompanyManagement.DeleteFully", "Delete Permanently");
            btnMgmtReindex.Content = Loc.Get("CompanyManagement.Reindex", "Reindex");
            btnMgmtClose.Content = Loc.Get("Common.Close", "Close");

            var isEditing = editPanel.Visibility == Visibility.Visible;
            txtTitle.Text = isEditing
                ? Loc.Get("CompanyEdit.Title", "Edit Company Details")
                : Loc.Get("CompanySelection.Title", "Company Selection");

            if (btnSetupWizard != null)
            {
                btnSetupWizard.Content = Loc.Get("CompanySelection.CreateCompany", "Create Company");
                btnSetupWizard.ToolTip = btnSetupWizard.Content;
            }


            btnOk.Content = Loc.Get("CompanySelection.Ok", "OK");
            btnCancel.Content = Loc.Get("Buttons.Cancel", "Cancel");

            txtHint.Text = isEditing
                ? Loc.Get("CompanyEdit.Hint", "Save changes or cancel to return to the list.")
                : _mode == ComWinMode.Management
                    ? Loc.Get("CompanySelection.MgmtHint", "Select a company, then use the side actions.")
                    : Loc.Get("CompanySelection.Hint", "Select a company to continue to sign in.");
        }

        private static bool IsArabicUi()
            => (ShouTech.App.App.CurrentLanguageCode ?? "en")
                .StartsWith("ar", StringComparison.OrdinalIgnoreCase);

        private void ApplyWindowDirection()
        {
            try { LangDirSv.ApplyToWindow(this, ShellContext.LanguageCode); } catch (Exception exL292) {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL292, "ComWin.xaml.ApplyWindowDirection"); }
        }

        private void ApplyButtonOrder()
        {
            try
            {
                Grid.SetColumn(btnSetupWizard, 0);
                Grid.SetColumn(btnOk, 2);
                Grid.SetColumn(btnCancel, 4);
            }
            catch (Exception exL303)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL303, "ComWin.xaml.ApplyButtonOrder");
            }
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                if (_mode == ComWinMode.Management)
                    BtnMgmtOpen_Click(sender, e);
                else
                    _ = ContinueToLoginAsync();
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                SafeCloseOrShutdown();
            }
        }

        private async Task LoadCompaniesAsync()
        {
            try
            {
                await LoadCompanyListAsync();

                if (Companies.Count == 0)
                {
                    if (_mode == ComWinMode.Startup)
                    {
                        OpenSetupWizard();
                        return;
                    }

                    ShowNotice(Loc.Get("CompanySelection.NoCompanies",
                        "No companies are indexed yet. Use Reindex or create a company."));
                }

                lstCompanies.Focus();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyLoadFailed, ex, "ComWin.LoadCompaniesAsync");

                MessageBox.Show(
                    $"{Loc.Get("CompanySelection.LoadErrorMessage", "Failed to load companies")}:\n{ex.Message}",
                    Loc.Get("Application.Error", "Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);

                if (_mode == ComWinMode.Startup)
                {
                    try
                    {
                        var pref = UsrPref.Load();
                        if (!pref.CompanySetupComplete)
                            OpenSetupWizard();
                    }
                    catch (Exception exL385) {
                        AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL385, "ComWin.xaml.LoadCompaniesAsync"); OpenSetupWizard(); }
                }
            }
        }

        /// <summary>Loads the company list, applies the recent-first
        /// order and pre-selects the first company. Returns how many
        /// recent (locally stored) companies exist. Shared by the
        /// shown picker and the startup auto-open probe; throws on
        /// load failure for the caller to report.</summary>
        private async Task<int> LoadCompanyListAsync()
        {
            var cached = TryLoadCachedIndex();
            if (cached.Count > 0)
            {
                PopulateCompanies(cached);
            }
            else
            {
                var realCompanies = await new CoRegSvc().GetCompaniesAsync().ConfigureAwait(true);
                var entries = (realCompanies ?? new List<CompanyInfo>())
                    .Where(c => c.Enabled)
                    .Select(c => new CompanyIndexEntry
                    {
                        Code = c.Code ?? string.Empty,
                        Name = c.Name ?? string.Empty,
                        NameEn = c.NameEn ?? string.Empty,
                        Enabled = c.Enabled,
                        Database = c.Database ?? string.Empty
                    })
                    .ToList();
                PopulateCompanies(entries);

                _ = TryRefreshIndexInBackgroundAsync();
            }

            var recentCompanies = await CoLocalStore.LoadAsync();
            ApplyRecentCompanyOrder(recentCompanies.Select(company => company.Code).ToList());
            SelectedCompany = Companies.FirstOrDefault();
            return recentCompanies.Count;
        }

        /// <summary>The startup auto-open decision: only the startup
        /// picker may auto-open, and only when a company list and a
        /// recent company exist to open.</summary>
        internal static bool CanAutoOpenLastCompany(
            ComWinMode mode, int companyCount, int recentCount) =>
            mode == ComWinMode.Startup && companyCount > 0 && recentCount > 0;

        /// <summary>Startup auto-open (Options: AutoOpenLastCompany):
        /// opens the most recent company and its login WITHOUT this
        /// window ever being shown, so startup goes splash -> login
        /// with no company-window flash. Returns false when auto-open
        /// cannot proceed (no companies, no recent company, or a
        /// load/open failure) — the caller then shows this window
        /// and the user picks normally.</summary>
        internal async Task<bool> TryAutoOpenLastCompanyAsync()
        {
            if (_mode != ComWinMode.Startup)
                return false;

            try
            {
                var recentCount = await LoadCompanyListAsync();
                if (!CanAutoOpenLastCompany(_mode, Companies.Count, recentCount)
                    || SelectedCompany is null)
                    return false;

                await SwitchToCompanyAsync(SelectedCompany);
                return true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyLoadFailed, ex, "ComWin.TryAutoOpenLastCompanyAsync");
                return false;
            }
        }

        private static List<CompanyIndexEntry> TryLoadCachedIndex()
        {
            try
            {
                var path = AppPaths.CompaniesIndex;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                    return new List<CompanyIndexEntry>();

                var json = File.ReadAllText(path);
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty(nameof(Companies), out var companies) ||
                    companies.ValueKind != JsonValueKind.Array)
                    return new List<CompanyIndexEntry>();

                var result = new List<CompanyIndexEntry>();
                foreach (var c in companies.EnumerateArray())
                {
                    var code = c.TryGetProperty("Code", out var codeEl) ? codeEl.GetString() : null;
                    if (string.IsNullOrWhiteSpace(code)) continue;

                    var name = c.TryGetProperty("Name", out var nameEl) ? nameEl.GetString() ?? "" : "";
                    var nameEn = c.TryGetProperty("NameEn", out var nameEnEl) ? nameEnEl.GetString() ?? "" : "";
                    var enabled = !c.TryGetProperty("Enabled", out var enEl) || enEl.GetBoolean();

                    if (!enabled) continue;

                    result.Add(new CompanyIndexEntry
                    {
                        Code = code!,
                        Name = name,
                        NameEn = nameEn,
                        Enabled = enabled
                    });
                }
                return result;
            }
            catch (Exception exL426)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL426, "ComWin.xaml.TryLoadCachedIndex");
                return new List<CompanyIndexEntry>();
            }
        }

        private static async Task TryRefreshIndexInBackgroundAsync()
        {
            try
            {
                await CoRegSvc.RebuildCompanyIndexAsync().ConfigureAwait(false);
            }
            catch (Exception exL438)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL438, "ComWin.xaml.TryRefreshIndexInBackgroundAsync");
            }
        }

        private void PopulateCompanies(IReadOnlyList<CompanyIndexEntry> entries)
        {
            Companies.Clear();
            foreach (var c in entries)
            {
                var name = (c.Name ?? string.Empty).Trim();
                var nameEn = (c.NameEn ?? c.Name ?? string.Empty).Trim();
                Companies.Add(new CompanyItem
                {
                    Id = c.Code ?? nameEn ?? name ?? string.Empty,
					Name = name ?? string.Empty,
					NameEn = nameEn ?? string.Empty,
					Code = c.Code ?? string.Empty
                });
            }
        }

        private void ApplyRecentCompanyOrder(List<string> recentCodes)
        {
            if (recentCodes.Count == 0 || Companies.Count < 2)
                return;

            var orderedCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var orderedCompanies = new List<CompanyItem>(Companies.Count);
            foreach (var code in recentCodes)
            {
                if (!orderedCodes.Add(code))
                    continue;

                var company = Companies.FirstOrDefault(c =>
                    string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase));
                if (company != null)
                    orderedCompanies.Add(company);
            }

            orderedCompanies.AddRange(Companies.Where(c => !orderedCodes.Contains(c.Code)));
            Companies = new ObservableCollection<CompanyItem>(orderedCompanies);
        }

        private sealed class CompanyIndexEntry
        {
            public string Code { get; set; } = "";
            public string Name { get; set; } = "";
            public string NameEn { get; set; } = "";
            public bool Enabled { get; set; } = true;
            public string Database { get; set; } = "";
        }

        private void OpenSetupWizard()
        {
            var wizard = new StpWiz(StpWizMode.NewCompany, this);
            var accepted = wizard.ShowDialog() == true && wizard.CompletedSuccessfully;
            if (!accepted)
            {
                if (_mode == ComWinMode.Startup)
                {
                    try { WpfApp.Current?.Shutdown(); } catch (Exception exL496) {
                        AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL496, "ComWin.xaml.OpenSetupWizard"); }
                }
                return;
            }

            try
            {
                var pref = UsrPref.Load();
                pref.CompanySetupComplete = true;
                pref.Save();
            }
            catch (Exception exL507)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL507, "ComWin.xaml.OpenSetupWizard");
            }

            _ = LoadCompaniesAsync();
        }

        private void BtnSetupWizard_Click(object sender, RoutedEventArgs e)
        {
            if (_mode != ComWinMode.Startup)
                return;

            OpenSetupWizard();
        }

        private void LstCompanies_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (_mode == ComWinMode.Management)
                BtnMgmtOpen_Click(sender, e);
            else
                _ = ContinueToLoginAsync();
        }

        private void SafeCloseOrShutdown()
        {
            if (_mode == ComWinMode.Management)
            {
                Close();
                return;
            }

            var hasShell = false;
            try
            {
                foreach (Window w in WpfApp.Current.Windows)
                {
                    if (w is MWin)
                    {
                        hasShell = true;
                        break;
                    }
                }
            }
            catch (Exception exL548)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL548, "ComWin.xaml.SafeCloseOrShutdown");
            }

            if (hasShell)
            {
                Close();
                return;
            }

            try { WpfApp.Current.Shutdown(); } catch (Exception exL556) {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL556, "ComWin.xaml.SafeCloseOrShutdown"); Close(); }
        }

        private async void BtnContinue_Click(object sender, RoutedEventArgs e) => await ContinueToLoginAsync();

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            SafeCloseOrShutdown();
        }

        private async void BtnMgmtOpen_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureSelection()) return;

            try
            {
                await SwitchToCompanyAsync(SelectedCompany!);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "ComWin.xaml.BtnMgmtOpen_Click");
                MessageBox.Show(
                    ex.Message,
                    Loc.Get("CompanySelection.OpenFailed", "Unable to open company"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async Task SwitchToCompanyAsync(CompanyItem company)
        {
            var shell = WpfApp.Current?.Windows.OfType<MWin>().FirstOrDefault();
            var currentCode = AppState.CurrentCompanyCode;

            if (shell != null && string.Equals(currentCode, company.Code, StringComparison.OrdinalIgnoreCase))
            {
                ShowNotice(Loc.Get("CompanySelection.AlreadyActive", "This company is already active."));
                return;
            }

            if (shell != null)
            {
                var answer = MessageBox.Show(
                    Loc.Get("CompanySelection.SwitchConfirm",
                        "The current company session will be ended and all open company windows and operations will be closed. A new login will then be required for the selected company. The main window will remain open but disabled until sign-in succeeds. Do you want to continue?"),
                    Loc.Get("CompanySelection.SwitchTitle", "Switch Company"),
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);

                if (answer != MessageBoxResult.Yes)
                    return;
            }

            var all = await CoLocalStore.LoadAllAsync();
            var record = all.FirstOrDefault(c =>
                string.Equals(c.Code, company.Code, StringComparison.OrdinalIgnoreCase));

            if (record == null)
                throw new AppError(ErrorCodes.CompanyRecordNotFound, Loc.Get(
                          "CompanySelection.LocalRecordNotFound",
                    "The local company record required to open this company was not found."));

            if (shell != null)
            {
                AppState.InactiveMainWindow = shell;
                var previousRecord = all.FirstOrDefault(c =>
                    string.Equals(c.Code, currentCode, StringComparison.OrdinalIgnoreCase));
                var frozeShell = false;

                try
                {
                    if (shell.DataContext is ViewModels.MainShVM vm)
                        vm.FreezeForCompanySwitch();
                    shell.FreezeForCompanySwitch();
                    frozeShell = true;

                    CloseSecondaryWindowsExceptShell();
                    await AppHost.Auth.LogoutAsync();
                    AppState.CurrentUser = null;

                    var target = ConfigureRuntimeDatabase(record);
                    // Company databases are selected after process startup. Apply the
                    // provider migration chain now, against this company's connection,
                    // before any company-bound service or window can query its schema.
                    SchemaBootstrapper.EnsureSchema(target.Provider, target.ConnectionString);
                    AppHost.RebindDatabaseContext();
                    AppHost.RequireCompanyScope();
                    AppState.SetCompany(record.Code, record.Name, record.NameEn);
                    var app = WpfApp.Current;
                    if (app != null)
                        app.Properties["SelectedCompany"] = BuildCompanyItem(record);

                    // Re-check entitlements against the bound
                    // company (the trial's database copy joins
                    // here): an expired trial stops at the
                    // license message, never at a dead shell.
                    if (!await LicenseGate.EnsureAccessAsync(this))
                        throw new AppError(ErrorCodes.TrialExpired, Loc.Get(
                            "License.TrialExpiredMessage",
                            "The trial period has ended. Your data is preserved. Choose License to activate the program."));

                    await ShowCompanyLoginAsync(shell);
                }
                catch
                {
                    // Never strand the shell frozen with no way back:
                    // restore the previous company's login path when
                    // possible; otherwise re-assert the frozen File
                    // ribbon (Open/Exit usable) behind this window.
                    if (frozeShell)
                        await RecoverAfterFailedSwitchAsync(shell, previousRecord);
                    throw;
                }
            }
            else
            {
                var target = ConfigureRuntimeDatabase(record);
                // Startup may have run before a company connection existed. Migrate
                // the selected company database before binding services or opening login.
                SchemaBootstrapper.EnsureSchema(target.Provider, target.ConnectionString);
                AppHost.RebindDatabaseContext();
                    AppHost.RequireCompanyScope();
                AppState.SetCompany(record.Code, record.Name, record.NameEn);
                var app = WpfApp.Current;
                if (app != null)
                    app.Properties["SelectedCompany"] = BuildCompanyItem(record);

                if (!await LicenseGate.EnsureAccessAsync(this))
                    return;

                await ContinueToLoginAsync();
            }

            Close();
        }

        private static async Task RecoverAfterFailedSwitchAsync(
            MWin shell, StoredCoRec? previousRecord)
        {
            try
            {
                AppState.InactiveMainWindow = shell;
                if (previousRecord != null)
                {
                    var target = ConfigureRuntimeDatabase(previousRecord);
                    SchemaBootstrapper.EnsureSchema(target.Provider, target.ConnectionString);
                    AppHost.RebindDatabaseContext();
                    AppHost.RequireCompanyScope();
                    AppState.SetCompany(
                        previousRecord.Code, previousRecord.Name, previousRecord.NameEn);
                    var app = WpfApp.Current;
                    if (app != null)
                        app.Properties["SelectedCompany"] = BuildCompanyItem(previousRecord);
                    await ShowCompanyLoginAsync(shell);
                    return;
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.CompanyOpenFailed, ex, "ComWin.SwitchRecovery");
            }

            try
            {
                shell.FreezeForCompanySwitch();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.ShellOperationFailed, ex, "ComWin.SwitchRecovery");
            }
        }

        internal static CompanyItem BuildCompanyItem(StoredCoRec record) => new()
        {
            Id = record.Code,
            Code = record.Code,
            Name = record.Name,
            NameEn = record.NameEn,
            DbInfo = string.IsNullOrWhiteSpace(record.DbPath) ? string.Empty : record.DbPath.Trim()
        };

        internal static Task ShowCompanyLoginAsync(Window shellOwner)
        {
            var login = new LogWin
            {
                Owner = shellOwner,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            login.ShowDialog();
            return Task.CompletedTask;
        }

        private static (string Provider, string ConnectionString) ConfigureRuntimeDatabase(StoredCoRec record)
        {
            var settings = AppCfgSvc.Current;
            settings.ConnectionStrings ??= new Dictionary<string, ConnectionStringSettings>(StringComparer.OrdinalIgnoreCase);
            if (!settings.ConnectionStrings.TryGetValue("Default", out var defaultConnection) || defaultConnection == null)
            {
                defaultConnection = new ConnectionStringSettings();
                settings.ConnectionStrings["Default"] = defaultConnection;
            }

            var provider = string.IsNullOrWhiteSpace(record.DatabaseProvider)
                ? DatabaseProviderNames.Sqlite
                : DatabaseProviderNames.Normalize(record.DatabaseProvider);

            defaultConnection.Provider = provider;
            settings.Database ??= new DatabaseSettings();
            settings.Database.DefaultProvider = provider;

            if (DatabaseRuntime.IsSqlite(provider))
            {
                // Leaving a bundled-PostgreSQL company stops its server.
                _ = PgBundle.StopAsync();

                if (string.IsNullOrWhiteSpace(record.DbPath))
                    throw new AppError(ErrorCodes.CompanyDatabasePathMissing, Loc.Get(
                        "CompanySelection.SqlitePathMissing",
                        "SQLite database path is not configured."));

                defaultConnection.ConnectionString =
                    DatabaseRuntime.NormalizeSqliteConnectionString(record.DbPath);
                AppState.SetDatabase(
                    System.IO.Path.GetFileName(record.DbPath));
                return (provider, defaultConnection.ConnectionString);
            }

            if (DatabaseRuntime.IsPostgreSql(provider))
            {
                // A wizard-created PostgreSQL company carries its own
                // connection fields; build the runtime connection from
                // them (password unprotected only in memory). Legacy
                // records without fields fall back to the configured
                // connection with the record's database name applied.
                var recordCs = PgConn.BuildRecordConnectionString(record);
                if (recordCs is not null)
                {
                    defaultConnection.ConnectionString = recordCs;
                    AppState.SetDatabase(record.PgDatabase.Trim());
                    return (provider, defaultConnection.ConnectionString);
                }

                var current = defaultConnection.ConnectionString;
                if (string.IsNullOrWhiteSpace(current))
                    throw new AppError(ErrorCodes.PostgresConnectionMissing, Loc.Get(
                        "CompanySelection.PgConnectionMissing",
                        "Current PostgreSQL connection is not available."));

                var builder = new NpgsqlConnectionStringBuilder(current);
                if (!string.IsNullOrWhiteSpace(record.DbPath))
                {
                    var dbName = Path.GetFileNameWithoutExtension(record.DbPath.TrimEnd('\\', '/'));
                    if (!string.IsNullOrWhiteSpace(dbName))
                        builder.Database = dbName;
                }
                defaultConnection.ConnectionString = builder.ConnectionString;
                return (provider, defaultConnection.ConnectionString);
            }

            throw new AppError(ErrorCodes.UnsupportedDatabaseProvider,
                Loc.Get("CompanySelection.UnsupportedProvider",
                    "Unsupported database provider.") + $" ({provider})");
        }

        private void CloseSecondaryWindowsExceptShell()
        {
            foreach (Window window in WpfApp.Current.Windows.Cast<Window>().ToList())
            {
                if (ReferenceEquals(window, this) || window is MWin)
                    continue;

                try { window.Close(); } catch (Exception exL743) {
                    AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, exL743, "ComWin.xaml.CloseSecondaryWindowsExceptShell"); }
            }
        }

        private async void BtnMgmtEdit_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureSelection()) return;
            await EnterEditModeAsync(SelectedCompany!);
        }

        private async Task EnterEditModeAsync(CompanyItem item)
        {
            try
            {
                var all = await CoLocalStore.LoadAllAsync();
                var rec = all.FirstOrDefault(c =>
                    string.Equals(c.Code, item.Code, StringComparison.OrdinalIgnoreCase));
                _editingCompanyRecord = rec;

                txtEditName.Text = rec?.Name ?? item.Name ?? string.Empty;
                txtEditNameEn.Text = string.Equals(rec?.NameEn?.Trim(), rec?.Name?.Trim(), StringComparison.Ordinal)
                    ? string.Empty
                    : rec?.NameEn ?? string.Empty;
                txtEditTax.Text = rec?.TaxNumber ?? string.Empty;
                txtEditLicense.Text = rec?.License ?? string.Empty;
                txtEditEmail.Text = rec?.Email ?? string.Empty;
                txtEditWebsite.Text = rec?.Website ?? string.Empty;
                txtEditPhone.Text = rec?.Phone ?? string.Empty;
                txtEditMobile.Text = rec?.Mobile ?? string.Empty;
                txtEditAddress.Text = rec?.AddressLine1 ?? string.Empty;
                txtEditAddress2.Text = rec?.AddressLine2 ?? string.Empty;
                txtEditCity.Text = rec?.City ?? string.Empty;
                txtEditCountry.Text = rec?.Country ?? string.Empty;
                txtEditCurrency.Text = rec?.CurrencyCode ?? string.Empty;
                txtEditDecimalPlaces.Text = rec?.DecimalPlaces.ToString(CultureInfo.CurrentCulture) ?? string.Empty;
                txtEditCalendar.Text = rec?.CalendarType ?? string.Empty;
                txtEditGrouping.Text = rec?.NumberGrouping ?? string.Empty;
                txtEditLanguage.Text = rec?.LanguageCode ?? string.Empty;
                txtEditCoa.Text = rec?.CoaTemplateCode ?? string.Empty;
                txtEditWarehouse.Text = rec?.DefaultWarehouseName ?? string.Empty;
                dpEditFiscalStart.SelectedDate = rec == null || rec.FiscalYearStart == default
                    ? null
                    : rec.FiscalYearStart;
                dpEditFiscalEnd.SelectedDate = rec == null || rec.FiscalYearEnd == default
                    ? null
                    : rec.FiscalYearEnd;
                txtEditNotes.Text = rec?.Notes ?? string.Empty;
                txtEditAdminUser.Text = rec?.AdminUsername ?? string.Empty;
                txtEditAdminName.Text = rec?.AdminFullName ?? string.Empty;
                txtEditDbProvider.Text = rec?.DatabaseProvider ?? string.Empty;
                txtEditDbPath.Text = rec?.DbPath ?? string.Empty;
                txtEditAltDbPath.Text = rec?.AltDbPath ?? string.Empty;
                txtEditBackupPath.Text = rec?.BackupPath ?? string.Empty;
                txtEditAltBackupPath.Text = rec?.AltBackupPath ?? string.Empty;
                txtEditBackupSchedule.Text = rec?.BackupSchedule ?? string.Empty;
                txtEditBackupTime.Text = rec?.BackupTime ?? string.Empty;
                chkEditAutoBackup.IsChecked = rec?.AutoBackup ?? false;

                ApplyEditModeLabels();
                listPanel.Visibility = Visibility.Collapsed;
                editPanel.Visibility = Visibility.Visible;
                editBtnBar.Visibility = Visibility.Visible;
                mgmtPanel.IsEnabled = false;

                txtTitle.Text = Loc.Get("CompanyEdit.Title", "Edit Company Details");
                txtHint.Text = Loc.Get("CompanyEdit.Hint", "Save changes or cancel to return to the list.");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "ComWin.xaml.EnterEditModeAsync");
                MessageBox.Show(ex.Message,
                    Loc.Get("Common.Error", "Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void ExitEditMode()
        {
            editPanel.Visibility = Visibility.Collapsed;
            listPanel.Visibility = Visibility.Visible;
            editBtnBar.Visibility = Visibility.Collapsed;
            mgmtPanel.IsEnabled = true;
            _editingCompanyRecord = null;
            ApplyLocalizedMgmtLabels();
        }

        private void ApplyEditModeLabels()
        {
            lblEditName.Text = Loc.Get("CompanyEdit.Name", "Name");
            lblEditNameEn.Text = Loc.Get("CompanyEdit.NameEn", "Name (EN)");
            lblEditTax.Text = Loc.Get("CompanyEdit.Tax", "Tax / Registration");
            lblEditLicense.Text = Loc.Get("CompanyEdit.License", "License");
            lblEditEmail.Text = Loc.Get("CompanyEdit.Email", "Email");
            lblEditWebsite.Text = Loc.Get("CompanyEdit.Website", "Website");
            lblEditPhone.Text = Loc.Get("CompanyEdit.Phone", "Phone");
            lblEditMobile.Text = Loc.Get("CompanyEdit.Mobile", "Mobile");
            lblEditAddress.Text = Loc.Get("CompanyEdit.Address", "Address");
            lblEditAddress2.Text = Loc.Get("CompanyEdit.Address2", "Address line 2");
            lblEditCity.Text = Loc.Get("CompanyEdit.City", "City");
            lblEditCountry.Text = Loc.Get("CompanyEdit.Country", "Country");
            lblEditCurrency.Text = Loc.Get("CompanyEdit.Currency", "Currency");
            lblEditDecimalPlaces.Text = Loc.Get("CompanyEdit.DecimalPlaces", "Decimal places");
            lblEditCalendar.Text = Loc.Get("CompanyEdit.Calendar", "Calendar");
            lblEditGrouping.Text = Loc.Get("CompanyEdit.NumberGrouping", "Number grouping");
            lblEditLanguage.Text = Loc.Get("CompanyEdit.CompanyLanguage", "Company language");
            lblEditCoa.Text = Loc.Get("CompanyEdit.ChartOfAccounts", "Chart of accounts");
            lblEditWarehouse.Text = Loc.Get("CompanyEdit.DefaultWarehouse", "Default warehouse");
            lblEditFiscalStart.Text = Loc.Get("CompanyEdit.FiscalYearStart", "Fiscal year start");
            lblEditFiscalEnd.Text = Loc.Get("CompanyEdit.FiscalYearEnd", "Fiscal year end");
            lblEditNotes.Text = Loc.Get("CompanyEdit.Notes", "Notes");
            lblEditAdminUser.Text = Loc.Get("CompanyEdit.AdminUsername", "Administrator username");
            lblEditAdminName.Text = Loc.Get("CompanyEdit.AdminName", "Administrator name");
            lblEditDbProvider.Text = Loc.Get("CompanyEdit.DbProvider", "Database provider");
            lblEditDbPath.Text = Loc.Get("CompanyEdit.DbPath", "Database path");
            lblEditAltDbPath.Text = Loc.Get("CompanyEdit.AltDbPath", "Alternate database path");
            lblEditBackupPath.Text = Loc.Get("CompanyEdit.BackupPath", "Backup path");
            lblEditAltBackupPath.Text = Loc.Get("CompanyEdit.AltBackupPath", "Alternate backup path");
            lblEditBackupSchedule.Text = Loc.Get("CompanyEdit.BackupSchedule", "Backup schedule");
            lblEditBackupTime.Text = Loc.Get("CompanyEdit.BackupTime", "Backup time");
            chkEditAutoBackup.Content = Loc.Get("CompanyEdit.EnableAutoBackup", "Enable automatic backup");
            btnEditSave.Content = Loc.Get("Common.Save", "Save");
            btnEditCancel.Content = Loc.Get("Common.Cancel", "Cancel");
        }

        private async void BtnEditSave_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedCompany == null)
            {
                ExitEditMode();
                return;
            }

            var name = (txtEditName.Text ?? string.Empty).Trim();
            var nameEn = (txtEditNameEn.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(name) && string.IsNullOrWhiteSpace(nameEn))
            {
                ShowNotice(Loc.Get("CompanyEdit.NameRequired", "Company name is required."));
                return;
            }

            if (!int.TryParse(txtEditDecimalPlaces.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out var decimalPlaces)
                || decimalPlaces < 0 || decimalPlaces > 6)
            {
                ShowNotice(Loc.Get("CompanyEdit.DecimalPlacesInvalid", "Decimal places must be a number from 0 to 6."));
                return;
            }

            if (dpEditFiscalStart.SelectedDate.HasValue != dpEditFiscalEnd.SelectedDate.HasValue ||
                dpEditFiscalStart.SelectedDate is DateTime fiscalStart &&
                dpEditFiscalEnd.SelectedDate is DateTime fiscalEnd &&
                fiscalEnd.Date < fiscalStart.Date)
            {
                ShowNotice(Loc.Get("CompanyEdit.FiscalDatesInvalid", "Enter both fiscal year dates and make sure the end date is not before the start date."));
                return;
            }

            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var profile = _editingCompanyRecord ?? new StoredCoRec
                {
                    Code = SelectedCompany.Code,
                    Enabled = true
                };
                profile.Name = name;
                profile.NameEn = nameEn;
                profile.TaxNumber = (txtEditTax.Text ?? string.Empty).Trim();
                profile.License = (txtEditLicense.Text ?? string.Empty).Trim();
                profile.Email = (txtEditEmail.Text ?? string.Empty).Trim();
                profile.Website = (txtEditWebsite.Text ?? string.Empty).Trim();
                profile.Phone = (txtEditPhone.Text ?? string.Empty).Trim();
                profile.Mobile = (txtEditMobile.Text ?? string.Empty).Trim();
                profile.AddressLine1 = (txtEditAddress.Text ?? string.Empty).Trim();
                profile.AddressLine2 = (txtEditAddress2.Text ?? string.Empty).Trim();
                profile.City = (txtEditCity.Text ?? string.Empty).Trim();
                profile.Country = (txtEditCountry.Text ?? string.Empty).Trim();
                profile.CurrencyCode = (txtEditCurrency.Text ?? string.Empty).Trim();
                profile.DecimalPlaces = decimalPlaces;
                profile.CalendarType = (txtEditCalendar.Text ?? string.Empty).Trim();
                profile.NumberGrouping = (txtEditGrouping.Text ?? string.Empty).Trim();
                profile.LanguageCode = (txtEditLanguage.Text ?? string.Empty).Trim();
                profile.CoaTemplateCode = (txtEditCoa.Text ?? string.Empty).Trim();
                profile.DefaultWarehouseName = (txtEditWarehouse.Text ?? string.Empty).Trim();
                profile.FiscalYearStart = dpEditFiscalStart.SelectedDate ?? default;
                profile.FiscalYearEnd = dpEditFiscalEnd.SelectedDate ?? default;
                profile.Notes = (txtEditNotes.Text ?? string.Empty).Trim();
                // Admin/provider fields are loaded into the form and the
                // service persists them — copy them back, or the edits
                // are silently discarded behind a success notice.
                profile.AdminUsername = (txtEditAdminUser.Text ?? string.Empty).Trim();
                profile.AdminFullName = (txtEditAdminName.Text ?? string.Empty).Trim();
                profile.DatabaseProvider = (txtEditDbProvider.Text ?? string.Empty).Trim();
                profile.DbPath = (txtEditDbPath.Text ?? string.Empty).Trim();
                // For a PostgreSQL company the edited database field is
                // the database name; keep the connection fields in step.
                if (DatabaseRuntime.IsPostgreSql(profile.DatabaseProvider))
                    profile.PgDatabase = profile.DbPath;
                profile.AltDbPath = (txtEditAltDbPath.Text ?? string.Empty).Trim();
                profile.BackupPath = (txtEditBackupPath.Text ?? string.Empty).Trim();
                profile.AltBackupPath = (txtEditAltBackupPath.Text ?? string.Empty).Trim();
                profile.BackupSchedule = (txtEditBackupSchedule.Text ?? string.Empty).Trim();
                profile.BackupTime = (txtEditBackupTime.Text ?? string.Empty).Trim();
                profile.AutoBackup = chkEditAutoBackup.IsChecked == true;

                var databaseUpdated = await CoRegSvc.UpdateCompanyProfileAsync(profile);

                ShowNotice(databaseUpdated
                    ? Loc.Get("CompanyEdit.Saved", "Company details saved.")
                    : Loc.Get("CompanyEdit.SavedLocallyDbFailed", "Company details were saved locally, but the database could not be updated."));
                ExitEditMode();
                await LoadCompaniesAsync();

                SelectedCompany = Companies.FirstOrDefault(c =>
                    string.Equals(c.Code, profile.Code, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "ComWin.xaml.BtnEditSave_Click");
                MessageBox.Show(ex.Message,
                    Loc.Get("Common.Error", "Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void BtnEditCancel_Click(object sender, RoutedEventArgs e)
        {
            ExitEditMode();
        }

        private void BtnMgmtDeleteMenu_Click(object sender, RoutedEventArgs e)
        {
            OpenDeleteMenu();
        }

        private void OpenDeleteMenu()
        {
            if (!EnsureSelection())
                return;

            var menu = btnMgmtDelete.ContextMenu;
            if (menu == null)
                return;

            menu.PlacementTarget = btnMgmtDelete;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            menu.IsOpen = true;
        }

        private async void BtnDeleteFromIndex_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureSelection())
                return;

            try
            {
                await CoLocalStore.RemoveFromIndexAsync(SelectedCompany!.Code);
                ShowNotice(Loc.Get("CompanyManagement.RemovedFromList",
                    "Company removed from list."));
                await LoadCompaniesAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "ComWin.xaml.BtnDeleteFromIndex_Click");
                MessageBox.Show(ex.Message,
                    Loc.Get("Common.Delete", "Delete"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void BtnDeleteFully_Click(object sender, RoutedEventArgs e)
        {
            if (!EnsureSelection())
                return;

            if (!AppHost.Permissions.Has(PermCat.Company.Delete))
            {
                AppHost.Errors.Report(ErrorCodes.PermissionDenied, null, "ComWin.xaml.BtnDeleteFully_Click");
                MessageBox.Show(
                    Loc.Get("CompanyManagement.PermissionDenied", "You do not have permission to permanently delete a company (ORG.COMPANY.DELETE)."),
                    Loc.Get("CompanyManagement.PermanentDeleteTitle", "Permanent Delete"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var confirm = MessageBox.Show(
                Loc.Get("CompanyManagement.ConfirmPermanentDelete",
                    "The selected company will be permanently deleted. This cannot be undone. Continue?"),
                Loc.Get("CompanyManagement.PermanentDeleteTitle", "Permanent Delete"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.OK)
                return;

            try
            {
                var ok = await CoRegSvc.DeleteCompanyFullyAsync(SelectedCompany!.Code);
                if (!ok)
                    await CoLocalStore.RemoveFromIndexAsync(SelectedCompany.Code);

                ShowNotice(Loc.Get("CompanyManagement.PermanentlyDeleted",
                    "Company permanently deleted."));
                await LoadCompaniesAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "ComWin.xaml.BtnDeleteFully_Click");
                MessageBox.Show(ex.Message,
                    Loc.Get("CompanyManagement.PermanentDeleteTitle", "Permanent Delete"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async void BtnMgmtReindex_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Mouse.OverrideCursor = Cursors.Wait;
                var count = await CoRegSvc.RebuildCompanyIndexAsync();
                await LoadCompaniesAsync();
                ShowNotice($"{Loc.Get("CompanyManagement.ReindexDone", "Company index rebuilt.")} ({count})");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "ComWin.xaml.BtnMgmtReindex_Click");
                MessageBox.Show(ex.Message,
                    Loc.Get("CompanyManagement.Reindex", "Reindex"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        private void BtnMgmtClose_Click(object sender, RoutedEventArgs e) => Close();

        private bool EnsureSelection()
        {
            if (SelectedCompany != null)
                return true;

            ShowNotice(Loc.Get("CompanySelection.SelectCompanyFirst",
                "Please select a company first."));
            return false;
        }

        private async Task ContinueToLoginAsync()
        {
            if (SelectedCompany == null)
            {
                MessageBox.Show(
                    Loc.Get("CompanySelection.SelectCompanyFirst", "Select a company first."),
                    Loc.Get("Application.Warning", "Warning"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            try
            {
                var all = await CoLocalStore.LoadAllAsync();
                var record = all.FirstOrDefault(c =>
                    string.Equals(c.Code, SelectedCompany.Code, StringComparison.OrdinalIgnoreCase) && c.Enabled);

                if (record == null)
                    throw new AppError(ErrorCodes.CompanyRecordNotFound, Loc.Get(
                        "CompanySelection.LocalRecordNotFound",
                        "The local company record could not be found."));

                if (record.PgBundled)
                    await PgBundle.EnsureStartedAsync(
                        PgConn.UnprotectPassword(record.PgPasswordProtected));

                await VerifyCompanyDatabaseAsync(record);
                var target = ConfigureRuntimeDatabase(record);
                // Opening a company must upgrade its existing database first:
                // run the full provider migration chain against this record's
                // connection before login loads permissions or any window
                // queries schema. A migration failure stops here with a
                // cataloged error instead of entering a behind-schema shell.
                SchemaBootstrapper.EnsureSchema(target.Provider, target.ConnectionString);
                AppHost.RebindDatabaseContext();
                    AppHost.RequireCompanyScope();

                WpfApp.Current.Properties["SelectedCompany"] = SelectedCompany;
                AppState.SetCompany(record.Code, record.Name, record.NameEn);
                WpfApp.Current.ShutdownMode = ShutdownMode.OnMainWindowClose;

                var loginWindow = new LogWin();
                WpfApp.Current.MainWindow = loginWindow;
                loginWindow.Show();
                loginWindow.Activate();
                Close();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.CompanyOpenFailed, ex, "ComWin.xaml.ContinueToLoginAsync");
                MessageBox.Show(
                    $"{Loc.Get("CompanySelection.OpenLoginFailed", "Failed to open login")}:\n{ex.Message}",
                    Loc.Get("Application.Error", "Error"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private static async Task VerifyCompanyDatabaseAsync(StoredCoRec record)
        {
            var provider = DatabaseProviderNames.Normalize(record.DatabaseProvider);
            if (DatabaseRuntime.IsSqlite(provider))
            {
                if (string.IsNullOrWhiteSpace(record.DbPath))
                    throw new AppError(ErrorCodes.CompanyDatabasePathMissing, Loc.Get(
                        "CompanySelection.SqlitePathMissing",
                        "Company database path is not set."));

                var connectionString = DatabaseRuntime.NormalizeSqliteConnectionString(record.DbPath);
                var dataSource = DatabaseRuntime.GetSqliteDataSource(connectionString);
                if (string.IsNullOrWhiteSpace(dataSource) || !File.Exists(dataSource))
                    throw new AppError(ErrorCodes.DatabaseFileMissing,
                        Loc.Get("CompanySelection.DatabaseFileMissing", "Company database file not found."));

                await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(connectionString);
                await connection.OpenAsync();
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='companies'";
                var count = Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
                if (count != 1)
                    throw new AppError(ErrorCodes.DatabaseNotInitialized, Loc.Get(
                        "CompanySelection.DatabaseNotInitialized",
                        "Company database file is not properly initialized."));
                return;
            }

            if (DatabaseRuntime.IsPostgreSql(provider))
            {
                var recordCs = PgConn.BuildRecordConnectionString(record);
                if (recordCs is null)
                {
                    // Legacy record without its own connection fields:
                    // it still needs a database name, and opening uses
                    // the configured connection (see ConfigureRuntimeDatabase).
                    if (string.IsNullOrWhiteSpace(record.DbPath))
                        throw new AppError(ErrorCodes.PostgresDatabaseNameMissing, Loc.Get(
                            "CompanySelection.PgDatabaseMissing",
                            "PostgreSQL database name is not set."));
                    return;
                }

                try
                {
                    await using var connection = new NpgsqlConnection(recordCs);
                    await connection.OpenAsync();
                    await using var command = new NpgsqlCommand(
                        "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'companies'",
                        connection);
                    var count = Convert.ToInt32(await command.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
                    if (count != 1)
                        throw new AppError(ErrorCodes.DatabaseNotInitialized, Loc.Get(
                            "CompanySelection.DatabaseNotInitialized",
                            "Company database file is not properly initialized."));
                }
                catch (AppError)
                {
                    throw;
                }
                catch (Exception ex) when (ex is NpgsqlException or TimeoutException)
                {
                    throw new AppError(ErrorCodes.DatabaseConnectionFailed, Loc.Get(
                        "CompanySelection.PgConnectionFailed",
                        "Could not connect to the PostgreSQL server."), ex);
                }
                return;
            }

            throw new AppError(ErrorCodes.UnsupportedDatabaseProvider,
                Loc.Get("CompanySelection.UnsupportedProvider",
                    "Unsupported database provider.") + $" ({record.DatabaseProvider})");
        }

        private static void ShowNotice(string english)
        {
            MessageBox.Show(
                english,
                Loc.Get("Common.Notice", "Notice"),
                MessageBoxButton.OK,
                MessageBoxImage.Information);
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string? name = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public class CompanyItem
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        public string NameEn { get; set; } = "";
        public string Code { get; set; } = "";

        /// <summary>Database location shown under the company name
        /// (Al-Ameen Files-window file-info pattern).</summary>
        public string DbInfo { get; set; } = "";

        public string GetDisplayName(string? languageCode)
        {
            var lang = (languageCode ?? "en").Trim();
            string pick;
            if (lang.StartsWith("ar", StringComparison.OrdinalIgnoreCase))
            {
                pick = FirstNonEmpty(Name, NameEn);
            }
            else
            {
                pick = FirstNonEmpty(NameEn, Name);
            }

            pick = StripLeadingCode(pick);
            if (string.IsNullOrWhiteSpace(pick) || IsMostlyCode(pick))
                return "Unnamed company";
            return pick;
        }

        private static string FirstNonEmpty(params string?[] values)
        {
            foreach (var v in values)
            {
                if (!string.IsNullOrWhiteSpace(v))
                    return v.Trim();
            }
            return string.Empty;
        }

        private static string StripLeadingCode(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            var s = value.Trim();
            if (s.Length >= 3 && char.IsDigit(s[0]))
            {
                var i = 0;
                while (i < s.Length && (char.IsDigit(s[i]) || s[i] == ' '))
                    i++;
                while (i < s.Length && (s[i] == '-' || s[i] == ':' || s[i] == ' '))
                    i++;
                if (i > 0 && i < s.Length)
                    s = s[i..].Trim();
            }
            return s;
        }

        private static bool IsMostlyCode(string value)
        {
            var t = value.Trim();
            if (t.Length == 0) return true;
            return t.All(c => char.IsDigit(c) || char.IsWhiteSpace(c));
        }

        public string DisplayName => GetDisplayName(ShouTech.App.App.CurrentLanguageCode);

        public override string ToString() => DisplayName;
    }
}