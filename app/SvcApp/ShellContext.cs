using System;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using ShouTech.App.Configuration;

namespace ShouTech.App.Services;

/// <summary>
/// THE shell-context application point for every window in the application.
///
/// Professional ERPs propagate the shell's live context to every window:
/// language + direction, company, theme + accent, currency and number/date
/// formats, and the current user/session. This class is the single routine
/// that applies that context, and it is invoked for EVERY window from
/// exactly two places:
///
///   1. <see cref="App"/>'s global Window.Loaded class handler — covers
///      every window class, including the ones that derive from
///      System.Windows.Window directly (shell, splash, login, company
///      picker, setup wizard, preferences, data tools...).
///   2. <see cref="Views.BaseWin"/> — the base class of all secondary
///      windows, which additionally re-applies on live language changes.
///
/// Rules enforced here:
///   * Every value is resolved AT CALL TIME from the central holders
///     (App.CurrentLanguageCode / LocSvc, AppState, UsrPref freshly loaded,
///     AppHost.Visual). Nothing is cached at application startup and
///     nothing is hardcoded per window, so a window opened after the user
///     switched language, accent, or company sees the NEW context.
///   * Company data context: the connection-bound AppHost services
///     (Journal, Projects, Assets, Reconciliation, AccountingStructure,
///     DatabaseHealth) are recreated by AppHost.RebindDatabaseContext()
///     whenever the shell switches company (ComWin calls it right after
///     rewriting the runtime connection), and all other services resolve
///     DatabaseRuntime.GetConnectionString() per call — so no window can
///     keep reading the previous company's database after a switch.
///   * Live updates for already-open windows: direction is re-applied by
///     App.SetApplicationLanguage (LangDirSv.ApplyToAllWindows) and by
///     BaseWin's LanguageChanged hook; accent/theme propagate through the
///     application-level resources that ApplyAccentInternal replaces
///     (every DynamicResource consumer updates in place). The attached
///     stamps below are refreshed on both events so a window's recorded
///     context is never stale either. Windows that snapshot brushes in
///     code at construction time (VisuId.ResolveBrushResource) keep the
///     accent they were opened with until reopened — see
///     docs/WinFieldAudit.md for the per-window classification.
/// </summary>
public static class ShellContext
{
    // ================================================================
    //  Attached context stamps (what the window was opened under;
    //  refreshed centrally when language/accent changes live)
    // ================================================================

    public static readonly DependencyProperty CompanyCodeProperty =
        DependencyProperty.RegisterAttached(
            "CompanyCode", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty LanguageCodeProperty =
        DependencyProperty.RegisterAttached(
            "LanguageCode", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty AccentKeyProperty =
        DependencyProperty.RegisterAttached(
            "AccentKey", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty CurrencyCodeProperty =
        DependencyProperty.RegisterAttached(
            "CurrencyCode", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty UserIdProperty =
        DependencyProperty.RegisterAttached(
            "UserId", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty DatabaseProviderProperty =
        DependencyProperty.RegisterAttached(
            "DatabaseProvider", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty DatabaseFingerprintProperty =
        DependencyProperty.RegisterAttached(
            "DatabaseFingerprint", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty CompanyDisplayNameProperty =
        DependencyProperty.RegisterAttached(
            "CompanyDisplayName", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty UserDisplayNameProperty =
        DependencyProperty.RegisterAttached(
            "UserDisplayName", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty ThemeNameProperty =
        DependencyProperty.RegisterAttached(
            "ThemeName", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty FlowDirectionProperty =
        DependencyProperty.RegisterAttached(
            "FlowDirection", typeof(FlowDirection), typeof(ShellContext),
            new PropertyMetadata(FlowDirection.LeftToRight));

    public static readonly DependencyProperty DateFormatProperty =
        DependencyProperty.RegisterAttached(
            "DateFormat", typeof(string), typeof(ShellContext),
            new PropertyMetadata(null));

    public static readonly DependencyProperty DecimalPlacesProperty =
        DependencyProperty.RegisterAttached(
            "DecimalPlaces", typeof(int), typeof(ShellContext),
            new PropertyMetadata(2));

    public static string? GetCompanyCode(DependencyObject obj) =>
        (string?)obj.GetValue(CompanyCodeProperty);

    public static void SetCompanyCode(DependencyObject obj, string? value) =>
        obj.SetValue(CompanyCodeProperty, value);

    public static string? GetLanguageCode(DependencyObject obj) =>
        (string?)obj.GetValue(LanguageCodeProperty);

    public static void SetLanguageCode(DependencyObject obj, string? value) =>
        obj.SetValue(LanguageCodeProperty, value);

    public static string? GetAccentKey(DependencyObject obj) =>
        (string?)obj.GetValue(AccentKeyProperty);

    public static void SetAccentKey(DependencyObject obj, string? value) =>
        obj.SetValue(AccentKeyProperty, value);

    public static string? GetCurrencyCode(DependencyObject obj) =>
        (string?)obj.GetValue(CurrencyCodeProperty);

    public static void SetCurrencyCode(DependencyObject obj, string? value) =>
        obj.SetValue(CurrencyCodeProperty, value);

    public static string? GetUserId(DependencyObject obj) =>
        (string?)obj.GetValue(UserIdProperty);

    public static void SetUserId(DependencyObject obj, string? value) =>
        obj.SetValue(UserIdProperty, value);

    public static string? GetDatabaseProvider(DependencyObject obj) =>
        (string?)obj.GetValue(DatabaseProviderProperty);

    public static void SetDatabaseProvider(DependencyObject obj, string? value) =>
        obj.SetValue(DatabaseProviderProperty, value);

    public static string? GetDatabaseFingerprint(DependencyObject obj) =>
        (string?)obj.GetValue(DatabaseFingerprintProperty);

    public static void SetDatabaseFingerprint(DependencyObject obj, string? value) =>
        obj.SetValue(DatabaseFingerprintProperty, value);

    public static string? GetCompanyDisplayName(DependencyObject obj) =>
        (string?)obj.GetValue(CompanyDisplayNameProperty);

    public static void SetCompanyDisplayName(DependencyObject obj, string? value) =>
        obj.SetValue(CompanyDisplayNameProperty, value);

    public static string? GetUserDisplayName(DependencyObject obj) =>
        (string?)obj.GetValue(UserDisplayNameProperty);

    public static void SetUserDisplayName(DependencyObject obj, string? value) =>
        obj.SetValue(UserDisplayNameProperty, value);

    public static string? GetThemeName(DependencyObject obj) =>
        (string?)obj.GetValue(ThemeNameProperty);

    public static void SetThemeName(DependencyObject obj, string? value) =>
        obj.SetValue(ThemeNameProperty, value);

    public static FlowDirection GetFlowDirection(DependencyObject obj) =>
        (FlowDirection)obj.GetValue(FlowDirectionProperty);

    public static void SetFlowDirection(DependencyObject obj, FlowDirection value) =>
        obj.SetValue(FlowDirectionProperty, value);

    public static string? GetDateFormat(DependencyObject obj) =>
        (string?)obj.GetValue(DateFormatProperty);

    public static void SetDateFormat(DependencyObject obj, string? value) =>
        obj.SetValue(DateFormatProperty, value);

    public static int GetDecimalPlaces(DependencyObject obj) =>
        (int)obj.GetValue(DecimalPlacesProperty);

    public static void SetDecimalPlaces(DependencyObject obj, int value) =>
        obj.SetValue(DecimalPlacesProperty, value);

    // ================================================================
    //  Live snapshot — resolved fresh from the central holders on
    //  every read; never cached.
    // ================================================================

    /// <summary>Current UI language code (en/ar/fr/tr) from the shell.
    /// The localization service's live language wins: it is what the
    /// strings on screen actually follow, so direction can never lag
    /// behind a language switch that reached the string catalog first
    /// (the invoice-header RTL defect of 2026-12-01: Options switched
    /// the catalog to Arabic while direction still resolved the stale
    /// startup code and every window stayed LTR).</summary>
    public static string LanguageCode => LangDirSv.GetEffectiveLanguageCode();

    /// <summary>True when the current language is a right-to-left one.</summary>
    public static bool IsRtl => LangDirSv.IsRtl(LanguageCode);

    /// <summary>Active company code (empty before a company is selected).</summary>
    public static string CompanyCode => AppState.CurrentCompanyCode ?? string.Empty;

    /// <summary>Active company display name.</summary>
    public static string CompanyDisplayName => AppState.CurrentCompanyDisplayName;

    /// <summary>Open company currency (companies.currency_code via
    /// CoCcy) — never a user preference (Man 2026-12-30, 2.11).</summary>
    public static string CurrencyCode => CoCcy.Code();

    /// <summary>Preferred date format pattern from the user preferences.</summary>
    public static string DateFormat => UsrPref.Load().DateFormat;

    /// <summary>Preferred decimal places from the user preferences.</summary>
    public static int DecimalPlaces => UsrPref.Load().DecimalPlaces;

    /// <summary>Current accent key from the visual identity service.</summary>
    public static string AccentKey =>
        AppHost.Visual?.GetCurrentAccent() ?? UsrPref.Load().AccentColor;

    /// <summary>Current theme name from the user preferences.</summary>
    public static string ThemeName => UsrPref.Load().Theme;

    /// <summary>Display name of the signed-in user (empty when signed out).</summary>
    public static string CurrentUserName => AppState.CurrentUser?.FullName ?? string.Empty;

    /// <summary>Stable user identity for the active authenticated session.</summary>
    public static string CurrentUserId => AppState.CurrentUser?.Username ?? string.Empty;

    /// <summary>Database provider selected by the active company.</summary>
    public static string ActiveDatabaseProvider
    {
        get
        {
            try { return DatabaseRuntime.IsPostgreSql() ? "postgresql" : "sqlite"; }
            catch { return string.Empty; }
        }
    }

    /// <summary>
    /// Non-reversible fingerprint of the active connection string. It lets
    /// diagnostics verify that every open window is stamped for the same
    /// database without exposing credentials or the connection string.
    /// </summary>
    public static string ActiveDatabaseFingerprint
    {
        get
        {
            try
            {
                var connectionString = DatabaseRuntime.GetConnectionString();
                if (string.IsNullOrWhiteSpace(connectionString))
                    return string.Empty;

                return Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(connectionString.Trim())));
            }
            catch (Exception ex)
            {
                AppHost.Logging?.LogError("ShellContext", "Active database fingerprint could not be resolved", ex);
                return string.Empty;
            }
        }
    }

    // ================================================================
    //  THE central routine
    // ================================================================

    /// <summary>
    /// Applies the shell's CURRENT context to a window: flow direction and
    /// alignment resources from the current language, plus the context
    /// stamps. Theme/accent need no per-window push — they live in the
    /// application resources (VisuId) and reach every window through
    /// DynamicResource; VisuId.ApplyWindow (called by window constructors
    /// and BaseWin) remains the styling entry point.
    /// Safe to call repeatedly and on any window class.
    /// </summary>
    public static void ApplyToWindow(Window window, bool remeasureFields = false)
    {
        if (window is null)
            return;

        var activeLang = LanguageCode;
        var mainWindow = System.Windows.Application.Current?.MainWindow;
        if (mainWindow is not null && !ReferenceEquals(window, mainWindow) &&
            mainWindow.FontFamily is not null)
            window.FontFamily = mainWindow.FontFamily;

        // Language is application-wide. Never let a stale attached stamp on
        // the main window override the live localization catalog.
        LangDirSv.ApplyToWindow(window, activeLang);
        // Owner metric 2026-12-25/26: fields 24 in Arabic, 22
        // otherwise at 11pt; table rows/headers 22 at the 11pt
        // bold base in every language, growing with font/text.
        var arabic = activeLang.StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        // Aliases move with FieldHeight: a window resource that
        // only overrode FieldHeight left AppTextInputHeight /
        // AppComboBoxHeight pinned at the theme 22, clipping
        // Arabic text in styles consuming the aliases.
        window.Resources["FieldHeight"] = arabic ? 24d : 22d;
        window.Resources["AppTextInputHeight"] = arabic ? 24d : 22d;
        window.Resources["AppComboBoxHeight"] = arabic ? 24d : 22d;
        window.Resources["TableRowHeight"] = 22d;
        window.Resources["TableHeaderHeight"] = 22d;
        window.Resources["StartupFieldHeight"] = arabic ? 24d : 22d;
        window.Resources["MultilineFieldHeight"] = arabic ? 46d : 42d;
        window.Resources["StartupMultilineFieldHeight"] = arabic ? 72d : 68d;
        // Buttons fit their text only (owner 2026-12-23/25):
        // Arabic 24, non-Arabic 22 — same base as fields.
        window.Resources["PrimaryButtonHeight"] = arabic ? 24d : 22d;
        window.Resources["SecondaryButtonHeight"] = arabic ? 24d : 22d;
        window.Resources["ControlHeight"] = arabic ? 24d : 22d;
        window.Resources["SmallControlHeight"] = arabic ? 24d : 22d;
        window.Resources["LargeControlHeight"] = arabic ? 24d : 22d;
        window.Resources["IconButtonSize"] = arabic ? 24d : 22d;

        // Startup windows (ComWin/LogWin) do not derive from BaseWin,
        // so BaseWin's alignment re-run never reaches them. The shell
        // context point is the one routine every window passes through
        // at Loaded; run the central sense-and-flip + start-alignment pass
        // so RTL geometry, popups, and text align right consistently.
        LangDirSv.SenseAndFlipWindow(window, "ShellContext.ApplyToWindow");
        VisuId.ApplyTextAlignment(window);
        // Live language/font change: re-measure field heights so
        // they suit the new text metrics (owner 2026-12-25).
        if (remeasureFields && window.IsLoaded)
            UiScaleSvc.ApplyWindow(window);

        Stamp(window);
        EnsureLiveSubscriptions();
    }

    /// <summary>Records the current context on the window (attached stamps).</summary>
    public static void Stamp(Window window)
    {
        if (window is null)
            return;

        SetCompanyCode(window, CompanyCode);
        SetCompanyDisplayName(window, CompanyDisplayName);
        SetLanguageCode(window, LanguageCode);
        SetFlowDirection(window, window.FlowDirection);
        SetThemeName(window, ThemeName);
        SetAccentKey(window, AccentKey);
        SetCurrencyCode(window, CurrencyCode);
        SetDateFormat(window, DateFormat);
        SetDecimalPlaces(window, DecimalPlaces);
        SetUserId(window, CurrentUserId);
        SetUserDisplayName(window, CurrentUserName);
        SetDatabaseProvider(window, ActiveDatabaseProvider);
        SetDatabaseFingerprint(window, ActiveDatabaseFingerprint);
    }

    /// <summary>
    /// Refreshes the context stamps of every open window. Called centrally
    /// when the language, alignment command, or accent changes so the
    /// recorded context of already-open windows stays truthful.
    /// </summary>
    public static void RestampAllOpenWindows()
    {
        var app = System.Windows.Application.Current;
        if (app is null)
            return;

        foreach (Window window in app.Windows)
        {
            try { Stamp(window); }
            catch (Exception ex) { AppHost.Logging?.LogError("ShellContext", "Context restamp failed for an open window", ex); }
        }
    }

    /// <summary>
    /// Synchronizes all open internal windows with the main shell window
    /// (company, user, theme, accent, language, flow direction, currency,
    /// date/decimal formats, and database identity).
    /// </summary>
    private static string? _lastSyncKey;
    private static DateTime _lastSyncUtc;

    public static void SyncAllInternalWindowsWithMainWindow(Window? mainWindow = null)
    {
        var app = System.Windows.Application.Current;
        if (app is null)
            return;

        // One language switch reached this sync four times
        // (LanguageChanged, the main window's own handler,
        // App.SetApplicationLanguage, AlignmentCommanded), each
        // re-running sense-and-flip + text-alignment + field
        // re-measure over every open window — the live freeze
        // report of 2026-12-31. The first sync already applied
        // the live context; identical repeats inside the same
        // switch are skipped. A real context change (language,
        // theme, accent, company, user) changes the key.
        var syncKey = string.Join("|",
            LanguageCode, ThemeName, AccentKey, CompanyCode, CurrentUserId);
        var nowUtc = DateTime.UtcNow;
        if (syncKey == _lastSyncKey &&
            nowUtc - _lastSyncUtc < TimeSpan.FromSeconds(2))
            return;
        _lastSyncKey = syncKey;
        _lastSyncUtc = nowUtc;

        var primary = mainWindow ?? app.MainWindow;
        if (primary is not null)
        {
            try { Stamp(primary); }
            catch (Exception ex) { AppHost.Logging?.LogError("ShellContext", "Main window stamp sync failed", ex); }
        }

        foreach (Window window in app.Windows)
        {
            if (primary is not null && ReferenceEquals(window, primary))
                continue;

            try { ApplyToWindow(window, remeasureFields: true); }
            catch (Exception ex) { AppHost.Logging?.LogError("ShellContext", "Internal window sync failed", ex); }
        }
    }

    /// <summary>One-line description of the context a window carries (diagnostics/audit).</summary>
    public static string Describe(Window window) =>
        $"Company={GetCompanyCode(window)} ({GetCompanyDisplayName(window)}); " +
        $"Lang={GetLanguageCode(window)}; Flow={GetFlowDirection(window)}; " +
        $"Theme={GetThemeName(window)}; Accent={GetAccentKey(window)}; " +
        $"Currency={GetCurrencyCode(window)}; Date={GetDateFormat(window)}; " +
        $"Decimals={GetDecimalPlaces(window)}; " +
        $"User={GetUserId(window)} ({GetUserDisplayName(window)}); " +
        $"DbProvider={GetDatabaseProvider(window)}; " +
        $"DbKey={GetDatabaseFingerprint(window)}";

    // ================================================================
    //  Live stamp refresh wiring (subscribed once, centrally)
    // ================================================================

    private static bool _liveSubscriptionsWired;

    private static void EnsureLiveSubscriptions()
    {
        if (_liveSubscriptionsWired)
            return;
        _liveSubscriptionsWired = true;

        try
        {
            if (System.Windows.Application.Current is App app)
                app.Localization.LanguageChanged += (_, _) => SyncAllInternalWindowsWithMainWindow();
        }
        catch (Exception ex) { AppHost.Logging?.LogError("ShellContext", "LanguageChanged subscription for context restamp failed", ex); }

        try
        {
            AppHost.Visual.AccentChanged += (_, _) => SyncAllInternalWindowsWithMainWindow();
        }
        catch (Exception ex) { AppHost.Logging?.LogError("ShellContext", "AccentChanged subscription for context restamp failed", ex); }

        try
        {
            App.AlignmentCommanded += (_, _) => SyncAllInternalWindowsWithMainWindow();
        }
        catch (Exception ex) { AppHost.Logging?.LogError("ShellContext", "AlignmentCommanded subscription for context restamp failed", ex); }
    }
}
