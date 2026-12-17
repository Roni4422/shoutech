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
        for (var node = focused; node is not null; node = VisualTreeHelper.GetParent(node))
            if (node.GetValue(EnterOwnedProperty) is true)
                return true;
        return false;
    }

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
                _afterSelect?.Invoke();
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
                _afterSelect?.Invoke();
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
                _afterSelect?.Invoke();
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
        if (_afterSelect is not null)
            ContextualSearchRegistry.ClearEnterOwned(_target);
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

/// <summary>The entity a designated lookup field/cell searches.</summary>
internal enum CtxKind
{
    Account, Customer, Supplier, Party, Material, Warehouse,
    SalesRep, CostCenter, Currency, Employee
}

/// <summary>Which part of the chosen record the requesting field
/// stores: its code, its display name, or its numeric ledger/material
/// id (the *Id fields that parse a long on save).</summary>
internal enum CtxValue { Code, Name, Id }

internal readonly record struct CtxField(CtxKind Kind, CtxValue Value);

/// <summary>
/// Senses which entity a field searches from its designation signal:
/// the localization key of its side label (language-neutral, e.g.
/// "Assets.AcquisitionAccount", "Invoice.Warehouse"), its XAML name,
/// or its binding path ("AccountCode"). This is the central
/// designation table for contextual search: every window's customer /
/// supplier / party / material / account / warehouse / sales-rep /
/// cost-center / currency / employee field is designated here once,
/// instead of each window wiring its own F9. Free-text lookalikes
/// (bank name/account number, party kind, customer scope/group,
/// supplier reference, material description name, own-card identity)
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
    };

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

        var segment = key[(key.LastIndexOf('.') + 1)..];
        // XAML names carry control prefixes (TxtCustomer, CmbWarehouse).
        foreach (var prefix in new[] { "Txt", "Cmb", "txt", "cmb", "_" })
            if (segment.StartsWith(prefix, StringComparison.Ordinal)
                && segment.Length > prefix.Length
                && char.IsUpper(segment[prefix.Length]))
                segment = segment[prefix.Length..];

        bool Ends(string suffix) => segment.EndsWith(suffix, StringComparison.Ordinal);

        // Never designated: kinds/scopes/groups/references and other
        // free-text or classification fields that merely mention an
        // entity.
        if (Ends("Kind") || Ends("Type") || Ends("Scope") || Ends("Group")
            || Ends("Reference") || Ends("AccountNo") || Ends("OnAccount")
            || Ends("BankName") || Ends("MaterialName") || Ends("ConvertedParty")
            || Ends("CustomerAdvance") || Ends("ShowParty"))
            return null;

        // Account: *Account / *AccountLink / *AccountCode store the
        // account code (schedule cells bind AccountCode).
        if (Ends("Account") || Ends("AccountLink") || Ends("AccountCode"))
            return new(CtxKind.Account, CtxValue.Code);

        foreach (var (token, kind) in new[]
        {
            ("Customer", CtxKind.Customer),
            ("Supplier", CtxKind.Supplier),
            ("Party", CtxKind.Party),
            ("Material", CtxKind.Material),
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
                // Only party/material ids are the numeric ledger /
                // material ids the picker returns; employee and
                // warehouse ids are not picker values.
                return kind is CtxKind.Customer or CtxKind.Supplier
                        or CtxKind.Party or CtxKind.Material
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

        // Material code cells/fields named for the item.
        if (Ends("ItemCode"))
            return new(CtxKind.Material, CtxValue.Code);
        return null;
    }
}

/// <summary>
/// Central contextual-search wiring (owner directive 2026-12-09,
/// completed program-wide): BaseWin calls <see cref="AttachWindow"/>
/// on load for EVERY window, and <see cref="AttachGridCell"/> for
/// every schedule cell entering edit. A field/cell the classifier
/// designates (customer/material/account/...) gets the full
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
        "InfoWin", "HelpWin", "PickWin", "PartySearchWin", "SerWin",
        "CoaWin", "DocSearchWin", "ComWin", "StpWiz", "LogWin", "Lang"
    };

    public static void AttachWindow(BaseWin window)
    {
        if (ExcludedWindows.Contains(window.GetType().Name))
            return;
        var fields = new List<FrameworkElement>();
        var seen = new HashSet<FrameworkElement>();
        Collect(window, fields, seen, visual: true);
        Collect(window, fields, seen, visual: false);
        foreach (var field in fields)
        {
            try
            {
                AttachField(window, field);
            }
            catch (Exception ex)
            {
                ShouTech.App.Services.AppHost.Errors.Report(
                    ShouTech.Domain.ErrorCodes.NonFatalInternalFailure, ex,
                    $"{window.GetType().Name}.ContextualSearchAutoWire");
            }
        }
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

    private static void AttachField(BaseWin window, FrameworkElement field)
    {
        if (ContextualSearchRegistry.IsRegistered(field))
            return;
        if (field is TextBox { IsReadOnly: true })
            return;
        if (string.Equals(field.Tag as string, "SerialSearch", StringComparison.Ordinal))
            return;
        var signal = SignalFor(field);
        var ctx = ContextualFieldClassifier.Classify(signal, window.GetType().Name);
        if (ctx is not { } designated)
            return;
        var title = LabelTextFor(field) ?? signal ?? designated.Kind.ToString();
        switch (field)
        {
            case TextBox textBox:
                AttachKind(window, textBox, designated, title,
                    value => textBox.Text = value);
                break;
            case ComboBox combo:
                AttachCombo(window, combo, designated, title);
                break;
        }
    }

    /// <summary>Schedule-cell wiring: the column's binding path
    /// designates the cell (AccountCode, MaterialCode, PartyCode,
    /// Warehouse, ...). The editing text box gets the same
    /// contextual behaviour as a header field; the chosen value is
    /// written into the editor so the grid commit carries it.</summary>
    public static void AttachGridCell(
        BaseWin window, DataGrid grid, DataGridPreparingCellForEditEventArgs e)
    {
        if (ExcludedWindows.Contains(window.GetType().Name))
            return;
        if (e.Column is not DataGridBoundColumn bound
            || bound.Binding is not System.Windows.Data.Binding binding)
            return;
        var ctx = ContextualFieldClassifier.Classify(
            binding.Path?.Path, window.GetType().Name);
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
                ContextualSearchRegistry.MarkEnterOwned(editor);
                AttachKind(window, editor, designated, title,
                    value => editor.Text = value,
                    afterSelect: () => editor.Dispatcher.BeginInvoke(new Action(() =>
                        ShouTech.App.Interaction.DataGridTableBehavior.CommitAndAdvance(
                            grid, item, column)),
                        System.Windows.Threading.DispatcherPriority.Input));
                break;
            }
            case ComboBox combo when !ContextualSearchRegistry.IsRegistered(combo):
                AttachCombo(window, combo, designated, title);
                break;
        }
    }

    private static void AttachCombo(
        BaseWin window, ComboBox combo, CtxField ctx, string title)
    {
        void Apply(string value)
        {
            // Select the matching item from the combo's own list
            // (code first, then name/display); an editable combo
            // with no matching item keeps the chosen text.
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

        if (combo.IsEditable)
        {
            combo.ApplyTemplate();
            if (combo.Template?.FindName("PART_EditableTextBox", combo) is TextBox editor
                && !ContextualSearchRegistry.IsRegistered(editor))
            {
                AttachKind(window, editor, ctx, title, Apply);
                return;
            }
        }
        // Non-editable combo: F9 opens the entity search window and
        // selects the choice; Enter keeps committing the drop-down.
        ContextualSearchRegistry.Register(combo,
            () => OpenPicker(window, ctx, title, combo.Text?.Trim() ?? string.Empty, Apply));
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
            "MaterialCode", "PartyCode", "CustomerCode", "SupplierCode",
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
        Action<string> apply, Action? afterSelect = null)
    {
        var company = ShouTech.App.AppState.CurrentCompanyCode ?? string.Empty;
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
                    a => apply(a.Code),
                    query => ContextSearch.Account(window, query, a => apply(a.Code)), afterSelect: afterSelect);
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
                    party => apply(PartyValue(party, ctx.Value)),
                    query => ContextSearch.Party(window, kind, query,
                        party => apply(PartyValue(party, ctx.Value))), afterSelect: afterSelect);
                break;
            }
            case CtxKind.Material:
                _ = new LookupSuggest<ShouTech.App.Services.MatRepo.MatLookupRec>(
                    target,
                    query => Task.Run<IReadOnlyList<ShouTech.App.Services.MatRepo.MatLookupRec>>(
                        () => ShouTech.App.Services.MatRepo.SearchLookup(query, 8)),
                    m => $"{m.Name}  |  {m.Code}  |  {m.Gtin}",
                    m => apply(MaterialValue(m.Id, m.Code, m.Name, ctx.Value)),
                    query => ContextSearch.Material(window, query,
                        picked => apply(MaterialValue(
                            picked[0].Id, picked[0].Code, picked[0].Name, ctx.Value))), afterSelect: afterSelect);
                break;
            default:
                _ = new LookupSuggest<ShouTech.App.Services.CardStore.LookupRec>(
                    target,
                    query => LookupRecSearchAsync(ctx.Kind, company, query),
                    item => $"{item.Name}  |  {item.Code}",
                    item => apply(ctx.Value == CtxValue.Name ? item.Name : item.Code),
                    query => OpenPicker(window, ctx, title, query, apply), afterSelect: afterSelect);
                break;
        }
    }

    private static bool OpenPicker(
        BaseWin window, CtxField ctx, string title, string query,
        Action<string> apply)
    {
        switch (ctx.Kind)
        {
            case CtxKind.Account:
                return ContextSearch.Account(window, query, a => apply(a.Code));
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
                    party => apply(PartyValue(party, ctx.Value)));
            }
            case CtxKind.Material:
                return ContextSearch.Material(window, query,
                    picked => apply(MaterialValue(
                        picked[0].Id, picked[0].Code, picked[0].Name, ctx.Value)));
            default:
            {
                var company = ShouTech.App.AppState.CurrentCompanyCode ?? string.Empty;
                var items = Task.Run(() => LookupRecsAsync(ctx.Kind, company))
                    .GetAwaiter().GetResult();
                var pick = PickWin.ShowPicker(window, title, items, query);
                if (pick is null)
                    return false;
                apply(ctx.Value == CtxValue.Name ? pick.Name : pick.Code);
                return true;
            }
        }
    }

    private static string PartyDisplay(ShouTech.Domain.Entities.Party party)
        => $"{PartyName(party)}  |  {party.Code}  |  {party.Phone}";

    private static string PartyName(ShouTech.Domain.Entities.Party party)
        => string.Equals(App.CurrentLanguageCode, "ar", StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(party.NameAr)
            ? party.NameAr
            : party.NameEn;

    private static string PartyValue(ShouTech.Domain.Entities.Party party, CtxValue value)
        => value switch
        {
            CtxValue.Name => PartyName(party),
            // *Id fields parse a long: the party ledger id. A party
            // without one yet leaves the field to the search window
            // result the user can still correct, never a code in an
            // id field.
            CtxValue.Id => party.LedgerId > 0
                ? party.LedgerId.ToString(System.Globalization.CultureInfo.InvariantCulture)
                : string.Empty,
            _ => party.Code
        };

    private static string MaterialValue(long id, string code, string name, CtxValue value)
        => value switch
        {
            CtxValue.Name => name,
            CtxValue.Id => id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            _ => code
        };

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
                && DateTime.UtcNow - cache.At < TimeSpan.FromMinutes(1))
                return cache.Rows;
        }
        var rows = ShouTech.App.Services.AccRepo.LoadAll()
            .Where(a => string.Equals(a.PostingMode, "Postable", StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.Status, "Active", StringComparison.OrdinalIgnoreCase))
            .ToList();
        lock (CacheLock)
            _accountCache = (company, DateTime.UtcNow, rows);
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
                && DateTime.UtcNow - cache.At < TimeSpan.FromMinutes(1))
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
            _lookupCache[cacheKey] = (DateTime.UtcNow, rows);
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
