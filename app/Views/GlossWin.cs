using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;

namespace ShouTech.App.Views;

/// <summary>
/// Glossary window (Phenix v10 terminology gap, stage 2026-12-25): the
/// program's accounting / inventory / sales / purchase / POS /
/// manufacturing terms with a plain definition each, in the live UI
/// language. Term text lives ONLY in the language catalogs
/// (Glossary.Terms.* in En/Ar/Fr/Tr.json — Arabic text stays in
/// Ar.json); this window carries the term ids and reads the current
/// language on every ApplyLocalizedText, so switching language
/// re-renders the whole list. Search matches every typed part in any
/// order against term + definition. Read-only reference: Close only,
/// like HelpWin; F1 opens the manual's Glossary section.
/// </summary>
public sealed class GlossaryWin : BaseWin
{
    protected override string? ScheduleTintName => "Olive";

    /// <summary>Term ids in catalog order; the guard test
    /// (GlossT) proves every id exists in all four catalogs and no
    /// catalog term is unreachable from this window.</summary>
    internal static readonly string[] TermIds =
    {
        "Accrual", "Allocation", "Aging", "AverageCost", "BalanceSheet",
        "Batch", "BillOfMaterials", "CashFlow", "Class", "ControlAccount",
        "CostCenter", "CreditNote", "DebitNote", "DeliveryNote",
        "Depreciation", "EquivalentUnit", "FiscalPeriod", "GoodsReceipt",
        "Grni", "GrossProfit", "IncomeStatement", "Invoice", "Item",
        "JobCard", "Journal", "Ledger", "LoyaltyPoints", "OpeningBalance",
        "Party", "Posting", "PriceList", "PurchaseOrder", "ReorderPoint",
        "Reversal", "SalesOrder", "SerialNumber", "ServiceItem",
        "StockCount", "TrialBalance", "Vat", "Warehouse", "WorkCenter"
    };

    public sealed class GlossaryRow
    {
        public string Term { get; set; } = string.Empty;
        public string Definition { get; set; } = string.Empty;
    }

    private static readonly char[] SearchSeparators = { ' ', '\t' };
    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();
    private readonly TextBox _searchBox = new();
    private readonly DataGrid _grid = new();
    private readonly TextBlock _statusBar = new();
    private readonly Button _closeButton = new();
    private List<GlossaryRow> _rows = new();

    public GlossaryWin()
    {
        Width = 880;
        Height = 600;
        MinWidth = 620;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Help.View))
        {
            MessageBox.Show(this, T("Help.PermissionDenied"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_closeButton, "Common.Close");
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(F2Ui.BottomBar(_closeButton));

        var content = new DockPanel();
        var filter = F2Ui.CreateFormGrid(1);
        filter.Margin = new Thickness(0, 0, 0, 8);
        _searchBox.TextChanged += (_, _) => ApplyFilter();
        F2Ui.AddField(_labels, filter, 0, 0, "Glossary.Search", _searchBox);
        DockPanel.SetDock(filter, Dock.Top);
        content.Children.Add(filter);

        F2Ui.ConfigureGrid(_grid);
        _grid.Columns.Add(F2Ui.TextCol(_headers, "Glossary.Term",
            nameof(GlossaryRow.Term), 220));
        var definition = F2Ui.TextCol(_headers, "Glossary.Definition",
            nameof(GlossaryRow.Definition), 2);
        // Definitions wrap instead of clipping; rows grow to fit.
        definition.ElementStyle = new Style(typeof(TextBlock))
        {
            Setters =
            {
                new Setter(TextBlock.TextWrappingProperty, TextWrapping.Wrap),
                new Setter(FrameworkElement.VerticalAlignmentProperty,
                    VerticalAlignment.Center)
            }
        };
        _grid.Columns.Add(definition);
        content.Children.Add(_grid);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Glossary.Title");
        F2Ui.ApplyTexts(_labels, _headers, new[] { _closeButton }, T);
        _rows = TermIds.Select(id => new GlossaryRow
        {
            Term = T($"Glossary.Terms.{id}.Term"),
            Definition = T($"Glossary.Terms.{id}.Def")
        }).ToList();
        ApplyFilter();
    }

    /// <summary>Every typed part must appear, in any order, in the
    /// term or its definition (the program-wide multi-part search
    /// rule); an empty search shows the whole glossary.</summary>
    private void ApplyFilter()
    {
        var parts = _searchBox.Text.Split(
            SearchSeparators, StringSplitOptions.RemoveEmptyEntries);
        var shown = parts.Length == 0
            ? _rows
            : _rows.Where(row => parts.All(part =>
                row.Term.Contains(part, StringComparison.OrdinalIgnoreCase)
                || row.Definition.Contains(part,
                    StringComparison.OrdinalIgnoreCase))).ToList();
        _grid.ItemsSource = shown;
        _statusBar.Text = shown.Count == 0
            ? T("Glossary.NoMatch")
            : T("Glossary.Count").Replace("{0}",
                shown.Count.ToString(CultureInfo.InvariantCulture));
    }
}
