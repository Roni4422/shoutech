using System;
using System.Windows;
using System.Windows.Threading;

namespace ShouTech.App.Services;

/// <summary>
/// Shared status-bar time context. The foreground window owns the context;
/// inactive windows cannot replace the timestamp shown by the shell.
/// </summary>
public static class OperationStatusContext
{
    private static readonly object Gate = new();
    private static Window? _activeWindow;
    private static DateTimeOffset? _operationTime;
    private static string _eventName = string.Empty;

    public static event EventHandler? Changed;

    public static DateTimeOffset? OperationTime
    {
        get { lock (Gate) return _operationTime; }
    }

    public static string EventName
    {
        get { lock (Gate) return _eventName; }
    }

    public static bool IsHistorical => OperationTime.HasValue;

    public static void ActivateWindow(Window window)
    {
        if (window is null) return;
        bool changed;
        lock (Gate)
        {
            changed = !ReferenceEquals(_activeWindow, window);
            _activeWindow = window;
            if (changed)
            {
                _operationTime = null;
                _eventName = string.Empty;
            }
        }
        if (changed) Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void Publish(Window owner, DateTimeOffset? occurredAtUtc, string? eventName = null)
    {
        if (owner is null || owner.Dispatcher.HasShutdownStarted || owner.Dispatcher.HasShutdownFinished)
            return;

        if (!owner.Dispatcher.CheckAccess())
        {
            owner.Dispatcher.BeginInvoke(
                DispatcherPriority.DataBind,
                new Action(() => Publish(owner, occurredAtUtc, eventName)));
            return;
        }

        lock (Gate)
        {
            if (!ReferenceEquals(_activeWindow, owner))
                return;

            _operationTime = occurredAtUtc?.ToUniversalTime();
            _eventName = string.IsNullOrWhiteSpace(eventName) ? string.Empty : eventName.Trim();
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void ReleaseWindow(Window window)
    {
        if (window is null) return;
        bool changed = false;
        lock (Gate)
        {
            if (ReferenceEquals(_activeWindow, window))
            {
                _activeWindow = null;
                _operationTime = null;
                _eventName = string.Empty;
                changed = true;
            }
        }
        if (changed) Changed?.Invoke(null, EventArgs.Empty);
    }

    public static void Reset()
    {
        lock (Gate)
        {
            _activeWindow = null;
            _operationTime = null;
            _eventName = string.Empty;
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }
}
