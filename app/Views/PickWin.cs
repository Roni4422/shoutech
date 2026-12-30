using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// Generic code+name picker for header lookup fields whose schedule
/// has no dedicated search window (currencies, sales reps, cost
/// centers, warehouses, tax codes). The caller supplies the rows
/// from the field's real table; typing filters by code or name,
/// double-click or Select returns the choice. Party and account
/// fields keep their dedicated pickers (PartySearchWin / CoaWin).
/// </summary>
public sealed class PickWin : BaseWin
{
    protected override string? ScheduleTintName => "Coral";

    private readonly IReadOnlyList<CardStore.LookupRec> _items;
    private readonly TextBox _txtFilter = new();
    private readonly DataGrid _grid = new();
    private readonly Button _btnSelect = new();
    private readonly Button _btnClose = new();

    /// <summary>The chosen row (set when the dialog is accepted).</summary>
    public CardStore.LookupRec? Selected { get; private set; }

    public PickWin(string title, IReadOnlyList<CardStore.LookupRec> items, string? initialFilter = null)
    {
        _items = items;
        Title = title;
        Width = 560;
        Height = 420;
        MinWidth = 420;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        _txtFilter.Text = initialFilter ?? string.Empty;
        ApplyFilter();
        Loaded += (_, _) => _txtFilter.Focus();
    }

    protected override void ApplyLocalizedText()
    {
        if (_grid.Columns.Count == 2)
        {
            _grid.Columns[0].Header = T("MasterCards.Code");
            _grid.Columns[1].Header = T("MasterCards.Name");
        }
    }

    /// <summary>Shows the picker modally; returns the chosen row or null.</summary>
    public static CardStore.LookupRec? ShowPicker(
        Window owner, string title, IReadOnlyList<CardStore.LookupRec> items, string? initialFilter = null)
    {
        var picker = new PickWin(title, items, initialFilter) { Owner = owner };
        return picker.ShowDialog() == true ? picker.Selected : null;
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        F2Ui.StyleButton(_btnSelect, "MasterCards.Select");
        F2Ui.StyleButton(_btnClose, "Common.Close");
        _btnSelect.Click += (_, _) => AcceptSelection();
        _btnClose.Click += (_, _) => { DialogResult = false; Close(); };
        bar.Children.Add(_btnSelect);
        bar.Children.Add(_btnClose);
        var barBorder = new Border
        {
            Child = bar,
            Padding = new Thickness(4),
            Margin = new Thickness(0, 8, 0, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        barBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(barBorder, Dock.Bottom);
        root.Children.Add(barBorder);

        var filterForm = CreateFormGrid(1);
        AddFormField(filterForm, 0, 0, "MasterCards.Search", _txtFilter);
        filterForm.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(filterForm, Dock.Top);
        root.Children.Add(filterForm);
        _txtFilter.TextChanged += (_, _) => ApplyFilter();
        _txtFilter.PreviewKeyDown += (_, e) =>
        {
            // Enter accepts the highlighted row; arrows move it
            // without leaving the search box.
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                AcceptSelection();
            }
            else if (e.Key is Key.Down or Key.Up)
            {
                e.Handled = true;
                MoveSelection(e.Key == Key.Down ? 1 : -1);
            }
        };

        F2Ui.ConfigureGrid(_grid);
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = T("MasterCards.Code"),
            Binding = new System.Windows.Data.Binding(nameof(CardStore.LookupRec.Code)),
            Width = new DataGridLength(140)
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = T("MasterCards.Name"),
            Binding = new System.Windows.Data.Binding(nameof(CardStore.LookupRec.Name)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        _grid.IsReadOnly = true;
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.SelectionUnit = DataGridSelectionUnit.FullRow;
        _grid.MouseDoubleClick += (_, _) => AcceptSelection();
        _grid.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                AcceptSelection();
            }
        };
        root.Children.Add(_grid);

        Content = root;
    }

    private void ApplyFilter()
    {
        var filter = _txtFilter.Text.Trim();
        var previous = _grid.SelectedItem as CardStore.LookupRec;
        var ranked = LookupSearch.Rank(
            _items,
            filter,
            item => $"{item.Name} {item.SearchText}",
            item => item.Code);
        _grid.ItemsSource = ranked;
        // Keep the highlighted row stable across keystrokes instead
        // of losing the selection on every character.
        _grid.SelectedItem = previous is not null && ranked.Contains(previous)
            ? previous
            : ranked.Count > 0 ? ranked[0] : null;
        if (_grid.SelectedItem is not null)
            _grid.ScrollIntoView(_grid.SelectedItem);
    }

    private void MoveSelection(int delta)
    {
        if (_grid.Items.Count == 0)
            return;
        var index = _grid.SelectedIndex;
        index = index < 0 ? 0 : Math.Clamp(index + delta, 0, _grid.Items.Count - 1);
        _grid.SelectedIndex = index;
        _grid.ScrollIntoView(_grid.Items[index]);
    }

    private void AcceptSelection()
    {
        if (_grid.SelectedItem is not CardStore.LookupRec pick)
            return;
        Selected = pick;
        DialogResult = true;
        Close();
    }
}
