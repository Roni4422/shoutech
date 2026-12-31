using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using ShouTech.App.Common;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views.Modules
{
    public partial class DashVw : UserControl
    {
        private sealed record DailyFact(string Number, string Class, string Text)
        {
            // One paragraph per fact (number + sentence): separate
            // Runs let bidi ordering interleave the fragments and
            // the lines collided in Arabic (owner video 2026-12-17).
            public string Display => Number + "  " + Text;
            public override string ToString() => Display;
        }

        // Owner correction 2026-12-31 (video): the clock is fixed
        // a little below the EXPANDED ribbon, so opening or hiding
        // a ribbon menu never moves it. 88px of render offset plus
        // the dashboard's 16px top padding puts the clock top just
        // below the opened drop-down (~100px); MWin may only raise
        // this clearance if a taller menu is ever measured, never
        // lower it back on close.
        internal const double ClockRibbonClearance = 88;
        private double _clockRibbonOffset = ClockRibbonClearance;

        private readonly (string Key, CheckBox Control)[] _factFilters;
        private readonly DispatcherTimer _clockTimer;
        private bool _initializingFactFilters;
        private bool _subscribed;
        private DateTime _shownDate;
        private bool _clockInitialized;
        private readonly FlipDigit[] _digits = new FlipDigit[4];
        private TextBlock? _ampm;
        private string? _taxNoticeText;
        private readonly List<string> _installmentAlertLines = new();
        private bool _installmentAlertsChecked;

        // CA1863: cache CompositeFormat instances for repeatedly used format strings.
        private static readonly ConcurrentDictionary<string, CompositeFormat> CompositeFormats =
            new(StringComparer.Ordinal);

        /// <summary>
        /// Formats a localized pattern using a cached CompositeFormat
        /// to avoid re-parsing the format string on every call (CA1863),
        /// with the current UI culture applied explicitly (CA1305).
        /// </summary>
        private static string FormatLocalized(string pattern, params object?[] args)
        {
            if (string.IsNullOrEmpty(pattern))
                return string.Empty;

            var compositeFormat = CompositeFormats.GetOrAdd(
                pattern,
                static value => CompositeFormat.Parse(value));

            return string.Format(CultureInfo.CurrentCulture, compositeFormat, args);
        }

        public DashVw()
        {
            InitializeComponent();
            // Digits keep HH:MM order in every language: the clock
            // panel is exempt from the central RTL flip pass.
            LangDirSv.SetPreserveLtr(DashboardScroll, true);
            LangDirSv.SetPreserveLtr(ClockPanel, true);
            BuildFlipClock();
            ApplyClockSide();
            ClockPanel.RenderTransform =
                new TranslateTransform(0, _clockRibbonOffset);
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
            ApplyClockSide();
            LoadFactFilters();
            RefreshLocalizedContent();
            RefreshClock();
            _clockTimer.Start();
            _ = RefreshTaxNoticeAsync();
            _ = RefreshInstallmentAlertsAsync();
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
                ApplyClockSide();
                RefreshLocalizedContent();
            }));
        }

        // Owner rule 2026-12-10: only the clock is opposite the
        // language direction — physical left in Arabic (RTL),
        // physical right in English/French/Turkish (LTR). Daily
        // information does not move with the clock: it keeps its
        // original language-direction side (physical right in
        // Arabic, physical left in LTR) and live text direction.
        // The outer scroll area is pinned LTR (PreserveLtr), so
        // Left/Right here are true physical screen sides even
        // inside the RTL window.
        private void ApplyClockSide()
        {
            var isRtl = LangDirSv.IsRtl(LangDirSv.GetEffectiveLanguageCode());
            ClockPanel.HorizontalAlignment =
                isRtl ? HorizontalAlignment.Left : HorizontalAlignment.Right;
            FactsPanel.HorizontalAlignment =
                isRtl ? HorizontalAlignment.Right : HorizontalAlignment.Left;
            ClockPanel.FlowDirection = FlowDirection.LeftToRight;
        }

        /// <summary>
        /// Owner rules 2026-12-10 + 2026-12-31: an opened ribbon
        /// menu must not cover the clock, and the clock must never
        /// jump when a menu opens or hides. The clock therefore
        /// sits permanently below the expanded ribbon (render
        /// transform, so layout, the clock's side and the
        /// daily-information panel never move). MWin reports the
        /// measured drop-down clearance on open; it is applied
        /// only when larger than the current clearance, so hiding
        /// the menu (or a shorter menu) never moves the clock up.
        /// </summary>
        public void EnsureClockBelowRibbon(double clearance)
        {
            if (clearance <= _clockRibbonOffset)
                return;
            _clockRibbonOffset = clearance;
            ClockPanel.RenderTransform =
                new TranslateTransform(0, _clockRibbonOffset);
        }

        private void RefreshLocalizedContent()
        {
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
            var day = ((AppClock.Today.DayOfYear - 1) % 7) + 1;
            var facts = new List<DailyFact>();
            // FactPrefix is the catalog key prefix, which differs
            // from the filter name for Finance/Markets/Standards
            // (Financial/Market/Standard in every catalog). Using
            // the filter name missed the catalog and fell back to
            // the English sentence inside the Arabic panel (owner
            // video 2026-12-17).
            var classes = new (string Key, string TitleKey, string FactPrefix, string Fallback)[]
            {
                ("Finance", "FinancialTitle", "Financial", "Accrual accounting records transactions when earned or incurred."),
                ("Markets", "MarketsTitle", "Market", "A stock-market index measures a defined basket of securities."),
                ("Standards", "StandardsTitle", "Standard", "International accounting standards provide a consistent reporting framework."),
                ("Excel", "ExcelTitle", "Excel", "Excel tables expand automatically and make sorting, filtering and formula management more reliable."),
                ("Reports", "ReportsTitle", "Reports", "A professional report should show its period, filters, currency, preparation date and source."),
                ("Analysis", "AnalysisTitle", "Analysis", "Compare actual results with budget and prior periods to identify meaningful variances."),
                ("Cost", "CostTitle", "Cost", "Separate direct and indirect costs before choosing a suitable allocation basis."),
                ("Inventory", "InventoryTitle", "Inventory", "Inventory reconciliation compares physical quantities with the quantities recorded in the system."),
                ("Audit", "AuditTitle", "Audit", "A clear audit trail records who changed a transaction, when it changed and why."),
                ("Program", "ProgramTitle", "Program", "ShouTech keeps each company's accounting records in its selected company database.")
            };

            var selected = classes.Where(item => LoadFactFilter(item.Key, true)).ToArray();
            if (selected.Length > 0)
            {
                var startIndex = (AppClock.Today.DayOfYear - 1) % selected.Length;
                var visibleCount = Math.Min(3, selected.Length);
                for (var i = 0; i < visibleCount; i++)
                {
                    var item = selected[(startIndex + i) % selected.Length];
                    facts.Add(new DailyFact(
                        (i + 1).ToString("00", System.Globalization.CultureInfo.InvariantCulture),
                        Loc.Get($"MainDashboard.{item.TitleKey}", item.Key),
                        Loc.Get($"MainDashboard.{item.FactPrefix}{day}", Loc.Get($"MainDashboard.{item.FactPrefix}1", item.Fallback))));
                }
            }

            foreach (var line in _installmentAlertLines)
                facts.Insert(0, new DailyFact("!",
                    Loc.Get("Installments.DueAlertTitle", "Installment due alert"),
                    line));
            if (!string.IsNullOrWhiteSpace(_taxNoticeText))
                facts.Insert(0, new DailyFact("!",
                    Loc.Get("MainDashboard.TaxLawNoticeTitle", "Tax law"),
                    _taxNoticeText));
            FactsList.ItemsSource = facts;
            _shownDate = AppClock.Today;
        }

        // Permanent tax-law watch: once a day the official sources
        // of the company country's own pack are checked in the
        // background; a detected change appears here in the day
        // information. Offline is silent and changes nothing.
        private async System.Threading.Tasks.Task RefreshTaxNoticeAsync()
        {
            try
            {
                var settings = TaxSvc.LoadSettings();
                if (settings is null || string.IsNullOrWhiteSpace(settings.CountryCode))
                    return;
                var notice = await TaxSvc.CheckTaxLawUpdatesAsync(settings.CountryCode)
                    .ConfigureAwait(true);
                if (notice is null) return;
                _taxNoticeText = FormatLocalized(
                    Loc.Get("MainDashboard.TaxLawNotice",
                        "A change was detected on an official tax source ({0}) on {1}. Review the official law in Tax Configuration; no rate changes automatically."),
                    new Uri(notice.SourceUrl).Host, notice.DetectedOn);
                RefreshDailyFacts();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DashVw.RefreshTaxNotice");
            }
        }

        // Installment due alerts (Man 2026-12-25): when an
        // installment's alert day arrives (the lead the user entered
        // on the plan: same day, 1, 2, a week...), a warning window
        // names each account, its installment amount and due date,
        // and the same lines appear in the day information. Rows are
        // stamped alerted today so it never repeats the same day.
        private async System.Threading.Tasks.Task RefreshInstallmentAlertsAsync()
        {
            if (_installmentAlertsChecked)
                return;
            _installmentAlertsChecked = true;
            try
            {
                var service = AppHost.Definitions;
                var company = AppState.CurrentCompanyCode;
                if (service is null || string.IsNullOrWhiteSpace(company))
                    return;
                // No installment view permission, no due alerts —
                // and no error noise for a legitimate denial.
                if (!AppHost.Permissions.Has("VCH.INSTALLMENT.VIEW")
                    && !AppHost.Permissions.Has("VCH.INSTALLMENT.MANAGE"))
                    return;
                var today = DateOnly.FromDateTime(AppClock.Today);
                var alerts = await service.ListInstallmentDueAlertsAsync(company, today)
                    .ConfigureAwait(true);
                if (alerts.Count == 0)
                    return;
                _installmentAlertLines.Clear();
                foreach (var alert in alerts)
                {
                    var amount = alert.Remaining.ToString("N2", System.Globalization.CultureInfo.CurrentCulture)
                        + (string.IsNullOrWhiteSpace(alert.CurrencyCode) ? string.Empty : " " + alert.CurrencyCode);
                    var key = string.Equals(alert.PartyType, "Employee", StringComparison.OrdinalIgnoreCase)
                        ? "Installments.DueAlertEmployeeLine"
                        : "Installments.DueAlertLine";
                    _installmentAlertLines.Add(string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        Loc.Get(key, "Account {0} has an installment of {1} due on {2}."),
                        alert.PartyName, amount,
                        alert.DueDate.ToString("yyyy/MM/dd", System.Globalization.CultureInfo.InvariantCulture)));
                }
                RefreshDailyFacts();
                DlgSvc.Warning(null, string.Join(Environment.NewLine, _installmentAlertLines), Loc.Get("Installments.DueAlertTitle", "Installment due alert"));
                await service.MarkInstallmentAlertsShownAsync(
                    company, alerts.Select(a => a.ScheduleId).ToList(), today)
                    .ConfigureAwait(true);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "DashVw.RefreshInstallmentAlerts");
            }
        }

        // ------------------------------------------------------------
        // Split-flap flip clock (owner corrections 2026-12-08/09).
        // ShouTech's own WPF form: four
        // two-half tiles (one full-height glyph clipped per half,
        // hinged at the middle; upper flap folds down, lower flap
        // drops in; only changed digits flip), small localized
        // AM/PM beside the tiles, no caption above/below, no
        // bordered section, opposite the language direction.
        // Nothing copied from any reference.
        // ------------------------------------------------------------

        private const double DigitWidth = 42;
        private const double DigitHeight = 66;
        private const double DigitFontSize = 50;

        private sealed class FlipDigit
        {
            public required TextBlock Top { get; init; }
            public required TextBlock Bottom { get; init; }
            public required TextBlock UpperFlapText { get; init; }
            public required TextBlock LowerFlapText { get; init; }
            public required ScaleTransform UpperScale { get; init; }
            public required ScaleTransform LowerScale { get; init; }
            public required Border UpperShade { get; init; }
            public required Border LowerShade { get; init; }
            public string Value { get; set; } = string.Empty;
            public bool Flipping { get; set; }
        }

        private void BuildFlipClock()
        {
            for (var i = 0; i < _digits.Length; i++)
            {
                if (i is 2)
                {
                    var colon = new TextBlock
                    {
                        Text = ":",
                        FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                        FontSize = 34,
                        FontWeight = FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center,
                        Margin = new Thickness(2, 0, 2, 5)
                    };
                    colon.SetResourceReference(
                        TextBlock.ForegroundProperty, "ShellRibbonForegroundBrush");
                    ClockPanel.Children.Add(colon);
                }

                var digit = CreateFlipDigit();
                _digits[i] = digit.Digit;
                ClockPanel.Children.Add(digit.Root);
            }

            _ampm = new TextBlock
            {
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6, 6, 0, 0)
            };
            _ampm.SetResourceReference(
                TextBlock.ForegroundProperty, "ShellRibbonForegroundBrush");
            ClockPanel.Children.Add(_ampm);
        }

        private static (Grid Root, FlipDigit Digit) CreateFlipDigit()
        {
            var top = CreateHalfText(isTop: true);
            var bottom = CreateHalfText(isTop: false);
            var upperFlapText = CreateHalfText(isTop: true);
            var lowerFlapText = CreateHalfText(isTop: false);
            var upperShade = CreateShade();
            var lowerShade = CreateShade();
            var upperScale = new ScaleTransform(1, 1);
            var lowerScale = new ScaleTransform(1, 0);

            var root = new Grid
            {
                Width = DigitWidth,
                Height = DigitHeight,
                Margin = new Thickness(2, 0, 2, 0),
                ClipToBounds = false,
                Effect = new DropShadowEffect
                {
                    BlurRadius = 5,
                    ShadowDepth = 2,
                    Direction = 270,
                    Opacity = 0.18,
                    Color = Colors.Black
                }
            };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            root.Children.Add(CreateHalf(top, isTop: true, flap: false, null, null));
            root.Children.Add(CreateHalf(bottom, isTop: false, flap: false, null, null));
            root.Children.Add(CreateHalf(upperFlapText, isTop: true, flap: true, upperScale, upperShade));
            root.Children.Add(CreateHalf(lowerFlapText, isTop: false, flap: true, lowerScale, lowerShade));

            // The hinge line where the two halves meet.
            var hinge = new Border { Height = 2, VerticalAlignment = VerticalAlignment.Center };
            hinge.SetResourceReference(Border.BackgroundProperty, "ShellContentBorderBrush");
            Grid.SetRowSpan(hinge, 2);
            Panel.SetZIndex(hinge, 3);
            root.Children.Add(hinge);

            return (root, new FlipDigit
            {
                Top = top,
                Bottom = bottom,
                UpperFlapText = upperFlapText,
                LowerFlapText = lowerFlapText,
                UpperScale = upperScale,
                LowerScale = lowerScale,
                UpperShade = upperShade,
                LowerShade = lowerShade
            });
        }

        private static TextBlock CreateHalfText(bool isTop)
        {
            // One full-height glyph per half, clipped by its half:
            // the top half shows the glyph's upper portion, the
            // bottom half its lower portion (never the whole digit
            // twice, which was the photographed defect).
            var text = new TextBlock
            {
                Text = "0",
                FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
                FontSize = DigitFontSize,
                FontWeight = FontWeights.SemiBold,
                Height = DigitHeight,
                LineHeight = DigitHeight,
                TextAlignment = TextAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = isTop
                    ? new Thickness(0)
                    : new Thickness(0, -DigitHeight / 2, 0, 0)
            };
            text.SetResourceReference(
                TextBlock.ForegroundProperty, "ShellStatusBarForegroundBrush");
            return text;
        }

        private static Border CreateShade() =>
            new() { Background = Brushes.Black, Opacity = 0, IsHitTestVisible = false };

        private static Border CreateHalf(
            TextBlock text, bool isTop, bool flap,
            ScaleTransform? scale, Border? shade)
        {
            var content = new Grid { ClipToBounds = true };
            content.Children.Add(text);
            if (shade is not null)
                content.Children.Add(shade);

            var half = new Border
            {
                ClipToBounds = true,
                BorderThickness = isTop
                    ? new Thickness(1, 1, 1, 0)
                    : new Thickness(1, 0, 1, 1),
                CornerRadius = isTop
                    ? new CornerRadius(8, 8, 0, 0)
                    : new CornerRadius(0, 0, 8, 8),
                Child = content
            };
            half.SetResourceReference(
                Border.BackgroundProperty, "ShellStatusBarBackgroundBrush");
            half.SetResourceReference(
                Border.BorderBrushProperty, "ShellContentBorderBrush");
            Grid.SetRow(half, isTop ? 0 : 1);
            if (flap && scale is not null)
            {
                // Hinge at the middle of the digit: the upper flap
                // folds down around its bottom edge, the lower flap
                // drops around its top edge.
                half.RenderTransformOrigin = new Point(0.5, isTop ? 1 : 0);
                half.RenderTransform = scale;
                Panel.SetZIndex(half, 2);
            }
            return half;
        }

        private void RefreshClock()
        {
            var now = AppClock.LocalNow;
            var animate = _clockInitialized;
            var time = now.ToString(
                "hhmm", System.Globalization.CultureInfo.InvariantCulture);
            if (_ampm is not null)
                _ampm.Text = now.ToString(
                    "tt", System.Globalization.CultureInfo.CurrentCulture);
            for (var i = 0; i < _digits.Length; i++)
                SetDigit(_digits[i], time[i].ToString(), animate);
            _clockInitialized = true;
            if (_shownDate != AppClock.Today)
                RefreshDailyFacts();
        }

        private static void SetDigit(FlipDigit digit, string value, bool animate)
        {
            if (!animate || digit.Value == value || digit.Flipping)
            {
                if (digit.Value != value || !animate)
                    ShowDigit(digit, value);
                return;
            }

            digit.Flipping = true;
            var old = digit.Value;
            digit.Value = value;

            // Static top already carries the new digit (revealed as
            // the old upper flap folds away); static bottom keeps the
            // old digit until the new lower flap lands on it.
            digit.Top.Text = value;
            digit.Bottom.Text = old;
            digit.UpperFlapText.Text = old;
            digit.LowerFlapText.Text = value;

            digit.UpperScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            digit.LowerScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            digit.UpperScale.ScaleY = 1;
            digit.LowerScale.ScaleY = 0;
            digit.UpperShade.Opacity = 0;
            digit.LowerShade.Opacity = 0.45;

            var fold = new DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            var foldShade = new DoubleAnimation
            {
                From = 0,
                To = 0.45,
                Duration = TimeSpan.FromMilliseconds(300),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn }
            };
            fold.Completed += (_, _) =>
            {
                digit.UpperFlapText.Text = value;
                digit.UpperScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                digit.UpperScale.ScaleY = 1;
                digit.UpperShade.Opacity = 0;

                var drop = new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(340),
                    EasingFunction = new BackEase
                    {
                        EasingMode = EasingMode.EaseOut,
                        Amplitude = 0.25
                    }
                };
                var dropShade = new DoubleAnimation
                {
                    From = 0.45,
                    To = 0,
                    Duration = TimeSpan.FromMilliseconds(340),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                drop.Completed += (_, _) => ShowDigit(digit, value);
                digit.LowerScale.BeginAnimation(
                    ScaleTransform.ScaleYProperty, drop,
                    HandoffBehavior.SnapshotAndReplace);
                digit.LowerShade.BeginAnimation(
                    UIElement.OpacityProperty, dropShade,
                    HandoffBehavior.SnapshotAndReplace);
            };
            digit.UpperScale.BeginAnimation(
                ScaleTransform.ScaleYProperty, fold,
                HandoffBehavior.SnapshotAndReplace);
            digit.UpperShade.BeginAnimation(
                UIElement.OpacityProperty, foldShade,
                HandoffBehavior.SnapshotAndReplace);
        }

        private static void ShowDigit(FlipDigit digit, string value)
        {
            digit.Value = value;
            digit.Flipping = false;
            digit.Top.Text = value;
            digit.Bottom.Text = value;
            digit.UpperFlapText.Text = value;
            digit.LowerFlapText.Text = value;
            digit.UpperScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            digit.LowerScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            digit.UpperShade.BeginAnimation(UIElement.OpacityProperty, null);
            digit.LowerShade.BeginAnimation(UIElement.OpacityProperty, null);
            digit.UpperScale.ScaleY = 1;
            digit.LowerScale.ScaleY = 1;
            digit.UpperShade.Opacity = 0;
            digit.LowerShade.Opacity = 0;
        }

        private static string PreferenceScope()
        {
            var company = AppState.CurrentCompanyCode ?? "no-company";
            var user = AppState.CurrentUser?.Username ?? "anonymous";
            return $"{company}/{user}/MWin";
        }

    }
}
