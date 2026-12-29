// ========================================================================
// FILE: Configuration/UsrPref.cs
// PROJECT: SHOUTECH ERP V10 - User Preferences & Window Persistence
// FRAMEWORK: .NET 8.0 / C# 12 (WPF)
// ========================================================================

#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows;
using ShouTech.App.Services;


using ShouTech.Domain;
namespace ShouTech.App.Configuration;

public enum UiFontScope
{
    Application,
    GridCells,
    GridHeaders,
    Fields,
    FieldLabels,
    Buttons,
    Menus,
    WindowTitles,
    Ribbon,
    ToolBar,
    StatusBar
}

/// <summary>Optional per-area font overrides. Null inherits the application size.</summary>
public sealed class UiFontSizes
{
    public double? GridCells { get; set; }
    public double? GridHeaders { get; set; }
    public double? Fields { get; set; }
    public double? FieldLabels { get; set; }
    public double? Buttons { get; set; }
    public double? Menus { get; set; }
    public double? WindowTitles { get; set; }
    public double? Ribbon { get; set; }
    public double? ToolBar { get; set; }
    public double? StatusBar { get; set; }

    public double GetValue(UiFontScope scope, double global)
    {
        var value = scope switch
        {
            UiFontScope.GridCells => GridCells,
            UiFontScope.GridHeaders => GridHeaders,
            UiFontScope.Fields => Fields,
            UiFontScope.FieldLabels => FieldLabels,
            UiFontScope.Buttons => Buttons,
            UiFontScope.Menus => Menus,
            UiFontScope.WindowTitles => WindowTitles,
            UiFontScope.Ribbon => Ribbon,
            // Existing Ribbon overrides historically governed both ribbon and toolbar.
            // Keep that behavior until the user chooses an independent toolbar size.
            UiFontScope.ToolBar => ToolBar ?? Ribbon,
            UiFontScope.StatusBar => StatusBar,
            _ => null
        };
        var fallback = scope == UiFontScope.Ribbon ? Math.Max(global, 13) : global;
        return Math.Clamp(value ?? fallback, 10, 20);
    }

    public void SetValue(UiFontScope scope, double value)
    {
        var size = Math.Clamp(value, 10, 20);
        switch (scope)
        {
            case UiFontScope.GridCells: GridCells = size; break;
            case UiFontScope.GridHeaders: GridHeaders = size; break;
            case UiFontScope.Fields: Fields = size; break;
            case UiFontScope.FieldLabels: FieldLabels = size; break;
            case UiFontScope.Buttons: Buttons = size; break;
            case UiFontScope.Menus: Menus = size; break;
            case UiFontScope.WindowTitles: WindowTitles = size; break;
            case UiFontScope.Ribbon: Ribbon = size; break;
            case UiFontScope.ToolBar: ToolBar = size; break;
            case UiFontScope.StatusBar: StatusBar = size; break;
        }
    }

    public void Normalize()
    {
        GridCells = NormalizeValue(GridCells);
        GridHeaders = NormalizeValue(GridHeaders);
        Fields = NormalizeValue(Fields);
        FieldLabels = NormalizeValue(FieldLabels);
        Buttons = NormalizeValue(Buttons);
        Menus = NormalizeValue(Menus);
        WindowTitles = NormalizeValue(WindowTitles);
        Ribbon = NormalizeValue(Ribbon);
        ToolBar = NormalizeValue(ToolBar);
        StatusBar = NormalizeValue(StatusBar);
    }

    private static double? NormalizeValue(double? value)
        => value.HasValue && double.IsFinite(value.Value)
            ? Math.Clamp(value.Value, 10, 20)
            : null;
}

/// <summary>Safe user preference identifying only the company and its selected database engine.</summary>
public sealed class CompanyDbPreference
{
 public string CompanyCode { get; set; } = string.Empty;
 public string Provider { get; set; } = "SQLite";
 public DateTime SavedAtUtc { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// Handles UI preferences, language, accent color, and window state.
/// </summary>
public sealed class UsrPref
{
 private static readonly JsonSerializerOptions _jsonOptions = new()
 {
 WriteIndented = true,
 PropertyNameCaseInsensitive = true,
 DefaultIgnoreCondition = JsonIgnoreCondition.Never
 };

 private static readonly string _path = AppPaths.UserPrefs;

 private static bool _installerLanguageSeedReported;

 private static readonly string[] SupportedLanguageCodes = { "ar", "en", "fr", "tr" };

 private static readonly string[] SupportedCurrencyCodes =
 { "SYP", "SAR", "USD", "EUR", "TRY", "KWD", "AED", "QAR", "BHD", "OMR", "JOD", "EGP", "IQD", "LBP" };

 private static readonly string[] SupportedThemes = { "Light", "Dark", "System", "HighContrast" };

 private static readonly string[] SupportedDateFormats =
 {
 "dd/MM/yyyy", "yyyy-MM-dd", "MM/dd/yyyy", "d/M/yyyy", "dd.MM.yyyy"
 };

 private static readonly string[] SupportedTimeFormats =
 {
 "HH:mm", "h:mm tt", "hh:mm tt", "H:mm"
 };

 private const int MaxDecimalDigits = 4;

 // ================================================================
 // Language
 // ================================================================

 public string Lang { get; set; } = LanguageDirectionService.DefaultLanguageCode;

 public bool LangSet { get; set; }

 public string CurrencyCode { get; set; } = "SAR";

 public string Theme { get; set; } = "Light";

 /// <summary>
 /// </summary>
 public string AccentColor { get; set; } = "slate";

 /// <summary>Non-sensitive per-user company database selections. Never store credentials or connection details here.</summary>
 public List<CompanyDbPreference> CompanyDatabases { get; set; } = new();

 // ================================================================
 // Display
 // ================================================================

 public double FontSize { get; set; } = 11;

 /// <summary>Program font family (Options -> Font). Empty = the
 /// theme default (ApplicationFontFamily resource). Consumed by
 /// VisuId.ApplyShellVisualProperties for every window.</summary>
 public string FontFamily { get; set; } = string.Empty;

 /// <summary>Per-area font sizes; unset areas inherit FontSize.</summary>
 public UiFontSizes FontSizes { get; set; } = new();

 public bool CompactMode { get; set; }

 /// <summary>Quick-access strip is opt-in; hidden on first run.</summary>
 public bool ShowToolBar { get; set; }

 /// <summary>Whether the user has customized the quick-access command set.</summary>
 public bool QuickAccessCustomized { get; set; }

 /// <summary>Ordered quick-access action keys; contains no credentials or company secrets.</summary>
 public List<string> QuickAccessOrder { get; set; } = new();

 public bool ShowStatusBar { get; set; } = true;

 public bool EnableAnimations { get; set; } = true;

 // ================================================================
 // Formatting
 // ================================================================

 /// <summary>
 /// </summary>
 public string DateFormat { get; set; } = "dd/MM/yyyy";

 /// <summary>
 /// Display number format. Western digits are mandatory across the application.
 /// </summary>
 public string NumberFormat { get; set; } = "Western";

 public int DecimalPlaces { get; set; } = 2;

 /// <summary>
 /// </summary>
 public int DecimalDigits { get; set; } = 2;

 public string ThousandSeparator { get; set; } = ",";

 // ---- Numbers, date & time (Options section, OPTWIN_SECTIONS
 // §3.2). Canonical display-precision settings; DecimalPlaces /
 // DecimalDigits above are legacy aliases kept in sync with
 // PriceDecimalPlaces by Normalize() for stored-JSON and reader
 // compatibility. Consumed program-wide through NumFmt.Current
 // (installed at startup and on every Options save).

 /// <summary>Fraction digits for quantities (default 3).</summary>
 public int QtyDecimalPlaces { get; set; } = 3;

 /// <summary>Fraction digits for prices and money (default 3 —
 /// the owner's evidenced Options value, defaults ruling
 /// 2026-11-24).</summary>
 public int PriceDecimalPlaces { get; set; } = 3;

 /// <summary>Group thousands with a separator in displayed
 /// numbers (default on).</summary>
 public bool GroupThousands { get; set; } = true;

 /// <summary>Keep trailing zeros up to the digit count (default
 /// on); off trims them in displayed numbers.</summary>
 public bool ShowTrailingZeros { get; set; } = true;

 /// <summary>Round displayed numbers to the digit count (default
 /// on); off truncates toward zero instead.</summary>
 public bool RoundDisplay { get; set; } = true;

 /// <summary>Time-of-day display pattern (default "h:mm tt" —
 /// the owner's evidenced Options value, defaults ruling
 /// 2026-11-24).</summary>
 public string TimeFormat { get; set; } = "h:mm tt";

 // ---- Printing (per-user copy counts; the company print
 // settings themselves live in print_settings, migration 125).
 // Consumed by PrintSetSvc.ApplyDialogSettings through the
 // invoice print path (invoices) and the JrnWin/CshWin print
 // paths (vouchers).

 /// <summary>Copies printed per invoice print (default 1).</summary>
 public int PrintInvoiceCopies { get; set; } = 1;

 /// <summary>Copies printed per voucher print (default 1).</summary>
 public int PrintVoucherCopies { get; set; } = 1;

 /// <summary>Legacy persisted setting retained for backward compatibility. Invoice posting now always offers the print dialog; the user chooses Print or Cancel there.</summary>
 public bool AutoPrintPostedInvoices { get; set; }

 /// <summary>
 /// Per-user, per-company POS receipt behavior. When enabled, the
 /// posted POS receipt is sent straight to the configured/default
 /// printer without opening the Windows print dialog.
 /// </summary>
 public Dictionary<string, bool> PosSilentPrintByCompany { get; set; } =
     new(StringComparer.OrdinalIgnoreCase);

 public bool IsPosSilentPrintEnabled(string? companyCode)
 {
     var key = (companyCode ?? string.Empty).Trim();
     return key.Length > 0 &&
         PosSilentPrintByCompany is not null &&
         PosSilentPrintByCompany.TryGetValue(key, out var enabled) && enabled;
 }

 public void SetPosSilentPrintEnabled(string? companyCode, bool enabled)
 {
     var key = (companyCode ?? string.Empty).Trim();
     if (key.Length == 0)
         return;
     PosSilentPrintByCompany ??= new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
     PosSilentPrintByCompany[key] = enabled;
 }

 // ================================================================
 // Behavior
 // ================================================================

 /// <summary>Ask before exiting the program (default off — the
 /// owner's evidenced Options state, defaults ruling
 /// 2026-11-24). Consumed by the shell exit path (RibbonNav).
 /// </summary>
 public bool ConfirmOnExit { get; set; }

 public bool ConfirmOnDelete { get; set; } = true;

 public int AutoSaveIntervalMinutes { get; set; } = 5;

 public bool EnableAutoComplete { get; set; } = true;

 public bool AutoFocusFirstField { get; set; } = true;

 public bool ShowToolTips { get; set; } = true;

 public int AutoLockMinutes { get; set; }

 // ---- Warnings (Options -> Warnings; Al-Ameen 
 // evidence, docs/ALAMEEN_OPTIONS_STUDY.md). Defaults are the
 // photo-observed states. Consumed through WarnEval by the
 // invoice/voucher/payment save and post paths.

 public bool WarnConfirmSave { get; set; } = true;

 public bool WarnConfirmEdit { get; set; } = true;

 public bool WarnConfirmCancel { get; set; } = true;

 public bool WarnDateBeforeToday { get; set; }

 public bool WarnPaymentExceedsDebt { get; set; }

 public bool WarnStockBelowMin { get; set; }

 public bool WarnStockAboveMax { get; set; }

 public bool WarnStockBelowReorder { get; set; }

 public bool WarnWarehouseEmpty { get; set; } = true;

 public bool WarnNegativeStock { get; set; } = true;

 public bool WarnDuplicateMaterial { get; set; }

 public bool WarnDuplicateAccount { get; set; }

 public bool WarnAccountNoNarration { get; set; }

 public bool WarnCostCenterImbalance { get; set; }

 public bool WarnEquivRateOnDateChange { get; set; }

 // ---- Display additions (Al-Ameen evidence).

 /// <summary>Show operation progress bars (default on,
 /// photo-observed). Consumed by BkpWin/DatWin progress bars.</summary>
 public bool ShowProgressWindow { get; set; } = true;

 /// <summary>Show the Hijri date beside the Gregorian date in
 /// the shell status bar (default on, photo-observed).</summary>
 public bool ShowHijriDate { get; set; } = true;

 /// <summary>Match lookups by word beginnings instead of
 /// contains (default off — contains is the program rule).</summary>
 public bool SearchByWordBeginnings { get; set; }

 /// <summary>CoaWin: show closing-target accounts only
 /// (default off, photo-observed).</summary>
 public bool ShowClosingAccounts { get; set; }

 /// <summary>CoaWin: visually distinguish party (customer/
 /// supplier) accounts (default on, photo-observed).</summary>
 public bool DistinguishCustomerAccounts { get; set; } = true;

 /// <summary>Clear the invoice statement after a save so the
 /// next entry starts blank (default off, photo-observed).</summary>
 public bool ClearStatementAfterSave { get; set; }

 /// <summary>MatCard: pre-fill the next material code on a new
 /// card (default on, photo-observed).</summary>
 public bool CardCodeIncrement { get; set; } = true;

 /// <summary>MatCard: pre-fill the next numeric barcode on a
 /// new card (default on, photo-observed).</summary>
 public bool CardBarcodeIncrement { get; set; } = true;

 // ---- Numbers additions (Al-Ameen evidence).

 /// <summary>Fraction digits for equivalence rates (default 5,
 /// photo-observed). Consumed by NumFmt.FormatRate.</summary>
 public int EquivDecimalPlaces { get; set; } = 5;

 /// <summary>Thousands separator character (default ",",
 /// photo-observed).</summary>
 public string ThousandsChar { get; set; } = ",";

 /// <summary>Print zero as a symbol instead of a number
 /// (default off, photo-observed).</summary>
 public bool ZeroAsSymbol { get; set; }

 public string ZeroSymbol { get; set; } = "—";

 // ---- Defaults additions (Al-Ameen evidence).

 /// <summary>Default price basis for purchase lines without a
 /// typed price: Max / Middle / LastPurchase (default Middle,
 /// photo-observed).</summary>
 public string DefaultPriceBasis { get; set; } = "Middle";

 // ================================================================
 // Startup
 // ================================================================

 /// <summary>Version of the stored preferences file. Files
 /// written before versioning existed deserialize as 0;
 /// Normalize() migrates them to <see cref="CurrentPrefsVersion"/>
 /// (see the migration there).</summary>
 public int PrefsVersion { get; set; }

 private const int CurrentPrefsVersion = 4;

 /// <summary>Open the most recent company directly at startup
 /// instead of waiting for a pick in the company window
 /// (default off — owner's decision 2026-12-01: the company
 /// window stays so the user chooses). Consumed by the splash
 /// startup flow (SplWin -> ComWin.TryAutoOpenLastCompanyAsync);
 /// governed by the Options checkbox.</summary>
 public bool AutoOpenLastCompany { get; set; }

 public bool RememberPassword { get; set; }

 public bool SkipSplash { get; set; }

 /// <summary>True after the first company is created in the Setup Wizard.</summary>
 public bool CompanySetupComplete { get; set; }

 /// <summary>SHA-256 of the exact EULA.txt text this user agreed to
 /// in the in-program license viewer (About). Empty until agreed.
 /// Recorded with <see cref="EulaAcceptedAtUtc"/>; a changed shipped
 /// text has a different hash, so re-agreement is distinguishable.
 /// This is an acknowledgement record, not a license grant.</summary>
 public string EulaAcceptedHash { get; set; } = string.Empty;

 /// <summary>When the in-program EULA agreement was recorded (UTC).</summary>
 public DateTime? EulaAcceptedAtUtc { get; set; }

 // ================================================================
 // Window State
 // ================================================================

 public double WinW { get; set; } = 1400;

 public double WinH { get; set; } = 900;

 public double WinL { get; set; }

 public double WinT { get; set; }

 public WindowState WinState { get; set; } = WindowState.Maximized;

 public string LastTab { get; set; } = "File";

 // ================================================================
 // Recent Items
 // ================================================================

 public List<string> RecentCompanies { get; set; } = new();

 public List<string> RecentMaterials { get; set; } = new();

 public List<string> RecentDocuments { get; set; } = new();
	
	/// <summary>
	/// Determines whether the username field should be hidden on the next login.
	/// </summary>
	public bool HideUsernameOnNextLaunch { get; set; }

 // Store only a non-secret company/provider hint. Connection endpoints,
 // usernames, passwords, tokens, and connection strings never belong in
 // per-user preferences; authoritative connection data stays in the
 // protected company registry.
 public void SetCompanyDatabasePreference(string companyCode, string provider)
 {
     var code = (companyCode ?? string.Empty).Trim();
     if (code.Length == 0 || code.Length > 32)
         throw new ArgumentException("A valid company code is required.", nameof(companyCode));

     var normalized = (provider ?? string.Empty).Trim().ToLowerInvariant() switch
     {
         "sqlite" or "sqlite3" => "SQLite",
         "pg" or "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
         _ => throw new ArgumentException("Unsupported database provider.", nameof(provider))
     };

     CompanyDatabases ??= new List<CompanyDbPreference>();
     CompanyDatabases.RemoveAll(x => x == null ||
         string.Equals(x.CompanyCode?.Trim(), code, StringComparison.OrdinalIgnoreCase));
     CompanyDatabases.Add(new CompanyDbPreference
     {
         CompanyCode = code,
         Provider = normalized,
         SavedAtUtc = DateTime.UtcNow
     });
     NormalizeCompanyDatabasePreferences();
 FontSizes ??= new UiFontSizes();
 FontSizes.Normalize();
 }

 private void NormalizeCompanyDatabasePreferences()
 {
     CompanyDatabases ??= new List<CompanyDbPreference>();
     var safe = new List<CompanyDbPreference>();
     foreach (var item in CompanyDatabases)
     {
         if (item == null) continue;
         var code = (item.CompanyCode ?? string.Empty).Trim();
         if (code.Length == 0 || code.Length > 32) continue;
         var provider = (item.Provider ?? string.Empty).Trim().ToLowerInvariant() switch
         {
             "sqlite" or "sqlite3" => "SQLite",
             "pg" or "postgres" or "postgresql" or "npgsql" => "PostgreSQL",
             _ => string.Empty
         };
         if (provider.Length == 0) continue;
         safe.RemoveAll(x => string.Equals(x.CompanyCode, code, StringComparison.OrdinalIgnoreCase));
         safe.Add(new CompanyDbPreference
         {
             CompanyCode = code,
             Provider = provider,
             SavedAtUtc = item.SavedAtUtc == default ? DateTime.UtcNow : item.SavedAtUtc
         });
     }
     CompanyDatabases = safe;
 }

 // ================================================================
 // Load / Save
 // ================================================================

 public static UsrPref Load()
 {
 try
 {
 // LayoutMig moves the preferences into Settings at startup;
 // if that move could not complete, the legacy root file is
 // still read so the user's preferences are never lost. Saves
 // always write the Settings location.
 string loadPath = File.Exists(_path)
 ? _path
 : Path.Combine(AppPaths.Root, "userprefs.json");
 if (File.Exists(loadPath))
 {
 string json = File.ReadAllText(loadPath);
 var prefs = JsonSerializer.Deserialize<UsrPref>(json, _jsonOptions);
 if (prefs != null)
 {
 prefs.Normalize();
 ApplyInstallerLanguageSeed(prefs);
 return prefs;
 }
 }
 }
 catch (Exception exL179)
 {
 AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, exL179, "UsrPref.Load");
 // Fallback to defaults silently.
 }

 var fresh = new UsrPref();
 fresh.Normalize();
 ApplyInstallerLanguageSeed(fresh);
 return fresh;
 }

 /// <summary>
 /// Records the language chosen in the installer's first window
 /// (owner sequence 2026-12-10: language, then EULA in that
 /// language, then installation). The installer runs elevated and
 /// may run as a different administrator, so it does not write
 /// this user's preferences directly; it leaves
 /// installer-language.txt beside the program after a successful
 /// install. On first run that seed becomes the existing
 /// per-user preference (Lang + LangSet) and is saved to
 /// userprefs.json. A language the user already chose in the
 /// program (LangSet) is never overridden, so upgrades and
 /// repairs cannot change an existing user's language.
 /// </summary>
 private static void ApplyInstallerLanguageSeed(UsrPref prefs)
 {
 if (prefs.LangSet)
 return;
 try
 {
 string seedPath = Path.Combine(
 AppContext.BaseDirectory, "installer-language.txt");
 if (!File.Exists(seedPath))
 return;
 string code = File.ReadAllText(seedPath).Trim().ToLowerInvariant();
 foreach (var supported in SupportedLanguageCodes)
 {
 if (supported != code)
 continue;
 prefs.Lang = code;
 prefs.LangSet = true;
 prefs.Save();
 return;
 }
 }
 catch (Exception ex)
 {
 if (!_installerLanguageSeedReported)
 {
 _installerLanguageSeedReported = true;
 AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, ex,
 "UsrPref.ApplyInstallerLanguageSeed");
 }
 }
 }
	
 public void Save()
 {
 // During a settings reset the store is being deleted and the
 // app is about to restart; a late save must not resurrect it.
 if (PrefReset.SavesSuppressed)
 return;

 try
 {
 Normalize();

 string? directory = Path.GetDirectoryName(_path);
 if (!string.IsNullOrEmpty(directory) && !Directory.Exists(directory))
 Directory.CreateDirectory(directory);

 string json = JsonSerializer.Serialize(this, _jsonOptions);
 File.WriteAllText(_path, json);
 }
 catch (Exception exL202)
 {
 AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, exL202, "UsrPref.Save");
 // Ignore write errors during unexpected shutdown.
 }
 }

 // ================================================================
 // ================================================================

 /// <summary>
 /// </summary>
 public void Normalize()
 {
 bool valid;

 NormalizeCompanyDatabasePreferences();

 // Preferences-file migration. Version 0 files predate
 // versioning: every save wrote the whole object, so a
 // stored AutoOpenLastCompany=true in such a file is the
 // old default (on), not evidence of an explicit Options
 // choice. The owner's 2026-12-01 decision makes the
 // company window stay for a pick by default, so legacy
 // files migrate to off. Choices made in Options after
 // this change are saved with the current version and are
 // honored as stored.
 if (PrefsVersion < 1)
 {
 AutoOpenLastCompany = false;
 }

 // Version 3 hides the quick-access bar by default so the top shell
 // remains compact and uncluttered. Preserve explicit choices made
 // after that version.
 if (PrefsVersion < 3)
     ShowToolBar = false;

 // Version 4 aligns the stored default font with the 11pt theme
 // baseline. Earlier files used 13 as a legacy sentinel for the
 // theme default, not as an effective 13pt application font.
 if (PrefsVersion < 4)
 {
     if (Math.Abs(FontSize - 13d) < 0.01)
         FontSize = 11;
     PrefsVersion = CurrentPrefsVersion;
 }

 // Quick Access: bounded, unique action keys only. The UI validates keys against
 // commands currently supplied by the shell before applying this user preference.
 QuickAccessOrder ??= new List<string>();
 var silentPrintByCompany = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
 foreach (var entry in PosSilentPrintByCompany ?? new Dictionary<string, bool>())
 {
     var companyCode = (entry.Key ?? string.Empty).Trim();
     if (companyCode.Length is > 0 and <= 50)
         silentPrintByCompany[companyCode] = entry.Value;
 }
 PosSilentPrintByCompany = silentPrintByCompany;

 var quickKeys = new List<string>();
 foreach (var key in QuickAccessOrder)
 {
     var value = (key ?? string.Empty).Trim();
     if (value.Length == 0 || value.Length > 128 || quickKeys.Contains(value, StringComparer.Ordinal))
         continue;
     quickKeys.Add(value);
     if (quickKeys.Count >= 64) break;
 }
 QuickAccessOrder = quickKeys;

 // EULA acknowledgement: a bounded lower-case hex hash or empty.
 EulaAcceptedHash = (EulaAcceptedHash ?? string.Empty).Trim().ToLowerInvariant();
 if (EulaAcceptedHash.Length > 64 ||
     EulaAcceptedHash.Any(c => c is not (>= '0' and <= '9' or >= 'a' and <= 'f')))
 {
     EulaAcceptedHash = string.Empty;
     EulaAcceptedAtUtc = null;
 }

 // Language — must be a bare supported code (ar/en/fr/tr).
 // Region-qualified values such as "fr-FR" do not map to a resource
 // file and are treated as malformed stored values.
 Lang = string.IsNullOrWhiteSpace(Lang)
 ? LangDirSv.DefaultLanguageCode
 : Lang.Trim().ToLowerInvariant();

 valid = false;
 foreach (var code in SupportedLanguageCodes)
 if (code == Lang) { valid = true; break; }
 if (!valid) Lang = LangDirSv.DefaultLanguageCode;

 // Older ribbon language switches persisted Lang but did not set LangSet.
 // Preserve a non-default stored language as an explicit user choice.
 if (!LangSet && !string.Equals(Lang, LangDirSv.DefaultLanguageCode, StringComparison.OrdinalIgnoreCase))
     LangSet = true;

 // Theme
 Theme = (Theme ?? string.Empty).Trim();
 valid = false;
 foreach (var t in SupportedThemes)
 if (string.Equals(t, Theme, StringComparison.OrdinalIgnoreCase)) { Theme = t; valid = true; break; }
 if (!valid) Theme = "Dark";

 // CurrencyCode — must be a known ISO-4217-style code (rejects "sar-random").
 if (!string.IsNullOrWhiteSpace(CurrencyCode))
 CurrencyCode = CurrencyCode.Trim().ToUpperInvariant();
 valid = false;
 foreach (var c in SupportedCurrencyCodes)
 if (c == CurrencyCode) { valid = true; break; }
 if (!valid) CurrencyCode = "SAR";

 // Accent
 var validAccents = new[]
 {
 "slate", "win11", "gray", "blue", "green", "red", "purple",
 "teal", "amber", "orange", "pink"
 };

 if (string.IsNullOrWhiteSpace(AccentColor))
 AccentColor = "slate";

 AccentColor = AccentColor.Trim().ToLowerInvariant();

 valid = false;
 foreach (var a in validAccents)
 if (a == AccentColor) { valid = true; break; }

 if (!valid) AccentColor = "slate";

 // Font size
 if (FontSize < 10) FontSize = 10;
 if (FontSize > 20) FontSize = 20;

 // Font family — free text (an installed family name); empty
 // means the theme default. Capped so a corrupt store cannot
 // carry an unbounded string into every window.
 FontFamily = (FontFamily ?? string.Empty).Trim();
 if (FontFamily.Length > 120) FontFamily = FontFamily[..120];

 // Decimal places
 if (DecimalPlaces < 0) DecimalPlaces = 0;
 if (DecimalPlaces > 6) DecimalPlaces = 6;

 // Decimal digits (display precision)
 if (DecimalDigits < 0) DecimalDigits = 0;
 if (DecimalDigits > MaxDecimalDigits) DecimalDigits = MaxDecimalDigits;

 // Numbers section — canonical precision settings.
 if (QtyDecimalPlaces < 0) QtyDecimalPlaces = 0;
 if (QtyDecimalPlaces > MaxDecimalDigits) QtyDecimalPlaces = MaxDecimalDigits;
 if (PriceDecimalPlaces < 0) PriceDecimalPlaces = 0;
 if (PriceDecimalPlaces > MaxDecimalDigits) PriceDecimalPlaces = MaxDecimalDigits;
 // Legacy aliases follow the canonical price precision.
 DecimalPlaces = PriceDecimalPlaces;
 DecimalDigits = PriceDecimalPlaces;

 // Print copies — at least one, at most nine.
 if (PrintInvoiceCopies < 1) PrintInvoiceCopies = 1;
 if (PrintInvoiceCopies > 9) PrintInvoiceCopies = 9;
 if (PrintVoucherCopies < 1) PrintVoucherCopies = 1;
 if (PrintVoucherCopies > 9) PrintVoucherCopies = 9;

 // TimeFormat — must be one of the supported patterns.
 if (string.IsNullOrWhiteSpace(TimeFormat))
 {
 TimeFormat = "h:mm tt";
 }
 else
 {
 var trimmedTime = TimeFormat.Trim();
 valid = false;
 foreach (var f in SupportedTimeFormats)
 if (f == trimmedTime) { valid = true; break; }
 TimeFormat = valid ? trimmedTime : "h:mm tt";
 }

 // AutoSave
 if (AutoSaveIntervalMinutes < 0) AutoSaveIntervalMinutes = 0;
 if (AutoSaveIntervalMinutes > 120) AutoSaveIntervalMinutes = 120;

 // AutoLock
 if (AutoLockMinutes < 0) AutoLockMinutes = 0;
 if (AutoLockMinutes > 480) AutoLockMinutes = 480;

 // Window
 if (WinW < 800) WinW = 800;
 if (WinH < 600) WinH = 600;
 if (WinW > 10000) WinW = 10000;
 if (WinH > 10000) WinH = 10000;

 // DateFormat — must be one of the supported .NET custom patterns.
 if (string.IsNullOrWhiteSpace(DateFormat))
 {
 DateFormat = "dd/MM/yyyy";
 }
 else
 {
 var trimmedFormat = DateFormat.Trim();
 valid = false;
 foreach (var f in SupportedDateFormats)
 if (f == trimmedFormat) { valid = true; break; }
 DateFormat = valid ? trimmedFormat : "dd/MM/yyyy";
 }

 // NumberFormat
 NumberFormat = "Western";

 // ThousandSeparator
 if (string.IsNullOrEmpty(ThousandSeparator))
 ThousandSeparator = ",";

 // Numbers additions — equivalence digits, separator char,
 // zero symbol, price basis.
 if (EquivDecimalPlaces < 0) EquivDecimalPlaces = 0;
 if (EquivDecimalPlaces > 6) EquivDecimalPlaces = 6;
 ThousandsChar = (ThousandsChar ?? ",").Trim();
 if (ThousandsChar.Length == 0) ThousandsChar = ",";
 if (ThousandsChar.Length > 2) ThousandsChar = ThousandsChar[..2];
 ZeroSymbol = (ZeroSymbol ?? "—").Trim();
 if (ZeroSymbol.Length == 0) ZeroSymbol = "—";
 if (ZeroSymbol.Length > 4) ZeroSymbol = ZeroSymbol[..4];
 DefaultPriceBasis = (DefaultPriceBasis ?? "Middle").Trim();
 if (DefaultPriceBasis is not ("Max" or "Middle" or "LastPurchase"))
 DefaultPriceBasis = "Middle";

 // Recent lists — max 10
 RecentCompanies ??= new List<string>();
 RecentMaterials ??= new List<string>();
 RecentDocuments ??= new List<string>();

 TrimRecent(RecentCompanies);
 TrimRecent(RecentMaterials);
 TrimRecent(RecentDocuments);
 }

 private static void TrimRecent(List<string> list)
 {
 const int max = 10;
 while (list.Count > max)
 list.RemoveAt(list.Count - 1);

 // Remove empty/duplicates
 list.RemoveAll(string.IsNullOrWhiteSpace);
 }

 // ================================================================
 // Recent Items Helper
 // ================================================================

 /// <summary>
 /// </summary>
 public static void PushRecent(List<string> list, string value)
 {
 if (list == null || string.IsNullOrWhiteSpace(value)) return;
 value = value.Trim();

 list.RemoveAll(x =>
 string.Equals(x, value, StringComparison.OrdinalIgnoreCase));

 list.Insert(0, value);

 while (list.Count > 10)
 list.RemoveAt(list.Count - 1);
 }

 // ================================================================
 // Window State
 // ================================================================

 public void ApplyToWindow(Window win)
 {
 if (win is null) return;

 if (WinState != WindowState.Maximized)
 {
 if (WinW > 100) win.Width = WinW;
 if (WinH > 100) win.Height = WinH;

 if (IsPositionOnScreen(WinL, WinT, win.Width, win.Height))
 {
 win.Left = WinL;
 win.Top = WinT;
 }
 }

 win.WindowState = WinState == WindowState.Minimized
 ? WindowState.Normal
 : WinState;

 LanguageDirectionService.ApplyToWindow(win, Lang);
 }

 public void SaveFromWindow(Window win)
 {
 if (win is null) return;

 if (win.WindowState == WindowState.Normal)
 {
 WinW = win.Width;
 WinH = win.Height;
 WinL = win.Left;
 WinT = win.Top;
 }
 else if (win.RestoreBounds != Rect.Empty)
 {
 WinW = win.RestoreBounds.Width;
 WinH = win.RestoreBounds.Height;
 WinL = win.RestoreBounds.Left;
 WinT = win.RestoreBounds.Top;
 }

 WinState = win.WindowState == WindowState.Minimized
 ? WindowState.Normal
 : win.WindowState;
 }

 /// <summary>Builds the program-wide display-format settings
 /// (Domain NumFmt) from these preferences. Called at startup
 /// and on every Options save so the whole program's figures
 /// follow the Options window.</summary>
 public NumFmtSettings ToNumFmtSettings() => new(
 QtyDecimalPlaces,
 PriceDecimalPlaces,
 GroupThousands,
 ShowTrailingZeros,
 RoundDisplay,
 DateFormat,
 TimeFormat,
 EquivDecimalPlaces,
 ThousandsChar,
 ZeroAsSymbol,
 ZeroSymbol);

 /// <summary>Builds the warning toggles consumed by WarnEval
 /// on the invoice/voucher/payment save and post paths.</summary>
 public WarnSettings ToWarnSettings() => new(
 WarnConfirmSave,
 WarnConfirmEdit,
 WarnConfirmCancel,
 WarnDateBeforeToday,
 WarnPaymentExceedsDebt,
 WarnStockBelowMin,
 WarnStockAboveMax,
 WarnStockBelowReorder,
 WarnWarehouseEmpty,
 WarnNegativeStock,
 WarnDuplicateMaterial,
 WarnDuplicateAccount,
 WarnAccountNoNarration,
 WarnCostCenterImbalance,
 WarnEquivRateOnDateChange);

 public PriceBasis PriceBasisValue => DefaultPriceBasis switch
 {
 "Max" => PriceBasis.Max,
 "LastPurchase" => PriceBasis.LastPurchase,
 _ => PriceBasis.Middle
 };

	public string? RememberedUsername { get; set; }
	
 private static bool IsPositionOnScreen(
 double left, double top, double width, double height)
 {
 double virtualLeft = SystemParameters.VirtualScreenLeft;
 double virtualTop = SystemParameters.VirtualScreenTop;
 double virtualWidth = SystemParameters.VirtualScreenWidth;
 double virtualHeight = SystemParameters.VirtualScreenHeight;

 return left >= virtualLeft &&
 top >= virtualTop &&
 (left + width) <= (virtualLeft + virtualWidth) &&
 (top + height) <= (virtualTop + virtualHeight);
 }
}