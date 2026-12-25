using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Windows.Input;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using ShouTech.App.Configuration;
using ShouTech.App.Services;
using ShouTech.Domain;
using ShouTech.Domain.Entities;

namespace ShouTech.App.Views;

/// <summary>
/// Currency card (ribbon chunk B): the currency master is persisted through
/// <see cref="ShouTech.Application.Services.MasterCardService"/>, and the rate
/// grid is the real dated history from currency_rates (newest first). Add Rate
/// saves a dated rate row; the company base currency rate is enforced as 1.
/// </summary>
public sealed class CurCard : BaseWin
{
    protected override string? ScheduleTintName => "Peridot";
    private readonly TextBox _txtRecord = new() { IsReadOnly = true };
    private readonly TextBox _txtCode = new();
    private readonly TextBox _txtNameAr = new();
    private readonly TextBox _txtNameEn = new();
    private readonly TextBox _txtSymbol = new();
    private readonly TextBox _txtFraction = new();
    private readonly TextBox _txtRate = new();
    private readonly TextBox _txtMinRate = new();
    private readonly TextBox _txtMaxRate = new();
    private readonly DatePicker _rateDate = new();
    private readonly CheckBox _chkActive = new() { VerticalAlignment = VerticalAlignment.Center, IsChecked = true };

    private readonly Button _btnNew = new();
    private readonly Button _btnEdit = new();
    private readonly Button _btnDelete = new();
    private readonly Button _btnSave = new();
    private readonly Button _btnCancel = new();
    private readonly Button _btnClose = new();

    private readonly DataGrid _grid = new();
    private readonly ObservableCollection<RateRow> _rates = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private Guid? _loadedId;
    private IReadOnlyList<Currency> _all = Array.Empty<Currency>();
    private CardSerialNavigator<Currency>? _nav;

    public CurCard()
    {
        Width = 775;
        Height = 476;
        MinWidth = 660;
        MinHeight = 384;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        BuildUi();
        ApplyLocalizedText();
        ResetCard();
        Loaded += OnLoaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!AppHost.Permissions.Has(PermCat.Accounting.CurrencyView))
        {
            MessageBox.Show(this, T("MasterCards.PermissionDenied"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Close();
            return;
        }
        _ = OpenCompanyCurrencyAsync();
    }

    /// <summary>Owner 2026-12-25: the window must sense the company
    /// currency (code, symbol, fraction) and show it on open instead
    /// of a blank card. An existing base-currency row is shown; a
    /// missing one is prefilled from the catalog (rate 1) ready to
    /// save, never silently inserted.</summary>
    private async Task OpenCompanyCurrencyAsync()
    {
        try
        {
            var service = AppHost.MasterCards;
            if (service is null) { FocusCode(); return; }
            _all = await service.GetCurrenciesAsync(CurrentCompanyCode);
            var baseCode = CompanyCurrencyCode();
            var existing = _all.FirstOrDefault(c =>
                string.Equals(c.Code, baseCode, StringComparison.OrdinalIgnoreCase))
                ?? (_all.Count > 0 ? _all[0] : null);
            if (existing is not null && string.Equals(existing.Code, baseCode, StringComparison.OrdinalIgnoreCase))
            {
                ShowCurrency(existing);
                await RefreshRatesAsync();
            }
            else if (!string.IsNullOrWhiteSpace(baseCode))
            {
                PrefillFromCatalog(baseCode);
                if (existing is not null)
                    _txtRecord.Text = (_all.Count + 1).ToString(CultureInfo.InvariantCulture);
            }
            else if (existing is not null)
            {
                ShowCurrency(existing);
                await RefreshRatesAsync();
            }
            _ = _nav?.RefreshAsync();
            FocusCode();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    /// <summary>The company base currency: companies.currency_code
    /// first (the posting truth), then company options, then the
    /// configured exchange-rate base. Blank when none is known.</summary>
    private static string CompanyCurrencyCode()
    {
        try
        {
            var cs = DatabaseRuntime.GetConnectionString();
            if (!string.IsNullOrWhiteSpace(cs))
            {
                using var connection = DatabaseRuntime.IsPostgreSql()
                    ? (System.Data.Common.DbConnection)new ShouTech.Infrastructure.GuardedPgConnection(cs)
                    : new Microsoft.Data.Sqlite.SqliteConnection(
                        DatabaseRuntime.NormalizeSqliteConnectionString(cs));
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "SELECT currency_code FROM companies WHERE company_code = @company";
                var parameter = command.CreateParameter();
                parameter.ParameterName = "@company";
                parameter.Value = CurrentCompanyCode;
                command.Parameters.Add(parameter);
                if (command.ExecuteScalar() is string code && !string.IsNullOrWhiteSpace(code))
                    return code.Trim().ToUpperInvariant();
            }
        }
        catch (Exception ex)
        {
            // Old databases may lack the column; fall through to the
            // configured defaults, catalog-coded, never silent.
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "CurCard.CompanyCurrency");
        }
        var configured = CoOptSvc.Load().DefaultCurrencyCode;
        if (!string.IsNullOrWhiteSpace(configured))
            return configured.Trim().ToUpperInvariant();
        try
        {
            var baseCurrency = AppCfgSvc.Current.Currency.ExchangeRates.BaseCurrency;
            if (!string.IsNullOrWhiteSpace(baseCurrency))
                return baseCurrency.Trim().ToUpperInvariant();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, ex, "CurCard.CompanyCurrency.Config");
        }
        return string.Empty;
    }

    /// <summary>Catalog defaults (name, symbol, fraction) for a code,
    /// so a known currency never opens with empty fields.</summary>
    private static (string NameEn, string NameAr, string Symbol, string Fraction) Catalog(string code)
        => code.Trim().ToUpperInvariant() switch
        {
            "KWD" => ("Kuwaiti Dinar", "\u062f\u064a\u0646\u0627\u0631 \u0643\u0648\u064a\u062a\u064a", "\u062f.\u0643", "\u0641\u0644\u0633"),
            "SAR" => ("Saudi Riyal", "\u0631\u064a\u0627\u0644 \u0633\u0639\u0648\u062f\u064a", "\u0631.\u0633", "\u0647\u0644\u0644\u0629"),
            "AED" => ("UAE Dirham", "\u062f\u0631\u0647\u0645 \u0625\u0645\u0627\u0631\u0627\u062a\u064a", "\u062f.\u0625", "\u0641\u0644\u0633"),
            "QAR" => ("Qatari Riyal", "\u0631\u064a\u0627\u0644 \u0642\u0637\u0631\u064a", "\u0631.\u0642", "\u062f\u0631\u0647\u0645"),
            "BHD" => ("Bahraini Dinar", "\u062f\u064a\u0646\u0627\u0631 \u0628\u062d\u0631\u064a\u0646\u064a", "\u062f.\u0628", "\u0641\u0644\u0633"),
            "OMR" => ("Omani Rial", "\u0631\u064a\u0627\u0644 \u0639\u0645\u0627\u0646\u064a", "\u0631.\u0639", "\u0628\u064a\u0633\u0629"),
            "JOD" => ("Jordanian Dinar", "\u062f\u064a\u0646\u0627\u0631 \u0623\u0631\u062f\u0646\u064a", "\u062f.\u0623", "\u0641\u0644\u0633"),
            "EGP" => ("Egyptian Pound", "\u062c\u0646\u064a\u0647 \u0645\u0635\u0631\u064a", "\u062c.\u0645", "\u0642\u0631\u0634"),
            "SYP" => ("Syrian Pound", "\u0644\u064a\u0631\u0629 \u0633\u0648\u0631\u064a\u0629", "\u0644.\u0633", "\u0642\u0631\u0634"),
            "IQD" => ("Iraqi Dinar", "\u062f\u064a\u0646\u0627\u0631 \u0639\u0631\u0627\u0642\u064a", "\u062f.\u0639", "\u0641\u0644\u0633"),
            "USD" => ("US Dollar", "\u062f\u0648\u0644\u0627\u0631 \u0623\u0645\u0631\u064a\u0643\u064a", "$", "\u0633\u0646\u062a"),
            "EUR" => ("Euro", "\u064a\u0648\u0631\u0648", "\u20ac", "\u0633\u0646\u062a"),
            "GBP" => ("Pound Sterling", "\u062c\u0646\u064a\u0647 \u0627\u0633\u062a\u0631\u0644\u064a\u0646\u064a", "\u00a3", "\u0628\u0646\u0633"),
            "TRY" => ("Turkish Lira", "\u0644\u064a\u0631\u0629 \u062a\u0631\u0643\u064a\u0629", "\u20ba", "\u0642\u0631\u0634"),
            var other => (other, string.Empty, other, string.Empty)
        };

    private void PrefillFromCatalog(string code)
    {
        ResetCard();
        var (nameEn, nameAr, symbol, fraction) = Catalog(code);
        _txtCode.Text = code.Trim().ToUpperInvariant();
        _txtNameEn.Text = nameEn;
        _txtNameAr.Text = nameAr;
        _txtSymbol.Text = symbol;
        _txtFraction.Text = fraction;
        _txtRate.Text = "1";
        _txtRecord.Text = (_all.Count + 1).ToString(CultureInfo.InvariantCulture);
        FocusCode();
    }

    private void FocusCode()
    {
        _txtCode.Focus();
        _txtCode.SelectAll();
    }

    /// <summary>Loads the currency with the given code, including its rate history.</summary>
    public async Task LoadByCodeAsync(string code)
    {
        try
        {
            var service = AppHost.MasterCards;
            if (service is null)
            {
                MessageBox.Show(this, T("MasterCards.ServiceUnavailable"), Title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var currency = await service.GetCurrencyByCodeAsync(CurrentCompanyCode, code);
            if (currency is null)
            {
                MessageBox.Show(this, T("MasterCards.NotFound"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            ShowCurrency(currency);
            await RefreshRatesAsync();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(10) };

        var toolbar = new WrapPanel();
        FlowAlign.End(toolbar);
        // Owner button order, no More, no Preview/Print on a card:
        // New, Edit, Delete, Save, Cancel, Close. Save also persists
        // the rate fields, so no separate Add Rate button (its extra
        // button is what pushed this card into a More overflow).
        StyleButton(_btnNew, "Common.New");
        StyleButton(_btnEdit, "Common.Edit");
        StyleButton(_btnDelete, "Common.Delete");
        StyleButton(_btnSave, "Common.Save");
        StyleButton(_btnCancel, "Common.Cancel");
        StyleButton(_btnClose, "Common.Close");

        _btnNew.Click += (_, _) => { ResetCard(); FocusCode(); };
        _btnEdit.Click += (_, _) => FocusCode();
        _btnSave.Click += async (_, _) => await SaveAsync();
        _btnDelete.Click += async (_, _) => await DeleteAsync();
        _btnCancel.Click += async (_, _) => await OpenCompanyCurrencyAsync();
        _btnClose.Click += (_, _) => Close();

        foreach (var b in new[] { _btnNew, _btnEdit, _btnDelete, _btnSave, _btnCancel, _btnClose })
            toolbar.Children.Add(b);

        var actionBar = new Border
        {
            Child = toolbar,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 8, 0, 0),
            Margin = new Thickness(0, 8, 0, 0)
        };
        actionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        DockPanel.SetDock(actionBar, Dock.Bottom);
        root.Children.Add(actionBar);

        var gridRoot = new Grid();
        // Step 12 screen-fit: star-proportioned split (was a fixed
        // 330-DIP card column) so the card and the rates grid share the
        // 660-wide minimum proportionally; the card form scrolls (below).
        gridRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 240 });
        gridRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        gridRoot.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });

        var leftCard = new Border
        {
            Padding = new Thickness(10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        leftCard.SetResourceReference(Border.BackgroundProperty, "SurfaceSecondaryBrush");
        leftCard.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");

        // Side card = a one-pair form grid: side labels, fields stretch to
        // the card width, edges aligned down the whole card (Phenix rule).
        var cardForm = CreateFormGrid(1);
        // Record number first (owner: it belongs above the fields);
        // the display symbol is a different field below the names.
        AddFormField(cardForm, 0, 0, "CurrencyCard.RecordNo", _txtRecord);
        AddFormField(cardForm, 1, 0, "CurrencyCard.Code", _txtCode);
        AddFormField(cardForm, 2, 0, "CurrencyCard.NameAr", _txtNameAr);
        AddFormField(cardForm, 3, 0, "CurrencyCard.NameEn", _txtNameEn);
        AddFormField(cardForm, 4, 0, "CurrencyCard.Symbol", _txtSymbol);
        AddFormField(cardForm, 5, 0, "CurrencyCard.Fraction", _txtFraction);
        _chkActive.Content = T("MasterCards.Active");
        _chkActive.Tag = "MasterCards.Active";
        AddFormElement(cardForm, 6, 0, _chkActive);
        AddFormField(cardForm, 7, 0, "MasterCards.RateDate", _rateDate);
        AddFormField(cardForm, 8, 0, "CurrencyCard.Rate", _txtRate);
        AddFormField(cardForm, 9, 0, "CurrencyCard.MinRate", _txtMinRate);
        AddFormField(cardForm, 10, 0, "CurrencyCard.MaxRate", _txtMaxRate);

        // The code and name fields search themselves on Enter: an
        // existing currency loads, a known new code fills its
        // catalog name/symbol/fraction. No side load button.
        _txtCode.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SearchCodeAsync();
        };
        _txtNameAr.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SearchNameAsync(_txtNameAr.Text);
        };
        _txtNameEn.KeyDown += async (_, e) =>
        {
            if (e.Key != Key.Enter) return;
            e.Handled = true;
            await SearchNameAsync(_txtNameEn.Text);
        };

        leftCard.Child = new ScrollViewer { Content = cardForm, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Grid.SetColumn(leftCard, 0);
        gridRoot.Children.Add(leftCard);

        _grid.AutoGenerateColumns = false;
        _grid.CanUserAddRows = false;
        _grid.CanUserDeleteRows = false;
        _grid.IsReadOnly = true;
        _grid.AlternationCount = 2;
        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
        _grid.SetResourceReference(DataGrid.RowBackgroundProperty, "TableSurfaceBrush");
        _grid.SetResourceReference(DataGrid.AlternatingRowBackgroundProperty, "TableAlternateRowBrush");

        _grid.ItemsSource = _rates;
        _grid.Columns.Add(TextCol("MasterCards.RateDate", nameof(RateRow.DateText), 110));
        _grid.Columns.Add(TextCol("CurrencyCard.Rate", nameof(RateRow.RateText), 110));
        _grid.Columns.Add(TextCol("CurrencyCard.MinRate", nameof(RateRow.MinText), 110));
        _grid.Columns.Add(TextCol("CurrencyCard.MaxRate", nameof(RateRow.MaxText), 110));

        Grid.SetColumn(_grid, 2);
        gridRoot.Children.Add(_grid);

        _nav = CreateCardNavigator<Currency>(
            async () => AppHost.MasterCards is { } service
                ? await service.GetCurrenciesAsync(CurrentCompanyCode)
                : throw new InvalidOperationException(T("MasterCards.ServiceUnavailable")),
            currency => currency.Id, currency => currency.Code, () => _loadedId,
            async currency => { ShowCurrency(currency); await RefreshRatesAsync(); });
        DockPanel.SetDock(_nav.Bar, Dock.Top);
        root.Children.Add(_nav.Bar);
        root.Children.Add(gridRoot);
        Content = root;
    }

    private void ShowCurrency(Currency currency)
    {
        _loadedId = currency.Id;
        var index = _all.ToList().FindIndex(c => c.Id == currency.Id);
        _txtRecord.Text = (index >= 0 ? index + 1 : _all.Count + 1)
            .ToString(CultureInfo.InvariantCulture);
        _txtCode.Text = currency.Code;
        _txtNameEn.Text = currency.NameEn;
        _txtNameAr.Text = currency.NameAr ?? string.Empty;
        _txtSymbol.Text = currency.Symbol ?? string.Empty;
        _txtFraction.Text = currency.FractionName ?? string.Empty;
        _chkActive.IsChecked = currency.IsActive;
        _ = _nav?.RefreshAsync();
    }

    private async Task SearchCodeAsync()
    {
        var code = _txtCode.Text.Trim().ToUpperInvariant();
        if (code.Length == 0) { FocusCode(); return; }
        var service = AppHost.MasterCards;
        if (service is not null)
        {
            _all = await service.GetCurrenciesAsync(CurrentCompanyCode);
            var existing = _all.FirstOrDefault(c =>
                string.Equals(c.Code, code, StringComparison.OrdinalIgnoreCase));
            if (existing is not null)
            {
                ShowCurrency(existing);
                await RefreshRatesAsync();
                FocusCode();
                return;
            }
        }
        PrefillFromCatalog(code);
    }

    private async Task SearchNameAsync(string text)
    {
        var needle = (text ?? string.Empty).Trim();
        if (needle.Length == 0) { FocusCode(); return; }
        var service = AppHost.MasterCards;
        if (service is null) return;
        _all = await service.GetCurrenciesAsync(CurrentCompanyCode);
        var match = _all.FirstOrDefault(c =>
            (c.NameAr ?? string.Empty).Contains(needle, StringComparison.OrdinalIgnoreCase)
            || c.NameEn.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || c.Code.Contains(needle, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
        {
            ShowCurrency(match);
            await RefreshRatesAsync();
        }
        FocusCode();
    }

    private async Task RefreshRatesAsync()
    {
        var service = AppHost.MasterCards;
        _rates.Clear();
        if (service is null || string.IsNullOrWhiteSpace(_txtCode.Text))
            return;
        var rows = await service.GetRatesAsync(CurrentCompanyCode, _txtCode.Text.Trim());
        foreach (var row in rows)
            _rates.Add(RateRow.From(row));
        if (rows.Count > 0)
        {
            _txtRate.Text = rows[0].Rate.ToString("0.####", CultureInfo.InvariantCulture);
            _txtMinRate.Text = rows[0].MinRate?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty;
            _txtMaxRate.Text = rows[0].MaxRate?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty;
        }
        else
        {
            // No rates for this currency: clear the editor so the
            // previous currency's rate cannot be added to this one.
            _txtRate.Text = string.Empty;
            _txtMinRate.Text = string.Empty;
            _txtMaxRate.Text = string.Empty;
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            var service = AppHost.MasterCards
                ?? throw new InvalidOperationException(T("MasterCards.ServiceUnavailable"));
            if (!AppHost.Permissions.Has(PermCat.Accounting.CurrencyManage))
                throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
            var code = _txtCode.Text.Trim().ToUpperInvariant();
            if (code.Length != 3 || !code.All(char.IsLetter))
                throw new InvalidOperationException(T("CurrencyCard.CodeRequired"));
            var catalog = Catalog(code);
            // Arabic name alone suffices (and vice versa): the other
            // name falls back instead of blocking the save.
            var nameAr = string.IsNullOrWhiteSpace(_txtNameAr.Text) ? catalog.NameAr : _txtNameAr.Text.Trim();
            var nameEn = string.IsNullOrWhiteSpace(_txtNameEn.Text)
                ? (string.IsNullOrWhiteSpace(nameAr) ? catalog.NameEn : nameAr)
                : _txtNameEn.Text.Trim();
            var currency = new Currency
            {
                Id = _loadedId ?? Guid.NewGuid(),
                Code = code,
                NameEn = nameEn,
                NameAr = string.IsNullOrWhiteSpace(nameAr) ? null : nameAr,
                Symbol = string.IsNullOrWhiteSpace(_txtSymbol.Text) ? catalog.Symbol : _txtSymbol.Text.Trim(),
                FractionName = string.IsNullOrWhiteSpace(_txtFraction.Text)
                    ? (string.IsNullOrWhiteSpace(catalog.Fraction) ? null : catalog.Fraction)
                    : _txtFraction.Text.Trim(),
                IsActive = _chkActive.IsChecked == true
            };
            await service.SaveCurrencyAsync(CurrentCompanyCode, currency, CurrentUserId);
            _loadedId = currency.Id;
            _txtCode.Text = currency.Code;
            // The rate fields are part of this card: Save must persist
            // them too, not silently drop them behind a "Saved" toast.
            if (!string.IsNullOrWhiteSpace(_txtRate.Text))
            {
                if (!AppHost.Permissions.Has(PermCat.Accounting.ExchangeRateManage))
                    throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
                var rate = new CurrencyRate
                {
                    CurrencyCode = currency.Code,
                    RateDate = _rateDate.SelectedDate.HasValue ? DateOnly.FromDateTime(_rateDate.SelectedDate.Value) : DateOnly.FromDateTime(DateTime.Today),
                    Rate = ParseDecimal(_txtRate.Text, "CurrencyCard.Rate"),
                    MinRate = ParseNullableDecimal(_txtMinRate.Text),
                    MaxRate = ParseNullableDecimal(_txtMaxRate.Text)
                };
                string? baseCurrency = null;
                try { baseCurrency = AppCfgSvc.Current.Currency.ExchangeRates.BaseCurrency; }
                catch (Exception cfgEx) { AppHost.Errors.Report(ErrorCodes.NonFatalInternalFailure, cfgEx, "CurCard.Save.BaseCurrency"); }
                await service.AddRateAsync(CurrentCompanyCode, rate, CurrentUserId, baseCurrency);
                await RefreshRatesAsync();
            }
            _all = await service.GetCurrenciesAsync(CurrentCompanyCode);
            ShowCurrency(currency);
            MessageBox.Show(this, T("CurrencyCard.Saved"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            _ = _nav?.RefreshAsync();
            FocusCode();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private async Task DeleteAsync()
    {
        try
        {
            var service = AppHost.MasterCards
                ?? throw new InvalidOperationException(T("MasterCards.ServiceUnavailable"));
            if (!_loadedId.HasValue)
                throw new InvalidOperationException(T("Common.SelectRecord"));
            if (!AppHost.Permissions.Has(PermCat.Accounting.CurrencyManage))
                throw new InvalidOperationException(T("MasterCards.PermissionDenied"));
            if (!DlgSvc.ConfirmDestructive(this, T("Common.ConfirmDelete"), Title))
                return;
            await service.DeleteCurrencyAsync(CurrentCompanyCode, _loadedId.Value, CurrentUserId);
            MessageBox.Show(this, T("MasterCards.Deleted"), Title, MessageBoxButton.OK, MessageBoxImage.Information);
            ResetCard();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
    }

    private void ResetCard()
    {
        _loadedId = null;
        _txtRecord.Text = (_all.Count + 1).ToString(CultureInfo.InvariantCulture);
        _txtCode.Text = string.Empty;
        _txtNameAr.Text = string.Empty;
        _txtNameEn.Text = string.Empty;
        _txtSymbol.Text = string.Empty;
        _txtFraction.Text = string.Empty;
        _txtRate.Text = string.Empty;
        _txtMinRate.Text = string.Empty;
        _txtMaxRate.Text = string.Empty;
        _rateDate.SelectedDate = DateTime.Today;
        _chkActive.IsChecked = true;
        _rates.Clear();
        _ = _nav?.RefreshAsync();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("CurrencyCard.Title");
        _chkActive.Content = T("MasterCards.Active");
        foreach (var (column, key) in _headers)
            column.Header = T(key);
        RefreshLocalizedContent(Content as DependencyObject);
    }

    private static void RefreshLocalizedContent(DependencyObject? parent)
    {
        if (parent == null) return;
        // Nav-arrow buttons carry a localization key as Tag too, but
        // their content is the central chevron, never text.
        if (parent is Button button && button.Tag is string bKey && NavArrowOffset(bKey) is null)
            button.Content = T(bKey);
        if (parent is TextBlock tb && tb.Tag is string tKey)
            tb.Text = T(tKey);
        if (parent is CheckBox check && check.Tag is string cKey)
            check.Content = T(cKey);
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            RefreshLocalizedContent(VisualTreeHelper.GetChild(parent, i));
    }

    private static void StyleButton(Button btn, string key)
    {
        btn.Content = T(key);
        btn.Margin = new Thickness(0, 0, 8, 0);
        btn.MinWidth = VisuId.ButtonMinWidth;
        btn.Tag = key;
        btn.SetResourceReference(StyleProperty, "VisuButtonStyle");
    }

    private DataGridTextColumn TextCol(string key, string path, double width)
    {
        var column = new DataGridTextColumn
        {
            Binding = new Binding(path),
            Width = new DataGridLength(width),
            Header = T(key)
        };
        _headers.Add((column, key));
        return column;
    }

    private static decimal ParseDecimal(string text, string fieldKey)
    {
        if (decimal.TryParse((text ?? string.Empty).Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var v) ||
            decimal.TryParse((text ?? string.Empty).Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out v))
            return v;
        throw new InvalidOperationException($"{T(fieldKey)}: invalid number.");
    }

    private static decimal? ParseNullableDecimal(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        if (decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.CurrentCulture, out var v) ||
            decimal.TryParse(text.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out v))
            return v;
        throw new InvalidOperationException("Invalid number format.");
    }

    /// <summary>Read-only display row for one persisted currency_rates entry.</summary>
    private sealed class RateRow
    {
        public string DateText { get; init; } = string.Empty;
        public string RateText { get; init; } = string.Empty;
        public string MinText { get; init; } = string.Empty;
        public string MaxText { get; init; } = string.Empty;

        public static RateRow From(CurrencyRate rate) => new()
        {
            DateText = rate.RateDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            RateText = rate.Rate.ToString("0.####", CultureInfo.InvariantCulture),
            MinText = rate.MinRate?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty,
            MaxText = rate.MaxRate?.ToString("0.####", CultureInfo.InvariantCulture) ?? string.Empty
        };
    }
}
