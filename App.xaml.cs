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
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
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
namespace ShouTech.App
{
    // ========================================================================
    //
    // ========================================================================
    internal static class SchemaBootstrapper
    {
        private static readonly object Gate = new();
        private static readonly HashSet<string> AppliedDatabases = new(StringComparer.Ordinal);

        /// <summary>
        /// Applies the canonical provider-specific migration chain to the active database.
        /// The same in-process migration engine is used by company creation. The administrative CLI runner remains separate and uses the same migration files and history/checksum contract.
        /// </summary>
        public static void EnsureSchema()
        {
            var connectionString = DatabaseRuntime.GetConnectionString();
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            EnsureSchema(DatabaseRuntime.GetProvider(), connectionString);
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
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                throw new AppError(
                    ErrorCodes.MigrationFailed,
                    "Company database connection is not configured; schema migrations cannot run.");

            var normalizedProvider = SchemaMigrator.NormalizeProvider(provider);
            // One canonical form for both the cache key and the runtime
            // comparison below (SQLite normalization / PG SSL mode).
            var normalizedConnection =
                DatabaseRuntime.PrepareConnectionString(connectionString, normalizedProvider)
                ?? connectionString.Trim();
            var databaseKey = normalizedProvider + "|" + normalizedConnection;

            lock (Gate)
            {
                if (AppliedDatabases.Contains(databaseKey))
                    return;

                var result = SchemaMigrator.ApplyAllAsync(normalizedProvider, normalizedConnection)
                    .GetAwaiter()
                    .GetResult();

                if (!result.Success)
                    throw new AppError(
                        result.ErrorCode ?? ErrorCodes.MigrationFailed, result.Message);

                AppliedDatabases.Add(databaseKey);
                StartupTiming.Mark("SchemaEnsured");
                if (result.AppliedCount > 0)
                    RecycleBinSvc.InvalidateAuditCache();

                // Audit triggers must exist before any business screen
                // can mutate this database. Only the CURRENT runtime
                // database is audited here (company-open configures it
                // before calling); a temp/backup target is not the
                // runtime database and must not be touched. Cached per
                // connection inside RecycleBinSvc, so repeat calls are
                // free. Failure stays non-fatal exactly as the former
                // pre-splash bootstrap treated it.
                try
                {
                    var runtime = DatabaseRuntime.GetConnectionString();
                    var runtimeKey = string.IsNullOrWhiteSpace(runtime)
                        ? null
                        : SchemaMigrator.NormalizeProvider(DatabaseRuntime.GetProvider())
                          + "|" + (DatabaseRuntime.PrepareConnectionString(
                                runtime, normalizedProvider) ?? runtime.Trim());
                    if (string.Equals(runtimeKey, databaseKey, StringComparison.Ordinal))
                    {
                        RecycleBinSvc.InitializeAuditInfrastructureAsync()
                            .GetAwaiter().GetResult();
                        StartupTiming.Mark("AuditInfraEnsured");
                    }
                }
                catch (Exception auditEx)
                {
                    try { AppHost.Logging?.LogWarning("Audit", "Delete-audit bootstrap deferred until a company database is available: " + auditEx.Message); }
                    catch (Exception exAuditLog) {
                        AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exAuditLog, "App.SchemaBootstrapper.Audit"); }
                }
            }
        }

        /// <summary>Company-open path: the full migration chain +
        /// audit bootstrap must never block the UI thread (Man
        /// live 2026-12-23: company selection froze ~2 minutes).
        /// Runs the same EnsureSchema on a worker thread; the
        /// in-process AppliedDatabases cache makes repeat opens
        /// of the same database return immediately.</summary>
        public static Task EnsureSchemaAsync(string provider, string connectionString)
            => Task.Run(() => EnsureSchema(provider, connectionString));

        public static void Reset()
        {
            lock (Gate)
                AppliedDatabases.Clear();
            RecycleBinSvc.InvalidateAuditCache();
        }

        public static void Reset(string connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString))
                return;

            lock (Gate)
                AppliedDatabases.Remove(connectionString.Trim());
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
    //  Earliest-possible entry point
    //
    //  The generated WPF Main constructed App and parsed App.xaml
    //  (merged VisuId/ShRibn dictionaries) with NO exception handler
    //  installed: handlers were only registered inside OnStartup.
    //  Any failure before that point — a missing NuGet runtime
    //  assembly at the first DI touch (2026-12-17: FileNotFound for
    //  Microsoft.Extensions.DependencyInjection.Abstractions after
    //  CopyLocalLockFileAssemblies=false emptied bin), a XAML
    //  resource failure, a static-initializer/type-load failure —
    //  killed the WinExe silently: exit 0xE0434352, no splash, no
    //  message, no log. Program.Main installs the handlers before
    //  the App object exists and turns every startup failure into
    //  a visible message + cataloged log line + exit code 1.
    //  RULE: never exit silently before a visible window.
    // ========================================================================
    public static class Program
    {
        // Single instance (audit 2026-12-30): the main program had
        // no guard, so a second copy could open the same company
        // database and surface as a file-lock failure at company
        // selection. One process owns the shell; a second launch
        // signals it to activate and exits. Root tools (--tool=)
        // bypass below. SHOUTECH_ALLOW_MULTI_INSTANCE=1 is the
        // explicit developer/test escape hatch.
        private static Mutex? _instanceMutex;
        private static EventWaitHandle? _activateSignal;

        /// <summary>Backup file double-clicked in Windows Explorer
        /// (.stb/.stei association, owner 2026-12-31), opened in
        /// the Restore Backup window after startup. Never restored
        /// automatically.</summary>
        internal static string? PendingBackupPath { get; private set; }

        internal static string? BackupPathFromArgs(string[] args)
        {
            foreach (var arg in args)
            {
                var ext = Path.GetExtension(arg);
                if (string.Equals(ext, ".stb", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(ext, ".stei", StringComparison.OrdinalIgnoreCase))
                    return Path.GetFullPath(arg);
            }
            return null;
        }

        private static void StartBackupPipeServer()
        {
            var thread = new Thread(() =>
            {
                while (true)
                {
                    try
                    {
                        using var server = new NamedPipeServerStream(
                            "ShouTech.ERP.OpenBackup", PipeDirection.In);
                        server.WaitForConnection();
                        using var reader = new StreamReader(server);
                        var path = reader.ReadLine();
                        if (string.IsNullOrWhiteSpace(path)) continue;
                        System.Windows.Application.Current?.Dispatcher
                            .BeginInvoke(() =>
                                (System.Windows.Application.Current as App)
                                    ?.ShowRestoreBackupWindow(path.Trim()));
                    }
                    catch (Exception ex)
                    {
                        AppHost.Errors.Report(
                            ErrorCodes.NonFatalInternalFailure, ex,
                            "Program.BackupPipe");
                        return;
                    }
                }
            })
            { IsBackground = true, Name = "ShouTech.BackupPipe" };
            thread.Start();
        }

        private static void SendBackupToRunningInstance(string path)
        {
            try
            {
                using var client = new NamedPipeClientStream(
                    ".", "ShouTech.ERP.OpenBackup", PipeDirection.Out);
                client.Connect(2000);
                using var writer = new StreamWriter(client);
                writer.WriteLine(path);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(
                    ErrorCodes.NonFatalInternalFailure, ex,
                    "Program.SendBackupToRunningInstance");
            }
        }

        private static bool TryAcquireSingleInstance()
        {
            if (string.Equals(
                    Environment.GetEnvironmentVariable(
                        "SHOUTECH_ALLOW_MULTI_INSTANCE"),
                    "1", StringComparison.Ordinal))
                return true;
            _instanceMutex = new Mutex(
                initiallyOwned: true,
                @"Local\ShouTech.ERP.SingleInstance",
                out var createdNew);
            if (createdNew)
            {
                _activateSignal = new EventWaitHandle(
                    false, EventResetMode.AutoReset,
                    @"Local\ShouTech.ERP.Activate");
                var signal = _activateSignal;
                var waiter = new Thread(() =>
                {
                    while (signal.WaitOne())
                    {
                        try
                        {
                            System.Windows.Application.Current?.Dispatcher
                                .BeginInvoke(() =>
                                {
                                    var window = System.Windows.Application
                                        .Current?.MainWindow;
                                    if (window is null) return;
                                    if (window.WindowState ==
                                        System.Windows.WindowState.Minimized)
                                        window.WindowState =
                                            System.Windows.WindowState.Normal;
                                    window.Activate();
                                });
                        }
                        catch (Exception ex)
                        {
                            AppHost.Errors.Report(
                                ErrorCodes.NonFatalInternalFailure, ex,
                                "Program.SingleInstanceActivate");
                        }
                    }
                })
                { IsBackground = true, Name = "ShouTech.ActivateWaiter" };
                waiter.Start();
                StartBackupPipeServer();
                return true;
            }
            // Another copy owns the shell: ask it to come forward.
            try
            {
                using var signal = EventWaitHandle.OpenExisting(
                    @"Local\ShouTech.ERP.Activate");
                signal.Set();
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // Owner is between mutex and signal creation, or
                // exiting; exiting quietly is still correct.
            }
            return false;
        }

        [STAThread]
        public static int Main(string[] args)
        {
            App.InstallEarliestHandlers();
            // Owner layout 2026-12-30: ShouTech/Data + Backups
            // only; migrate the old ERP tree before anything
            // reads preferences or companies.
            LayoutMig.Run();
            // Root-tool entry from the icon right-click menu (Jump
            // List tasks and Explorer verbs pass --tool=<id>): launch
            // the standalone tool beside the main program and exit,
            // so repair/contact work even when the main window cannot
            // open. Unknown tools fall through to normal startup.
            foreach (var arg in args)
            {
                if (!arg.StartsWith("--tool=", StringComparison.OrdinalIgnoreCase))
                    continue;
                var tool = ShouTech.Tools.ToolCat.Find(arg["--tool=".Length..]);
                if (tool is null || tool.ExeName.Length == 0)
                    break;
                var exe = Path.Combine(AppContext.BaseDirectory, tool.ExeName);
                if (!File.Exists(exe))
                    break;
                Process.Start(new ProcessStartInfo
                {
                    FileName = exe,
                    WorkingDirectory = AppContext.BaseDirectory,
                    UseShellExecute = true,
                });
                return 0;
            }
            PendingBackupPath = BackupPathFromArgs(args);
            if (!TryAcquireSingleInstance())
            {
                if (PendingBackupPath != null)
                    SendBackupToRunningInstance(PendingBackupPath);
                return 0;
            }
            try
            {
                var app = new App();
                app.InitializeComponent();
                return app.Run();
            }
            catch (Exception ex)
            {
                App.ReportFatalStartupFailure(ex, "Program.Main");
                return 1;
            }
        }
    }

    /// <summary>Pure startup-exit decisions, unit-tested directly.</summary>
    internal static class StartupGuard
    {
        /// <summary>An unhandled error with no visible window must end
        /// the process (after a visible message), never leave an
        /// invisible zombie or die silently.</summary>
        public static bool ShouldExitAfterUnhandled(bool anyVisibleWindow)
            => !anyVisibleWindow;

        public static string FormatFallbackLogLine(
            string code, string name, string context, Exception exception, DateTime now)
            => $"[{now:yyyy-MM-dd HH:mm:ss.fff}] [SYS-ERROR] [Errors] " +
               $"[Company=-] [User=-] {name} | Code={code} | {context} | " +
               $"{exception.GetType().FullName}: {exception.Message}" +
               Environment.NewLine + exception + Environment.NewLine;
    }

    // ========================================================================
    //  Application
    // ========================================================================
    public partial class App : System.Windows.Application
    {
        private IServiceProvider? _serviceProvider;
        private static int _earliestHandlersInstalled;

        public App()
        {
            // Before InitializeComponent parses App.xaml: dispatcher
            // failures during resource loading are reported, not fatal-silent.
            DispatcherUnhandledException += Dispatcher_UnhandledException;
        }

        internal static void InstallEarliestHandlers()
        {
            if (Interlocked.Exchange(ref _earliestHandlersInstalled, 1) != 0)
                return;
            AppDomain.CurrentDomain.UnhandledException +=
                CurrentDomain_UnhandledException;
            TaskScheduler.UnobservedTaskException +=
                TaskScheduler_UnobservedTaskException;
        }

        internal static bool HasVisibleWindow()
        {
            try
            {
                if (Current is null)
                    return false;
                foreach (Window window in Current.Windows)
                    if (window.IsVisible)
                        return true;
                return false;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// Terminal startup-failure report: cataloged log line through
        /// the central error service, a direct append to
        /// log/errors.log + log/log.log in the app folder (evidence
        /// beside the program even when AppHost/logging itself is the
        /// thing that failed or resolved elsewhere), and a visible
        /// message. Never throws — it is the last line of defense.
        /// </summary>
        internal static void ReportFatalStartupFailure(Exception exception, string context)
        {
            var logPath = string.Empty;
            try
            {
                AppHost.Errors.Report(ErrorCodes.StartupFailed, exception, context);
            }
            catch
            {
                // Direct file append below is the fallback; reporting
                // must never throw into the fatal path.
                // terminal fallback: the reporter itself failed.
            }

            try
            {
                // Owner 2026-12-30: writes only to ProgramData /
                // AppData Local, and only log.log keeps a readable
                // name. Fatal evidence appends there.
                var logDir = LogServ.ResolveLogDirectory();
                Directory.CreateDirectory(logDir);
                var line = StartupGuard.FormatFallbackLogLine(
                    ErrorCodes.StartupFailed, "StartupFailed", context,
                    exception, DateTime.Now);
                File.AppendAllText(Path.Combine(logDir, "log.log"), line);
                logPath = Path.Combine(logDir, "log.log");
            }
            catch
            {
                try
                {
                    var logDir = Path.Combine(
                        Environment.GetFolderPath(
                            Environment.SpecialFolder.LocalApplicationData),
                        "ShouTech", "Data");
                    Directory.CreateDirectory(logDir);
                    var line = StartupGuard.FormatFallbackLogLine(
                        ErrorCodes.StartupFailed, "StartupFailed", context,
                        exception, DateTime.Now);
                    File.AppendAllText(Path.Combine(logDir, "log.log"), line);
                    logPath = Path.Combine(logDir, "log.log");
                }
                catch
                {
                    // Nowhere writable; the message box below still
                    // shows (terminal fallback: no log sink exists).
                }
            }

            try
            {
                string message;
                try
                {
                    message = AppHost.Errors.Resolve(ErrorCodes.StartupFailed).Message;
                }
                catch
                {
                    message = "The application could not start.";
                }

                var body = message + Environment.NewLine + Environment.NewLine +
                    exception.GetType().Name + ": " + exception.Message +
                    Environment.NewLine + Environment.NewLine +
                    "(Error " + ErrorCodes.StartupFailed + ")" +
                    (logPath.Length == 0
                        ? string.Empty
                        : Environment.NewLine + "Details: " + logPath);
                MessageBox.Show(body, "ShouTech ERP — " + ErrorCodes.StartupFailed,
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }
            catch
            {
                // Even the message box failed (no desktop/session);
                // the cataloged log line above is the record
                // (terminal fallback: nothing left to report through).
            }
        }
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
                // ONE pass per concern. LanguageChanged subscribers
                // already relocalize (UiLoczr, coalesced), re-mirror
                // internal windows (ShellContext sync, deduplicated)
                // and refresh the main window; the former extra
                // SenseAndFlipAllOpenWindows full-tree walk and the
                // AlignmentCommanded re-sync here multiplied the
                // same work until the window froze (live report
                // 2026-12-31: any non-English switch froze the
                // program). Direction is set once on each window
                // root and inherited — the Microsoft WPF pattern —
                // never forced per control.
                try { LangDirSv.ApplyToAllWindows(langCode); } catch (Exception exL250) {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL250, "App.xaml.SetApplicationLanguage"); }
                try { UiLoczr.ScheduleApplyToAllWindows(); } catch (Exception exL251) {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL251, "App.xaml.SetApplicationLanguage"); }
                try { ShellContext.RestampAllOpenWindows(); } catch (Exception exSync) {
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exSync, "App.xaml.SetApplicationLanguage.Sync"); }
            }

            try
            {
                if (Current?.Dispatcher is { } dispatcher &&
                    !dispatcher.HasShutdownStarted &&
                    !dispatcher.HasShutdownFinished)
                {
                    // Always yield back to WPF first. Input, move, close and
                    // paint must not wait behind the language refresh batch.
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
            // Whole-body guard: anything escaping startup (DI build,
            // AppHost.Initialize, language/format adoption, first
            // window) is shown + catalog-logged and exits 1 — never
            // the silent 0xE0434352 death with no window and no log.
            try
            {
                OnStartupCore(e);
            }
            catch (Exception ex)
            {
                ReportFatalStartupFailure(ex, "App.OnStartup");
                try { Shutdown(1); }
                catch { Environment.Exit(1); }
            }
        }


        /// <summary>
        /// Icon right-click menu (stages 14-16): Jump List tasks for
        /// contact, database repair, server information, program
        /// repair/update and re-activation. Each task relaunches this
        /// exe with --tool=&lt;id&gt;, which starts the standalone tool.
        /// </summary>
        private static void InstallJumpListTasks()
        {
            try
            {
                var jumpList = new System.Windows.Shell.JumpList();
                foreach (var (id, title) in new[]
                {
                    ("supp", "Contact company"),
                    ("fix", "Repair databases"),
                    ("srv", "Server information"),
                    ("upd", "Repair / update program"),
                    ("act", "Re-activate program"),
                })
                {
                    jumpList.JumpItems.Add(new System.Windows.Shell.JumpTask
                    {
                        Title = title,
                        Arguments = $"--tool={id}",
                        ApplicationPath = Environment.ProcessPath,
                        WorkingDirectory = AppContext.BaseDirectory,
                    });
                }
                System.Windows.Shell.JumpList.SetJumpList(Current, jumpList);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.JumpList");
            }
        }

        private void OnStartupCore(StartupEventArgs e)
        {
            StartupTiming.Mark("OnStartup.Begin");
            base.OnStartup(e);
            InstallJumpListTasks();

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

            // Global exception handlers were installed before the App
            // object existed (Program.Main / App constructor); see
            // InstallEarliestHandlers. Registering them here again
            // would double-report every failure.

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

            // No database work before the splash: schema migration and
            // audit-trigger installation run at company-open
            // (SchemaBootstrapper.EnsureSchema, called by ComWin before
            // login and again, cached, by ShowLogin/ShowMainApp) against
            // the SELECTED company. The former pre-splash block migrated
            // whatever default connection was configured -- delaying the
            // first visible pixel, and doing the work twice when the
            // user then opened a different company.

            // ---------- Initialize Application Host ----------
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
                    ReportFatalStartupFailure(exVendor, "App.OnStartup.VendorPg");
                    Shutdown(1);
                    return;
                }
                Shutdown(0);
                return;
            }

            // ---------- Run startup sequence ----------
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
            // Bulletproof: this handler may run before AppHost/logging
            // exists (that is exactly when it is needed most), so it
            // goes through the never-throwing fatal reporter, which
            // also appends directly to log/errors.log in the app
            // folder. The old body called AppHost.Logging first; if
            // that threw, the catch swallowed it and the process died
            // with no message and no log.
            var exception = args.ExceptionObject as Exception
                ?? new InvalidOperationException(
                    "Unhandled AppDomain exception object: " + args.ExceptionObject);
            ReportFatalStartupFailure(exception,
                $"AppDomain.Unhandled IsTerminating={args.IsTerminating}");
            if (args.IsTerminating)
                Environment.Exit(1);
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
                // The dialog/log path itself failed: fall back to the
                // never-throwing fatal reporter so the failure is
                // still visible and catalog-logged.
                ReportFatalStartupFailure(args.Exception,
                    "Dispatcher.Unhandled (handler failed: " + exL661.Message + ")");
            }

            args.Handled = true;

            // With a visible window the app can continue; with none
            // (startup phase, hidden splash) swallowing the error
            // would leave an invisible zombie process. The message
            // above was shown; now exit explicitly with code 1.
            if (StartupGuard.ShouldExitAfterUnhandled(HasVisibleWindow()))
            {
                try { Current?.Shutdown(1); }
                catch { Environment.Exit(1); }
            }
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

        // One global error dialog at a time, and the same code is
        // not re-shown in a burst: a repeating dispatcher fault
        // (Analysis SYS-0002 cascade, Man 2026-12-25) queued a
        // dialog per retry and buried the window. Repeats are
        // still logged by the caller; only the dialog dedupes.
        private static int _errorDialogOpen;
        private static string _lastErrorDialogCode = string.Empty;
        private static DateTime _lastErrorDialogAt = DateTime.MinValue;
        private static int _suppressedErrorDialogs;

        private static void ShowErrorDialog(ErrorInfo info, string titlePrefix)
        {
            if (Interlocked.Exchange(ref _errorDialogOpen, 1) == 1)
            {
                Interlocked.Increment(ref _suppressedErrorDialogs);
                return;
            }
            try
            {
                var now = DateTime.UtcNow;
                if (info.Code == _lastErrorDialogCode &&
                    now - _lastErrorDialogAt < TimeSpan.FromSeconds(15))
                {
                    Interlocked.Increment(ref _suppressedErrorDialogs);
                    return;
                }
                _lastErrorDialogCode = info.Code;
                _lastErrorDialogAt = now;
                ShowErrorDialogCore(info, titlePrefix);
            }
            finally
            {
                Interlocked.Exchange(ref _errorDialogOpen, 0);
            }
        }

        private static void ShowErrorDialogCore(ErrorInfo info, string titlePrefix)
        {
            var body = info.Message;

            if (!string.IsNullOrWhiteSpace(info.Hint))
                body += $"{Environment.NewLine}{Environment.NewLine}{info.Hint}";

            var suppressed = Interlocked.Exchange(ref _suppressedErrorDialogs, 0);
            if (suppressed > 0)
                body += $"{Environment.NewLine}{Environment.NewLine}" +
                    $"(+{suppressed} repeated)";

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
                Exception? langFailure = null;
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
                    // A dialog FAILURE is not a user cancel: it must
                    // never become the old silent Shutdown() with no
                    // window, no message, exit 0.
                    langFailure = exL738;
                    accepted = false;
                }

                if (!accepted)
                {
                    if (langFailure is not null)
                    {
                        ReportFatalStartupFailure(langFailure,
                            "App.RunStartupSequence.FirstRunLanguage");
                        Shutdown(1);
                    }
                    else
                    {
                        // The user saw the picker and cancelled: a
                        // deliberate exit, recorded in the log.
                        try
                        {
                            AppHost.Logging?.LogLifecycle("Startup",
                                "First-run language selection cancelled by user; exiting.");
                        }
                        catch (Exception exL745)
                        {
                            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, exL745, "App.xaml.RunStartupSequence");
                        }
                        Shutdown(0);
                    }
                    return;
                }

                pref.Lang = chosen;
                pref.LangSet = true;

                SetApplicationLanguage(chosen);

                try { pref.Save(); } catch (Exception exL754) {
                    AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, exL754, "App.xaml.RunStartupSequence.SavePreferences"); }
            }
            // else: the language is already adopted in OnStartup - no need to set it again.

            if (Program.PendingBackupPath != null)
            {
                ShowRestoreBackupWindow(Program.PendingBackupPath);
                return;
            }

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
                    catch (Exception exL781)
                    {
                        ReportFatalStartupFailure(exL781, "App.RunStartupSequence.Fallback");
                        Shutdown(1);
                    }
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

                try
                {
                    ShowCompanySelection();
                }
                catch (Exception exCompany)
                {
                    ReportFatalStartupFailure(exCompany, "App.ShowSplashScreen.Fallback");
                    Shutdown(1);
                }
            }
        }

        /// <summary>Restore Backup window for a double-clicked
        /// backup file. On close (restored or not) the Companies
        /// window opens when no shell exists yet, so the restored
        /// company is in its list and opens with its own
        /// username/password - never auto-login.</summary>
        public void ShowRestoreBackupWindow(string path)
        {
            foreach (Window window in Current.Windows)
                if (window is BkpOpenWin existing)
                {
                    existing.Activate();
                    return;
                }
            var win = new BkpOpenWin(path);
            win.Closed += (_, _) =>
            {
                try
                {
                    if (!HasVisibleWindow())
                        ShowCompanySelection();
                }
                catch (Exception ex)
                {
                    AppHost.Errors.Report(
                        ErrorCodes.CompanyOpenFailed, ex,
                        "App.ShowRestoreBackupWindow.Closed");
                    if (!HasVisibleWindow()) Shutdown(1);
                }
            };
            win.Show();
            win.Activate();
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
        public void ShowLogin()
        {
            if (_serviceProvider is null)
                throw new InvalidOperationException(
                    "The dependency injection container has not been initialized.");

            try
            {
                SchemaBootstrapper.EnsureSchema();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.xaml.ShowLogin");
                MessageBox.Show(
                    "Could not prepare the company database:\n\n" + ex.Message,
                    "ShouTech ERP",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                // No visible window + explicit shutdown mode would
                // leave an invisible zombie process.
                if (!HasVisibleWindow())
                    Shutdown(1);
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
        public void ShowMainApp()
        {
            StartupTiming.Mark("LoginCompleted");

            if (_serviceProvider is null)
                throw new InvalidOperationException(
                    "The dependency injection container has not been initialized.");

            try
            {
                SchemaBootstrapper.EnsureSchema();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "App.xaml.ShowMainApp");
                MessageBox.Show(
                    "Could not prepare the company database:\n\n" + ex.Message,
                    "ShouTech ERP",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                // No visible window + explicit shutdown mode would
                // leave an invisible zombie process.
                if (!HasVisibleWindow())
                    Shutdown(1);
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
            mainWindow.Dispatcher.BeginInvoke(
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
        public static void RefreshSchema()
        {
            try
            {
                SchemaBootstrapper.Reset();
                SchemaBootstrapper.EnsureSchema();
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