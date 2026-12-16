using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShouTech.App.Views;

/// <summary>Central F9 dispatch: a designated lookup field registers
/// its contextual-search opener here so BaseWin's window-level F9
/// (Information) routes to the field's search instead of swallowing
/// the key in the preview tunnel.</summary>
internal static class ContextualSearchRegistry
{
    private static readonly DependencyProperty HandlerProperty =
        DependencyProperty.RegisterAttached("Handler", typeof(Func<bool>),
            typeof(ContextualSearchRegistry), new PropertyMetadata(null));

    public static void Register(TextBox target, Func<bool> open)
        => target.SetValue(HandlerProperty, open);

    public static bool TryOpen(DependencyObject? focused)
    {
        for (var node = focused; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node.GetValue(HandlerProperty) is Func<bool> open)
                return open();
        return false;
    }
}

/// <summary>
/// Lightweight keyboard-first suggestion popup for a designated
/// lookup field or grid cell. Typing narrows the list; Enter places
/// an exact/unique match in place, while no match or several
/// matches open the field's own contextual search window (the
/// caller supplies it, knowing the entity and database column:
/// customer name/number, material, account, ...). F9 opens that
/// search window directly. Arrow navigation plus Enter still picks
/// the highlighted suggestion. The caller owns data scope,
/// permissions, and final selection validation.
/// </summary>
internal sealed class LookupSuggest<T> where T : class
{
    private sealed record Suggestion(T Value, string Display);

    private readonly TextBox _target;
    private readonly Func<string, Task<IReadOnlyList<T>>> _search;
    private readonly Func<T, string> _display;
    private readonly Action<T> _select;
    private readonly Func<string, bool>? _openSearch;
    private readonly bool _typedWinsOnEnter;
    private bool _navigated;
    private readonly Popup _popup;
    private readonly ListBox _list;
    private readonly DispatcherTimer _debounce;
    private int _requestVersion;
    private bool _selecting;
    private bool _disposed;

    public LookupSuggest(
        TextBox target,
        Func<string, Task<IReadOnlyList<T>>> search,
        Func<T, string> display,
        Action<T> select,
        Func<string, bool>? openSearch = null,
        bool typedWinsOnEnter = false)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _display = display ?? throw new ArgumentNullException(nameof(display));
        _select = select ?? throw new ArgumentNullException(nameof(select));
        _openSearch = openSearch;
        _typedWinsOnEnter = typedWinsOnEnter;

        _list = new ListBox
        {
            MinWidth = 240,
            MaxHeight = 240,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2),
            FlowDirection = _target.FlowDirection,
            DisplayMemberPath = nameof(Suggestion.Display)
        };
        KeyboardNavigation.SetDirectionalNavigation(_list, KeyboardNavigationMode.Cycle);
        _list.MouseLeftButtonUp += (_, _) => AcceptSelected();

        _list.SetResourceReference(Control.BackgroundProperty, "AccentLight");
        _list.SetResourceReference(Control.ForegroundProperty, "TextPrimary");

        var border = new Border
        {
            Child = _list,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(2),
            Effect = new System.Windows.Media.Effects.DropShadowEffect
            {
                BlurRadius = 10,
                ShadowDepth = 2,
                Opacity = 0.18
            }
        };

        border.SetResourceReference(Border.BackgroundProperty, "AccentLight");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        _popup = new Popup
        {
            Child = border,
            PlacementTarget = _target,
            Placement = PlacementMode.Bottom,
            FlowDirection = _target.FlowDirection,
            StaysOpen = false,
            AllowsTransparency = true,
            PopupAnimation = PopupAnimation.Fade
        };
        _popup.Closed += (_, _) => _requestVersion++;

        _debounce = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(275)
        };
        _debounce.Tick += OnDebounceTick;
        _target.TextChanged += OnTextChanged;
        if (_openSearch is not null)
            ContextualSearchRegistry.Register(_target,
                () => { OpenContextualSearch(_target.Text.Trim()); return true; });
        _target.PreviewKeyDown += OnPreviewKeyDown;
        _target.SizeChanged += OnTargetSizeChanged;
        _target.Unloaded += OnTargetUnloaded;
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e)
    {
        if (_selecting || _disposed)
            return;

        _requestVersion++;
        _navigated = false;
        _popup.IsOpen = false;
        _debounce.Stop();
        if (string.IsNullOrWhiteSpace(_target.Text))
            return;
        _debounce.Start();
    }

    private async void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounce.Stop();
        var query = _target.Text.Trim();
        var version = _requestVersion;
        if (query.Length == 0 || _disposed)
            return;

        try
        {
            var results = await _search(query);
            if (_disposed || version != _requestVersion
                || !string.Equals(query, _target.Text.Trim(), StringComparison.Ordinal))
                return;

            var suggestions = results
                .Where(x => x is not null)
                .Take(8)
                .Select(x => new Suggestion(x, _display(x)))
                .ToList();

            _list.ItemsSource = suggestions;
            _list.SelectedIndex = suggestions.Count > 0 ? 0 : -1;
            _list.Width = Math.Max(240, _target.ActualWidth);
            _popup.IsOpen = suggestions.Count > 0;
        }
        catch (Exception ex)
        {
            _popup.IsOpen = false;
            ShouTech.App.Services.AppHost.Errors.Report(
                ShouTech.Domain.ErrorCodes.NonFatalInternalFailure,
                ex,
                "LookupSuggest.Search");
        }
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F9 && _openSearch is not null)
        {
            e.Handled = true;
            OpenContextualSearch(_target.Text.Trim());
            return;
        }

        if (e.Key == Key.Enter && _openSearch is not null
            && !string.IsNullOrWhiteSpace(_target.Text))
        {
            // Arrow-chosen suggestion wins; otherwise Enter is the
            // contextual commit: unique match placed in place, none
            // or several open the field's search window directly.
            if (_popup.IsOpen && _navigated)
            {
                e.Handled = true;
                AcceptSelected();
                return;
            }
            e.Handled = true;
            _ = CommitContextualAsync();
            return;
        }

        // Enter must search even when the caller supplied no
        // contextual search window (owner directive 2026-12-16):
        // run the search now — a unique match is placed in place,
        // several matches open the suggestion list for picking.
        // Before this, Enter did nothing whenever the debounce
        // popup had not opened yet.
        if (e.Key == Key.Enter && _openSearch is null
            && !string.IsNullOrWhiteSpace(_target.Text)
            && !_typedWinsOnEnter)
        {
            if (_popup.IsOpen && _navigated)
            {
                e.Handled = true;
                AcceptSelected();
                return;
            }
            e.Handled = true;
            _ = CommitSearchOnlyAsync();
            return;
        }

        if (!_popup.IsOpen)
            return;

        switch (e.Key)
        {
            case Key.Down:
                e.Handled = true;
                _navigated = true;
                if (_list.Items.Count > 0)
                    _list.SelectedIndex = Math.Min(_list.Items.Count - 1, Math.Max(0, _list.SelectedIndex + 1));
                break;
            case Key.Up:
                e.Handled = true;
                _navigated = true;
                if (_list.Items.Count > 0)
                    _list.SelectedIndex = Math.Max(0, _list.SelectedIndex - 1);
                break;
            case Key.Enter:
                if (_typedWinsOnEnter && !_navigated)
                {
                    // The typed text is a valid new value (e.g. a new
                    // unit): close suggestions and let the grid commit
                    // exactly what was typed and move horizontally.
                    _popup.IsOpen = false;
                    return;
                }
                e.Handled = true;
                AcceptSelected();
                break;
            case Key.Escape:
                e.Handled = true;
                _popup.IsOpen = false;
                break;
        }
    }

    private async Task CommitSearchOnlyAsync()
    {
        var query = _target.Text.Trim();
        if (query.Length == 0 || _disposed)
            return;
        _debounce.Stop();
        var version = ++_requestVersion;
        try
        {
            var results = await _search(query);
            if (_disposed || version != _requestVersion
                || !string.Equals(query, _target.Text.Trim(), StringComparison.Ordinal))
                return;
            var matches = results.Where(x => x is not null).ToList();
            if (matches.Count == 1)
            {
                _selecting = true;
                _popup.IsOpen = false;
                try { _select(matches[0]); }
                finally { _selecting = false; }
                return;
            }
            var suggestions = matches.Take(8)
                .Select(x => new Suggestion(x, _display(x))).ToList();
            _list.ItemsSource = suggestions;
            _list.SelectedIndex = suggestions.Count > 0 ? 0 : -1;
            _list.Width = Math.Max(240, _target.ActualWidth);
            _popup.IsOpen = suggestions.Count > 0;
        }
        catch (Exception ex)
        {
            _popup.IsOpen = false;
            ShouTech.App.Services.AppHost.Errors.Report(
                ShouTech.Domain.ErrorCodes.NonFatalInternalFailure,
                ex,
                "LookupSuggest.CommitSearchOnly");
        }
    }

    private async Task CommitContextualAsync()
    {
        var query = _target.Text.Trim();
        if (query.Length == 0 || _disposed)
            return;
        _debounce.Stop();
        var version = ++_requestVersion;
        try
        {
            var results = await _search(query);
            if (_disposed || version != _requestVersion
                || !string.Equals(query, _target.Text.Trim(), StringComparison.Ordinal))
                return;
            var matches = results.Where(x => x is not null).ToList();
            if (matches.Count == 1)
            {
                _selecting = true;
                _popup.IsOpen = false;
                try { _select(matches[0]); }
                finally { _selecting = false; }
                return;
            }
            OpenContextualSearch(query);
        }
        catch (Exception ex)
        {
            _popup.IsOpen = false;
            ShouTech.App.Services.AppHost.Errors.Report(
                ShouTech.Domain.ErrorCodes.NonFatalInternalFailure,
                ex,
                "LookupSuggest.Commit");
        }
    }

    private void OpenContextualSearch(string query)
    {
        if (_openSearch is null || _disposed)
            return;
        _debounce.Stop();
        _requestVersion++;
        _popup.IsOpen = false;
        _selecting = true;
        try
        {
            _openSearch(query);
        }
        catch (Exception ex)
        {
            ShouTech.App.Services.AppHost.Errors.Report(
                ShouTech.Domain.ErrorCodes.NonFatalInternalFailure,
                ex,
                "LookupSuggest.OpenSearch");
        }
        finally
        {
            _selecting = false;
        }
    }

    private void AcceptSelected()
    {
        if (_list.SelectedItem is not Suggestion suggestion)
            return;

        _selecting = true;
        _debounce.Stop();
        _requestVersion++;
        _popup.IsOpen = false;
        try
        {
            _select(suggestion.Value);
        }
        finally
        {
            _selecting = false;
        }
    }

    private void OnTargetSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_popup.IsOpen)
            _list.Width = Math.Max(240, _target.ActualWidth);
    }

    private void OnTargetUnloaded(object sender, RoutedEventArgs e) => Detach();

    public void Detach()
    {
        if (_disposed)
            return;
        _disposed = true;
        _debounce.Stop();
        _popup.IsOpen = false;
        _debounce.Tick -= OnDebounceTick;
        _target.TextChanged -= OnTextChanged;
        _target.PreviewKeyDown -= OnPreviewKeyDown;
        _target.SizeChanged -= OnTargetSizeChanged;
        _target.Unloaded -= OnTargetUnloaded;
    }
}

/// <summary>
/// Opens the contextual search window that belongs to a designated
/// field/cell: the window senses which entity and database column
/// the requesting field searches (account code/name, party
/// code/name by kind, material code/name/barcode), opens with the
/// typed text, and the selection fills the requesting place.
/// </summary>
internal static class ContextSearch
{
    public static bool Account(
        Window owner, string query, Action<ShouTech.App.Services.AccRepo.AccRec> apply)
    {
        var pick = CoaWin.ShowPicker(owner, query);
        if (pick is null)
            return false;
        var account = ShouTech.App.Services.AccRepo.MatchAccount(pick.Code).Account;
        if (account is null)
            return false;
        apply(account);
        return true;
    }

    public static bool Party(
        Window owner, string? kind, string query,
        Action<ShouTech.Domain.Entities.Party> apply)
    {
        var party = PartySearchWin.ShowPicker(owner, kind, query);
        if (party is null)
            return false;
        apply(party);
        return true;
    }

    public static bool Material(
        Window owner, string query,
        Action<IReadOnlyList<ShouTech.App.Services.MatRepo.MatRec>> apply)
    {
        var picked = SerWin.PickMaterials(owner, query);
        if (picked.Count == 0)
            return false;
        apply(picked);
        return true;
    }
}
