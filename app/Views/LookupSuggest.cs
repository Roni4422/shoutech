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
using ShouTech.App.Services;
using ShouTech.Domain;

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

    public static void Register(DependencyObject target, Func<bool> open)
        => target.SetValue(HandlerProperty, open);

    public static bool IsRegistered(DependencyObject target)
        => target.GetValue(HandlerProperty) is Func<bool>;

    public static void Unregister(DependencyObject target)
        => target.ClearValue(HandlerProperty);

    private static readonly DependencyProperty EnterOwnedProperty =
        DependencyProperty.RegisterAttached("EnterOwned", typeof(bool),
            typeof(ContextualSearchRegistry), new PropertyMetadata(false));

    /// <summary>Marks a schedule-cell editor whose Enter belongs to
    /// contextual search (unique match placed, none/multiple opens
    /// the search window, then the grid commits and advances). The
    /// central grid keyboard contract yields Enter to such editors;
    /// window-wired cell suggestions keep the grid's commit+resolve
    /// Enter they were built on.</summary>
    public static void MarkEnterOwned(DependencyObject target)
        => target.SetValue(EnterOwnedProperty, true);

    public static void ClearEnterOwned(DependencyObject target)
        => target.ClearValue(EnterOwnedProperty);

    public static bool OwnsEnter(DependencyObject? focused)
    {
        for (var node = focused; node is not null; node = WpfTree.ParentOf(node))
            if (node.GetValue(EnterOwnedProperty) is true)
                return true;
        return false;
    }

    public static bool TryOpen(DependencyObject? focused)
    {
        for (var node = focused; node is not null; node = WpfTree.ParentOf(node))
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
/// customer name/number, item, account, ...). F9 opens that
/// search window directly. Arrow navigation plus Enter still picks
/// the highlighted suggestion. The caller owns data scope,
/// permissions, and final selection validation.
/// </summary>
internal sealed class LookupSuggest<T> where T : class
{
    private sealed record Suggestion(T Value, string Display)
    {
        public override string ToString() => Display;
    }

    private readonly TextBox _target;
    private readonly Func<string, Task<IReadOnlyList<T>>> _search;
    private readonly Func<T, string> _display;
    private readonly Action<T> _select;
    private readonly Func<string, bool>? _openSearch;
    private readonly bool _typedWinsOnEnter;
    private readonly Action? _afterSelect;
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
        bool typedWinsOnEnter = false,
        Action? afterSelect = null)
    {
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _search = search ?? throw new ArgumentNullException(nameof(search));
        _display = display ?? throw new ArgumentNullException(nameof(display));
        _select = select ?? throw new ArgumentNullException(nameof(select));
        _openSearch = openSearch;
        _typedWinsOnEnter = typedWinsOnEnter;
        _afterSelect = afterSelect;

        _list = new ListBox
        {
            MinWidth = 240,
            MaxHeight = 240,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(2),
            FlowDirection = _target.FlowDirection,
            DisplayMemberPath = nameof(Suggestion.Display),
            // The suggestion list never takes keyboard focus (studied
            // pick from work/quality-gate-37-42): typing, arrows and
            // Enter stay in the field/cell editor.
            Focusable = false
        };
        KeyboardNavigation.SetTabNavigation(_list, KeyboardNavigationMode.None);
        var itemStyle = new Style(typeof(ListBoxItem));
        itemStyle.Setters.Add(new Setter(UIElement.FocusableProperty, false));
        _list.ItemContainerStyle = itemStyle;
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
            Interval = TimeSpan.FromMilliseconds(120)
        };
        _debounce.Tick += OnDebounceTick;
        _target.TextChanged += OnTextChanged;
        _target.LostKeyboardFocus += (_, _) =>
        {
            _requestVersion++;
            _debounce.Stop();
            _popup.IsOpen = false;
        };
        if (_openSearch is not null)
            ContextualSearchRegistry.Register(_target,
                () => { OpenContextualSearch(_target.Text.Trim()); return true; });
        // Every search field/cell owns its Enter (Man
        // 2026-12-30 unified contract): the central field-Enter
        // advance yields here, and this control advances focus
        // itself once a match is placed.
        ContextualSearchRegistry.MarkEnterOwned(_target);
        _target.PreviewKeyDown += OnPreviewKeyDown;
        _target.SizeChanged += OnTargetSizeChanged;
        _target.Unloaded += OnTargetUnloaded;
        // First-cell search (Man 2026-12-25): typing in a grid
        // cell begins the edit and inserts the first character
        // BEFORE PreparingCellForEdit wires this suggestion, so
        // TextChanged for that character was already missed and
        // the first cell appeared not to search. A focused
        // editor that already carries text starts searching now.
        if (_target.IsKeyboardFocused &&
            !string.IsNullOrWhiteSpace(_target.Text))
            _debounce.Start();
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
            // Results that arrive after the field lost focus are
            // stale: never pop suggestions over another field/cell.
            if (_disposed || version != _requestVersion
                || !_target.IsKeyboardFocusWithin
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

        if (e.Key == Key.Enter && _openSearch is not null)
        {
            // Arrow-chosen suggestion wins; otherwise Enter is the
            // contextual commit: unique match placed in place, none
            // or several open the field's search window directly.
            // An EMPTY field opens the search window too (owner rule:
            // Enter in a search field searches/opens search) instead
            // of doing nothing / moving focus.
            if (_popup.IsOpen && _navigated)
            {
                e.Handled = true;
                AcceptSelected();
                return;
            }
            e.Handled = true;
            if (string.IsNullOrWhiteSpace(_target.Text))
                OpenContextualSearch(string.Empty);
            else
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

        // Unified contract: Down in a search field whose
        // suggestions are closed opens them (arrows choose from
        // the list); it never just moves the text caret.
        if (!_popup.IsOpen && e.Key == Key.Down)
        {
            e.Handled = true;
            _navigated = true;
            _ = OpenSuggestionsAsync();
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
        if (_disposed)
            return;
        // Empty Enter still opens the suggestion list (browse); it
        // never auto-selects a lone row the user did not type for.
        _debounce.Stop();
        var version = ++_requestVersion;
        try
        {
            var results = await _search(query);
            if (_disposed || version != _requestVersion
                || !string.Equals(query, _target.Text.Trim(), StringComparison.Ordinal))
                return;
            var matches = results.Where(x => x is not null).ToList();
            if (query.Length > 0 && matches.Count == 1)
            {
                _selecting = true;
                _popup.IsOpen = false;
                try { _select(matches[0]); }
                finally { _selecting = false; }
                _afterSelect?.Invoke();
                AdvanceAfterResolve();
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

    private async Task OpenSuggestionsAsync()
    {
        var query = _target.Text.Trim();
        if (_disposed)
            return;
        _debounce.Stop();
        var version = ++_requestVersion;
        try
        {
            var results = await _search(query);
            if (_disposed || version != _requestVersion
                || !string.Equals(query, _target.Text.Trim(), StringComparison.Ordinal))
                return;
            var suggestions = results.Where(x => x is not null).Take(8)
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
                "LookupSuggest.OpenSuggestions");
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
                _afterSelect?.Invoke();
                AdvanceAfterResolve();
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
            if (_openSearch(query))
            {
                _afterSelect?.Invoke();
                AdvanceAfterResolve();
            }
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
        _afterSelect?.Invoke();
        AdvanceAfterResolve();
    }

    /// <summary>Unified Enter contract (Man 2026-12-30): once a
    /// search field's match is placed, focus continues to the
    /// next field in Tab order, exactly as Enter in an ordinary
    /// field does. Grid cells are excluded — their after-select
    /// path commits and advances the cell — and a caller that
    /// already moved focus is never overridden.</summary>
    private void AdvanceAfterResolve()
    {
        for (var node = (DependencyObject)_target; node != null;
             node = WpfTree.ParentOf(node))
        {
            if (node is DataGrid)
                return;
            if (node is BaseWin window)
            {
                if (ReferenceEquals(
                        Keyboard.FocusedElement as DependencyObject,
                        _target))
                    window.AdvanceFieldFrom(_target, +1);
                return;
            }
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
        if (_openSearch is not null)
            ContextualSearchRegistry.Unregister(_target);
        ContextualSearchRegistry.ClearEnterOwned(_target);
    }
}

/// <summary>
/// Opens the contextual search window that belongs to a designated
/// field/cell: the window senses which entity and database column
/// the requesting field searches (account code/name, party
/// code/name by kind, item code/name/barcode), opens with the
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

    public static bool Item(
        Window owner, string query,
        Action<IReadOnlyList<ShouTech.App.Services.MatRepo.MatRec>> apply)
    {
        var picked = SerWin.PickItems(owner, query);
        if (picked.Count == 0)
            return false;
        apply(picked);
        return true;
    }
}

/// <summary>The entity a designated lookup field/cell searches.</summary>
internal enum CtxKind
{
    Account, Customer, Supplier, Party, Item, Warehouse,
    SalesRep, CostCenter, Currency, Employee, WorkCenter
}

/// <summary>Which part of the chosen record the requesting field
/// stores: its code, its display name, or its numeric ledger/item
/// id (the *Id fields that parse a long on save).</summary>
internal enum CtxValue { Code, Name, Id }

internal readonly record struct CtxField(CtxKind Kind, CtxValue Value);

/// <summary>
/// Senses which entity a field searches from its designation signal:
/// the localization key of its side label (language-neutral, e.g.
/// "Assets.AcquisitionAccount", "Invoice.Warehouse"), its XAML name,
/// or its binding path ("AccountCode"). This is the central
/// designation table for contextual search: every window's customer /
/// supplier / party / item / account / warehouse / sales-rep /
/// cost-center / currency / employee field is designated here once,
/// instead of each window wiring its own F9. Free-text lookalikes
/// (bank name/account number, party kind, customer scope/group,
/// supplier reference, item description name, own-card identity)
/// are deliberately not designated.
/// </summary>
internal static class ContextualFieldClassifier
{
    // Label keys whose stored value differs from the suffix rule.
    private static readonly Dictionary<string, CtxField?> KeyOverrides = new(StringComparer.Ordinal)
    {
        // The project editor stores the customer NAME beside the id.
        ["Projects.Customer"] = new(CtxKind.Customer, CtxValue.Name),
        // Contract/RMA party fields beside PartyId store the name.
        ["Contract.Col.Party"] = new(CtxKind.Party, CtxValue.Name),
        ["Rma.Col.Party"] = new(CtxKind.Party, CtxValue.Name),
        // Options default warehouse / sales rep store the NAME the
        // invoice header resolves; the POS default warehouse stores
        // the numeric warehouse code.
        ["Options.DefaultWarehouse"] = new(CtxKind.Warehouse, CtxValue.Name),
        ["Options.PosDefaultWarehouse"] = new(CtxKind.Warehouse, CtxValue.Code),
        ["Options.DefaultSalesRep"] = new(CtxKind.SalesRep, CtxValue.Name),
        // Commission policy rep is a sales-rep code.
        ["Comm.Col.Rep"] = new(CtxKind.SalesRep, CtxValue.Code),
        // Employee bank details are free text, never a bank lookup.
        ["Hr.BankName"] = null,
        ["Hr.BankAccount"] = null,
    };

    // Same label key, different stored value per window: the order
    // header warehouse is a name (resolved on save), the
    // manufacturing header warehouse is a code.
    private static readonly Dictionary<string, CtxField> WindowKeyOverrides = new(StringComparer.Ordinal)
    {
        ["OrdWin|Invoice.Warehouse"] = new(CtxKind.Warehouse, CtxValue.Name),
        // BOM component cells are items; the same property names
        // in HR windows are payroll components, never items, so
        // the designation is window-scoped, not global.
        ["BomWin|ComponentCode"] = new(CtxKind.Item, CtxValue.Code),
        ["BomWin|ComponentName"] = new(CtxKind.Item, CtxValue.Name),
        // The description cell is the item name-search cell of
        // these entry tables (owner rule: first column is
        // name-search, typing a partial name fills the row). In
        // other windows Description stays free text.
        ["RmaWin|Description"] = new(CtxKind.Item, CtxValue.Name),
        ["ContractWin|Description"] = new(CtxKind.Item, CtxValue.Name),
        // Manufacturing line name cell is a item name search.
        ["MfgWin|ItemName"] = new(CtxKind.Item, CtxValue.Name),
    };

    /// <summary>The shared stem of a designated field's signal:
    /// PartyId / PartyCode / PartyName share stem "Party", so a
    /// selection in one fills its siblings. Distinct roles keep
    /// distinct stems (SourceWarehouse vs TargetWarehouse), so a
    /// selection never fills a different role's field.</summary>
    public static string StemFor(string? signal)
    {
        if (string.IsNullOrWhiteSpace(signal))
            return string.Empty;
        var segment = SegmentOf(signal.Trim());
        foreach (var suffix in new[] { "Code", "Name", "Id" })
            if (segment.EndsWith(suffix, StringComparison.Ordinal)
                && segment.Length > suffix.Length)
                return segment[..^suffix.Length];
        return segment;
    }

    private static string SegmentOf(string key)
    {
        var segment = key[(key.LastIndexOf('.') + 1)..];
        // XAML names carry control prefixes (TxtCustomer, CmbWarehouse).
        foreach (var prefix in new[] { "Txt", "Cmb", "txt", "cmb", "_" })
            if (segment.StartsWith(prefix, StringComparison.Ordinal)
                && segment.Length > prefix.Length
                && char.IsUpper(segment[prefix.Length]))
                segment = segment[prefix.Length..];
        return segment;
    }

    public static CtxField? Classify(string? signal, string? windowTypeName = null)
    {
        if (string.IsNullOrWhiteSpace(signal))
            return null;
        var key = signal.Trim();
        if (windowTypeName is not null
            && WindowKeyOverrides.TryGetValue(windowTypeName + "|" + key, out var windowField))
            return windowField;
        if (KeyOverrides.TryGetValue(key, out var overridden))
            return overridden;

        var segment = SegmentOf(key);

        bool Ends(string suffix) => segment.EndsWith(suffix, StringComparison.Ordinal);

        // Never designated: kinds/scopes/groups/references and other
        // free-text or classification fields that merely mention an
        // entity.
        if (Ends("Kind") || Ends("Type") || Ends("Scope") || Ends("Group")
            || Ends("Reference") || Ends("AccountNo") || Ends("OnAccount")
            || Ends("BankName") || Ends("ConvertedParty")
            || Ends("CustomerAdvance") || Ends("ShowParty"))
            return null;
        // ItemName IS the name-search cell of an entry table
        // (Man 2026-12-25: "why does the first cell of the first
        // column not search?" — this exclusion was one answer:
        // every ItemName cell program-wide was refused search
        // except one window-scoped override).

        // Account: *Account / *AccountLink / *AccountCode store the
        // account code (schedule cells bind AccountCode); the
        // account-name cell is its name search and fills the code
        // cell of the same row.
        if (Ends("Account") || Ends("AccountLink") || Ends("AccountCode"))
            return new(CtxKind.Account, CtxValue.Code);
        if (Ends("AccountName"))
            return new(CtxKind.Account, CtxValue.Name);

        // Work-center code/name cells (BOM routing steps): search
        // the work centers, fill code + name + hourly rate.
        if (Ends("WorkCenterCode"))
            return new(CtxKind.WorkCenter, CtxValue.Code);
        if (Ends("WorkCenterName"))
            return new(CtxKind.WorkCenter, CtxValue.Name);

        foreach (var (token, kind) in new[]
        {
            ("Customer", CtxKind.Customer),
            ("Supplier", CtxKind.Supplier),
            ("Party", CtxKind.Party),
            ("Item", CtxKind.Item),
            ("Warehouse", CtxKind.Warehouse),
            ("SalesRep", CtxKind.SalesRep),
            ("CostCenter", CtxKind.CostCenter),
            ("Currency", CtxKind.Currency),
            ("Employee", CtxKind.Employee),
        })
        {
            if (Ends(token + "Code"))
            {
                // The employee card's own code is its identity, not a
                // lookup into another record.
                if (kind == CtxKind.Employee && windowTypeName == "HrEmployeeWin")
                    return null;
                return new(kind, CtxValue.Code);
            }
            if (Ends(token + "Name"))
                return new(kind, CtxValue.Name);
            if (Ends(token + "Id"))
                // Only party/item ids are the numeric ledger /
                // item ids the picker returns; employee and
                // warehouse ids are not picker values.
                return kind is CtxKind.Customer or CtxKind.Supplier
                        or CtxKind.Party or CtxKind.Item
                    ? new(kind, CtxValue.Id)
                    : null;
            if (Ends(token))
            {
                // Bare entity field: code, except the fields that
                // store a display name (sales rep and employee free
                // text, as the explicit invoice wiring established).
                var value = kind is CtxKind.SalesRep or CtxKind.Employee
                    ? CtxValue.Name
                    : CtxValue.Code;
                return new(kind, value);
            }
        }

        // Item code cells/fields named for the item.
        if (Ends("ItemCode"))
            return new(CtxKind.Item, CtxValue.Code);
        return null;
    }
}

/// <summary>
/// <summary>Snapshot of one chosen lookup record, carrying every
/// value a row-fill may place into the remaining visible columns.
/// Built from the full database record (never the suggestion
/// projection alone), so unit / warehouse / price / cost come from
/// the record the user actually chose.</summary>
internal sealed record RowFillData(
    CtxKind Kind, string Code, string Name, long? Id = null,
    string? Unit = null, string? Warehouse = null,
    decimal Price = 0m, decimal Cost = 0m, decimal StandardCost = 0m,
    string? PurchaseUnit = null, decimal PurchasePrice = 0m,
    decimal TaxRate = 0m, string? TaxCode = null,
    string? CostCenter = null, decimal HourlyRate = 0m)
{
    public string ValueFor(CtxValue value) => value switch
    {
        CtxValue.Name => Name,
        CtxValue.Id => Id?.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ?? string.Empty,
        _ => Code
    };

    public static RowFillData FromItem(ShouTech.App.Services.MatRepo.MatRec m)
        => new(CtxKind.Item, m.Code, m.Name, m.Id,
            // Basic unit marked on the card first (Man
            // 2026-12-24), existing fallback when unmarked.
            Unit: FirstNonBlank(
                ShouTech.App.Services.MatRepo.MarkedUnit(m, salesSide: true),
                m.DefaultUnit, m.SalesUnit, m.Unit1),
            Warehouse: FirstNonBlank(m.DefaultWarehouse),
            Price: m.PriceList,
            Cost: m.AvgCost > 0m ? m.AvgCost
                : m.Cost > 0m ? m.Cost : m.LastPurchaseCost,
            StandardCost: m.StandardCost > 0m ? m.StandardCost
                : m.AvgCost > 0m ? m.AvgCost : m.Cost,
            PurchaseUnit: FirstNonBlank(
                ShouTech.App.Services.MatRepo.MarkedUnit(m, salesSide: false),
                m.PurchaseUnit, m.DefaultUnit, m.Unit1),
            // Purchase entry fills the last purchase price (owner
            // example: purchase Lenovo -> unit, last purchase price).
            PurchasePrice: m.LastPurchaseCost > 0m ? m.LastPurchaseCost
                : m.AvgCost > 0m ? m.AvgCost : m.Cost,
            TaxRate: m.TaxRate, TaxCode: m.TaxCode);

    public static RowFillData FromAccount(ShouTech.App.Services.AccRepo.AccRec a)
        => new(CtxKind.Account, a.Code,
            string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(a.Name)
                ? a.Name
                : string.IsNullOrWhiteSpace(a.NameEn) ? a.Name : a.NameEn,
            CostCenter: FirstNonBlank(a.CostCenter));

    public static RowFillData FromParty(
        CtxKind kind, ShouTech.Domain.Entities.Party party, string name)
        => new(kind, party.Code, name,
            Id: party.LedgerId > 0 ? party.LedgerId : null);

    public static RowFillData FromLookup(
        CtxKind kind, ShouTech.App.Services.CardStore.LookupRec item)
        => new(kind, item.Code, item.Name);

    public static RowFillData FromWorkCenter(
        ShouTech.Domain.Entities.WorkCenter center)
        => new(CtxKind.WorkCenter, center.Code, center.Name,
            HourlyRate: center.HourlyRate);

    private static string? FirstNonBlank(params string?[] values)
        => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
}

/// <summary>
/// Full row-fill for entry tables (owner rule 2026-12-17: the first
/// column is name-search; typing a partial name fills the remaining
/// visible columns from the database, per the visible columns).
/// The central auto-wire used to write only the edited cell, so a
/// chosen item left name / unit / warehouse / price / cost
/// blank or stale in windows without their own fill. This engine
/// fills every visible bound column the chosen record determines,
/// plus the hidden identity property the save path needs.
///
/// Refill semantics mirror the invoice/order windows: choosing a
/// DIFFERENT record overwrites the database-derived cells (the old
/// record's name/price must not stay stale); re-choosing the same
/// record, or the first choice on a row the user already typed
/// into, fills only blank/zero cells so manual edits survive.
/// Quantity, discount and other user-entered amounts are never
/// touched.
/// </summary>
internal static class RowFill
{
    // Identity properties fill even when no visible column binds
    // them: the save path keys on them (RMA/contract item id,
    // party ledger id).
    private static readonly string[] IdentityProps =
    {
        "ItemId", "ItemId", "ComponentId",
        "PartyId", "CustomerId", "SupplierId"
    };

    /// <summary>The row's current lookup identity (code and/or id),
    /// captured before an edit so a changed record can be told from
    /// a re-chosen one even though the editor pushes the typed
    /// partial text into the row while typing.</summary>
    public static (string Code, long? Id) IdentityOf(object row, CtxKind kind)
    {
        var codeProps = kind switch
        {
            CtxKind.Item => new[] { "ItemCode", "ComponentCode", "Code" },
            CtxKind.Account => new[] { "AccountCode" },
            CtxKind.WorkCenter => new[] { "WorkCenterCode" },
            CtxKind.Customer => new[] { "CustomerCode", "PartyCode" },
            CtxKind.Supplier => new[] { "SupplierCode", "PartyCode" },
            CtxKind.Party => new[] { "PartyCode", "CustomerCode", "SupplierCode" },
            CtxKind.Warehouse => new[] { "WarehouseCode", "Warehouse" },
            CtxKind.SalesRep => new[] { "SalesRepCode", "SalesRep" },
            CtxKind.CostCenter => new[] { "CostCenterCode", "CostCenter" },
            CtxKind.Currency => new[] { "CurrencyCode", "Currency" },
            CtxKind.Employee => new[] { "EmployeeCode" },
            _ => Array.Empty<string>()
        };
        var code = string.Empty;
        foreach (var prop in codeProps)
            if (Get(row, prop) is string text && !string.IsNullOrWhiteSpace(text))
            {
                code = text.Trim();
                break;
            }
        long? id = null;
        foreach (var prop in IdentityProps)
            if (Get(row, prop) is { } raw && TryLong(raw, out var parsed) && parsed > 0)
            {
                id = parsed;
                break;
            }
        return (code, id);
    }

    /// <summary>Fill <paramref name="row"/> from the chosen record.
    /// <paramref name="visiblePaths"/> are the grid's visible bound
    /// property paths; only those columns (plus identity) fill.
    /// Returns the property names actually written.</summary>
    public static IReadOnlyList<string> Apply(
        object row, IReadOnlyCollection<string> visiblePaths,
        RowFillData data, (string Code, long? Id) previous,
        bool purchaseSide = false)
    {
        var changed = (previous.Id is > 0 && data.Id is > 0 && previous.Id != data.Id)
            || (previous.Code.Length > 0
                && !string.Equals(previous.Code, data.Code, StringComparison.OrdinalIgnoreCase)
                && !(previous.Id is > 0 && data.Id is > 0 && previous.Id == data.Id));
        var targets = new HashSet<string>(visiblePaths, StringComparer.Ordinal);
        foreach (var identity in IdentityProps)
            targets.Add(identity);
        // A read-only *Text display column (BOM StandardCostText)
        // fills through its underlying value property. The stem is
        // not always that property (StandardCostText/StdCostText
        // display StandardUnitCost, PriceText displays UnitPrice,
        // CostText displays UnitCost, TaxText displays TaxRate), so
        // the known display aliases resolve explicitly.
        foreach (var path in visiblePaths)
        {
            if (!path.EndsWith("Text", StringComparison.Ordinal) || path.Length <= 4)
                continue;
            targets.Add(path[..^4]);
            switch (path)
            {
                case "StandardCostText":
                case "StdCostText":
                    targets.Add("StandardUnitCost");
                    targets.Add("StandardCost");
                    break;
                case "PriceText":
                case "UnitPriceText":
                    targets.Add("UnitPrice");
                    targets.Add("Price");
                    break;
                case "CostText":
                case "UnitCostText":
                    targets.Add("UnitCost");
                    break;
                case "TaxText":
                case "TaxRateText":
                    targets.Add("TaxRate");
                    break;
            }
        }

        var written = new List<string>();
        foreach (var (prop, value, overwrite) in Mappings(data, purchaseSide))
        {
            if (!targets.Contains(prop))
                continue;
            var property = row.GetType().GetProperty(prop);
            if (property is null || !property.CanWrite)
                continue;
            if (!overwrite && !changed && !IsBlank(Get(row, prop)))
                continue;
            if (Set(row, property, value))
                written.Add(prop);
        }
        return written;
    }

    /// <summary>Clear the hidden identity when typed text no longer
    /// resolves to a record, so the row cannot save against a
    /// record the user no longer sees (order-window rule).</summary>
    public static void ClearIdentity(object row, CtxKind kind)
    {
        var props = kind switch
        {
            CtxKind.Item => new[] { "ItemId", "ComponentId" },
            CtxKind.Customer or CtxKind.Supplier or CtxKind.Party
                => new[] { "PartyId", "CustomerId", "SupplierId" },
            _ => Array.Empty<string>()
        };
        foreach (var prop in props)
        {
            var property = row.GetType().GetProperty(prop);
            if (property is not null && property.CanWrite)
                Set(row, property, null);
        }
    }

    // (property, value, alwaysOverwrite). Identity/code/name always
    // overwrite: they ARE the chosen record. Database-derived
    // defaults overwrite only on a changed record.
    private static IEnumerable<(string Prop, object? Value, bool Overwrite)>
        Mappings(RowFillData d, bool purchaseSide)
    {
        switch (d.Kind)
        {
            case CtxKind.Item:
                yield return ("ItemId", d.Id, true);
                yield return ("ItemId", d.Id, true);
                yield return ("ComponentId", d.Id, true);
                yield return ("ItemCode", d.Code, true);
                yield return ("ItemCode", d.Code, true);
                yield return ("ComponentCode", d.Code, true);
                // Returns/POS-exchange lines bind the item code
                // as plain Code: without this the search filled
                // the name and left the code blank, so the line
                // could not save (sales/purchase returns).
                yield return ("Code", d.Code, true);
                yield return ("ItemName", d.Name, true);
                yield return ("ComponentName", d.Name, true);
                yield return ("Name", d.Name, false);
                yield return ("Description", d.Name, false);
                var unit = purchaseSide && !string.IsNullOrWhiteSpace(d.PurchaseUnit)
                    ? d.PurchaseUnit : d.Unit;
                if (!string.IsNullOrWhiteSpace(unit))
                {
                    yield return ("Unit", unit, false);
                    yield return ("UnitCode", unit, false);
                }
                if (!string.IsNullOrWhiteSpace(d.Warehouse))
                {
                    yield return ("Warehouse", d.Warehouse, false);
                    yield return ("WarehouseCode", d.Warehouse, false);
                }
                var price = purchaseSide ? d.PurchasePrice : d.Price;
                yield return ("UnitPrice", price, false);
                yield return ("Price", price, false);
                yield return ("PriceText", Text(price), false);
                yield return ("UnitCost", d.Cost, false);
                yield return ("CostText", Text(d.Cost), false);
                yield return ("StandardUnitCost", d.StandardCost, false);
                yield return ("StandardCost", d.StandardCost, false);
                yield return ("StdCostText", Text(d.StandardCost), false);
                yield return ("StandardCostText", Text(d.StandardCost), false);
                yield return ("TaxRate", d.TaxRate, false);
                yield return ("TaxText", Text(d.TaxRate), false);
                if (!string.IsNullOrWhiteSpace(d.TaxCode))
                    yield return ("TaxCode", d.TaxCode, false);
                break;
            case CtxKind.Account:
                yield return ("AccountCode", d.Code, true);
                yield return ("AccountName", d.Name, true);
                if (!string.IsNullOrWhiteSpace(d.CostCenter))
                {
                    yield return ("CostCenter", d.CostCenter, false);
                    yield return ("CostCenterCode", d.CostCenter, false);
                }
                break;
            case CtxKind.Customer:
            case CtxKind.Supplier:
            case CtxKind.Party:
                yield return ("PartyId", d.Id, true);
                yield return ("CustomerId", d.Id, true);
                yield return ("SupplierId", d.Id, true);
                yield return ("PartyCode", d.Code, true);
                yield return ("CustomerCode", d.Code, true);
                yield return ("SupplierCode", d.Code, true);
                yield return ("PartyName", d.Name, true);
                yield return ("CustomerName", d.Name, true);
                yield return ("SupplierName", d.Name, true);
                break;
            case CtxKind.WorkCenter:
                yield return ("WorkCenterCode", d.Code, true);
                yield return ("WorkCenterName", d.Name, true);
                yield return ("HourlyRate", d.HourlyRate, false);
                break;
            case CtxKind.Warehouse:
                yield return ("WarehouseCode", d.Code, true);
                yield return ("Warehouse", d.Code, true);
                yield return ("WarehouseName", d.Name, true);
                break;
            case CtxKind.SalesRep:
                yield return ("SalesRepCode", d.Code, true);
                yield return ("SalesRepName", d.Name, true);
                yield return ("SalesRep", d.Name, true);
                break;
            case CtxKind.CostCenter:
                yield return ("CostCenterCode", d.Code, true);
                yield return ("CostCenterName", d.Name, true);
                yield return ("CostCenter", d.Code, true);
                break;
            case CtxKind.Currency:
                yield return ("CurrencyCode", d.Code, true);
                yield return ("CurrencyName", d.Name, true);
                yield return ("Currency", d.Code, true);
                break;
            case CtxKind.Employee:
                yield return ("EmployeeCode", d.Code, true);
                yield return ("EmployeeName", d.Name, true);
                yield return ("Employee", d.Name, true);
                break;
        }
    }

    private static string Text(decimal value)
        => value.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);

    private static object? Get(object row, string prop)
        => row.GetType().GetProperty(prop)?.GetValue(row);

    private static bool IsBlank(object? value) => value switch
    {
        null => true,
        string text => string.IsNullOrWhiteSpace(text)
            || (decimal.TryParse(text, System.Globalization.NumberStyles.Number,
                    System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                && parsed == 0m),
        decimal number => number == 0m,
        double number => number == 0d,
        long number => number == 0,
        int number => number == 0,
        _ => false
    };

    private static bool TryLong(object raw, out long value)
    {
        switch (raw)
        {
            case long number: value = number; return true;
            case int number: value = number; return true;
            case string text:
                return long.TryParse(text.Trim(),
                    System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out value);
            default: value = 0; return false;
        }
    }

    private static bool Set(
        object row, System.Reflection.PropertyInfo property, object? value)
    {
        var type = Nullable.GetUnderlyingType(property.PropertyType)
            ?? property.PropertyType;
        try
        {
            if (value is null)
            {
                property.SetValue(row,
                    property.PropertyType == typeof(string) ? string.Empty : null);
                return true;
            }
            object converted;
            if (type == typeof(string))
                converted = Convert.ToString(value,
                    System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
            else if (type == typeof(decimal))
                converted = Convert.ToDecimal(value,
                    System.Globalization.CultureInfo.InvariantCulture);
            else if (type == typeof(long))
                converted = Convert.ToInt64(value,
                    System.Globalization.CultureInfo.InvariantCulture);
            else if (type == typeof(int))
                converted = Convert.ToInt32(value,
                    System.Globalization.CultureInfo.InvariantCulture);
            else if (type == typeof(double))
                converted = Convert.ToDouble(value,
                    System.Globalization.CultureInfo.InvariantCulture);
            else if (type == typeof(Guid)
                && value is string guidText
                && Guid.TryParse(guidText, out var guid))
                converted = guid;
            else
                return false;
            property.SetValue(row, converted);
            return true;
        }
        catch (Exception ex)
        {
            // A row property that refuses the fill (validation in a
            // setter) must not break the selection; report and move on.
            ShouTech.App.Services.AppHost.Errors.Report(
                ShouTech.Domain.ErrorCodes.NonFatalInternalFailure, ex,
                $"RowFill.Set.{property.Name}");
            return false;
        }
    }
}

/// Central contextual-search wiring (owner directive 2026-12-09,
/// completed program-wide): BaseWin calls <see cref="AttachWindow"/>
/// on load for EVERY window, and <see cref="AttachGridCell"/> for
/// every schedule cell entering edit. A field/cell the classifier
/// designates (customer/item/account/...) gets the full
/// contextual behaviour — typing narrows, Enter places a unique
/// match in place, no/multiple matches open that entity's search
/// window sensing the field, F9 opens it directly — unless the
/// window already wired its own LookupSuggest there (registered
/// fields are never double-wired). Combo boxes select the matching
/// item from their own list; editable combos also get suggestions.
/// </summary>
internal static class ContextualSearchAutoWire
{
    // Picker/search surfaces themselves never recurse into a picker.
    private static readonly HashSet<string> ExcludedWindows = new(StringComparer.Ordinal)
    {
        "InfoWin", "HelpWin", "GlossaryWin", "PickWin", "PartySearchWin", "SerWin",
        "CoaWin", "DocSearchWin", "ComWin", "StpWiz", "LogWin", "Lang"
    };

    // One designated header field and the siblings a selection in
    // it fills (same stem + kind: PartyId/PartyCode/PartyName).
    private sealed record DesignatedField(
        FrameworkElement Field, CtxField Ctx, string Stem);

    public static void AttachWindow(BaseWin window)
    {
        if (ExcludedWindows.Contains(window.GetType().Name))
            return;
        var fields = new List<FrameworkElement>();
        var seen = new HashSet<FrameworkElement>();
        Collect(window, fields, seen, visual: true);
        Collect(window, fields, seen, visual: false);
        // Designate first, wire second: a selection fills the
        // field's same-stem siblings too (party id/code/name trio),
        // including read-only name displays.
        var designated = new List<DesignatedField>();
        foreach (var field in fields)
        {
            if (string.Equals(field.Tag as string, "SerialSearch", StringComparison.Ordinal))
                continue;
            var signal = SignalFor(field);
            if (ContextualFieldClassifier.Classify(signal, window.GetType().Name)
                is { } ctx)
                designated.Add(new DesignatedField(
                    field, ctx, ContextualFieldClassifier.StemFor(signal)));
        }
        foreach (var field in fields)
        {
            try
            {
                AttachField(window, field, designated);
            }
            catch (Exception ex)
            {
                ShouTech.App.Services.AppHost.Errors.Report(
                    ShouTech.Domain.ErrorCodes.NonFatalInternalFailure, ex,
                    $"{window.GetType().Name}.ContextualSearchAutoWire");
            }
        }
    }

    private static void FillSiblings(
        IReadOnlyList<DesignatedField> designated,
        FrameworkElement source, RowFillData data)
    {
        var self = designated.FirstOrDefault(d => ReferenceEquals(d.Field, source));
        if (self is null || self.Stem.Length == 0)
            return;
        foreach (var sibling in designated)
        {
            if (ReferenceEquals(sibling.Field, source)
                || sibling.Ctx.Kind != data.Kind
                || !string.Equals(sibling.Stem, self.Stem, StringComparison.Ordinal))
                continue;
            var value = data.ValueFor(sibling.Ctx.Value);
            switch (sibling.Field)
            {
                case TextBox textBox:
                    textBox.Text = value;
                    break;
                case ComboBox combo:
                    SelectComboValue(combo, value);
                    break;
            }
        }
    }

    private static void SelectComboValue(ComboBox combo, string value)
    {
        foreach (var item in combo.Items)
        {
            if (item is null || item == System.Windows.Data.CollectionView.NewItemPlaceholder)
                continue;
            if (ItemMatches(item, value))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.IsEditable)
            combo.Text = value;
    }

    private static void Collect(
        DependencyObject root, List<FrameworkElement> fields,
        HashSet<FrameworkElement> seen, bool visual)
    {
        if (root is DataGrid)
            return; // schedule cells wire on edit, not as static fields
        if (root is TextBox or ComboBox
            && root is FrameworkElement element && seen.Add(element))
            fields.Add(element);
        if (visual)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                Collect(VisualTreeHelper.GetChild(root, i), fields, seen, visual);
        }
        else
        {
            foreach (var child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject dependency)
                    Collect(dependency, fields, seen, visual);
        }
    }

    private static void AttachField(
        BaseWin window, FrameworkElement field,
        IReadOnlyList<DesignatedField> designated)
    {
        if (ContextualSearchRegistry.IsRegistered(field))
            return;
        if (field is TextBox { IsReadOnly: true })
            return;
        if (string.Equals(field.Tag as string, "SerialSearch", StringComparison.Ordinal))
            return;
        var signal = SignalFor(field);
        var ctx = ContextualFieldClassifier.Classify(signal, window.GetType().Name);
        if (ctx is not { } fieldCtx)
            return;
        var title = LabelTextFor(field) ?? signal ?? fieldCtx.Kind.ToString();
        void OnSelected(RowFillData data) => FillSiblings(designated, field, data);
        switch (field)
        {
            case TextBox textBox:
                AttachKind(window, textBox, fieldCtx, title,
                    value => textBox.Text = value, onSelected: OnSelected);
                break;
            case ComboBox combo:
                AttachCombo(window, combo, fieldCtx, title, OnSelected);
                break;
        }
    }

    // Windows whose entry table wires its own item suggestions
    // in the grid cells (invoice, orders, purchase
    // requisition): the central inference must not double-wire
    // their first cell. PosReturnWin wires only its header
    // exchange-code field, so its return/exchange grid cells
    // take the central search like every other entry table.
    private static readonly HashSet<string> OwnItemWiringWindows =
        new(StringComparer.Ordinal)
        {
            "InvoiceWin", "OrdWin", "PurchaseRequisitionWin",
            // Print Barcode wires its own search-and-insert for
            // every column (name fills unit/color/size/price/
            // barcode, unit and barcode re-derive each other).
            // It was missing here, so the central inference
            // (Name beside Barcode+Unit) double-wired the name
            // cell: two Enter searches, a modal picker opened
            // inside the grid tunnel, and the program collapsed
            // when Man entered an item (2026-12-26).
            "BarWin"
        };

    /// <summary>First-cell inference (Man 2026-12-25, whole-program
    /// grid audit): entry tables whose name column binds a generic
    /// path (Description / Name) got NO search, because the
    /// classifier only knew designated paths — window after
    /// window, the first cell did not search. The grid itself says
    /// what it is: a Description/Name cell beside an ItemCode (or
    /// Barcode+Unit) column is the item name search; beside
    /// AccountCode it is the account name search; beside
    /// PartyCode/CustomerCode/SupplierCode the party name search.
    /// Free-text Description in a grid with no such sibling stays
    /// free text, and definition cards (Name beside Code only)
    /// are never inferred — their name is their identity.</summary>
    private static CtxField? InferFirstCellSearch(
        BaseWin window, DataGrid grid, DataGridColumn column,
        string? path)
    {
        if (OwnItemWiringWindows.Contains(window.GetType().Name)
            || grid.IsReadOnly)
            return null;
        var segment = (path ?? string.Empty)
            .Split('.')[^1];
        if (segment is not ("Description" or "Name"
                or "ItemDescription" or "MaterialName"))
            return null;
        // Every column type counts as a sibling (bound, combo,
        // template via ClipboardContentBinding/SortMemberPath):
        // a code column built as a template must not hide the
        // first-cell search (issue 40 audit).
        var siblings = grid.Columns
            .Where(c => !ReferenceEquals(c, column))
            .Select(c => ShouTech.App.Services.GridSearchBehavior
                .ColumnPath(c)?.Split('.')[^1])
            .Where(p => !string.IsNullOrEmpty(p))
            .ToHashSet(StringComparer.Ordinal);
        if (siblings.Contains("ItemCode")
            || (siblings.Contains("Barcode")
                && siblings.Contains("Unit"))
            // Sales/purchase/POS returns and POS exchange bind
            // Code + Description + Unit: that Description is
            // the item name search. Name + Code + Unit is not
            // inferred (POS/QC/barcode definition identity).
            || (segment == "Description"
                && siblings.Contains("Code")
                && siblings.Contains("Unit")))
            return new CtxField(CtxKind.Item, CtxValue.Name);
        if (siblings.Contains("AccountCode"))
            return new CtxField(CtxKind.Account, CtxValue.Name);
        if (siblings.Contains("PartyCode"))
            return new CtxField(CtxKind.Party, CtxValue.Name);
        if (siblings.Contains("CustomerCode"))
            return new CtxField(CtxKind.Customer, CtxValue.Name);
        if (siblings.Contains("SupplierCode"))
            return new CtxField(CtxKind.Supplier, CtxValue.Name);
        return null;
    }

    // Sourced lines (sales/purchase/POS returns, delivery,
    // receipt-return, supplier quotation): the name cell is
    // the first-cell search, but the line's identity belongs
    // to the source document — its code column is read-only.
    // Searching there must never re-identify the line (the
    // return would post a different item against the source
    // line number); it finds and activates the matching line
    // already in the table instead. A blank/new line (no code
    // yet) or an editable code column takes the normal
    // search-and-insert fill.
    private static bool IsSourcedLine(
        DataGrid grid, CtxField ctx, (string Code, long? Id) previous)
    {
        if (ctx.Value != CtxValue.Name || previous.Code.Length == 0)
            return false;
        var codePaths = ctx.Kind switch
        {
            CtxKind.Item => new[] { "ItemCode", "ComponentCode", "Code" },
            CtxKind.Account => new[] { "AccountCode" },
            CtxKind.Customer => new[] { "CustomerCode", "PartyCode" },
            CtxKind.Supplier => new[] { "SupplierCode", "PartyCode" },
            CtxKind.Party => new[] { "PartyCode", "CustomerCode", "SupplierCode" },
            _ => Array.Empty<string>()
        };
        return grid.Columns.OfType<DataGridBoundColumn>().Any(c =>
            c.IsReadOnly
            && (c.Binding as System.Windows.Data.Binding)
                ?.Path?.Path?.Split('.')[^1] is { } segment
            && codePaths.Contains(segment));
    }

    private static void ActivateMatchingLine(
        DataGrid grid, CtxKind kind, string code)
    {
        grid.Dispatcher.BeginInvoke(new Action(() =>
        {
            foreach (var candidate in grid.Items)
            {
                if (candidate is null
                    || candidate == System.Windows.Data
                        .CollectionView.NewItemPlaceholder)
                    continue;
                if (string.Equals(
                        RowFill.IdentityOf(candidate, kind).Code,
                        code, StringComparison.OrdinalIgnoreCase))
                {
                    ShouTech.App.Interaction.DataGridTableBehavior
                        .SelectItem(grid, candidate);
                    grid.ScrollIntoView(candidate);
                    grid.Focus();
                    return;
                }
            }
        }), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Schedule-cell wiring: the column's binding path
    /// designates the cell (AccountCode, ItemCode, PartyCode,
    /// Warehouse, ...). The editing text box gets the same
    /// contextual behaviour as a header field; the chosen value is
    /// written into the editor so the grid commit carries it, and
    /// the whole row fills from the chosen record (remaining
    /// visible columns, per the owner entry-table rule). Typed
    /// text committed without a pick (Tab away) resolves the same
    /// way when it matches exactly one record.</summary>
    public static void AttachGridCell(
        BaseWin window, DataGrid grid, DataGridPreparingCellForEditEventArgs e)
    {
        if (ExcludedWindows.Contains(window.GetType().Name))
            return;
        if (e.Column is not DataGridBoundColumn bound
            || bound.Binding is not System.Windows.Data.Binding binding)
            return;
        var ctx = ContextualFieldClassifier.Classify(
            binding.Path?.Path, window.GetType().Name)
            ?? InferFirstCellSearch(window, grid, e.Column,
                binding.Path?.Path);
        if (ctx is not { } designated)
            return;
        var title = e.Column.Header?.ToString() ?? binding.Path?.Path
            ?? designated.Kind.ToString();
        switch (e.EditingElement)
        {
            case TextBox editor when !editor.IsReadOnly
                && !ContextualSearchRegistry.IsRegistered(editor):
            {
                var item = e.Row.Item;
                var column = e.Column;
                // Identity before this edit: the editor pushes the
                // typed partial into the row while typing, so the
                // changed-record test needs the pre-edit value.
                var previous = item is null
                    || item == System.Windows.Data.CollectionView.NewItemPlaceholder
                    ? (string.Empty, (long?)null)
                    : RowFill.IdentityOf(item, designated.Kind);
                var sourced = IsSourcedLine(grid, designated, previous);
                var originalText = editor.Text;
                if (item is not null
                    && item != System.Windows.Data.CollectionView.NewItemPlaceholder)
                    RememberEdit(grid, item, binding.Path?.Path ?? string.Empty,
                        designated, previous, window.GetType().Name,
                        sourced, originalText);
                ContextualSearchRegistry.MarkEnterOwned(editor);
                AttachKind(window, editor, designated, title,
                    value => editor.Text = value,
                    afterSelect: () => editor.Dispatcher.BeginInvoke(new Action(() =>
                        ShouTech.App.Interaction.DataGridTableBehavior.CommitAndAdvance(
                            grid, item, column)),
                        System.Windows.Threading.DispatcherPriority.Input),
                    onSelected: data =>
                    {
                        if (item is null
                            || item == System.Windows.Data
                                .CollectionView.NewItemPlaceholder)
                            return;
                        if (sourced && !string.Equals(data.Code,
                                previous.Item1,
                                StringComparison.OrdinalIgnoreCase))
                        {
                            editor.Text = originalText;
                            ActivateMatchingLine(grid, designated.Kind,
                                data.Code);
                            return;
                        }
                        RowFill.Apply(item, VisiblePaths(grid), data, previous,
                            PurchaseWindows.Contains(window.GetType().Name));
                    });
                break;
            }
            case ComboBox combo when !ContextualSearchRegistry.IsRegistered(combo):
            {
                var item = e.Row.Item;
                var previous = item is null
                    || item == System.Windows.Data.CollectionView.NewItemPlaceholder
                    ? (string.Empty, (long?)null)
                    : RowFill.IdentityOf(item, designated.Kind);
                var comboSourced = IsSourcedLine(grid, designated, previous);
                AttachCombo(window, combo, designated, title, data =>
                {
                    if (item is null
                        || item == System.Windows.Data
                            .CollectionView.NewItemPlaceholder)
                        return;
                    if (comboSourced && !string.Equals(data.Code,
                            previous.Item1,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        ActivateMatchingLine(grid, designated.Kind,
                            data.Code);
                        return;
                    }
                    RowFill.Apply(item, VisiblePaths(grid), data, previous,
                        PurchaseWindows.Contains(window.GetType().Name));
                });
                break;
            }
        }
    }

    // Purchase-side entry tables fill purchase unit + last
    // purchase price; every other table fills sales unit + price.
    // Real class names, not file names: the file-name forms
    // (SupQtW/PurRcR/PurRtW) never matched GetType().Name, so
    // purchase-side tables filled the sales unit/price.
    private static readonly HashSet<string> PurchaseWindows = new(StringComparer.Ordinal)
    {
        "SupplierQuotationEntryWin", "PurchaseReceiptReturnWin",
        "PurchaseReturnWin", "PurchaseRequisitionWin"
    };

    private static List<string> VisiblePaths(DataGrid grid)
        => grid.Columns
            .Where(c => c.Visibility == Visibility.Visible)
            .OfType<DataGridBoundColumn>()
            .Select(c => (c.Binding as System.Windows.Data.Binding)?.Path?.Path)
            .Where(p => !string.IsNullOrEmpty(p))
            .Select(p => p!)
            .ToList();

    // Typed-commit resolution for centrally wired cells only: a
    // window's own cell wiring (invoice/order/requisition) resolves
    // its own cells and is never second-guessed here. The edit
    // snapshot is keyed by row item and consumed on commit.
    private sealed record EditSnapshot(
        string Path, CtxField Ctx, (string Code, long? Id) Previous,
        string WindowName, bool Sourced = false,
        string OriginalText = "");

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        object, EditSnapshot> PendingEdits = new();
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<
        DataGrid, object> TypedResolveGrids = new();

    private static void RememberEdit(
        DataGrid grid, object item, string path, CtxField ctx,
        (string Code, long? Id) previous, string windowName,
        bool sourced = false, string originalText = "")
    {
        PendingEdits.Remove(item);
        PendingEdits.Add(item, new EditSnapshot(
            path, ctx, previous, windowName, sourced, originalText));
        if (!TypedResolveGrids.TryGetValue(grid, out _))
        {
            TypedResolveGrids.Add(grid, new object());
            grid.CellEditEnding += OnTypedCellEditEnding;
        }
    }

    private static void OnTypedCellEditEnding(
        object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (sender is not DataGrid grid
            || e.EditAction != DataGridEditAction.Commit
            || e.Row.Item is not { } item
            || !PendingEdits.TryGetValue(item, out var snapshot))
            return;
        PendingEdits.Remove(item);
        if (e.Column is not DataGridBoundColumn bound
            || bound.Binding is not System.Windows.Data.Binding binding
            || binding.Path?.Path != snapshot.Path
            || e.EditingElement is not TextBox editor)
            return;
        var typed = editor.Text.Trim();
        if (typed.Length == 0)
            return;
        // A pick already filled the row and placed the canonical
        // value in the editor; resolving it again is a no-op fill
        // of the same record, which preserves manual edits.
        try
        {
            var data = ResolveTyped(snapshot.Ctx, typed);
            if (snapshot.Sourced
                && (data is null || !string.Equals(data.Code,
                    snapshot.Previous.Code,
                    StringComparison.OrdinalIgnoreCase)))
            {
                // Sourced line: typed search text never rewrites
                // the source description/identity; a resolved
                // different record activates its own line.
                editor.Text = snapshot.OriginalText;
                if (data is not null)
                    ActivateMatchingLine(grid, snapshot.Ctx.Kind,
                        data.Code);
                return;
            }
            if (data is null)
            {
                // Typed CODE text that matches nothing (or several)
                // must not keep the previous record's identity.
                // Name/description text may be a custom snapshot,
                // so it never unlinks the record.
                if (snapshot.Ctx.Value == CtxValue.Code
                    && !string.Equals(typed, snapshot.Previous.Code,
                        StringComparison.OrdinalIgnoreCase))
                    RowFill.ClearIdentity(item, snapshot.Ctx.Kind);
                return;
            }
            RowFill.Apply(item, VisiblePaths(grid), data, snapshot.Previous,
                PurchaseWindows.Contains(snapshot.WindowName));
            editor.Text = data.ValueFor(snapshot.Ctx.Value);
        }
        catch (Exception ex)
        {
            ShouTech.App.Services.AppHost.Errors.Report(
                ShouTech.Domain.ErrorCodes.NonFatalInternalFailure, ex,
                "ContextualSearchAutoWire.TypedResolve");
        }
    }

    /// <summary>Exact code/name match wins; otherwise a unique
    /// partial match; several or none resolve to null (Enter opens
    /// the search window for those, Tab leaves the typed text).</summary>
    private static RowFillData? ResolveTyped(CtxField ctx, string typed)
    {
        switch (ctx.Kind)
        {
            case CtxKind.Item:
            {
                var matches = ShouTech.App.Services.MatRepo.SearchLookup(typed, 8);
                var pick = matches.FirstOrDefault(m =>
                        string.Equals(m.Code, typed, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(m.Name, typed, StringComparison.OrdinalIgnoreCase))
                    ?? (matches.Count == 1 ? matches[0] : null);
                if (pick is null)
                    return null;
                var full = ShouTech.App.Services.MatRepo.LoadById(
                    pick.Id, includeChildren: false);
                return full is null ? null : RowFillData.FromItem(full);
            }
            case CtxKind.Account:
            {
                var matches = ShouTech.App.Services.LookupSearch.Rank(
                    AccountCache(), typed,
                    a => $"{a.Code} {a.Name} {a.NameEn}", a => a.Code, take: 8);
                var pick = matches.FirstOrDefault(a =>
                        string.Equals(a.Code, typed, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(a.Name, typed, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(a.NameEn, typed, StringComparison.OrdinalIgnoreCase))
                    ?? (matches.Count == 1 ? matches[0] : null);
                return pick is null ? null : RowFillData.FromAccount(pick);
            }
            case CtxKind.WorkCenter:
            {
                var centers = Task.Run(WorkCentersAsync).GetAwaiter().GetResult();
                var matches = ShouTech.App.Services.LookupSearch.Rank(
                    centers, typed, c => $"{c.Code} {c.Name}", c => c.Code, take: 8);
                var pick = matches.FirstOrDefault(c =>
                        string.Equals(c.Code, typed, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(c.Name, typed, StringComparison.OrdinalIgnoreCase))
                    ?? (matches.Count == 1 ? matches[0] : null);
                return pick is null ? null : RowFillData.FromWorkCenter(pick);
            }
            case CtxKind.Customer:
            case CtxKind.Supplier:
            case CtxKind.Party:
            {
                var kind = ctx.Kind switch
                {
                    CtxKind.Customer => ShouTech.Domain.Entities.PartyKinds.Customer,
                    CtxKind.Supplier => ShouTech.Domain.Entities.PartyKinds.Supplier,
                    _ => null
                };
                var service = ShouTech.App.Services.AppHost.MasterCards;
                if (service is null)
                    return null;
                var company = ShouTech.App.AppState.CurrentCompanyCode ?? string.Empty;
                var matches = Task.Run(
                    () => service.SearchPartiesAsync(company, kind, typed))
                    .GetAwaiter().GetResult();
                var pick = matches.FirstOrDefault(p =>
                        string.Equals(p.Code, typed, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(PartyName(p), typed, StringComparison.OrdinalIgnoreCase))
                    ?? (matches.Count == 1 ? matches[0] : null);
                return pick is null
                    ? null
                    : RowFillData.FromParty(ctx.Kind, pick, PartyName(pick));
            }
            default:
            {
                var company = ShouTech.App.AppState.CurrentCompanyCode ?? string.Empty;
                var items = Task.Run(() => LookupRecsAsync(ctx.Kind, company))
                    .GetAwaiter().GetResult();
                var matches = ShouTech.App.Services.LookupSearch.Rank(
                    items, typed,
                    item => $"{item.Code} {item.Name} {item.SearchText}",
                    item => item.Code, take: 8);
                var pick = matches.FirstOrDefault(item =>
                        string.Equals(item.Code, typed, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(item.Name, typed, StringComparison.OrdinalIgnoreCase))
                    ?? (matches.Count == 1 ? matches[0] : null);
                return pick is null ? null : RowFillData.FromLookup(ctx.Kind, pick);
            }
        }
    }

    private static void AttachCombo(
        BaseWin window, ComboBox combo, CtxField ctx, string title,
        Action<RowFillData>? onSelected = null)
    {
        // Select the matching item from the combo's own list (code
        // first, then name/display); an editable combo with no
        // matching item keeps the chosen text.
        void Apply(string value) => SelectComboValue(combo, value);

        if (combo.IsEditable)
        {
            combo.ApplyTemplate();
            if (combo.Template?.FindName("PART_EditableTextBox", combo) is TextBox editor
                && !ContextualSearchRegistry.IsRegistered(editor))
            {
                AttachKind(window, editor, ctx, title, Apply,
                    onSelected: onSelected);
                return;
            }
        }
        // Non-editable combo: F9 opens the entity search window and
        // selects the choice; Enter keeps committing the drop-down.
        ContextualSearchRegistry.Register(combo,
            () => OpenPicker(window, ctx, title, combo.Text?.Trim() ?? string.Empty,
                Apply, onSelected));
    }

    private static bool ItemMatches(object item, string value)
    {
        if (item is string text)
            return string.Equals(text.Trim(), value, StringComparison.OrdinalIgnoreCase)
                || text.StartsWith(value + " ", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith(value + " —", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith(value + " -", StringComparison.OrdinalIgnoreCase);
        foreach (var property in new[]
        {
            "Code", "EmployeeCode", "WarehouseCode", "AccountCode",
            "ItemCode", "PartyCode", "CustomerCode", "SupplierCode",
            "Name", "DisplayName", "NameEn", "FullName"
        })
        {
            var candidate = item.GetType().GetProperty(property)?.GetValue(item)?.ToString();
            if (!string.IsNullOrWhiteSpace(candidate)
                && (string.Equals(candidate.Trim(), value, StringComparison.OrdinalIgnoreCase)
                    || candidate.StartsWith(value + " —", StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    private static void AttachKind(
        BaseWin window, TextBox target, CtxField ctx, string title,
        Action<string> apply, Action? afterSelect = null,
        Action<RowFillData>? onSelected = null)
    {
        var company = ShouTech.App.AppState.CurrentCompanyCode ?? string.Empty;
        // One selection path for suggestion, unique-match Enter and
        // the search window: place the field's own value, then hand
        // the full record to the row/sibling fill.
        void Select(RowFillData data)
        {
            apply(data.ValueFor(ctx.Value));
            onSelected?.Invoke(data);
        }

        switch (ctx.Kind)
        {
            case CtxKind.Account:
                _ = new LookupSuggest<ShouTech.App.Services.AccRepo.AccRec>(
                    target,
                    query => Task.Run<IReadOnlyList<ShouTech.App.Services.AccRepo.AccRec>>(
                        () => ShouTech.App.Services.LookupSearch.Rank(
                            AccountCache(), query,
                            a => $"{a.Code} {a.Name} {a.NameEn}", a => a.Code, take: 8)),
                    a => ShouTech.App.Services.AccRepo.FormatAccountDisplay(a),
                    a => Select(RowFillData.FromAccount(a)),
                    query => ContextSearch.Account(window, query,
                        a => Select(RowFillData.FromAccount(a))),
                    afterSelect: afterSelect);
                break;
            case CtxKind.Customer:
            case CtxKind.Supplier:
            case CtxKind.Party:
            {
                var kind = ctx.Kind switch
                {
                    CtxKind.Customer => ShouTech.Domain.Entities.PartyKinds.Customer,
                    CtxKind.Supplier => ShouTech.Domain.Entities.PartyKinds.Supplier,
                    _ => null
                };
                _ = new LookupSuggest<ShouTech.Domain.Entities.Party>(
                    target,
                    async query =>
                    {
                        var service = ShouTech.App.Services.AppHost.MasterCards;
                        return service is null
                            ? Array.Empty<ShouTech.Domain.Entities.Party>()
                            : await service.SearchPartiesAsync(company, kind, query);
                    },
                    PartyDisplay,
                    party => Select(RowFillData.FromParty(
                        ctx.Kind, party, PartyName(party))),
                    query => ContextSearch.Party(window, kind, query,
                        party => Select(RowFillData.FromParty(
                            ctx.Kind, party, PartyName(party)))),
                    afterSelect: afterSelect);
                break;
            }
            case CtxKind.Item:
                _ = new LookupSuggest<ShouTech.App.Services.MatRepo.MatLookupRec>(
                    target,
                    query => Task.Run<IReadOnlyList<ShouTech.App.Services.MatRepo.MatLookupRec>>(
                        () => ShouTech.App.Services.MatRepo.SearchLookup(query, 8)),
                    m => $"{m.Name}  |  {m.Code}  |  {m.Gtin}",
                    m => Select(ItemData(m.Id, m.Code, m.Name)),
                    query => ContextSearch.Item(window, query,
                        picked => Select(ItemData(
                            picked[0].Id, picked[0].Code, picked[0].Name))),
                    afterSelect: afterSelect);
                break;
            case CtxKind.WorkCenter:
                _ = new LookupSuggest<ShouTech.Domain.Entities.WorkCenter>(
                    target,
                    async query =>
                    {
                        var centers = await WorkCentersAsync();
                        return ShouTech.App.Services.LookupSearch.Rank(
                            centers, query,
                            c => $"{c.Code} {c.Name}", c => c.Code, take: 8);
                    },
                    c => $"{c.Name}  |  {c.Code}",
                    c => Select(RowFillData.FromWorkCenter(c)),
                    query => OpenPicker(window, ctx, title, query, apply, onSelected),
                    afterSelect: afterSelect);
                break;
            default:
                _ = new LookupSuggest<ShouTech.App.Services.CardStore.LookupRec>(
                    target,
                    query => LookupRecSearchAsync(ctx.Kind, company, query),
                    item => $"{item.Name}  |  {item.Code}",
                    item => Select(RowFillData.FromLookup(ctx.Kind, item)),
                    query => OpenPicker(window, ctx, title, query, apply, onSelected),
                    afterSelect: afterSelect);
                break;
        }
    }

    /// <summary>Full item record for the fill (unit / warehouse
    /// / price / cost live on the card, not the suggestion
    /// projection); falls back to identity-only data if the card
    /// vanished between search and selection.</summary>
    private static RowFillData ItemData(long id, string code, string name)
    {
        var full = ShouTech.App.Services.MatRepo.LoadById(id, includeChildren: false);
        return full is null
            ? new RowFillData(CtxKind.Item, code, name, id)
            : RowFillData.FromItem(full);
    }

    private static bool OpenPicker(
        BaseWin window, CtxField ctx, string title, string query,
        Action<string> apply, Action<RowFillData>? onSelected = null)
    {
        void Select(RowFillData data)
        {
            apply(data.ValueFor(ctx.Value));
            onSelected?.Invoke(data);
        }

        switch (ctx.Kind)
        {
            case CtxKind.Account:
                return ContextSearch.Account(window, query,
                    a => Select(RowFillData.FromAccount(a)));
            case CtxKind.Customer:
            case CtxKind.Supplier:
            case CtxKind.Party:
            {
                var kind = ctx.Kind switch
                {
                    CtxKind.Customer => ShouTech.Domain.Entities.PartyKinds.Customer,
                    CtxKind.Supplier => ShouTech.Domain.Entities.PartyKinds.Supplier,
                    _ => null
                };
                return ContextSearch.Party(window, kind, query,
                    party => Select(RowFillData.FromParty(
                        ctx.Kind, party, PartyName(party))));
            }
            case CtxKind.Item:
                return ContextSearch.Item(window, query,
                    picked => Select(ItemData(
                        picked[0].Id, picked[0].Code, picked[0].Name)));
            case CtxKind.WorkCenter:
            {
                var centers = Task.Run(WorkCentersAsync).GetAwaiter().GetResult();
                var items = centers
                    .Select(c => new ShouTech.App.Services.CardStore.LookupRec(
                        c.Code, c.Name, $"{c.Code} {c.Name}"))
                    .ToList();
                var pick = PickWin.ShowPicker(window, title, items, query);
                var center = pick is null
                    ? null
                    : centers.FirstOrDefault(c => string.Equals(
                        c.Code, pick.Code, StringComparison.OrdinalIgnoreCase));
                if (center is null)
                    return false;
                Select(RowFillData.FromWorkCenter(center));
                return true;
            }
            default:
            {
                var company = ShouTech.App.AppState.CurrentCompanyCode ?? string.Empty;
                var items = Task.Run(() => LookupRecsAsync(ctx.Kind, company))
                    .GetAwaiter().GetResult();
                var pick = PickWin.ShowPicker(window, title, items, query);
                if (pick is null)
                    return false;
                Select(RowFillData.FromLookup(ctx.Kind, pick));
                return true;
            }
        }
    }

    private static async Task<IReadOnlyList<ShouTech.Domain.Entities.WorkCenter>>
        WorkCentersAsync()
    {
        var service = ShouTech.App.Services.AppHost.MfgOps;
        if (service is null)
            return Array.Empty<ShouTech.Domain.Entities.WorkCenter>();
        var company = ShouTech.App.AppState.CurrentCompanyCode ?? string.Empty;
        return await service.GetWorkCentersAsync(company);
    }

    private static string PartyDisplay(ShouTech.Domain.Entities.Party party)
        => $"{PartyName(party)}  |  {party.Code}  |  {party.Phone}";

    private static string PartyName(ShouTech.Domain.Entities.Party party)
        => string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(party.NameAr)
            ? party.NameAr
            : party.NameEn;

    // Short-lived caches so typing in any window does not reload the
    // chart / lookup schedules per keystroke; a minute keeps a
    // just-added record reachable without reopening the window.
    private static readonly object CacheLock = new();
    private static (string Company, DateTime At, IReadOnlyList<ShouTech.App.Services.AccRepo.AccRec> Rows)? _accountCache;
    private static readonly Dictionary<string, (DateTime At, IReadOnlyList<ShouTech.App.Services.CardStore.LookupRec> Rows)> _lookupCache = new();

    private static IReadOnlyList<ShouTech.App.Services.AccRepo.AccRec> AccountCache()
    {
        var company = ShouTech.App.AppState.CurrentCompanyCode ?? string.Empty;
        lock (CacheLock)
        {
            if (_accountCache is { } cache && cache.Company == company
                && AppClock.UtcNow - cache.At < TimeSpan.FromMinutes(1))
                return cache.Rows;
        }
        var rows = ShouTech.App.Services.AccRepo.LoadAll()
            .Where(a => string.Equals(a.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Status, "Active", StringComparison.OrdinalIgnoreCase))
            .ToList();
        lock (CacheLock)
            _accountCache = (company, AppClock.UtcNow, rows);
        return rows;
    }

    private static async Task<IReadOnlyList<ShouTech.App.Services.CardStore.LookupRec>>
        LookupRecSearchAsync(CtxKind kind, string company, string query)
    {
        var items = await LookupRecsAsync(kind, company);
        return ShouTech.App.Services.LookupSearch.Rank(items, query,
            item => $"{item.Code} {item.Name} {item.SearchText}",
            item => item.Code, take: 8);
    }

    private static async Task<IReadOnlyList<ShouTech.App.Services.CardStore.LookupRec>>
        LookupRecsAsync(CtxKind kind, string company)
    {
        var cacheKey = company + "|" + kind;
        lock (CacheLock)
        {
            if (_lookupCache.TryGetValue(cacheKey, out var cache)
                && AppClock.UtcNow - cache.At < TimeSpan.FromMinutes(1))
                return cache.Rows;
        }
        IReadOnlyList<ShouTech.App.Services.CardStore.LookupRec> rows;
        if (kind == CtxKind.Employee)
        {
            var service = ShouTech.App.Services.AppHost.Hr;
            var employees = service is null
                ? Array.Empty<ShouTech.Domain.Entities.HrEmployee>()
                : await service.GetEmployeesAsync(company);
            rows = employees
                .Select(e => new ShouTech.App.Services.CardStore.LookupRec(
                    e.EmployeeCode, e.FullName, $"{e.EmployeeCode} {e.FullName}"))
                .ToList();
        }
        else
        {
            rows = await Task.Run<IReadOnlyList<ShouTech.App.Services.CardStore.LookupRec>>(
                () => kind switch
                {
                    CtxKind.Warehouse => ShouTech.App.Services.CardStore.LoadWarehouseLookup(),
                    CtxKind.SalesRep => ShouTech.App.Services.CardStore.LoadSalesReps(),
                    CtxKind.CostCenter => ShouTech.App.Services.CardStore.LoadCostCenters(),
                    CtxKind.Currency => ShouTech.App.Services.CardStore.LoadCurrencies(),
                    _ => Array.Empty<ShouTech.App.Services.CardStore.LookupRec>()
                });
        }
        lock (CacheLock)
            _lookupCache[cacheKey] = (AppClock.UtcNow, rows);
        return rows;
    }

    /// <summary>The field's designation signal: its own localization
    /// key, else its side label's key, else its XAML name, else its
    /// binding path.</summary>
    private static string? SignalFor(FrameworkElement field)
    {
        var own = ShouTech.App.Localization.LocProps.GetKey(field);
        if (!string.IsNullOrWhiteSpace(own))
            return own;
        var label = SiblingLabel(field);
        if (label?.Tag is string key && key.Contains('.'))
            return key;
        if (!string.IsNullOrWhiteSpace(field.Name))
            return field.Name;
        if (field is TextBox textBox
            && System.Windows.Data.BindingOperations.GetBinding(
                textBox, TextBox.TextProperty)?.Path?.Path is { Length: > 0 } path)
            return path;
        if (field is ComboBox combo
            && System.Windows.Data.BindingOperations.GetBinding(
                combo, ComboBox.TextProperty)?.Path?.Path is { Length: > 0 } comboPath)
            return comboPath;
        return null;
    }

    private static string? LabelTextFor(FrameworkElement field)
    {
        var label = SiblingLabel(field);
        return string.IsNullOrWhiteSpace(label?.Text) ? null : label.Text.Trim();
    }

    /// <summary>The side/above label of a form field: same grid row
    /// in an earlier column, or the preceding label in its panel.
    /// Composite fields (text box + search button) resolve through
    /// their host panel.</summary>
    private static TextBlock? SiblingLabel(FrameworkElement field)
    {
        DependencyObject node = field;
        while (LogicalTreeHelper.GetParent(node) is { } parent
               && parent is not Window)
        {
            if (parent is Grid grid && node is FrameworkElement child)
            {
                var row = Grid.GetRow(child);
                var column = Grid.GetColumn(child);
                TextBlock? best = null;
                var bestColumn = -1;
                foreach (var sibling in grid.Children.OfType<TextBlock>())
                {
                    var siblingColumn = Grid.GetColumn(sibling);
                    if (Grid.GetRow(sibling) == row && siblingColumn < column
                        && siblingColumn > bestColumn
                        && sibling.Tag is string tag && tag.Contains('.'))
                    {
                        best = sibling;
                        bestColumn = siblingColumn;
                    }
                }
                if (best is not null)
                    return best;
            }
            else if (parent is Panel panel && node is UIElement element)
            {
                var index = panel.Children.IndexOf(element);
                for (var i = index - 1; i >= 0; i--)
                    if (panel.Children[i] is TextBlock label
                        && label.Tag is string tag && tag.Contains('.'))
                        return label;
            }
            node = parent;
        }
        return null;
    }
}
