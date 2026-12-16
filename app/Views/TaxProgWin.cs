using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using ShouTech.App.Services;
using ShouTech.Domain;

namespace ShouTech.App.Views;

/// <summary>
/// Tax programs administration: named tax regimes (VAT, withholding,
/// excise, other) grouping the company's tax codes, each with its own
/// calculation basis, compounding order and GL accounts. Codes are
/// maintained in Tax Configuration; this window assigns them their
/// program and shows the selected program's codes.
/// </summary>
public sealed class TaxProgWin : BaseWin
{
    protected override string? ScheduleTintName => "Briar";
    private readonly DataGrid _programs = new() { AutoGenerateColumns = true, IsReadOnly = true, CanUserAddRows = false };
    private readonly DataGrid _codes = new() { AutoGenerateColumns = true, IsReadOnly = true, CanUserAddRows = false };
    private readonly TextBlock _status = new();
    private readonly TextBox _code = new();
    private readonly TextBox _name = new();
    private readonly ComboBox _kind = new();
    private readonly ComboBox _basis = new();
    private readonly TextBox _order = new();
    private readonly TextBox _liability = new();
    private readonly TextBox _recoverable = new();
    private readonly ComboBox _country = new();
    private readonly CheckBox _default = new();
    private readonly CheckBox _active = new() { IsChecked = true };
    private readonly Button _new = new();
    private readonly Button _addPack = new();
    private readonly Button _save = new();
    private readonly Button _refresh = new();
    private readonly Button _close = new();
    // E-invoicing template for SA/AE systems (Gulf e-invoicing):
    // saved through EinvSvc.SaveConfig, consumed by EinvSvc.Generate.
    private readonly Grid _einvSection = new() { Margin = new Thickness(0, 0, 0, 8) };
    private readonly CheckBox _einvEnabled = new();
    private readonly TextBox _einvVat = new();
    private readonly TextBox _einvLegal = new();
    private readonly TextBox _einvStreet = new();
    private readonly TextBox _einvBuilding = new();
    private readonly TextBox _einvDistrict = new();
    private readonly TextBox _einvCity = new();
    private readonly TextBox _einvPostal = new();
    private readonly ComboBox _einvEnv = new();
    private readonly TextBlock _einvCsid = new();

    public TaxProgWin()
    {
        Title = T("TaxProg.Title");
        Width = 1080;
        Height = 720;
        MinWidth = 660;
        MinHeight = 360;
        BuildUi();
        Loaded += OnLoaded;
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("TaxProg.Title");
        if (Content is DependencyObject root)
            ApplyLocalizedNode(root);
        foreach (var column in _programs.Columns)
            if (!string.IsNullOrWhiteSpace(column.SortMemberPath))
                column.Header = T("TaxProg.Column." + column.SortMemberPath);
        foreach (var column in _codes.Columns)
            if (!string.IsNullOrWhiteSpace(column.SortMemberPath))
                column.Header = T("TaxProg.CodeColumn." + column.SortMemberPath);
        if (IsLoaded)
            RefreshData();
    }

    private static void ApplyLocalizedNode(DependencyObject node)
    {
        if (node is TextBlock text && text.Tag is string textKey)
            text.Text = T(textKey);
        else if (node is Button button && button.Tag is string buttonKey)
            button.Content = T(buttonKey);
        else if (node is CheckBox check && check.Tag is string checkKey)
            check.Content = T(checkKey);

        foreach (var child in LogicalTreeHelper.GetChildren(node))
            if (child is DependencyObject dependency)
                ApplyLocalizedNode(dependency);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.TaxView))
        {
            MessageBox.Show(this, T("TaxProg.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }

        _kind.ItemsSource = new[] { "VAT", "SALES", "WITHHOLDING", "EXCISE", "OTHER" };
        _basis.ItemsSource = new[] { "Exclusive", "Inclusive" };
        _country.ItemsSource = TaxCountryPackCatalog.All;
        _country.DisplayMemberPath = nameof(TaxCountryPack.CountryName);
        _country.SelectedValuePath = nameof(TaxCountryPack.CountryCode);
        RefreshData();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(12), LastChildFill = true };

        var bottom = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        FlowAlign.End(bottom);
        _new.Content = T("TaxProg.New");
        _new.Tag = "TaxProg.New";
        _new.Click += (_, _) => ClearEditor();
        _addPack.Content = T("TaxProg.AddCountryPack");
        _addPack.Tag = "TaxProg.AddCountryPack";
        _addPack.Click += (_, _) => AddCountryPack();
        _save.Content = T("TaxProg.Save");
        _save.Tag = "TaxProg.Save";
        _save.Click += (_, _) => Save();
        _refresh.Content = T("TaxProg.Refresh");
        _refresh.Tag = "TaxProg.Refresh";
        _refresh.Click += (_, _) => RefreshData();
        _close.Content = T("TaxProg.Close");
        _close.Tag = "TaxProg.Close";
        _close.Click += (_, _) => Close();
        foreach (var button in new[] { _new, _addPack, _save, _refresh, _close })
        {
            button.Margin = new Thickness(8, 0, 0, 0);
            bottom.Children.Add(button);
        }
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        _status.TextWrapping = TextWrapping.Wrap;
        _status.Margin = new Thickness(0, 0, 0, 8);
        DockPanel.SetDock(_status, Dock.Top);
        root.Children.Add(_status);

        var body = new Grid();
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        // Localized headers from the first paint, not only after a
        // language switch (auto-generated columns otherwise show raw
        // English property names in Arabic/French/Turkish).
        _programs.AutoGeneratingColumn += (_, e) =>
            e.Column.Header = T("TaxProg.Column." + e.PropertyName);
        _codes.AutoGeneratingColumn += (_, e) =>
            e.Column.Header = T("TaxProg.CodeColumn." + e.PropertyName);
        _programs.SelectionChanged += (_, _) => ShowSelected();
        Grid.SetRow(_programs, 0);
        body.Children.Add(_programs);

        var editor = new Grid { Margin = new Thickness(0, 8, 0, 8) };
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        editor.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 5; i++)
            editor.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        AddField(editor, 0, 0, "TaxProg.Code", _code);
        AddField(editor, 0, 2, "TaxProg.Name", _name);
        AddField(editor, 1, 0, "TaxProg.Kind", _kind);
        AddField(editor, 1, 2, "TaxProg.Basis", _basis);
        AddField(editor, 2, 0, "TaxProg.Order", _order);
        AddField(editor, 2, 2, "TaxProg.LiabilityAccount", _liability);
        AddField(editor, 3, 0, "TaxProg.RecoverableAccount", _recoverable);
        var flags = new StackPanel { Orientation = Orientation.Horizontal };
        _default.Content = T("TaxProg.Default");
        _default.Tag = "TaxProg.Default";
        _active.Content = T("TaxProg.Active");
        _active.Tag = "TaxProg.Active";
        _active.Margin = new Thickness(12, 0, 0, 0);
        flags.Children.Add(_default);
        flags.Children.Add(_active);
        Grid.SetRow(flags, 3);
        Grid.SetColumn(flags, 3);
        editor.Children.Add(flags);
        AddField(editor, 4, 0, "TaxProg.Country", _country);
        Grid.SetRow(editor, 1);
        body.Children.Add(editor);

        BuildEinvSection();
        Grid.SetRow(_einvSection, 2);
        body.Children.Add(_einvSection);
        _country.SelectionChanged += (_, _) => RefreshEinvSection();

        Grid.SetRow(_codes, 3);
        body.Children.Add(_codes);

        root.Children.Add(body);
        Content = root;
    }

    private static void AddField(Grid grid, int row, int column, string labelKey, FrameworkElement field)
    {
        var label = new TextBlock
        {
            Text = T(labelKey),
            Tag = labelKey,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(column == 0 ? 0 : 12, 2, 8, 2)
        };
        Grid.SetRow(label, row);
        Grid.SetColumn(label, column);
        grid.Children.Add(label);
        field.Margin = new Thickness(0, 2, 0, 2);
        Grid.SetRow(field, row);
        Grid.SetColumn(field, column + 1);
        grid.Children.Add(field);
    }

    private void BuildEinvSection()
    {
        _einvSection.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _einvSection.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _einvSection.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _einvSection.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        for (var i = 0; i < 6; i++)
            _einvSection.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var header = new TextBlock
        {
            Text = T("TaxProg.EinvTitle"),
            Tag = "TaxProg.EinvTitle",
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 4)
        };
        Grid.SetRow(header, 0);
        Grid.SetColumn(header, 0);
        Grid.SetColumnSpan(header, 2);
        _einvSection.Children.Add(header);
        _einvEnabled.Content = T("TaxProg.EinvEnabled");
        _einvEnabled.Tag = "TaxProg.EinvEnabled";
        _einvEnabled.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(_einvEnabled, 0);
        Grid.SetColumn(_einvEnabled, 3);
        _einvSection.Children.Add(_einvEnabled);
        AddField(_einvSection, 1, 0, "TaxProg.EinvVat", _einvVat);
        AddField(_einvSection, 1, 2, "TaxProg.EinvLegalName", _einvLegal);
        AddField(_einvSection, 2, 0, "TaxProg.EinvStreet", _einvStreet);
        AddField(_einvSection, 2, 2, "TaxProg.EinvBuilding", _einvBuilding);
        AddField(_einvSection, 3, 0, "TaxProg.EinvDistrict", _einvDistrict);
        AddField(_einvSection, 3, 2, "TaxProg.EinvCity", _einvCity);
        AddField(_einvSection, 4, 0, "TaxProg.EinvPostal", _einvPostal);
        _einvEnv.ItemsSource = new[] { "sandbox", "simulation", "production" };
        AddField(_einvSection, 4, 2, "TaxProg.EinvEnvironment", _einvEnv);
        var csidLabel = new TextBlock
        {
            Text = T("TaxProg.EinvCsidStatus"),
            Tag = "TaxProg.EinvCsidStatus",
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 2, 8, 2)
        };
        Grid.SetRow(csidLabel, 5);
        Grid.SetColumn(csidLabel, 0);
        _einvSection.Children.Add(csidLabel);
        _einvCsid.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetRow(_einvCsid, 5);
        Grid.SetColumn(_einvCsid, 1);
        _einvSection.Children.Add(_einvCsid);
        _einvSection.Visibility = Visibility.Collapsed;
    }

    private string EditorCountry => (_country.SelectedValue as string ?? string.Empty).Trim().ToUpperInvariant();

    private void RefreshEinvSection()
    {
        var country = EditorCountry;
        var gulf = country is "SA" or "AE";
        _einvSection.Visibility = gulf ? Visibility.Visible : Visibility.Collapsed;
        if (!gulf) return;
        try
        {
            var config = EinvSvc.LoadConfig();
            if (config is not null && string.Equals(config.CountryCode, country, StringComparison.OrdinalIgnoreCase))
            {
                _einvEnabled.IsChecked = config.Enabled;
                _einvVat.Text = config.VatNumber;
                _einvLegal.Text = config.LegalName;
                _einvStreet.Text = config.Street;
                _einvBuilding.Text = config.BuildingNo;
                _einvDistrict.Text = config.District;
                _einvCity.Text = config.City;
                _einvPostal.Text = config.PostalZone;
                _einvEnv.SelectedItem = config.Environment;
                _einvCsid.Text = config.CsidStatus;
            }
            else
            {
                _einvEnabled.IsChecked = false;
                _einvVat.Text = string.Empty;
                _einvLegal.Text = string.Empty;
                _einvStreet.Text = string.Empty;
                _einvBuilding.Text = string.Empty;
                _einvDistrict.Text = string.Empty;
                _einvCity.Text = string.Empty;
                _einvPostal.Text = string.Empty;
                _einvEnv.SelectedItem = "sandbox";
                _einvCsid.Text = "none";
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxProgWin.RefreshEinvSection");
            _status.Text = ex.Message;
        }
    }

    private void SaveEinvSection()
    {
        var country = EditorCountry;
        if (country is not ("SA" or "AE")) return;
        var existing = EinvSvc.LoadConfig();
        var sameCountry = existing is not null
            && string.Equals(existing.CountryCode, country, StringComparison.OrdinalIgnoreCase);
        EinvSvc.SaveConfig(new EinvConfig(
            country,
            _einvVat.Text.Trim(),
            _einvLegal.Text.Trim(),
            _einvStreet.Text.Trim(),
            _einvBuilding.Text.Trim(),
            _einvDistrict.Text.Trim(),
            _einvCity.Text.Trim(),
            _einvPostal.Text.Trim(),
            _einvEnv.SelectedItem as string ?? "sandbox",
            _einvEnabled.IsChecked == true,
            sameCountry ? existing!.CsidStatus : "none",
            sameCountry ? existing!.CertRef : string.Empty), CurrentUserId);
    }

    private void RefreshData()
    {
        try
        {
            var programs = TaxSvc.LoadPrograms();
            _programs.ItemsSource = programs;
            _status.Text = T("TaxProg.Status").Replace("{0}", programs.Count.ToString(CultureInfo.CurrentCulture), StringComparison.Ordinal);
            ShowSelected();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxProgWin.RefreshData");
            _status.Text = ex.Message;
        }
    }

    private void ShowSelected()
    {
        if (_programs.SelectedItem is not TaxSvc.TaxProgramRec program)
        {
            _codes.ItemsSource = null;
            return;
        }

        _code.Text = program.ProgramCode;
        _name.Text = program.ProgramName;
        _kind.SelectedItem = program.ProgramKind;
        _basis.SelectedItem = program.CalculationBasis;
        _order.Text = program.CompoundingOrder.ToString(CultureInfo.InvariantCulture);
        _liability.Text = program.LiabilityAccountCode;
        _recoverable.Text = program.RecoverableAccountCode;
        _default.IsChecked = program.IsDefault;
        _active.IsChecked = program.IsActive;
        _country.SelectedValue = string.IsNullOrWhiteSpace(program.CountryCode) ? null : program.CountryCode;
        RefreshEinvSection();
        _codes.ItemsSource = TaxSvc.LoadRules()
            .Where(rule => string.Equals(rule.ProgramCode, program.ProgramCode, StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private void ClearEditor()
    {
        _programs.SelectedItem = null;
        _code.Text = string.Empty;
        _name.Text = string.Empty;
        _kind.SelectedItem = "VAT";
        _basis.SelectedItem = "Exclusive";
        _order.Text = "0";
        _liability.Text = string.Empty;
        _recoverable.Text = string.Empty;
        _default.IsChecked = false;
        _active.IsChecked = true;
        _country.SelectedValue = null;
        RefreshEinvSection();
        _codes.ItemsSource = null;
        _code.Focus();
    }

    private void AddCountryPack()
    {
        try
        {
            if (_country.SelectedValue is not string country || string.IsNullOrWhiteSpace(country))
            {
                MessageBox.Show(this, T("TaxProg.SelectCountryPack"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var programCode = TaxSvc.ApplyCountryPack(country);
            RefreshData();
            foreach (var item in _programs.Items)
            {
                if (item is TaxSvc.TaxProgramRec program &&
                    string.Equals(program.ProgramCode, programCode, StringComparison.OrdinalIgnoreCase))
                {
                    _programs.SelectedItem = item;
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxProgWin.AddCountryPack");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void Save()
    {
        try
        {
            if (!int.TryParse(_order.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var order))
                throw new ArgumentException(T("TaxProg.OrderInvalid"));
            TaxSvc.SaveProgram(new TaxSvc.TaxProgramDraft(
                _code.Text,
                _name.Text,
                _kind.SelectedItem as string ?? "VAT",
                _basis.SelectedItem as string ?? "Exclusive",
                order,
                _liability.Text,
                _recoverable.Text,
                _default.IsChecked == true,
                _active.IsChecked == true,
                _country.SelectedValue as string ?? string.Empty));
            SaveEinvSection();
            RefreshData();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "TaxProgWin.Save");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
