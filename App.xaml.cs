// ========================================================================
// FILE: App.xaml.cs
// PROJECT: SHOUTECH ERP V10
// PURPOSE: Application bootstrap, DI container, lifecycle, unhandled
//          exception handling, custom title bar color, and schema bootstrap.
// ========================================================================

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using ShouTech.App.Common;
using ShouTech.App.Configuration;
using ShouTech.App.Localization;
using ShouTech.App.Services;
using ShouTech.App.Views;

using ShouTech.Domain;
using ShouTech.Infrastructure;
namespace ShouTech.App
{
    // ========================================================================
    //
    // ========================================================================
    internal static class SchemaBootstrapper
    {
        private static readonly SemaphoreSlim Gate = new(1, 1);
        private static readonly HashSet<string> AppliedDatabases = new(StringComparer.Ordinal);

        /// <summary>
        /// Applies the canonical provider-specific migration chain to the active database.
        /// The same in-process migration engine is used by company creation. The administrative CLI runner remains separate and uses the same migration files and history/checksum contract.
        /// </summary>
        public static void EnsureSchema()
            => EnsureSchemaAsync().GetAwaiter().GetResult();

        public static async Task EnsureSchemaAsync(CancellationToken cancellationToken = default)
        {
            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            await EnsureSchemaAsync(
                DatabaseRuntime.GetProvider(), connectionString, cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// Applies the full provider migration chain to one explicit company
        /// database. Company opening uses this overload with the selected
        /// record's provider/connection so a behind-schema existing database
        /// is upgraded before login or any window can query it. A failure is
        /// a cataloged migration error; callers must not continue into the
        /// shell with a behind-schema database.
        /// </summary>
        public static void EnsureSchema(string provider, string connectionString)
            => EnsureSchemaAsync(provider, connectionString).GetAwaiter().GetResult();

        public static async Task EnsureSchemaAsync(
            string provider,
            string connectionString,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new AppError(
                    ErrorCodes.MigrationFailed,
                    "Company database connection is not configured; schema migrations cannot run.");

            var normalizedProvider = SchemaMigrator.NormalizeProvider(provider);
            var normalizedConnection = normalizedProvider == "sqlite"
                ? DatabaseRuntime.NormalizeSqliteConnectionString(connectionString)
                : connectionString.Trim();
            var databaseKey = normalizedProvider + "|" + normalizedConnection;

            await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (AppliedDatabases.Contains(databaseKey))
                    return;

                var result = await SchemaMigrator.ApplyAllAsync(
                    normalizedProvider, normalizedConnection, cancellationToken).ConfigureAwait(false);

                if (!result.Success)
                    throw new AppError(ErrorCodes.MigrationFailed, result.Message);

                AppliedDatabases.Add(databaseKey);
            }
            finally
            {
                Gate.Release();
            }
        }

        public static void Reset()
        {
            Gate.Wait();
            try { AppliedDatabases.Clear(); }
            finally { Gate.Release(); }
        }

        public static void Reset(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            Gate.Wait();
            try { AppliedDatabases.Remove(connectionString.Trim()); }
            finally { Gate.Release(); }
        }
    }

    // ========================================================================
    //  Startup phase timing (docs/STARTUP_PERF_STUDY.md)
    //
    //  Permanent, near-zero-cost phase marks for cold-start measurement
    //  and regression alarms. Marks taken before the LogServ exists
    //  (AppHost.Initialize) are buffered and flushed in order by
    //  GoLive(); afterwards each mark writes one LIFE log line:
    //      STARTUP [MWinShown] t=+1234ms d=56ms
    //  (t = ms since process start, d = ms since the previous phase).
    //  Compare these lines in log.log before/after any startup change.
    //  Timing is diagnostics only: a failure inside it must never
    //  affect startup, and the logging layer itself may not exist yet
    //  — the same guarded pattern used by the startup bootstrap.
    // ========================================================================
    internal static class StartupTiming
    {
        private static readonly Stopwatch Clock = Stopwatch.StartNew();
        private static readonly List<(string Phase, long Ms)> Buffer = new();
        private static readonly object Gate = new();
        private static long _lastMs;
        private static bool _live;

        /// <summary>Starts the clock (called from the App static constructor).</summary>
        public static void Touch() => _ = Clock.ElapsedMilliseconds;

        public static void Mark(string phase)
        {
            try
            {
                var ms = Clock.ElapsedMilliseconds;
                lock (Gate)
                {
                    if (!_live)
                    {
                        Buffer.Add((phase, ms));
                        return;
                    }
                }

                Write(phase, ms);
            }
            catch { /* diagnostics only — see class note */ }
        }

        public static void GoLive()
        {
            try
            {
                List<(string Phase, long Ms)> pending;
                lock (Gate)
                {
                    _live = true;
                    pending = new List<(string Phase, long Ms)>(Buffer);
                    Buffer.Clear();
                }

                foreach (var (phase, ms) in pending)
                    Write(phase, ms);
            }
            catch { /* diagnostics only — see class note */ }
        }

        private static void Write(string phase, long ms)
        {
            var delta = ms - _lastMs;
            _lastMs = ms;
            AppHost.Logging?.LogLifecycle("STARTUP", $"[{phase}] t=+{ms}ms d={delta}ms");
        }
    }

    // ========================================================================
    //  Application
    // ========================================================================
    public partial class App : System.Windows.Application
    {
        private IServiceProvider? _serviceProvider;
        private static readonly ConditionalWeakTable<Window, object> FirstWindowPlacement = new();
        private bool _postResetCheckStarted;

        static App()
        {
            // Start the startup-phase clock before the XAML resource
            // dictionaries are parsed (docs/STARTUP_PERF_STUDY.md).
            StartupTiming.Touch();
        }

        // ====================================================================
        // GLOBAL LOCALIZATION SERVICE
        // ====================================================================
        public ILocSvc Localization { get; } = new LocSvc();

        // Database preparation runs away from the WPF dispatcher while the
        // splash remains responsive. SplWin awaits this task before opening
        // the company-selection flow.
        internal Task StartupPreparation { get; private set; } = Task.CompletedTask;
        internal UsrPref? StartupPreferences { get; private set; }

        // ====================================================================
        // CURRENT LANGUAGE & CENTRAL ALIGNMENT COMMAND
        // ====================================================================
        public static string CurrentLanguageCode { get; private set; } = "en";
        public static string CommandedLanguageCode { get; private set; } = "en";
        public static FlowDirection CommandedFlowDirection { get; private set; } = FlowDirection.LeftToRight;
        public static bool StartupAlignmentCommandIssued { get; private set; }
        public static event EventHandler? AlignmentCommanded;

        private static void UpdateAppFlowDirectionResource(FlowDirection flow)
        {
            try
            {
                if (Current?.Resources == null)
                    return;

                SetAppFlowDirectionInDictionary(Current.Resources, flow);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.UpdateAppFlowDirectionResource");
            }
        }

        private static void SetAppFlowDirectionInDictionary(ResourceDictionary dictionary, FlowDirection flow)
        {
            if (dictionary.Contains("AppFlowDirection"))
                dictionary["AppFlowDirection"] = flow;

            foreach (ResourceDictionary merged in dictionary.MergedDictionaries)
                SetAppFlowDirectionInDictionary(merged, flow);
        }

        public static void CommandLanguageAndAlignmentFromSplash(string? langCode, string source = "SplWin")
        {
            var normalized = NormalizeLanguageCode(langCode);
            var flow = LangDirSv.GetFlowDirection(normalized);

            CommandedLanguageCode = normalized;
            CommandedFlowDirection = flow;
            StartupAlignmentCommandIssued = true;

            UpdateAppFlowDirectionResource(flow);
            SetApplicationLanguage(normalized);

            try
            {
                LangDirSv.SenseAndFlipAllOpenWindows(source);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.CommandLanguageAndAlignmentFromSplash.Sense");
            }

            try
            {
                ShellContext.SyncAllInternalWindowsWithMainWindow();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.CommandLanguageAndAlignmentFromSplash.Context");
            }

            try
            {
                AlignmentCommanded?.Invoke(null, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.CommandLanguageAndAlignmentFromSplash.Event");
            }

            try
            {
                AppHost.Logging?.LogLifecycle("ALIGNMENT-COMMAND", $"Source={source}; Lang={normalized}; Flow={flow}");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.CommandLanguageAndAlignmentFromSplash.Log");
            }
        }

        public static void EnforceCommandedWindowAlignment(Window? window, string reason = "WindowLoaded")
        {
            if (window == null)
                return;

            try
            {
                ShellContext.ApplyToWindow(window);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, $"App.EnforceCommandedWindowAlignment({reason})");
            }
        }

        // ====================================================================
        // APPLICATION LANGUAGE
        // ====================================================================
        public static void SetApplicationLanguage(string? langCode)
        {
            langCode = NormalizeLanguageCode(langCode);
            CurrentLanguageCode = langCode;
            CommandedLanguageCode = langCode;
            CommandedFlowDirection = LangDirSv.GetFlowDirection(langCode);
            UpdateAppFlowDirectionResource(CommandedFlowDirection);

            try { LangDirSv.ApplyCulture(langCode); }
            catch (Exception exL239)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL239, "App.xaml.SetApplicationLanguage");
            }

            try
            {
                if (Current is App app)
                    app.Localization.SetLanguage(langCode);
            }
            catch (Exception exL246)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL246, "App.xaml.SetApplicationLanguage");
            }

            void ApplyUi()
            {
                try { LangDirSv.ApplyToAllWindows(langCode); } catch (Exception exL250) {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL250, "App.xaml.SetApplicationLanguage"); }
                try { LangDirSv.SenseAndFlipAllOpenWindows("App.SetApplicationLanguage"); } catch (Exception exSense) {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exSense, "App.xaml.SetApplicationLanguage.Sense"); }
                try { UiLoczr.ScheduleApplyToAllWindows(); } catch (Exception exL251) {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL251, "App.xaml.SetApplicationLanguage"); }
                try { ShellContext.SyncAllInternalWindowsWithMainWindow(); } catch (Exception exSync) {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exSync, "App.xaml.SetApplicationLanguage.Sync"); }
                try { AlignmentCommanded?.Invoke(null, EventArgs.Empty); } catch (Exception exEvt) {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exEvt, "App.xaml.SetApplicationLanguage.Event"); }
            }

            try
            {
                if (Current?.Dispatcher is { } dispatcher && !dispatcher.CheckAccess())
                {
                    dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(ApplyUi));
                }
                else
                {
                    ApplyUi();
                }
            }
            catch (Exception exL267)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL267, "App.xaml.SetApplicationLanguage");
                ApplyUi();
            }
        }

        // ====================================================================
        // LANGUAGE NORMALIZATION
        // ====================================================================
        private static string NormalizeLanguageCode(string? langCode)
        {
            var code = (langCode ?? string.Empty)
                .Trim()
                .ToLowerInvariant();

            return code switch
            {
                "ar" or "ar-sa" or "ar-kw" or "ar-ae" or "ar-eg" => "ar",
                "en" or "en-us" or "en-gb"                       => "en",
                "fr" or "fr-fr"                                  => "fr",
                "tr" or "tr-tr"                                  => "tr",
                _                                                => "en"
            };
        }

        // ====================================================================
        // APPLICATION STARTUP
        // ====================================================================
        protected override void OnStartup(StartupEventArgs e)
        {
            StartupTiming.Mark("OnStartup.Begin");
            base.OnStartup(e);

            // Establish a quorum-based UTC reference before time-sensitive operations.
            // The service continues from a monotonic timestamp if connectivity is lost.
            TrustedTimeService.Shared.StartAutoRefresh();

            ShutdownMode = ShutdownMode.OnExplicitShutdown;

            // ---------- Global Western-digit policy ----------
            // Keep the selected UI language and RTL/LTR layout unchanged, but
            // render and accept digits as 0-9 throughout the application.
            try
            {
                EventManager.RegisterClassHandler(
                    typeof(TextBox),
                    TextCompositionManager.PreviewTextInputEvent,
                    new TextCompositionEventHandler(GlobalWesternDigitTextInput),
                    handledEventsToo: true);
                EventManager.RegisterClassHandler(
                    typeof(TextBox),
                    DataObject.PastingEvent,
                    new DataObjectPastingEventHandler(GlobalWesternDigitPasting),
                    handledEventsToo: true);
            }
            catch (Exception exL312)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL312, "App.xaml.OnStartup");
            }

            // ---------- Keyboard-arrow date control ----------
            // Owner directive 2026-12-02: arrow keys control the
            // date when focus is in a date field (Up/Down step the
            // focused segment, Left/Right move between segments,
            // mirrored in Arabic). One class handler covers every
            // DatePicker in every window, startup dialogs included.
            try
            {
                EventManager.RegisterClassHandler(
                    typeof(DatePicker),
                    UIElement.PreviewKeyDownEvent,
                    new KeyEventHandler(DateArw.OnPreviewKeyDown),
                    handledEventsToo: false);
            }
            catch (Exception exDateArw)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exDateArw, "App.xaml.OnStartup");
            }

            // ---------- Global window logging + direction ----------
            try
            {
                EventManager.RegisterClassHandler(
                    typeof(Window),
                    FrameworkElement.LoadedEvent,
                    new RoutedEventHandler(GlobalWindowLoaded),
                    handledEventsToo: true);

                EventManager.RegisterClassHandler(
                    typeof(Window),
                    FrameworkElement.UnloadedEvent,
                    new RoutedEventHandler(GlobalWindowUnloaded),
                    handledEventsToo: true);

                // F1 help for windows that do NOT derive from BaseWin
                // (startup dialogs): BaseWin windows route their own
                // F1 and mark it handled; this class handler covers
                // the rest so no window has a dead F1 key (owner
                // help decision 2026-11-24: every window maps to a
                // help topic — see HelpWin / docs/REDUCE_PLAN.md).
                EventManager.RegisterClassHandler(
                    typeof(Window),
                    UIElement.PreviewKeyDownEvent,
                    new KeyEventHandler(GlobalWindowHelpKeyDown),
                    handledEventsToo: false);

                // Popups (context menus, tooltips) live OUTSIDE the
                // window's visual tree, so they do not inherit its
                // FlowDirection: without this, a context menu in an
                // Arabic window opens LTR while the window is fully
                // mirrored. One central Opened handler syncs every
                // popup's direction from its placement target at open
                // time (so it also follows live language switches) —
                // no per-window menu sync is needed anywhere.
                EventManager.RegisterClassHandler(
                    typeof(ContextMenu),
                    ContextMenu.OpenedEvent,
                    new RoutedEventHandler(GlobalPopupOpened),
                    handledEventsToo: true);

                EventManager.RegisterClassHandler(
                    typeof(ToolTip),
                    ToolTip.OpenedEvent,
                    new RoutedEventHandler(GlobalPopupOpened),
                    handledEventsToo: true);
            }
            catch (Exception exL329)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL329, "App.xaml.OnStartup");
            }

            // ---------- Global exception handlers ----------
            AppDomain.CurrentDomain.UnhandledException +=
                CurrentDomain_UnhandledException;

            DispatcherUnhandledException +=
                Dispatcher_UnhandledException;

            TaskScheduler.UnobservedTaskException +=
                TaskScheduler_UnobservedTaskException;

            // ═══════════════════════════════════════════════════════════════
            // 1) Read the preferences and adopt the language **before** any other initialization.
            //
            //    This ensures App.CurrentLanguageCode is correct before:
            //      - building the SchemaBootstrapper
            //      • AppHost.Initialize
            //      - opening any window (Splash / StpWiz / ComWin / LogWin / MWin)
            //
            //    Any window opened later inherits the correct direction via
            //    GlobalWindowLoaded + LangDirSv + VisuId.ApplyWindow.
            // ═══════════════════════════════════════════════════════════════
            // Consolidate the per-user folder into Settings /
            // Database / Backups before any preference or company
            // file is read. Failures are reported inside LayoutMig
            // and leave legacy files in place; startup continues.
            try
            {
                LayoutMig.Run();
            }
            catch (Exception exLayout)
            {
                AppHost.Errors.Report(ErrorCodes.FileAccessFailed, exLayout, "App.xaml.OnStartup.LayoutMig");
            }

            UsrPref pref;

            try
            {
                pref = UsrPref.Load();

                var configuredDefaultLanguage = AppCfgSvc.Current.Languages?.Default;
                pref.Lang = NormalizeLanguageCode(
                    LangDirSv.ResolveStartupLanguageCode(
                        pref.LangSet,
                        pref.Lang,
                        configuredDefaultLanguage));
            }
            catch (Exception exL363)
            {
                AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, exL363, "App.xaml.OnStartup.LoadPreferences");
                pref = new UsrPref
                {
                    Lang = "en",
                    LangSet = false
                };
            }

            StartupPreferences = pref;
            StartupTiming.Mark("PrefsLoaded");

            // Adopt the language immediately (before any window).
            // SetApplicationLanguage sets CurrentLanguageCode + Culture +
            // Localization.SetLanguage (raises LanguageChanged) + ApplyToAllWindows.
            SetApplicationLanguage(pref.Lang);

            // Install the Options-governed display formats program-wide
            // (OPTWIN_SECTIONS §3.2): every quantity/price/date the
            // program prints or shows follows NumFmt.Current from here
            // on; Options saves refresh it live (OptWin.Save).
            NumFmt.Current = pref.ToNumFmtSettings();
            SearchMatch.CurrentWordBeginnings = pref.SearchByWordBeginnings;

            StartupTiming.Mark("LanguageAdopted");

            // ---------- Dependency Injection ----------
            var services = new ServiceCollection();
            AppHost.ConfigureDesktopServices(services);
            _serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions
            {
                ValidateScopes = true
            });

            StartupTiming.Mark("ContainerBuilt");

            // ---------- Initialize Application Host ----------
            // The host has no dependency on company migrations. Initialize it
            // first so the splash can use the real logging, licensing and
            // security services while database preparation runs in the background.
            AppHost.Initialize(_serviceProvider);

            // The LogServ exists now: flush the buffered phase marks
            // in order, then write later marks directly.
            StartupTiming.GoLive();
            StartupTiming.Mark("AppHostInitialized");

            try
            {
                AppHost.Logging?.LogLifecycle(
                    "Application startup",
                    $"Args={e.Args.Length}; BaseDirectory={AppDomain.CurrentDomain.BaseDirectory}; " +
                    $"Lang={CurrentLanguageCode}");
            }
            catch (Exception exL431)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL431, "App.xaml.OnStartup");
            }

            // ---------- Vendor activation (employees only) ----------
            // The bundled PostgreSQL password is set only by ShouTech
            // employees during installation/activation. The installer
            // (or an employee) runs the app with this switch; no
            // customer-facing window reaches the activation window.
            if (Array.Exists(e.Args, a => string.Equals(
                    a, "--vendor-activate-postgres", StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    new ShouTech.App.Views.VendorPgWin(CurrentLanguageCode).ShowDialog();
                }
                catch (Exception exVendor)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.NonFatalInternalFailure, exVendor,
                        "App.xaml.OnStartup.VendorPg");
                }
                Shutdown(0);
                return;
            }

            // ---------- Run startup sequence ----------
            // Prepare schemas off the UI thread. The splash waits for this
            // task before checking companies or allowing the user to proceed.
            StartupPreparation = Task.Run(async () =>
            {
                await SchemaBootstrapper.EnsureSchemaAsync().ConfigureAwait(false);
                StartupTiming.Mark("SchemaEnsured");

                // Install database-level audit triggers before any business
                // screen can mutate data. A missing company database is valid.
                try
                {
                    await RecycleBinSvc.InitializeAuditInfrastructureAsync()
                        .ConfigureAwait(false);
                }
                catch (Exception auditEx)
                {
                    try
                    {
                        AppHost.Logging?.LogWarning(
                            "Audit",
                            "Delete-audit bootstrap deferred until a company database is available: " +
                            auditEx.Message);
                    }
                    catch (Exception loggingEx)
                    {
                        AppHost.Errors.Report(
                            ErrorCodes.NonFatalInternalFailure,
                            loggingEx,
                            "App.StartupPreparation.Audit");
                    }
                }

                StartupTiming.Mark("AuditInfraEnsured");
            });

            // Pass pref so the file is not read again and the language stays consistent.
            RunStartupSequence(pref);
        }

        // ====================================================================
        // DOMAIN / PROCESS UNHANDLED EXCEPTION
        // ====================================================================
        private static void CurrentDomain_UnhandledException(
            object sender,
            UnhandledExceptionEventArgs args)
        {
            try
            {
                if (args.ExceptionObject is Exception ex)
                {
                    var info = ResolveErrorForDialog(ex, ErrorCodes.AppDomainUnhandled);

                    AppHost.Logging.LogError(
                        "Global",
                        info.Code,
                        $"Unhandled AppDomain exception. IsTerminating={args.IsTerminating}",
                        ex);

                    AppHost.Logging.LogLifecycle(
                        "Unhandled exception",
                        ex.GetType().FullName ?? ex.GetType().Name);

                    ShowErrorDialog(info, "Unexpected Error");
                }
                else
                {
                    AppHost.Logging.LogError(
                        "Global",
                        ErrorCodes.AppDomainUnhandled,
                        $"Unhandled AppDomain exception object. IsTerminating={args.IsTerminating}");
                }
            }
            catch (Exception exL471)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL471, "App.xaml.CurrentDomain_UnhandledException");
            }
        }

        // ====================================================================
        // UNOBSERVED TASK EXCEPTION
        // ====================================================================
        private static void TaskScheduler_UnobservedTaskException(
            object? sender,
            UnobservedTaskExceptionEventArgs args)
        {
            try
            {
                var taskCode = AppHost.Errors.Classify(args.Exception);
                if (taskCode == ErrorCodes.Unknown)
                    taskCode = ErrorCodes.UnobservedTaskException;

                AppHost.Logging.LogError(
                    "Global",
                    taskCode,
                    "Unobserved task exception.",
                    args.Exception);

                args.SetObserved();
            }
            catch (Exception exL495)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL495, "App.xaml.TaskScheduler_UnobservedTaskException");
            }
        }

        // ====================================================================
        // GLOBAL WESTERN-DIGIT POLICY
        // ====================================================================
        private static void ApplyWesternDigitPresentation(Window window)
        {
            try
            {
                NumberSubstitution.SetCultureSource(window, NumberCultureSource.Override);
                NumberSubstitution.SetCultureOverride(window, CultureInfo.GetCultureInfo("en-US"));
                NumberSubstitution.SetSubstitution(window, NumberSubstitutionMethod.European);
            }
            catch (Exception exL509)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL509, "App.xaml.ApplyWesternDigitPresentation");
            }
        }

        private static string ConvertToWesternDigits(string value)
        {
            if (string.IsNullOrEmpty(value)) return value;

            var chars = value.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (chars[i] >= '\u0660' && chars[i] <= '\u0669')
                    chars[i] = (char)('0' + chars[i] - '\u0660');
                else if (chars[i] >= '\u06F0' && chars[i] <= '\u06F9')
                    chars[i] = (char)('0' + chars[i] - '\u06F0');
            }

            return new string(chars);
        }

        private static void GlobalWesternDigitTextInput(object sender, TextCompositionEventArgs e)
        {
            try
            {
                if (sender is not TextBox textBox ||
                    string.IsNullOrEmpty(e.Text))
                    return;

                var western = ConvertToWesternDigits(e.Text);
                if (string.Equals(western, e.Text, StringComparison.Ordinal)) return;

                e.Handled = true;
                var start = textBox.SelectionStart;
                textBox.SelectedText = western;
                textBox.CaretIndex = start + western.Length;
            }
            catch (Exception exL545)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL545, "App.xaml.GlobalWesternDigitTextInput");
            }
        }

        private static void GlobalWesternDigitPasting(
            object sender, DataObjectPastingEventArgs e)
        {
            try
            {
                if (sender is not TextBox textBox
                    || !e.DataObject.GetDataPresent(DataFormats.UnicodeText))
                    return;
                var text = e.DataObject.GetData(DataFormats.UnicodeText) as string;
                if (string.IsNullOrEmpty(text))
                    return;
                var western = ConvertToWesternDigits(text);
                if (string.Equals(western, text, StringComparison.Ordinal))
                    return;
                e.CancelCommand();
                var start = textBox.SelectionStart;
                textBox.SelectedText = western;
                textBox.CaretIndex = start + western.Length;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.xaml.GlobalWesternDigitPasting");
            }
        }

        // ====================================================================
        // GLOBAL WINDOW LOGGING + DIRECTION
        // ====================================================================
        private static void GlobalWindowLoaded(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                if (sender is Window window)
                {
                    ApplyWesternDigitPresentation(window);
                    // THE shell-context application point: every window —
                    // BaseWin-derived or Window-derived — receives the
                    // shell's CURRENT language/direction + context stamps
                    // and runtime RTL subtree sense-and-flip pass.
                    EnforceCommandedWindowAlignment(window, "GlobalWindowLoaded");

                    // Center every non-shell Window-derived surface on first
                    // display. Do not use CenterOwner: the owner may be minimized.
                    // BaseWin restores saved geometry and centers first-open windows
                    // in its own centralized geometry lifecycle.
                    if (window is not BaseWin &&
                        !ReferenceEquals(window, Current?.MainWindow) &&
                        !FirstWindowPlacement.TryGetValue(window, out _))
                    {
                        FirstWindowPlacement.Add(window, new object());
                        var workArea = SystemParameters.WorkArea;
                        var width = Math.Min(
                            Math.Max(window.ActualWidth > 0 ? window.ActualWidth : window.Width,
                                window.MinWidth > 0 ? window.MinWidth : 0),
                            workArea.Width);
                        var height = Math.Min(
                            Math.Max(window.ActualHeight > 0 ? window.ActualHeight : window.Height,
                                window.MinHeight > 0 ? window.MinHeight : 0),
                            workArea.Height);
                        if (width > 0 && height > 0)
                        {
                            window.WindowStartupLocation = WindowStartupLocation.Manual;
                            window.Left = workArea.Left + Math.Max(0, (workArea.Width - width) / 2);
                            window.Top = workArea.Top + Math.Max(0, (workArea.Height - height) / 2);
                        }
                    }

                    // One activation owner for the shared shell status time.
                    // This covers both BaseWin-derived and direct Window forms.
                    window.Activated -= GlobalWindowActivated;
                    window.Activated += GlobalWindowActivated;
                    window.Closed -= GlobalWindowClosed;
                    window.Closed += GlobalWindowClosed;

                    AppHost.Logging.LogLifecycle(
                        "Window loaded",
                        $"Type={window.GetType().FullName}; " +
                        $"Title={window.Title}; " +
                        $"Main={ReferenceEquals(window, Current?.MainWindow)}; " +
                        $"Flow={window.FlowDirection}; " +
                        $"Lang={CurrentLanguageCode}; " +
                        $"Context={ShellContext.Describe(window)}");

                    if (window is not SplWin)
                        ApplyCustomTitleBarColor(window);

                    void OnContentRendered(object? _, EventArgs __)
                    {
                        window.ContentRendered -= OnContentRendered;
                        EnforceCommandedWindowAlignment(window, "ContentRendered");
                    }

                    window.ContentRendered -= OnContentRendered;
                    window.ContentRendered += OnContentRendered;

                    // Re-apply the shell context once the visual tree is
                    // fully built so late-created chrome/templates adopt the
                    // commanded direction and full MWin context.
                    window.Dispatcher.BeginInvoke(
                        DispatcherPriority.Loaded,
                        new Action(() =>
                        {
                            EnforceCommandedWindowAlignment(window, "DispatcherLoaded");
                        }));
                }
            }
            catch (Exception exL589)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL589, "App.xaml.GlobalWindowLoaded");
            }
        }

        private static void GlobalWindowActivated(object? sender, EventArgs e)
        {
            if (sender is Window window)
                OperationStatusContext.ActivateWindow(window);
        }

        private static void GlobalWindowClosed(object? sender, EventArgs e)
        {
            if (sender is not Window closedWindow)
                return;

            OperationStatusContext.ReleaseWindow(closedWindow);

            // Restore the application surface after ANY owned or startup
            // window closes. This is registered as a Window class handler,
            // so it also covers startup windows that do not derive from BaseWin.
            // Never keep the ERP Topmost: return focus once, then let Windows
            // manage normal foreground activation when the user switches apps.
            try
            {
                var dispatcher = closedWindow.Dispatcher;
                dispatcher.BeginInvoke(
                    DispatcherPriority.ApplicationIdle,
                    new Action(() =>
                    {
                        try
                        {
                            var app = Current;
                            if (app is null)
                                return;

                            var appDispatcher = app.Dispatcher;
                            if (appDispatcher.HasShutdownStarted || appDispatcher.HasShutdownFinished)
                                return;

                            Window? target = null;
                            var main = app.MainWindow;

                            if (main != null &&
                                !ReferenceEquals(main, closedWindow) &&
                                main.IsVisible)
                            {
                                target = main;
                            }
                            else
                            {
                                // During startup the main shell may not exist yet.
                                // Return to the most recently visible startup surface.
                                foreach (Window candidate in app.Windows)
                                {
                                    if (!ReferenceEquals(candidate, closedWindow) &&
                                        candidate.IsVisible &&
                                        candidate.WindowState != WindowState.Minimized)
                                        target = candidate;
                                }
                            }

                            if (target is null)
                                return;

                            if (target.WindowState == WindowState.Minimized)
                                target.WindowState = WindowState.Normal;

                            if (!target.IsVisible)
                                target.Show();

                            target.Activate();
                            target.Focus();
                        }
                        catch (Exception exActivate)
                        {
                            AppHost.Errors.Report(
                                ErrorCodes.NonFatalInternalFailure,
                                exActivate,
                                "App.GlobalWindowClosed.RestoreApplicationFocus");
                        }
                    }));
            }
            catch (Exception exDispatch)
            {
                AppHost.Errors.Report(
                    ErrorCodes.NonFatalInternalFailure,
                    exDispatch,
                    "App.GlobalWindowClosed.ScheduleFocusRestore");
            }
        }

        /// <summary>
        /// Popup direction sync (RTL sweep 2026-11-24): a ContextMenu
        /// or ToolTip is a popup outside the window tree and does not
        /// inherit the window's FlowDirection. At open time, take the
        /// direction of the element the popup is placed on (which does
        /// inherit the live window direction); fall back to the
        /// application's current language direction when there is no
        /// placement target.
        /// </summary>
        private static void GlobalPopupOpened(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                if (sender is not FrameworkElement popup)
                    return;

                var target = popup switch
                {
                    ContextMenu menu => menu.PlacementTarget as FrameworkElement,
                    ToolTip tip => tip.PlacementTarget as FrameworkElement,
                    _ => null
                };

                popup.FlowDirection = target?.FlowDirection
                    ?? LangDirSv.GetFlowDirection(CurrentLanguageCode);
            }
            catch (Exception exL591)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL591, "App.xaml.GlobalPopupOpened");
            }
        }

        /// <summary>
        /// F1 routing for non-BaseWin windows (owner help decision
        /// 2026-11-24): every window maps to a help topic — the
        /// topic key is the window's class name by convention —
        /// and HelpWin answers gracefully (topic page or the
        /// topic-pending note over the manual), never a dead key.
        /// </summary>
        private static void GlobalWindowHelpKeyDown(object sender, KeyEventArgs e)
        {
            try
            {
                if (e.Key != Key.F1 || e.IsRepeat || sender is not Window window || window is HelpWin)
                    return;
                e.Handled = true;
                var help = new HelpWin(window.GetType().Name) { Owner = window };
                help.ShowDialog();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "App.GlobalWindowHelpKeyDown");
            }
        }

        // ====================================================================
        // UNIFIED NATIVE TITLE BAR COLOR (Windows 11)
        // ====================================================================
        [DllImport("dwmapi.dll", PreserveSig = true)]
        private static extern int DwmSetWindowAttribute(
            IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR    = 36;

        private static void ApplyCustomTitleBarColor(Window window)
        {
            try
            {
                var hwnd = new WindowInteropHelper(window).Handle;
                if (hwnd == IntPtr.Zero) return;

                int captionColor = 0x8B7D60;
                var result = DwmSetWindowAttribute(
                    hwnd, DWMWA_CAPTION_COLOR, ref captionColor, sizeof(int));

                if (result != 0) return;

                int textColor = 0xFFFFFF;
                var textResult = DwmSetWindowAttribute(
                    hwnd, DWMWA_TEXT_COLOR, ref textColor, sizeof(int));
                if (textResult != 0) return;
            }
            catch (Exception exL620)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL620, "App.xaml.ApplyCustomTitleBarColor");
                // Older Windows versions don't support this - ignore.
            }
        }

        private static void GlobalWindowUnloaded(
            object sender,
            RoutedEventArgs e)
        {
            try
            {
                if (sender is Window window)
                {
                    AppHost.Logging.LogLifecycle(
                        "Window unloaded",
                        $"Type={window.GetType().FullName}; Title={window.Title}");
                }
            }
            catch (Exception exL639)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL639, "App.xaml.GlobalWindowUnloaded");
            }
        }

        // ====================================================================
        // WPF DISPATCHER EXCEPTION
        // ====================================================================
        private static void Dispatcher_UnhandledException(
            object sender,
            DispatcherUnhandledExceptionEventArgs args)
        {
            try
            {
                var info = ResolveErrorForDialog(args.Exception, ErrorCodes.DispatcherUnhandled);

                AppHost.Logging.LogError(
                    "Global",
                    info.Code,
                    "Dispatcher unhandled exception.",
                    args.Exception);

                ShowErrorDialog(info, "Application Error");
            }
            catch (Exception exL661)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL661, "App.xaml.Dispatcher_UnhandledException");
            }

            args.Handled = true;
        }

        /// <summary>
        /// Resolves the catalog entry a global handler logs and shows:
        /// an <see cref="AppError"/> resolves by its own code, any other
        /// exception by classification, and anything unclassifiable by
        /// the handler's fallback code (SYS-0002 / SYS-0003). The raw
        /// exception message is never shown for a known error; it stays
        /// in the log.
        /// </summary>
        private static ErrorInfo ResolveErrorForDialog(Exception exception, string fallbackCode)
        {
            if (exception is AppError appError)
                return AppHost.Errors.Resolve(appError.Code, new List<object>(appError.Args).ToArray());

            var classified = AppHost.Errors.Classify(exception);
            return AppHost.Errors.Resolve(
                classified == ErrorCodes.Unknown ? fallbackCode : classified);
        }

        private static void ShowErrorDialog(ErrorInfo info, string titlePrefix)
        {
            var body = info.Message;

            if (!string.IsNullOrWhiteSpace(info.Hint))
                body += $"{Environment.NewLine}{Environment.NewLine}{info.Hint}";

            body += $"{Environment.NewLine}{Environment.NewLine}(Error {info.Code})";

            MessageBox.Show(
                body,
                $"{titlePrefix} — {info.Code}",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }

        // ====================================================================
        // STARTUP SEQUENCE
        // ====================================================================
        private void RunStartupSequence(UsrPref pref)
        {
            // The language was already set in OnStartup (SetApplicationLanguage).
            // Only the no-saved-language case (FirstRun) is handled here.
            if (!pref.LangSet)
            {
                bool accepted = false;
                string chosen = NormalizeLanguageCode(pref.Lang);

                try
                {
                    var langWin = new Lang(pref.Lang);

                    accepted = langWin.ShowDialog() == true;

                    if (accepted)
                        chosen = NormalizeLanguageCode(langWin.Selected);
                }
                catch (Exception exL738)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL738, "App.xaml.RunStartupSequence");
                    accepted = false;
                }

                if (!accepted)
                {
                    try { Shutdown(); } catch (Exception exL745) {
                        AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL745, "App.xaml.RunStartupSequence"); }
                    return;
                }

                pref.Lang = chosen;
                pref.LangSet = true;

                SetApplicationLanguage(chosen);

                try { pref.Save(); } catch (Exception exL754) {
                    AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, exL754, "App.xaml.RunStartupSequence.SavePreferences"); }
            }
            // else: the language is already adopted in OnStartup - no need to set it again.

            try
            {
                ShowSplashScreen();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.xaml.RunStartupSequence");
                try
                {
                    MessageBox.Show(
                        "Startup error: " + ex.Message,
                        "ShouTech ERP",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                catch (Exception exL772)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL772, "App.xaml.RunStartupSequence");
                }

                try
                {
                    ShowCompanySelection();
                }
                catch (Exception exL778)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL778, "App.xaml.RunStartupSequence");
                    try { ShowLogin(); }
                    catch (Exception exL781) {
                        AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL781, "App.xaml.RunStartupSequence"); Shutdown(); }
                }
            }
        }

        // ====================================================================
        // SPLASH SCREEN
        // ====================================================================
        public void ShowSplashScreen()
        {
            try
            {
                var splash =
                    _serviceProvider?.GetService<SplWin>()
                    ?? new SplWin();

                splash.Show();
                splash.Activate();
                StartupTiming.Mark("SplashShown");
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.xaml.ShowSplashScreen");
                try
                {
                    MessageBox.Show(
                        "Splash failed: " + ex.Message,
                        "ShouTech ERP",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
                catch (Exception exL810)
                {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL810, "App.xaml.ShowSplashScreen");
                }

                ShowCompanySelection();
            }
        }

        // ====================================================================
        // COMPANY SELECTION
        // ====================================================================
        public void ShowCompanySelection()
        {
            if (_serviceProvider is null)
                throw new InvalidOperationException(
                    "The dependency injection container has not been initialized.");

            foreach (Window window in Current.Windows)
            {
                if (window is ComWin existing)
                {
                    if (existing.WindowState == WindowState.Minimized)
                        existing.WindowState = WindowState.Normal;

                    if (!existing.IsVisible)
                        existing.Show();

                    existing.Activate();
                    existing.Focus();

                    return;
                }
            }

            var companyWindow = _serviceProvider.GetRequiredService<ComWin>();

            companyWindow.Show();
            companyWindow.Activate();
            companyWindow.Focus();
            StartupTiming.Mark("ComWinShown");
        }

        // ====================================================================
        // ====================================================================
        public void ShowLogin() => _ = ShowLoginAsync();

        private async Task ShowLoginAsync()
        {
            if (_serviceProvider is null)
                throw new InvalidOperationException(
                    "The dependency injection container has not been initialized.");

            try
            {
                await SchemaBootstrapper.EnsureSchemaAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.xaml.ShowLogin");
                MessageBox.Show(
                    "Could not prepare the company database:\n\n" + ex.Message,
                    "ShouTech ERP",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            foreach (Window window in Current.Windows)
            {
                if (window is LogWin existing)
                {
                    if (existing.WindowState == WindowState.Minimized)
                        existing.WindowState = WindowState.Normal;

                    if (!existing.IsVisible)
                        existing.Show();

                    existing.Activate();
                    existing.Focus();

                    return;
                }
            }

            var loginWindow = _serviceProvider.GetRequiredService<LogWin>();

            loginWindow.Show();
            loginWindow.Activate();
            loginWindow.Focus();
            StartupTiming.Mark("LogWinShown");
        }

        // ====================================================================
        // ====================================================================
        public void ShowMainApp() => _ = ShowMainAppAsync();

        private async Task ShowMainAppAsync()
        {
            StartupTiming.Mark("LoginCompleted");

            if (_serviceProvider is null)
                throw new InvalidOperationException(
                    "The dependency injection container has not been initialized.");

            try
            {
                await SchemaBootstrapper.EnsureSchemaAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.xaml.ShowMainApp");
                MessageBox.Show(
                    "Could not prepare the company database:\n\n" + ex.Message,
                    "ShouTech ERP",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            foreach (Window window in Current.Windows)
            {
                if (window is MWin existing)
                {
                    if (existing.WindowState == WindowState.Minimized)
                        existing.WindowState = WindowState.Normal;

                    if (!existing.IsVisible)
                        existing.Show();

                    MainWindow = existing;

                    existing.Activate();
                    existing.Focus();
                    RunPostResetSelfCheck(existing);

                    return;
                }
            }

            var mainWindow = _serviceProvider.GetRequiredService<MWin>();

            StartupTiming.Mark("MWinConstructed");

            MainWindow = mainWindow;

            mainWindow.Show();
            mainWindow.Activate();
            mainWindow.Focus();
            StartupTiming.Mark("MWinShown");
            RunPostResetSelfCheck(mainWindow);

            // First dispatcher idle after the shell is up = the user
            // can interact; this is the cold-start finish line.
            _ = mainWindow.Dispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle,
                new Action(() => StartupTiming.Mark("MWinInteractive")));
        }

        // ====================================================================
        // POST-RESET SELF-CHECK
        // ====================================================================
        // After a settings reset the app restarts with
        // --post-reset-check; once the user is back in the main
        // window the app checks itself (files, logs, company
        // data, backups, operations) and shows the plain result.
        private void RunPostResetSelfCheck(Window owner)
        {
            if (_postResetCheckStarted || !PrefReset.PostResetCheckRequested)
                return;
            _postResetCheckStarted = true;
            _ = RunPostResetSelfCheckAsync(owner);
        }

        private static async Task RunPostResetSelfCheckAsync(Window owner)
        {
            try
            {
                var report = await SelfChk.RunCurrentAsync();
                new ChkWin(report) { Owner = owner }.ShowDialog();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.ToolsHealthCheckFailed, ex, "App.PostResetSelfCheck");
                MessageBox.Show(
                    AppHost.Errors.Resolve(ErrorCodes.ToolsHealthCheckFailed).Message,
                    "ShouTech ERP",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        // ====================================================================
        // ====================================================================
        public static void RefreshSchema() => _ = RefreshSchemaAsync();

        public static async Task RefreshSchemaAsync()
        {
            try
            {
                SchemaBootstrapper.Reset();
                await SchemaBootstrapper.EnsureSchemaAsync();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.xaml.RefreshSchema");
                MessageBox.Show(
                    "Could not reinitialize the schema:\n\n" + ex.Message,
                    "ShouTech ERP",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        // ====================================================================
        // APPLICATION EXIT
        // ====================================================================
        protected override void OnExit(ExitEventArgs e)
        {
            try
            {
                AppHost.Logging.LogLifecycle(
                    "Application exit requested",
                    $"ExitCode={e.ApplicationExitCode}; ShutdownMode={ShutdownMode}");
            }
            catch (Exception exL975)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL975, "App.xaml.OnExit");
            }

            try
            {
                AppHost.Audit.LogSystemStopAsync()
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception exL983)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL983, "App.xaml.OnExit");
                // Shutdown must never be interrupted by audit logging.
            }

            try
            {
                AppHost.OnlineCoordinator?.StopCoordinator();

                // The root provider owns singleton disposal. Avoid disposing
                // the coordinator here and again when the provider is closed.
                if (_serviceProvider is null && AppHost.OnlineCoordinator is IDisposable disposableCoordinator)
                    disposableCoordinator.Dispose();
            }
            catch (Exception exL998)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL998, "App.xaml.OnExit");
                // Shutdown must never be interrupted by coordinator cleanup errors.
            }

            try
            {
                AppHost.DisposeCompanyScope();
                if (_serviceProvider is IDisposable disposableProvider)
                    disposableProvider.Dispose();
                _serviceProvider = null;
            }
            catch (Exception exL1002)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL1002, "App.xaml.OnExit.ServiceProvider");
                // Shutdown must never be interrupted by container disposal errors.
            }

            try
            {
                TrustedTimeService.Shared.StopAutoRefresh();
            }
            catch (Exception exTime)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exTime, "App.xaml.OnExit.TrustedTime");
            }

            try
            {
                AppHost.Logging.LogLifecycle(
                    "Application exit completed",
                    $"ExitCode={e.ApplicationExitCode}");
            }
            catch (Exception exL1009)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL1009, "App.xaml.OnExit");
            }

            base.OnExit(e);
        }
    }
}