using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using ShouTech.App.Configuration;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Full reset of the current user's settings to the first-run state
/// (RESET_SETTINGS_STUDY). Deletes only the current user's
/// preference stores — never company/business data and never
/// another user's settings — audit-logs the reset, then restarts
/// the app so the existing first-run path (language picker,
/// company choice) applies again.
/// </summary>
public static class PrefReset
{
    /// <summary>Restart argument asking the new process to run the
    /// post-reset self-check once the main window is up.</summary>
    public const string PostResetCheckArgument = "--post-reset-check";

    /// <summary>True while a reset is deleting the stores and the
    /// app is about to restart. Preference saves check this latch
    /// so a late save (window close, autosave) cannot resurrect
    /// the deleted settings.</summary>
    public static bool SavesSuppressed { get; private set; }

    public static void SuppressSavesForReset() => SavesSuppressed = true;

    /// <summary>Releases the latch after a failed reset rolled the
    /// stores back, so the running app keeps saving normally.</summary>
    internal static void ResumeSavesAfterFailedReset() => SavesSuppressed = false;

    /// <summary>True when this process was started by a settings
    /// reset and must run the self-check after login.</summary>
    public static bool PostResetCheckRequested =>
        Environment.GetCommandLineArgs().Any(arg =>
            string.Equals(arg, PostResetCheckArgument, StringComparison.OrdinalIgnoreCase));

    /// <summary>The exact stores a reset deletes.</summary>
    public sealed record Paths(
        string UserPrefs,
        string WindowState,
        string SearchWindow,
        string CashDrawer);

    public sealed record Request(string CompanyCode, string Username, Paths Paths);

    public enum Outcome
    {
        Cancelled,
        RestartStarted,
        ResetFailed,
        RestartFailed
    }

    public sealed record Result(
        Outcome Outcome,
        IReadOnlyList<string> DeletedPaths,
        Exception? Error);

    /// <summary>Production reset for the signed-in user in the
    /// current company. The confirmation delegate shows the
    /// warning; returning false changes nothing.</summary>
    public static async Task<Result> ResetCurrentUserAsync(Func<bool> confirm)
    {
        ArgumentNullException.ThrowIfNull(confirm);

        var company = AppState.CurrentCompanyCode ?? "no-company";
        var user = AppState.CurrentUser?.Username ?? "anonymous";
        var request = new Request(
            company,
            user,
            new Paths(
                AppPaths.UserPrefs,
                WinPref.UserStatePath(company, user),
                AppPaths.SearchWindowPrefs,
                CashDrawerService.SettingsFilePath));

        return await ResetAsync(
            request,
            () => Task.FromResult(confirm()),
            () => AuditResetAsync(company, user),
            () => RestartApplication(postResetCheck: true),
            () =>
            {
                // Live preferences are database rows now; the
                // staged file deletion below only removes any
                // not-yet-migrated legacy files.
                WinPref.DeleteBag(company, user);
                PrefDb.DeleteGlobal("usrpref");
                PrefDb.DeleteGlobal("serwin");
                PrefDb.DeleteGlobal("pos.cashDrawer");
            });
    }

    /// <summary>
    /// Core reset with injectable confirmation, audit, restart,
    /// and window-cache clearing so the harness can prove the
    /// behavior against temporary stores. Deletion is staged:
    /// every existing store is first moved aside, and only when
    /// all moves succeed are the staged copies deleted. Any
    /// failure rolls the stores back and resumes saving.
    /// </summary>
    public static async Task<Result> ResetAsync(
        Request request,
        Func<Task<bool>> confirmAsync,
        Func<Task> auditAsync,
        Action restart,
        Action? clearWindowCache = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(confirmAsync);
        ArgumentNullException.ThrowIfNull(auditAsync);
        ArgumentNullException.ThrowIfNull(restart);

        bool confirmed;
        try
        {
            confirmed = await confirmAsync();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsResetFailed, ex, "PrefReset.Confirm");
            return new Result(Outcome.ResetFailed, Array.Empty<string>(), ex);
        }

        if (!confirmed)
            return new Result(Outcome.Cancelled, Array.Empty<string>(), null);

        var targets = new[]
        {
            request.Paths.UserPrefs,
            request.Paths.WindowState,
            request.Paths.SearchWindow,
            request.Paths.CashDrawer
        };

        SuppressSavesForReset();
        clearWindowCache?.Invoke();

        var staged = new List<(string Original, string Backup)>();
        try
        {
            foreach (var path in targets)
            {
                if (string.IsNullOrWhiteSpace(path))
                    throw new InvalidOperationException("A settings store path is missing.");
                if (Directory.Exists(path))
                    throw new IOException($"A settings store path is a directory: {path}");
                if (!File.Exists(path))
                    continue;

                var backup = path + ".reset-" + Guid.NewGuid().ToString("N") + ".bak";
                File.Move(path, backup);
                staged.Add((path, backup));
            }

            // A load between the cache clear and the moves may
            // have repopulated the window-state cache; drop it
            // again so no in-memory copy survives the reset.
            clearWindowCache?.Invoke();

            foreach (var (_, backup) in staged)
                File.Delete(backup);
        }
        catch (Exception ex)
        {
            Rollback(staged);
            clearWindowCache?.Invoke();
            ResumeSavesAfterFailedReset();
            AppHost.Errors.Report(ErrorCodes.SettingsResetFailed, ex, "PrefReset.Reset");
            return new Result(Outcome.ResetFailed, Array.Empty<string>(), ex);
        }

        var deleted = staged.Select(s => s.Original).ToList();

        try
        {
            await auditAsync();
        }
        catch (Exception ex)
        {
            // The stores are already deleted; keep saves
            // suppressed so this session cannot resurrect them.
            // The production audit writer is best-effort and does
            // not throw, so this path is defensive only.
            AppHost.Errors.Report(ErrorCodes.SettingsResetFailed, ex, "PrefReset.Audit");
            return new Result(Outcome.ResetFailed, deleted, ex);
        }

        try
        {
            restart();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsResetRestartFailed, ex, "PrefReset.Restart");
            return new Result(Outcome.RestartFailed, deleted, ex);
        }

        return new Result(Outcome.RestartStarted, deleted, null);
    }

    private static void Rollback(List<(string Original, string Backup)> staged)
    {
        foreach (var (original, backup) in staged)
        {
            try
            {
                if (File.Exists(backup) && !File.Exists(original))
                    File.Move(backup, original);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.SettingsResetFailed, ex, "PrefReset.Rollback");
            }
        }
    }

    private static async Task AuditResetAsync(string company, string user)
    {
        // Store names only: no setting values, no paths, no
        // business data ever enter the audit record.
        const string details =
            "User settings reset to defaults; stores deleted: user preferences, window state, search window, cash drawer.";
        await SecurityAuditLog.WriteAsync(company, null, user, "USER_SETTINGS_RESET", details);
        await AppHost.Audit.LogUserActionAsync(user, "UserSettingsReset", details);
    }

    /// <summary>Starts a new process from the running executable
    /// (preserving its arguments) and shuts this one down.</summary>
    public static void RestartApplication(bool postResetCheck = false)
    {
        var commandLine = Environment.GetCommandLineArgs();
        var exe = Environment.ProcessPath
            ?? Process.GetCurrentProcess().MainModule?.FileName;
        if (string.IsNullOrWhiteSpace(exe))
            throw new InvalidOperationException("The application executable path is unavailable.");

        var startInfo = new ProcessStartInfo
        {
            FileName = exe,
            UseShellExecute = false,
            WorkingDirectory = AppContext.BaseDirectory
        };

        // Under the dotnet host (development), the first command
        // line entry is the application assembly and must be
        // passed again or the new process starts nothing.
        if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase)
            && commandLine.Length > 0)
            startInfo.ArgumentList.Add(commandLine[0]);

        foreach (var arg in commandLine.Skip(1))
            startInfo.ArgumentList.Add(arg);

        if (postResetCheck
            && !commandLine.Any(arg => string.Equals(arg, PostResetCheckArgument, StringComparison.OrdinalIgnoreCase)))
            startInfo.ArgumentList.Add(PostResetCheckArgument);

        Process.Start(startInfo);
        System.Windows.Application.Current?.Shutdown();
    }
}
