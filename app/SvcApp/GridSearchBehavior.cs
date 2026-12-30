using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShouTech.App.Interaction;
using ShouTech.App.Localization;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Adds one consistent Ctrl+F table search to every grid using GridEngine.
/// Microsoft-pattern phase (2026-12-09, Excel Find/Filter + Business
/// Central list search, owner priority field/table search): partial/
/// contains matching over code/barcode/name and every visible bound
/// column, optional single-column search, filter-rows or find-only
/// mode, Enter/F3 next and Shift+Enter/Shift+F3 previous, matching
/// cell highlight, and per-company/per-user persisted column+mode.
/// Any filter already owned by the window is preserved.
/// </summary>
internal sealed class GridSearchBehavior
{
    private static readonly ConditionalWeakTable<DataGrid, GridSearchBehavior> Instances = new();

    private readonly DataGrid _grid;
    private readonly TextBox _queryBox;
    private readonly ComboBox _columnBox;
    private readonly CheckBox _filterCheck;
    private readonly TextBlock _countText;
    private string? _scope;
    private readonly Predicate<object> _filterDelegate;
    private readonly List<object> _matches = new();
    private readonly List<DataGridCell> _highlighted = new();
    private DataGridRow? _highlightedRow;
    private int _matchIndex = -1;
    private bool _highlightQueued;
    private readonly Popup _popup;
    private readonly DispatcherTimer _debounce;
    private ICollectionView? _view;
    private Predicate<object>? _previousFilter;
    private string _query = string.Empty;
    private bool _findOnly;

    private GridSearchBehavior(DataGrid grid, string? scope)
    {
        _grid = grid;
        _scope = scope;
        _filterDelegate = FilterItem;

        _queryBox = new TextBox
        {
            MinWidth = 260,
            Height = 30,
            VerticalContentAlignment = VerticalAlignment.Center,
            FlowDirection = grid.FlowDirection,
            ToolTip = Loc.Get("MasterCards.Search", "Search")
        };
        AutomationProperties.SetName(_queryBox, Loc.Get("MasterCards.Search", "Search"));
        _queryBox.SetResourceReference(Control.BackgroundProperty, "AccentLight");
        _queryBox.SetResourceReference(Control.ForegroundProperty, "TextPrimary");
        _queryBox.TextChanged += OnQueryChanged;
        _queryBox.PreviewKeyDown += OnQueryKeyDown;

        _countText = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 2, 0)
        };
        _countText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");

        _columnBox = new ComboBox { MinWidth = 150, Margin = new Thickness(0, 6, 8, 0) };
        AutomationProperties.SetName(_columnBox, Loc.Get("GridSearch.AllColumns", "All columns"));
        _columnBox.SelectionChanged += (_, _) =>
        {
            SavePreferences();
            ApplyFilter();
        };
        _filterCheck = new CheckBox
        {
            Content = Loc.Get("GridSearch.Filter", "Filter rows"),
            IsChecked = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 6, 8, 0)
        };
        AutomationProperties.SetName(_filterCheck, Loc.Get("GridSearch.Filter", "Filter rows"));
        _filterCheck.Checked += (_, _) => { SavePreferences(); ApplyFilter(); };
        _filterCheck.Unchecked += (_, _) => { SavePreferences(); ApplyFilter(); };
        var previousButton = new Button
        {
            Content = Loc.Get("GridSearch.Previous", "Previous match"),
            Margin = new Thickness(0, 6, 6, 0),
            Padding = new Thickness(8, 2, 8, 2)
        };
        var nextButton = new Button
        {
            Content = Loc.Get("GridSearch.Next", "Next match"),
            Margin = new Thickness(0, 6, 0, 0),
            Padding = new Thickness(8, 2, 8, 2)
        };
        AutomationProperties.SetName(previousButton, previousButton.Content.ToString());
        AutomationProperties.SetName(nextButton, nextButton.Content.ToString());
        previousButton.Click += (_, _) => Navigate(-1);
        nextButton.Click += (_, _) => Navigate(1);

        var topRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_countText, Dock.Right);
        topRow.Children.Add(_countText);
        topRow.Children.Add(_queryBox);
        var optionsRow = new WrapPanel { Orientation = Orientation.Horizontal };
        optionsRow.Children.Add(_columnBox);
        optionsRow.Children.Add(_filterCheck);
        optionsRow.Children.Add(previousButton);
        optionsRow.Children.Add(nextButton);
        var panel = new StackPanel { Margin = new Thickness(8, 6, 8, 6) };
        panel.Children.Add(topRow);
        panel.Children.Add(optionsRow);

        var border = new Border
        {
            Child = panel,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Padding = new Thickness(2),
            FlowDirection = grid.FlowDirection
        };
        border.SetResourceReference(Border.BackgroundProperty, "AccentLight");
        border.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        _popup = new Popup
        {
            Child = border,
            PlacementTarget = grid,
            Placement = PlacementMode.Top,
            HorizontalOffset = 8,
            VerticalOffset = -4,
            StaysOpen = false,
            AllowsTransparency = true,
            FlowDirection = grid.FlowDirection
        };

        _debounce = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        _debounce.Tick += OnDebounceTick;

        LoadPreferences();
        _grid.PreviewKeyDown += OnGridPreviewKeyDown;
        _grid.LoadingRow += (_, _) => HighlightMatches();
        _grid.UnloadingRow += (_, args) =>
        {
            // Virtualization recycles row containers: a highlight
            // brush left on a recycled cell would paint the wrong
            // row (selection color appearing to jump).
            foreach (var cell in FindCells(args.Row))
            {
                cell.ClearValue(Control.BackgroundProperty);
                _highlighted.Remove(cell);
            }
        };
        _grid.Unloaded += OnGridUnloaded;
        DependencyPropertyDescriptor
            .FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))
            ?.AddValueChanged(_grid, OnItemsSourceChanged);
        BindView();
    }

    public static void Attach(DataGrid grid, string? scope = null)
    {
        ArgumentNullException.ThrowIfNull(grid);
        var behavior = Instances.GetValue(grid, value => new GridSearchBehavior(value, scope));
        // The central style attaches search before the owning window
        // supplies its preference scope; adopt the scope when it
        // arrives instead of losing persisted column/mode.
        if (!string.IsNullOrWhiteSpace(scope) &&
            !string.Equals(behavior._scope, scope, StringComparison.Ordinal))
        {
            behavior._scope = scope;
            behavior.LoadPreferences();
        }
    }

    public static void OpenSearch(DataGrid grid)
    {
        Attach(grid);
        if (Instances.TryGetValue(grid, out var behavior))
            behavior.OpenPopup();
    }

    /// <summary>Search-field Enter contract (all-menus audit
    /// 2026-12-16): a window search box hands its text here on
    /// Enter; the first match is selected, scrolled into view and
    /// row-colored. Returns false when nothing matches, so the
    /// caller can open its search window instead.</summary>
    public static bool SearchAndSelect(DataGrid grid, string query)
    {
        Attach(grid);
        if (!Instances.TryGetValue(grid, out var behavior))
            return false;
        behavior._query = (query ?? string.Empty).Trim();
        behavior._queryBox.Text = behavior._query;
        behavior._matchIndex = -1;
        behavior.ApplyFilter();
        if (behavior._matches.Count == 0)
            return false;
        behavior.Navigate(1);
        return true;
    }

    /// <summary>Visible search field above a grid header (Man
    /// 2026-12-26, invoice table): find-only search of the data
    /// in the table — first Enter selects the first matching
    /// row, Enter again with the same text the next, wrapping.
    /// Rows are never filtered away, so an entry grid's totals
    /// and saving always see every line. Returns false when no
    /// row matches.</summary>
    public static bool FindInGrid(DataGrid grid, string query, bool next = false)
    {
        Attach(grid);
        if (!Instances.TryGetValue(grid, out var behavior))
            return false;
        var text = (query ?? string.Empty).Trim();
        if (text.Length == 0)
            return false;
        behavior._findOnly = true;
        if (next && string.Equals(text, behavior._query, StringComparison.Ordinal)
            && behavior._matches.Count > 0)
        {
            behavior.Navigate(1);
            return true;
        }
        behavior._query = text;
        behavior._queryBox.Text = text;
        behavior._matchIndex = -1;
        behavior.ApplyFilter();
        if (behavior._matches.Count == 0)
            return false;
        behavior.Navigate(1);
        return true;
    }

    /// <summary>Clears a grid search completely: query, match
    /// highlight and any row filter, restoring every row.</summary>
    public static void ClearSearch(DataGrid grid)
    {
        if (!Instances.TryGetValue(grid, out var behavior))
            return;
        behavior._debounce.Stop();
        behavior._findOnly = false;
        behavior._queryBox.Clear();
        behavior._query = string.Empty;
        behavior._matchIndex = -1;
        behavior.ApplyFilter();
    }

    private void OpenPopup()
    {
        _findOnly = false;
        BindView();
        RefreshColumns();
        // Language/direction may have changed since construction.
        _popup.FlowDirection = _grid.FlowDirection;
        _queryBox.FlowDirection = _grid.FlowDirection;
        if (_popup.Child is FrameworkElement child)
            child.FlowDirection = _grid.FlowDirection;
        _popup.IsOpen = true;
        _queryBox.Focus();
        _queryBox.SelectAll();
        UpdateCount();
    }

    private string SelectedColumnPath =>
        (_columnBox.SelectedItem as ComboBoxItem)?.Tag as string ?? string.Empty;

    private void RefreshColumns()
    {
        var selected = SelectedColumnPath;
        if (string.IsNullOrEmpty(selected) && !string.IsNullOrWhiteSpace(_scope))
            selected = WinPref.LoadValue(_scope, "GridSearch.Column") ?? string.Empty;
        _columnBox.Items.Clear();
        _columnBox.Items.Add(new ComboBoxItem
        {
            Content = Loc.Get("GridSearch.AllColumns", "All columns"),
            Tag = string.Empty
        });
        foreach (var column in _grid.Columns.Where(c => c.Visibility == Visibility.Visible))
        {
            var path = ColumnPath(column);
            if (string.IsNullOrWhiteSpace(path))
                continue;
            var header = column.Header?.ToString();
            _columnBox.Items.Add(new ComboBoxItem
            {
                Content = string.IsNullOrWhiteSpace(header) ? path : header,
                Tag = path
            });
        }
        _columnBox.SelectedItem = _columnBox.Items.OfType<ComboBoxItem>()
            .FirstOrDefault(item => string.Equals(item.Tag as string, selected, StringComparison.Ordinal))
            ?? _columnBox.Items[0];
    }

    private void LoadPreferences()
    {
        if (string.IsNullOrWhiteSpace(_scope))
            return;
        var filter = WinPref.LoadValue(_scope, "GridSearch.Filter");
        if (bool.TryParse(filter, out var filterRows))
            _filterCheck.IsChecked = filterRows;
    }

    private void SavePreferences()
    {
        if (string.IsNullOrWhiteSpace(_scope) || !_grid.IsLoaded)
            return;
        WinPref.SaveValue(_scope, "GridSearch.Column", SelectedColumnPath);
        WinPref.SaveValue(_scope, "GridSearch.Filter",
            (_filterCheck.IsChecked == true).ToString());
    }

    private void OnGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            e.Handled = true;
            OpenPopup();
            return;
        }
        if (e.Key == Key.F3)
        {
            e.Handled = true;
            if (string.IsNullOrWhiteSpace(_query))
                OpenPopup();
            else
                Navigate((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
        }
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        _query = _queryBox.Text.Trim();
        _matchIndex = -1;
        _debounce.Stop();
        _debounce.Start();
    }

    private void OnQueryKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            ClearAndClose();
        }
        else if (e.Key == Key.Enter || e.Key == Key.F3)
        {
            e.Handled = true;
            _debounce.Stop();
            ApplyFilter();
            Navigate((Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1);
        }
    }

    private void OnDebounceTick(object? sender, EventArgs e)
    {
        _debounce.Stop();
        ApplyFilter();
    }

    private void OnItemsSourceChanged(object? sender, EventArgs e)
    {
        BindView();
        if (!string.IsNullOrWhiteSpace(_query))
            ApplyFilter();
    }

    private void BindView()
    {
        var next = _grid.ItemsSource is null
            ? null
            : CollectionViewSource.GetDefaultView(_grid.ItemsSource);

        if (ReferenceEquals(next, _view))
            return;

        // Restore the window's filter only while ours is still
        // installed; if the window replaced it after attach, its
        // newer filter must not be overwritten with the stale one.
        if (_view?.CanFilter == true && ReferenceEquals(_view.Filter, _filterDelegate))
            _view.Filter = _previousFilter;

        _view = next;
        _previousFilter = _view?.Filter;
        if (_view?.CanFilter == true)
            _view.Filter = _filterDelegate;
    }

    private bool FilterItem(object item)
    {
        if (_previousFilter is not null && !_previousFilter(item))
            return false;
        if (_findOnly || string.IsNullOrWhiteSpace(_query) || _filterCheck.IsChecked != true)
            return true;

        var searchable = GetSearchText(item);
        return LookupSearch.MatchScore(searchable, _query) > 0;
    }

    /// <summary>The binding path a column displays, whatever its
    /// column type: bound, combo, or template (via the standard
    /// ClipboardContentBinding / SortMemberPath hooks).</summary>
    internal static string? ColumnPath(DataGridColumn column)
    {
        if (column.ClipboardContentBinding is Binding clipboard &&
            !string.IsNullOrWhiteSpace(clipboard.Path?.Path))
            return clipboard.Path.Path;
        return column switch
        {
            DataGridBoundColumn bound when bound.Binding is Binding binding
                => binding.Path?.Path,
            _ => string.IsNullOrWhiteSpace(column.SortMemberPath)
                ? null
                : column.SortMemberPath
        };
    }

    private string GetSearchText(object item)
    {
        var values = new List<string>();
        var selectedPath = SelectedColumnPath;
        var visible = _grid.Columns
            .Where(column => column.Visibility == Visibility.Visible)
            .ToList();
        var paths = visible
            .Select(ColumnPath)
            .Where(path => !string.IsNullOrWhiteSpace(path) &&
                (string.IsNullOrEmpty(selectedPath) ||
                 string.Equals(path, selectedPath, StringComparison.Ordinal)))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        // A visible column with no binding path (template item /
        // account cells in warehouse windows) must not make its data
        // unsearchable just because sibling columns are bound.
        var hasUnboundColumn = string.IsNullOrEmpty(selectedPath) &&
            visible.Any(column => string.IsNullOrWhiteSpace(ColumnPath(column)));

        foreach (var path in paths)
        {
            var value = ReadPath(item, path!);
            if (value is not null)
                values.Add(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        }

        if (paths.Length == 0 || hasUnboundColumn)
        {
            if (item is IDictionary dictionary)
            {
                foreach (var value in dictionary.Values)
                    if (value is not null)
                        values.Add(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            }
            foreach (PropertyDescriptor property in TypeDescriptor.GetProperties(item))
            {
                if (!IsSearchableType(property.PropertyType))
                    continue;
                try
                {
                    var value = property.GetValue(item);
                    if (value is not null)
                        values.Add(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
                }
                catch (Exception ex)
                {
                    // One inaccessible display property must not break
                    // grid search, but the failure is catalog-reported.
                    AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex,
                        "GridSearchBehavior.GetSearchText");
                }
            }
        }

        return string.Join(" ", values);
    }

    private static object? ReadPath(object item, string path)
    {
        object? current = item;
        foreach (var segment in GridBindingPath.Parse(path))
        {
            // Report grids bind dictionary rows as "[Key]";
            // GridBindingPath.Parse marks those indexer segments.
            if (current is null)
                return null;
            if (segment.IsIndexer)
            {
                if (current is IDictionary<string, object?> dictionary)
                {
                    if (!dictionary.TryGetValue(segment.Name, out current))
                        return null;
                    continue;
                }
                if (current is IDictionary generic)
                {
                    if (!generic.Contains(segment.Name))
                        return null;
                    current = generic[segment.Name];
                    continue;
                }
                // Indexer over a wrapper property was already consumed
                // as its own segment; a bare indexer on a plain object
                // has no readable target.
                return null;
            }
            if (current is IDictionary<string, object?> map)
            {
                if (!map.TryGetValue(segment.Name, out current))
                    return null;
                continue;
            }
            if (current is IDictionary plain)
            {
                if (!plain.Contains(segment.Name))
                    return null;
                current = plain[segment.Name];
                continue;
            }
            var descriptor = TypeDescriptor.GetProperties(current).Find(segment.Name, ignoreCase: true);
            if (descriptor is not null)
            {
                current = descriptor.GetValue(current);
                continue;
            }

            var property = current.GetType().GetProperty(
                segment.Name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.IgnoreCase);
            if (property is null || property.GetIndexParameters().Length > 0)
                return null;
            current = property.GetValue(current);
        }

        return current;
    }

    private static bool IsSearchableType(Type type)
    {
        var valueType = Nullable.GetUnderlyingType(type) ?? type;
        return valueType.IsPrimitive
            || valueType.IsEnum
            || valueType == typeof(string)
            || valueType == typeof(decimal)
            || valueType == typeof(DateTime)
            || valueType == typeof(DateOnly)
            || valueType == typeof(TimeOnly)
            || valueType == typeof(Guid);
    }

    private void ApplyFilter()
    {
        if (_view is null)
            BindView();
        if (_view?.CanFilter == true)
            _view.Refresh();
        _matches.Clear();
        if (!string.IsNullOrWhiteSpace(_query) && _view != null)
        {
            foreach (var item in _view)
            {
                if (LookupSearch.MatchScore(GetSearchText(item), _query) > 0)
                    _matches.Add(item);
            }
        }
        if (_matchIndex >= _matches.Count)
            _matchIndex = _matches.Count - 1;
        UpdateCount();
        HighlightMatches();
    }

    private void Navigate(int delta)
    {
        if (string.IsNullOrWhiteSpace(_query))
            return;
        if (_matches.Count == 0)
            ApplyFilter();
        if (_matches.Count == 0)
            return;
        _matchIndex = _matchIndex < 0
            ? (delta < 0 ? _matches.Count - 1 : 0)
            : (_matchIndex + delta + _matches.Count) % _matches.Count;
        var item = _matches[_matchIndex];
        // SelectionUnit.Cell grids throw on SelectedItem; select
        // the cell instead (Analysis SYS-0002 cascade).
        DataGridTableBehavior.SelectItem(_grid, item);
        _grid.ScrollIntoView(item);
        // Row color must survive focus staying in the search box:
        // paint the matched row explicitly (the selected-row style
        // trigger alone reads as inactive gray without grid focus).
        _highlightedRow?.ClearValue(Control.BackgroundProperty);
        _highlightedRow = _grid.ItemContainerGenerator
            .ContainerFromItem(item) as DataGridRow;
        _highlightedRow?.SetResourceReference(
            Control.BackgroundProperty, "TableSelectedBrush");
        var column = _grid.Columns.FirstOrDefault(c => c.Visibility == Visibility.Visible);
        if (column != null)
            _grid.CurrentCell = new DataGridCellInfo(item, column);
        UpdateCount();
        HighlightMatches();
    }

    private void HighlightMatches()
    {
        foreach (var cell in _highlighted)
            cell.ClearValue(Control.BackgroundProperty);
        _highlighted.Clear();
        if (string.IsNullOrWhiteSpace(_query))
        {
            _highlightedRow?.ClearValue(Control.BackgroundProperty);
            _highlightedRow = null;
        }
        if (string.IsNullOrWhiteSpace(_query) || _highlightQueued)
            return;
        _highlightQueued = true;
        _grid.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            _highlightQueued = false;
            // Re-acquire the matched row after layout/virtualization:
            // ScrollIntoView may not have realized it in Navigate, and
            // a recycled container must not keep the match color.
            if (_matchIndex >= 0 && _matchIndex < _matches.Count)
            {
                var matchedRow = _grid.ItemContainerGenerator
                    .ContainerFromItem(_matches[_matchIndex]) as DataGridRow;
                if (!ReferenceEquals(matchedRow, _highlightedRow))
                {
                    _highlightedRow?.ClearValue(Control.BackgroundProperty);
                    _highlightedRow = matchedRow;
                }
                _highlightedRow?.SetResourceReference(
                    Control.BackgroundProperty, "TableSelectedBrush");
            }
            foreach (var item in _grid.Items)
            {
                if (_grid.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row)
                    continue;
                foreach (var cell in FindCells(row))
                {
                    var path = ColumnPath(cell.Column);
                    if (string.IsNullOrWhiteSpace(path))
                        continue;
                    if (!string.IsNullOrEmpty(SelectedColumnPath) &&
                        !string.Equals(path, SelectedColumnPath, StringComparison.Ordinal))
                        continue;
                    var value = ReadPath(item, path);
                    var text = Convert.ToString(value,
                        System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty;
                    if (LookupSearch.MatchScore(text, _query) > 0)
                    {
                        cell.SetResourceReference(Control.BackgroundProperty, "SurfaceSelectedBrush");
                        _highlighted.Add(cell);
                    }
                }
            }
        }));
    }

    private static IEnumerable<DataGridCell> FindCells(DependencyObject root)
    {
        var pending = new Stack<DependencyObject>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            if (current is DataGridCell cell)
                yield return cell;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++)
                pending.Push(VisualTreeHelper.GetChild(current, i));
        }
    }

    private void UpdateCount()
    {
        var visible = _view?.Cast<object>().Count() ?? 0;
        var total = _grid.ItemsSource is ICollection collection ? collection.Count : _grid.Items.Count;
        _countText.Text = _matches.Count > 0 && _matchIndex >= 0
            ? $"{_matchIndex + 1} / {_matches.Count} · {visible} / {total}"
            : $"{visible} / {total}";
    }

    private void ClearAndClose()
    {
        _debounce.Stop();
        _queryBox.Clear();
        _query = string.Empty;
        _matchIndex = -1;
        ApplyFilter();
        _popup.IsOpen = false;
        _grid.Focus();
    }

    private void OnGridUnloaded(object sender, RoutedEventArgs e)
    {
        _debounce.Stop();
        _popup.IsOpen = false;
    }

}
