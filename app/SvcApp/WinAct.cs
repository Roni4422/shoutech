using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Ribbon;
using System.Windows.Media;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// A window whose identity includes a MODE/KIND chosen at construction
/// (an invoice kind, a voucher kind, a report mode, a definition set…).
/// The mode is fixed for the life of the window — none of these windows
/// can change mode after construction (DatWin is the one exception: its
/// in-window cards switch its mode live, and its ModeKey tracks the
/// CURRENT mode, so the policy below stays correct for it).
/// </summary>
public interface IWindowMode
{
    /// <summary>Stable key for the window's current mode, compared
    /// ordinally. Two windows of the same type are "the same window" for
    /// activation purposes only when their ModeKeys are equal.</summary>
    string ModeKey { get; }
}

public enum WindowActivationDecision
{
    /// <summary>A visible window of the same type AND mode exists:
    /// bring it to the front; the newly constructed instance is dropped.</summary>
    ReactivateExisting,

    /// <summary>No same-mode instance is visible: show the new instance
    /// (alongside any different-mode instance of the same type).</summary>
    OpenNew
}

/// <summary>
/// THE router activation policy (Fix Phase Step 11, sweep S-2/S-3):
/// "the requested mode wins."
///
/// Before this step, RibbonNav.Show / RptNav.Show de-duplicated open
/// windows by runtime TYPE only, so requesting mode B while mode A of
/// the same window class was open silently re-activated mode A and
/// discarded the mode-B instance — InvoiceWin's nine kinds, CshWin
/// Receipt/Payment, OrdWin Sales/Purchase, MfgVarianceWin's four modes,
/// DatWin Import/Export, ComWin Startup/Management and every other
/// parameterised window (Step 8 fixed cheques locally with exactly this
/// (type, kind) rule; this is that rule, generalized).
///
/// The policy, applied centrally here and nowhere else:
///   * A window's identity is (runtime type, ModeKey). Single-mode
///     windows do not implement IWindowMode; their ModeKey is null on
///     both sides, so they keep the historical type-only behaviour.
///   * Requesting a mode with a visible same-(type, mode) instance
///     reactivates THAT instance.
///   * Requesting a mode with only a different-mode instance visible
///     opens a SECOND instance in the requested mode. The open instance
///     is never re-purposed and never silently shown in its place:
///     these windows hold per-document state, so re-targeting one
///     would discard the user's in-progress work; a second modeless
///     instance is the behaviour professional ERPs (and the Step-8
///     cheque fix) use.
/// This class is the pure decision core: it has no WPF-window state of
/// its own, so Kern.Tests can pin the policy without a UI thread.
/// </summary>
public static class WindowModePolicy
{
    public static string? ModeKeyOf(object? window) => (window as IWindowMode)?.ModeKey;

    public static bool IsMatch(Type existingType, string? existingModeKey, Type requestedType, string? requestedModeKey)
        => existingType == requestedType
           && string.Equals(existingModeKey ?? string.Empty, requestedModeKey ?? string.Empty, StringComparison.Ordinal);

    public static WindowActivationDecision Decide(
        IEnumerable<(Type Type, string? ModeKey)> openWindows, Type requestedType, string? requestedModeKey)
        => openWindows.Any(w => IsMatch(w.Type, w.ModeKey, requestedType, requestedModeKey))
            ? WindowActivationDecision.ReactivateExisting
            : WindowActivationDecision.OpenNew;
}

/// <summary>
/// Shows a router-opened window under the Step-11 policy (see
/// <see cref="WindowModePolicy"/>). Both ribbon routers delegate here;
/// no router keeps a private Show/dedupe implementation any more.
/// Failures are reported through the central mechanism (NavigationFailed)
/// and the new window is still shown — matching RptNav's historical
/// behaviour, minus RibbonNav's silent catch (sweep S-7).
/// </summary>
public static class WindowActivator
{
    /// <summary>Man 2026-12-30: a window opened from the
    /// minimized ribbon appeared BEHIND the still-open ribbon
    /// dropdown popup for seconds. The popup closes before any
    /// window shows or reactivates, centrally here, so no
    /// ribbon command can leave it covering the new window.</summary>
    // Cached shell ribbon: closing its dropdown used to walk the
    // ENTIRE main-window visual tree (ribbon with ~259 buttons,
    // dashboard, docked windows) on every window open/reactivate
    // (Man live 2026-12-31: heavy movement between windows). The
    // ribbon instance is fixed for the shell's life; find it once.
    private static WeakReference<Ribbon>? _shellRibbon;

    public static void CloseShellRibbonPopups()
    {
        try
        {
            if (_shellRibbon is not null
                && _shellRibbon.TryGetTarget(out var cached)
                && cached.IsLoaded)
            {
                if (cached.IsDropDownOpen)
                    cached.IsDropDownOpen = false;
                return;
            }
            if (System.Windows.Application.Current?.MainWindow is not { } shell)
                return;
            var pending = new Stack<DependencyObject>();
            pending.Push(shell);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node is Ribbon ribbon)
                {
                    _shellRibbon = new WeakReference<Ribbon>(ribbon);
                    if (ribbon.IsDropDownOpen)
                        ribbon.IsDropDownOpen = false;
                    return;
                }
                for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
                    pending.Push(VisualTreeHelper.GetChild(node, i));
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex,
                "WindowActivator.CloseShellRibbonPopups");
        }
    }

    // Per-window open timing (Man live 2026-12-31: long waits
    // between windows): construction is measured at the factory
    // entry, show/activate here, first-paint/settle in BaseWin.
    // One log line only when a phase reaches 50 ms, so ordinary
    // instant opens stay silent and heavy ones name themselves.
    internal static void LogOpenPhase(string windowType, string phase, long started)
    {
        try
        {
            var ms = System.Diagnostics.Stopwatch
                .GetElapsedTime(started).TotalMilliseconds;
            if (ms >= 50)
                AppHost.Logging?.LogLifecycle("WindowOpenTiming",
                    $"{windowType} {phase} {ms:0}ms");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex,
                "WindowActivator.LogOpenPhase");
        }
    }

    public static void Show(Window window, Window? owner)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var open = System.Windows.Application.Current.Windows
                .Cast<Window>()
                .Where(w => w.IsVisible)
                .Select(w => (Window: w, Type: w.GetType(), ModeKey: WindowModePolicy.ModeKeyOf(w)))
                .ToList();
            var requestedMode = WindowModePolicy.ModeKeyOf(window);
            if (WindowModePolicy.Decide(
                    open.Select(o => (o.Type, o.ModeKey)), window.GetType(), requestedMode)
                == WindowActivationDecision.ReactivateExisting)
            {
                var existing = open.First(o =>
                    WindowModePolicy.IsMatch(o.Type, o.ModeKey, window.GetType(), requestedMode)).Window;
                CloseShellRibbonPopups();
                existing.Activate();
                if (existing.WindowState == WindowState.Minimized)
                    existing.WindowState = WindowState.Normal;
                // The newly constructed instance is intentionally never
                // shown: a same-mode window is already open. (Its
                // constructor ran — the historical router behaviour —
                // but no handle was created and nothing is disposed
                // because nothing was shown.)
                return;
            }
            window.Owner = owner ?? System.Windows.Application.Current?.MainWindow;
            if (ReferenceEquals(window.Owner, window))
                window.Owner = null;
            // Man 2026-12-30: company creation and backup are the
            // only exclusive windows; while one works no other work
            // window opens, and opening one closes the others first.
            if (ExclusiveWindowGate.IsExclusive(window))
            {
                if (!ExclusiveWindowGate.TryEnter(window))
                    return;
            }
            else if (!ExclusiveWindowGate.AllowOpen(window))
            {
                return;
            }

            window.Closed += (_, _) => RestoreOwnerAfterClose(window);
            // Man 2026-12-30: every window opens in the middle of
            // the screen, regardless of the main window's place.
            WindowCentering.CenterOnScreen(window);
            CloseShellRibbonPopups();
            window.Show();
            window.Activate();
            LogOpenPhase(window.GetType().Name, "show", started);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "WindowActivator.Show");
        }
    }

    /// <summary>
    /// Opens a work window MODELESS (Man 2026-12-30): the user can
    /// open other windows and move between them; a work window is
    /// never modal. Call sites that used ShowDialog only to refresh
    /// on return pass <paramref name="onClosed"/> instead of
    /// blocking. The exclusive gate and screen centring apply here
    /// exactly as in the router path. Returns false when the
    /// exclusive gate refused the open.
    /// </summary>
    public static bool ShowModeless(Window window, Window? owner, Action? onClosed = null)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            // The gate reads the owner chain: present the real
            // opener first (ownership is re-pointed to the shell
            // below, once the open is allowed).
            if (owner is not null && !ReferenceEquals(owner, window))
                window.Owner = owner;
            // Same (type, mode) already open: bring it forward
            // instead of stacking duplicates (help, options,
            // attachments of one document, POS session).
            var requestedMode = WindowModePolicy.ModeKeyOf(window);
            foreach (Window open in System.Windows.Application.Current.Windows)
            {
                if (open.IsVisible && !ReferenceEquals(open, window)
                    && WindowModePolicy.IsMatch(
                        open.GetType(), WindowModePolicy.ModeKeyOf(open),
                        window.GetType(), requestedMode))
                {
                    if (open.WindowState == WindowState.Minimized)
                        open.WindowState = WindowState.Normal;
                    CloseShellRibbonPopups();
                    open.Activate();
                    return true;
                }
            }
            if (ExclusiveWindowGate.IsExclusive(window))
            {
                if (!ExclusiveWindowGate.TryEnter(window))
                    return false;
            }
            else if (!ExclusiveWindowGate.AllowOpen(window))
            {
                return false;
            }
            // Owned by the shell, not by the intermediate window:
            // closing the invoice/options window must not close the
            // attachments/card opened from it. The gate above still
            // saw the real owner chain through `owner`.
            var shell = System.Windows.Application.Current?.MainWindow;
            window.Owner = shell is not null && !ReferenceEquals(shell, window)
                ? shell
                : owner is not null && !ReferenceEquals(owner, window) ? owner : null;
            // A modeless work window always has a taskbar button, so
            // it can never sink unrecoverably behind other programs.
            window.ShowInTaskbar = true;
            if (onClosed is not null)
                window.Closed += (_, _) => onClosed();
            window.Closed += (_, _) => RestoreOwnerAfterClose(window);
            WindowCentering.CenterOnScreen(window);
            CloseShellRibbonPopups();
            window.Show();
            window.Activate();
            LogOpenPhase(window.GetType().Name, "show-modeless", started);
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "WindowActivator.ShowModeless");
            return false;
        }
    }

    /// <summary>Restores the owning shell after a modeless child window closes.</summary>
    public static void RestoreOwnerAfterClose(Window closedWindow)
    {
        var owner = closedWindow.Owner;
        if (owner == null || ReferenceEquals(owner, closedWindow))
            return;

        try
        {
            owner.Dispatcher.BeginInvoke(
                System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                new Action(() =>
                {
                    if (!owner.IsVisible || owner.IsLoaded == false)
                        return;

                    if (owner.WindowState == WindowState.Minimized)
                        owner.WindowState = WindowState.Normal;

                    owner.Activate();
                    owner.Focus();
                }));
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "WindowActivator.RestoreOwnerAfterClose");
        }
    }

    /// <summary>
    /// Dedupe-BEFORE-construct: when a visible same-(type, mode)
    /// window exists it is reactivated and <paramref name="factory"/>
    /// never runs — no throwaway constructor (DB loads, service
    /// resolution) for a window that would only be discarded.
    /// <paramref name="modeKey"/> is the requested mode (null for
    /// single-mode windows); callers that know the mode up front
    /// (definition sets, report kinds) pass it, the rest keep using
    /// <see cref="Show(Window, Window)"/>.
    /// </summary>
    public static void Show<T>(Func<T> factory, Window? owner, string? modeKey = null)
        where T : Window
    {
        if (TryActivateExisting<T>(modeKey))
            return;
        try
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var window = factory();
            LogOpenPhase(window.GetType().Name, "construct", started);
            Show(window, owner);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "WindowActivator.Show(factory)");
        }
    }

    /// <summary>
    /// Activates a visible window of type <typeparamref name="T"/> whose
    /// ModeKey equals <paramref name="modeKey"/> (null for single-mode
    /// windows). For shell call sites that cache or scan for a window
    /// themselves instead of constructing one through a router
    /// (MWin's DatWin cache, MainShVM's company window). Returns true
    /// when an instance was activated.
    /// </summary>
    public static bool TryActivateExisting<T>(string? modeKey) where T : Window
        => TryActivateExisting(typeof(T), modeKey);

    /// <summary>Non-generic twin of <see cref="TryActivateExisting{T}"/>
    /// for router call sites that hold the requested type/mode as data
    /// (definition-set key, report factory type).</summary>
    public static bool TryActivateExisting(Type windowType, string? modeKey)
    {
        try
        {
            foreach (Window w in System.Windows.Application.Current.Windows)
            {
                if (w.IsVisible
                    && WindowModePolicy.IsMatch(w.GetType(), WindowModePolicy.ModeKeyOf(w), windowType, modeKey))
                {
                    WindowActivator.CloseShellRibbonPopups();
                    w.Activate();
                    if (w.WindowState == WindowState.Minimized)
                        w.WindowState = WindowState.Normal;
                    return true;
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "WindowActivator.TryActivateExisting");
        }
        return false;
    }
}

/// <summary>A work window that can report unsaved input, so the
/// exclusive-window gate never closes it silently (Man 2026-12-30).</summary>
public interface IUnsavedWork
{
    bool HasUnsavedWork { get; }
    /// <summary>The user explicitly accepted discarding; the window
    /// must not ask again while the gate closes it.</summary>
    void AcceptDiscard();
}

/// <summary>
/// Pure window-opening policy (Man 2026-12-30): work windows are
/// modeless and open centred on the screen, never relative to the
/// main window. The ONLY exclusive windows are company creation
/// (ComWin / its StpWiz wizard) and backup (BkpWin): while one of
/// them works, no other work window may open, and opening one
/// closes the other work windows first. Short result dialogs owned
/// by the exclusive window itself (its login, file picker,
/// confirmation) stay allowed — they are part of its work.
/// </summary>
public static class WindowOpenPolicy
{
    private static readonly string[] ExclusiveTypeNames =
        { "ComWin", "StpWiz", "BkpWin" };

    public static bool IsExclusiveTypeName(string? typeName)
        => typeName is not null
           && ExclusiveTypeNames.Contains(typeName, StringComparer.Ordinal);

    /// <summary>May <paramref name="candidateTypeName"/> open while
    /// the exclusive window <paramref name="activeTypeName"/> works?
    /// Yes only for the exclusive window itself, another exclusive
    /// step of the same flow (company window -> creation wizard),
    /// the shell, or a dialog whose owner chain reaches the
    /// exclusive window.</summary>
    public static bool CanOpenWhileExclusive(
        string candidateTypeName,
        IEnumerable<string> ownerChainTypeNames,
        string? activeTypeName)
    {
        if (activeTypeName is null)
            return true;
        if (candidateTypeName == activeTypeName
            || IsExclusiveTypeName(candidateTypeName)
            || candidateTypeName == "MWin")
            return true;
        return ownerChainTypeNames.Contains(activeTypeName, StringComparer.Ordinal);
    }

    /// <summary>Centred top-left for a window of the given size in a
    /// work area, clamped so the window never leaves the area; a
    /// window larger than the area is pinned to its top-left and
    /// the caller trims its size.</summary>
    /// <summary>Window family for the opening-size contract
    /// (Man 2026-12-30, photo acceptance: item card resized by
    /// hand to about half the screen width, full height —
    /// «يكفي هكذا»). Cards open about 50% of the work-area
    /// width, height to their declared content up to near-full;
    /// grid/invoice/report windows open wider so the table
    /// dominates, capped below absurd; other entry/tool windows
    /// keep the old half-screen spirit with a sane height cap.
    /// A saved oversized geometry is clamped to the same caps
    /// on open (free resize/maximize after opening untouched);
    /// a saved narrower card/entry size wins as left.</summary>
    public enum SizeFamily { Card, Grid, Entry, Exempt }

    public static (double Width, double Height) OpeningSize(
        SizeFamily family, double declaredWidth, double declaredHeight,
        double workWidth, double workHeight,
        double minWidth, double minHeight, bool saved)
    {
        double Cap(double value, double fraction, double floor) =>
            Math.Min(value, Math.Max(floor, workWidth * fraction));
        double CapH(double value, double fraction, double floor) =>
            Math.Min(value, Math.Max(floor, workHeight * fraction));
        var w = double.IsFinite(declaredWidth) && declaredWidth > 0
            ? declaredWidth : workWidth * 0.5;
        var h = double.IsFinite(declaredHeight) && declaredHeight > 0
            ? declaredHeight : workHeight * 0.6;
        switch (family)
        {
            case SizeFamily.Card:
                // First open: about half the work area wide
                // (never past 980 on very wide screens); saved:
                // only the 52% cap trims an old oversized size.
                if (!saved)
                    w = Math.Max(w, Math.Min(workWidth * 0.50, 980));
                w = Cap(w, 0.52, minWidth);
                h = CapH(h, 0.94, minHeight);
                break;
            case SizeFamily.Grid:
                w = Math.Max(Math.Min(w, Math.Max(minWidth, workWidth * 0.88)),
                    Math.Min(workWidth * 0.78, workWidth));
                h = Math.Max(Math.Min(h, Math.Max(minHeight, workHeight * 0.92)),
                    Math.Min(workHeight * 0.84, workHeight));
                break;
            case SizeFamily.Exempt:
                w = Math.Min(w, workWidth);
                h = Math.Min(h, workHeight);
                break;
            default:
                w = Cap(w, 0.62, minWidth);
                h = CapH(h, 0.88, minHeight);
                break;
        }
        return (Math.Max(Math.Min(w, workWidth), Math.Min(minWidth, workWidth)),
                Math.Max(Math.Min(h, workHeight), Math.Min(minHeight, workHeight)));
    }

    public static (double Left, double Top) CenteredTopLeft(
        double workLeft, double workTop, double workWidth, double workHeight,
        double width, double height)
    {
        var left = workLeft + Math.Max(0, (workWidth - width) / 2);
        var top = workTop + Math.Max(0, (workHeight - height) / 2);
        return (left, top);
    }
}

/// <summary>
/// Runtime gate for the two exclusive windows (Man 2026-12-30).
/// Entering: every other visible work window is closed first; a
/// window with unsaved input is never closed silently — the user
/// is asked once, and refusing (or a window cancelling its own
/// close) aborts the exclusive open and returns focus to that
/// window. While active, opening another work window is refused
/// with a localized notice and the exclusive window is brought
/// forward. The shell (MWin) itself is not closed: it is the
/// program frame, and closing it would end the session; it simply
/// cannot open work windows until the exclusive window closes.
/// </summary>
public static class ExclusiveWindowGate
{
    private static Window? _active;

    public static Window? Active => _active is { IsVisible: true } ? _active : null;

    public static bool IsExclusive(Window window)
        => WindowOpenPolicy.IsExclusiveTypeName(window.GetType().Name);

    /// <summary>True when <paramref name="candidate"/> may open now.
    /// When refused, the user is told why and the exclusive window
    /// is activated; the candidate must not be shown.</summary>
    public static bool AllowOpen(Window candidate)
    {
        var active = Active;
        if (active is null || ReferenceEquals(active, candidate))
            return true;
        var chain = new List<string>();
        for (var owner = candidate.Owner; owner is not null; owner = owner.Owner)
            chain.Add(owner.GetType().Name);
        if (WindowOpenPolicy.CanOpenWhileExclusive(
                candidate.GetType().Name, chain, active.GetType().Name))
            return true;
        try
        {
            DlgSvc.Warning(active,
                ShouTech.App.Localization.Loc.Get(
                    "Warn.ExclusiveWindowBusy",
                    "Finish or close the company/backup window first; no other window can open while it works."),
                ShouTech.App.Localization.Loc.Get("Common.Warning", "Warning"));
            active.Activate();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "ExclusiveWindowGate.AllowOpen");
        }
        return false;
    }

    /// <summary>Prepares to show an exclusive window: closes every
    /// other visible work window (never the shell, never a window
    /// owned by the exclusive flow). Returns false when the user
    /// refused to discard unsaved work or a window cancelled its
    /// close — the exclusive window must then not open.</summary>
    public static bool TryEnter(Window exclusive)
    {
        try
        {
            var others = System.Windows.Application.Current.Windows
                .Cast<Window>()
                .Where(w => w.IsVisible
                            && !ReferenceEquals(w, exclusive)
                            && w.GetType().Name != "MWin"
                            && !IsExclusive(w)
                            && !OwnedByExclusiveFlow(w))
                .ToList();
            var dirty = others
                .Where(w => w is IUnsavedWork { HasUnsavedWork: true })
                .ToList();
            if (dirty.Count > 0)
            {
                var names = string.Join(", ",
                    dirty.Select(w => string.IsNullOrWhiteSpace(w.Title)
                        ? w.GetType().Name : w.Title));
                var accepted = DlgSvc.ConfirmDestructive(
                    System.Windows.Application.Current?.MainWindow,
                    ShouTech.App.Localization.Loc.Get(
                        "Warn.ExclusiveCloseUnsaved",
                        "These windows have unsaved changes and will close: {0}. Discard them?")
                        .Replace("{0}", names, StringComparison.Ordinal),
                    ShouTech.App.Localization.Loc.Get("Common.Confirm", "Confirm"),
                    "Common.Discard", "Discard");
                if (!accepted)
                {
                    dirty[0].Activate();
                    return false;
                }
                foreach (var w in dirty)
                    ((IUnsavedWork)w).AcceptDiscard();
            }
            foreach (var w in others)
            {
                w.Close();
                if (w.IsVisible)
                {
                    // The window cancelled its own close (its own
                    // unsaved-work guard): do not force it, and do
                    // not start the exclusive work over it.
                    WindowActivator.CloseShellRibbonPopups();
                    w.Activate();
                    return false;
                }
            }
            _active = exclusive;
            exclusive.Closed += OnExclusiveClosed;
            return true;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "ExclusiveWindowGate.TryEnter");
            return false;
        }
    }

    private static bool OwnedByExclusiveFlow(Window window)
    {
        for (var owner = window.Owner; owner is not null; owner = owner.Owner)
            if (IsExclusive(owner))
                return true;
        return false;
    }

    private static void OnExclusiveClosed(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.Closed -= OnExclusiveClosed;
            if (ReferenceEquals(_active, window))
                _active = null;
        }
    }
}

/// <summary>
/// Centres a window on the work area of the screen it belongs to
/// (the screen of its owner/active window when known, else the
/// primary work area) — Man 2026-12-30: every window opens in the
/// middle of the screen regardless of the main window's place.
/// Size is trimmed to the work area; position never leaves it.
/// </summary>
public static class WindowCentering
{
    public static void CenterOnScreen(Window window)
    {
        try
        {
            if (window.WindowState == WindowState.Maximized)
                return;
            var area = WorkAreaFor(window);
            var width = double.IsFinite(window.Width) && window.Width > 0
                ? window.Width : window.ActualWidth;
            var height = double.IsFinite(window.Height) && window.Height > 0
                ? window.Height : window.ActualHeight;
            if (width <= 0 || height <= 0)
            {
                window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                return;
            }
            width = Math.Min(width, area.Width);
            height = Math.Min(height, area.Height);
            window.Width = width;
            window.Height = height;
            var (left, top) = WindowOpenPolicy.CenteredTopLeft(
                area.Left, area.Top, area.Width, area.Height, width, height);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = left;
            window.Top = top;
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "WindowCentering.CenterOnScreen");
        }
    }

    private static Rect WorkAreaFor(Window window)
    {
        // The screen of the owner (or the active window) is where
        // the user is looking; the main window's POSITION never
        // offsets the new window, only its screen is honoured.
        var anchor = window.Owner
                     ?? System.Windows.Application.Current?.Windows
                         .Cast<Window>().FirstOrDefault(w => w.IsActive)
                     ?? System.Windows.Application.Current?.MainWindow;
        if (anchor is { IsVisible: true })
        {
            var handle = new System.Windows.Interop.WindowInteropHelper(anchor).Handle;
            if (handle != IntPtr.Zero)
            {
                var monitor = MonitorFromWindow(handle, 2 /* nearest */);
                if (monitor != IntPtr.Zero)
                {
                    var info = new MonitorInfo
                    {
                        cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>()
                    };
                    if (GetMonitorInfo(monitor, ref info))
                    {
                        // rcWork is physical pixels; convert with the
                        // anchor's DPI so WPF units line up.
                        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(anchor);
                        return new Rect(
                            info.rcWork.Left / dpi.DpiScaleX,
                            info.rcWork.Top / dpi.DpiScaleY,
                            (info.rcWork.Right - info.rcWork.Left) / dpi.DpiScaleX,
                            (info.rcWork.Bottom - info.rcWork.Top) / dpi.DpiScaleY);
                    }
                }
            }
        }
        return SystemParameters.WorkArea;
    }

    [System.Runtime.InteropServices.StructLayout(
        System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RectPx
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(
        System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private struct MonitorInfo
    {
        public int cbSize;
        public RectPx rcMonitor;
        public RectPx rcWork;
        public uint dwFlags;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Auto)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MonitorInfo lpmi);
}
