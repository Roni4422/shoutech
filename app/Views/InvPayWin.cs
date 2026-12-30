using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Invoice payment methods (owner direction 2026-12-17, migration
/// 189): the split-payment window behind the button beside the
/// invoice payment amount field, on every commercial invoice kind
/// (sales/purchase invoices and returns; stock documents have no
/// payment leg and never open it). ShouTech's own arrangement of the
/// familiar settle-the-bill task: type an amount, press a payment
/// method (cash / K-Net / Visa / cheque / bank / on-account credit —
/// the company's payment_methods definitions, shortcuts included),
/// repeat until the allocations settle the invoice total EXACTLY,
/// then OK. An empty set confirmed with OK clears a previous split
/// back to the legacy single payment situation. A posted document
/// opens read-only: its stored split and snapshots are shown, never
/// edited — corrections ride returns/reversals as everywhere else.
/// </summary>
public sealed class InvPayWin : BaseWin
{
    protected override string? ScheduleTintName => "Mint";

    private readonly decimal _total;
    private readonly string _currency;
    private readonly bool _readOnly;
    private readonly List<PosPaymentMethod> _methods = new();
    private readonly ObservableCollection<AllocRow> _rows = new();
    private readonly TextBox _txtAmount = new() { Text = string.Empty };
    private readonly TextBox _txtReference = new();
    private readonly WrapPanel _methodPanel = new();
    private readonly DataGrid _grid = new();
    private readonly TextBlock _lblTotal = new();
    private readonly TextBlock _lblRemaining = new();
    private readonly Button _btnClear = new();
    private readonly Button _btnRemove = new();
    private readonly Button _btnOk = new();
    private readonly Button _btnCancel = new();

    /// <summary>The confirmed split (empty = cleared / legacy single
    /// payment situation). Valid only when DialogResult is true.</summary>
    public List<InvPayAlloc> Allocations { get; private set; } = new();

    public InvPayWin(decimal invoiceTotal, string currencyCode,
        IReadOnlyList<InvPayAlloc> current, bool readOnly)
    {
        _total = PosTenderMath.Round(invoiceTotal);
        _currency = string.IsNullOrWhiteSpace(currencyCode) ? string.Empty : currencyCode.Trim();
        _readOnly = readOnly;
        foreach (var alloc in current)
            _rows.Add(new AllocRow(alloc.Clone()));
        Width = 560;
        Height = 520;
        MinWidth = 480;
        MinHeight = 372;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ShowInTaskbar = false;
        BuildUi();
        LoadMethods();
        RefreshState();
        PreviewKeyDown += OnShortcutKeyDown;
        Loaded += (_, _) => _txtAmount.Focus();
    }

    private void BuildUi()
    {
        var root = new Grid { Margin = new Thickness(10) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var title = new TextBlock
        {
            Text = T("Invoice.PayMethodsTitle"),
            Tag = "Invoice.PayMethodsTitle",
            FontSize = VisuId.ResolveFontSize(16),
            FontWeight = FontWeights.SemiBold
        };
        Grid.SetRow(title, 0);
        root.Children.Add(title);

        var totalPanel = new Border
        {
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(8),
            Margin = new Thickness(0, 6, 0, 6)
        };
        totalPanel.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        _lblTotal.FontSize = VisuId.ResolveFontSize(18);
        _lblTotal.FontWeight = FontWeights.Bold;
        _lblTotal.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
        totalPanel.Child = _lblTotal;
        Grid.SetRow(totalPanel, 1);
        root.Children.Add(totalPanel);

        var entry = new StackPanel();
        var fields = CreateFormGrid(2);
        AddFormField(fields, 0, 0, "Invoice.PayAllocAmount", _txtAmount);
        AddFormField(fields, 0, 1, "Invoice.PayAllocReference", _txtReference);
        entry.Children.Add(fields);
        var hint = new TextBlock
        {
            Text = T("Invoice.PayAllocHint"),
            Tag = "Invoice.PayAllocHint",
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 2, 0, 4)
        };
        hint.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondaryBrush");
        entry.Children.Add(hint);
        _methodPanel.Margin = new Thickness(0, 0, 0, 6);
        entry.Children.Add(_methodPanel);
        Grid.SetRow(entry, 2);
        root.Children.Add(entry);

        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.IsReadOnly = true;
        _grid.SelectionMode = DataGridSelectionMode.Single;
        _grid.AlternationCount = 2;
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = T("Invoice.PayAllocMethod"),
            Binding = new System.Windows.Data.Binding(nameof(AllocRow.MethodName)),
            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = T("Invoice.PayAllocReference"),
            Binding = new System.Windows.Data.Binding(nameof(AllocRow.Reference)),
            Width = new DataGridLength(140)
        });
        _grid.Columns.Add(new DataGridTextColumn
        {
            Header = T("Invoice.PayAllocAmount"),
            Binding = new System.Windows.Data.Binding(nameof(AllocRow.AmountText)),
            Width = new DataGridLength(130)
        });
        try
        {
            _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
            _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
            _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
            _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ShouTech.Domain.ErrorCodes.WindowOperationFailed, ex, "InvPayWin.BuildUi");
        }
        GridEngine.ApplyStandard(_grid, "TableSurfaceBrush", "TableAlternateRowBrush");
        _grid.ItemsSource = _rows;
        _grid.MouseDoubleClick += (_, _) => RemoveSelected();
        Grid.SetRow(_grid, 3);
        root.Children.Add(_grid);

        _lblRemaining.Margin = new Thickness(0, 6, 0, 0);
        _lblRemaining.FontWeight = FontWeights.SemiBold;
        Grid.SetRow(_lblRemaining, 4);
        root.Children.Add(_lblRemaining);

        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        FlowAlign.End(actions);
        ConfigureButton(_btnClear, "Invoice.PayAllocClear");
        ConfigureButton(_btnRemove, "Common.Delete");
        ConfigureButton(_btnCancel, _readOnly ? "Common.Close" : "Common.Cancel");
        ConfigureButton(_btnOk, "Common.OK");
        _btnOk.MinWidth = VisuId.PrimaryButtonMinWidth;
        _btnOk.SetResourceReference(StyleProperty, "PrimaryButtonStyle");
        _btnClear.Click += (_, _) => { _rows.Clear(); RefreshState(); };
        _btnRemove.Click += (_, _) => RemoveSelected();
        _btnCancel.Click += (_, _) => Close();
        _btnOk.Click += (_, _) => Confirm();
        actions.Children.Add(_btnClear);
        actions.Children.Add(_btnRemove);
        actions.Children.Add(_btnCancel);
        actions.Children.Add(_btnOk);
        Grid.SetRow(actions, 5);
        root.Children.Add(actions);

        Content = root;
        _txtAmount.IsEnabled = !_readOnly;
        _txtReference.IsEnabled = !_readOnly;
        _btnClear.IsEnabled = !_readOnly;
        _btnRemove.IsEnabled = !_readOnly;
        _btnOk.IsEnabled = !_readOnly;
        _txtAmount.KeyDown += (_, e) =>
        {
            // Enter in the amount field applies the first method that
            // still fits — the fast cash path; method buttons and
            // shortcuts stay the explicit choice.
            if (e.Key != Key.Enter || _readOnly
                || Keyboard.Modifiers != ModifierKeys.None) return;
            var amount = TypedAmount();
            var method = _methods.FirstOrDefault(m =>
                !string.Equals(m.Code, PosPaymentMethodMath.CreditCode, StringComparison.OrdinalIgnoreCase));
            if (method is not null && amount > 0m)
            {
                e.Handled = true;
                ApplyMethod(method);
            }
        };
    }

    private void LoadMethods()
    {
        _methods.Clear();
        _methods.AddRange(CardStore.LoadInvoicePaymentMethods());
        if (_methods.Count == 0)
        {
            // No database definitions readable: offer the seeded
            // shape so the window still works; posting re-validates
            // every code against the definitions (INV-6033).
            _methods.Add(new PosPaymentMethod { Code = "CASH", NameEn = T("POS.Cash"), Kind = "Cash", SortOrder = 1, Shortcut = "F6" });
            _methods.Add(new PosPaymentMethod { Code = "KNET", NameEn = "K-Net", Kind = "Card", SortOrder = 2 });
            _methods.Add(new PosPaymentMethod { Code = "VISA", NameEn = "Visa", Kind = "Card", SortOrder = 3, Shortcut = "F7" });
            _methods.Add(new PosPaymentMethod { Code = PosPaymentMethodMath.CreditCode, NameEn = T("POS.OnAccount"), Kind = "Other", SortOrder = 4, Shortcut = "F8" });
        }
        // A stored allocation whose method was since deactivated
        // still shows its name in the table.
        foreach (var row in _rows)
            row.MethodName = NameFor(row.Alloc.MethodCode);

        _methodPanel.Children.Clear();
        foreach (var method in _methods)
        {
            var caption = method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage());
            if (!string.IsNullOrWhiteSpace(method.Shortcut))
                caption += $" ({method.Shortcut})";
            var button = new Button
            {
                Content = caption,
                MinWidth = 104,
                Margin = new Thickness(0, 0, 6, 6),
                IsEnabled = !_readOnly,
                ToolTip = method.Code
            };
            button.SetResourceReference(StyleProperty, "VisuButtonStyle");
            var captured = method;
            button.Click += (_, _) => ApplyMethod(captured);
            _methodPanel.Children.Add(button);
        }
    }

    private string NameFor(string code)
    {
        var method = _methods.FirstOrDefault(m =>
            string.Equals(m.Code, code, StringComparison.OrdinalIgnoreCase));
        return method?.DisplayNameFor(AppHost.Localization.GetCurrentLanguage()) ?? code;
    }

    private decimal TypedAmount()
    {
        var text = _txtAmount.Text.Trim();
        if (decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
            return PosTenderMath.Round(value);
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.CurrentCulture, out value)
            ? PosTenderMath.Round(value) : 0m;
    }

    private decimal Allocated => PosTenderMath.Round(_rows.Sum(r => r.Alloc.Amount));
    private decimal Remaining => PosTenderMath.Round(_total - Allocated);

    /// <summary>Type amount → press method: the typed amount applies
    /// to that method; an empty/zero amount applies the whole
    /// remainder (the one-press full settlement). Over-allocation is
    /// refused in place, never trimmed silently.</summary>
    private void ApplyMethod(PosPaymentMethod method)
    {
        if (_readOnly) return;
        var amount = TypedAmount();
        if (amount <= 0m) amount = Remaining;
        if (amount <= 0m || amount > Remaining)
        {
            ShowWarn("Invoice.PayAllocOver");
            return;
        }
        var reference = _txtReference.Text.Trim();
        if (method.RequiresReference && reference.Length == 0)
        {
            ShowWarn("Invoice.PayAllocReferenceRequired");
            _txtReference.Focus();
            return;
        }
        var existing = _rows.FirstOrDefault(r =>
            string.Equals(r.Alloc.MethodCode, method.Code, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(r.Alloc.Reference ?? string.Empty, reference, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Alloc.Amount = PosTenderMath.Round(existing.Alloc.Amount + amount);
            // A changed split is a fresh allocation: any posted
            // snapshot it carried no longer describes it.
            existing.Alloc.GlAccountCode = null;
            existing.Alloc.CommissionAmount = 0m;
            existing.Alloc.CommissionAccountCode = null;
            existing.Refresh();
        }
        else
        {
            _rows.Add(new AllocRow(new InvPayAlloc
            {
                MethodCode = method.Code,
                MethodKind = method.Kind,
                Amount = amount,
                Reference = reference.Length == 0 ? null : reference
            })
            { MethodName = method.DisplayNameFor(AppHost.Localization.GetCurrentLanguage()) });
        }
        _txtAmount.Text = string.Empty;
        _txtReference.Text = string.Empty;
        RefreshState();
        _txtAmount.Focus();
    }

    private void RemoveSelected()
    {
        if (_readOnly || _grid.SelectedItem is not AllocRow row) return;
        _rows.Remove(row);
        RefreshState();
    }

    private void RefreshState()
    {
        _lblTotal.Text = $"{T("Invoice.Total")}: {_total.ToString("N2", CultureInfo.InvariantCulture)} {_currency}".TrimEnd();
        var remaining = Remaining;
        _lblRemaining.Text = _rows.Count == 0
            ? T("Invoice.PayAllocEmpty")
            : remaining == 0m
                ? T("Invoice.PayAllocBalanced")
                : $"{T("Invoice.PayAllocRemaining")}: {remaining.ToString("N2", CultureInfo.InvariantCulture)} {_currency}".TrimEnd();
        // OK confirms an exact split, or an empty set (clearing back
        // to the single payment situation); a partial split cannot
        // leave this window.
        _btnOk.IsEnabled = !_readOnly && (_rows.Count == 0 || remaining == 0m);
    }

    private void Confirm()
    {
        if (_readOnly) return;
        Allocations = _rows.Select(r => r.Alloc.Clone()).ToList();
        DialogResult = true;
    }

    private void OnShortcutKeyDown(object sender, KeyEventArgs e)
    {
        if (_readOnly) return;
        foreach (var method in _methods)
        {
            if (string.IsNullOrWhiteSpace(method.Shortcut)) continue;
            if (!PosCheckoutWin.ShortcutMatches(method.Shortcut!, e)) continue;
            e.Handled = true;
            ApplyMethod(method);
            return;
        }
    }

    private static void ConfigureButton(Button button, string key)
    {
        button.Content = T(key);
        button.Tag = key;
        button.MinWidth = VisuId.ButtonMinWidth;
        button.Margin = new Thickness(8, 0, 0, 0);
        button.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Invoice.PayMethodsTitle");
        RefreshState();
    }

    private sealed class AllocRow : INotifyPropertyChanged
    {
        public AllocRow(InvPayAlloc alloc) => Alloc = alloc;
        public InvPayAlloc Alloc { get; }
        public string MethodName { get; set; } = string.Empty;
        public string Reference => Alloc.Reference ?? string.Empty;
        public string AmountText => Alloc.Amount.ToString("N2", CultureInfo.InvariantCulture);
        public event PropertyChangedEventHandler? PropertyChanged;
        public void Refresh() => PropertyChanged?.Invoke(this,
            new PropertyChangedEventArgs(nameof(AmountText)));
    }
}
