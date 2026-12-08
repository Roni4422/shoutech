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
        private sealed record DailyFact(string Number, string Category, string Text);

        private readonly (string Key, CheckBox Control)[] _factFilters;
        private readonly DispatcherTimer _clockTimer;
        private bool _initializingFactFilters;
        private bool _subscribed;
        private DateTime _shownDate;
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
            LoadFactFilters();
            RefreshLocalizedContent();
            RefreshClock();
            _clockTimer.Start();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _clockTimer.Stop();
            if (_subscribed)
            {
                AppHost.Localization.LanguageChanged -= OnLanguageChanged;
                _subscribed = false;
            }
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
            RefreshDailyFacts();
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
            if (selected.Length > 0)
            {
                var startIndex = (DateTime.Today.DayOfYear - 1) % selected.Length;
                var visibleCount = Math.Min(3, selected.Length);
                for (var i = 0; i < visibleCount; i++)
                {
                    var item = selected[(startIndex + i) % selected.Length];
                    facts.Add(new DailyFact(
                        (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture),
                        Loc.Get($"MainDashboard.{item.TitleKey}", item.Key),
                        Loc.Get($"MainDashboard.{item.Key}{day}", Loc.Get($"MainDashboard.{item.Key}1", item.Fallback))));
                }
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

        private static string PreferenceScope()
        {
            var company = AppState.CurrentCompanyCode ?? "no-company";
            var user = AppState.CurrentUser?.Username ?? "anonymous";
            return $"{company}/{user}/MWin";
        }

    }
}
