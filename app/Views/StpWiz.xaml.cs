using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views
{
    public enum StpWizMode
    {
        FirstRun,
        NewCompany
    }

    public partial class StpWiz : Window
    {
        #region Constants and Fields

        private const int MinStep = 1;
        private const int MaxStep = 4;
        private static readonly string[] CalendarTypeKeys = ["Options.Gregorian", "Options.Hijri"];
        private static readonly string[] BackupScheduleKeys = ["Options.Hourly", "Options.Daily", "Options.Weekly", "Options.Monthly"];
        private static readonly string[] LanguageKeys =
        [
            "Options.Arabic", "Options.EnglishUS", "Options.English", "Options.FrenchFR",
            "Options.French", "Options.TurkishTR", "Options.Turkish"
        ];

        private readonly StpWizMode _mode;
        private readonly DispatcherTimer _autoProgressTimer;

        private int _currentStep = MinStep;
        private bool _isSaving;
        private bool _isFinishInProgress;
        private bool _isUserInteracted;
        private bool _isCheckingPasswordAvailability;
        private bool _langUserTouched;
        private bool _syncingLanguageCombo;
        private string _lastTaxPromptCountryCode = string.Empty;

        #endregion

        #region Public Properties

        public bool IsSaving => _isSaving;

        public bool CompletedSuccessfully { get; private set; }

        public string? CreatedCompanyCode { get; private set; }

        #endregion

        #region Constructors

        public StpWiz(StpWizMode mode, Window? owner = null)
        {
            _mode = mode;

            InitializeComponent();
            InitializeCountryPicker();
            VisuId.ApplyWindow(this);

            ConfigureOwnership(owner);

            SourceInitialized += (_, _) => ApplyCustomTitleBarColor();

            NumberSubstitution.SetSubstitution(
                this,
                NumberSubstitutionMethod.European);

            InitializeWizardUi();
            LoadDefaults();
            SyncLanguageComboWithApp();
            ApplyModeTexts();
            ApplyWizardLocalization();

            _autoProgressTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(3.0)
            };

            _autoProgressTimer.Tick += AutoProgressTimer_Tick;

            RegisterEventHandlers();
            AppServiceHost.Localization.LanguageChanged += OnApplicationLanguageChanged;
            Closed += (_, _) => AppServiceHost.Localization.LanguageChanged -= OnApplicationLanguageChanged;
            UpdateStepUi();

            Loaded += async (_, __) =>
            {
                ApplyWizardLocalization();

                if (_mode == StpWizMode.NewCompany)
                {
                    await PopulateManagedStoragePathsAsync();
                }
            };

            if (_mode == StpWizMode.FirstRun)
            {
                _autoProgressTimer.Start();
            }

            // Title is applied only by ApplyWizardLocalization (Arabic/English/…).
            // Do not force an English Title here after localization.
        }

        #endregion

        #region Window Configuration

        private void ConfigureOwnership(Window? explicitOwner)
        {
            if (explicitOwner != null &&
                explicitOwner != this &&
                explicitOwner.IsVisible)
            {
                Owner = explicitOwner;
                WindowStartupLocation = WindowStartupLocation.CenterScreen;
            }
            else
            {
                var fallbackOwner =
                    System.Windows.Application.Current?.MainWindow ??
                    GetActiveWindow();

                if (fallbackOwner != null &&
                    fallbackOwner != this &&
                    fallbackOwner.IsVisible)
                {
                    Owner = fallbackOwner;
                    WindowStartupLocation =
                        WindowStartupLocation.CenterScreen;
                }
                else
                {
                    WindowStartupLocation =
                        WindowStartupLocation.CenterScreen;
                }
            }

            ShowInTaskbar = true;
        }

        private static Window? GetActiveWindow()
        {
            var app = System.Windows.Application.Current;

            if (app == null)
            {
                return null;
            }

            return app.Windows
                .OfType<Window>()
                .FirstOrDefault(w => w.IsActive && w.IsVisible);
        }

        #endregion

        #region Native Window Styling

        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd,
            int attr,
            ref int attrValue,
            int attrSize);

        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;

        private void ApplyCustomTitleBarColor()
        {
            try
            {
                var hwnd = new WindowInteropHelper(this).Handle;

                if (hwnd == IntPtr.Zero)
                {
                    return;
                }

                // Slate accent #51708E in BGR format.
                int captionColor = 0x8E7051;

                var result = DwmSetWindowAttribute(
                    hwnd,
                    DWMWA_CAPTION_COLOR,
                    ref captionColor,
                    sizeof(int));

                if (result != 0)
                {
                    return;
                }

                // Use white title bar text.
                int textColor = 0xFFFFFF;

                result = DwmSetWindowAttribute(
                    hwnd,
                    DWMWA_TEXT_COLOR,
                    ref textColor,
                    sizeof(int));

                if (result != 0)
                {
                    return;
                }
            }
            catch (Exception exL222)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL222, "StpWiz.xaml.ApplyCustomTitleBarColor");
                // Native title bar styling is optional.
            }
        }

        #endregion

        #region Initialization

        private void InitializeWizardUi()
        {
            UpdateCurrencyOptions();
            cmbCurrency.SelectedIndex = 0;

            LoadCoaTemplatesIntoCombo();

            if (txtDefaultWarehouse != null &&
                string.IsNullOrWhiteSpace(txtDefaultWarehouse.Text))
            {
                txtDefaultWarehouse.Text = W("Fields.DefaultWarehouseName", "Main Warehouse");
            }

            var currentYear = AppClock.Today.Year;

            dpFiscalStart.SelectedDate =
                new DateTime(currentYear, 1, 1);

            dpFiscalEnd.SelectedDate =
                new DateTime(currentYear, 12, 31);

            UpdateFiscalHint();
        }

        private void UpdateCurrencyOptions()
        {
            var selectedCode = (cmbCurrency.SelectedItem as CurrencyOption)?.Currency.Code;
            cmbCurrency.ItemsSource = ArabCurr.All
                .Select(currency => new CurrencyOption(
                    currency,
                    W($"Currencies.{currency.Code}", currency.Code)))
                .ToList();
            cmbCurrency.DisplayMemberPath = nameof(CurrencyOption.Display);
            if (!string.IsNullOrWhiteSpace(selectedCode))
                cmbCurrency.SelectedItem = cmbCurrency.Items
                    .OfType<CurrencyOption>()
                    .FirstOrDefault(option => option.Currency.Code == selectedCode);
        }

        public sealed record CurrencyOption(ArabCurr Currency, string Display)
        {
            public override string ToString() => Display;
        }

        /// <summary>
        /// Defines the available chart of accounts templates.
        /// </summary>
        public sealed class CoaTemplateItem
        {
            public string Code { get; init; } = "";
            public string DisplayKey { get; init; } = "";
            public string Display { get; set; } = "";
            public string FileName { get; init; } = "";
            public string? Country { get; init; }
            public override string ToString() => Display;

            public static List<CoaTemplateItem> FromDisk()
            {
                var items = new List<CoaTemplateItem>();
                try
                {
                    foreach (var info in CoaTemplatesSvc.GetAvailableTemplates())
                    {
                        // Display the chart name only: never a
                        // code, country, file name or path.
                        var display = string.IsNullOrWhiteSpace(info.NameEn)
                            ? info.Code
                            : info.NameEn;

                        items.Add(new CoaTemplateItem
                        {
                            Code = string.IsNullOrWhiteSpace(info.Code) ? Path.GetFileNameWithoutExtension(info.FileName) : info.Code,
                            DisplayKey = string.IsNullOrWhiteSpace(info.Code) ? info.FileName : $"Coa.{info.Code}",
                            Display = display,
                            FileName = info.FileName,
                            Country = info.Country
                        });
                    }
                }
                catch (Exception exL307)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL307, "StpWiz.xaml.FromDisk");
                    // Fall through to empty list; a minimal fallback is added below.
                }

                if (items.Count == 0)
                {
                    items.Add(new CoaTemplateItem
                    {
                        Code = "SIMPLE",
                        DisplayKey = "Coa.Simple",
                        Display = "Simple",
                        FileName = "simple.shc"
                    });
                }

                return items
                    .OrderBy(x => x.Code, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }

        private void LoadCoaTemplatesIntoCombo()
        {
            if (cmbCoaTemplate == null)
                return;

            var items = CoaTemplateItem.FromDisk();
            cmbCoaTemplate.ItemsSource = items;
            cmbCoaTemplate.DisplayMemberPath = nameof(CoaTemplateItem.Display);
            cmbCoaTemplate.SelectedValuePath = nameof(CoaTemplateItem.Code);

            var simple = items.FirstOrDefault(x =>
                string.Equals(x.Code, "SIMPLE", StringComparison.OrdinalIgnoreCase));
            cmbCoaTemplate.SelectedItem = simple ?? (items.Count > 0 ? items[0] : null);
        }

        private void RegisterEventHandlers()
        {
            btnCancel.Click += BtnCancel_Click;
            btnBack.Click += BtnBack_Click;
            btnNext.Click += BtnNext_Click;
            btnFinish.Click += BtnFinish_Click;

            if (cmbLanguageCode != null)
            {
                cmbLanguageCode.SelectionChanged += (_, _) =>
                {
                    if (_syncingLanguageCombo)
                    {
                        return;
                    }

                    _langUserTouched = true;
                    ApplyWizardLocalization();
                };
            }

            dpFiscalStart.SelectedDateChanged +=
                (_, _) => UpdateFiscalHint();

            dpFiscalEnd.SelectedDateChanged +=
                (_, _) => UpdateFiscalHint();

            txtAdminUser.TextChanged +=
                TxtAdminUser_TextChanged;

            txtAdminPassword.PasswordChanged +=
                TxtAdminPassword_PasswordChanged;

            cmbDbProvider.SelectionChanged +=
                (_, _) => UpdateDbUi();

            btnTestPg.Click +=
                async (_, _) => await TestPgConnectionAsync();

            btnPgPasswordEye.Checked +=
                (_, _) => SetPgPasswordVisible(true);

            btnPgPasswordEye.Unchecked +=
                (_, _) => SetPgPasswordVisible(false);

            txtPgPasswordVisible.TextChanged +=
                (_, _) =>
                {
                    if (txtPgPasswordVisible.Visibility == Visibility.Visible)
                        txtPgPassword.Password = txtPgPasswordVisible.Text;
                };

            PreviewMouseDown +=
                (_, _) => StopAutoProgressOnUserAction();

            PreviewKeyDown +=
                StpWiz_PreviewKeyDown;
        }

        private void LoadDefaults()
        {
            if (_mode == StpWizMode.FirstRun)
            {
                // No fabricated sample company: this branch previously
                // pre-filled a complete fake company (name, tax number,
                // phones, license) that was persisted verbatim if the user
                // clicked through the wizard. All identity fields start
                // empty so the saved company is the user's real data.
                txtCompanyName.Text = string.Empty;
                txtCompanyNameEn.Text = string.Empty;
                txtTaxNumber.Text = string.Empty;
                txtEmail.Text = string.Empty;
                txtWebsite.Text = string.Empty;
                txtPhone.Text = string.Empty;
                txtMobile.Text = string.Empty;
                txtAddressLine1.Text = string.Empty;
                txtAddressLine2.Text = string.Empty;
                txtCity.Text = string.Empty;
                cmbCountry.SelectedIndex = 0;
                chkEnableTaxSystem.IsChecked = false;
                chkEnableTaxSystem.IsEnabled = false;
                txtLicense.Text = string.Empty;
                txtNotes.Text = string.Empty;

                txtAdminUser.Text = string.Empty;
                txtAdminFullName.Text = string.Empty;
                txtAdminPassword.Password = string.Empty;
                txtAdminPasswordConfirm.Password = string.Empty;

                txtDbPath.Text =
                    @"C:\ShouTech\Data\Database";

                txtAltDbPath.Text =
                    @"C:\ShouTech\Data\Alternate";

                txtBkpPath.Text =
                    @"C:\ShouTech\Backup";

                txtAltBkpPath.Text =
                    @"C:\ShouTech\Backup\Alternate";

                return;
            }

            txtCompanyName.Text = string.Empty;
            txtCompanyNameEn.Text = string.Empty;
            txtTaxNumber.Text = string.Empty;
            txtEmail.Text = string.Empty;
            txtWebsite.Text = string.Empty;
            txtPhone.Text = string.Empty;
            txtMobile.Text = string.Empty;
            txtAddressLine1.Text = string.Empty;
            txtAddressLine2.Text = string.Empty;
            txtCity.Text = string.Empty;
            cmbCountry.SelectedIndex = 0;
            chkEnableTaxSystem.IsChecked = false;
            chkEnableTaxSystem.IsEnabled = false;
            txtLicense.Text = string.Empty;
            txtNotes.Text = string.Empty;

            txtAdminUser.Text = string.Empty;
            txtAdminFullName.Text = string.Empty;
            txtAdminPassword.Password = string.Empty;
            txtAdminPasswordConfirm.Password = string.Empty;

            txtDbPath.Text = string.Empty;
            txtAltDbPath.Text = string.Empty;
            txtBkpPath.Text = string.Empty;
            txtAltBkpPath.Text = string.Empty;

            if (_mode == StpWizMode.NewCompany)
            {
                _ = PopulateManagedStoragePathsAsync();
            }
        }

        #endregion

        #region Language Handling

        private void SyncLanguageComboWithApp()
        {
            try
            {
                if (cmbLanguageCode == null)
                {
                    return;
                }

                var appLang =
                    NormalizeLang(
                        ShouTech.App.App.CurrentLanguageCode);

                ComboBoxItem? best = null;
                ComboBoxItem? fallback = null;

                foreach (var item in
                    cmbLanguageCode.Items.OfType<ComboBoxItem>())
                {
                    var tag =
                        NormalizeLang(item.Tag?.ToString());

                    if (string.IsNullOrEmpty(tag))
                    {
                        continue;
                    }

                    if (tag == appLang)
                    {
                        best = item;
                        break;
                    }

                    if (fallback == null &&
                        tag.StartsWith(
                            appLang,
                            StringComparison.Ordinal))
                    {
                        fallback = item;
                    }
                }

                _syncingLanguageCombo = true;

                try
                {
                    cmbLanguageCode.SelectedItem =
                        best ??
                        fallback ??
                        cmbLanguageCode.Items
                            .OfType<ComboBoxItem>()
                            .FirstOrDefault();
                }
                finally
                {
                    _syncingLanguageCombo = false;
                }

                // Follow the application language until the user
                // explicitly changes the language selector.
                _langUserTouched = false;
            }
            catch (Exception exL519)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL519, "StpWiz.xaml.SyncLanguageComboWithApp");
            }
        }

        private static string NormalizeLang(string? code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return "ar";
            }

            code = code
                .Trim()
                .ToLowerInvariant()
                .Replace('_', '-');

            if (code.StartsWith(
                "en",
                StringComparison.Ordinal))
            {
                return "en";
            }

            if (code.StartsWith(
                "fr",
                StringComparison.Ordinal))
            {
                return "fr";
            }

            if (code.StartsWith(
                "tr",
                StringComparison.Ordinal))
            {
                return "tr";
            }

            if (code.StartsWith(
                "ar",
                StringComparison.Ordinal))
            {
                return "ar";
            }

            return code.Split('-')[0];
        }

        private void ApplyModeTexts()
        {
            ApplyWizardLocalization();
        }

        private void OnApplicationLanguageChanged(object? sender, EventArgs e)
        {
            if (_langUserTouched)
                return;

            SyncLanguageComboWithApp();
            ApplyWizardLocalization();
        }

        private string Msg(
            string ar,
            string en,
            string fr,
            string tr)
        {
            return ResolveWizardLanguage() switch
            {
                "en" => en,
                "fr" => fr,
                "tr" => tr,
                _ => ar
            };
        }

        private string ResolveWizardLanguage()
        {
            // The application language is the primary language.
            // The combo box overrides it only after user interaction.
            if (_langUserTouched)
            {
                try
                {
                    var tag =
                        (cmbLanguageCode?.SelectedItem
                            as ComboBoxItem)?.Tag?.ToString();

                    if (!string.IsNullOrWhiteSpace(tag))
                    {
                        return NormalizeLang(tag);
                    }
                }
                catch (Exception exL613)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL613, "StpWiz.xaml.ResolveWizardLanguage");
                }
            }

            try
            {
                return NormalizeLang(
                    ShouTech.App.App.CurrentLanguageCode);
            }
            catch (Exception exL623)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL623, "StpWiz.xaml.ResolveWizardLanguage");
                return "ar";
            }
        }

        private string GetStepTitle(
            int step,
            string lang)
        {
            var key = step switch
            {
                1 => "CompanyIdentity",
                2 => "CurrencyFormats",
                3 => "AdministratorAccount",
                4 => "StorageBackup",
                _ => "SetupWizard"
            };
            var fallback = step switch
            {
                1 => "Company identity",
                2 => "Currency, formats and fiscal year",
                3 => "Administrator account",
                4 => "Storage backup",
                _ => "Setup wizard"
            };
            return W($"Steps.{key}", fallback);
        }

        #endregion

        #region Wizard Localization

        private void ApplyWizardLocalization()
        {
            var lang = ResolveWizardLanguage();

            try
            {
                // Central language direction service (RTL for Arabic, LTR otherwise).
                // Sets Window.FlowDirection so the entire visual tree (labels, fields,
                // buttons, chrome content) flips with the language.
                LangDirSv.ApplyToWindow(this, lang);
            }
            catch (Exception exL667)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL667, "StpWiz.xaml.ApplyWizardLocalization");
            }

            // Keep the root layout flowing with the window (defensive if a parent overrides).
            try
            {
                if (rootLayout != null)
                    rootLayout.FlowDirection = LangDirSv.GetFlowDirection(lang);
            }
            catch (Exception exL677)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL677, "StpWiz.xaml.ApplyWizardLocalization");
            }

            Title = W(_mode == StpWizMode.NewCompany ? "Title.NewCompany" : "Title.Setup", _mode == StpWizMode.NewCompany ? "New company — ShouTech ERP" : "Company setup — ShouTech ERP");

            txtHeaderTitle.Text = W(_mode == StpWizMode.NewCompany ? "Header.NewCompany" : "Header.Setup", _mode == StpWizMode.NewCompany ? "New company wizard" : "Organization setup wizard");
            btnCancel.Content = W("Buttons.Cancel", "Cancel");
            btnBack.Content = W("Buttons.Back", "Back");
            btnNext.Content = W("Buttons.Next", "Next");
            chkEnableTaxSystem.Content = W("TaxAutoActivationStatus", "The selected country's tax system is activated automatically");

            if (!_isSaving)
            {
                btnFinish.Content = W("Buttons.Finish", "Finish");
            }

            SetText("lblPage2Section", "Company data" );

            SetText("lblCompanyNameAr", "Company name *" );

            SetText("lblCompanyNameEn", "English name" );

            SetText("lblTaxNumber", "Tax number" );

            SetText("lblLicense", "Commercial license" );

            SetText("lblEmail", "Email" );

            SetText("lblWebsite", "Website" );

            SetText("lblAuto8", "Phone *" );

            SetText("lblAuto9", "Mobile" );

            SetText("lblAuto10", "Address 1 *" );

            SetText("lblAuto11", "Address 2" );

            SetText("lblCity", "City" );

            SetText("lblCountry", "Country" );

            SetText("lblAuto14", "Notes" );

            SetText("lblAuto15", "Fiscal year" );

            SetText("lblAuto16", "Set the fiscal year start and end dates." );

            SetText("lblAuto17", "From date *" );

            SetText("lblAuto18", "To date *" );

            SetText("lblAuto19", "Currency & language" );

            SetText("lblAuto20", "Default currency *" );

            SetText("lblAuto21", "Decimal places" );

            SetText("lblAuto22", "Calendar type" );

            SetText("lblAuto23", "Number grouping" );

            SetText("lblAuto24", "User language" );

            SetText("lblAuto25", "System administrator" );

            SetText("lblAuto26", "Create the first administrator account for this company." );

            SetText("lblAuto27", "Username *" );

            SetText("lblAuto28", "Full name" );

            SetText("lblAuto29", "Password *" );

            SetText("lblAuto30", "Confirm password *" );

            SetText("lblAuto31", "Storage backup" );

            SetText("lblAuto32", "Database path *" );

            SetText("lblAuto33", "Alternate path" );

            SetText("lblAuto34", "Backup path *" );

            SetText("lblAuto35", "Additional backup" );

            SetText("lblAuto36", "Frequency" );

            SetText("lblAuto37", "Backup time" );

            SetText("lblCoaTemplate", "Accounts chart" );
            SetText("lblDefaultWarehouse", "Warehouse name" );

            SetText("lblDbSection", "Database" );
            SetText("lblDbProvider", "Database type *" );
            SetText("lblDbHint", "SQLite is the default. Choose PostgreSQL for a server database." );
            SetText("lblPgHost", "PostgreSQL host *" );
            SetText("lblPgPort", "Port *" );
            SetText("lblPgDatabase", "Database name *" );
            SetText("lblPgUsername", "User name *" );
            SetText("lblPgPassword", "Password *" );
            SetText("lblPgPasswordHint", "The password you chose when PostgreSQL was installed. Only you know it." );

            if (btnTestPg != null)
                btnTestPg.Content = W("Buttons.TestConnection", "Test connection");

            if (txtDefaultWarehouse != null)
            {
                txtDefaultWarehouse.ToolTip = W("Fields.DefaultWarehouseHint", "Created automatically with the company");
                var knownDefaults = new[]
                {
                    "", "Main Warehouse", "\u0627\u0644\u0645\u0633\u062a\u0648\u062f\u0639 \u0627\u0644\u0631\u0626\u064a\u0633\u064a",
                    "Depot principal", "Ana depo"
                };
                if (knownDefaults.Contains(txtDefaultWarehouse.Text.Trim(), StringComparer.OrdinalIgnoreCase))
                    txtDefaultWarehouse.Text = W("Fields.DefaultWarehouseName", "Main Warehouse");
            }

            SetLocalizedComboItemLabels(cmbCalendarType, CalendarTypeKeys);
            SetLocalizedComboItemLabels(cmbBackupSchedule, BackupScheduleKeys);
            SetLocalizedComboItemLabels(cmbLanguageCode, LanguageKeys);
            UpdateCurrencyOptions();
            if (cmbCoaTemplate?.ItemsSource is System.Collections.IEnumerable source)
            {
                foreach (var item in source)
                {
                    if (item is CoaTemplateItem template)
                        template.Display = W(template.DisplayKey, template.Display);
                }
                cmbCoaTemplate.Items.Refresh();
            }

            try
            {
                if (chkAutoBackup != null)
                {
                    chkAutoBackup.Content = W("Fields.EnableAutoBackup", "Automatic backup");
                }
            }
            catch (Exception exL794)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL794, "StpWiz.xaml.ApplyWizardLocalization");
            }

            UpdateStepTitle(lang);
            UpdateFiscalHint();

            // Navigation strip: no local direction handling. The strip
            // inherits the window FlowDirection (central LangDirSv), so under
            // RTL the StackPanel mirrors the declared XAML order
            // (Cancel, Back, Next, Finish) and aligns to the reading-start
            // edge — the primary action lands exactly where the previous
            // hand-rolled reorder logic put it, in both directions.
        }

        private void UpdateStepTitle(string lang)
        {
            var stepTitle =
                GetStepTitle(_currentStep, lang);

            txtStepTitle.Text = string.Format(
                CultureInfo.CurrentCulture,
                W("Steps.Format", "Step {0} of {1} — {2}"),
                _currentStep,
                MaxStep,
                stepTitle);
        }

        private void SetText(
            string controlName,
            string englishFallback)
        {
            try
            {
                if (FindName(controlName)
                    is not TextBlock textBlock)
                {
                    return;
                }

                var resolved = W($"Fields.{controlName}", englishFallback);

                // Required fields carry a trailing " *"; render the
                // star in the central error (red) brush so required
                // fields stand out in every language.
                if (resolved.EndsWith(" *", StringComparison.Ordinal))
                {
                    textBlock.Inlines.Clear();
                    textBlock.Inlines.Add(new Run(resolved[..^2]));

                    var star = new Run(" *");
                    if (TryFindResource("ErrorBrush") is Brush errorBrush)
                    {
                        star.Foreground = errorBrush;
                    }

                    textBlock.Inlines.Add(star);
                }
                else
                {
                    textBlock.Text = resolved;
                }
            }
            catch (Exception exL853)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL853, "StpWiz.xaml.SetText");
            }
        }

        private string W(string key, string englishFallback)
            => AppServiceHost.Localization.GetString(
                $"CompanyWizard.{key}",
                ResolveWizardLanguage(),
                englishFallback);

        private void SetLocalizedComboItemLabels(
            ComboBox? combo,
            string[] keys)
        {
            if (combo == null)
                return;
            for (var i = 0; i < combo.Items.Count && i < keys.Length; i++)
            {
                if (combo.Items[i] is ComboBoxItem item)
                    item.Content = W(keys[i], item.Content?.ToString() ?? string.Empty);
            }
        }

        #endregion

        #region Navigation

        private void UpdateStepUi()
        {
            var lang = ResolveWizardLanguage();

            UpdateStepTitle(lang);

            btnBack.IsEnabled =
                _currentStep > MinStep &&
                !_isSaving;

            btnNext.Visibility =
                _currentStep < MaxStep
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            btnFinish.Visibility =
                _currentStep == MaxStep
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            btnNext.IsEnabled = !_isSaving;
            btnFinish.IsEnabled = !_isSaving;
            btnCancel.IsEnabled = !_isSaving;

            // Step map after removing welcome page and merging fiscal into currency:
            // 1 = company identity, 2 = currency/formats/fiscal, 3 = admin, 4 = storage
            Page2.Visibility =
                _currentStep == 1
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            PageCurrency.Visibility =
                _currentStep == 2
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            PageAdmin.Visibility =
                _currentStep == 3
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            PageStorage.Visibility =
                _currentStep == 4
                    ? Visibility.Visible
                    : Visibility.Collapsed;

            if (_currentStep != 3)
            {
                ClearAdminPasswordAvailabilityError();
            }

            FitWindowToPage();
        }

        // Compact wizard: height follows the visible page so no
        // page carries a large empty bottom; tall pages scroll
        // inside the work area instead of overflowing the screen.
        private void FitWindowToPage()
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    var page = _currentStep switch
                    {
                        1 => (FrameworkElement)Page2,
                        2 => PageCurrency,
                        3 => PageAdmin,
                        _ => PageStorage
                    };
                    page.Measure(new Size(Math.Max(320, ActualWidth - 56), double.PositiveInfinity));
                    var desired = page.DesiredSize.Height + 190;
                    var maxHeight = Math.Max(360, SystemParameters.WorkArea.Height - 32);
                    Height = Math.Clamp(desired, 400, maxHeight);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "StpWiz.FitWindowToPage");
                }
            }), System.Windows.Threading.DispatcherPriority.Loaded);
        }

        private string SelectedDbProvider =>
            (cmbDbProvider?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "SQLite";

        private bool IsPostgreSqlSelected =>
            SelectedDbProvider.StartsWith("PostgreSQL", StringComparison.OrdinalIgnoreCase);

        private bool IsBundledPgSelected =>
            string.Equals(SelectedDbProvider, "PostgreSQLBundled", StringComparison.OrdinalIgnoreCase);

        private string PgPasswordValue =>
            txtPgPasswordVisible.Visibility == Visibility.Visible
                ? txtPgPasswordVisible.Text
                : txtPgPassword.Password;

        private void SetPgPasswordVisible(bool visible)
        {
            if (visible)
            {
                txtPgPasswordVisible.Text = txtPgPassword.Password;
                txtPgPassword.Visibility = Visibility.Collapsed;
                txtPgPasswordVisible.Visibility = Visibility.Visible;
                txtPgPasswordVisible.Focus();
                txtPgPasswordVisible.CaretIndex = txtPgPasswordVisible.Text.Length;
            }
            else
            {
                txtPgPassword.Password = txtPgPasswordVisible.Text;
                txtPgPasswordVisible.Visibility = Visibility.Collapsed;
                txtPgPassword.Visibility = Visibility.Visible;
                txtPgPassword.Focus();
            }
        }

        private void UpdateDbUi()
        {
            var pg = IsPostgreSqlSelected
                ? Visibility.Visible
                : Visibility.Collapsed;
            // The bundled server is local with fixed connection fields;
            // only the database name is asked. Its password is set only
            // by ShouTech employees during activation — the customer
            // never sets, sees, or changes it, so no password field is
            // shown for the bundled choice. The password field belongs
            // to the server choice, whose password already exists.
            var serverFields = IsPostgreSqlSelected && !IsBundledPgSelected
                ? Visibility.Visible
                : Visibility.Collapsed;

            lblPgHost.Visibility = serverFields;
            txtPgHost.Visibility = serverFields;
            lblPgPort.Visibility = serverFields;
            txtPgPort.Visibility = serverFields;
            lblPgDatabase.Visibility = pg;
            txtPgDatabase.Visibility = pg;
            lblPgUsername.Visibility = serverFields;
            txtPgUsername.Visibility = serverFields;
            lblPgPassword.Visibility = serverFields;
            gridPgPassword.Visibility = serverFields;
            lblPgPasswordHint.Visibility = pg;
            btnTestPg.Visibility = pg;
            txtPgTestStatus.Visibility = pg;

            lblPgPasswordHint.Text = IsBundledPgSelected
                ? W("Fields.lblPgBundledHint", "The bundled PostgreSQL password is set by ShouTech employees during activation. You do not need to enter it.")
                : W("Fields.lblPgPasswordHint", "The password you chose when PostgreSQL was installed. Only you know it.");

            if (IsBundledPgSelected)
            {
                txtPgHost.Text = PgBundle.Host;
                txtPgPort.Text = PgBundle.Port.ToString(CultureInfo.InvariantCulture);
                txtPgUsername.Text = PgBundle.Superuser;
            }

            if (IsPostgreSqlSelected)
            {
                // Never a dead end: prefill an editable database name
                // so the bundled choice needs no server settings from
                // the end user at all.
                if (string.IsNullOrWhiteSpace(txtPgDatabase.Text))
                    txtPgDatabase.Text = "shoutech";
                // The storage page names the PostgreSQL database, not a file.
                txtDbPath.Text = txtPgDatabase.Text.Trim();
            }
        }

        private bool TryReadPgPort(out int port)
            => int.TryParse(txtPgPort.Text.Trim(), out port) && port is >= 1 and <= 65535;

        private async Task TestPgConnectionAsync()
        {
            if (!TryReadPgPort(out var port) ||
                !PgConn.HasSettings(txtPgHost.Text, port, txtPgDatabase.Text, txtPgUsername.Text))
            {
                txtPgTestStatus.Text =
                    $"[{ErrorCodes.PostgresSettingsRequired}] " +
                    W("Messages.PgSettingsRequired", "PostgreSQL settings are incomplete.");
                return;
            }

            btnTestPg.IsEnabled = false;
            txtPgTestStatus.Text = W("Messages.PgTesting", "Testing connection...");
            try
            {
                var effectivePassword = PgPasswordValue;
                if (IsBundledPgSelected)
                {
                    if (!PgBundle.IsAvailable)
                    {
                        txtPgTestStatus.Text =
                            $"[{ErrorCodes.PostgresBundleFailed}] " +
                            W("Messages.PgBundleMissing", "The bundled PostgreSQL files are missing. Reinstall ShouTech or choose a PostgreSQL server.");
                        return;
                    }

                    if (!PgBundle.TryGetVendorPassword(out effectivePassword))
                    {
                        txtPgTestStatus.Text =
                            $"[{ErrorCodes.PostgresVendorActivationRequired}] " +
                            W("Messages.PgVendorActivationRequired", "The bundled PostgreSQL must be activated by ShouTech employees first.");
                        return;
                    }

                    // First use initializes the bundled cluster with the
                    // employee-set password, then starts it.
                    await PgBundle.EnsureStartedAsync();
                }

                var willCreate = await PgConn.TestConnectionAsync(
                    txtPgHost.Text.Trim(), port, txtPgDatabase.Text.Trim(),
                    txtPgUsername.Text.Trim(), effectivePassword);
                txtPgTestStatus.Text = willCreate
                    ? W("Messages.PgTestWillCreate", "Connection succeeded. The database will be created.")
                    : W("Messages.PgTestOk", "Connection succeeded.");
            }
            catch (AppError ex)
            {
                AppHost.Errors.Report(ex.Code, ex, "StpWiz.TestPgConnection");
                txtPgTestStatus.Text = ex.Code == ErrorCodes.PostgresAuthFailed
                    ? $"[{ex.Code}] " + W("Messages.PgAuthFailed", "PostgreSQL sign-in failed. Check the user name and the password chosen when PostgreSQL was installed.")
                    : $"[{ex.Code}] " + W("Messages.PgTestFailed", "Could not connect to the PostgreSQL server.");
            }
            finally
            {
                btnTestPg.IsEnabled = true;
            }
        }

        private void UpdateFiscalHint()
        {
            if (dpFiscalStart.SelectedDate
                    is not DateTime start ||
                dpFiscalEnd.SelectedDate
                    is not DateTime end)
            {
                txtFiscalHint.Text = string.Empty;
                return;
            }

            var totalDays =
                (end.Date - start.Date).TotalDays + 1;

            var lang = ResolveWizardLanguage();

            if (totalDays > 0)
            {
                txtFiscalHint.Text = string.Format(
                    CultureInfo.CurrentCulture,
                    W("FiscalHint.Length", "Fiscal year length: {0:N0} days"),
                    totalDays);
            }
            else
            {
                txtFiscalHint.Text = W(
                    "FiscalHint.Invalid",
                    "Warning: end date must be after start date.");
            }
        }

        private void StopAutoProgressOnUserAction()
        {
            if (_isUserInteracted)
            {
                return;
            }

            _isUserInteracted = true;

            if (_autoProgressTimer.IsEnabled)
            {
                _autoProgressTimer.Stop();
            }
        }

        #endregion

        #region Event Handlers

        private void AutoProgressTimer_Tick(
            object? sender,
            EventArgs e)
        {
            if (_mode != StpWizMode.FirstRun ||
                _isSaving ||
                _isUserInteracted)
            {
                return;
            }

            if (_currentStep >= MaxStep)
            {
                _autoProgressTimer.Stop();
                return;
            }

            _currentStep++;
            UpdateStepUi();
        }

        private void BtnBack_Click(
            object sender,
            RoutedEventArgs e)
        {
            StopAutoProgressOnUserAction();

            if (_currentStep > MinStep)
            {
                _currentStep--;
                UpdateStepUi();
            }
        }

        private void BtnCancel_Click(
            object sender,
            RoutedEventArgs e)
        {
            StopAutoProgressOnUserAction();

            if (_isSaving)
            {
                return;
            }

            // Close through the normal closing pipeline.
            // FirstRun keeps its exit confirmation.
            Close();
        }

        private void StpWiz_PreviewKeyDown(
            object sender,
            KeyEventArgs e)
        {
            StopAutoProgressOnUserAction();

            if (e.Key == Key.Escape && !_isSaving)
            {
                e.Handled = true;
                Close();
            }
        }

        private async void BtnNext_Click(
            object sender,
            RoutedEventArgs e)
        {
            StopAutoProgressOnUserAction();

            if (!ValidateStep(_currentStep))
            {
                return;
            }

            if (_currentStep == 3 &&
                !await ValidateAdminPasswordAvailabilityAsync())
            {
                txtAdminPassword.Focus();
                return;
            }

            if (_currentStep < MaxStep)
            {
                _currentStep++;

                if (_currentStep == 4 &&
                    _mode == StpWizMode.NewCompany)
                {
                    await PopulateManagedStoragePathsAsync();
                }

                UpdateStepUi();
            }
        }

        private async void BtnFinish_Click(
            object sender,
            RoutedEventArgs e)
        {
            StopAutoProgressOnUserAction();
            await FinishWizardAsync();
        }

        protected override void OnClosing(
            CancelEventArgs e)
        {
            if (_isSaving)
            {
                // Creation is at its atomic commit stage: closing
                // is refused, but never silently and never with a
                // modal that can hide behind this window. The
                // reason stays visible in the progress area and
                // the window remains movable while work runs off
                // the UI thread.
                e.Cancel = true;
                txtCreationStage.Text =
                    W("Messages.SavingPleaseWait", "Saving company data, please wait a moment.");
                Activate();
                return;
            }

            if (!CompletedSuccessfully &&
                _mode == StpWizMode.FirstRun)
            {
                if (!DlgSvc.Confirm(this,
                    W("Messages.ExitConfirmBody", "The wizard is not complete yet. Do you want to exit?"),
                    W("Messages.ExitConfirmTitle", "Confirm exit")))
                {
                    e.Cancel = true;
                    return;
                }
            }

            _autoProgressTimer?.Stop();

            base.OnClosing(e);
        }

        #endregion

        #region Validation


        private bool ValidateStep(int stepIndex)
        {
            switch (stepIndex)
            {
                case 1:
                    // Company identity (former step 2).
                    if (string.IsNullOrWhiteSpace(txtCompanyName.Text))
                    {
                        ShowSoftWarning(
                            W("Messages.CompanyNameRequired", "Please enter the company name."),
                            txtCompanyName);
                        return false;
                    }

                    if (string.IsNullOrWhiteSpace(txtPhone.Text))
                    {
                        ShowSoftWarning(
                            W("Messages.PhoneRequired", "Please enter the phone number."),
                            txtPhone);
                        return false;
                    }

                    if (string.IsNullOrWhiteSpace(txtAddressLine1.Text))
                    {
                        ShowSoftWarning(
                            W("Messages.AddressRequired", "Please enter the address."),
                            txtAddressLine1);
                        return false;
                    }

                    if (!string.IsNullOrWhiteSpace(txtEmail.Text) &&
                        !IsValidEmail(txtEmail.Text.Trim()))
                    {
                        ShowSoftWarning(
                            W("Messages.InvalidEmail", "Invalid email format."),
                            txtEmail);
                        return false;
                    }
                    break;

                case 2:
                    // Currency / formats / fiscal year (merged).
                    if (cmbCurrency.SelectedItem is not CurrencyOption)
                    {
                        ShowSoftWarning(
                            W("Messages.CurrencyRequired", "Please select the default currency."));
                        return false;
                    }

                    if (dpFiscalStart.SelectedDate is not DateTime start ||
                        dpFiscalEnd.SelectedDate is not DateTime end)
                    {
                        ShowSoftWarning(
                            W("Messages.FiscalDatesRequired",
                              "Please select the fiscal year start and end dates."));
                        return false;
                    }

                    if (end.Date <= start.Date)
                    {
                        ShowSoftWarning(
                            W("Messages.FiscalEndAfterStart",
                              "The end date must be after the start date."));
                        return false;
                    }

                    if (IsPostgreSqlSelected &&
                        (!TryReadPgPort(out var pgPort) ||
                         !PgConn.HasSettings(txtPgHost.Text, pgPort, txtPgDatabase.Text, txtPgUsername.Text)))
                    {
                        ShowSoftWarning(
                            $"[{ErrorCodes.PostgresSettingsRequired}] " +
                            W("Messages.PgSettingsRequired", "PostgreSQL settings are incomplete."),
                            IsBundledPgSelected ? txtPgDatabase : txtPgHost);
                        return false;
                    }

                    if (IsBundledPgSelected && !PgBundle.HasVendorPassword)
                    {
                        ShowSoftWarning(
                            $"[{ErrorCodes.PostgresVendorActivationRequired}] " +
                            W("Messages.PgVendorActivationRequired", "The bundled PostgreSQL must be activated by ShouTech employees first."),
                            txtPgDatabase);
                        return false;
                    }
                    break;

                case 3:
                    // Administrator account.
                    if (string.IsNullOrWhiteSpace(txtAdminUser.Text))
                    {
                        ShowSoftWarning(
                            W("Messages.UsernameRequired", "Please enter the username."),
                            txtAdminUser);
                        return false;
                    }

                    if (string.IsNullOrEmpty(txtAdminPassword.Password))
                    {
                        ShowSoftWarning(
                            W("Messages.PasswordRequired", "Please enter the password."),
                            txtAdminPassword);
                        return false;
                    }

                    if (!string.Equals(
                            txtAdminPassword.Password,
                            txtAdminPasswordConfirm.Password,
                            StringComparison.Ordinal))
                    {
                        ShowSoftWarning(
                            W("Messages.PasswordMismatch",
                              "Password and confirmation do not match."),
                            txtAdminPasswordConfirm);
                        return false;
                    }
                    break;

                case 4:
                    // Storage paths managed by ShouTech. A PostgreSQL
                    // company names a database, not a file path.
                    if (!IsPostgreSqlSelected)
                        txtDbPath.Text = AppPaths.CompanyDbPath(
                            txtCompanyName.Text.Trim());
                    if (IsPostgreSqlSelected)
                    {
                        if (!PgConn.IsValidDatabaseName(txtPgDatabase.Text.Trim()))
                        {
                            ShowSoftWarning(
                                $"[{ErrorCodes.PostgresSettingsRequired}] " +
                                W("Messages.PgSettingsRequired", "PostgreSQL settings are incomplete."),
                                txtPgDatabase);
                            return false;
                        }

                        txtDbPath.Text = txtPgDatabase.Text.Trim();
                    }
                    else if (string.IsNullOrWhiteSpace(txtDbPath.Text) ||
                        !IsValidPath(txtDbPath.Text.Trim()))
                    {
                        ShowSoftWarning(
                            W("Messages.DbPathMissing",
                              "ShouTech could not determine the managed database path."),
                            txtDbPath);
                        return false;
                    }

                    if (string.IsNullOrWhiteSpace(txtBkpPath.Text) ||
                        !IsValidPath(txtBkpPath.Text.Trim()))
                    {
                        ShowSoftWarning(
                            W("Messages.BackupPathMissing",
                              "ShouTech could not determine the managed backup path."),
                            txtBkpPath);
                        return false;
                    }
                    break;
            }

            return true;
        }


        private bool ValidateAllSteps()
        {
            for (
                var i = MinStep;
                i <= MaxStep;
                i++)
            {
                if (!ValidateStep(i))
                {
                    _currentStep = i;
                    UpdateStepUi();
                    return false;
                }
            }

            return true;
        }

        #endregion

        #region Company Creation

        private async Task FinishWizardAsync()
        {
            if (_isSaving || _isFinishInProgress || CompletedSuccessfully)
            {
                return;
            }

            _isFinishInProgress = true;
            _isSaving = true;
            var creationCommitted = false;

            try
            {
                if (!ValidateAllSteps())
                    return;

                if (!await ValidateAdminPasswordAvailabilityAsync())
                {
                    _currentStep = 3;
                    UpdateStepUi();
                    txtAdminPassword.Focus();
                    return;
                }

                SetBusyState(
                    true,
                    "Creating company...");

                var request = BuildRequest();
                if (request.EnableTaxSystem && string.IsNullOrWhiteSpace(request.TaxCountryCode))
                {
                    DlgSvc.Warning(this, W("CompanyWizard.TaxCountryRequired", "Choose a supported country name or ISO code before enabling its tax system."), W("Messages.WarningTitle", "Tax setup required"));
                    return;
                }

                AppHost.Logging.LogInfo(
                    "CompanyCreation",
                    $"Starting company creation: " +
                    $"{request.CompanyNameAr}");

                // Creation (encryption key, 226 migrations,
                // seeding, registry) runs off the UI thread: its
                // synchronous prefix otherwise freezes the wizard
                // unmovable and unclosable. Stage reports marshal
                // back through Progress<T> created on this thread.
                var stageProgress = new Progress<string>(stage =>
                {
                    txtCreationStage.Text = stage switch
                    {
                        "database" => W("CompanyWizard.Creating.Database", "Creating the encrypted company database..."),
                        "seed" => W("CompanyWizard.Creating.Seed", "Seeding accounts, warehouse and administrator..."),
                        "register" => W("CompanyWizard.Creating.Register", "Registering the company..."),
                        _ => W("CompanyWizard.Creating.Prepare", "Preparing company creation...")
                    };
                });
                var creationWatch = System.Diagnostics.Stopwatch.StartNew();
                var result = await Task.Run(
                    () => AppHost.CompanyCreation.CreateAsync(request, stageProgress));
                creationWatch.Stop();
                AppHost.Logging.LogInfo(
                    "CompanyCreation",
                    $"CreateCompany elapsedMs={creationWatch.ElapsedMilliseconds}; Success={result.Success}; Window=StpWiz");

                if (result.Success)
                {
                    RememberCompanyDatabasePreference(request, result.CompanyCode);
                    const string op = "CreateCompany";
                    AppHost.Logging.LogInfo(
                        "CompanyCreation",
                        $"[{op}] Success CompanyCode={result.CompanyCode}; SavedToDatabase={result.SavedToDatabase}; SavedLocally={result.SavedLocally}; Window=StpWiz");
                    AppHost.Logging.LogOperation(
                        "CompanyCreation",
                        op,
                        $"Code=APP-3001; Window=StpWiz; CompanyCode={result.CompanyCode}; SavedToDatabase={result.SavedToDatabase}");

                    CompletedSuccessfully = true;
                    creationCommitted = true;
                    CreatedCompanyCode = result.CompanyCode;

                    var successText = string.IsNullOrWhiteSpace(result.Message)
                        ? W("Messages.Success", "Company created successfully.")
                        : result.Message;
                    if (!string.IsNullOrWhiteSpace(result.CompanyCode))
                    {
                        successText =
                            successText +
                            Environment.NewLine +
                            W("Messages.CompanyCodeLabel", "Company code") +
                            ": " +
                            result.CompanyCode;
                    }

                    DlgSvc.Info(this, successText, W("Messages.SuccessTitle", "Company created"));

                    _isSaving = false;
                    CompleteWizard();
                }
                else
                {
                    var errorCode = string.IsNullOrWhiteSpace(result.ErrorCode)
                        ? "APP-3002"
                        : result.ErrorCode;
                    const string op = "CreateCompany";
                    var detail = string.IsNullOrWhiteSpace(result.Message)
                        ? W("Messages.CreateFailed", "Company was not created.")
                        : result.Message;
                    var logLine =
                        $"Code={errorCode}; Operation={op}; Window=StpWiz; " +
                        $"SavedToDatabase={result.SavedToDatabase}; SavedLocally={result.SavedLocally}; " +
                        $"Detail={detail}";

                    AppHost.Logging.LogWarning("CompanyCreation", logLine);
                    AppHost.Logging.LogOperation("CompanyCreation", op, logLine);
                    AppHost.Logging.LogError(
                        "CompanyCreation",
                        logLine,
                        new InvalidOperationException(detail));

                    var catalog = errorCode.Contains('-')
                        ? AppHost.Errors.Resolve(errorCode, detail)
                        : null;
                    var shown = catalog is not null
                        && !string.Equals(catalog.Message, errorCode, StringComparison.Ordinal)
                        ? $"[{catalog.Code}] {catalog.Message}"
                          + (catalog.Message.Contains(detail, StringComparison.Ordinal)
                              ? string.Empty
                              : Environment.NewLine + detail)
                          + (string.IsNullOrWhiteSpace(catalog.Hint)
                              ? string.Empty
                              : Environment.NewLine + catalog.Hint)
                        : $"[{errorCode}] {detail}";
                    DlgSvc.Warning(this, shown +
                        Environment.NewLine + Environment.NewLine +
                        W("Messages.LoggedForReview", "The operation was logged for review.") +
                        Environment.NewLine +
                        $"Window=StpWiz; Operation={op}", W("Messages.CreateFailedTitle", "Company creation failed"));
                }
            }
            catch (Exception ex) when (creationCommitted)
            {
                // The company is committed and registered. A UI
                // close/notice error after commit must never be
                // reported as creation failure and must never
                // delete or roll back the created company
                // (Man 2026-12-31: DialogResult throw after the
                // success message surfaced as CO-3015).
                AppHost.Logging.LogError(
                    "CompanyCreation",
                    $"Code={ErrorCodes.WindowOperationFailed}; Operation=CompleteWizard; Window=StpWiz; Detail={ex.Message}",
                    ex);
                try { Close(); }
                catch (Exception closeEx)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.WindowOperationFailed, closeEx,
                        "StpWiz.CompleteWizard.Close");
                }
            }
            catch (Exception ex)
            {
                // Never hide a known cause behind a generic
                // unexpected-error text: numbered localized
                // catalog message carrying the real cause.
                var errorCode = (ex as AppError)?.Code
                    ?? ErrorCodes.CompanyCreationFailed;
                const string op = "CreateCompany";
                var logLine =
                    $"Code={errorCode}; Operation={op}; Window=StpWiz; Detail={ex.Message}";
                AppHost.Logging.LogError("CompanyCreation", logLine, ex);
                AppHost.Logging.LogOperation("CompanyCreation", op, logLine);

                var info = AppHost.Errors.Resolve(errorCode, ex.Message);
                var text = string.IsNullOrWhiteSpace(info.Hint)
                    ? $"[{info.Code}] {info.Message}"
                    : $"[{info.Code}] {info.Message}" + Environment.NewLine + info.Hint;
                DlgSvc.Error(this, text +
                    Environment.NewLine +
                    $"Window=StpWiz; Operation={op}", W("Messages.CreateFailedTitle", "Company creation failed"));
            }
            finally
            {
                SetBusyState(false);
                _isFinishInProgress = false;
            }
        }

        /// <summary>
        /// Completes the wizard and opens the company selection window.
        /// </summary>
        private void CompleteWizard()
        {
            if (_mode == StpWizMode.NewCompany)
            {
                // DialogResult is only settable on a window shown
                // with ShowDialog. Every launch site is modal,
                // but the success close must never throw even if
                // a future site shows the wizard modelessly.
                try
                {
                    DialogResult = true;
                }
                catch (InvalidOperationException)
                {
                    Close();
                }
                return;
            }

            var companyWindow = new ComWin();

            System.Windows.Application.Current.MainWindow =
                companyWindow;

            companyWindow.Show();

            Close();
        }

        private void InitializeCountryPicker()
        {
            cmbCountry.Items.Clear();
            cmbCountry.Items.Add(new ComboBoxItem { Content = string.Empty, Tag = string.Empty });
            foreach (var pack in TaxCountryPackCatalog.All)
            {
                cmbCountry.Items.Add(new ComboBoxItem
                {
                    Content = pack.CountryName,
                    Tag = pack.CountryCode
                });
            }

            cmbCountry.SelectedIndex = 0;
            chkEnableTaxSystem.IsChecked = false;
            chkEnableTaxSystem.IsEnabled = false;
        }

        private void CountrySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var selected = cmbCountry.SelectedItem as ComboBoxItem;
            var countryCode = selected?.Tag?.ToString()?.Trim().ToUpperInvariant() ?? string.Empty;
            var hasCountry = TaxCountryPackCatalog.TryGet(countryCode, out _);

            // Selecting the company's country automatically activates its matching
            // localization pack. This control is informational, not an opt-in gate.
            chkEnableTaxSystem.IsEnabled = false;
            chkEnableTaxSystem.IsChecked = hasCountry;
            _lastTaxPromptCountryCode = hasCountry ? countryCode : string.Empty;
        }

        private static void RememberCompanyDatabasePreference(NewCoReq request, string companyCode)
        {
            if (string.IsNullOrWhiteSpace(companyCode))
                return;

            try
            {
                var provider = string.Equals(request.DatabaseProvider, "PostgreSQL", StringComparison.OrdinalIgnoreCase)
                    ? "PostgreSQL"
                    : "SQLite";
                var prefs = UsrPref.Load();
                prefs.CompanyDatabases ??= new System.Collections.Generic.List<CompanyDbPreference>();
                prefs.CompanyDatabases.RemoveAll(x => string.Equals(
                    x.CompanyCode, companyCode, StringComparison.OrdinalIgnoreCase));
                prefs.CompanyDatabases.Add(new CompanyDbPreference
                {
                    CompanyCode = companyCode.Trim(),
                    Provider = provider,
                    SavedAtUtc = AppClock.UtcNow
                });
                if (prefs.CompanyDatabases.Count > 100)
                    prefs.CompanyDatabases = prefs.CompanyDatabases
                        .OrderByDescending(x => x.SavedAtUtc).Take(100).ToList();
                prefs.Save();
            }
            catch (Exception ex)
            {
                AppHost.Logging.LogError(
                    "StpWiz",
                    "Code=APP-3012; Operation=SaveSafeCompanyDatabasePreference; CredentialsExcluded=true",
                    ex);
            }
        }

        private NewCoReq BuildRequest()
        {
            var currency =
                (cmbCurrency.SelectedItem as CurrencyOption)?.Currency ??
                ArabCurr.All[0];

            var decimalPlaces =
                int.TryParse(
                    (cmbDecimalPlaces.SelectedItem
                        as ComboBoxItem)?
                        .Content?
                        .ToString(),
                    out var dp)
                    ? dp
                    : 2;

            var langCode =
                (cmbLanguageCode.SelectedItem
                    as ComboBoxItem)?
                    .Tag?
                    .ToString()
                ?? "ar";

            var coaCode =
                (cmbCoaTemplate?.SelectedItem
                    as CoaTemplateItem)?
                    .Code
                ?? cmbCoaTemplate?.SelectedValue?.ToString()
                ?? "SIMPLE";

            var warehouseName =
                string.IsNullOrWhiteSpace(
                    txtDefaultWarehouse?.Text)
                    ? W("Fields.DefaultWarehouseName", "Main Warehouse")
                    : txtDefaultWarehouse.Text.Trim();
            var selectedCountry = cmbCountry.SelectedItem as ComboBoxItem;
            var countryName = selectedCountry?.Content?.ToString() ?? string.Empty;
            var taxCountryCode = selectedCountry?.Tag?.ToString() ?? string.Empty;

            return new NewCoReq
            {
                CompanyNameAr =
                    txtCompanyName.Text.Trim(),

                CompanyNameEn =
                    txtCompanyNameEn.Text.Trim(),

                TaxNumber =
                    txtTaxNumber.Text.Trim(),

                License =
                    txtLicense.Text.Trim(),

                Email =
                    txtEmail.Text.Trim(),

                Website =
                    txtWebsite.Text.Trim(),

                Phone =
                    txtPhone.Text.Trim(),

                Mobile =
                    txtMobile.Text.Trim(),

                AddressLine1 =
                    txtAddressLine1.Text.Trim(),

                AddressLine2 =
                    txtAddressLine2.Text.Trim(),

                City =
                    txtCity.Text.Trim(),

                Country =
                    countryName,

                TaxCountryCode =
                    taxCountryCode,

                EnableTaxSystem =
                    TaxCountryPackCatalog.TryGet(taxCountryCode, out _),

                Notes =
                    txtNotes.Text.Trim(),

                FiscalYearStart =
                    dpFiscalStart.SelectedDate ??
                    new DateTime(
                        AppClock.Today.Year,
                        1,
                        1),

                FiscalYearEnd =
                    dpFiscalEnd.SelectedDate ??
                    new DateTime(
                        AppClock.Today.Year,
                        12,
                        31),

                CurrencyCode =
                    currency.Code,

                DecimalPlaces =
                    decimalPlaces,

                CalendarType =
                    cmbCalendarType.SelectedIndex == 1
                        ? "Hijri"
                        : "Gregorian",

                NumberGrouping =
                    (cmbNumberGrouping.SelectedItem
                        as ComboBoxItem)?
                        .Content?
                        .ToString()
                    ?? "3-3-3",

                LanguageCode =
                    langCode,

                CoaTemplateCode =
                    coaCode,

                DefaultWarehouseName =
                    warehouseName,

                AdminUsername =
                    txtAdminUser.Text.Trim(),

                AdminPassword =
                    txtAdminPassword.Password,

                AdminFullName =
                    string.IsNullOrWhiteSpace(
                        txtAdminFullName.Text)
                        ? txtAdminUser.Text.Trim()
                        : txtAdminFullName.Text.Trim(),

                DatabaseProvider = IsPostgreSqlSelected ? "PostgreSQL" : "SQLite",

                PgBundled = IsBundledPgSelected,

                PgHost =
                    txtPgHost.Text.Trim(),

                PgPort =
                    TryReadPgPort(out var pgPort) ? pgPort : 5432,

                PgDatabase =
                    txtPgDatabase.Text.Trim(),

                PgUsername =
                    txtPgUsername.Text.Trim(),

                // Bundled: no customer password exists; the service
                // resolves the employee-set vendor password itself.
                PgPassword = IsBundledPgSelected ? string.Empty : PgPasswordValue,

                DbPath =
                    IsPostgreSqlSelected
                        ? txtPgDatabase.Text.Trim()
                        : txtDbPath.Text.Trim(),

                AltDbPath =
                    txtAltDbPath.Text.Trim(),

                BackupPath =
                    txtBkpPath.Text.Trim(),

                AltBackupPath =
                    txtAltBkpPath.Text.Trim(),

                AutoBackup =
                    chkAutoBackup.IsChecked == true,

                BackupSchedule =
                    cmbBackupSchedule.SelectedIndex switch
                    {
                        0 => "Hourly",
                        2 => "Weekly",
                        3 => "Monthly",
                        _ => "Daily"
                    },

                BackupTime =
                    txtBackupTime.Text.Trim()
            };
        }

        #endregion

        #region Storage

        private async Task PopulateManagedStoragePathsAsync()
        {
            if (_mode != StpWizMode.NewCompany)
            {
                return;
            }

            try
            {
                var companies =
                    await CoLocalStore
                        .LoadAllAsync()
                        .ConfigureAwait(true);

                var nextNumber =
                    companies
                        .Select(c =>
                            int.TryParse(
                                c.Code,
                                out var n)
                                ? n
                                : 0)
                        .DefaultIfEmpty(0)
                        .Max() + 1;

                var code =
                    nextNumber.ToString(
                        "000",
                        System.Globalization.CultureInfo.InvariantCulture);

                var databaseDirectory =
                    AppPaths.Data;

                var backupDirectory =
                    AppPaths.CompanyBackup(code);

                SafeDir.EnsureProtected(
                    databaseDirectory);

                Directory.CreateDirectory(
                    backupDirectory);

                // Data/<CompanyName>/<CompanyName>.db (owner
                // layout); recomputed with the real name at
                // validation and again in CoCreateSvc.
                txtDbPath.Text = AppPaths.CompanyDbPath(
                    string.IsNullOrWhiteSpace(txtCompanyName.Text)
                        ? code : txtCompanyName.Text.Trim(),
                    code,
                    companies.Select(c =>
                        AppPaths.CompanyFolderName(c.Name, c.Code)));

                txtBkpPath.Text =
                    backupDirectory;
            }
            catch (Exception ex)
            {
                AppHost.Logging.LogWarning(
                    "CompanyWizard",
                    $"Unable to generate managed storage paths: " +
                    $"{ex.Message}");
            }
        }

        #endregion

        #region Busy State

        private void SetBusyState(
            bool isBusy,
            string statusMessage = "")
        {
            _isSaving = isBusy;

            Mouse.OverrideCursor =
                isBusy
                    ? Cursors.Wait
                    : null;

            btnFinish.Content =
                isBusy
                    ? statusMessage
                    : W("Buttons.Finish", "Finish");

            creationProgress.Visibility =
                isBusy ? Visibility.Visible : Visibility.Collapsed;
            if (isBusy && string.IsNullOrWhiteSpace(txtCreationStage.Text))
                txtCreationStage.Text =
                    W("CompanyWizard.Creating.Prepare", "Preparing company creation...");
            if (!isBusy)
                txtCreationStage.Text = string.Empty;

            UpdateStepUi();
        }

        #endregion

        #region Password Validation

        private void ClearPasswordFields()
        {
            txtAdminPassword.Password = string.Empty;
            txtAdminPasswordConfirm.Password = string.Empty;

            ClearAdminPasswordAvailabilityError();
        }

        private async void TxtAdminUser_TextChanged(
            object sender,
            TextChangedEventArgs e)
        {
            if (_currentStep != 3)
            {
                return;
            }

            await ValidateAdminPasswordAvailabilityAsync();
        }

        private async void TxtAdminPassword_PasswordChanged(
            object sender,
            RoutedEventArgs e)
        {
            if (_currentStep != 3)
            {
                return;
            }

            await ValidateAdminPasswordAvailabilityAsync();
        }

        private async Task<bool>
            ValidateAdminPasswordAvailabilityAsync()
        {
            if (_isCheckingPasswordAvailability)
            {
                return string.IsNullOrWhiteSpace(
                    txtAdminPasswordAvailabilityError.Text);
            }

            var username =
                txtAdminUser.Text.Trim();

            var password =
                txtAdminPassword.Password;

            if (string.IsNullOrWhiteSpace(username) ||
                string.IsNullOrEmpty(password))
            {
                ClearAdminPasswordAvailabilityError();
                return true;
            }

            _isCheckingPasswordAvailability = true;

            try
            {
                var owner =
                    await CoLocalStore
                        .FindPasswordOwnerAsync(password);

                if (owner == null ||
                    string.Equals(
                        owner.AdminUsername,
                        username,
                        StringComparison.OrdinalIgnoreCase))
                {
                    ClearAdminPasswordAvailabilityError();
                    return true;
                }

                txtAdminPasswordAvailabilityError.Text = string.Format(
                    CultureInfo.CurrentCulture,
                    W("Messages.PasswordUnavailable", "Password is not available. It is already used by user “{0}”."),
                    owner.AdminUsername);

                txtAdminPasswordAvailabilityError.Visibility =
                    Visibility.Visible;

                return false;
            }
            finally
            {
                _isCheckingPasswordAvailability = false;
            }
        }

        private void ClearAdminPasswordAvailabilityError()
        {
            txtAdminPasswordAvailabilityError.Text =
                string.Empty;

            txtAdminPasswordAvailabilityError.Visibility =
                Visibility.Collapsed;
        }

        #endregion

        #region General Helpers

        /// <summary>
        /// Shows a non-threatening validation message and focuses
        /// the related control when provided.
        /// </summary>
        private void ShowSoftWarning(
            string message,
            Control? controlToFocus = null)
        {
            DlgSvc.Info(this, message, "ShouTech ERP");

            controlToFocus?.Focus();
        }

        private static bool IsValidEmail(
            string email)
        {
            return Regex.IsMatch(
                email,
                @"^[^@\s]+@[^@\s]+\.[^@\s]+$",
                RegexOptions.IgnoreCase);
        }

        private static bool IsValidPath(
            string path)
        {
            try
            {
                var fullPath =
                    Path.GetFullPath(path);

                return Path.IsPathRooted(fullPath);
            }
            catch (Exception exL1797)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1797, "StpWiz.xaml.IsValidPath");
                return false;
            }
        }

        #endregion
    }
}
