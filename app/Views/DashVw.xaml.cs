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

        private readonly ComboBox[] _reportSlots;
        private readonly DispatcherTimer _clockTimer;
        private bool _initializingReports;
        private bool _subscribed;
        private DateTime _shownDate;

        public DashVw()
        {
            InitializeComponent();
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
            FactsDisclaimer.Text = Loc.Get(
                "MainDashboard.FactsDisclaimer",
                "Educational information — not live market prices");
            ReportsHeader.Text = Loc.Get("MainDashboard.ReportsHeader", "FAVORITE REPORTS");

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

            OpenReportButtonsText();
            RefreshDailyFacts();
        }

        private void OpenReportButtonsText()
        {
            var text = Loc.Get("MainDashboard.OpenReport", "Open");
            foreach (var button in FindVisualChildren<Button>(this))
            {
                if (button.Tag is int index && index >= 0 && index < _reportSlots.Length)
                    button.Content = text;
                else if (button.Tag is string raw && int.TryParse(raw, out index) &&
                         index >= 0 && index < _reportSlots.Length)
                    button.Content = text;
            }
        }

        private void RefreshDailyFacts()
        {
            var day = ((DateTime.Today.DayOfYear - 1) % 7) + 1;
            var financial = Loc.Get($"MainDashboard.Financial{day}", "Accrual accounting recognizes transactions when earned or incurred.");
            var market = Loc.Get($"MainDashboard.Market{day}", "Market indices track a defined basket of securities; they do not represent every listed company.");
            var program = Loc.Get($"MainDashboard.Program{day}", "ShouTech keeps company accounting data isolated in the selected company database.");

            FactsList.ItemsSource = new[]
            {
                new DailyFact("01", Loc.Get("MainDashboard.FinancialTitle", "FINANCE & ACCOUNTING"), financial),
                new DailyFact("02", Loc.Get("MainDashboard.MarketTitle", "MARKETS & GLOBAL STANDARDS"), market),
                new DailyFact("03", Loc.Get("MainDashboard.ProgramTitle", "SHOUTECH"), program)
            };
            _shownDate = DateTime.Today;
        }

        private void RefreshClock()
        {
            var now = DateTime.Now;
            AnimateClockDigit(ClockHours, now.ToString("HH", System.Globalization.CultureInfo.InvariantCulture));
            AnimateClockDigit(ClockMinutes, now.ToString("mm", System.Globalization.CultureInfo.InvariantCulture));
            AnimateClockDigit(ClockSeconds, now.ToString("ss", System.Globalization.CultureInfo.InvariantCulture));
            ClockDate.Text = AppFormat.FormatDate(now);
            if (_shownDate != DateTime.Today)
                RefreshDailyFacts();
        }

        private static void AnimateClockDigit(TextBlock digit, string value)
        {
            if (digit.Text == value)
                return;

            digit.Text = value;
            if (digit.RenderTransform is not ScaleTransform scale)
            {
                scale = new ScaleTransform(1, 1);
                digit.RenderTransform = scale;
                digit.RenderTransformOrigin = new Point(0.5, 0.5);
            }

            scale.BeginAnimation(
                ScaleTransform.ScaleYProperty,
                new DoubleAnimation
                {
                    From = 0.78,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(180),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
                },
                HandoffBehavior.SnapshotAndReplace);
        }

        private void ReportSelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initializingReports || sender is not ComboBox slot ||
                slot.Tag is not string raw || !int.TryParse(raw, out var index) ||
                index < 0 || index >= _reportSlots.Length ||
                slot.SelectedValue is not string key)
                return;

            WinPref.SaveValue(
                PreferenceScope(),
                ReportPreferenceKey(index),
                key);
        }

        private void OpenReportClick(object sender, RoutedEventArgs e)
        {
            if (sender is not Button button ||
                button.Tag is not string raw ||
                !int.TryParse(raw, out var index) ||
                index < 0 || index >= _reportSlots.Length ||
                _reportSlots[index].SelectedValue is not string key)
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

        private static string PreferenceScope()
        {
            var company = AppState.CurrentCompanyCode ?? "no-company";
            var user = AppState.CurrentUser?.Username ?? "anonymous";
            return $"{company}/{user}/MWin";
        }

        private static string ReportPreferenceKey(int index) =>
            $"Dashboard.Report.{index + 1}";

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
