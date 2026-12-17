using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Party picker (ribbon chunk B): searches parties by code, name or phone with
/// an optional kind filter. Double-click (or Select) returns the choice through
/// <see cref="SelectedPartyCode"/> / <see cref="SelectedPartyKind"/> with
/// DialogResult = true.
/// </summary>
public sealed class PartySearchWin : BaseWin
{
    protected override string? ScheduleTintName => "Mauve";
    private readonly TextBox _txtQuery = new();
    private readonly ComboBox _cbKind = new();
    private readonly DispatcherTimer _searchTimer = new(DispatcherPriority.Background);
    private int _searchVersion;
    private readonly DataGrid _grid = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _searchButton = new();
    private readonly Button _selectButton = new();
    private readonly Button _closeButton = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();
    private readonly List<PartyRow> _results = new();

    /// <summary>Code of the chosen party (set when the dialog is accepted).</summary>
    public string? SelectedPartyCode { get; private set; }

    /// <summary>Kind ("C"/"S") of the chosen party.</summary>
    public string? SelectedPartyKind { get; private set; }

    public Party? SelectedParty { get; private set; }

    /// <summary>Optional kind pre-filter: "C", "S", or null for both.</summary>
    public string? KindFilter { get; set; }

    /// <summary>Text typed in the requesting customer/supplier field;
    /// the search window opens already sensing that field's column
    /// (party code/name) and query.</summary>
    public string? InitialQuery { get; set; }

    /// <summary>Contextual party search: opens knowing the requesting
    /// field's kind and typed text; returns the chosen party.</summary>
    public static Party? ShowPicker(Window owner, string? kindFilter, string? initialQuery)
    {
        var picker = new PartySearchWin
        {
            Owner = owner,
            KindFilter = kindFilter,
            InitialQuery = initialQuery
        };
        return picker.ShowDialog() == true ? picker.SelectedParty : null;
    }

    public PartySearchWin()
    {
        Width = 1020;
        Height = 480;
        MinWidth = 680;
        MinHeight = 380;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        BuildUi();
        _searchTimer.Interval = TimeSpan.FromMilliseconds(275);
        _searchTimer.Tick += async (_, _) =>
        {
            _searchTimer.Stop();
            await SearchAsync();
        };
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        var hasPartyViewPermission = KindFilter switch
        {
            PartyKinds.Supplier => AppHost.Permissions.Has(PermCat.Purchasing.OrderView)
                || AppHost.Permissions.Has(PermCat.Purchasing.OrderCreate),
            PartyKinds.Customer => AppHost.Permissions.Has(PermCat.Customers.View),
            _ => AppHost.Permissions.Has(PermCat.Customers.View)
                 || AppHost.Permissions.Has(PermCat.Purchasing.OrderView)
        };
        if (!hasPartyViewPermission)
        {
            MessageBox.Show(this, T("MasterCards.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        _cbKind.SelectedIndex = KindFilter == PartyKinds.Supplier ? 2 : KindFilter == PartyKinds.Customer ? 1 : 0;
        if (!string.IsNullOrWhiteSpace(InitialQuery))
            _txtQuery.Text = InitialQuery.Trim();
        _txtQuery.Focus();
        _txtQuery.SelectAll();
        await SearchAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };

        var statusBorder = new Border
        {
            Child = _statusBar,
            Padding = new Thickness(2, 5, 2, 0),
            BorderThickness = new Thickness(0, 1, 0, 0)
        };
        statusBorder.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(statusBorder, Dock.Bottom);
        root.Children.Add(statusBorder);

        var bar = new StackPanel { Orientation = Orientation.Horizontal };
        FlowAlign.End(bar);
        StyleButton(_selectButton, "MasterCards.Select");
        StyleButton(_closeButton, "Common.Close");
        _selectButton.Click += (_, _) => AcceptSelection();
        _closeButton.Click += (_, _) => { DialogResult = false; Close(); };
        bar.Children.Add(_selectButton);
        bar.Children.Add(_closeButton);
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

        var searchForm = CreateFormGrid(2);
        AddFormField(searchForm, 0, 0, "MasterCards.Search", _txtQuery);
        AddFormField(searchForm, 0, 1, "MasterCards.Kind", _cbKind);
        StyleButton(_searchButton, "MasterCards.Search");
        _searchButton.Margin = new Thickness(8, 0, 0, 0);
        _searchButton.VerticalAlignment = VerticalAlignment.Top;
        _searchButton.Click += async (_, _) => await SearchAsync();
        var searchPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(_searchButton, Dock.Right);
        searchPanel.Children.Add(_searchButton);
        searchPanel.Children.Add(searchForm);
        _txtQuery.TextChanged += (_, _) =>
        {
            if (!IsLoaded)
                return;
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        _cbKind.SelectionChanged += (_, _) =>
        {
            if (!IsLoaded)
                return;
            _searchTimer.Stop();
            _searchTimer.Start();
        };
        _txtQuery.PreviewKeyDown += async (_, args) =>
        {
            if (args.Key is System.Windows.Input.Key.Enter or System.Windows.Input.Key.Return)
            {
                args.Handled = true;
                _searchTimer.Stop();
                await SearchAsync();
            }
        };
        DockPanel.SetDock(searchPanel, Dock.Top);
        root.Children.Add(searchPanel);

        ConfigureGrid(_grid);
        _grid.Columns.Add(TextCol("MasterCards.Kind", nameof(Party.Kind), 70, center: true));
        _grid.Columns.Add(TextCol("CustCard.Code", nameof(Party.Code), 120));
        _grid.Columns.Add(TextCol("MasterCards.Name", nameof(Party.NameEn), 240));
        _grid.Columns.Add(TextCol("CustCard.Phone", nameof(Party.Phone), 130));
        // Balance + points + price tier beside the customer
        // (owner POS video, 2026-12-17): partial-name search shows
        // what the customer owes, their loyalty points and their
        // price level before choosing.
        _grid.Columns.Add(TextCol("CustCard.Balance", nameof(PartyRow.Balance), 110));
        _grid.Columns.Add(TextCol("POS.Points", nameof(PartyRow.Points), 90));
        _grid.Columns.Add(TextCol("CustCard.PriceTier", nameof(Party.PriceTier), 100));
        _grid.Columns.Add(TextCol("MasterCards.Active", nameof(Party.IsActive), 80, center: true));
        _grid.MouseDoubleClick += (_, _) => AcceptSelection();
        AttachEnterAction(_grid, AcceptSelection);
        root.Children.Add(_grid);

        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("MasterCards.PartySearchTitle");
        var selected = _cbKind.SelectedIndex;
        _cbKind.Items.Clear();
        _cbKind.Items.Add(T("MasterCards.All"));
        _cbKind.Items.Add(T("CustCard.Customer"));
        _cbKind.Items.Add(T("CustCard.Supplier"));
        _cbKind.SelectedIndex = selected < 0 ? 0 : selected;
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        foreach (var b in new[] { _searchButton, _selectButton, _closeButton })
            if (b.Tag is string key)
                b.Content = T(key);
        _statusBar.Text = $"{_results.Count}";
    }

    private string? SelectedKind() => _cbKind.SelectedIndex switch
    {
        1 => PartyKinds.Customer,
        2 => PartyKinds.Supplier,
        _ => null
    };

    /// <summary>Search row: the party plus its live ledger
    /// balance and loyalty points, loaded in bulk (one grouped
    /// query + one loyalty list) for the whole result set.</summary>
    private sealed class PartyRow
    {
        public required Party Party { get; init; }
        public decimal Balance { get; init; }
        public decimal Points { get; init; }
        public string Kind => Party.Kind;
        public string Code => Party.Code;
        public string NameEn => Party.NameEn;
        public string? Phone => Party.Phone;
        public string? PriceTier => Party.PriceTier;
        public bool IsActive => Party.IsActive;
    }

    private async Task SearchAsync()
    {
        var version = ++_searchVersion;
        try
        {
            var service = AppHost.MasterCards;
            if (service is null)
            {
                _statusBar.Text = T("MasterCards.ServiceUnavailable");
                return;
            }
            var rows = await service.SearchPartiesAsync(CurrentCompanyCode, SelectedKind(), _txtQuery.Text.Trim());
            if (version != _searchVersion)
                return;
            Dictionary<(string Kind, long LedgerId), decimal> balances;
            try { balances = PrintSetSvc.PartyBalanceMap(); }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PartySearchWin.BalanceMap");
                balances = new Dictionary<(string, long), decimal>();
            }
            var points = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (AppHost.Definitions is not null)
                    foreach (var account in await AppHost.Definitions.ListLoyaltyAccountsAsync(CurrentCompanyCode))
                        points[account.PartyCode] = account.PointsBalance;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PartySearchWin.Points");
            }
            if (version != _searchVersion)
                return;
            _results.Clear();
            _results.AddRange(rows.Select(party => new PartyRow
            {
                Party = party,
                Balance = balances.TryGetValue((party.Kind, party.LedgerId), out var balance) ? balance : 0m,
                Points = points.TryGetValue(party.Code, out var pts) ? pts : 0m
            }));
            _grid.ItemsSource = null;
            _grid.ItemsSource = _results;
            // The first match is the current row, highlighted
            // (owner search rule 2026-12-16).
            SelectFirstGridRow(_grid);
            _statusBar.Text = $"{_results.Count}";
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void AcceptSelection()
    {
        if (_grid.SelectedItem is not PartyRow row)
            return;
        var party = row.Party;
        SelectedParty = party;
        SelectedPartyCode = party.Code;
        SelectedPartyKind = party.Kind;
        DialogResult = true;
        Close();
    }

    private static void ConfigureGrid(DataGrid grid) => F2Ui.ConfigureGrid(grid);

    private DataGridTextColumn TextCol(string key, string path, double width, bool center = false)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path),
            Width = new DataGridLength(width)
        };
        if (center)
            column.ElementStyle = CenterAlignStyle;
        _headers.Add((column, key));
        return column;
    }

    private static readonly Style CenterAlignStyle = new(typeof(TextBlock))
    {
        Setters = { new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Center) }
    };


    private static void StyleButton(Button button, string key)
    {
        button.Tag = key;
        button.Content = T(key);
        button.MinWidth = VisuId.ButtonMinWidth;
        button.MinHeight = VisuId.ControlHeight;
        button.Margin = new Thickness(8, 0, 0, 0);
        button.Padding = new Thickness(14, 0, 14, 0);
    }
}
