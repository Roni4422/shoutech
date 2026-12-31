using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.App.ViewModels;
using WpfApp = System.Windows.Application;

using ShouTech.Domain;
namespace ShouTech.App.Views
{
    public partial class LogWin : Window
    {
        private readonly LogWinVM _viewModel;
        private bool _syncingPassword;

        public LogWin()
        {
            _viewModel = new LogWinVM();
            _viewModel.LoginSucceeded += OnLoginSucceeded;
            _viewModel.RequestClose += OnRequestClose;
            _viewModel.RequestFocusUsername += FocusUsername;
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;

            InitializeComponent();
            VisuId.ApplyWindow(this);
            SourceInitialized += (_, _) => ApplyCustomTitleBarColor();
            DataContext = _viewModel;
            ApplyWindowDirection();
            Loaded += (_, _) =>
            {
                ApplyWindowDirection();
            };

            Loaded += OnLoaded;
            ContentRendered += OnContentRendered;
            PreviewKeyDown += OnPreviewKeyDown;
        }

        private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(LogWinVM.Password))
                SyncPasswordBoxFromViewModel();
            else if (e.PropertyName == nameof(LogWinVM.IsPasswordVisible))
                SyncPasswordOnVisibilityChanged();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            UiLoczr.ApplyToWindow(this);
            _viewModel.InitializeFromSelectedCompany();
        }

        private void OnContentRendered(object? sender, EventArgs e)
        {
            Activate();
            // Enterprise login UX: password is the primary input on startup.
            // Username remains available for editing, but the caret always starts in password.
            FocusPassword();
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter && _viewModel.LoginCommand.CanExecute(null))
            {
                e.Handled = true;
                _viewModel.LoginCommand.Execute(null);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                _viewModel.CancelCommand.Execute(null);
            }
        }

        private void PasswordBox_PasswordChanged(object sender, RoutedEventArgs e)
        {
            if (_syncingPassword || sender is not PasswordBox passwordBox)
                return;

            _viewModel.Password = passwordBox.Password;
        }

        private void SyncPasswordBoxFromViewModel()
        {
            if (_viewModel.IsPasswordVisible || txtPassword.Password == _viewModel.Password)
                return;

            _syncingPassword = true;
            txtPassword.Password = _viewModel.Password;
            _syncingPassword = false;
        }

        private void SyncPasswordOnVisibilityChanged()
        {
            if (_viewModel.IsPasswordVisible)
                _viewModel.Password = txtPassword.Password;
            else
                SyncPasswordBoxFromViewModel();
        }

        private void FocusPassword()
        {
            txtPassword.Focus();
            Keyboard.Focus(txtPassword);
        }

        private void FocusUsername()
        {
            txtUsername.Focus();
            Keyboard.Focus(txtUsername);
            txtUsername.SelectAll();
        }

        private async void OnLoginSucceeded()
		{
			try
			{
				// Record the company that was successfully opened.
				await CoLocalStore.MarkAsLastOpenedAsync(
					AppState.CurrentCompanyCode ?? string.Empty);
			}
			catch (Exception exL128)
			{
				AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL128, "LogWin.xaml.OnLoginSucceeded");
				// Failure to update company order must not block login.
			}

			WpfApp.Current.ShutdownMode = ShutdownMode.OnMainWindowClose;

			// POS standalone: the defined terminal's different entry
			// password (Man, 2026-12-09) opens only that POS; a
			// POS-only user's application password also opens PosWin
			// directly. No MWin is reachable on either route.
			if (!string.IsNullOrWhiteSpace(_viewModel.PosTerminalCode)
				|| PosStandaloneRoute.IsPosOnly(UsrSession.IsAdministrator, AppHost.Permissions.GetCurrentPermissions()))
			{
				OpenPosStandalone(_viewModel.PosTerminalCode);
				Close();
				return;
			}

			if (AppState.InactiveMainWindow is MWin existingMain && existingMain.IsVisible)
			{
				AppState.InactiveMainWindow = null;
				ShellContext.RestampAllOpenWindows();

				if (existingMain.DataContext is MainShVM vm)
				{
					vm.RefreshAfterCompanySession();
					vm.UnfreezeAfterCompanyLogin();
				}
				existingMain.UnfreezeAfterCompanyLogin();

				existingMain.IsEnabled = true;
				existingMain.Activate();
				existingMain.Focus();
				Close();
				return;
			}

			StartupTiming.Mark("MWinConstructBegin");
			var main = new MWin();
			StartupTiming.Mark("MWinConstructed");
			WpfApp.Current.MainWindow = main;
			main.Show();
			main.Activate();
			StartupTiming.Mark("MWinShown");
			_ = main.Dispatcher.BeginInvoke(
				System.Windows.Threading.DispatcherPriority.ApplicationIdle,
				new Action(() => StartupTiming.Mark("MWinInteractive")));
			Close();
		}

        private static void OpenPosStandalone(string? terminalCode = null)
        {
            // A frozen shell from a company switch must never be
            // reachable from a POS-only session: discard it instead
            // of reactivating it. Explicit shutdown mode keeps the
            // process alive across the shell close; the POS window
            // then becomes the session's main window.
            if (AppState.InactiveMainWindow is MWin shell)
            {
                AppState.InactiveMainWindow = null;
                WpfApp.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                try { shell.Close(); }
                catch (Exception exShell)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exShell, "LogWin.OpenPosStandalone.CloseShell");
                }
            }

            var pos = new PosWin(standalone: true, terminalCode: terminalCode) { Owner = null };
            WpfApp.Current.MainWindow = pos;
            WpfApp.Current.ShutdownMode = ShutdownMode.OnMainWindowClose;
            pos.Show();
            pos.Activate();
        }

        private void OnRequestClose()
        {
            // During a company handoff, cancellation ends the pending target session.
            // The previous company is NOT restored, and the shell remains frozen.
            // File → Open is the only route to start another company login.
            if (AppState.InactiveMainWindow is MWin shell && shell.IsVisible)
            {
                AppState.CurrentUser = null;
                AppState.ClearCompany();
                ShellContext.RestampAllOpenWindows();
                try { WpfApp.Current.Properties.Remove("SelectedCompany"); } catch (Exception exL168) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL168, "LogWin.xaml.OnRequestClose"); }

                try { Close(); } catch (Exception exL170) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL170, "LogWin.xaml.OnRequestClose"); }
                shell.Activate();
                shell.Focus();
                return;
            }

            Close();
        }

        private void ApplyWindowDirection()
        {
            try
            {
                LangDirSv.ApplyToWindow(this, ShellContext.LanguageCode);
            }
            catch (Exception exL185)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL185, "LogWin.xaml.ApplyWindowDirection");
            }
        }

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR    = 36;

        private void ApplyCustomTitleBarColor()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                // Slate accent #51708E in BGR = 0x8E7051
                int captionColor = 0x8E7051;
                int result = DwmSetWindowAttribute(
                    hwnd,
                    DWMWA_CAPTION_COLOR,
                    ref captionColor,
                    sizeof(int));

                if (result != 0)
                    return;

                // White text
                int textColor = 0xFFFFFF;
                result = DwmSetWindowAttribute(
                    hwnd,
                    DWMWA_TEXT_COLOR,
                    ref textColor,
                    sizeof(int));
            }
            catch (Exception exL241)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL241, "LogWin.xaml.ApplyCustomTitleBarColor");
            }
        }

    }
}