
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Controls.Ribbon;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shell;
using Microsoft.Win32;
using ShouTech.App.Configuration;
using ShouTech.App.Views;

using ShouTech.Domain;
namespace ShouTech.App.Services
{
    /// <summary>
    /// Central ShouTech ERP visual identity and window manager.
    ///
    /// Normal ShouTech windows:
    ///
    ///     InitializeComponent();
    ///     VisuId.ApplyWindow(this);
    ///
    /// Visual definitions are stored centrally in:
    ///
    ///     Themes/VisuId.xaml
    ///
    /// This class contains centralized:
    /// - visual identity loading
    /// - window styling
    /// - rendering behavior
    /// - native Windows caption behavior (Stage 11)
    /// - accent management
    /// - common window commands
    ///
    /// IMPORTANT:
    /// RibbonWindow instances such as MWin are treated as
    /// application shells. Their own visual tree is preserved.
    /// VisuWindowStyle must never replace the MWin visual tree.
    /// </summary>
    public sealed class VisuId
    {
        private const string VisuIdUri =
            "pack://application:,,,/Themes/VisuId.xaml";

        /// <summary>CompactMode density: central sizes shrink when
        /// the user enables compact mode in Options.</summary>
        private static double DensityFactor => UsrPref.Load().CompactMode ? 0.88 : 1.0;

        /// <summary>
        /// Owner type scale (2026-12-02): app content at 11, titles
        /// at 13. Code-built windows ask for a size by role: content
        /// requests resolve to ContentFontSize, heading requests to
        /// TitleFontSize. The POS touch surface keeps its readable
        /// touch sizing as the named exception.
        /// </summary>
        public static double ResolveFontSize(double fallback)
        {
            if (IsPosTouchCaller())
                return fallback * DensityFactor;
            return ResolveMetric(fallback >= 15 ? "TitleFontSize" : "ContentFontSize",
                fallback >= 15 ? 13 : 11);
        }

        private static bool IsPosTouchCaller()
        {
            var frames = new System.Diagnostics.StackTrace().GetFrames();
            if (frames is null)
                return false;
            foreach (var frame in frames)
            {
                var name = frame.GetMethod()?.DeclaringType?.Name;
                if (name is "PosWin" or "PosCheckoutWin")
                    return true;
            }
            return false;
        }

        public static FontFamily ResolveFontFamily(string key, string fallback) =>
            System.Windows.Application.Current?.TryFindResource(key) as FontFamily
            ?? new FontFamily(fallback);

        public static Brush ResolveBrushResource(string key, string fallbackHex) =>
            System.Windows.Application.Current?.TryFindResource(key) as Brush
            ?? new SolidColorBrush((Color)ColorConverter.ConvertFromString(fallbackHex));

        // ============================================================
        // PROPORTION STANDARD (docs/WINDOW_PROPORTIONS.md)
        // Code-built windows read every size from these accessors so a
        // size lives in exactly one place: the tokens in
        // Themes/VisuId.xaml. Never hardcode a control height, a button
        // width, or a field width in a window again.
        // ============================================================

        private static bool IsArabic => ShellContext.LanguageCode
            .StartsWith("ar", StringComparison.OrdinalIgnoreCase);

        /// <summary>Resolves a Double size token from the central theme.</summary>
        public static double ResolveMetric(string key, double fallback) =>
            (System.Windows.Application.Current?.TryFindResource(key) is double configured
                ? configured
                : fallback) * DensityFactor;

        /// <summary>Dynamic height for buttons/chrome: suits font + language (22 base, 24 Arabic at 11pt, dynamic).</summary>
        public static double ControlHeight => Math.Max(ResolveMetric("ControlHeight", 22), UiScaleMetrics.FieldHeight(FieldFontSize, IsArabic));

        /// <summary>Standard height for single-line input fields in every window (22 base, 24 Arabic at 11pt, dynamic).</summary>
        public static double FieldHeight => Math.Max(ResolveMetric("FieldHeight", 22), UiScaleMetrics.FieldHeight(FieldFontSize, IsArabic));

        /// <summary>App content font size (11).</summary>
        public static double ContentFontSize => ResolveMetric("ContentFontSize", 11);

        /// <summary>Title/heading font size (13).</summary>
        public static double TitleFontSize => ResolveMetric("TitleFontSize", 13);

        /// <summary>Form field and label font size (11).</summary>
        public static double FieldFontSize => ResolveMetric("FieldFontSize", 11);

        /// <summary>MWin shell base font size (11).</summary>
        public static double StartupShellFontSize => ResolveMetric("StartupShellFontSize", 11);

        /// <summary>MWin shell title font size (13).</summary>
        public static double StartupShellTitleFontSize => ResolveMetric("StartupShellTitleFontSize", 13);

        /// <summary>Menu-bar title font size (14 over the 11pt
        /// ribbon, owner 2026-12-25).</summary>
        public static double MenuFontSize => ResolveMetric("MenuFontSize", 14);

        /// <summary>ComWin/LogWin dialog base font size (11).</summary>
        public static double StartupDialogFontSize => ResolveMetric("StartupDialogFontSize", 11);

        /// <summary>ComWin/LogWin dialog title font size (16).</summary>
        public static double StartupDialogTitleFontSize => ResolveMetric("StartupDialogTitleFontSize", 16);

        /// <summary>Startup input fields share the application field standard (22 base, 24 Arabic at 11pt, dynamic).</summary>
        public static double StartupFieldHeight => Math.Max(ResolveMetric("StartupFieldHeight", 22), UiScaleMetrics.FieldHeight(StartupDialogFontSize, IsArabic));

        /// <summary>Standard minimum width of a command-bar button (88).</summary>
        public static double ButtonMinWidth => ResolveMetric("ButtonMinWidth", 0);

        /// <summary>Minimum width of the primary action (Save/Post/OK) (100).</summary>
        public static double PrimaryButtonMinWidth => ResolveMetric("PrimaryButtonMinWidth", 0);

        /// <summary>Width of the side-label column in every form grid (108).</summary>
        public static double FormLabelWidth => ResolveMetric("FormLabelWidth", 108);

        /// <summary>Non-grid field width classes (filter bars, search boxes).</summary>
        public static double FieldWidthTiny => ResolveMetric("FieldWidthTiny", 56);
        public static double FieldWidthShort => ResolveMetric("FieldWidthShort", 84);
        public static double FieldWidthMedium => ResolveMetric("FieldWidthMedium", 128);
        public static double FieldWidthLong => ResolveMetric("FieldWidthLong", 176);
        public static double FieldWidthWide => ResolveMetric("FieldWidthWide", 288);

        /// <summary>Standard height of a multi-line (notes/address) field (42 base, 46 Arabic).</summary>
        public static double MultilineFieldHeight => Math.Max(ResolveMetric("MultilineFieldHeight", 42), FieldHeight + 18);

        private string _accentKey = "slate";

        // ============================================================
        // ACCENT PALETTES
        // ============================================================

        private static readonly Dictionary<string, AccentPalette> Palettes =
            new(StringComparer.OrdinalIgnoreCase)
            {
                ["slate"] =
                    new(
                        "#51708E",
                        "#3D576E",
                        "#E8EEF3",
                        "#D3DEE8",
                        "Blue Gray"),

                ["win11"] =
                    new(
                        "#0067C0",
                        "#005A9E",
                        "#E5F1FB",
                        "#D6EBF9",
                        "Windows 11"),

                ["gray"] =
                    new(
                        "#607D8B",
                        "#455A64",
                        "#ECEFF1",
                        "#CFD8DC",
                        "Gray"),

                ["blue"] =
                    new(
                        "#2E7FB8",
                        "#21618C",
                        "#D6EAF8",
                        "#AED6F1",
                        "Blue"),

                ["green"] =
                    new(
                        "#1E8A4C",
                        "#1E8449",
                        "#D5F5E3",
                        "#A9DFBF",
                        "Green"),

                ["purple"] =
                    new(
                        "#7D4FA3",
                        "#6C3483",
                        "#E8DAEF",
                        "#D2B4DE",
                        "Purple"),

                ["teal"] =
                    new(
                        "#12836F",
                        "#117864",
                        "#D1F2EB",
                        "#A3E4D7",
                        "Teal"),

                ["amber"] =
                    new(
                        "#B7791F",
                        "#8A5A12",
                        "#FCF3CF",
                        "#F9E79F",
                        "Amber")
            };

        // ============================================================
        // EVENTS
        // ============================================================

        public event EventHandler<string>? AccentChanged;
        public event EventHandler<string>? ThemeChanged;

        public const string ThemeLight = "Light";
        public const string ThemeDark = "Dark";
        public const string ThemeSystem = "System";
        public const string ThemeHighContrast = "HighContrast";

        public static IReadOnlyList<string> AvailableThemes =>
            new[] { ThemeLight, ThemeDark, ThemeSystem, ThemeHighContrast };

        private string _themePreference = ThemeLight;
        private string _resolvedTheme = ThemeLight;
        private bool _systemThemeListenerRegistered;

        public string ThemePreference => _themePreference;
        public string ResolvedTheme => _resolvedTheme;

        public static string NormalizeTheme(string? value)
        {
            var theme = value?.Trim() ?? string.Empty;
            if (string.Equals(theme, ThemeDark, StringComparison.OrdinalIgnoreCase)) return ThemeDark;
            if (string.Equals(theme, ThemeSystem, StringComparison.OrdinalIgnoreCase)) return ThemeSystem;
            if (string.Equals(theme, ThemeHighContrast, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(theme, "High Contrast", StringComparison.OrdinalIgnoreCase))
                return ThemeHighContrast;
            return ThemeLight;
        }

        /// <summary>Windows accessibility wins: an active system high-contrast
        /// theme always resolves to high contrast, whatever the stored
        /// preference says. System follows the Windows app theme.</summary>
        public static string ResolveTheme(string? preference, bool systemHighContrast, bool systemDark)
        {
            if (systemHighContrast) return ThemeHighContrast;
            return NormalizeTheme(preference) switch
            {
                ThemeDark => ThemeDark,
                ThemeHighContrast => ThemeHighContrast,
                ThemeSystem => systemDark ? ThemeDark : ThemeLight,
                _ => ThemeLight
            };
        }

        public void SetTheme(string? preference)
        {
            _themePreference = NormalizeTheme(preference);
            ApplyThemeInternal();
            try
            {
                var pref = UsrPref.Load();
                pref.Theme = _themePreference;
                pref.Save();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "VisuId.SetTheme");
            }
            ThemeChanged?.Invoke(this, _resolvedTheme);
        }

        public void ApplySavedTheme()
        {
            try
            {
                _themePreference = NormalizeTheme(UsrPref.Load().Theme);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "VisuId.ApplySavedTheme");
                _themePreference = ThemeLight;
            }
            ApplyThemeInternal();
        }

        private void RegisterSystemThemeListener()
        {
            if (_systemThemeListenerRegistered) return;
            _systemThemeListenerRegistered = true;
            SystemParameters.StaticPropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(SystemParameters.HighContrast))
                    ApplyThemeInternal();
            };
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (e.Category is UserPreferenceCategory.General or UserPreferenceCategory.VisualStyle)
                    ApplyThemeInternal();
            };
        }

        private static bool SystemUsesDarkApps()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "VisuId.SystemUsesDarkApps");
                return false;
            }
        }

        private void ApplyThemeInternal()
        {
            var app = System.Windows.Application.Current;
            if (app == null) return;
            EnsureVisualIdentityLoaded();
            _resolvedTheme = ResolveTheme(
                _themePreference, SystemParameters.HighContrast, SystemUsesDarkApps());
            app.Resources["ThemeName"] = _resolvedTheme;
            app.Resources["ThemePreference"] = _themePreference;

            foreach (var key in ThemeOverrideKeys(app))
                app.Resources.Remove(key);

            ApplyAccentInternal(_accentKey);
            if (_resolvedTheme == ThemeDark)
                ApplyDarkTheme(app);
            else if (_resolvedTheme == ThemeHighContrast)
                ApplyHighContrastTheme(app);

            Win11Chrome.SetDarkMode(_resolvedTheme == ThemeDark);
        }

        private static IEnumerable<string> ThemeOverrideKeys(System.Windows.Application app)
        {
            foreach (var key in DarkBrushes.Keys) yield return key;
            foreach (var key in HighContrastBrushes().Keys) yield return key;
            foreach (var dictionary in app.Resources.MergedDictionaries)
            {
                foreach (var key in dictionary.Keys.OfType<string>())
                {
                    if (key.StartsWith("ScheduleTint", StringComparison.Ordinal) ||
                        key.StartsWith("TableHeader", StringComparison.Ordinal) && key.EndsWith("Brush", StringComparison.Ordinal))
                        yield return key;
                }
            }
        }

        // Dark is multi-level, VS Code style (owner 2026-12-30):
        // never one flat black. Levels, darkest to lightest:
        // shell/ribbon and sunken wells, window canvas, fields and
        // table surface, cards/sections, raised/flyout, hover,
        // pressed, table header and selection. Borders stay visible
        // at every level, text stays high-contrast, document row
        // tints and the near-red delete/error colors stay readable.
        private static readonly IReadOnlyDictionary<string, string> DarkBrushes =
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["NeutralWhiteColor"] = "#1B2833", ["Neutral50Color"] = "#16232E",
                ["Neutral100Color"] = "#111A22", ["Neutral150Color"] = "#223241",
                ["Neutral200Color"] = "#2A3D4F", ["Neutral250Color"] = "#344A5E",
                ["Neutral300Color"] = "#3A5066", ["Neutral400Color"] = "#58738C",
                ["Neutral500Color"] = "#71879A", ["Neutral600Color"] = "#C3D2DE",
                ["Neutral900Color"] = "#F2F7FA", ["TextTertiaryColor"] = "#9FB3C4",
                ["SurfaceCanvasBrush"] = "#101922", ["SurfaceCardBrush"] = "#1C2A37",
                ["SurfaceRaisedBrush"] = "#253747", ["SurfaceSunkenBrush"] = "#0C141C",
                ["SurfaceFlyoutBrush"] = "#223342", ["SurfaceHoverBrush"] = "#2A3D4F",
                ["SurfacePressedBrush"] = "#354E64", ["TextTertiaryBrush"] = "#9FB3C4",
                ["TextInverseBrush"] = "#111A22", ["BorderSubtleBrush"] = "#344A5E",
                ["BorderDefaultBrush"] = "#3A5066", ["FieldBorderBrush"] = "#3A5066",
                ["FieldBorderHoverBrush"] = "#58738C", ["FieldBackgroundHoverBrush"] = "#1E2C39",
                ["SuccessBackgroundBrush"] = "#17352A", ["WarningBackgroundBrush"] = "#3A2E12",
                ["ErrorBackgroundBrush"] = "#3D1E1E", ["InfoBackgroundBrush"] = "#17344A",
                ["FieldBackground"] = "#16232E", ["SideBackground"] = "#16232E",
                ["PanelBackground"] = "#1C2A37", ["SecondaryBrush"] = "#223241",
                ["ModuleCardBackgroundBrush"] = "#1C2A37", ["ModuleCardBorderBrush"] = "#3A5066",
                ["ModuleHeaderBackgroundBrush"] = "#223241", ["HeaderBandBrush"] = "#16232E",
                ["HeaderBandBorderBrush"] = "#344A5E", ["ActionBarBrush"] = "#16232E",
                ["ActionBarBorderBrush"] = "#344A5E", ["ScheduleFrameBrush"] = "#3A5066",
                ["ChromeBackgroundBrush"] = "#0E1821", ["ChromeForegroundBrush"] = "#F2F7FA",
                ["ChromeBorderBrush"] = "#3A5066", ["ChromeButtonHoverBrush"] = "#2A3D4F",
                ["ChromeButtonPressedBrush"] = "#344A5E", ["BackgroundBrush"] = "#101922",
                ["SurfaceBrush"] = "#1C2A37", ["SurfaceSecondaryBrush"] = "#223241",
                ["SurfaceDarkBrush"] = "#0C141C", ["FieldBackgroundBrush"] = "#16232E",
                ["FieldReadOnlyBrush"] = "#223241", ["TextPrimary"] = "#F2F7FA",
                ["TextSecondary"] = "#C3D2DE", ["TextDisabled"] = "#71879A",
                ["BorderBrush"] = "#3A5066", ["BorderStrongBrush"] = "#58738C",
                ["DividerBrush"] = "#344A5E", ["AccentLight"] = "#263D52",
                ["AccentHover"] = "#2E465C", ["AccentLightBrush"] = "#24384A",
                ["PrimaryLightBrush"] = "#24384A", ["SuccessBrush"] = "#5BC58A",
                ["WarningBrush"] = "#F2C14E", ["ErrorBrush"] = "#FF8A80",
                ["InfoBrush"] = "#6DB3E8", ["SuccessDarkBrush"] = "#5BC58A",
                ["ErrorDarkBrush"] = "#FF8A80", ["ValidationMessageBrush"] = "#FF8A80",
                ["ValidationSurfaceBrush"] = "#3D1E1E", ["PosInkBrush"] = "#F2F7FA",
                ["PosMutedBrush"] = "#9FB3C4", ["PosCanvasBrush"] = "#101922",
                ["PosBorderBrush"] = "#3A5066", ["PosRemoveBackgroundBrush"] = "#223241",
                ["PosClearBackgroundBrush"] = "#3D1E1E", ["PosClearForegroundBrush"] = "#FF8A80",
                ["PosButtonBackgroundBrush"] = "#223241", ["TableAlternateRowBrush"] = "#1D2D3B",
                ["DocSaleRowBrush"] = "#24384A", ["DocPurchaseRowBrush"] = "#22382A",
                ["DocSalesReturnRowBrush"] = "#3D2A2A", ["DocPurchaseReturnRowBrush"] = "#3A3324",
                ["DocVoucherRowBrush"] = "#2E2A40", ["DocJournalRowBrush"] = "#26313D",
                ["DocDailyJournalRowBrush"] = "#26382C", ["DocReceiptRowBrush"] = "#243A2E",
                ["DocPaymentRowBrush"] = "#3D2A30", ["DocChequeRowBrush"] = "#223A3C",
                ["DocStockRowBrush"] = "#38301F", ["DocOrderRowBrush"] = "#382A36",
                ["TableSurfaceBrush"] = "#15222D", ["TableHeaderBrush"] = "#2E4A63",
                ["TableHeaderBorderBrush"] = "#3A5066", ["TableHoverBrush"] = "#2A3D4F",
                ["TableSelectedBrush"] = "#7A3E1D", ["TableSelectedBorderBrush"] = "#E07B39",
                ["ShellBackgroundBrush"] = "#0E1821", ["ShellUnifiedLightBrush"] = "#0E1821",
                ["ShellContentBackgroundBrush"] = "#101922", ["SurfaceLightBrush"] = "#223241",
                ["TextBrush"] = "#F2F7FA", ["TextSecondaryBrush"] = "#C3D2DE",
                ["TextDisabledBrush"] = "#71879A", ["BorderLightBrush"] = "#344A5E",
                ["BorderDarkBrush"] = "#58738C", ["ShellContentBorderBrush"] = "#3A5066",
                ["FieldBorder"] = "#3A5066", ["ShellMenuForegroundBrush"] = "#F2F7FA",
                ["ShellRibbonBackgroundBrush"] = "#0E1821", ["ShellRibbonBorderBrush"] = "#3A5066",
                ["ShellRibbonForegroundBrush"] = "#F2F7FA", ["ShellRibbonHoverBrush"] = "#2A3D4F",
                ["ChromeHoverBrush"] = "#2A3D4F", ["ChromePressedBrush"] = "#344A5E",
                ["ShellStatusBarBackgroundBrush"] = "#1A2836",
                ["ShellStatusBarForegroundBrush"] = "#F2F7FA",
                ["EmptyStateBackgroundBrush"] = "#16232E", ["EmptyStateBorderBrush"] = "#344A5E",
                ["SectionBorderBrush"] = "#344A5E", ["DialogSurfaceBrush"] = "#1C2A37",
                ["ScrollThumbBrush"] = "#58738C", ["ScrollThumbHoverBrush"] = "#71879A",
                ["ScrollThumbPressedBrush"] = "#9FB3C4"
            };

        private static void ApplyDarkTheme(System.Windows.Application app)
        {
            foreach (var (key, hex) in DarkBrushes)
            {
                app.Resources[key] = key.EndsWith("Color", StringComparison.Ordinal)
                    ? (Color)ColorConverter.ConvertFromString(hex)!
                    : MakeBrush(hex);
            }
            foreach (var dictionary in app.Resources.MergedDictionaries)
            {
                foreach (var key in dictionary.Keys.OfType<string>().ToArray())
                {
                    if (!key.StartsWith("ScheduleTint", StringComparison.Ordinal) &&
                        !(key.StartsWith("TableHeader", StringComparison.Ordinal) &&
                          key.EndsWith("Brush", StringComparison.Ordinal) && key != "TableHeaderBrush"))
                        continue;
                    if (dictionary[key] is SolidColorBrush original)
                        app.Resources[key] = MakeBrush(BlendHex(original.Color, "#16232E", 0.78));
                }
            }
        }

        private static string BlendHex(Color color, string targetHex, double targetWeight)
        {
            var target = (Color)ColorConverter.ConvertFromString(targetHex)!;
            byte Mix(byte a, byte b) => (byte)Math.Round(a * (1 - targetWeight) + b * targetWeight);
            return $"#{Mix(color.R, target.R):X2}{Mix(color.G, target.G):X2}{Mix(color.B, target.B):X2}";
        }

        private static Dictionary<string, Brush> HighContrastBrushes()
        {
            var window = SystemColors.WindowBrush;
            var text = SystemColors.WindowTextBrush;
            var control = SystemColors.ControlBrush;
            var controlText = SystemColors.ControlTextBrush;
            var highlight = SystemColors.HighlightBrush;
            var highlightText = SystemColors.HighlightTextBrush;
            var gray = SystemColors.GrayTextBrush;
            var border = SystemColors.ActiveBorderBrush;
            return new Dictionary<string, Brush>(StringComparer.Ordinal)
            {
                ["SurfaceCanvasBrush"] = window, ["SurfaceCardBrush"] = window,
                ["SurfaceRaisedBrush"] = control, ["SurfaceSunkenBrush"] = window,
                ["SurfaceFlyoutBrush"] = window, ["SurfaceHoverBrush"] = control,
                ["SurfacePressedBrush"] = highlight, ["SurfaceSelectedBrush"] = highlight,
                ["AccentSubtleBrush"] = highlight, ["TextTertiaryBrush"] = text,
                ["TextOnAccentBrush"] = highlightText, ["TextInverseBrush"] = window,
                ["BorderSubtleBrush"] = border, ["BorderDefaultBrush"] = border,
                ["FocusRingBrush"] = highlight, ["FieldBorderBrush"] = border,
                ["FieldBorderHoverBrush"] = text, ["FieldBorderFocusBrush"] = highlight,
                ["FieldBackgroundHoverBrush"] = window, ["SuccessBackgroundBrush"] = window,
                ["WarningBackgroundBrush"] = window, ["ErrorBackgroundBrush"] = window,
                ["InfoBackgroundBrush"] = window, ["FieldBackground"] = window,
                ["SideBackground"] = control, ["PanelBackground"] = window,
                ["SecondaryBrush"] = control, ["ModuleCardBackgroundBrush"] = window,
                ["ModuleCardBorderBrush"] = border, ["ModuleHeaderBackgroundBrush"] = control,
                ["HeaderBandBrush"] = control, ["HeaderBandBorderBrush"] = border,
                ["ActionBarBrush"] = control, ["ActionBarBorderBrush"] = border,
                ["ScheduleFrameBrush"] = border, ["ChromeBackgroundBrush"] = control,
                ["ChromeForegroundBrush"] = controlText, ["ChromeBorderBrush"] = border,
                ["ChromeButtonHoverBrush"] = highlight, ["ChromeButtonPressedBrush"] = highlight,
                ["BackgroundBrush"] = window, ["SurfaceBrush"] = window,
                ["SurfaceSecondaryBrush"] = control, ["SurfaceDarkBrush"] = text,
                ["TextOnDarkBrush"] = window, ["FieldBackgroundBrush"] = window,
                ["FieldReadOnlyBrush"] = control, ["TextPrimary"] = text,
                ["TextSecondary"] = text, ["TextDisabled"] = gray,
                ["BorderBrush"] = border, ["BorderStrongBrush"] = text,
                ["DividerBrush"] = border, ["AccentPrimary"] = highlight,
                ["AccentDark"] = highlight, ["AccentLight"] = window,
                ["AccentHover"] = highlight, ["AccentOnPrimaryBrush"] = highlightText,
                ["SuccessBrush"] = text, ["WarningBrush"] = text, ["ErrorBrush"] = text,
                ["InfoBrush"] = text, ["SuccessDarkBrush"] = text, ["ErrorDarkBrush"] = text,
                ["ValidationMessageBrush"] = text, ["ValidationSurfaceBrush"] = window,
                ["PosInkBrush"] = text, ["PosMutedBrush"] = text, ["PosCanvasBrush"] = window,
                ["PosBorderBrush"] = border, ["PosRemoveBackgroundBrush"] = control,
                ["PosClearBackgroundBrush"] = window, ["PosClearForegroundBrush"] = text,
                ["PosButtonBackgroundBrush"] = control, ["TableAlternateRowBrush"] = control,
                ["DocSaleRowBrush"] = control, ["DocPurchaseRowBrush"] = control,
                ["DocSalesReturnRowBrush"] = control, ["DocPurchaseReturnRowBrush"] = control,
                ["DocVoucherRowBrush"] = control, ["DocJournalRowBrush"] = control,
                ["DocDailyJournalRowBrush"] = control, ["DocReceiptRowBrush"] = control,
                ["DocPaymentRowBrush"] = control, ["DocChequeRowBrush"] = control,
                ["DocStockRowBrush"] = control, ["DocOrderRowBrush"] = control,
                ["TableSurfaceBrush"] = window, ["TableHeaderBrush"] = control,
                ["TableHeaderBorderBrush"] = border, ["TableHoverBrush"] = control,
                ["TableSelectedBrush"] = highlight, ["TableSelectedBorderBrush"] = highlight,
                ["PrimaryBrush"] = highlight, ["PrimaryDarkBrush"] = highlight,
                ["PrimaryLightBrush"] = window, ["AccentBrush"] = highlight,
                ["AccentDarkBrush"] = highlight, ["AccentLightBrush"] = window,
                ["ShellBackgroundBrush"] = window, ["ShellUnifiedLightBrush"] = window,
                ["ShellContentBackgroundBrush"] = window, ["SurfaceLightBrush"] = control,
                ["TextBrush"] = text, ["TextSecondaryBrush"] = text,
                ["TextDisabledBrush"] = gray, ["BorderLightBrush"] = border,
                ["BorderDarkBrush"] = text, ["ShellContentBorderBrush"] = border,
                ["FieldBorder"] = border, ["ShellMenuForegroundBrush"] = controlText,
                ["ShellRibbonBackgroundBrush"] = control, ["ShellRibbonBorderBrush"] = border,
                ["ShellRibbonForegroundBrush"] = controlText, ["ShellRibbonHoverBrush"] = highlight,
                ["ChromeHoverBrush"] = highlight, ["ChromePressedBrush"] = highlight,
                ["ShellStatusBarBackgroundBrush"] = control,
                ["ShellStatusBarForegroundBrush"] = controlText,
                ["EmptyStateBackgroundBrush"] = window, ["EmptyStateBorderBrush"] = border,
                ["SectionBorderBrush"] = border, ["DialogSurfaceBrush"] = window,
                ["ScrollThumbBrush"] = control, ["ScrollThumbHoverBrush"] = highlight,
                ["ScrollThumbPressedBrush"] = highlight
            };
        }

        private static void ApplyHighContrastTheme(System.Windows.Application app)
        {
            foreach (var (key, brush) in HighContrastBrushes())
                app.Resources[key] = brush;
            foreach (var dictionary in app.Resources.MergedDictionaries)
            {
                foreach (var key in dictionary.Keys.OfType<string>().ToArray())
                {
                    if (key.StartsWith("ScheduleTint", StringComparison.Ordinal))
                        app.Resources[key] = SystemColors.WindowBrush;
                    else if (key.StartsWith("TableHeader", StringComparison.Ordinal) &&
                             key.EndsWith("Brush", StringComparison.Ordinal))
                        app.Resources[key] = SystemColors.ControlBrush;
                }
            }
        }

        // ============================================================
        // PUBLIC ACCENT INFORMATION
        // ============================================================

        // The seven color themes offered beside Default and Dark
        // in Options/Appearance (owner 2026-12-30). Slate is the
        // default appearance itself, so it is not repeated here.
        public static IReadOnlyList<AccentInfo> AvailableAccents =>
            Palettes
                .Where(x => !string.Equals(x.Key, "slate", StringComparison.OrdinalIgnoreCase))
                .Select(x => new AccentInfo
                {
                    Key = x.Key,
                    Display = x.Value.Display,
                    Primary = x.Value.Primary
                })
                .ToList();

        public string GetCurrentAccent()
        {
            return _accentKey;
        }

        // ============================================================
        // INITIALIZATION
        // ============================================================

        /// <summary>
        /// Loads the central visual identity and restores
        /// the saved accent.
        /// </summary>
        public void Initialize()
        {
            LoadVisuId();
            ApplySavedAccent();
            ApplySavedTheme();
            RegisterSystemThemeListener();
            RegisterGlobalWindowCoverage();
        }

        // ============================================================
        // GLOBAL WINDOW COVERAGE (new look, full windows)
        //
        // BaseWin windows and constructor-ApplyWindow windows are
        // covered at construction. Plain "new Window" dialogs are
        // covered here: one class handler applies the same central
        // window treatment at Loaded, so no window family keeps a
        // pre-refresh chrome. Transparent windows (splash, toasts)
        // and the RibbonWindow shell are skipped: the splash keeps
        // its transparent form on central tokens, and MWin keeps
        // its own shell template on central shell tokens.
        // ============================================================

        private static bool _globalWindowCoverageRegistered;

        private static void RegisterGlobalWindowCoverage()
        {
            if (_globalWindowCoverageRegistered)
                return;
            _globalWindowCoverageRegistered = true;
            EventManager.RegisterClassHandler(
                typeof(Window),
                FrameworkElement.LoadedEvent,
                new RoutedEventHandler(OnAnyWindowLoaded),
                handledEventsToo: true);
        }

        private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (sender is not Window window)
                return;
            try
            {
                if (window is RibbonWindow || window.AllowsTransparency)
                    return;
                lock (WindowBehaviorLock)
                {
                    if (AttachedWindows.Contains(window))
                        return;
                }
                ApplyWindow(window);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "VisuId.OnAnyWindowLoaded");
                // Coverage must never prevent a window from opening.
            }
        }

        /// <summary>
        /// Loads Themes/VisuId.xaml as the central application
        /// visual identity dictionary.
        ///
        /// Existing visual identity dictionaries are removed first.
        /// </summary>
        public static void LoadVisuId()
        {
            var app = System.Windows.Application.Current;

            if (app == null)
                return;

            var merged = app.Resources.MergedDictionaries;

            ResourceDictionary? current = null;

            foreach (var dictionary in merged)
            {
                if (dictionary.Contains("ThemeName"))
                {
                    current = dictionary;
                    break;
                }
            }

            if (current != null)
                merged.Remove(current);

            merged.Insert(
                0,
                CreateVisuIdDictionary());
        }

        /// <summary>
        /// Creates the central visual identity resource dictionary.
        /// </summary>
        private static ResourceDictionary CreateVisuIdDictionary()
        {
            return new ResourceDictionary
            {
                Source = new Uri(
                    VisuIdUri,
                    UriKind.Absolute)
            };
        }

        // ============================================================
        // CENTRAL WINDOW ENTRY POINT
        // ============================================================

        /// <summary>
        /// Applies the centralized ShouTech visual identity
        /// and common window behavior.
        ///
        /// Normal window example:
        ///
        ///     public DatWin()
        ///     {
        ///         InitializeComponent();
        ///         VisuId.ApplyWindow(this);
        ///     }
        ///
        /// RibbonWindow instances such as MWin are handled
        /// differently so their application shell is preserved.
        /// </summary>
        public static void ApplyWindow(Window window)
		{
			ArgumentNullException.ThrowIfNull(window);

			EnsureVisualIdentityLoaded();

			// Windows 11 DWM chrome (rounded corners + Mica), best effort.
			Win11Chrome.Apply(window);

			// Every child window inherits the main application language direction.
			LangDirSv.ApplyToWindow(window, ShellContext.LanguageCode);

			ApplyWindowStyle(window);
			ApplyWindowRendering(window);
			ApplyNativeCaption(window);
			AttachWindowBehavior(window);

			// Re-apply direction AFTER the style/template is applied so the
			// inherited FlowDirection reaches the chrome's visual tree.
			// (The chrome template must NOT pin FlowDirection locally — see
			//  VisuId.xaml — otherwise this call cannot fix the title bar.)
			LangDirSv.ApplyToWindow(window, ShellContext.LanguageCode);

			// Confirm again once the visual tree is built, to cover
			// the case where the user changes language after opening.
			window.Dispatcher.BeginInvoke(
				System.Windows.Threading.DispatcherPriority.Loaded,
				new Action(() =>
				{
					try
					{
						LangDirSv.ApplyToWindow(window, ShellContext.LanguageCode);
						ApplyTextAlignment(window);
					}
					catch (Exception exL278) {
						AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL278, "VisuId.ApplyWindow"); }
				}));
		}

        // ============================================================
        // VISUAL IDENTITY LOADING
        // ============================================================

        private static void EnsureVisualIdentityLoaded()
        {
            var app = System.Windows.Application.Current;

            if (app == null)
                return;

            bool exists =
                app.Resources.MergedDictionaries
                    .Any(x => x.Contains("ThemeName"));

            if (exists)
                return;

            app.Resources.MergedDictionaries.Insert(
                0,
                CreateVisuIdDictionary());
        }

        // ============================================================
        // CENTRAL WINDOW STYLE
        // ============================================================

        private static void ApplyWindowStyle(Window window)
        {
            /*
             * IMPORTANT:
             *
             * MWin is a RibbonWindow and owns the complete
             * application shell:
             *
             * - title bar
             * - menu
             * - toolbar
             * - ribbon
             * - content
             * - status bar
             *
             * Applying VisuWindowStyle to it would replace its
             * ControlTemplate and therefore replace its entire
             * visual tree.
             *
             * Therefore RibbonWindow instances receive only the
             * central visual properties and keep their own template.
             */

            if (window is RibbonWindow)
            {
                ApplyShellVisualProperties(window);
                return;
            }

            /*
             * Normal ShouTech windows receive the complete
             * centralized VisuWindowStyle. A window-local Style
             * (set in XAML or code, e.g. ComWin/LogWin) is
             * respected; every other window — implicit style or
             * none — takes the central template so the whole
             * program shares one window chrome.
             */

            var styleSource = DependencyPropertyHelper.GetValueSource(
                window, FrameworkElement.StyleProperty);
            if (styleSource.BaseValueSource != BaseValueSource.Local &&
                window.TryFindResource("VisuWindowStyle") is Style)
            {
                window.SetResourceReference(
                    FrameworkElement.StyleProperty, "VisuWindowStyle");
            }

            ApplyShellVisualProperties(window);
        }

        // ============================================================
        // CENTRAL BASIC VISUAL PROPERTIES
        // ============================================================

        private static void ApplyShellVisualProperties(Window window)
        {
            /*
             * Central typography — governed by Options -> Font
             * (OPTWIN_SECTIONS §3.1): the stored per-user family and
             * size apply to EVERY window through this single point;
             * the theme resources remain the fallback when no family
             * is chosen. A preference-load failure degrades to the
             * historic resource behaviour, never to a broken window.
             */

            string? prefFamily = null;
            var prefSize = 0d;
            try
            {
                var pref = UsrPref.Load();
                prefFamily = pref.FontFamily;
                prefSize = pref.FontSize;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "VisuId.ApplyShellVisualProperties.Prefs");
            }

            if (!string.IsNullOrWhiteSpace(prefFamily))
            {
                window.FontFamily = new FontFamily(prefFamily);
            }
            else if (window.FontFamily == null)
            {
                window.FontFamily =
                    FindResource(
                        window,
                        "ApplicationFontFamily",
                        new FontFamily("Segoe UI"));
            }

            // The historic stored default (13) predates the owner's
            // 11pt content scale: treat it as "no explicit choice"
            // and use the token; a size the user actually picked in
            // Options (any other stored value) still governs.
            // ComWin/LogWin/MWin name the startup token explicitly;
            // it carries the same 11pt base size.
            if (IsStartupDialogWindow(window))
            {
                window.FontSize =
                    FindResource(
                        window,
                        "StartupDialogFontSize",
                        13d);
            }
            else if (prefSize > 0 && Math.Abs(prefSize - 13d) > 0.01)
            {
                window.FontSize = prefSize;
            }
            else if (IsStartupShellWindow(window))
            {
                window.FontSize =
                    FindResource(
                        window,
                        "StartupShellFontSize",
                        11d);
            }
            else
            {
                window.FontSize =
                    FindResource(
                        window,
                        "ApplicationFontSize",
                        11d);
            }

            /*
             * Do not overwrite explicitly assigned
             * window background/foreground values.
             */

            HookCompactFields(window);

            if (window.Background == null)
            {
                window.Background =
                    FindResource(
                        window,
                        "BackgroundBrush",
                        Brushes.White);
            }

            if (window.Foreground == null)
            {
                window.Foreground =
                    FindResource(
                        window,
                        "TextPrimary",
                        Brushes.Black);
            }
        }

        // ============================================================
        // CENTRAL COMPACT FIELDS (non-BaseWin windows)
        // ============================================================

        /// <summary>
        /// Startup-chain windows (LogWin, StpWiz, ComWin, Lang) do
        /// not derive from BaseWin, so BaseWin's compact-field pass
        /// never reaches their window-local field styles. This pass
        /// applies the same contract centrally at Loaded: FieldHeight
        /// (MultilineFieldHeight for multi-line fields), FieldFontSize
        /// and tight inside padding on every input outside a
        /// DataGrid. BaseWin windows already ran the identical pass;
        /// re-applying it is idempotent. The POS touch surface is
        /// the named exception.
        /// </summary>
        private static readonly HashSet<Window> CompactFieldHookedWindows = new();

        private static void HookCompactFields(Window window)
        {
            var name = window.GetType().Name;
            if (name is "PosWin" or "PosCheckoutWin")
                return;
            if (window.IsLoaded)
            {
                ApplyCompactFields(window);
                return;
            }
            lock (CompactFieldHookedWindows)
            {
                if (!CompactFieldHookedWindows.Add(window))
                    return;
            }
            RoutedEventHandler? handler = null;
            handler = (_, _) =>
            {
                window.Loaded -= handler;
                lock (CompactFieldHookedWindows)
                {
                    CompactFieldHookedWindows.Remove(window);
                }
                // Man 2026-12-25: ribbon windows appeared gray for
                // ~1s. This full-tree walk must not run inside
                // Loaded before first render/activation; queue it
                // at Background so the window opens active first.
                window.Dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Background,
                    new Action(() =>
                    {
                        if (window.IsLoaded)
                            ApplyCompactFields(window);
                    }));
            };
            window.Loaded += handler;
        }

        private static bool IsStartupDialogWindow(Window window) =>
            window.GetType().Name is "ComWin" or "LogWin" or "Lang";

        private static bool IsStartupShellWindow(Window window) =>
            window.GetType().Name is "ComWin" or "LogWin" or "MWin";

        private static void ApplyCompactFields(Window window)
        {
            // Compact-field contract first; the scale pass runs
            // after it (below) so the measured dynamic minimum
            // (font + language) is the final word on field height.
            var startupFields = IsStartupDialogWindow(window);
            var pending = new Stack<(DependencyObject Node, bool InsideDataGrid)>();
            pending.Push((window, false));
            while (pending.Count > 0)
            {
                var (current, insideDataGrid) = pending.Pop();
                var childInsideDataGrid = insideDataGrid || current is DataGrid;
                if (startupFields && !insideDataGrid &&
                    current is Button startupButton &&
                    startupButton.TemplatedParent == null)
                {
                    startupButton.MinHeight = Math.Max(startupButton.MinHeight, 28);
                    startupButton.FontSize = ResolveMetric("StartupDialogFontSize", 11);
                }
                if (!insideDataGrid &&
                    current is FrameworkElement element &&
                    element.TemplatedParent == null &&
                    element is TextBox or ComboBox or DatePicker or PasswordBox)
                {
                    element.ClearValue(FrameworkElement.MaxHeightProperty);
                    var multiline = element is TextBox textBox && textBox.AcceptsReturn;
                    // Dynamic minimum only (owner 2026-12-25); the
                    // scale pass measures the real font/language.
                    if (multiline)
                        element.SetResourceReference(FrameworkElement.HeightProperty,
                            startupFields ? "StartupMultilineFieldHeight" : "MultilineFieldHeight");
                    else
                        element.ClearValue(FrameworkElement.HeightProperty);
                    element.SetResourceReference(FrameworkElement.MinHeightProperty,
                        startupFields
                            ? multiline ? "StartupMultilineFieldHeight" : "StartupFieldHeight"
                            : multiline ? "MultilineFieldHeight" : "FieldHeight");
                    var grandTotal = element.Style is not null &&
                        ReferenceEquals(element.Style, window.TryFindResource("VisuGrandTotalStyle"));
                    element.SetResourceReference(Control.FontSizeProperty,
                        grandTotal ? "TitleFontSize" : startupFields ? "StartupDialogFontSize" : "FieldFontSize");
                    if (element is Control control)
                        control.Padding = startupFields
                            ? element is DatePicker
                                ? new Thickness(8, 0, 2, 0)
                                : new Thickness(8, 0, 8, 0)
                            : element is DatePicker
                                ? new Thickness(3, 0, 1, 0)
                                : new Thickness(3, 0, 3, 0);
                }
                var childCount = VisualTreeHelper.GetChildrenCount(current);
                for (var i = childCount - 1; i >= 0; i--)
                    pending.Push((VisualTreeHelper.GetChild(current, i), childInsideDataGrid));
            }

            UiScaleSvc.ApplyWindow(window);

        }

        // ============================================================
        // CENTRAL TEXT ALIGNMENT
        //
        // Owner defect (2026-12-02): Arabic labels and field text did
        // not consistently stick to the reading-start edge even
        // though the central styles consume the LangDirSv alignment
        // resources. The styles remain the contract for popups and
        // templates; this pass makes the same contract hold on the
        // live window tree by binding start alignment to the
        // window's FlowDirection. The binding re-evaluates on a live
        // language switch. Deliberate centered values, LTR-content
        // fields, and numeric right alignment inside schedules are
        // preserved; a local Left value in an RTL window is rebound
        // because it is the direction/alignment conflict itself.
        // ============================================================

        private sealed class TextStartAlignmentConverter : IMultiValueConverter, IValueConverter
        {
            public static readonly TextStartAlignmentConverter Instance = new();

            public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
            {
                var windowFlow = values.Length > 0 && values[0] is FlowDirection wf
                    ? wf : FlowDirection.LeftToRight;
                var elementFlow = values.Length > 1 && values[1] is FlowDirection ef
                    ? ef : windowFlow;

                // If an element keeps LTR coordinates inside an RTL window,
                // start-side visual alignment on screen is TextAlignment.Right.
                // Otherwise WPF already mirrors Left to visual RIGHT under RTL.
                return windowFlow == FlowDirection.RightToLeft && elementFlow == FlowDirection.LeftToRight
                    ? TextAlignment.Right
                    : TextAlignment.Left;
            }

            public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
                throw new NotSupportedException();

            public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                TextAlignment.Left;

            public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }

        private sealed class ContentStartAlignmentConverter : IMultiValueConverter, IValueConverter
        {
            public static readonly ContentStartAlignmentConverter Instance = new();

            public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
            {
                var windowFlow = values.Length > 0 && values[0] is FlowDirection wf
                    ? wf : FlowDirection.LeftToRight;
                var elementFlow = values.Length > 1 && values[1] is FlowDirection ef
                    ? ef : windowFlow;

                return windowFlow == FlowDirection.RightToLeft && elementFlow == FlowDirection.LeftToRight
                    ? HorizontalAlignment.Right
                    : HorizontalAlignment.Left;
            }

            public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture) =>
                throw new NotSupportedException();

            public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                HorizontalAlignment.Left;

            public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
                throw new NotSupportedException();
        }

        public static void ApplyTextAlignment(Window window)
        {
            ArgumentNullException.ThrowIfNull(window);

            // Traverse BOTH trees: the visual tree alone misses
            // collapsed panels, not-yet-realized tab content and
            // code-built logical children, which is how an RTL window
            // kept LTR-aligned text in surfaces the pass never reached.
            var visited = new HashSet<DependencyObject>();
            var pending = new Stack<(DependencyObject Node, bool InsideDataGrid)>();
            pending.Push((window, false));
            while (pending.Count > 0)
            {
                var (current, insideDataGrid) = pending.Pop();
                if (!visited.Add(current))
                    continue;
                var childInsideDataGrid = insideDataGrid || current is DataGrid;

                if (current is FrameworkElement element &&
                    (element.TemplatedParent == null ||
                     (insideDataGrid && element is TextBlock or TextBox)))
                {
                    switch (element)
                    {
                        case TextBlock textBlock:
                            BindStartTextAlignment(textBlock, TextBlock.TextAlignmentProperty, window, insideDataGrid);
                            break;
                        case TextBox textBox:
                            BindStartTextAlignment(textBox, TextBox.TextAlignmentProperty, window, insideDataGrid);
                            break;
                        case PasswordBox passwordBox:
                            BindStartContentAlignment(passwordBox, window, insideDataGrid);
                            break;
                        case ComboBox comboBox:
                            BindStartContentAlignment(comboBox, window, insideDataGrid);
                            BindStartTextAlignment(comboBox, TextBlock.TextAlignmentProperty, window, insideDataGrid);
                            break;
                        case DatePicker datePicker:
                            BindStartContentAlignment(datePicker, window, insideDataGrid);
                            break;
                        case CheckBox checkBox:
                            BindStartContentAlignment(checkBox, window, insideDataGrid);
                            BindStartTextAlignment(checkBox, TextBlock.TextAlignmentProperty, window, insideDataGrid);
                            break;
                        case RadioButton radioButton:
                            BindStartContentAlignment(radioButton, window, insideDataGrid);
                            BindStartTextAlignment(radioButton, TextBlock.TextAlignmentProperty, window, insideDataGrid);
                            break;
                        case Label label:
                            BindStartContentAlignment(label, window, insideDataGrid);
                            break;
                        case DataGridColumnHeader header:
                            BindStartContentAlignment(header, window, insideDataGrid);
                            BindStartTextAlignment(header, TextBlock.TextAlignmentProperty, window, insideDataGrid);
                            break;
                        case DataGridCell cell:
                            BindStartTextAlignment(cell, TextBlock.TextAlignmentProperty, window, insideDataGrid);
                            break;
                        case ListBoxItem or ListViewItem or TreeViewItem or ComboBoxItem or MenuItem or TabItem or System.Windows.Controls.Primitives.StatusBarItem:
                            StretchItemContent(element);
                            BindStartTextAlignment(element, TextBlock.TextAlignmentProperty, window, insideDataGrid);
                            break;
                    }
                }

                foreach (var child in AlignmentChildren(current))
                    pending.Push((child, childInsideDataGrid));
            }
        }

        private static IEnumerable<DependencyObject> AlignmentChildren(DependencyObject current)
        {
            var seen = new HashSet<DependencyObject>();
            if (current is Visual or System.Windows.Media.Media3D.Visual3D)
            {
                var childCount = VisualTreeHelper.GetChildrenCount(current);
                for (var i = childCount - 1; i >= 0; i--)
                {
                    var child = VisualTreeHelper.GetChild(current, i);
                    if (seen.Add(child))
                        yield return child;
                }
            }

            foreach (var child in LogicalTreeHelper.GetChildren(current))
            {
                if (child is DependencyObject dependencyObject && seen.Add(dependencyObject))
                    yield return dependencyObject;
            }
        }

        private static void BindStartTextAlignment(FrameworkElement element, DependencyProperty property, Window window, bool insideDataGrid)
        {
            if (!ShouldBindStartAlignment(element, property, window, insideDataGrid))
                return;

            var multi = new MultiBinding { Converter = TextStartAlignmentConverter.Instance };
            multi.Bindings.Add(new Binding(nameof(FrameworkElement.FlowDirection)) { Source = window });
            multi.Bindings.Add(new Binding(nameof(FrameworkElement.FlowDirection)) { Source = element });
            element.SetBinding(property, multi);
        }

        private static void BindStartContentAlignment(FrameworkElement element, Window window, bool insideDataGrid)
        {
            if (!ShouldBindStartAlignment(element, Control.HorizontalContentAlignmentProperty, window, insideDataGrid))
                return;

            var multi = new MultiBinding { Converter = ContentStartAlignmentConverter.Instance };
            multi.Bindings.Add(new Binding(nameof(FrameworkElement.FlowDirection)) { Source = window });
            multi.Bindings.Add(new Binding(nameof(FrameworkElement.FlowDirection)) { Source = element });
            element.SetBinding(Control.HorizontalContentAlignmentProperty, multi);
        }

        private static void StretchItemContent(FrameworkElement element)
        {
            var source = DependencyPropertyHelper.GetValueSource(
                element, Control.HorizontalContentAlignmentProperty);
            if (source.BaseValueSource != BaseValueSource.Local)
                element.SetValue(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch);
        }

        private static bool ShouldBindStartAlignment(FrameworkElement element, DependencyProperty property, Window window, bool insideDataGrid)
        {
            if (string.Equals(window.GetType().Name, "CalcW", StringComparison.Ordinal))
                return false;

            if (LangDirSv.GetPreserveLtr(element))
                return false;

            var value = element.GetValue(property);
            if (value is TextAlignment.Center or HorizontalAlignment.Center or HorizontalAlignment.Stretch)
                return false;

            // Direction-neutral numeric cells inside a DataGrid keep their
            // centered/right schedule alignment via FlowAlign.LtrContent.
            if (insideDataGrid && FlowAlign.GetLtrContent(element))
                return false;

            // Schedule numbers stay non-start-aligned in both directions.
            if (insideDataGrid && value is TextAlignment.Right or HorizontalAlignment.Right)
                return false;

            var source = DependencyPropertyHelper.GetValueSource(element, property);
            if (source.BaseValueSource == BaseValueSource.Local)
            {
                // Under RTL, a local Right value on an RTL-flowing element
                // double-mirrors onto the visual LEFT edge, and a local Left
                // value on an LTR-content element stays on the visual LEFT edge.
                // Rebind both to reading-start (visual RIGHT in Arabic).
                if (window.FlowDirection == FlowDirection.RightToLeft)
                {
                    return element.FlowDirection == FlowDirection.LeftToRight
                        ? value is TextAlignment.Left or HorizontalAlignment.Left
                        : value is TextAlignment.Right or HorizontalAlignment.Right;
                }

                return false;
            }

            if (window.FlowDirection != FlowDirection.RightToLeft &&
                value is TextAlignment.Right or HorizontalAlignment.Right)
                return false;

            return true;
        }

        // ============================================================
        // CENTRAL WINDOW RENDERING
        // ============================================================

        private static void ApplyWindowRendering(Window window)
        {
            window.UseLayoutRounding = true;
            window.SnapsToDevicePixels = true;

            RenderOptions.SetBitmapScalingMode(
                window,
                BitmapScalingMode.HighQuality);
        }

        // ============================================================
        // CENTRAL NATIVE CAPTION (Stage 11 owner rule)
        //
        // Custom-drawn title bars are cancelled. Every window uses
        // the native Windows caption: Windows libraries draw the
        // title and the minimize/maximize/close buttons, the
        // buttons sit opposite the language direction
        // (WS_EX_LAYOUTRTL via LangDirSv) and the title sits on
        // the opposite side from the buttons.
        // Normal windows: minimize/maximize/close. Startup windows
        // (splash/company/login/language/setup/about): close only.
        // Company management is a normal working window, not the
        // startup picker, so it keeps all three buttons.
        // ============================================================

        private static bool IsStartupCloseOnlyWindow(Window window)
        {
            if (window is IWindowMode mode &&
                string.Equals(mode.ModeKey, "Management", StringComparison.Ordinal))
                return false;
            return window.GetType().Name is
                "SplWin" or "ComWin" or "LogWin" or "Lang" or "StpWiz" or "AbtWin";
        }

        public static void ApplyNativeCaption(Window window)
        {
            ArgumentNullException.ThrowIfNull(window);

            // No WPF WindowChrome: it replaces the native caption.
            WindowChrome.SetWindowChrome(window, null);

            if (window.AllowsTransparency)
                window.AllowsTransparency = false;
            window.WindowStyle = WindowStyle.SingleBorderWindow;
            window.ResizeMode = IsStartupCloseOnlyWindow(window)
                ? ResizeMode.NoResize
                : ResizeMode.CanResize;

            CapWindowToWorkArea(window);
            LangDirSv.ApplyNativeCaptionDirection(window,
                window.FlowDirection == FlowDirection.RightToLeft);
        }

        /// <summary>
        /// No window may open larger than the usable screen: on a
        /// small display or high scaling the native caption and the
        /// bottom buttons stay reachable instead of clipping.
        /// </summary>
        private static void CapWindowToWorkArea(Window window)
        {
            var work = SystemParameters.WorkArea;
            if (work.Width <= 0 || work.Height <= 0)
                return;
            if (double.IsFinite(window.Width) && window.Width > work.Width)
                window.Width = work.Width;
            if (double.IsFinite(window.Height) && window.Height > work.Height)
                window.Height = work.Height;
            if (window.MinWidth > work.Width)
                window.MinWidth = work.Width;
            if (window.MinHeight > work.Height)
                window.MinHeight = work.Height;
        }

        // ============================================================
        // CENTRAL WINDOW BEHAVIOR
        // ============================================================

        private static readonly HashSet<Window> AttachedWindows = new();

        private static readonly object WindowBehaviorLock = new();

        private static void AttachWindowBehavior(Window window)
        {
            lock (WindowBehaviorLock)
            {
                if (AttachedWindows.Contains(window))
                    return;

                AttachedWindows.Add(window);
            }

            window.Closed += Window_Closed;
            window.StateChanged += Window_StateChanged;
            window.PreviewKeyDown += Window_PreviewKeyDown;
            if (window is not BaseWin)
                window.ContextMenuOpening += Window_ContextMenuOpening;

            // Derived constructors set size/ResizeMode after the base
            // constructor ran ApplyWindow; re-assert the native
            // caption contract once the handle exists, before show.
            window.SourceInitialized += (_, _) =>
            {
                try
                {
                    ApplyNativeCaption(window);
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex,
                        "VisuId.ApplyNativeCaption.SourceInitialized");
                }
            };
        }

        // Phenix right-mouse pattern for non-BaseWin windows (main,
        // startup, setup, vendor): Information on top, field editing,
        // Help. Existing menus preserved.
        private static void Window_ContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is not Window window || window is BaseWin) return;
            try
            {
                FrameworkElement? element = null;
                TextBox? textBox = null;
                for (var node = e.OriginalSource as DependencyObject;
                     node != null && node != window;
                     node = WpfTree.ParentOf(node))
                {
                    if (node is FrameworkElement fe)
                    {
                        element ??= fe;
                        if (fe.ContextMenu != null || fe is DataGrid or TreeView) return;
                    }
                    textBox ??= node as TextBox;
                }
                element ??= window;
                string T(string key, string fallback) => AppHost.Localization.GetString(key, fallback);
                var menu = new ContextMenu { FlowDirection = window.FlowDirection };
                void Add(string key, string fallback, Action action, bool enabled = true)
                {
                    var item = new MenuItem { Header = T(key, fallback), IsEnabled = enabled };
                    item.Click += (_, _) =>
                    {
                        try { action(); }
                        catch (Exception ex) { AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "VisuId.ContextMenu"); }
                    };
                    menu.Items.Add(item);
                }
                if (InfoContextHub.LastRef != null)
                {
                    Add("Context.Information", "Information", () => InfoWin.ShowLast(window));
                    menu.Items.Add(new Separator());
                }
                if (textBox != null)
                {
                    var editable = !textBox.IsReadOnly && textBox.IsEnabled;
                    Add("Context.Cut", "Cut", () => textBox.Cut(), editable && textBox.SelectionLength > 0);
                    Add("Context.Copy", "Copy", () => textBox.Copy(), textBox.SelectionLength > 0);
                    Add("Context.Paste", "Paste", () => textBox.Paste(), editable && Clipboard.ContainsText());
                    Add("Common.SelectAll", "Select All", () => { textBox.Focus(); textBox.SelectAll(); }, textBox.Text.Length > 0);
                    Add("Context.Clear", "Clear", () => { textBox.Clear(); textBox.Focus(); }, editable && textBox.Text.Length > 0);
                    menu.Items.Add(new Separator());
                }
                if (AppHost.Permissions.Has(PermCat.Help.View))
                    Add("Menu.Help", "Help", () => WindowActivator.ShowModeless(new HelpWin(), window));
                if (menu.Items.Count == 0) return;
                element.ContextMenu = menu;
                menu.PlacementTarget = element;
                menu.IsOpen = true;
                e.Handled = true;
                menu.Closed += (_, _) =>
                {
                    if (ReferenceEquals(element.ContextMenu, menu)) element.ContextMenu = null;
                };
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "VisuId.ContextMenuOpening");
            }
        }

        private static void Window_Closed(
            object? sender,
            EventArgs e)
        {
            if (sender is not Window window)
                return;

            window.StateChanged -= Window_StateChanged;
            window.PreviewKeyDown -= Window_PreviewKeyDown;
            window.Closed -= Window_Closed;

            lock (WindowBehaviorLock)
            {
                AttachedWindows.Remove(window);
            }
        }

        private static void Window_StateChanged(
            object? sender,
            EventArgs e)
        {
            if (sender is not Window window)
                return;

            /*
             * Central location for future responsive
             * window-state behavior.
             */
        }

        private static void Window_PreviewKeyDown(
            object? sender,
            KeyEventArgs e)
        {
            if (sender is not Window window)
                return;

            /*
             * F11:
             * Maximize / Restore.
             */

            if (e.Key == Key.F11)
            {
                ToggleMaximize(window);
                e.Handled = true;
            }
        }

        // ============================================================
        // PUBLIC WINDOW COMMANDS
        // ============================================================

        public static void Minimize(Window window)
        {
            if (window == null)
                return;

            window.WindowState =
                WindowState.Minimized;
        }

        public static void Maximize(Window window)
        {
            if (window == null)
                return;

            window.WindowState =
                WindowState.Maximized;
        }

        public static void Restore(Window window)
        {
            if (window == null)
                return;

            window.WindowState =
                WindowState.Normal;
        }

        public static void ToggleMaximize(Window window)
        {
            if (window == null)
                return;

            window.WindowState =
                window.WindowState == WindowState.Maximized
                    ? WindowState.Normal
                    : WindowState.Maximized;
        }

        public static void Close(Window window)
        {
            if (window == null)
                return;

            window.Close();
        }

        // ============================================================
        // ACCENT MANAGEMENT
        // ============================================================

        public void SetAccent(string key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return;

            key =
                key.Trim()
                    .ToLowerInvariant();

            if (!Palettes.ContainsKey(key))
                key = "slate";

            _accentKey = key;

            ApplyThemeInternal();

            try
            {
                var pref = UsrPref.Load();

                pref.AccentColor = key;

                pref.Save();
            }
            catch (Exception exL764)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL764, "VisuId.SetAccent");
                /*
                 * Accent persistence is non-critical.
                 */
            }

            AccentChanged?.Invoke(
                this,
                key);
        }

        public void ApplySavedAccent()
        {
            try
            {
                var pref = UsrPref.Load();

                var key =
                    string.IsNullOrWhiteSpace(
                        pref.AccentColor)
                            ? "slate"
                            : pref.AccentColor
                                .Trim()
                                .ToLowerInvariant();

                if (!Palettes.ContainsKey(key))
                    key = "slate";

                _accentKey = key;

                ApplyAccentInternal(key);
            }
            catch (Exception exL797)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL797, "VisuId.ApplySavedAccent");
                _accentKey = "slate";

                ApplyAccentInternal("slate");
            }
        }

        private static void ApplyAccentInternal(
            string key)
        {
            var app =
                System.Windows.Application.Current;

            if (app == null)
                return;

            if (!Palettes.TryGetValue(
                    key,
                    out var palette))
            {
                palette =
                    Palettes["slate"];
            }

            /*
             * Primary accent resources.
             */

            app.Resources["AccentPrimary"] =
                MakeBrush(palette.Primary);

            /*
             * The shell accent swatch (MWin quick access bar) binds
             * SolidColorBrush.Color to this Color resource; it must
             * track the accent or the swatch stays black.
             */

            app.Resources["ShellAccentColor"] =
                (Color)ColorConverter
                    .ConvertFromString(palette.Primary)!;

            app.Resources["AccentDark"] =
                MakeBrush(palette.Dark);

            app.Resources["AccentLight"] =
                MakeBrush(palette.Light);

            app.Resources["AccentHover"] =
                MakeBrush(palette.Hover);

            /*
             * Compatibility aliases.
             */

            app.Resources["PrimaryBrush"] =
                MakeBrush(palette.Primary);

            app.Resources["PrimaryDarkBrush"] =
                MakeBrush(palette.Dark);

            app.Resources["PrimaryLightBrush"] =
                MakeBrush(palette.Light);

            app.Resources["PrimaryTransparentBrush"] =
                MakeBrush(
                    palette.Primary,
                    0x1A);

            app.Resources["AccentBrush"] =
                MakeBrush(palette.Primary);

            app.Resources["AccentDarkBrush"] =
                MakeBrush(palette.Dark);

            app.Resources["AccentLightBrush"] =
                MakeBrush(palette.Light);

            /*
             * Semantic tokens derived from the accent (2026 design
             * system): templates reference these brushes, so they
             * must follow the accent exactly like AccentPrimary.
             */

            app.Resources["AccentSubtleBrush"] =
                MakeBrush(palette.Primary, 0x26);

            app.Resources["SurfaceSelectedBrush"] =
                MakeBrush(palette.Primary, 0x26);

            app.Resources["FocusRingBrush"] =
                MakeBrush(palette.Primary);

            app.Resources["FieldBorderFocusBrush"] =
                MakeBrush(palette.Primary);

            /*
             * Existing ShouTech shell compatibility.
             */

            app.Resources["ShellStatusBarBackgroundBrush"] =
                MakeBrush(palette.Primary);
        }

        // ============================================================
        // RESOURCE HELPERS
        // ============================================================

        private static T FindResource<T>(
            FrameworkElement element,
            string key,
            T fallback)
        {
            try
            {
                var value =
                    element.TryFindResource(key);

                if (value is T typed)
                    return typed;
            }
            catch (Exception exL908)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL908, "VisuId.ApplyAccentInternal");
                /*
                 * Resource lookup failure must never prevent
                 * a window from opening.
                 */
            }

            return fallback;
        }

        // ============================================================
        // BRUSH CREATION
        // ============================================================

        private static SolidColorBrush MakeBrush(
            string hex,
            byte alpha = 0xFF)
        {
            var color =
                (Color)ColorConverter
                    .ConvertFromString(hex)!;

            if (alpha != 0xFF)
            {
                color =
                    Color.FromArgb(
                        alpha,
                        color.R,
                        color.G,
                        color.B);
            }

            var brush =
                new SolidColorBrush(color);

            brush.Freeze();

            return brush;
        }

        // ============================================================
        // PALETTE MODEL
        // ============================================================

        private readonly record struct AccentPalette(
            string Primary,
            string Dark,
            string Light,
            string Hover,
            string Display);
    }
}
