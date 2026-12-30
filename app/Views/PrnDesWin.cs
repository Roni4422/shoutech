using System;
using System.Collections.Generic;
using System.Globalization;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using ShouTech.App.Reporting;
using ShouTech.App.Reporting.Invoices;
using ShouTech.App.Services;
using ShouTech.App.Views.Reports;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Unified Print Designer: one professional entry for every
/// printable window/document kind. The window owns the shared
/// page setup (sheet, thermal roll and adhesive label roll),
/// routes to the band/column design surface for the selected
/// target (invoice, report or barcode label), and exports/imports
/// designs through the target's OWN proprietary extension — import
/// refuses another window's file (DesignFileSvc.ImportForTarget).
/// Invoice page setup persists inside the kind's default
/// DocDesign; voucher/form page setup persists as a doc_designs
/// page-setup row consumed by the voucher print paths; label roll
/// fields persist in the default LabelDesign consumed by the
/// barcode sheet printer. Report page setup persists per report
/// in the report surface (CustomReportsWin).
/// </summary>
public sealed class PrnDesWin : BaseWin
{
    protected override string? ScheduleTintName => "Zephyr";
    protected override bool HasPrintDesign => false;

    private readonly PrnTgt? _preselected;

    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly ComboBox _target = new();
    private readonly ComboBox _designChoice = new();
    private bool _loadingDesignChoice;
    private readonly TextBox _extension = new() { IsReadOnly = true };
    private readonly ComboBox _paper = new();
    private readonly TextBox _pageWidthMm = new();
    private readonly TextBox _pageHeightMm = new();
    private readonly CheckBox _landscape = new();
    private readonly TextBox _marginTopMm = new();
    private readonly TextBox _marginBottomMm = new();
    private readonly TextBox _marginLeftMm = new();
    private readonly TextBox _marginRightMm = new();
    private readonly TextBox _scalePercent = new();
    private readonly TextBox _copies = new();
    private readonly CheckBox _repeatHeader = new();
    private readonly CheckBox _repeatFooter = new();
    private readonly CheckBox _pageNumbers = new();
    private readonly CheckBox _thermalCut = new();
    private readonly TextBox _labelColumns = new();
    private readonly TextBox _labelGapMm = new();
    private readonly ComboBox _printer = new() { IsEditable = true };
    private readonly CheckBox _collate = new();
    private readonly CheckBox _separateJob = new();
    private readonly ComboBox _condition = new();
    private readonly ComboBox _pageType = new();
    private readonly TextBox _pageName = new();
    private readonly ComboBox _direction = new();
    private readonly CheckBox _rollPrinting = new();
    private readonly TextBox _designHeightMm = new();
    private readonly TextBox _widthCm = new();
    private readonly TextBox _heightCm = new();
    private readonly TextBox _background = new() { IsReadOnly = true };
    private readonly TextBox _terms = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44 };
    private readonly TextBox _exchangeTerms = new() { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 44 };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _varsTree = new();
    private string _selectedVariable = string.Empty;
    private Point _cubeDragStart;
    private TabControl? _tabs;
    private readonly Border _previewHost = new();
    private readonly DataGrid _elementsGrid = new();
    private readonly DataGrid _colsGrid = new();
    private readonly ObservableCollection<RcptEl> _elements = new();
    private readonly ObservableCollection<RcptCol> _itemCols = new();
    private string _backgroundBase64 = string.Empty;
    private readonly TextBlock _statusBar = new();

    private readonly Button _saveButton = new();
    private readonly Button _openSurfaceButton = new();
    private readonly Button _exportButton = new();
    private readonly Button _importButton = new();
    private readonly Button _closeButton = new();
    private readonly Button _addTextButton = new();
    private readonly Button _addLineButton = new();
    private readonly Button _addAutoButton = new();
    private readonly Button _removeElButton = new();
    private readonly Button _upElButton = new();
    private readonly Button _downElButton = new();
    private readonly Button _browseBgButton = new();
    private readonly Button _clearBgButton = new();

    private Guid _companyId;

    public PrnDesWin() : this(null)
    {
    }

    /// <summary>Opens bound to one window's design target (the
    /// Design entry in every window): that window type is
    /// preselected, with its own extension and dataset variables.</summary>
    public PrnDesWin(PrnTgt? preselected)
    {
        _preselected = preselected;
        Width = 980;
        Height = 640;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    private static int UserId => int.TryParse(AppState.CurrentUser?.Id, out var id) ? id : 0;

    private sealed record TargetChoice(PrnTgt Target, string Display)
    {
        public override string ToString() => Display;
    }

    private PrnTgt SelectedTarget =>
        _target.SelectedItem is TargetChoice choice ? choice.Target : PrnTgts.SalesInvoice;

    private static bool CanManage => AppHost.Permissions.Has(PermCat.Reporting.DesignerManage);

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Reporting.DesignerView))
        {
            MessageBox.Show(this, T("PrnDes.PermissionDenied"), Title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }

        var targets = PrnTgts.All.ToList();
        if (_preselected is not null &&
            targets.All(t => t.Key != _preselected.Key))
            targets.Insert(0, _preselected);
        _target.ItemsSource = targets
            .Select(t => new TargetChoice(t, T(t.LangKey)))
            .ToList();
        _target.SelectedItem = (_target.ItemsSource as List<TargetChoice>)?
            .FirstOrDefault(c => c.Target.Key == _preselected?.Key);
        if (_target.SelectedItem is null)
            _target.SelectedIndex = 0;
        _paper.ItemsSource = PageSetup.PaperKeys;
        _paper.SelectedItem = PageSetup.PaperA4;
        _paper.SelectionChanged += (_, _) =>
        {
            if (_paper.SelectedItem is string key)
            {
                var preset = PageSetup.ForPaper(key);
                _pageWidthMm.Text = preset.WidthMm.ToString(CultureInfo.InvariantCulture);
                _pageHeightMm.Text = preset.HeightMm.ToString(CultureInfo.InvariantCulture);
                _widthCm.Text = (preset.WidthMm / 10.0).ToString("0.00", CultureInfo.InvariantCulture);
                _heightCm.Text = (preset.HeightMm / 10.0).ToString("0.00", CultureInfo.InvariantCulture);
                _rollPrinting.IsChecked = preset.RollPrinting;
                _pageType.SelectedItem = preset.Normalized().PageType;
            }
        };

        _printer.ItemsSource = new[] { string.Empty }
            .Concat(CashDrawerService.GetInstalledPrinters()).ToList();
        _condition.ItemsSource = PrintConditions.All;
        _condition.SelectedItem = "Always";
        _pageType.ItemsSource = new[] { "Sheet", "Roll", "Label", "Custom" };
        _direction.ItemsSource = new[] { "Auto", "LTR", "RTL" };
        _direction.SelectedItem = "Auto";
        BuildVarsTree();

        var companies = await CoLocalStore.LoadAsync();
        var rec = companies.FirstOrDefault(c =>
            string.Equals(c.Code, CurrentCompanyCode, StringComparison.OrdinalIgnoreCase));
        if (rec != null)
            _companyId = rec.CompanyId;

        await LoadTargetAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(F2Ui.StatusBar(_statusBar));

        F2Ui.StyleButton(_saveButton, "Common.Save");
        F2Ui.StyleButton(_openSurfaceButton, "PrnDes.OpenSurface");
        F2Ui.StyleButton(_exportButton, "PrnDes.ExportDesign");
        F2Ui.StyleButton(_importButton, "PrnDes.ImportDesign");
        F2Ui.StyleButton(_closeButton, "Common.Close");
        _saveButton.Click += async (_, _) => await SaveAsync();
        _openSurfaceButton.Click += (_, _) => OpenSurface();
        _exportButton.Click += async (_, _) => await ExportAsync();
        _importButton.Click += async (_, _) => await ImportAsync();
        _closeButton.Click += (_, _) => Close();
        F2Ui.StyleButton(_addTextButton, "PrnDes.AddText");
        F2Ui.StyleButton(_addLineButton, "PrnDes.AddLine");
        F2Ui.StyleButton(_addAutoButton, "PrnDes.AddVariable");
        F2Ui.StyleButton(_removeElButton, "PrnDes.RemoveElement");
        F2Ui.StyleButton(_upElButton, "InvDesigner.MoveUp");
        F2Ui.StyleButton(_downElButton, "InvDesigner.MoveDown");
        F2Ui.StyleButton(_browseBgButton, "PrnDes.BackgroundBrowse");
        F2Ui.StyleButton(_clearBgButton, "PrnDes.BackgroundClear");
        _addTextButton.Click += (_, _) => _elements.Add(new RcptEl { Kind = "Text", Text = T("PrnDes.NewText") });
        _addLineButton.Click += (_, _) => _elements.Add(new RcptEl { Kind = "Line" });
        _addAutoButton.Click += (_, _) => AddSelectedVariable();
        _removeElButton.Click += (_, _) =>
        {
            if (_elementsGrid.SelectedItem is RcptEl el) _elements.Remove(el);
        };
        _upElButton.Click += (_, _) => MoveElement(-1);
        _downElButton.Click += (_, _) => MoveElement(1);
        _browseBgButton.Click += (_, _) => BrowseBackground();
        _clearBgButton.Click += (_, _) => { _backgroundBase64 = string.Empty; _background.Text = string.Empty; };
        _elementsGrid.AllowDrop = true;
        _elementsGrid.DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent("ShouTech.DesignField")
                ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        _elementsGrid.Drop += (_, e) =>
        {
            if (e.Data.GetData("ShouTech.DesignField") is string key)
                AddVariable(key);
            e.Handled = true;
        };
        // Tidy bottom bar (owner 2026-12-23): only the designer's
        // main actions; element tools live in the Elements tab.
        root.Children.Add(F2Ui.BottomBar(
            _saveButton, _openSurfaceButton, _exportButton, _importButton,
            _closeButton));

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Tidy aligned fields (owner 2026-12-23): two label+field
        // pairs per row on the shared grid, grouped page setup /
        // printer / labels / terms, labels beside fields, uniform
        // compact heights from the central theme (24 Arabic / 22
        // other), design choice at the top beside the target.
        var form = F2Ui.CreateFormGrid(2);
        _target.SelectionChanged += async (_, _) => await LoadTargetAsync();
        _designChoice.SelectionChanged += (_, _) => OpenChosenDesign();
        F2Ui.AddField(_labels, form, 0, 0, "PrnDes.Target", _target);
        F2Ui.AddField(_labels, form, 0, 1, "PrintDesigner.ChooseDesign", _designChoice);
        F2Ui.AddField(_labels, form, 1, 0, "PrnDes.Extension", _extension);
        F2Ui.AddField(_labels, form, 1, 1, "PrnDes.Paper", _paper);
        F2Ui.AddField(_labels, form, 2, 0, "PrnDes.PageWidthMm", _pageWidthMm);
        F2Ui.AddField(_labels, form, 2, 1, "PrnDes.PageHeightMm", _pageHeightMm);
        F2Ui.AddField(_labels, form, 3, 0, "PrnDes.WidthCm", _widthCm);
        F2Ui.AddField(_labels, form, 3, 1, "PrnDes.HeightCm", _heightCm);
        F2Ui.AddField(_labels, form, 4, 0, "PrnDes.Landscape", _landscape);
        F2Ui.AddField(_labels, form, 4, 1, "PrnDes.Direction", _direction);
        F2Ui.AddField(_labels, form, 5, 0, "PrnDes.MarginTopMm", _marginTopMm);
        F2Ui.AddField(_labels, form, 5, 1, "PrnDes.MarginBottomMm", _marginBottomMm);
        F2Ui.AddField(_labels, form, 6, 0, "PrnDes.MarginLeftMm", _marginLeftMm);
        F2Ui.AddField(_labels, form, 6, 1, "PrnDes.MarginRightMm", _marginRightMm);
        F2Ui.AddField(_labels, form, 7, 0, "PrnDes.ScalePercent", _scalePercent);
        F2Ui.AddField(_labels, form, 7, 1, "PrnDes.Copies", _copies);
        F2Ui.AddField(_labels, form, 8, 0, "PrnDes.Printer", _printer);
        F2Ui.AddField(_labels, form, 8, 1, "PrnDes.PageType", _pageType);
        F2Ui.AddField(_labels, form, 9, 0, "PrnDes.PageName", _pageName);
        F2Ui.AddField(_labels, form, 9, 1, "PrnDes.PrintCondition", _condition);
        F2Ui.AddField(_labels, form, 10, 0, "PrnDes.Collate", _collate);
        F2Ui.AddField(_labels, form, 10, 1, "PrnDes.SeparateJobPerCopy", _separateJob);
        F2Ui.AddField(_labels, form, 11, 0, "PrnDes.RepeatHeader", _repeatHeader);
        F2Ui.AddField(_labels, form, 11, 1, "PrnDes.RepeatFooter", _repeatFooter);
        F2Ui.AddField(_labels, form, 12, 0, "PrnDes.PageNumbers", _pageNumbers);
        F2Ui.AddField(_labels, form, 12, 1, "PrnDes.ThermalCut", _thermalCut);
        F2Ui.AddField(_labels, form, 13, 0, "PrnDes.LabelColumns", _labelColumns);
        F2Ui.AddField(_labels, form, 13, 1, "PrnDes.LabelGapMm", _labelGapMm);
        F2Ui.AddField(_labels, form, 14, 0, "PrnDes.RollPrinting", _rollPrinting);
        F2Ui.AddField(_labels, form, 14, 1, "PrnDes.DesignHeightMm", _designHeightMm);
        F2Ui.AddField(_labels, form, 15, 0, "PrnDes.BackgroundImage", _background, 2);
        F2Ui.AddField(_labels, form, 16, 0, "PrnDes.Terms", _terms, 2);
        F2Ui.AddField(_labels, form, 17, 0, "PrnDes.ExchangeReturnTerms", _exchangeTerms, 2);
        // Live preview/summary as page setup changes.
        foreach (var control in new Control[]
                 {
                     _paper, _pageWidthMm, _pageHeightMm, _landscape,
                     _marginTopMm, _marginBottomMm, _marginLeftMm,
                     _marginRightMm, _copies, _direction, _rollPrinting
                 })
            control.LostFocus += (_, _) =>
            {
                UpdateSummary();
                RefreshReceiptPreview();
            };
        var formScroll = new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 12, 0)
        };
        Grid.SetColumn(formScroll, 0);
        content.Children.Add(formScroll);

        // Right: summary / variables tree / table info / elements.
        // The last three edit the POS receipt design; for other
        // targets they are disabled (their surfaces own content).
        F2Ui.ConfigureGrid(_elementsGrid);
        _elementsGrid.AutoGenerateColumns = false;
        _elementsGrid.CanUserAddRows = false;
        _elementsGrid.ItemsSource = _elements;
        F2Ui.ConfigureGrid(_colsGrid);
        _colsGrid.AutoGenerateColumns = false;
        _colsGrid.CanUserAddRows = false;
        _colsGrid.ItemsSource = _itemCols;
        var tabs = new TabControl();
        _tabs = tabs;
        tabs.Items.Add(new TabItem { Header = T("PrnDes.TabSummary"), Content = _summary });
        tabs.Items.Add(new TabItem
        {
            Header = T("BarcodeDesign.Surface.Fields"),
            Content = new ScrollViewer
            {
                Content = _varsTree,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            }
        });
        tabs.Items.Add(new TabItem { Header = T("PrnDes.TabTableInfo"), Content = _colsGrid });
        var elementsHost = new DockPanel();
        var elementTools = new WrapPanel { Margin = new Thickness(0, 0, 0, 4) };
        foreach (var tool in new[]
                 {
                     _addTextButton, _addLineButton, _addAutoButton,
                     _removeElButton, _upElButton, _downElButton,
                     _browseBgButton, _clearBgButton
                 })
            elementTools.Children.Add(tool);
        DockPanel.SetDock(elementTools, Dock.Top);
        elementsHost.Children.Add(elementTools);
        elementsHost.Children.Add(_elementsGrid);
        tabs.Items.Add(new TabItem { Header = T("PrnDes.TabElements"), Content = elementsHost });
        tabs.Items.Add(new TabItem { Header = T("InvDesigner.Preview"), Content = _previewHost });
        tabs.SelectionChanged += (_, _) => RefreshReceiptPreview();
        Grid.SetColumn(tabs, 1);
        content.Children.Add(tabs);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("PrnDes.Title");
        F2Ui.ApplyTexts(_labels, _headers, new[]
        {
            _saveButton, _openSurfaceButton, _exportButton, _importButton, _closeButton,
            _addTextButton, _addLineButton, _addAutoButton, _removeElButton,
            _upElButton, _downElButton, _browseBgButton, _clearBgButton
        }, T);
        if (_tabs is not null && _tabs.Items.Count == 5)
        {
            ((TabItem)_tabs.Items[0]).Header = T("PrnDes.TabSummary");
            ((TabItem)_tabs.Items[1]).Header = T("BarcodeDesign.Surface.Fields");
            ((TabItem)_tabs.Items[2]).Header = T("PrnDes.TabTableInfo");
            ((TabItem)_tabs.Items[3]).Header = T("PrnDes.TabElements");
            ((TabItem)_tabs.Items[4]).Header = T("InvDesigner.Preview");
        }
        BuildVarsTree();
        BuildElementColumns();
        if (_target.ItemsSource is List<TargetChoice>)
        {
            var selected = SelectedTarget;
            var targets = PrnTgts.All.ToList();
            if (targets.All(t => t.Key != selected.Key))
                targets.Insert(0, selected);
            _target.ItemsSource = targets
                .Select(t => new TargetChoice(t, T(t.LangKey)))
                .ToList();
            _target.SelectedItem = (_target.ItemsSource as List<TargetChoice>)?
                .FirstOrDefault(c => c.Target.Key == selected.Key);
        }
        UpdateSummary();
    }

    private void BuildVarsTree()
    {
        // General designer field cubes for the SELECTED window
        // type's dataset. Drag a cube to Elements, or double-click
        // it; it becomes a bound AutoText element resolved at print.
        _varsTree.Children.Clear();
        var hint = new TextBlock
        {
            Text = T("BarcodeDesign.Surface.PaletteHint"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(4, 4, 4, 8)
        };
        _varsTree.Children.Add(hint);
        var variables = PrnVars.ForTarget(SelectedTarget);
        foreach (var cls in variables.Select(v => v.Class).Distinct())
        {
            var caption = new TextBlock
            {
                Text = T("PrnDes.VarClass" + cls),
                FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(4, 8, 4, 4)
            };
            caption.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
            _varsTree.Children.Add(caption);
            foreach (var variable in variables.Where(v => v.Class == cls))
                _varsTree.Children.Add(FieldCube(variable.Key, T(variable.LangKey)));
        }
    }

    private Border FieldCube(string key, string caption)
    {
        var symbol = new Border
        {
            Width = 14, Height = 14, CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 7, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        symbol.SetResourceReference(Border.BackgroundProperty, "AccentBrush");
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = caption, FontSize = 11 });
        var keyText = new TextBlock { Text = key, FontSize = 9 };
        keyText.SetResourceReference(TextBlock.ForegroundProperty, "TextSecondary");
        text.Children.Add(keyText);
        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(symbol, Dock.Left);
        row.Children.Add(symbol);
        row.Children.Add(text);
        var cube = new Border
        {
            Child = row, Tag = key,
            Padding = new Thickness(7, 5, 7, 5),
            Margin = new Thickness(4, 0, 4, 5),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(5),
            Cursor = Cursors.Hand,
            ToolTip = T("BarcodeDesign.Surface.PaletteHint")
        };
        cube.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        cube.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        cube.MouseLeftButtonDown += (_, e) =>
        {
            _selectedVariable = key;
            _cubeDragStart = e.GetPosition(cube);
            if (e.ClickCount == 2) AddVariable(key);
        };
        cube.MouseMove += (_, e) =>
        {
            if (e.LeftButton != MouseButtonState.Pressed) return;
            var point = e.GetPosition(cube);
            if (Math.Abs(point.X - _cubeDragStart.X) < SystemParameters.MinimumHorizontalDragDistance
                && Math.Abs(point.Y - _cubeDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            DragDrop.DoDragDrop(cube,
                new DataObject("ShouTech.DesignField", key),
                DragDropEffects.Copy);
        };
        return cube;
    }

    private void AddVariable(string key)
    {
        _selectedVariable = key;
        _elements.Add(new RcptEl { Kind = "AutoText", VariableKey = key });
        RefreshReceiptPreview();
    }

    private void BuildElementColumns()
    {
        _elementsGrid.Columns.Clear();
        // Search cells, never combo columns (Man 2026-12-25).
        var kindColumn = GridSrchCell.Column(
            T("PrnDes.ElementKind"), 90, nameof(RcptEl.Kind));
        _elementsGrid.Columns.Add(kindColumn);
        GridSrchCell.Attach<string>(_elementsGrid, kindColumn,
            () => PageSetup.ReceiptElementKinds, k => k, k => k,
            (row, match) => ((RcptEl)row).Kind = match);
        var variableColumn = GridSrchCell.Column(
            T("PrnDes.TabVariables"), 130, nameof(RcptEl.VariableKey));
        _elementsGrid.Columns.Add(variableColumn);
        GridSrchCell.Attach<string>(_elementsGrid, variableColumn,
            () => RcptVars.All.Select(v => v.Key), k => k, k => k,
            (row, match) => ((RcptEl)row).VariableKey = match,
            row => ((RcptEl)row).VariableKey = string.Empty);
        _elementsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("PrnDes.ElementText"), Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            Binding = new Binding(nameof(RcptEl.Text))
        });
        foreach (var (header, prop) in new[]
                 {
                     ("PrnDes.ShowLabel", nameof(RcptEl.ShowLabel)),
                     ("InvDesigner.Visible", nameof(RcptEl.Visible)),
                     ("PrnDes.Bold", nameof(RcptEl.Bold)),
                     ("PrnDes.Center", nameof(RcptEl.Center))
                 })
            _elementsGrid.Columns.Add(new DataGridCheckBoxColumn
            {
                Header = T(header), Width = new DataGridLength(52),
                Binding = new Binding(prop)
            });
        _elementsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("PrnDes.FontSize"), Width = new DataGridLength(56),
            Binding = new Binding(nameof(RcptEl.FontSize))
        });

        _colsGrid.Columns.Clear();
        var fieldColumn = GridSrchCell.Column(
            T("InvDesigner.Field"), 130, nameof(RcptCol.FieldKey));
        _colsGrid.Columns.Add(fieldColumn);
        GridSrchCell.Attach<string>(_colsGrid, fieldColumn,
            () => RcptDes.ItemFieldKeys, k => k, k => k,
            (row, match) => ((RcptCol)row).FieldKey = match);
        _colsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("InvDesigner.Caption"), Width = new DataGridLength(1, DataGridLengthUnitType.Star),
            Binding = new Binding(nameof(RcptCol.Caption))
        });
        _colsGrid.Columns.Add(new DataGridTextColumn
        {
            Header = T("InvDesigner.Width"), Width = new DataGridLength(64),
            Binding = new Binding(nameof(RcptCol.Width))
        });
        _colsGrid.Columns.Add(new DataGridCheckBoxColumn
        {
            Header = T("InvDesigner.Visible"), Width = new DataGridLength(56),
            Binding = new Binding(nameof(RcptCol.Visible))
        });
    }

    private void AddSelectedVariable()
    {
        if (_selectedVariable.Length > 0)
            AddVariable(_selectedVariable);
    }

    private void MoveElement(int delta)
    {
        if (_elementsGrid.SelectedItem is not RcptEl el)
            return;
        var index = _elements.IndexOf(el);
        var target = index + delta;
        if (index < 0 || target < 0 || target >= _elements.Count)
            return;
        _elements.Move(index, target);
        _elementsGrid.SelectedItem = el;
    }

    private void BrowseBackground()
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Images (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp"
        };
        if (dialog.ShowDialog(this) != true)
            return;
        var bytes = System.IO.File.ReadAllBytes(dialog.FileName);
        if (bytes.Length > 2_000_000)
        {
            _statusBar.Text = T("PrnDes.BackgroundTooLarge");
            return;
        }
        _backgroundBase64 = Convert.ToBase64String(bytes);
        _background.Text = System.IO.Path.GetFileName(dialog.FileName);
    }

    private bool IsPosReceipt => SelectedTarget.Key == PrnTgts.PosReceipt.Key;

    private void RefreshReceiptPreview()
    {
        if (!IsPosReceipt)
            return;
        try
        {
            _previewHost.Child = new ScrollViewer
            {
                Content = new Viewbox
                {
                    Child = InvPrn.BuildReceiptPreview(ReceiptDesignFromForm()),
                    Stretch = System.Windows.Media.Stretch.Uniform,
                    Margin = new Thickness(8)
                },
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto
            };
        }
        catch (Exception ex)
        {
            _statusBar.Text = ex.Message;
        }
    }

    private RcptDes ReceiptDesignFromForm() => new RcptDes
    {
        PageSetup = SetupFromForm(),
        Elements = _elements.Select(e => new RcptEl
        {
            Kind = e.Kind, VariableKey = e.VariableKey, Text = e.Text,
            ShowLabel = e.ShowLabel, Visible = e.Visible,
            Bold = e.Bold, Center = e.Center, FontSize = e.FontSize
        }).ToList(),
        ItemColumns = _itemCols.Select(c => new RcptCol
        {
            FieldKey = c.FieldKey, Caption = c.Caption,
            Width = c.Width, Visible = c.Visible
        }).ToList(),
        TermsText = _terms.Text.Trim(),
        ExchangeReturnTerms = _exchangeTerms.Text.Trim()
    }.Normalized();

    private void LoadReceiptDesign(RcptDes design)
    {
        design = design.Normalized();
        _elements.Clear();
        foreach (var e in design.Elements) _elements.Add(e);
        _itemCols.Clear();
        foreach (var c in design.ItemColumns) _itemCols.Add(c);
        _terms.Text = design.TermsText;
        _exchangeTerms.Text = design.ExchangeReturnTerms;
    }

    private async Task LoadTargetAsync()
    {
        try
        {
            var target = SelectedTarget;
            _extension.Text = target.Extension;
            DesignFolderSvc.EnsureSeeded();
            RefreshDesignChoice(target);
            var setup = await LoadPageSetupAsync(target);
            LoadSetupIntoForm(setup);
            var pos = target.Key == PrnTgts.PosReceipt.Key;
            _elementsGrid.IsEnabled = _colsGrid.IsEnabled = pos;
            BuildVarsTree();
            _terms.IsEnabled = _exchangeTerms.IsEnabled = pos;
            _addTextButton.IsEnabled = _addLineButton.IsEnabled = _addAutoButton.IsEnabled =
                _removeElButton.IsEnabled = _upElButton.IsEnabled = _downElButton.IsEnabled = pos;
            if (pos)
            {
                LoadReceiptDesign(await LoadReceiptDesignAsync() ?? new RcptDes { PageSetup = setup });
                RefreshReceiptPreview();
            }
            UpdateSummary();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private sealed record DesignChoice(string Display, PageSetup? Setup, string? FilePath)
    {
        public override string ToString() => Display;
    }

    /// <summary>Designer combo: the same designs the Print
    /// dropdown lists for this window type — saved company
    /// designs + Designs-folder files, default first.</summary>
    private void RefreshDesignChoice(PrnTgt target)
    {
        _loadingDesignChoice = true;
        try
        {
            var choices = new List<DesignChoice>
            {
                new(T("PrintDesigner.DefaultDesign"), null, null)
            };
            choices.AddRange(PrintSetSvc.ListTargetDesigns(target.Key)
                .Select(d => new DesignChoice(
                    d.IsDefault ? d.Name + " (" + T("PrintDesigner.DefaultDesign") + ")" : d.Name,
                    d.Setup, null)));
            choices.AddRange(DesignFolderSvc.ListDesigns(target)
                .Select(f => new DesignChoice(f.Name, null, f.Path)));
            _designChoice.ItemsSource = choices;
            _designChoice.SelectedIndex = 0;
        }
        finally
        {
            _loadingDesignChoice = false;
        }
    }

    private void OpenChosenDesign()
    {
        if (_loadingDesignChoice ||
            _designChoice.SelectedItem is not DesignChoice choice)
            return;
        var setup = choice.FilePath is not null
            ? DesignFolderSvc.LoadSetupForPrint(SelectedTarget, choice.FilePath)
            : choice.Setup;
        if (setup is not null)
            LoadSetupIntoForm(setup);
        _statusBar.Text = choice.Display;
    }

    private async Task<RcptDes?> LoadReceiptDesignAsync()
    {
        if (_companyId == Guid.Empty)
            return null;
        var items = await DocDesignRepo.ListAsync(_companyId, PrnTgts.PosReceipt.Key);
        var item = items.FirstOrDefault(i => i.IsDefault) ?? (items.Count > 0 ? items[0] : null);
        if (item is null)
            return null;
        var payload = await DocDesignRepo.LoadPayloadAsync(item.DesignID);
        return RcptDes.FromJson(payload);
    }

    private async Task<PageSetup> LoadPageSetupAsync(PrnTgt target)
    {
        if (_companyId == Guid.Empty)
            return PageSetup.Default();
        if (target.DocKindKey is { } kindKey)
        {
            var kind = DocDesignKinds.All.FirstOrDefault(k => DocDesignKinds.Key(k) == kindKey);
            var design = await DocDesignRepo.LoadDefaultAsync(
                _companyId, DocDesignKinds.DocumentKind(kind));
            return (design?.PageSetup ?? PageSetup.Default()).Normalized();
        }
        if (target.Key == PrnTgts.BarcodeLabel.Key)
        {
            var label = await LabelDesignRepo.LoadDefaultAsync(_companyId);
            if (label is null)
                return PageSetup.ForPaper(PageSetup.PaperLabelRoll);
            return new PageSetup
            {
                PaperKey = PageSetup.PaperLabelRoll,
                WidthMm = PageSetup.DipToMm(label.Width),
                HeightMm = PageSetup.DipToMm(label.Height),
                MarginTopMm = 2,
                MarginBottomMm = 2,
                MarginLeftMm = 2,
                MarginRightMm = 2,
                ShowPageNumbers = false,
                RepeatHeader = false,
                RepeatFooter = false,
                ThermalCut = label.CutAfterLabel,
                LabelColumns = label.RollColumns,
                LabelGapMm = label.GapMm
            }.Normalized();
        }
        if (target.Key == PrnTgts.CustomReport.Key)
            return PageSetup.Default();
        var stored = await DocDesignRepo.LoadPageSetupAsync(_companyId, target.Key);
        if (stored is not null)
            return stored;
        // POS receipts default to the 80 mm thermal roll until a
        // design is saved; POS reports default to A4.
        return target.Key == PrnTgts.PosReceipt.Key
            ? PageSetup.ForPaper(PageSetup.PaperThermal80)
            : PageSetup.Default();
    }

    private void LoadSetupIntoForm(PageSetup setup)
    {
        setup = (setup ?? PageSetup.Default()).Normalized();
        _paper.SelectedItem = setup.PaperKey;
        _pageWidthMm.Text = setup.WidthMm.ToString(CultureInfo.InvariantCulture);
        _pageHeightMm.Text = setup.HeightMm.ToString(CultureInfo.InvariantCulture);
        _landscape.IsChecked = setup.Landscape;
        _marginTopMm.Text = setup.MarginTopMm.ToString(CultureInfo.InvariantCulture);
        _marginBottomMm.Text = setup.MarginBottomMm.ToString(CultureInfo.InvariantCulture);
        _marginLeftMm.Text = setup.MarginLeftMm.ToString(CultureInfo.InvariantCulture);
        _marginRightMm.Text = setup.MarginRightMm.ToString(CultureInfo.InvariantCulture);
        _scalePercent.Text = setup.ScalePercent.ToString(CultureInfo.InvariantCulture);
        _copies.Text = setup.Copies.ToString(CultureInfo.InvariantCulture);
        _repeatHeader.IsChecked = setup.RepeatHeader;
        _repeatFooter.IsChecked = setup.RepeatFooter;
        _pageNumbers.IsChecked = setup.ShowPageNumbers;
        _thermalCut.IsChecked = setup.ThermalCut;
        _labelColumns.Text = setup.LabelColumns.ToString(CultureInfo.InvariantCulture);
        _labelGapMm.Text = setup.LabelGapMm.ToString(CultureInfo.InvariantCulture);
        _printer.Text = setup.PrinterName;
        _collate.IsChecked = setup.Collate;
        _separateJob.IsChecked = setup.SeparateJobPerCopy;
        _condition.SelectedItem = setup.PrintCondition;
        _pageType.SelectedItem = setup.PageType;
        _pageName.Text = setup.PageName;
        _direction.SelectedItem = setup.Direction;
        _rollPrinting.IsChecked = setup.RollPrinting;
        _designHeightMm.Text = setup.DesignHeightMm.ToString(CultureInfo.InvariantCulture);
        _widthCm.Text = (setup.WidthMm / 10.0).ToString("0.00", CultureInfo.InvariantCulture);
        _heightCm.Text = (setup.HeightMm / 10.0).ToString("0.00", CultureInfo.InvariantCulture);
        _backgroundBase64 = setup.BackgroundImageBase64;
        _background.Text = string.IsNullOrEmpty(_backgroundBase64) ? string.Empty : T("PrnDes.BackgroundSet");
    }

    private PageSetup SetupFromForm()
    {
        static double Num(TextBox box, double fallback)
            => double.TryParse(box.Text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var v)
                ? v
                : fallback;
        var setup = PageSetup.ForPaper(_paper.SelectedItem as string ?? PageSetup.PaperA4);
        setup.WidthMm = Num(_pageWidthMm, setup.WidthMm);
        setup.HeightMm = Num(_pageHeightMm, setup.HeightMm);
        if (setup.PaperKey is PageSetup.PaperA4 or PageSetup.PaperA5 or PageSetup.PaperA3 or
                PageSetup.PaperLetter or PageSetup.PaperLegal &&
            (Math.Abs(setup.WidthMm - PageSetup.ForPaper(setup.PaperKey).WidthMm) > 0.01 ||
             Math.Abs(setup.HeightMm - PageSetup.ForPaper(setup.PaperKey).HeightMm) > 0.01))
            setup.PaperKey = PageSetup.PaperCustom;
        setup.Landscape = _landscape.IsChecked == true;
        setup.MarginTopMm = Num(_marginTopMm, setup.MarginTopMm);
        setup.MarginBottomMm = Num(_marginBottomMm, setup.MarginBottomMm);
        setup.MarginLeftMm = Num(_marginLeftMm, setup.MarginLeftMm);
        setup.MarginRightMm = Num(_marginRightMm, setup.MarginRightMm);
        setup.ScalePercent = Num(_scalePercent, 100);
        setup.Copies = int.TryParse(_copies.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var copies)
            ? copies
            : 1;
        setup.RepeatHeader = _repeatHeader.IsChecked == true;
        setup.RepeatFooter = _repeatFooter.IsChecked == true;
        setup.ShowPageNumbers = _pageNumbers.IsChecked == true;
        setup.ThermalCut = _thermalCut.IsChecked == true;
        setup.LabelColumns = int.TryParse(_labelColumns.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var cols)
            ? cols
            : 1;
        setup.LabelGapMm = Num(_labelGapMm, setup.LabelGapMm);
        // Centimetre fields win when edited away from the mm size
        // (custom roll sizes are specified in cm, e.g. 7.20x28).
        var widthCm = Num(_widthCm, setup.WidthMm / 10.0);
        var heightCm = Num(_heightCm, setup.HeightMm / 10.0);
        if (Math.Abs(widthCm * 10.0 - setup.WidthMm) > 0.11 ||
            Math.Abs(heightCm * 10.0 - setup.HeightMm) > 0.11)
        {
            setup.WidthMm = widthCm * 10.0;
            setup.HeightMm = heightCm * 10.0;
            if (setup.PaperKey is PageSetup.PaperA4 or PageSetup.PaperA5 or PageSetup.PaperA3 or
                PageSetup.PaperLetter or PageSetup.PaperLegal or
                PageSetup.PaperThermal58 or PageSetup.PaperThermal80)
                setup.PaperKey = PageSetup.PaperCustom;
        }
        setup.PrinterName = _printer.Text.Trim();
        setup.Collate = _collate.IsChecked == true;
        setup.SeparateJobPerCopy = _separateJob.IsChecked == true;
        setup.PrintCondition = _condition.SelectedItem as string ?? "Always";
        setup.PageType = _pageType.SelectedItem as string ?? string.Empty;
        setup.PageName = _pageName.Text.Trim();
        setup.Direction = _direction.SelectedItem as string ?? "Auto";
        setup.RollPrinting = _rollPrinting.IsChecked == true;
        setup.DesignHeightMm = Num(_designHeightMm, 0);
        setup.BackgroundImageBase64 = _backgroundBase64;
        return setup.Normalized();
    }

    private void UpdateSummary()
    {
        var target = SelectedTarget;
        var setup = SetupFromForm();
        _summary.Text =
            $"{T(target.LangKey)}\n{target.Extension}\n" +
            $"{setup.PaperKey} · {setup.WidthMm:0.##}×{setup.HeightMm:0.##} mm " +
            $"({setup.SizeCm.WidthCm:0.00}×{setup.SizeCm.HeightCm:0.00} cm)" +
            (setup.Landscape ? " · Landscape" : " · Portrait") + "\n" +
            (string.IsNullOrWhiteSpace(setup.PageName) ? string.Empty : setup.PageName + "\n") +
            (string.IsNullOrWhiteSpace(setup.PrinterName) ? string.Empty : setup.PrinterName + "\n") +
            (target.Key == PrnTgts.CustomReport.Key ? T("PrnDes.ReportSurfaceNote") : T("PrnDes.SurfaceNote"));
    }

    private async Task SaveAsync()
    {
        try
        {
            if (!CanManage)
                throw new InvalidOperationException(T("PrnDes.PermissionDenied"));
            var target = SelectedTarget;
            var setup = SetupFromForm();
            await SavePageSetupAsync(target, setup);
            await AuditAsync(target, "save-page-setup");
            _statusBar.Text = T("PrnDes.Saved");
            UpdateSummary();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task SavePageSetupAsync(PrnTgt target, PageSetup setup)
    {
        if (target.DocKindKey is { } kindKey)
        {
            var kind = DocDesignKinds.All.FirstOrDefault(k => DocDesignKinds.Key(k) == kindKey);
            var items = await DocDesignRepo.ListAsync(_companyId, kindKey);
            var defaultItem = items.FirstOrDefault(i => i.IsDefault);
            DocDesign? design = null;
            if (defaultItem is not null)
            {
                var payload = await DocDesignRepo.LoadPayloadAsync(defaultItem.DesignID);
                design = payload is null ? null : DocDesign.FromJson(payload);
            }
            design ??= DocDesign.BuiltInDefault();
            design.PageSetup = setup;
            await DocDesignRepo.SaveAsync(
                _companyId, kindKey, design, makeDefault: true, defaultItem?.DesignID, UserId);
            return;
        }

        if (target.Key == PrnTgts.BarcodeLabel.Key)
        {
            var items = await LabelDesignRepo.ListAsync(_companyId);
            var defaultItem = items.FirstOrDefault(i => i.IsDefault);
            LabelDesign? label = null;
            if (defaultItem is not null)
            {
                var payload = await LabelDesignRepo.LoadPayloadAsync(defaultItem.DesignID);
                label = payload is null ? null : LabelDesign.FromJson(payload);
            }
            label ??= new LabelDesign { Name = T("PrnDes.DefaultLabelName") };
            label.Width = PageSetup.MmToDip(setup.WidthMm);
            label.Height = PageSetup.MmToDip(setup.HeightMm);
            label.RollColumns = setup.LabelColumns;
            label.GapMm = setup.LabelGapMm;
            label.CutAfterLabel = setup.ThermalCut;
            await LabelDesignRepo.SaveAsync(
                _companyId, label, makeDefault: true, defaultItem?.DesignID, UserId);
            return;
        }

        if (target.Key == PrnTgts.CustomReport.Key)
        {
            // Report page setup is stored per report definition;
            // the report surface owns that save.
            OpenSurface();
            return;
        }

        if (target.Key == PrnTgts.PosReceipt.Key)
        {
            await DocDesignRepo.SaveReceiptDesignAsync(_companyId, ReceiptDesignFromForm(), UserId);
            return;
        }
        await DocDesignRepo.SavePageSetupAsync(_companyId, target.Key, setup, UserId);
    }

    private void OpenSurface()
    {
        try
        {
            var target = SelectedTarget;
            Window surface = target.DocKindKey is not null
                ? new InvDesWin()
                : target.Key switch
                {
                    "BARCODE_LABEL" => new BcdDesWin(),
                    // POS surfaces: the receipt reprint window and
                    // the POS report windows are the live preview /
                    // print paths for these design targets.
                    "POS_RECEIPT" => new PosSalesWin(),
                    "POS_CASH_REPORT" => new PosCashRptWin(),
                    "POS_PERFORMANCE_REPORT" => new PosPerfRptWin(),
                    "POS_SESSION_REPORT" => new PosZReportWin(),
                    _ => new CustomReportsWin()
                };
            WindowActivator.Show(surface, this);
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task ExportAsync()
    {
        try
        {
            var target = SelectedTarget;
            if (target.Key == PrnTgts.CustomReport.Key)
            {
                OpenSurface();
                return;
            }
            var (name, payload) = await ExportPayloadAsync(target);
            var dialog = new SaveFileDialog
            {
                Filter = DesignFileSvc.FilterForTarget(target),
                DefaultExt = target.Extension,
                AddExtension = true,
                OverwritePrompt = true,
                FileName = name + target.Extension,
                InitialDirectory = DesignFolderSvc.FolderFor(target)
            };
            if (dialog.ShowDialog(this) != true)
                return;
            if (!DesignFileSvc.ExportForTarget(dialog.FileName, target, name, payload))
                throw new InvalidOperationException(T("PrnDes.ExportFailed"));
            _statusBar.Text = T("PrnDes.Exported");
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task<(string Name, string Payload)> ExportPayloadAsync(PrnTgt target)
    {
        var setup = SetupFromForm();
        if (target.DocKindKey is { } kindKey)
        {
            var kind = DocDesignKinds.All.FirstOrDefault(k => DocDesignKinds.Key(k) == kindKey);
            var design = await DocDesignRepo.LoadDefaultAsync(
                _companyId, DocDesignKinds.DocumentKind(kind)) ?? DocDesign.BuiltInDefault();
            design.PageSetup = setup;
            return (design.Name, design.ToJson());
        }
        if (target.Key == PrnTgts.BarcodeLabel.Key)
        {
            var label = await LabelDesignRepo.LoadDefaultAsync(_companyId)
                        ?? new LabelDesign { Name = T("PrnDes.DefaultLabelName") };
            label.Width = PageSetup.MmToDip(setup.WidthMm);
            label.Height = PageSetup.MmToDip(setup.HeightMm);
            label.RollColumns = setup.LabelColumns;
            label.GapMm = setup.LabelGapMm;
            label.CutAfterLabel = setup.ThermalCut;
            return (label.Name, label.ToJson());
        }
        if (target.Key == PrnTgts.PosReceipt.Key)
        {
            var receipt = ReceiptDesignFromForm();
            return (receipt.Name, receipt.ToJson());
        }
        return (target.Key, setup.ToJson());
    }

    private async Task ImportAsync()
    {
        try
        {
            if (!CanManage)
                throw new InvalidOperationException(T("PrnDes.PermissionDenied"));
            var target = SelectedTarget;
            if (target.Key == PrnTgts.CustomReport.Key)
            {
                OpenSurface();
                return;
            }
            var dialog = new OpenFileDialog
            {
                Filter = DesignFileSvc.FilterForTarget(target),
                InitialDirectory = DesignFolderSvc.FolderFor(target)
            };
            if (dialog.ShowDialog(this) != true)
                return;
            var json = DesignFileSvc.ImportForTarget(dialog.FileName, target, out var designName);
            if (json is null)
                throw new InvalidOperationException(T("PrnDes.ImportFailed"));
            await ImportPayloadAsync(target, json, designName);
            await AuditAsync(target, "import-design");
            _statusBar.Text = T("PrnDes.Imported");
            await LoadTargetAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task ImportPayloadAsync(PrnTgt target, string json, string designName)
    {
        if (target.DocKindKey is { } kindKey)
        {
            var design = DocDesign.FromJson(json)
                         ?? throw new InvalidOperationException(T("PrnDes.ImportFailed"));
            if (!string.IsNullOrWhiteSpace(designName))
                design.Name = designName;
            await DocDesignRepo.SaveAsync(
                _companyId, kindKey, design, makeDefault: false, existingId: null, UserId);
            return;
        }
        if (target.Key == PrnTgts.BarcodeLabel.Key)
        {
            var label = LabelDesign.FromJson(json)
                        ?? throw new InvalidOperationException(T("PrnDes.ImportFailed"));
            if (!string.IsNullOrWhiteSpace(designName))
                label.Name = designName;
            await LabelDesignRepo.SaveAsync(
                _companyId, label, makeDefault: false, existingId: null, UserId);
            return;
        }
        if (target.Key == PrnTgts.PosReceipt.Key)
        {
            var receipt = RcptDes.FromJson(json)
                          ?? throw new InvalidOperationException(T("PrnDes.ImportFailed"));
            if (!string.IsNullOrWhiteSpace(designName))
                receipt.Name = designName;
            await DocDesignRepo.SaveReceiptDesignAsync(_companyId, receipt, UserId);
            return;
        }
        var setup = PageSetup.FromJson(json)
                    ?? throw new InvalidOperationException(T("PrnDes.ImportFailed"));
        await DocDesignRepo.SavePageSetupAsync(_companyId, target.Key, setup, UserId);
    }

    private static async Task AuditAsync(PrnTgt target, string action)
    {
        await SecurityAuditLog.WriteAsync(
            CurrentCompanyCode,
            AppState.CurrentUser?.Id,
            AppState.CurrentUser?.Username ?? Environment.UserName,
            SecurityAuditLog.PrintDesignSaved,
            $"target={target.Key};action={action}");
    }
}
