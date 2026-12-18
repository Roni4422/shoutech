using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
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

    private readonly List<(TextBlock Label, string Key)> _labels = new();
    private readonly List<(DataGridColumn Column, string Key)> _headers = new();

    private readonly ComboBox _target = new();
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
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _statusBar = new();

    private readonly Button _saveButton = new();
    private readonly Button _openSurfaceButton = new();
    private readonly Button _exportButton = new();
    private readonly Button _importButton = new();
    private readonly Button _closeButton = new();

    private Guid _companyId;

    public PrnDesWin()
    {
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

        _target.ItemsSource = PrnTgts.All
            .Select(t => new TargetChoice(t, T(t.LangKey)))
            .ToList();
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
            }
        };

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
        root.Children.Add(F2Ui.BottomBar(
            _saveButton, _openSurfaceButton, _exportButton, _importButton, _closeButton));

        var content = new Grid();
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        content.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var form = F2Ui.CreateFormGrid(1);
        _target.SelectionChanged += async (_, _) => await LoadTargetAsync();
        F2Ui.AddField(_labels, form, 0, 0, "PrnDes.Target", _target);
        F2Ui.AddField(_labels, form, 1, 0, "PrnDes.Extension", _extension);
        F2Ui.AddField(_labels, form, 2, 0, "PrnDes.Paper", _paper);
        F2Ui.AddField(_labels, form, 3, 0, "PrnDes.PageWidthMm", _pageWidthMm);
        F2Ui.AddField(_labels, form, 4, 0, "PrnDes.PageHeightMm", _pageHeightMm);
        F2Ui.AddField(_labels, form, 5, 0, "PrnDes.Landscape", _landscape);
        F2Ui.AddField(_labels, form, 6, 0, "PrnDes.MarginTopMm", _marginTopMm);
        F2Ui.AddField(_labels, form, 7, 0, "PrnDes.MarginBottomMm", _marginBottomMm);
        F2Ui.AddField(_labels, form, 8, 0, "PrnDes.MarginLeftMm", _marginLeftMm);
        F2Ui.AddField(_labels, form, 9, 0, "PrnDes.MarginRightMm", _marginRightMm);
        F2Ui.AddField(_labels, form, 10, 0, "PrnDes.ScalePercent", _scalePercent);
        F2Ui.AddField(_labels, form, 11, 0, "PrnDes.Copies", _copies);
        F2Ui.AddField(_labels, form, 12, 0, "PrnDes.RepeatHeader", _repeatHeader);
        F2Ui.AddField(_labels, form, 13, 0, "PrnDes.RepeatFooter", _repeatFooter);
        F2Ui.AddField(_labels, form, 14, 0, "PrnDes.PageNumbers", _pageNumbers);
        F2Ui.AddField(_labels, form, 15, 0, "PrnDes.ThermalCut", _thermalCut);
        F2Ui.AddField(_labels, form, 16, 0, "PrnDes.LabelColumns", _labelColumns);
        F2Ui.AddField(_labels, form, 17, 0, "PrnDes.LabelGapMm", _labelGapMm);
        var formScroll = new ScrollViewer
        {
            Content = form,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Margin = new Thickness(0, 0, 12, 0)
        };
        Grid.SetColumn(formScroll, 0);
        content.Children.Add(formScroll);

        var summaryHost = new Border { Padding = new Thickness(12) };
        summaryHost.SetResourceReference(Border.BackgroundProperty, "CardBackgroundBrush");
        summaryHost.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        summaryHost.BorderThickness = new Thickness(1);
        summaryHost.Child = _summary;
        Grid.SetColumn(summaryHost, 1);
        content.Children.Add(summaryHost);

        root.Children.Add(content);
        Content = root;
        ApplyLocalizedText();
    }

    protected override void ApplyLocalizedText()
    {
        Title = T("PrnDes.Title");
        F2Ui.ApplyTexts(_labels, _headers, new[]
        {
            _saveButton, _openSurfaceButton, _exportButton, _importButton, _closeButton
        }, T);
        if (_target.ItemsSource is List<TargetChoice>)
        {
            var selected = SelectedTarget;
            _target.ItemsSource = PrnTgts.All
                .Select(t => new TargetChoice(t, T(t.LangKey)))
                .ToList();
            _target.SelectedItem = (_target.ItemsSource as List<TargetChoice>)?
                .FirstOrDefault(c => c.Target.Key == selected.Key);
        }
        UpdateSummary();
    }

    private async Task LoadTargetAsync()
    {
        try
        {
            var target = SelectedTarget;
            _extension.Text = target.Extension;
            var setup = await LoadPageSetupAsync(target);
            LoadSetupIntoForm(setup);
            UpdateSummary();
        }
        catch (Exception ex)
        {
            ReportWindowError(ex, MessageBoxImage.Error);
        }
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
        return setup.Normalized();
    }

    private void UpdateSummary()
    {
        var target = SelectedTarget;
        var setup = SetupFromForm();
        _summary.Text =
            $"{T(target.LangKey)}\n{target.Extension}\n" +
            $"{setup.PaperKey} · {setup.WidthMm:0.##}×{setup.HeightMm:0.##} mm\n" +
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
                FileName = name + target.Extension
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
            var dialog = new OpenFileDialog { Filter = DesignFileSvc.FilterForTarget(target) };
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

/// <summary>
/// Shared print preview surface for printable business documents and reports.
/// The source paginator is retained; page setup scales its real pages onto the
/// selected paper without capturing the application window as an image.
/// </summary>
public sealed class PrintPreviewWin : BaseWin
{
    private readonly DocumentPaginator _sourcePaginator;
    private readonly string _documentName;
    private readonly string _documentTitle;
    private readonly DocumentViewer _viewer = new();
    private readonly ComboBox _paper = new();
    private readonly ComboBox _orientation = new();
    private readonly TextBox _margin = new() { Width = 54 };
    private readonly TextBox _scale = new() { Width = 54 };
    private readonly TextBlock _paperLabel = new();
    private readonly TextBlock _orientationLabel = new();
    private readonly TextBlock _marginLabel = new();
    private readonly TextBlock _scaleLabel = new();
    private readonly Button _apply = new();
    private readonly Button _print = new();
    private readonly Button _close = new();
    private PageSetup _setup;
    private PageSetupPaginator _displayPaginator;

    public PrintPreviewWin(
        Window owner,
        string documentTitle,
        string documentName,
        DocumentPaginator paginator,
        PageSetup? pageSetup = null)
    {
        _sourcePaginator = paginator ?? throw new ArgumentNullException(nameof(paginator));
        _documentTitle = string.IsNullOrWhiteSpace(documentTitle) ? T("PrintPreview.Title") : documentTitle;
        _documentName = string.IsNullOrWhiteSpace(documentName) ? _documentTitle : documentName;
        _setup = PageSetup.FromJson(pageSetup?.ToJson()) ?? PageSetup.Default();
        _displayPaginator = new PageSetupPaginator(_sourcePaginator, _setup);

        Owner = owner;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Width = 1120;
        Height = 780;
        MinWidth = 684;
        MinHeight = 384;
        BuildUi();
        ApplyLocalizedText();
        Loaded += (_, _) => RefreshDocument();
    }

    private void BuildUi()
    {
        var root = new DockPanel { Margin = new Thickness(8) };
        var toolbar = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 8),
            VerticalAlignment = VerticalAlignment.Center
        };

        _paper.ItemsSource = new[]
        {
            PageSetup.PaperA4, PageSetup.PaperA5, PageSetup.PaperA3,
            PageSetup.PaperLetter, PageSetup.PaperLegal, PageSetup.PaperCustom,
            PageSetup.PaperThermal58, PageSetup.PaperThermal80
        };
        _paper.MinWidth = 92;
        _orientation.ItemsSource = new[] { T("PrintPreview.Portrait"), T("PrintPreview.Landscape") };
        _orientation.MinWidth = 104;
        _margin.Text = _setup.MarginTopMm.ToString(CultureInfo.InvariantCulture);
        _scale.Text = _setup.ScalePercent.ToString(CultureInfo.InvariantCulture);

        foreach (var control in new Control[] { _paper, _orientation, _margin, _scale, _apply, _print, _close })
            control.Margin = new Thickness(3, 0, 3, 0);
        _paperLabel.VerticalAlignment = VerticalAlignment.Center;
        _orientationLabel.VerticalAlignment = VerticalAlignment.Center;
        _marginLabel.VerticalAlignment = VerticalAlignment.Center;
        _scaleLabel.VerticalAlignment = VerticalAlignment.Center;
        foreach (var label in new[] { _paperLabel, _orientationLabel, _marginLabel, _scaleLabel })
            label.Margin = new Thickness(8, 0, 2, 0);

        _apply.SetResourceReference(StyleProperty, "VisuButtonStyle");
        _print.SetResourceReference(StyleProperty, "VisuAccentButtonStyle");
        _close.SetResourceReference(StyleProperty, "VisuButtonStyle");
        _apply.Click += (_, _) => ApplyPageOptions();
        _print.Click += (_, _) => PrintCurrentDocument();
        _close.Click += (_, _) => Close();

        toolbar.Children.Add(_paperLabel);
        toolbar.Children.Add(_paper);
        toolbar.Children.Add(_orientationLabel);
        toolbar.Children.Add(_orientation);
        toolbar.Children.Add(_marginLabel);
        toolbar.Children.Add(_margin);
        toolbar.Children.Add(_scaleLabel);
        toolbar.Children.Add(_scale);
        toolbar.Children.Add(_apply);
        toolbar.Children.Add(_print);
        toolbar.Children.Add(_close);
        DockPanel.SetDock(toolbar, Dock.Top);
        root.Children.Add(toolbar);

        _viewer.SetResourceReference(BackgroundProperty, "WorkspaceBrush");
        _viewer.Document = new PaginatorDocumentSource(_displayPaginator);
        root.Children.Add(_viewer);
        Content = root;
    }

    private void ApplyPageOptions()
    {
        try
        {
            var next = PageSetup.FromJson(_setup.ToJson()) ?? PageSetup.Default();
            if (_paper.SelectedItem is string paperKey && paperKey != next.PaperKey)
            {
                var preset = PageSetup.ForPaper(paperKey);
                next.PaperKey = preset.PaperKey;
                if (paperKey != PageSetup.PaperCustom)
                {
                    next.WidthMm = preset.WidthMm;
                    next.HeightMm = preset.HeightMm;
                }
            }

            next.Landscape = _orientation.SelectedIndex == 1;
            if (TryReadNumber(_margin.Text, out var margin))
            {
                next.MarginTopMm = margin;
                next.MarginBottomMm = margin;
                next.MarginLeftMm = margin;
                next.MarginRightMm = margin;
            }
            if (TryReadNumber(_scale.Text, out var scale))
                next.ScalePercent = scale;

            _setup = next.Normalized();
            _displayPaginator = new PageSetupPaginator(_sourcePaginator, _setup);
            RefreshDocument();
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PrintPreviewWin.ApplyPageOptions");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static bool TryReadNumber(string? value, out double number)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out number)
           || double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out number);

    private void RefreshDocument()
    {
        _paper.SelectedItem = _setup.PaperKey;
        _orientation.SelectedIndex = _setup.Landscape ? 1 : 0;
        _margin.Text = _setup.MarginTopMm.ToString(CultureInfo.CurrentCulture);
        _scale.Text = _setup.ScalePercent.ToString(CultureInfo.CurrentCulture);
        _viewer.Document = new PaginatorDocumentSource(_displayPaginator);
    }

    private void PrintCurrentDocument()
    {
        try
        {
            var dialog = new PrintDialog();
            PrintSetSvc.ApplyDialogSettings(dialog, _setup.Copies);
            PrintSetSvc.ApplyPageSetup(dialog, _setup);
            if (dialog.ShowDialog() == true)
                dialog.PrintDocument(_displayPaginator, _documentName);
        }
        catch (Exception ex)
        {
            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "PrintPreviewWin.Print");
            MessageBox.Show(this, ex.Message, Title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    protected override void ApplyLocalizedText()
    {
        Title = $"{T("PrintPreview.Title")} - {_documentTitle}";
        _paperLabel.Text = T("PrintPreview.Paper");
        _orientationLabel.Text = T("PrintPreview.Orientation");
        _marginLabel.Text = T("PrintPreview.MarginMm");
        _scaleLabel.Text = T("PrintPreview.ScalePercent");
        _apply.Content = T("PrintPreview.Apply");
        _print.Content = T("Common.Print");
        _close.Content = T("Common.Close");
        var selectedOrientation = _orientation.SelectedIndex;
        _orientation.ItemsSource = new[] { T("PrintPreview.Portrait"), T("PrintPreview.Landscape") };
        _orientation.SelectedIndex = selectedOrientation < 0 ? (_setup.Landscape ? 1 : 0) : selectedOrientation;
    }

    private sealed class PaginatorDocumentSource : IDocumentPaginatorSource
    {
        public PaginatorDocumentSource(DocumentPaginator paginator) => DocumentPaginator = paginator;
        public DocumentPaginator DocumentPaginator { get; }
    }

    private sealed class PageSetupPaginator : DocumentPaginator
    {
        private readonly DocumentPaginator _source;
        private readonly PageSetup _setup;

        public PageSetupPaginator(DocumentPaginator source, PageSetup setup)
        {
            _source = source;
            _setup = PageSetup.FromJson(setup.ToJson()) ?? PageSetup.Default();
        }

        public override bool IsPageCountValid => _source.IsPageCountValid;
        public override int PageCount => _source.PageCount;
        public override Size PageSize
        {
            get => _setup.SizeDip();
            set { }
        }
        public override IDocumentPaginatorSource? Source => null;

        public override DocumentPage GetPage(int pageNumber)
        {
            var page = _source.GetPage(pageNumber);
            var target = PageSize;
            var margin = _setup.MarginDip();
            var availableWidth = Math.Max(1, target.Width - margin.Left - margin.Right);
            var availableHeight = Math.Max(1, target.Height - margin.Top - margin.Bottom);
            var sourceWidth = Math.Max(1, _source.PageSize.Width);
            var sourceHeight = Math.Max(1, _source.PageSize.Height);
            var fit = Math.Min(availableWidth / sourceWidth, availableHeight / sourceHeight);
            var scale = Math.Max(0.01, fit * _setup.ScalePercent / 100.0);
            var offsetX = margin.Left + (availableWidth - sourceWidth * scale) / 2;
            var offsetY = margin.Top + (availableHeight - sourceHeight * scale) / 2;

            var container = new ContainerVisual
            {
                Transform = new MatrixTransform(new Matrix(scale, 0, 0, scale, offsetX, offsetY))
            };
            container.Children.Add(page.Visual);
            return new DocumentPage(container, target, new Rect(target), new Rect(target));
        }
    }
}

