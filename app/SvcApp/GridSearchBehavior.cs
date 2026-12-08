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
using ShouTech.App.Localization;
using ShouTech.Domain;

namespace ShouTech.App.Services;

/// <summary>
/// Adds one consistent Ctrl+F table search to every grid using GridEngine.
/// The search is applied to visible bound columns and preserves any filter
/// already owned by the window.
/// </summary>
internal sealed class GridSearchBehavior
{
    private static readonly ConditionalWeakTable<DataGrid, GridSearchBehavior> Instances = new();

    private readonly DataGrid _grid;
    private readonly TextBox _queryBox;
    private readonly TextBlock _countText;
    private readonly Popup _popup;
    private readonly DispatcherTimer _debounce;
    private ICollectionView? _view;
    private Predicate<object>? _previousFilter;
    private string _query = string.Empty;

    private GridSearchBehavior(DataGrid grid)
    {
        _grid = grid;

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

        var panel = new DockPanel { LastChildFill = true, Margin = new Thickness(8, 6, 8, 6) };
        DockPanel.SetDock(_countText, Dock.Right);
        panel.Children.Add(_countText);
        panel.Children.Add(_queryBox);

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

        _grid.PreviewKeyDown += OnGridPreviewKeyDown;
        _grid.Unloaded += OnGridUnloaded;
        DependencyPropertyDescriptor
            .FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid))
            ?.AddValueChanged(_grid, OnItemsSourceChanged);
        BindView();
    }

    public static void Attach(DataGrid grid)
    {
        ArgumentNullException.ThrowIfNull(grid);
        _ = Instances.GetValue(grid, static value => new GridSearchBehavior(value));
    }

    private void OnGridPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.F || (Keyboard.Modifiers & ModifierKeys.Control) != ModifierKeys.Control)
            return;

        e.Handled = true;
        if (!_popup.IsOpen)
            BindView();
        _popup.IsOpen = true;
        _queryBox.Focus();
        _queryBox.SelectAll();
        UpdateCount();
    }

    private void OnQueryChanged(object sender, TextChangedEventArgs e)
    {
        _query = _queryBox.Text.Trim();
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
        else if (e.Key == Key.Enter)
        {
            e.Handled = true;
            _debounce.Stop();
            ApplyFilter();
            _popup.IsOpen = false;
            _grid.Focus();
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

        if (_view?.CanFilter == true)
            _view.Filter = _previousFilter;

        _view = next;
        _previousFilter = _view?.Filter;
        if (_view?.CanFilter == true)
            _view.Filter = FilterItem;
    }

    private bool FilterItem(object item)
    {
        if (_previousFilter is not null && !_previousFilter(item))
            return false;
        if (string.IsNullOrWhiteSpace(_query))
            return true;

        var searchable = GetSearchText(item);
        return LookupSearch.MatchScore(searchable, _query) > 0;
    }

    private string GetSearchText(object item)
    {
        var values = new List<string>();
        var paths = _grid.Columns
            .Where(column => column.Visibility == Visibility.Visible)
            .OfType<DataGridBoundColumn>()
            .Select(column => (column.Binding as Binding)?.Path?.Path)
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (paths.Length > 0)
        {
            foreach (var path in paths)
            {
                var value = ReadPath(item, path!);
                if (value is not null)
                    values.Add(Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
            }
        }
        else
        {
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
        foreach (var segment in path.Split('.'))
        {
            if (current is null)
                return null;
            var descriptor = TypeDescriptor.GetProperties(current).Find(segment, ignoreCase: true);
            if (descriptor is not null)
            {
                current = descriptor.GetValue(current);
                continue;
            }

            var property = current.GetType().GetProperty(
                segment,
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
        UpdateCount();
    }

    private void UpdateCount()
    {
        var visible = _view?.Cast<object>().Count() ?? 0;
        var total = _grid.ItemsSource is ICollection collection ? collection.Count : _grid.Items.Count;
        _countText.Text = $"{visible} / {total}";
    }

    private void ClearAndClose()
    {
        _debounce.Stop();
        _queryBox.Clear();
        _query = string.Empty;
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
