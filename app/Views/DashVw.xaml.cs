using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Animation;
using ShouTech.App.Common;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views.Modules
{
    public partial class DashVw : UserControl
    {
        private sealed record ReportOption(string Key, string Title);
        private sealed record DailyFact(string Number, string Category, string Text);

        private static readonly string[] ReportKeys =
        [
            "Reports.TrialBalance",
            "Accounts.BalanceSheet",
            "Accounts.IncomeStatement",
            "Reports.CustomerStatement",
            "Reports.SupplierStatement",
            "Reports.StockBalances",
            "Reports.SalesByPeriod",
            "Reports.JournalList",
            "Reports.CustomerBalances",
            "Reports.CustomerAging",
            "Reports.SupplierBalances",
            "Reports.SupplierAging",
            "Reports.SalesInvoiceList",
            "Reports.PurchaseInvoiceList",
            "Reports.ItemProfitability",
            "Reports.MaterialMoves",
            "Reports.StockAdjustment",
            "Reports.CrmFunnel"
        ];

        private static readonly string[] DefaultReportKeys =
        [
            "Reports.TrialBalance",
            "Accounts.BalanceSheet",
            "Accounts.IncomeStatement",
            "Reports.CustomerStatement",
            "Reports.SupplierStatement",
            "Reports.StockBalances",
            "Reports.SalesByPeriod",
            "Reports.JournalList"
        ];

        
        private readonly (string Key, CheckBox Control)[] _factFilters;
        private readonly ComboBox[] _reportSlots;
        private readonly DispatcherTimer _clockTimer;
        
        private bool _initializingFactFilters;
        private bool _initializingReports;
        private bool _subscribed;
        private DateTime _shownDate;
        private Window? _dashboardWindow;
        private double _lastWindowLeft;
        private double _lastWindowTop;
        private double _lastWindowWidth;
        private double _lastWindowHeight;
        private double _canvasOffsetX;
        private double _canvasOffsetY;
        private bool _fixedCanvasInitialized;
        private bool _clockInitialized;

        public DashVw()
        {
            InitializeComponent();
            _factFilters =
            [
                ("Finance", FactFinanceCheck), ("Markets", FactMarketsCheck),
                ("Standards", FactStandardsCheck), ("Excel", FactExcelCheck),
                ("Reports", FactReportsCheck), ("Analysis", FactAnalysisCheck),
                ("Cost", FactCostCheck), ("Inventory", FactInventoryCheck),
                ("Audit", FactAuditCheck), ("Program", FactProgramCheck)
            ];
            _reportSlots =
            [
                ReportSlot1, ReportSlot2, ReportSlot3, ReportSlot4,
                ReportSlot5, ReportSlot6, ReportSlot7, ReportSlot8
            ];
            _clockTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _clockTimer.Tick += (_, _) => RefreshClock();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!_subscribed)
            {
                AppHost.Localization.LanguageChanged += OnLanguageChanged;
                _subscribed = true;
            }

            UiLoczr.ApplyToRoot(this);
            InitializeFixedDashboardCanvas();
            LoadFactFilters();
            RefreshLocalizedContent();
            RefreshClock();
            _clockTimer.Start();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _clockTimer.Stop();
            DetachDashboardWindow();
            if (_subscribed)
            {
                AppHost.Localization.LanguageChanged -= OnLanguageChanged;
                _subscribed = false;
            }
        }

        private void InitializeFixedDashboardCanvas()
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!IsLoaded || DashboardViewport.ActualWidth <= 0 || DashboardViewport.ActualHeight <= 0)
                    return;

                if (!_fixedCanvasInitialized)
                {
                    DashboardCanvas.Width = DashboardViewport.ActualWidth;
                    DashboardCanvas.Height = DashboardViewport.ActualHeight;
                    DashboardCanvas.RenderTransform = new TranslateTransform();
                    _fixedCanvasInitialized = true;
                }

                var owner = Window.GetWindow(this);
                if (owner is null || ReferenceEquals(_dashboardWindow, owner))
                    return;

                DetachDashboardWindow();
                _dashboardWindow = owner;
                CaptureWindowGeometry();
                _dashboardWindow.SizeChanged += OnDashboardWindowSizeChanged;
                _dashboardWindow.LocationChanged += OnDashboardWindowLocationChanged;
                _dashboardWindow.StateChanged += OnDashboardWindowStateChanged;
            }));
        }

        private void DetachDashboardWindow()
        {
            if (_dashboardWindow is null)
                return;

            _dashboardWindow.SizeChanged -= OnDashboardWindowSizeChanged;
            _dashboardWindow.LocationChanged -= OnDashboardWindowLocationChanged;
            _dashboardWindow.StateChanged -= OnDashboardWindowStateChanged;
            _dashboardWindow = null;
        }

        private void CaptureWindowGeometry()
        {
            if (_dashboardWindow is null)
                return;

            _lastWindowLeft = _dashboardWindow.Left;
            _lastWindowTop = _dashboardWindow.Top;
            _lastWindowWidth = _dashboardWindow.ActualWidth;
            _lastWindowHeight = _dashboardWindow.ActualHeight;
        }

        private void OnDashboardWindowLocationChanged(object? sender, EventArgs e)
        {
            if (_dashboardWindow is null)
                return;

            if (Math.Abs(_dashboardWindow.ActualWidth - _lastWindowWidth) < 0.5 &&
                Math.Abs(_dashboardWindow.ActualHeight - _lastWindowHeight) < 0.5)
                CaptureWindowGeometry();
        }

        private void OnDashboardWindowSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_dashboardWindow is null || !_fixedCanvasInitialized)
                return;

            var currentLeft = _dashboardWindow.Left;
            var currentTop = _dashboardWindow.Top;
            var currentWidth = _dashboardWindow.ActualWidth;
            var currentHeight = _dashboardWindow.ActualHeight;
            var oldRight = _lastWindowLeft + _lastWindowWidth;
            var oldBottom = _lastWindowTop + _lastWindowHeight;
            var newRight = currentLeft + currentWidth;
            var newBottom = currentTop + currentHeight;
            var leftDelta = Math.Abs(currentLeft - _lastWindowLeft);
            var rightDelta = Math.Abs(newRight - oldRight);
            var topDelta = Math.Abs(currentTop - _lastWindowTop);
            var bottomDelta = Math.Abs(newBottom - oldBottom);

            if (leftDelta > 0.5 && leftDelta < rightDelta)
                _canvasOffsetX -= currentLeft - _lastWindowLeft;
            if (topDelta > 0.5 && topDelta < bottomDelta)
                _canvasOffsetY -= currentTop - _lastWindowTop;

            ApplyDashboardCanvasOffset();
            CaptureWindowGeometry();
        }

        private void OnDashboardWindowStateChanged(object? sender, EventArgs e)
        {
            _canvasOffsetX = 0;
            _canvasOffsetY = 0;
            ApplyDashboardCanvasOffset();
            CaptureWindowGeometry();
        }

        private void ApplyDashboardCanvasOffset()
        {
            if (DashboardCanvas.RenderTransform is not TranslateTransform transform)
            {
                transform = new TranslateTransform();
                DashboardCanvas.RenderTransform = transform;
            }

            transform.X = _canvasOffsetX;
            transform.Y = _canvasOffsetY;
        }

        private void OnLanguageChanged(object? sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                UiLoczr.ApplyToRoot(this);
                RefreshLocalizedContent();
            }));
        }

        private void RefreshLocalizedContent()
        {
            ClockCaption.Text = Loc.Get("MainDashboard.ClockCaption", "LOCAL TIME");
            FactsHeader.Text = Loc.Get("MainDashboard.FactsHeader", "DAILY INSIGHTS");
            FactsSettingsTitle.Text = Loc.Get("MainDashboard.FactsSettingsTitle", "Show information about");
            FactsSettingsButton.ToolTip = Loc.Get("MainDashboard.FactsSettingsTip", "Customize daily insights");
            foreach (var (key, control) in _factFilters)
                control.Content = Loc.Get($"MainDashboard.Fact{key}", key);
            FactsDisclaimer.Text = Loc.Get(
                "MainDashboard.FactsDisclaimer",
                "Educational information — not live market prices");
            ReportsHeaderButton.Content = Loc.Get("MainDashboard.ReportsHeader", "FAVORITE REPORTS");

            ReportsSettingsTitle.Text = Loc.Get("MainDashboard.ReportsSettingsTitle", "Customize report shortcuts");
            ReportsSettingsButton.ToolTip = Loc.Get("MainDashboard.ReportsSettingsTip", "Customize report shortcuts");
            var options = ReportKeys
                .Select(key => new ReportOption(key, Loc.Get(key, key)))
                .ToArray();

            _initializingReports = true;
            try
            {
                for (var i = 0; i < _reportSlots.Length; i++)
                {
                    var slot = _reportSlots[i];
                    var selectedKey = WinPref.LoadValue(PreferenceScope(), ReportPreferenceKey(i));
                    if (string.IsNullOrWhiteSpace(selectedKey))
                        selectedKey = DefaultReportKeys[i];
                    if (!ReportKeys.Contains(selectedKey, StringComparer.Ordinal))
                        selectedKey = DefaultReportKeys[i];

                    slot.ItemsSource = options;
                    slot.DisplayMemberPath = nameof(ReportOption.Title);
                    slot.SelectedValuePath = nameof(ReportOption.Key);
                    slot.SelectedValue = selectedKey;
                }
            }
            finally
            {
                _initializingReports = false;
            }

            RefreshReportShortcuts();
            RefreshDailyFacts();
        }

        private void RefreshReportShortcuts()
        {
            ReportsList.ItemsSource = _reportSlots
                .Select(slot => slot.SelectedItem as ReportOption)
                .Where(option => option is not null)
                .ToArray();
        }

        private void ReportSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializingReports || sender is not ComboBox slot ||
                slot.Tag is not string raw || !int.TryParse(raw, out var index) ||
                index < 0 || index >= _reportSlots.Length ||
                slot.SelectedValue is not string key)
                return;

            WinPref.SaveValue(PreferenceScope(), ReportPreferenceKey(index), key);
            RefreshReportShortcuts();
        }

        private void LoadFactFilters()
        {
            _initializingFactFilters = true;
            try
            {
                foreach (var (key, control) in _factFilters)
                    control.IsChecked = LoadFactFilter(key, true);
            }
            finally
            {
                _initializingFactFilters = false;
            }
        }

        private static bool LoadFactFilter(string name, bool defaultValue)
        {
            var value = WinPref.LoadValue(PreferenceScope(), $"Dashboard.Fact.{name}");
            return bool.TryParse(value, out var selected) ? selected : defaultValue;
        }

        private void FactFilterChanged(object sender, RoutedEventArgs e)
        {
            if (_initializingFactFilters || !IsLoaded)
                return;

            foreach (var (key, control) in _factFilters)
                WinPref.SaveValue(PreferenceScope(), $"Dashboard.Fact.{key}", (control.IsChecked == true).ToString());

            RefreshDailyFacts();
        }

        private void RefreshDailyFacts()
        {
            var day = ((DateTime.Today.DayOfYear - 1) % 7) + 1;
            var facts = new List<DailyFact>();
            var categories = new (string Key, string TitleKey, string Fallback)[]
            {
                ("Finance", "FinancialTitle", "Accrual accounting records transactions when earned or incurred."),
                ("Markets", "MarketsTitle", "A stock-market index measures a defined basket of securities."),
                ("Standards", "StandardsTitle", "International accounting standards provide a consistent reporting framework."),
                ("Excel", "ExcelTitle", "Excel tables expand automatically and make sorting, filtering and formula management more reliable."),
                ("Reports", "ReportsTitle", "A professional report should show its period, filters, currency, preparation date and source."),
                ("Analysis", "AnalysisTitle", "Compare actual results with budget and prior periods to identify meaningful variances."),
                ("Cost", "CostTitle", "Separate direct and indirect costs before choosing a suitable allocation basis."),
                ("Inventory", "InventoryTitle", "Inventory reconciliation compares physical quantities with the quantities recorded in the system."),
                ("Audit", "AuditTitle", "A clear audit trail records who changed a transaction, when it changed and why."),
                ("Program", "ProgramTitle", "ShouTech keeps each company's accounting records in its selected company database.")
            };

            var selected = categories.Where(item => LoadFactFilter(item.Key, true)).ToArray();
            var education = selected.Where(item => item.Key != "Program").ToArray();
            var program = selected.FirstOrDefault(item => item.Key == "Program");
            var visible = new List<(string Key, string TitleKey, string Fallback)>();
            if (education.Length > 0)
            {
                var startIndex = (DateTime.Today.DayOfYear - 1) % education.Length;
                var educationCount = Math.Min(program.Key is null ? 3 : 2, education.Length);
                for (var i = 0; i < educationCount; i++)
                    visible.Add(education[(startIndex + i) % education.Length]);
            }
            if (program.Key is not null)
                visible.Add(program);

            for (var i = 0; i < visible.Count; i++)
            {
                var item = visible[i];
                facts.Add(new DailyFact(
                    (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture),
                    Loc.Get($"MainDashboard.{item.TitleKey}", item.Key),
                    Loc.Get($"MainDashboard.{item.Key}{day}", Loc.Get($"MainDashboard.{item.Key}1", item.Fallback))));
            }

            FactsList.ItemsSource = facts;
            _shownDate = DateTime.Today;
        }

        private void RefreshClock()
        {
            var now = DateTime.Now;
            var animate = _clockInitialized;
            AnimateFlipCard(ClockHoursTop, ClockHoursBottom, ClockHoursFlap, ClockHoursScale,
                ClockHoursBottomFlap, ClockHoursBottomScale,
                now.ToString("HH", System.Globalization.CultureInfo.InvariantCulture), animate);
            AnimateFlipCard(ClockMinutesTop, ClockMinutesBottom, ClockMinutesFlap, ClockMinutesScale,
                ClockMinutesBottomFlap, ClockMinutesBottomScale,
                now.ToString("mm", System.Globalization.CultureInfo.InvariantCulture), animate);
            AnimateFlipCard(ClockSecondsTop, ClockSecondsBottom, ClockSecondsFlap, ClockSecondsScale,
                ClockSecondsBottomFlap, ClockSecondsBottomScale,
                now.ToString("ss", System.Globalization.CultureInfo.InvariantCulture), animate);
            _clockInitialized = true;
            ClockDate.Text = AppFormat.FormatDate(now);
            if (_shownDate != DateTime.Today)
                RefreshDailyFacts();
        }

        private static void AnimateFlipCard(
            TextBlock upper,
            TextBlock lower,
            Border upperFlap,
            ScaleTransform upperScale,
            Border lowerFlap,
            ScaleTransform lowerScale,
            string value,
            bool animate)
        {
            if (upperFlap.Child is not TextBlock upperFlapText ||
                lowerFlap.Child is not TextBlock lowerFlapText)
                return;

            if (!animate || upper.Text == value)
            {
                upper.Text = value;
                lower.Text = value;
                upperFlapText.Text = value;
                lowerFlapText.Text = value;
                upperScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                lowerScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                upperScale.ScaleY = 1;
                lowerScale.ScaleY = 1;
                return;
            }

            upperFlapText.Text = upper.Text;
            lowerFlapText.Text = value;
            upperScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            lowerScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            upperScale.ScaleY = 1;
            lowerScale.ScaleY = 0;
            upper.Text = value;

            var upperFlip = new DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(240),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };

            upperFlip.Completed += (_, _) =>
            {
                upperFlapText.Text = value;
                upperScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                upperScale.ScaleY = 1;

                var lowerFlip = new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(240),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };

                lowerFlip.Completed += (_, _) =>
                {
                    lower.Text = value;
                    lowerFlapText.Text = value;
                    lowerScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    lowerScale.ScaleY = 1;
                };

                lowerScale.BeginAnimation(
                    ScaleTransform.ScaleYProperty,
                    lowerFlip,
                    HandoffBehavior.SnapshotAndReplace);
            };

            upperScale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                upperFlip,
                HandoffBehavior.SnapshotAndReplace);
        }

        private void OpenReportsHome(object sender, RoutedEventArgs e)
        {
            try
            {
                if (Window.GetWindow(this) is MWin mainWindow)
                    mainWindow.ShowReportsTab();
                else
                    AppHost.Errors.Report(
                        ErrorCodes.NavigationFailed,
                        new InvalidOperationException("The main reports workspace is unavailable."),
                        "DashVw.OpenReportsHome");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "DashVw.OpenReportsHome");
            }
        }

        private void OpenReportShortcut(object sender, RoutedEventArgs e)
        {
            if (sender is not System.Windows.Documents.Hyperlink link ||
                link.Tag is not string key)
                return;

            try
            {
                var owner = Window.GetWindow(this);
                if (!RptNav.TryHandle(key, owner))
                    AppHost.Errors.Report(
                        ErrorCodes.NavigationFailed,
                        new InvalidOperationException($"No report route is registered for '{key}'."),
                        "DashVw.OpenReport");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "DashVw.OpenReport");
            }
        }

        private static string ReportPreferenceKey(int index) =>
            $"Dashboard.Report.{index + 1}";

        private static string PreferenceScope()
        {
            var company = AppState.CurrentCompanyCode ?? "no-company";
            var user = AppState.CurrentUser?.Username ?? "anonymous";
            return $"{company}/{user}/MWin";
        }

        private static IEnumerable<T> FindVisualChildren<T>(DependencyObject parent)
            where T : DependencyObject
        {
            for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
                if (child is T typed)
                    yield return typed;
                foreach (var descendant in FindVisualChildren<T>(child))
                    yield return descendant;
            }
        }
    }
}
