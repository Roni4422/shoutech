using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Application.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Salary structures (Build HR 065, design section 3.5): the component
/// catalog (earnings / deductions / employer contributions — fixed or
/// % formulas, rates in DATA, never hardcoded law), structure editing
/// with per-line GL account mapping, and designation-default
/// assignments. Employee assignments live on the employee card.
/// </summary>
public sealed class HrStructureWin : BaseWin
{
    protected override string? ScheduleTintName => "Alder";

    private readonly HrService? _service;
    private readonly List<HrSalaryComponent> _components = new();
    private readonly List<HrSalaryStructure> _structures = new();
    private readonly List<HrStructureLine> _editLines = new();
    private readonly List<HrDesignation> _designations = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly TextBlock _componentsHeader = new();
    private readonly TextBlock _structuresHeader = new();
    private readonly TextBlock _assignmentsHeader = new();
    private readonly DataGrid _componentsGrid = new();
    private readonly DataGrid _structuresGrid = new();
    private readonly DataGrid _linesGrid = new();
    private readonly DataGrid _assignmentsGrid = new();
    private readonly TextBlock _statusBar = new();

    private readonly TextBox _compCode = new();
    private readonly TextBox _compName = new();
    private readonly ComboBox _compKind = new();
    private readonly ComboBox _compCalc = new();
    private readonly TextBox _compAmount = new();
    private readonly TextBox _compPercent = new();
    private readonly TextBox _compFormula = new();
    private readonly ComboBox _compSlab = new();
    private readonly Button _compNewButton = new();
    private readonly Button _compSaveButton = new();
    private readonly Button _compDeleteButton = new();

    private readonly TextBox _structCode = new();
    private readonly TextBox _structName = new();
    private readonly ComboBox _lineComponent = new();
    private readonly ComboBox _lineCalc = new();
    private readonly TextBox _lineAmount = new();
    private readonly TextBox _linePercent = new();
    private readonly TextBox _lineAccount = new();
    private readonly TextBox _lineFormula = new();
    private readonly ComboBox _lineSlab = new();
    private readonly Button _lineAddButton = new();
    private readonly Button _lineRemoveButton = new();
    private readonly Button _structNewButton = new();
    private readonly Button _structSaveButton = new();
    private readonly Button _structDeleteButton = new();

    private readonly ComboBox _assignDesignation = new();
    private readonly ComboBox _assignStructure = new();
    private readonly TextBox _assignBase = new();
    private readonly DatePicker _assignFrom = new();
    private readonly Button _assignButton = new();
    private readonly Button _deactivateButton = new();
    private readonly Button _refreshButton = new();
    private readonly Button _closeButton = new();

    private readonly List<HrTaxSlabTable> _slabs = new();
    private readonly List<HrTaxSlabBand> _editBands = new();
    private readonly TextBlock _slabsHeader = new();
    private readonly DataGrid _slabsGrid = new();
    private readonly DataGrid _bandsGrid = new();
    private readonly TextBox _slabCode = new();
    private readonly TextBox _slabName = new();
    private readonly TextBox _bandFrom = new();
    private readonly TextBox _bandTo = new();
    private readonly TextBox _bandRate = new();
    private readonly Button _bandAddButton = new();
    private readonly Button _bandRemoveButton = new();
    private readonly Button _slabNewButton = new();
    private readonly Button _slabSaveButton = new();
    private readonly Button _slabDeleteButton = new();
    private readonly ComboBox _divisorMode = new();
    private readonly TextBox _customDivisor = new();
    private readonly TextBox _eosTier1Years = new();
    private readonly TextBox _eosTier1Days = new();
    private readonly TextBox _eosTier2Days = new();
    private readonly ComboBox _eosWageBasis = new();
    private readonly TextBox _eosExpenseAccount = new();
    private readonly TextBox _eosPayableAccount = new();
    private readonly TextBlock _eosHint = new();
    private readonly Button _settingsSaveButton = new();

    private Guid? _selectedComponentId;
    private Guid? _selectedStructureId;
    private Guid? _selectedAssignmentId;
    private Guid? _selectedSlabId;

    public HrStructureWin()
    {
        _service = AppHost.Hr;
        Width = 1180; Height = 700; MinWidth = 660; MinHeight = 360;
        _compKind.ItemsSource = HrComponentKinds.All;
        _compKind.SelectedItem = HrComponentKinds.Earning;
        _compCalc.ItemsSource = HrCalcTypes.All;
        _compCalc.SelectedItem = HrCalcTypes.Fixed;
        _lineCalc.ItemsSource = HrCalcTypes.All;
        _lineCalc.SelectedItem = HrCalcTypes.Fixed;
        _compSlab.DisplayMemberPath = nameof(HrTaxSlabTable.DisplayName);
        _lineSlab.DisplayMemberPath = nameof(HrTaxSlabTable.DisplayName);
        _divisorMode.ItemsSource = HrDivisorModes.All;
        _divisorMode.SelectedItem = HrDivisorModes.Fixed30;
        _eosWageBasis.ItemsSource = HrEosWageBases.All;
        _eosWageBasis.SelectedItem = HrEosWageBases.BaseSalary;
        _lineComponent.DisplayMemberPath = nameof(HrSalaryComponent.DisplayName);
        _assignDesignation.DisplayMemberPath = nameof(HrDesignation.DisplayName);
        _assignStructure.DisplayMemberPath = nameof(HrSalaryStructure.DisplayName);
        _assignFrom.SelectedDate = DateTime.Today;
        BuildUi();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Hr.PayrollView))
        {
            MessageBox.Show(this, T("Hr.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        await RefreshAsync();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12) };
        root.Children.Add(HrWinUtil.StatusBar(_statusBar));
        foreach (var (button, key) in new[]
        {
            (_compNewButton, "Common.New"), (_compSaveButton, "Common.Save"), (_compDeleteButton, "Common.Delete"),
            (_lineAddButton, "Hr.AddLine"), (_lineRemoveButton, "Hr.RemoveLine"),
            (_structNewButton, "Common.New"), (_structSaveButton, "Common.Save"), (_structDeleteButton, "Common.Delete"),
            (_assignButton, "Hr.Assign"), (_deactivateButton, "Hr.Deactivate"),
            (_bandAddButton, "Hr.AddLine"), (_bandRemoveButton, "Hr.RemoveLine"),
            (_slabNewButton, "Common.New"), (_slabSaveButton, "Common.Save"), (_slabDeleteButton, "Common.Delete"),
            (_settingsSaveButton, "Hr.SaveSettings"),
            (_refreshButton, "Common.Refresh"), (_closeButton, "Common.Close")
        })
            HrWinUtil.StyleButton(button, key);
        _compNewButton.Click += (_, _) =>
        {
            _selectedComponentId = null; _componentsGrid.SelectedItem = null;
            _compCode.Text = string.Empty; _compName.Text = string.Empty;
            _compAmount.Text = string.Empty; _compPercent.Text = string.Empty;
            _compFormula.Text = string.Empty; _compSlab.SelectedItem = null;
            _compCode.Focus();
        };
        _structNewButton.Click += (_, _) =>
        {
            _selectedStructureId = null; _structuresGrid.SelectedItem = null;
            _structCode.Text = string.Empty; _structName.Text = string.Empty;
            _editLines.Clear(); _linesGrid.ItemsSource = null; _linesGrid.ItemsSource = _editLines;
            _structCode.Focus();
        };
        _slabNewButton.Click += (_, _) =>
        {
            _selectedSlabId = null; _slabsGrid.SelectedItem = null;
            _slabCode.Text = string.Empty; _slabName.Text = string.Empty;
            _editBands.Clear(); _bandsGrid.ItemsSource = null; _bandsGrid.ItemsSource = _editBands;
            _slabCode.Focus();
        };
        F2Ui.OnEnter(_compCode, () => F2Ui.JumpToMatch(_componentsGrid, _components, _compCode.Text,
            c => $"{c.Code} {c.NameEn}"));
        F2Ui.OnEnter(_structCode, () => F2Ui.JumpToMatch(_structuresGrid, _structures, _structCode.Text,
            s => $"{s.Code} {s.NameEn}"));
        F2Ui.OnEnter(_slabCode, () => F2Ui.JumpToMatch(_slabsGrid, _slabs, _slabCode.Text,
            s => $"{s.Code} {s.NameEn}"));
        _compSaveButton.Click += async (_, _) => await SaveComponentAsync();
        _compDeleteButton.Click += async (_, _) => await DeleteComponentAsync();
        _lineAddButton.Click += (_, _) => AddLine();
        _lineRemoveButton.Click += (_, _) => RemoveLine();
        _structSaveButton.Click += async (_, _) => await SaveStructureAsync();
        _structDeleteButton.Click += async (_, _) => await DeleteStructureAsync();
        _bandAddButton.Click += (_, _) => AddBand();
        _bandRemoveButton.Click += (_, _) => RemoveBand();
        _slabSaveButton.Click += async (_, _) => await SaveSlabAsync();
        _slabDeleteButton.Click += async (_, _) => await DeleteSlabAsync();
        _settingsSaveButton.Click += async (_, _) => await SaveSettingsAsync();
        _assignButton.Click += async (_, _) => await AssignDesignationAsync();
        _deactivateButton.Click += async (_, _) => await DeactivateAsync();
        _refreshButton.Click += async (_, _) => await RefreshAsync();
        _closeButton.Click += (_, _) => Close();
        root.Children.Add(HrWinUtil.BottomBar(_refreshButton, _closeButton));

        var sections = new Grid();
        sections.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sections.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.3, GridUnitType.Star) });
        sections.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        sections.RowDefinitions.Add(new RowDefinition { Height = new GridLength(0.8, GridUnitType.Star) });

        // ---- Components
        var compPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _componentsHeader.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(_componentsHeader, Dock.Top);
        compPanel.Children.Add(_componentsHeader);
        var compBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _compCode.MinWidth = 90; _compName.MinWidth = 150; _compName.Margin = new Thickness(8, 0, 0, 0);
        _compKind.Margin = new Thickness(8, 0, 0, 0); _compCalc.Margin = new Thickness(8, 0, 0, 0);
        _compAmount.MinWidth = 70; _compAmount.Margin = new Thickness(8, 0, 0, 0);
        _compPercent.MinWidth = 60; _compPercent.Margin = new Thickness(8, 0, 0, 0);
        _compFormula.MinWidth = 220; _compFormula.Margin = new Thickness(8, 0, 0, 0);
        _compSlab.MinWidth = 170; _compSlab.Margin = new Thickness(8, 0, 0, 0);
        compBar.Children.Add(_compCode); compBar.Children.Add(_compName); compBar.Children.Add(_compKind);
        compBar.Children.Add(_compCalc); compBar.Children.Add(_compAmount); compBar.Children.Add(_compPercent);
        compBar.Children.Add(_compFormula); compBar.Children.Add(_compSlab);
        compBar.Children.Add(_compNewButton); compBar.Children.Add(_compSaveButton); compBar.Children.Add(_compDeleteButton);
        DockPanel.SetDock(compBar, Dock.Bottom);
        compPanel.Children.Add(compBar);
        HrWinUtil.ConfigureGrid(_componentsGrid);
        _componentsGrid.Columns.Add(TextCol("Hr.Code", nameof(HrSalaryComponent.Code), 100));
        _componentsGrid.Columns.Add(TextCol("Hr.Col.Name", nameof(HrSalaryComponent.NameEn), 200));
        _componentsGrid.Columns.Add(TextCol("Hr.Col.Kind", nameof(HrSalaryComponent.Kind), 100));
        _componentsGrid.Columns.Add(TextCol("Hr.CalcType", nameof(HrSalaryComponent.DefaultCalcType), 110));
        _componentsGrid.Columns.Add(TextCol("Hr.Formula", nameof(HrSalaryComponent.DefaultFormula), 260));
        _componentsGrid.SelectionChanged += (_, _) =>
        {
            if (_componentsGrid.SelectedItem is not HrSalaryComponent c) return;
            _selectedComponentId = c.Id;
            _compCode.Text = c.Code; _compName.Text = c.NameEn;
            _compKind.SelectedItem = c.Kind; _compCalc.SelectedItem = c.DefaultCalcType;
            _compAmount.Text = c.DefaultAmount.ToString(CultureInfo.InvariantCulture);
            _compPercent.Text = c.DefaultPercent.ToString(CultureInfo.InvariantCulture);
            _compFormula.Text = c.DefaultFormula ?? string.Empty;
            _compSlab.SelectedItem = _slabs.FirstOrDefault(s => s.Id == c.DefaultSlabTableId);
        };
        compPanel.Children.Add(_componentsGrid);
        Grid.SetRow(compPanel, 0);
        sections.Children.Add(compPanel);

        // ---- Structures + lines
        var structPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _structuresHeader.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(_structuresHeader, Dock.Top);
        structPanel.Children.Add(_structuresHeader);
        var structBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _structCode.MinWidth = 90; _structName.MinWidth = 150; _structName.Margin = new Thickness(8, 0, 0, 0);
        structBar.Children.Add(_structCode); structBar.Children.Add(_structName);
        structBar.Children.Add(_structNewButton); structBar.Children.Add(_structSaveButton); structBar.Children.Add(_structDeleteButton);
        DockPanel.SetDock(structBar, Dock.Bottom);
        structPanel.Children.Add(structBar);
        var lineBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _lineComponent.MinWidth = 180;
        _lineCalc.Margin = new Thickness(8, 0, 0, 0);
        _lineAmount.MinWidth = 70; _lineAmount.Margin = new Thickness(8, 0, 0, 0);
        _linePercent.MinWidth = 60; _linePercent.Margin = new Thickness(8, 0, 0, 0);
        _lineAccount.MinWidth = 70; _lineAccount.Margin = new Thickness(8, 0, 0, 0);
        _lineFormula.MinWidth = 220; _lineFormula.Margin = new Thickness(8, 0, 0, 0);
        _lineSlab.MinWidth = 170; _lineSlab.Margin = new Thickness(8, 0, 0, 0);
        lineBar.Children.Add(_lineComponent); lineBar.Children.Add(_lineCalc); lineBar.Children.Add(_lineAmount);
        lineBar.Children.Add(_linePercent); lineBar.Children.Add(_lineAccount);
        lineBar.Children.Add(_lineFormula); lineBar.Children.Add(_lineSlab);
        lineBar.Children.Add(_lineAddButton); lineBar.Children.Add(_lineRemoveButton);
        DockPanel.SetDock(lineBar, Dock.Bottom);
        structPanel.Children.Add(lineBar);
        var structContent = new Grid();
        structContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        structContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        HrWinUtil.ConfigureGrid(_structuresGrid);
        _structuresGrid.Columns.Add(TextCol("Hr.Code", nameof(HrSalaryStructure.Code), 90));
        _structuresGrid.Columns.Add(TextCol("Hr.Col.Name", nameof(HrSalaryStructure.NameEn), 160));
        _structuresGrid.SelectionChanged += (_, _) => OnStructureSelected();
        Grid.SetColumn(_structuresGrid, 0);
        structContent.Children.Add(_structuresGrid);
        HrWinUtil.ConfigureGrid(_linesGrid);
        _linesGrid.Columns.Add(TextCol("Hr.Col.Component", nameof(HrStructureLine.ComponentCode), 110));
        _linesGrid.Columns.Add(TextCol("Hr.Col.Kind", nameof(HrStructureLine.Kind), 90));
        _linesGrid.Columns.Add(TextCol("Hr.CalcType", nameof(HrStructureLine.CalcType), 110));
        _linesGrid.Columns.Add(TextCol("Hr.Col.Amount", nameof(HrStructureLine.Amount), 80));
        _linesGrid.Columns.Add(TextCol("Hr.Percent", nameof(HrStructureLine.Percent), 70));
        _linesGrid.Columns.Add(TextCol("Hr.Formula", nameof(HrStructureLine.Formula), 240));
        _linesGrid.Columns.Add(TextCol("Hr.SlabTable", nameof(HrStructureLine.SlabTableCode), 110));
        _linesGrid.Columns.Add(TextCol("Hr.Account", nameof(HrStructureLine.AccountCode), 80));
        Grid.SetColumn(_linesGrid, 1);
        structContent.Children.Add(_linesGrid);
        structPanel.Children.Add(structContent);
        Grid.SetRow(structPanel, 1);
        sections.Children.Add(structPanel);

        // ---- Slab tables + payroll settings
        var slabPanel = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        _slabsHeader.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(_slabsHeader, Dock.Top);
        slabPanel.Children.Add(_slabsHeader);
        var settingsBar = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        _divisorMode.MinWidth = 150;
        _customDivisor.MinWidth = 70; _customDivisor.Margin = new Thickness(8, 0, 0, 0);
        foreach (var box in new[] { _eosTier1Years, _eosTier1Days, _eosTier2Days, _eosExpenseAccount, _eosPayableAccount })
        {
            box.MinWidth = 70; box.Margin = new Thickness(8, 0, 0, 0);
        }
        _eosWageBasis.MinWidth = 130; _eosWageBasis.Margin = new Thickness(8, 0, 0, 0);
        _eosHint.Margin = new Thickness(8, 0, 0, 0);
        _eosHint.VerticalAlignment = VerticalAlignment.Center;
        settingsBar.Children.Add(_divisorMode); settingsBar.Children.Add(_customDivisor);
        settingsBar.Children.Add(_eosTier1Years); settingsBar.Children.Add(_eosTier1Days);
        settingsBar.Children.Add(_eosTier2Days); settingsBar.Children.Add(_eosWageBasis);
        settingsBar.Children.Add(_eosExpenseAccount); settingsBar.Children.Add(_eosPayableAccount);
        settingsBar.Children.Add(_settingsSaveButton); settingsBar.Children.Add(_eosHint);
        DockPanel.SetDock(settingsBar, Dock.Bottom);
        slabPanel.Children.Add(settingsBar);
        var slabBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _slabCode.MinWidth = 90; _slabName.MinWidth = 170; _slabName.Margin = new Thickness(8, 0, 0, 0);
        _bandFrom.MinWidth = 80; _bandFrom.Margin = new Thickness(8, 0, 0, 0);
        _bandTo.MinWidth = 80; _bandTo.Margin = new Thickness(8, 0, 0, 0);
        _bandRate.MinWidth = 70; _bandRate.Margin = new Thickness(8, 0, 0, 0);
        slabBar.Children.Add(_slabCode); slabBar.Children.Add(_slabName);
        slabBar.Children.Add(_bandFrom); slabBar.Children.Add(_bandTo); slabBar.Children.Add(_bandRate);
        slabBar.Children.Add(_bandAddButton); slabBar.Children.Add(_bandRemoveButton);
        slabBar.Children.Add(_slabNewButton); slabBar.Children.Add(_slabSaveButton); slabBar.Children.Add(_slabDeleteButton);
        DockPanel.SetDock(slabBar, Dock.Bottom);
        slabPanel.Children.Add(slabBar);
        var slabContent = new Grid();
        slabContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        slabContent.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
        HrWinUtil.ConfigureGrid(_slabsGrid);
        _slabsGrid.Columns.Add(TextCol("Hr.Code", nameof(HrTaxSlabTable.Code), 90));
        _slabsGrid.Columns.Add(TextCol("Hr.Col.Name", nameof(HrTaxSlabTable.NameEn), 180));
        _slabsGrid.SelectionChanged += (_, _) => OnSlabSelected();
        Grid.SetColumn(_slabsGrid, 0);
        slabContent.Children.Add(_slabsGrid);
        HrWinUtil.ConfigureGrid(_bandsGrid);
        _bandsGrid.Columns.Add(TextCol("Hr.BandFrom", nameof(HrTaxSlabBand.FromAmount), 100));
        _bandsGrid.Columns.Add(TextCol("Hr.BandTo", nameof(HrTaxSlabBand.ToAmount), 100));
        _bandsGrid.Columns.Add(TextCol("Hr.Percent", nameof(HrTaxSlabBand.RatePercent), 90));
        Grid.SetColumn(_bandsGrid, 1);
        slabContent.Children.Add(_bandsGrid);
        slabPanel.Children.Add(slabContent);
        Grid.SetRow(slabPanel, 2);
        sections.Children.Add(slabPanel);

        // ---- Designation assignments
        var assignPanel = new DockPanel();
        _assignmentsHeader.FontWeight = FontWeights.SemiBold;
        DockPanel.SetDock(_assignmentsHeader, Dock.Top);
        assignPanel.Children.Add(_assignmentsHeader);
        var assignBar = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
        _assignDesignation.MinWidth = 170; _assignStructure.MinWidth = 170; _assignStructure.Margin = new Thickness(8, 0, 0, 0);
        _assignBase.MinWidth = 80; _assignBase.Margin = new Thickness(8, 0, 0, 0);
        _assignFrom.Margin = new Thickness(8, 0, 0, 0);
        assignBar.Children.Add(_assignDesignation); assignBar.Children.Add(_assignStructure);
        assignBar.Children.Add(_assignBase); assignBar.Children.Add(_assignFrom);
        assignBar.Children.Add(_assignButton); assignBar.Children.Add(_deactivateButton);
        DockPanel.SetDock(assignBar, Dock.Bottom);
        assignPanel.Children.Add(assignBar);
        HrWinUtil.ConfigureGrid(_assignmentsGrid);
        _assignmentsGrid.Columns.Add(TextCol("Hr.Col.Designation", "DesignationId", 110));
        _assignmentsGrid.Columns.Add(TextCol("Hr.Structures", nameof(HrSalaryAssignment.StructureCode), 110));
        _assignmentsGrid.Columns.Add(TextCol("Hr.BaseSalary", nameof(HrSalaryAssignment.BaseSalary), 90));
        _assignmentsGrid.Columns.Add(TextCol("Hr.FromDate", nameof(HrSalaryAssignment.FromDate), 95));
        _assignmentsGrid.Columns.Add(TextCol("Hr.Col.Status", nameof(HrSalaryAssignment.IsActive), 70));
        _assignmentsGrid.SelectionChanged += (_, _) =>
        {
            if (_assignmentsGrid.SelectedItem is HrSalaryAssignment a) _selectedAssignmentId = a.Id;
        };
        assignPanel.Children.Add(_assignmentsGrid);
        Grid.SetRow(assignPanel, 3);
        sections.Children.Add(assignPanel);

        root.Children.Add(sections);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("Hr.StructuresTitle");
        _componentsHeader.Text = T("Hr.Components");
        _structuresHeader.Text = T("Hr.Structures");
        _assignmentsHeader.Text = T("Hr.Assignments");
        _slabsHeader.Text = T("Hr.SlabTables");
        _eosTier1Years.ToolTip = T("Hr.EosTier1Years");
        _eosTier1Days.ToolTip = T("Hr.EosTier1Days");
        _eosTier2Days.ToolTip = T("Hr.EosTier2Days");
        _eosWageBasis.ToolTip = T("Hr.EosWageBasis");
        _eosExpenseAccount.ToolTip = T("Hr.EosExpenseAccount");
        _eosPayableAccount.ToolTip = T("Hr.EosPayableAccount");
        _eosHint.Text = T("Hr.EosSettingsHint");
        foreach (var (column, key) in _headers) column.Header = T(key);
        foreach (var b in new[] { _compNewButton, _compSaveButton, _compDeleteButton, _lineAddButton, _lineRemoveButton, _structNewButton, _structSaveButton, _structDeleteButton, _assignButton, _deactivateButton, _bandAddButton, _bandRemoveButton, _slabNewButton, _slabSaveButton, _slabDeleteButton, _settingsSaveButton, _refreshButton, _closeButton })
            if (b.Tag is string key) b.Content = T(key);
    }

    private async Task RefreshAsync()
    {
        try
        {
            if (_service is null) { _statusBar.Text = T("Hr.ServiceUnavailable"); return; }
            var components = await _service.GetComponentsAsync(CurrentCompanyCode);
            _components.Clear(); _components.AddRange(components);
            _componentsGrid.ItemsSource = null; _componentsGrid.ItemsSource = _components;
            _lineComponent.ItemsSource = _components;
            var structures = await _service.GetStructuresAsync(CurrentCompanyCode);
            _structures.Clear(); _structures.AddRange(structures);
            _structuresGrid.ItemsSource = null; _structuresGrid.ItemsSource = _structures;
            _assignStructure.ItemsSource = _structures;
            var designations = await _service.GetDesignationsAsync(CurrentCompanyCode);
            _designations.Clear(); _designations.AddRange(designations);
            _assignDesignation.ItemsSource = _designations;
            var slabs = await _service.GetSlabTablesAsync(CurrentCompanyCode);
            _slabs.Clear(); _slabs.AddRange(slabs);
            _slabsGrid.ItemsSource = null; _slabsGrid.ItemsSource = _slabs;
            _compSlab.ItemsSource = _slabs; _lineSlab.ItemsSource = _slabs;
            var settings = await _service.GetPayrollSettingsAsync(CurrentCompanyCode);
            _divisorMode.SelectedItem = settings.DivisorMode;
            _customDivisor.Text = settings.CustomDivisor.ToString(CultureInfo.InvariantCulture);
            var firstTier = settings.EosTiers.OrderBy(t => t.FromYears).FirstOrDefault();
            var lastTier = settings.EosTiers.OrderBy(t => t.FromYears).LastOrDefault();
            _eosTier1Years.Text = (firstTier?.ToYears ?? 0m).ToString(CultureInfo.InvariantCulture);
            _eosTier1Days.Text = (firstTier?.DaysPerYear ?? 0m).ToString(CultureInfo.InvariantCulture);
            _eosTier2Days.Text = (lastTier?.DaysPerYear ?? 0m).ToString(CultureInfo.InvariantCulture);
            _eosWageBasis.SelectedItem = settings.EosWageBasis;
            _eosExpenseAccount.Text = settings.EosExpenseAccount;
            _eosPayableAccount.Text = settings.EosPayableAccount;
            var assignments = await _service.GetAssignmentsAsync(CurrentCompanyCode);
            _assignmentsGrid.ItemsSource = null;
            _assignmentsGrid.ItemsSource = assignments.Where(a => a.DesignationId is not null).ToList();
            _statusBar.Text = Tf("Hr.StatusLine", _structures.Count);
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.RefreshAsync"); }
    }

    private void OnStructureSelected()
    {
        if (_structuresGrid.SelectedItem is not HrSalaryStructure s) return;
        _selectedStructureId = s.Id;
        _structCode.Text = s.Code; _structName.Text = s.NameEn;
        _editLines.Clear();
        _editLines.AddRange(s.Lines);
        _linesGrid.ItemsSource = null; _linesGrid.ItemsSource = _editLines;
    }

    private async Task SaveComponentAsync()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Hr.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            var c = _selectedComponentId is Guid id ? _components.FirstOrDefault(x => x.Id == id) ?? new HrSalaryComponent() : new HrSalaryComponent();
            c.Code = _compCode.Text.Trim(); c.NameEn = _compName.Text.Trim();
            c.Kind = _compKind.SelectedItem as string ?? HrComponentKinds.Earning;
            c.DefaultCalcType = _compCalc.SelectedItem as string ?? HrCalcTypes.Fixed;
            c.DefaultAmount = ParseDecimal(_compAmount.Text);
            c.DefaultPercent = ParseDecimal(_compPercent.Text);
            c.DefaultFormula = HrWinUtil.NullIfBlank(_compFormula.Text);
            c.DefaultSlabTableId = (_compSlab.SelectedItem as HrTaxSlabTable)?.Id;
            await _service.SaveComponentAsync(CurrentCompanyCode, c, CurrentUserId);
            _selectedComponentId = c.Id;
            _statusBar.Text = T("Hr.Saved");
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.SaveComponentAsync"); }
    }

    private async Task DeleteComponentAsync()
    {
        try
        {
            if (_service is null || _selectedComponentId is not Guid id) throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            await _service.DeleteComponentAsync(CurrentCompanyCode, id, CurrentUserId);
            _selectedComponentId = null;
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.DeleteComponentAsync"); }
    }

    private void AddLine()
    {
        try
        {
            if (_lineComponent.SelectedItem is not HrSalaryComponent component) throw new InvalidOperationException(T("Hr.SelectRecord"));
            var slab = _lineSlab.SelectedItem as HrTaxSlabTable
                ?? _slabs.FirstOrDefault(s => s.Id == component.DefaultSlabTableId);
            _editLines.Add(new HrStructureLine
            {
                ComponentId = component.Id, ComponentCode = component.Code,
                ComponentName = component.NameEn, Kind = component.Kind,
                CalcType = _lineCalc.SelectedItem as string ?? component.DefaultCalcType,
                Amount = ParseDecimal(_lineAmount.Text), Percent = ParseDecimal(_linePercent.Text),
                Formula = HrWinUtil.NullIfBlank(_lineFormula.Text) ?? component.DefaultFormula,
                SlabTableId = slab?.Id, SlabTableCode = slab?.Code,
                AccountCode = HrWinUtil.NullIfBlank(_lineAccount.Text), IsActive = true
            });
            _linesGrid.ItemsSource = null; _linesGrid.ItemsSource = _editLines;
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.AddLine"); }
    }

    private void RemoveLine()
    {
        if (_linesGrid.SelectedItem is HrStructureLine line)
        {
            _editLines.Remove(line);
            _linesGrid.ItemsSource = null; _linesGrid.ItemsSource = _editLines;
        }
    }

    private async Task SaveStructureAsync()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Hr.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            var s = _selectedStructureId is Guid id ? _structures.FirstOrDefault(x => x.Id == id) ?? new HrSalaryStructure() : new HrSalaryStructure();
            s.Code = _structCode.Text.Trim(); s.NameEn = _structName.Text.Trim();
            s.Lines = _editLines.ToList();
            await _service.SaveStructureAsync(CurrentCompanyCode, s, CurrentUserId);
            _selectedStructureId = s.Id;
            _statusBar.Text = T("Hr.Saved");
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.SaveStructureAsync"); }
    }

    private async Task DeleteStructureAsync()
    {
        try
        {
            if (_service is null || _selectedStructureId is not Guid id) throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            await _service.DeleteStructureAsync(CurrentCompanyCode, id, CurrentUserId);
            _selectedStructureId = null; _editLines.Clear();
            _linesGrid.ItemsSource = null;
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.DeleteStructureAsync"); }
    }

    private async Task AssignDesignationAsync()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Hr.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            if (_assignDesignation.SelectedItem is not HrDesignation designation) throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (_assignStructure.SelectedItem is not HrSalaryStructure structure) throw new InvalidOperationException(T("Hr.SelectRecord"));
            var assignment = new HrSalaryAssignment
            {
                DesignationId = designation.Id, StructureId = structure.Id,
                BaseSalary = ParseDecimal(_assignBase.Text), CurrencyCode = ShellContext.CurrencyCode,
                FromDate = _assignFrom.SelectedDate is DateTime d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : string.Empty,
                IsActive = true
            };
            await _service.SaveAssignmentAsync(CurrentCompanyCode, assignment, CurrentUserId);
            _statusBar.Text = T("Hr.Saved");
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.AssignDesignationAsync"); }
    }

    private async Task DeactivateAsync()
    {
        try
        {
            if (_service is null || _selectedAssignmentId is not Guid id) throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            await _service.DeactivateAssignmentAsync(CurrentCompanyCode, id, CurrentUserId);
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.DeactivateAsync"); }
    }

    private void OnSlabSelected()
    {
        if (_slabsGrid.SelectedItem is not HrTaxSlabTable s) return;
        _selectedSlabId = s.Id;
        _slabCode.Text = s.Code; _slabName.Text = s.NameEn;
        _editBands.Clear();
        _editBands.AddRange(s.Bands.Select(b => new HrTaxSlabBand
        {
            Id = b.Id, LineNo = b.LineNo, FromAmount = b.FromAmount,
            ToAmount = b.ToAmount, RatePercent = b.RatePercent
        }));
        _bandsGrid.ItemsSource = null; _bandsGrid.ItemsSource = _editBands;
    }

    private void AddBand()
    {
        try
        {
            _editBands.Add(new HrTaxSlabBand
            {
                FromAmount = ParseDecimal(_bandFrom.Text),
                ToAmount = string.IsNullOrWhiteSpace(_bandTo.Text) ? null : ParseDecimal(_bandTo.Text),
                RatePercent = ParseDecimal(_bandRate.Text)
            });
            _bandsGrid.ItemsSource = null; _bandsGrid.ItemsSource = _editBands;
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.AddBand"); }
    }

    private void RemoveBand()
    {
        if (_bandsGrid.SelectedItem is HrTaxSlabBand band)
        {
            _editBands.Remove(band);
            _bandsGrid.ItemsSource = null; _bandsGrid.ItemsSource = _editBands;
        }
    }

    private async Task SaveSlabAsync()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Hr.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            var table = _selectedSlabId is Guid id ? _slabs.FirstOrDefault(x => x.Id == id) ?? new HrTaxSlabTable() : new HrTaxSlabTable();
            table.Code = _slabCode.Text.Trim(); table.NameEn = _slabName.Text.Trim();
            table.Bands = _editBands.ToList();
            await _service.SaveSlabTableAsync(CurrentCompanyCode, table, CurrentUserId);
            _selectedSlabId = table.Id;
            _statusBar.Text = T("Hr.Saved");
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.SaveSlabAsync"); }
    }

    private async Task DeleteSlabAsync()
    {
        try
        {
            if (_service is null || _selectedSlabId is not Guid id) throw new InvalidOperationException(T("Hr.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            await _service.SoftDeleteSlabTableAsync(CurrentCompanyCode, id, CurrentUserId);
            _selectedSlabId = null; _editBands.Clear();
            _bandsGrid.ItemsSource = null;
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.DeleteSlabAsync"); }
    }

    private async Task SaveSettingsAsync()
    {
        try
        {
            if (_service is null) throw new InvalidOperationException(T("Hr.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Hr.PayrollEdit)) throw new InvalidOperationException(T("Hr.PermissionDenied"));
            var tier1Years = ParseDecimal(_eosTier1Years.Text);
            var tiers = tier1Years > 0
                ? new List<HrEosTier>
                {
                    new() { FromYears = 0m, ToYears = tier1Years, DaysPerYear = ParseDecimal(_eosTier1Days.Text) },
                    new() { FromYears = tier1Years, ToYears = null, DaysPerYear = ParseDecimal(_eosTier2Days.Text) }
                }
                : new List<HrEosTier>
                {
                    new() { FromYears = 0m, ToYears = null, DaysPerYear = ParseDecimal(_eosTier2Days.Text) }
                };
            await _service.SavePayrollSettingsAsync(CurrentCompanyCode, new HrPayrollSettings
            {
                DivisorMode = _divisorMode.SelectedItem as string ?? HrDivisorModes.Fixed30,
                CustomDivisor = ParseDecimal(_customDivisor.Text),
                EosTiers = tiers,
                EosWageBasis = _eosWageBasis.SelectedItem as string ?? HrEosWageBases.BaseSalary,
                EosExpenseAccount = _eosExpenseAccount.Text.Trim(),
                EosPayableAccount = _eosPayableAccount.Text.Trim()
            }, CurrentUserId);
            _statusBar.Text = T("Hr.Saved");
            await RefreshAsync();
        }
        catch (Exception ex) { HrWinUtil.ReportError(this, ex, "HrStructureWin.SaveSettingsAsync"); }
    }

    private static decimal ParseDecimal(string text)
        => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var value) ? value : 0m;

    private DataGridTextColumn TextCol(string key, string path, double width)
    {
        var column = new DataGridTextColumn { Binding = new Binding(path), Width = new DataGridLength(width) };
        _headers.Add((column, key));
        return column;
    }
}
