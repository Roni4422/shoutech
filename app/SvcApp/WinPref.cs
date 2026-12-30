using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Windows;

using ShouTech.App.Configuration;
using ShouTech.Domain;
namespace ShouTech.App.Services;

/// <summary>
/// Per-user preference store for window geometry and report column layouts.
///
/// Storage layout (never holds secrets): the bag JSON lives in
/// the company database user_preferences table (migration 218)
/// keyed by user, so it travels with the company backup; before
/// a company is open it lives in the system database keyed by
/// company/user. Legacy {company}_{user}.prefs.json files are
/// migrated once and archived, never written again (owner
/// decision 2026-12-30).
///
/// Every key is scoped by company + user + element so that two users on the
/// same machine never overwrite each other's layouts.
/// All failures are swallowed: preferences are a convenience, never a blocker.
/// </summary>
public static class WinPref
{
    /// <summary>On-disk schema version. A file written by a NEWER
    /// version is never trusted: the reader falls back to defaults
    /// for every window rather than guessing at a future shape.</summary>
    public const int CurrentVersion = 1;

    private sealed class PrefBag
    {
        public int Version { get; set; } = CurrentVersion;
        public Dictionary<string, GeometryRec> Geometry { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, List<ColumnRec>> ReportColumns { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> Values { get; set; } = new(StringComparer.Ordinal);
        public Dictionary<string, GridStateRec> GridStates { get; set; } = new(StringComparer.Ordinal);
    }

    /// <summary>Saved grid sort state (report grids): the column key
    /// the user sorted by and its direction.</summary>
    public sealed class GridStateRec
    {
        public string? SortKey { get; set; }
        public bool Ascending { get; set; } = true;
    }

    private sealed class GeometryRec
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public bool Maximized { get; set; }
    }

    /// <summary>Saved column layout entry for a report (visibility + order + width).</summary>
    public sealed class ColumnRec
    {
        public string Key { get; set; } = string.Empty;
        public bool Visible { get; set; } = true;
        public int Order { get; set; }
        public double Width { get; set; }
        // Width unit round-trip (Man 2026-12-30): a star fill
        // column saved as its expanded pixel width defeated fill
        // on reopen. Empty = legacy pixel record.
        public string Unit { get; set; } = string.Empty;
        public double Weight { get; set; }
    }

    private static readonly ConcurrentDictionary<string, PrefBag> Cache = new(StringComparer.Ordinal);
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private static readonly object IoLock = new();

    // ------------------------------------------------------------------
    // Window geometry
    // ------------------------------------------------------------------

    /// <summary>
    /// Restores the last saved SIZE/state for the window (position
    /// is always screen-centred, Man 2026-12-30). Returns true
    /// when a saved record was applied (the caller then skips the
    /// first-open size cap: a saved user geometry WINS over the cap —
    /// owner rule 2026-11-24). Validation follows the platform
    /// guidance: the saved rectangle is kept when a usable part of
    /// it intersects the VIRTUAL screen (negative coordinates are
    /// legal on multi-monitor setups and are validated by
    /// intersection, never by sign); when too little of it is
    /// visible (display removed, resolution changed), it falls back
    /// to a clamp inside the primary work area. A saved Minimized
    /// state is never restored — SaveGeometry records only
    /// Normal/Maximized, so a window minimized at close reopens
    /// with its RestoreBounds as a normal window.
    /// </summary>
    public static bool RestoreGeometry(Window window, string scope)
    {
        try
        {
            var bag = LoadBag(scope, out var elementKey);
            if (!bag.Geometry.TryGetValue(elementKey, out var rec))
            {
                // Company/admin defaults sit UNDER user overrides.
                var fallback = LoadDefaultsBag(scope);
                if (fallback is null || !fallback.Geometry.TryGetValue(elementKey, out rec))
                    return false;
            }

            // Man 2026-12-30: size and maximized state are restored,
            // but the POSITION is not — every window opens in the
            // middle of the screen regardless of where it (or the
            // main window) was left. A saved size larger than the
            // work area is trimmed to it.
            var work = SystemParameters.WorkArea;
            var width = Math.Min(Math.Max(rec.Width, window.MinWidth > 0 ? window.MinWidth : 400), work.Width);
            var height = Math.Min(Math.Max(rec.Height, window.MinHeight > 0 ? window.MinHeight : 300), work.Height);
            window.Width = width;
            window.Height = height;
            WindowCentering.CenterOnScreen(window);
            if (rec.Maximized)
                window.WindowState = WindowState.Maximized;
            return true;
        }
        catch (Exception exL77)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, exL77, "WinPref.RestoreGeometry");
            // Preference restore is best effort only.
            return false;
        }
    }

    /// <summary>Saves the current geometry of the window.</summary>
    public static void SaveGeometry(Window window, string scope)
    {
        try
        {
            var bag = LoadBag(scope, out var elementKey);
            var bounds = window.WindowState == WindowState.Normal
                ? new Rect(window.Left, window.Top, window.Width, window.Height)
                : window.RestoreBounds;

            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                return;

            bag.Geometry[elementKey] = new GeometryRec
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Width = bounds.Width,
                Height = bounds.Height,
                Maximized = window.WindowState == WindowState.Maximized
            };
            SaveBag(scope, bag);
        }
        catch (Exception exL106)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, exL106, "WinPref.SaveGeometry");
            // Preference save is best effort only.
        }
    }

    // ------------------------------------------------------------------
    // Report column layouts
    // ------------------------------------------------------------------

    /// <summary>Returns the saved column layout for a report, or null when absent.</summary>
    public static List<ColumnRec>? LoadReportColumns(string scope)
    {
        try
        {
            var bag = LoadBag(scope, out var elementKey);
            if (bag.ReportColumns.TryGetValue(elementKey, out var cols))
                return new List<ColumnRec>(cols);
            var fallback = LoadDefaultsBag(scope);
            return fallback is not null && fallback.ReportColumns.TryGetValue(elementKey, out var defaults)
                ? new List<ColumnRec>(defaults)
                : null;
        }
        catch (Exception exL126)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, exL126, "WinPref.LoadReportColumns");
            return null;
        }
    }

    /// <summary>Persists the column layout chosen by the user for a report.</summary>
    public static void SaveReportColumns(string scope, IReadOnlyList<ColumnRec> columns)
    {
        try
        {
            var bag = LoadBag(scope, out var elementKey);
            bag.ReportColumns[elementKey] = new List<ColumnRec>(columns);
            SaveBag(scope, bag);
        }
        catch (Exception exL141)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, exL141, "WinPref.SaveReportColumns");
            // Preference save is best effort only.
        }
    }

    // ------------------------------------------------------------------
    // Named values + grid states (panes, tabs, last-used values, sort)
    // ------------------------------------------------------------------

    /// <summary>Saves one named value under the element scope
    /// (splitter/pane widths, selected tab, expanded state,
    /// last-used dialog values — the F&O personalization set).</summary>
    public static void SaveValue(string scope, string key, string value)
    {
        try
        {
            var bag = LoadBag(scope, out var elementKey);
            bag.Values[elementKey + "/" + key] = value;
            SaveBag(scope, bag);
        }
        catch (Exception exVal)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, exVal, "WinPref.SaveValue");
        }
    }

    public static string? LoadValue(string scope, string key)
    {
        try
        {
            var bag = LoadBag(scope, out var elementKey);
            if (bag.Values.TryGetValue(elementKey + "/" + key, out var value))
                return value;
            var fallback = LoadDefaultsBag(scope);
            return fallback is not null && fallback.Values.TryGetValue(elementKey + "/" + key, out var def)
                ? def
                : null;
        }
        catch (Exception exVal)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, exVal, "WinPref.LoadValue");
            return null;
        }
    }

    public static void SaveGridState(string scope, GridStateRec state)
    {
        try
        {
            var bag = LoadBag(scope, out var elementKey);
            bag.GridStates[elementKey] = state;
            SaveBag(scope, bag);
        }
        catch (Exception exGrid)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, exGrid, "WinPref.SaveGridState");
        }
    }

    public static GridStateRec? LoadGridState(string scope)
    {
        try
        {
            var bag = LoadBag(scope, out var elementKey);
            if (bag.GridStates.TryGetValue(elementKey, out var state))
                return state;
            var fallback = LoadDefaultsBag(scope);
            return fallback is not null && fallback.GridStates.TryGetValue(elementKey, out var def)
                ? def
                : null;
        }
        catch (Exception exGrid)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, exGrid, "WinPref.LoadGridState");
            return null;
        }
    }

    // ------------------------------------------------------------------
    // Reset (OptWin): clears USER-scoped state only; company/admin
    // defaults and other users are untouched. Windows already open
    // re-save their own state when they close, as usual.
    // ------------------------------------------------------------------

    public enum ResetKind { Geometry, Layouts, All }

    /// <summary>Legacy on-disk bag path for one company/user
    /// pair, kept only so the reset can remove a not-yet-migrated
    /// legacy file; live bags are database rows.</summary>
    public static string UserStatePath(string company, string user)
        => BagPath(company + "/" + user);

    /// <summary>Drops the cached bag for one company/user pair so a
    /// reset cannot be undone by an in-memory copy.</summary>
    public static void ClearUserCache(string company, string user)
        => Cache.TryRemove(company + "/" + user, out _);

    public static void ResetUserState(string company, string user, ResetKind kind)
    {
        try
        {
            var scope = company + "/" + user + "/_reset";
            var bag = LoadBag(scope, out _);
            if (kind is ResetKind.Geometry or ResetKind.All)
                bag.Geometry.Clear();
            if (kind is ResetKind.Layouts or ResetKind.All)
            {
                bag.ReportColumns.Clear();
                bag.GridStates.Clear();
            }
            if (kind is ResetKind.All)
                bag.Values.Clear();
            SaveBag(scope, bag);
        }
        catch (Exception exReset)
        {
            AppHost.Errors.Report(ErrorCodes.SettingsSaveFailed, exReset, "WinPref.ResetUserState");
        }
    }

    /// <summary>The company-defaults bag ("{company}/defaults"):
    /// administrator-provided starting layouts that sit UNDER the
    /// user's own overrides. Read-only from the app today.</summary>
    private static PrefBag? LoadDefaultsBag(string scope)
    {
        var parts = scope.Split('/');
        if (parts.Length < 2)
            return null;
        var company = parts[0];
        var elementKey = parts[^1];
        var bag = LoadBag(company + "/defaults/" + elementKey, out _);
        return bag;
    }

    // ------------------------------------------------------------------
    // Storage internals
    // ------------------------------------------------------------------

    /// <summary>
    /// Splits "company/user/ElementName" into the owning bag (company/user)
    /// and the element key inside it.
    /// </summary>
    private static PrefBag LoadBag(string scope, out string elementKey)
    {
        var parts = scope.Split('/');
        elementKey = parts.Length > 0 ? parts[^1] : scope;
        var bagKey = parts.Length >= 2 ? string.Concat(parts[0], "/", parts[1]) : "default";

        return Cache.GetOrAdd(bagKey, key =>
        {
            lock (IoLock)
            {
                try
                {
                    var json = ReadBagJson(key)
                        ?? PrefDb.MigrateLegacyFile(
                            BagPath(key),
                            () => ReadBagJson(key),
                            content => WriteBagJson(key, content))
                        ?? PrefDb.MigrateLegacyFile(
                            LegacyBagPath(key),
                            () => ReadBagJson(key),
                            content => WriteBagJson(key, content));
                    if (string.IsNullOrWhiteSpace(json))
                        return new PrefBag();
                    var bag = JsonSerializer.Deserialize<PrefBag>(json, JsonOpts) ?? new PrefBag();
                    // A bag from a NEWER schema is never trusted:
                    // fall back to defaults instead of guessing.
                    return bag.Version > CurrentVersion ? new PrefBag() : bag;
                }
                catch (Exception exL174)
                {
                    AppHost.Errors.Report(ErrorCodes.SettingsLoadFailed, exL174, "WinPref.LoadBag");
                    // A corrupted preference bag must never crash the application.
                    return new PrefBag();
                }
            }
        });
    }

    private static void SaveBag(string scope, PrefBag bag)
    {
        // During a settings reset the stores are being deleted and
        // the app is about to restart; a late save must not
        // resurrect them.
        if (PrefReset.SavesSuppressed)
            return;

        var parts = scope.Split('/');
        var bagKey = parts.Length >= 2 ? string.Concat(parts[0], "/", parts[1]) : "default";

        lock (IoLock)
        {
            bag.Version = CurrentVersion;
            WriteBagJson(bagKey, JsonSerializer.Serialize(bag, JsonOpts));
        }
    }

    /// <summary>Company-database home when this bag belongs to
    /// the open company (travels with its backup); system
    /// database otherwise, so one company's preferences never
    /// leak into another company's database.</summary>
    private static bool UseCompanyDb(string bagKey)
    {
        var company = bagKey.Split('/')[0];
        return PrefDb.CompanyAvailable
            && string.Equals(company, AppState.CurrentCompanyCode,
                StringComparison.OrdinalIgnoreCase);
    }

    private static string BagOwner(string bagKey)
    {
        var parts = bagKey.Split('/');
        return parts.Length >= 2 ? parts[1] : "default";
    }

    private static string? ReadBagJson(string bagKey) =>
        UseCompanyDb(bagKey)
            ? PrefDb.GetCompany(BagOwner(bagKey), "winpref")
            : PrefDb.GetGlobal("winpref:" + bagKey);

    private static void WriteBagJson(string bagKey, string json)
    {
        if (UseCompanyDb(bagKey))
            PrefDb.SetCompany(BagOwner(bagKey), "winpref", json);
        else
            PrefDb.SetGlobal("winpref:" + bagKey, json);
    }

    /// <summary>Deletes one company/user bag from both database
    /// homes (settings reset); other users are untouched.</summary>
    internal static void DeleteBag(string company, string user)
    {
        var bagKey = company + "/" + user;
        ClearUserCache(company, user);
        PrefDb.DeleteGlobal("winpref:" + bagKey);
        if (UseCompanyDb(bagKey))
            PrefDb.DeleteCompany(user, "winpref");
    }

    private static string BagPath(string bagKey)
        => BagPathIn(AppPaths.Settings, bagKey);

    private static string LegacyBagPath(string bagKey)
        => BagPathIn(Path.Combine(AppPaths.Root, "Prefs"), bagKey);

    private static string BagPathIn(string root, string bagKey)
    {
        var safe = string.Concat(bagKey.Split(Path.GetInvalidFileNameChars(), StringSplitOptions.RemoveEmptyEntries));
        safe = safe.Replace('/', '_');
        return Path.Combine(root, safe + ".prefs.json");
    }
}
