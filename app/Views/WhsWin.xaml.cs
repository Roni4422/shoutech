using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ShouTech.App;
using ShouTech.App.Common;
using ShouTech.App.Interaction;
using ShouTech.App.Services;
using ShouTech.App.Reporting;

using ShouTech.Domain;
namespace ShouTech.App.Views
{
    /// <summary>
    /// Warehouse card (v2).
    /// Inherits <see cref="BaseWin"/> for language, RTL/LTR, theme, and geometry persistence.
    /// Data contract: <see cref="MatRepo.WarehouseRec"/> and the warehouses table.
    /// All user-visible strings come from language resources via T("WhsWin.*").
    /// </summary>
    public partial class WhsWin : BaseWin, IInfoContextProvider
    {
        private const string ErrSaveFailed      = "WHS-001";
        private const string ErrDeleteFailed    = "WHS-002";
        private const string ErrLoadFailed      = "WHS-003";
        private const string ErrRepoUnavailable = "WHS-004";
        private const string ErrValidation      = "WHS-005";

        private readonly List<MatRepo.WarehouseRec> _items = new();
        private MatRepo.WarehouseRec? _current;
        private int _index = -1;

        // Global Information Window provider (INFO_WINDOW_STUDY):
        // the warehouse record currently shown by the card.
        public InfoRef? CurrentInfoRef
            => _current is { } warehouse
                ? new InfoRef(InfoKind.Warehouse, Id: warehouse.Id)
                : null;

        public InfoContext? CurrentInfoContext => null;

        private bool _isNew;
        private bool _isLoading;
        private bool _isBusy;
        private bool _repoAvailable = true;
        private bool _suppressTree;
        private bool _advanced;
        private bool _editing;
        private bool _dirty;
        private bool _suppressDirty;
        private string _nextAutoCode = string.Empty;

        // -----------------------------------------------------------------
        // BaseWin overrides
        // -----------------------------------------------------------------

        protected override string PrefKey => "WhsWin";

        // Owner sides 2026-12-23: Arabic directory RIGHT, fields
        // LEFT; English mirrored (explicit columns).
        private void ApplySectionSides()
        {
            var arabic = System.Globalization.CultureInfo.CurrentUICulture
                .TwoLetterISOLanguageName == "ar";
            Grid.SetColumn(DirectorySection, arabic ? 2 : 0);
            Grid.SetColumn(FieldsSection, arabic ? 0 : 2);
            var cols = SectionsGrid.ColumnDefinitions;
            cols[0].Width = arabic ? new GridLength(1, GridUnitType.Star) : new GridLength(220);
            cols[0].MinWidth = arabic ? 0 : 160;
            cols[2].Width = arabic ? new GridLength(220) : new GridLength(1, GridUnitType.Star);
            cols[2].MinWidth = arabic ? 160 : 0;
        }

        protected override void ApplyLocalizedText()
        {
            ApplySectionSides();
            Title = T("WhsWin.Title");

            SafeSet(LblAutoCode,  T("WhsWin.AutoCode"));
            SafeSet(LblCardNo,    T("WhsWin.CardNo"));
            SafeSet(LblName,      T("WhsWin.Name"));
            SafeSet(LblNameEn,    T("WhsWin.NameLatin"));
            SafeSet(LblParent,    T("WhsWin.Parent"));
            SafeSet(LblAdvanced,  T("WhsWin.Advanced"));
            SafeSet(LblTreeTitle, T("WhsWin.TreeTitle"));
            SafeSet(LblAddress,   T("WhsWin.Address"));
            SafeSet(LblCity,      T("WhsWin.City"));
            SafeSet(LblRegion,    T("WhsWin.Region"));
            SafeSet(LblCountry,   T("WhsWin.Country"));
            SafeSet(LblPhone,     T("WhsWin.Phone"));
            SafeSet(LblLocation,  T("WhsWin.Location"));
            SafeSet(LblNotes,     T("WhsWin.Notes"));

            if (ChkDefault != null) ChkDefault.Content = T("WhsWin.IsDefault");
            if (ChkActive  != null) ChkActive.Content  = T("WhsWin.IsActive");

            SafeSet(BtnNew,    T("WhsWin.New"));
            SafeSet(BtnEdit,   T("WhsWin.Edit"));
            SafeSet(BtnSave,   T("WhsWin.Save"));
            SafeSet(BtnDelete, T("WhsWin.Delete"));
            SafeSet(BtnClose,  T("WhsWin.Close"));

            if (CtxEdit != null)        CtxEdit.Header        = T("WhsWin.CtxEdit");
            if (CtxDelete != null)      CtxDelete.Header      = T("WhsWin.CtxDelete");
            if (CtxStockCount != null)  CtxStockCount.Header  = T("WhsWin.CtxStockCount");
            if (CtxStockAdjust != null) CtxStockAdjust.Header = T("WhsWin.CtxStockAdjust");

            if (BtnFirst != null) BtnFirst.ToolTip = T("Common.First");
            if (BtnPrev != null)  BtnPrev.ToolTip  = T("Common.Prev");
            if (BtnNext != null)  BtnNext.ToolTip  = T("Common.Next");
            if (BtnLast != null)  BtnLast.ToolTip  = T("Common.Last");
            if (TglAdvanced != null) TglAdvanced.ToolTip = T("WhsWin.AdvancedHint");
            if (TxtAutoCode != null) TxtAutoCode.ToolTip = T("WhsWin.AutoCodeHint");

            RefreshModeBadge();
            RefreshStatusBar();
            RefreshPositionLabel();

            // Rebuild parent combo so the "(No Parent)" caption follows the language.
            if (CmbParent != null && !_isLoading)
            {
                var selectedCode = (CmbParent.SelectedItem as MatRepo.WarehouseRec)?.Code;
                FillParentCombo(_current?.Code);
                if (selectedCode.HasValue && selectedCode.Value > 0)
                {
                    CmbParent.SelectedItem = _items
                        .FirstOrDefault(x => x.Code == selectedCode.Value);
                }
                else if (CmbParent.Items.Count > 0)
                {
                    CmbParent.SelectedIndex = 0;
                }


            }
        }

        protected override void OnLanguageChanged()
        {
            if (!_isLoading && _items.Count > 0)
                BuildTree(_current?.Id);
        }

        // -----------------------------------------------------------------
        // Constructor
        // -----------------------------------------------------------------

        public WhsWin()
        {
            try
            {
                InitializeComponent();
                VisuId.ApplyWindow(this);
                AttachSerialSearch(
                    TxtAutoCode,
                    typed => Task.FromResult(FetchTypedWarehouseNumber(typed)),
                    CurrentSerialNumber);

                Loaded += (_, _) =>
                {
                    try
                    {
                        ReloadAll();
                        ApplyLocalizedText();
                    }
                    catch (Exception ex)
                    {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.WhsWin");
                        ShowToast(false, T("WhsWin.LoadFailed"), ErrLoadFailed, ex.Message);
                    }
                };

                Closing += OnClosingDirtyCheck;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.WhsWin");
                DlgSvc.Error(null, T("WhsWin.LoadFailed") + "\n\n" + ex.Message, T("Common.Error"));
            }
        }

        // -----------------------------------------------------------------
        // Dirty tracking
        // -----------------------------------------------------------------

        private void MarkDirty()
        {
            if (_suppressDirty || _isLoading || (!_editing && !_isNew)) return;
            if (_dirty) return;
            _dirty = true;
            UpdateTitleDirty();
            SafeEnable(BtnSave, _repoAvailable);
        }

        private void ClearDirty()
        {
            _dirty = false;
            UpdateTitleDirty();
        }

        private void UpdateTitleDirty()
        {
            var baseTitle = T("WhsWin.Title");
            Title = _dirty ? baseTitle + " *" : baseTitle;
        }

        private void Field_Changed(object sender, RoutedEventArgs e) => MarkDirty();
        private void Field_Changed(object sender, TextChangedEventArgs e) => MarkDirty();
        private void Field_Changed(object sender, SelectionChangedEventArgs e) => MarkDirty();

        private void OnClosingDirtyCheck(object? sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_dirty) return;

            var result = DlgSvc.AskYesNoCancel(this, T("WhsWin.UnsavedChanges"), T("Common.Confirm"));

            if (result == DlgSvc.Choice.Cancel)
            {
                e.Cancel = true;
                return;
            }

            if (result == DlgSvc.Choice.Yes)
            {
                if (!ValidateInput()) { e.Cancel = true; return; }
                try
                {
                    if (_isNew) SaveNewWarehouse();
                    else SaveExistingWarehouse();
                    ClearDirty();
                }
                catch (Exception exL211)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL211, "WhsWin.xaml.OnClosingDirtyCheck");
                    e.Cancel = true;
                }
            }
        }

        // -----------------------------------------------------------------
        // Keyboard shortcuts
        // -----------------------------------------------------------------

        private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.S && Keyboard.Modifiers == ModifierKeys.Control)
            {
                if (BtnSave?.IsEnabled == true) Save_Click(BtnSave, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.F2)
            {
                if (BtnEdit?.IsEnabled == true) Edit_Click(BtnEdit, new RoutedEventArgs());
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                if (_editing || _isNew)
                {
                    if (_dirty && !AskConfirm("WhsWin.DiscardChanges"))
                        return;

                    ClearDirty();
                    if (_items.Count > 0) ShowAt(_index >= 0 ? _index : 0);
                    else PrepareNew();
                }
                else
                {
                    Close();
                }
                e.Handled = true;
            }
        }

        // -----------------------------------------------------------------
        // Load / Reload
        // -----------------------------------------------------------------

        private void ReloadAll()
        {
            _isLoading = true;
            _suppressDirty = true;
            try
            {
                LoadItems();
                BuildTree();
                FillParentCombo();

                // Entry windows always start in a fresh, editable record.
                // Existing warehouses remain reachable from the tree and navigator.
                PrepareNew();
            }
            finally
            {
                _isLoading = false;
                _suppressDirty = false;
                ClearDirty();
                RefreshStatusBar();
            }
        }

        private void LoadItems()
        {
            _items.Clear();
            try
            {
                // Master list must include inactive warehouses: the consumer
                // loader filters is_active = 1, which hid deactivated rows
                // from this window forever (no way to reactivate them).
                var list = MatRepo.LoadAllWarehouses();
                if (list != null)
                {
                    _items.AddRange(list
                        .Where(x => x != null && !x.IsDeleted)
                        .OrderBy(x => x.Id));
                }
                _repoAvailable = true;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.LoadItems");
                _repoAvailable = false;
                ShowToast(false, T("WhsWin.LoadFailed"), ErrLoadFailed, ex.Message);
            }
        }

        // -----------------------------------------------------------------
        // Parent combo + Tree
        // -----------------------------------------------------------------

        private void FillParentCombo(long? excludeCode = null)
        {
            if (CmbParent == null) return;

            var noParent = new MatRepo.WarehouseRec
            {
                Id = 0,
                Code = 0,
                Name = T("WhsWin.NoParent"),
                IsActive = true,
                IsDeleted = false
            };

            var options = new List<MatRepo.WarehouseRec> { noParent };
            // Exclude the edited warehouse AND its descendants: offering
            // a descendant as parent creates a cycle whose members vanish
            // from the tree. The stored parent stays offered even when
            // inactive, so an unrelated save cannot silently unparent.
            var excluded = new HashSet<long>();
            if (excludeCode.HasValue)
            {
                excluded.Add(excludeCode.Value);
                var frontier = new Queue<long>(new[] { excludeCode.Value });
                while (frontier.Count > 0)
                {
                    var code = frontier.Dequeue();
                    foreach (var child in _items.Where(x => x.ParentCode == code))
                    {
                        if (excluded.Add(child.Code))
                            frontier.Enqueue(child.Code);
                    }
                }
            }
            var storedParentCode = _current?.ParentCode;
            options.AddRange(_items.Where(x =>
                !excluded.Contains(x.Code) &&
                (x.IsActive || (storedParentCode.HasValue && x.Code == storedParentCode.Value))));

            CmbParent.ItemsSource = null;
            CmbParent.ItemsSource = options;
            CmbParent.SelectedIndex = 0;
        }

        private long? GetParentCode()
        {
            if (CmbParent?.SelectedItem is not MatRepo.WarehouseRec parent)
                return null;
            return parent.Code > 0 ? parent.Code : null;
        }

        private void BuildTree(long? selectId = null)
        {
            if (TreeWhs == null) return;

            _suppressTree = true;
            try
            {
                TreeWhs.Items.Clear();

                var roots = _items
                    .Where(x => !x.ParentCode.HasValue || x.ParentCode.Value == 0
                                || !_items.Any(p => p.Code == x.ParentCode.Value))
                    .OrderBy(x => x.Code);

                foreach (var root in roots)
                {
                    var node = CreateNode(root);
                    AttachChildren(node, root.Code);
                    TreeWhs.Items.Add(node);
                }

                if (selectId.HasValue)
                    SelectTreeNode(selectId.Value);
            }
            finally
            {
                _suppressTree = false;
            }
        }

        private static TreeViewItem CreateNode(MatRepo.WarehouseRec rec)
        {
            var header = rec.Display;
            if (!rec.IsActive)
                header += " [off]";

            return new TreeViewItem
            {
                Header = header,
                Tag = rec,
                IsExpanded = true,
                FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12.5)
            };
        }

        private void AttachChildren(TreeViewItem parent, long parentCode)
        {
            foreach (var child in _items
                .Where(x => x.ParentCode == parentCode)
                .OrderBy(x => x.Code))
            {
                var node = CreateNode(child);
                AttachChildren(node, child.Code);
                parent.Items.Add(node);
            }
        }

        private void TreeWhs_SelectedItemChanged(
            object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_suppressTree || _isLoading || _isBusy) return;
            if (e.NewValue is not TreeViewItem item) return;
            if (item.Tag is not MatRepo.WarehouseRec rec) return;

            if (_dirty)
            {
                if (!AskConfirm("WhsWin.DiscardChanges"))
                {
                    if (_current != null) SelectTreeNode(_current.Id);
                    return;
                }
                ClearDirty();
            }

            var idx = _items.FindIndex(x => x.Id == rec.Id);
            if (idx >= 0) ShowAt(idx);
        }

        private void SelectTreeNode(long id)
        {
            _suppressTree = true;
            try
            {
                var node = FindNode(TreeWhs.Items, id);
                if (node != null)
                {
                    node.IsSelected = true;
                    node.BringIntoView();
                }
            }
            finally
            {
                _suppressTree = false;
            }
        }

        private static TreeViewItem? FindNode(ItemCollection items, long id)
        {
            foreach (TreeViewItem node in items)
            {
                if (node.Tag is MatRepo.WarehouseRec rec && rec.Id == id)
                    return node;
                var found = FindNode(node.Items, id);
                if (found != null) return found;
            }
            return null;
        }

        // -----------------------------------------------------------------
        // Show / Prepare
        // -----------------------------------------------------------------

        private void ShowAt(int index)
        {
            if (index < 0 || index >= _items.Count) return;

            _suppressDirty = true;
            try
            {
                _index = index;
                _current = _items[index];
                _isNew = false;
                _editing = false;
                PublishInfoSelection();

                BindRecord(_current);
                SetEditable(false);
                SelectTreeNode(_current.Id);
                RefreshModeBadge();
                RefreshPositionLabel();
                ClearFieldError();
                ClearDirty();
            }
            finally
            {
                _suppressDirty = false;
            }
        }

        private void BindRecord(MatRepo.WarehouseRec rec)
        {
            // Always Western digits (0-9), never Arabic-Indic numerals.
            SafeSet(TxtAutoCode, rec.Code > 0 ? FormatWestern(rec.Code) : "");
            SafeSet(TxtCardNo, rec.CardNo > 0 ? FormatWestern(rec.CardNo) : "");
            SafeSet(TxtName,    rec.Name ?? "");
            SafeSet(TxtNameEn,  rec.NameEn ?? "");
            SafeSet(TxtAddress, rec.Address ?? "");
            SafeSet(TxtCity,    rec.City ?? "");
            SafeSet(TxtRegion,  rec.Region ?? "");
            SafeSet(TxtCountry, rec.Country ?? "");
            SafeSet(TxtPhone,   rec.Phone ?? "");
            SafeSet(TxtAisle,   rec.Aisle ?? "");
            SafeSet(TxtRack,    rec.Rack ?? "");
            SafeSet(TxtShelf,   rec.Shelf ?? "");
            SafeSet(TxtNotes,   rec.Notes ?? "");

            if (ChkDefault != null) ChkDefault.IsChecked = rec.IsDefault;
            if (ChkActive  != null) ChkActive.IsChecked  = rec.IsActive;

            FillParentCombo(rec.Code);
            if (CmbParent != null)
            {
                if (rec.ParentCode.HasValue && rec.ParentCode.Value > 0)
                {
                    var match = _items.FirstOrDefault(x => x.Code == rec.ParentCode.Value);
                    CmbParent.SelectedItem = match
                        ?? CmbParent.Items.Cast<MatRepo.WarehouseRec>().FirstOrDefault();
                }
                else
                {
                    CmbParent.SelectedIndex = 0;
                }
            }

            SafeEnable(BtnDelete, true);
            SafeEnable(BtnEdit, true);
        }

        private void PrepareNew()
        {
            _suppressDirty = true;
            try
            {
                _isNew = true;
                _editing = true;
                _current = null;
                _index = -1;

                _nextAutoCode = FormatWestern(MatRepo.NextWarehouseCode());
                SafeSet(TxtAutoCode, _nextAutoCode);
                SafeSet(TxtCardNo, SuggestNextCardNo());
                SafeSet(TxtName, "");
                SafeSet(TxtNameEn, "");
                SafeSet(TxtAddress, "");
                SafeSet(TxtCity, "");
                SafeSet(TxtRegion, "");
                SafeSet(TxtCountry, "");
                SafeSet(TxtPhone, "");
                SafeSet(TxtAisle, "");
                SafeSet(TxtRack, "");
                SafeSet(TxtShelf, "");
                SafeSet(TxtNotes, "");

                if (ChkDefault != null) ChkDefault.IsChecked = false;
                if (ChkActive  != null) ChkActive.IsChecked  = true;

                FillParentCombo();
                if (CmbParent != null) CmbParent.SelectedIndex = 0;

                SetEditable(true);
                SafeEnable(BtnDelete, false);
                SafeEnable(BtnEdit, false);
                RefreshModeBadge();
                RefreshPositionLabel();
                ClearFieldError();
                ClearDirty();

                try { TxtCardNo?.Focus(); TxtCardNo?.SelectAll(); } catch (Exception exL555) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL555, "WhsWin.xaml.PrepareNew"); }
            }
            finally
            {
                _suppressDirty = false;
            }
        }

        private string CurrentSerialNumber()
            => _current is not null && !_isNew
                ? FormatWestern(_current.Code)
                : string.IsNullOrWhiteSpace(_nextAutoCode)
                    ? FormatWestern(MatRepo.NextWarehouseCode())
                    : _nextAutoCode;

        private bool FetchTypedWarehouseNumber(string typed)
        {
            try
            {
                var currentId = _current?.Id;
                LoadItems();
                BuildTree(currentId);
                FillParentCombo(_current?.Code);
                var index = -1;
                if (long.TryParse(typed, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var number))
                {
                    index = _items.FindIndex(x => x.Code == number);
                    if (index < 0) index = _items.FindIndex(x => x.CardNo == number);
                    if (index < 0) index = _items.FindIndex(x => x.Id == number);
                }
                if (index < 0)
                {
                    AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                        new InvalidOperationException($"No warehouse record carries number {typed}."),
                        "WhsWin.FetchTypedWarehouseNumber");
                    ShowToast(false, T("RecordNavigation.NotFound"), ErrLoadFailed);
                    return false;
                }
                if (!_isNew && _current?.Id == _items[index].Id)
                {
                    SafeSet(TxtAutoCode, CurrentSerialNumber());
                    return true;
                }
                if (_dirty && !AskConfirm("WhsWin.DiscardChanges"))
                    return false;
                ClearDirty();
                ShowAt(index);
                return _current?.Id == _items[index].Id;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "WhsWin.FetchTypedWarehouseNumber");
                return false;
            }
        }

        private static string SuggestNextCardNo()
            => MatRepo.NextWarehouseCardNo().ToString(CultureInfo.InvariantCulture);

        // -----------------------------------------------------------------
        // Edit mode
        // -----------------------------------------------------------------

        private void SetEditable(bool editable)
        {
            _editing = editable;

            SafeReadOnly(TxtCardNo,  !editable);
            SafeReadOnly(TxtName,    !editable);
            SafeReadOnly(TxtNameEn,  !editable);
            SafeReadOnly(TxtAddress, !editable);
            SafeReadOnly(TxtCity,    !editable);
            SafeReadOnly(TxtRegion,  !editable);
            SafeReadOnly(TxtCountry, !editable);
            SafeReadOnly(TxtPhone,   !editable);
            SafeReadOnly(TxtAisle,   !editable);
            SafeReadOnly(TxtRack,    !editable);
            SafeReadOnly(TxtShelf,   !editable);
            SafeReadOnly(TxtNotes,   !editable);

            if (CmbParent  != null) CmbParent.IsEnabled  = editable;
            if (ChkDefault != null) ChkDefault.IsEnabled = editable;
            if (ChkActive  != null) ChkActive.IsEnabled  = editable;

            SafeEnable(BtnSave, editable && _repoAvailable);
            SafeEnable(BtnEdit, !editable && _current != null);
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            if (_current == null || _isBusy) return;
            SetEditable(true);
            RefreshModeBadge();
            try { TxtName?.Focus(); } catch (Exception exL605) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL605, "WhsWin.xaml.Edit_Click"); }
        }

        private void Advanced_Toggled(object sender, RoutedEventArgs e)
        {
            _advanced = TglAdvanced?.IsChecked == true;
            if (PnlAdvanced != null)
                PnlAdvanced.Visibility = _advanced ? Visibility.Visible : Visibility.Collapsed;
            // Owner 2026-12-18: Advanced on grows the window to fit
            // the advanced fields; off returns to the small size.
            Height = _advanced ? 560 : 440;
        }

        // -----------------------------------------------------------------
        // Validation
        // -----------------------------------------------------------------

        private bool ValidateInput()
        {
            ClearFieldError();

            var cardText = (TxtCardNo?.Text ?? "").Trim();
            if (string.IsNullOrWhiteSpace(cardText)
                || !long.TryParse(cardText, NumberStyles.Integer,
                    CultureInfo.InvariantCulture, out var cardNo)
                || cardNo <= 0)
            {
                ShowFieldError(TxtCardNo, T("WhsWin.CardNoInvalid"));
                return false;
            }

            var currentId = _isNew ? (long?)null : _current?.Id;
            if (_items.Any(x =>
                    x.CardNo == cardNo &&
                    (!currentId.HasValue || x.Id != currentId.Value)))
            {
                ShowFieldError(TxtCardNo, T("WhsWin.CardNoDuplicate"));
                return false;
            }

            if (string.IsNullOrWhiteSpace(TxtName?.Text))
            {
                ShowFieldError(TxtName, T("WhsWin.NameRequired"));
                return false;
            }

            if (_current != null
                && CmbParent?.SelectedItem is MatRepo.WarehouseRec parent
                && parent.Code > 0)
            {
                // Reject self-parenting and any cycle through descendants.
                var seen = new HashSet<long>();
                long? cursor = parent.Code;
                while (cursor.HasValue && cursor.Value > 0 && seen.Add(cursor.Value))
                {
                    if (cursor.Value == _current.Code)
                    {
                        ShowFieldError(null, T("WhsWin.InvalidParent"));
                        return false;
                    }
                    cursor = _items.FirstOrDefault(x => x.Code == cursor.Value)?.ParentCode;
                }
            }

            return true;
        }

        private void ShowFieldError(TextBox? box, string message)
        {
            if (TxtFieldError != null)
            {
                TxtFieldError.Text = message;
                TxtFieldError.Visibility = Visibility.Visible;
            }

            if (box != null)
            {
                box.BorderBrush = TryFindResource("ErrorBrush") as Brush
                                  ?? Brushes.IndianRed;
                try { box.Focus(); box.SelectAll(); } catch (Exception exL672) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL672, "WhsWin.xaml.ShowFieldError"); }

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2.5) };
                timer.Tick += (_, _) =>
                {
                    timer.Stop();
                    try { box.ClearValue(Border.BorderBrushProperty); } catch (Exception exL678) {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL678, "WhsWin.xaml.ShowFieldError"); }
                };
                timer.Start();
            }

            ShowToast(false, message, ErrValidation);
        }

        private void ClearFieldError()
        {
            if (TxtFieldError != null)
            {
                TxtFieldError.Text = "";
                TxtFieldError.Visibility = Visibility.Collapsed;
            }
        }

        // -----------------------------------------------------------------
        // Save / Delete / New
        // -----------------------------------------------------------------

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            if (!_repoAvailable)
            {
                ShowToast(false, T("WhsWin.RepoUnavailable"), ErrRepoUnavailable);
                return;
            }

            if (!ValidateInput()) return;

            _isBusy = true;
            try
            {
                if (_isNew)
                    SaveNewWarehouse();
                else
                    SaveExistingWarehouse();

                ClearDirty();
                ShowToast(true, _isNew ? T("WhsWin.Saved") : T("WhsWin.Updated"));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.Save_Click");
                ShowToast(false, T("WhsWin.NotSaved"), ErrSaveFailed, ex.Message);
            }
            finally
            {
                _isBusy = false;
                RefreshStatusBar();
            }
        }

        private void SaveNewWarehouse()
        {
            var rec = BuildRecFromForm();
            var saved = MatRepo.SaveWarehouse(rec, isNew: true);

            _items.Add(saved);
            _items.Sort((a, b) => a.Code.CompareTo(b.Code));

            FillParentCombo();
            BuildTree(saved.Id);

            // Keep the saved warehouse in the directory, then prepare the
            // next new card instead of leaving the form on the saved record.
            PrepareNew();
        }

        private void SaveExistingWarehouse()
        {
            if (_current == null) return;

            var rec = BuildRecFromForm();
            rec.Id = _current.Id;
            rec.Code = _current.Code;

            var saved = MatRepo.SaveWarehouse(rec, isNew: false);

            var idx = _items.FindIndex(x => x.Id == saved.Id);
            if (idx >= 0) _items[idx] = saved;

            FillParentCombo(saved.Code);
            BuildTree(saved.Id);
            ShowAt(idx >= 0 ? idx : _index);
        }

        private MatRepo.WarehouseRec BuildRecFromForm()
        {
            long.TryParse((TxtCardNo?.Text ?? "").Trim(),
                NumberStyles.Integer, CultureInfo.InvariantCulture, out var cardNo);

            return new MatRepo.WarehouseRec
            {
                CardNo     = cardNo,
                Name     = (TxtName?.Text ?? "").Trim(),
                NameEn     = (TxtNameEn?.Text ?? "").Trim(),
                ParentCode = GetParentCode(),
                IsDefault  = ChkDefault?.IsChecked == true,
                IsActive   = ChkActive?.IsChecked != false,
                Address    = NullIfEmpty(TxtAddress?.Text),
                City       = NullIfEmpty(TxtCity?.Text),
                Region     = NullIfEmpty(TxtRegion?.Text),
                Country    = NullIfEmpty(TxtCountry?.Text),
                Phone      = NullIfEmpty(TxtPhone?.Text),
                Aisle      = NullIfEmpty(TxtAisle?.Text),
                Rack       = NullIfEmpty(TxtRack?.Text),
                Shelf      = NullIfEmpty(TxtShelf?.Text),
                Notes      = NullIfEmpty(TxtNotes?.Text)
            };
        }

        private static string? NullIfEmpty(string? s)
        {
            var t = s?.Trim();
            return string.IsNullOrEmpty(t) ? null : t;
        }

        private void New_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;

            if (_dirty && !AskConfirm("WhsWin.DiscardChanges"))
                return;

            ClearDirty();
            PrepareNew();
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _current == null || _isNew) return;

            var msg = FormatLoc(
                T("WhsWin.DeleteConfirm"),
                _current.Code,
                _current.Name ?? "");

            
                if (!DlgSvc.ConfirmDestructive(this, msg, T("WhsWin.DeleteConfirmTitle"))) return;

            _isBusy = true;
            try
            {
                MatRepo.SoftDeleteWarehouse(_current.Id);
                _items.RemoveAll(x => x.Id == _current.Id);

                FillParentCombo();
                BuildTree();

                if (_items.Count == 0) PrepareNew();
                else ShowAt(_items.Count - 1);

                ClearDirty();
                ShowToast(true, T("WhsWin.Deleted"));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.Delete_Click");
                ShowToast(false, T("WhsWin.NotDeleted"), ErrDeleteFailed, ex.Message);
            }
            finally
            {
                _isBusy = false;
                RefreshStatusBar();
            }
        }

        // -----------------------------------------------------------------
        // Navigation
        // -----------------------------------------------------------------


        private void NavigateWarehouses(int offset)
        {
            if (_isBusy || _items.Count == 0) return;
            var currentIndex = _isNew ? _items.Count : _index;
            var target = ResolveSerialNavigationTarget(currentIndex, _items.Count, offset);
            if (!_isNew && target == _index) return;
            if (_dirty && !AskConfirm("WhsWin.DiscardChanges"))
            {
                SafeSet(TxtAutoCode, CurrentSerialNumber());
                return;
            }
            ClearDirty();
            ShowAt(target);
        }

        private void First_Click(object sender, RoutedEventArgs e) => NavigateWarehouses(int.MinValue);
        private void Last_Click(object sender, RoutedEventArgs e) => NavigateWarehouses(int.MaxValue);
        private void Prev_Click(object sender, RoutedEventArgs e) => NavigateWarehouses(-1);
        private void PrevTen_Click(object sender, RoutedEventArgs e) => NavigateWarehouses(-10);
        private void Next_Click(object sender, RoutedEventArgs e) => NavigateWarehouses(1);
        private void NextTen_Click(object sender, RoutedEventArgs e) => NavigateWarehouses(10);


        // -----------------------------------------------------------------
        // Tree context menu
        // -----------------------------------------------------------------

        private MatRepo.WarehouseRec? GetTreeContextWarehouse()
        {
            if (TreeWhs?.SelectedItem is TreeViewItem item
                && item.Tag is MatRepo.WarehouseRec rec)
                return rec;
            return _current;
        }

        private void TreeCtxMenu_Opened(object sender, RoutedEventArgs e)
        {
            var has = GetTreeContextWarehouse() != null && !_isNew;
            if (CtxEdit != null)        CtxEdit.IsEnabled = has;
            if (CtxDelete != null)      CtxDelete.IsEnabled = has && _repoAvailable;
            var canPostStock = has && GetTreeContextWarehouse()?.IsActive == true;
            if (CtxStockCount != null)  CtxStockCount.IsEnabled = canPostStock;
            if (CtxStockAdjust != null) CtxStockAdjust.IsEnabled = canPostStock;
        }

        private void CtxEdit_Click(object sender, RoutedEventArgs e)
        {
            var rec = GetTreeContextWarehouse();
            if (rec == null) return;
            var idx = _items.FindIndex(x => x.Id == rec.Id);
            if (idx < 0) return;
            if (_dirty && !AskConfirm("WhsWin.DiscardChanges")) return;
            ClearDirty();
            ShowAt(idx);
            Edit_Click(sender, e);
        }

        private void CtxDelete_Click(object sender, RoutedEventArgs e)
        {
            var rec = GetTreeContextWarehouse();
            if (rec == null) return;
            var idx = _items.FindIndex(x => x.Id == rec.Id);
            if (idx >= 0)
            {
                ShowAt(idx);
                Delete_Click(sender, e);
            }
        }

        private void CtxStockCount_Click(object sender, RoutedEventArgs e)
        {
            var rec = GetTreeContextWarehouse();
            if (rec?.IsActive != true) return;
            OpenStockCount(this, rec.Id);
        }

        private void CtxStockAdjust_Click(object sender, RoutedEventArgs e)
        {
            var rec = GetTreeContextWarehouse();
            if (rec?.IsActive != true) return;
            OpenStockCount(this, rec.Id, isAdjustment: true);
        }

        /// <summary>Modeless stock count (Man 2026-12-30):
        /// <paramref name="onClosed"/> receives true when a
        /// settlement was saved from the count.</summary>
        public static void OpenStockCount(
            Window? owner,
            long? warehouseId = null,
            bool isAdjustment = false,
            Action<bool>? onClosed = null)
        {
            try
            {
                var warehouses = MatRepo.LoadWarehouses()
                    .Where(x => x.IsActive && !x.IsDeleted)
                    .OrderBy(x => x.Id)
                    .ToList();
                if (warehouses.Count == 0)
                    throw new InvalidOperationException("There are no active warehouses.");

                if (warehouseId is long fixedId && warehouses.All(x => x.Id != fixedId))
                    throw new InvalidOperationException("The selected warehouse is unavailable or inactive.");

                var picker = new ComboBox
                {
                    ItemsSource = warehouses,
                    DisplayMemberPath = nameof(MatRepo.WarehouseRec.Display),
                    SelectedValuePath = nameof(MatRepo.WarehouseRec.Id),
                    SelectedValue = warehouseId ?? warehouses[0].Id,
                    IsEnabled = warehouseId is null,
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthLong,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                picker.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
                var pickerShell = new Border
                {
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthLong,
                    BorderBrush = System.Windows.Application.Current?.TryFindResource("BorderBrush") as Brush,
                    Background = System.Windows.Application.Current?.TryFindResource("FieldBackgroundBrush") as Brush,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(6),
                    Child = picker,
                    Margin = new Thickness(8, 0, 0, 0)
                };
                var reason = new TextBox { MinWidth = 360, MaxLength = 500 };
                reason.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
                var grid = new DataGrid
                {
                    AutoGenerateColumns = false,
                    CanUserAddRows = false,
                    CanUserDeleteRows = false,
                    IsReadOnly = false,
                    Margin = new Thickness(0, 8, 0, 8),
                };
                grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
                grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
                grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
                grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
                var rows = new List<StockCountRow>();
                System.ComponentModel.ICollectionView? rowsView = null;
                long? selectedItemId = null;
                long? loadedWarehouseId = null;
                // Owner design 2026-12-18: few fields only - from/to
                // dates, item name search, class search below it,
                // cost center; main buttons at the bottom with
                // Preview and Print. Every search field searches
                // itself on Enter (no lookup/magnifier button).
                // Wide search above the table (owner 2027-01-01):
                // about half the table width.
                var itemFilter = new TextBox
                {
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthLong,
                    MaxWidth = 520
                };                var itemFilter = new TextBox { MinWidth = ShouTech.App.Services.VisuId.FieldWidthLong };
                itemFilter.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
                var classFilter = new TextBox { MinWidth = ShouTech.App.Services.VisuId.FieldWidthLong };
                classFilter.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
                var costCenterFilter = new TextBox { MinWidth = ShouTech.App.Services.VisuId.FieldWidthLong };
                costCenterFilter.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
                var dateFrom = new DatePicker
                {
                    SelectedDate = new DateTime(AppClock.Today.Year, AppClock.Today.Month, 1),
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthMedium
                };
                var dateTo = new DatePicker
                {
                    SelectedDate = AppClock.Today,
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthMedium
                };
                // Counting unit (owner 2026-12-18): first/second/
                // third... unit of each item; counted quantity
                // is entered in that unit and converted by its
                // equivalent. Position is unlimited.
                var unitPicker = new ComboBox
                {
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthMedium,
                    SelectedIndex = 0
                };
                unitPicker.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
                // Fixed five unit choices (owner 2027-01-01): the
                // first..fifth unit of each item — never a list of
                // every unit name in the company.
                for (var i = 1; i <= 5; i++)
                    unitPicker.Items.Add(T("Inventory.StockCountUnit" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));                var unitPicker = new ComboBox
                {
                    MinWidth = ShouTech.App.Services.VisuId.FieldWidthMedium,
                    SelectedIndex = 0
                };
                unitPicker.SetResourceReference(StyleProperty, "VisuComboBoxStyle");
                var countingUnitIndex = 0;
                var onlyDifferences = false;
                HashSet<string>? selectedClassCodes = null;
                var classDisplay = string.Empty;
                var selectedCostCenter = string.Empty;
                var costCenterDisplay = string.Empty;
                var summary = new TextBlock { Margin = new Thickness(0, 4, 0, 0) };
                bool TryDecimal(string text, out decimal value)
                    => decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out value);

                void RefreshRowsView()
                {
                    rowsView?.Refresh();
                    UpdateSummary();
                }void RefreshRowsView()
                {
                    rowsView?.Refresh();
                    grid.Items.Refresh();
                    UpdateSummary();
                }

                void UpdateSummary()
                {
                    var changed = 0;
                    var invalid = 0;
                    foreach (var row in rows)
                    {
                        if (!TryDecimal(row.CountedQtyText, out var counted) ||
                            counted < 0)
                        {
                            invalid++;
                            continue;
                        }
                        if (counted * row.DisplayFactor != row.CurrentQty)
                            changed++;
                    }

                    var visible = rowsView?.Cast<object>().Count() ?? rows.Count;
                    summary.Text = FormatLoc(
                        T("Inventory.StockCountSummary"),
                        FormatWestern(rows.Count),
                        FormatWestern(visible),
                        FormatWestern(changed),
                        FormatWestern(invalid));
                }

                // Basic columns first (owner 2026-12-18): item
                // name, unit, code (الرمز), barcode; then addable
                // basic item columns; then جرد البرنامج
                // (program count), الجرد الفعلي (actual count),
                // الفرق (difference = program - actual). PRICE is
                // not this table's field: no price/cost column here
                // or in the Columns chooser.
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = T("Reports.Col.ItemName"),
                    Binding = new System.Windows.Data.Binding(nameof(StockCountRow.Name)),
                    IsReadOnly = true,
                    Width = new DataGridLength(1, DataGridLengthUnitType.Star)
                });
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = T("Inventory.StockCountUnit"),
                    Binding = new System.Windows.Data.Binding(nameof(StockCountRow.DisplayUnit)),
                    IsReadOnly = true,
                    Width = 80
                });
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = T("Reports.Col.ItemCode"),
                    Binding = new System.Windows.Data.Binding(nameof(StockCountRow.Code)),
                    IsReadOnly = true,
                    Width = 110
                });
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = T("Reports.Col.Barcode"),
                    Binding = new System.Windows.Data.Binding(nameof(StockCountRow.Barcode)),
                    IsReadOnly = true,
                    Width = 130
                });
                void AddOptionalColumn(string headerKey, string property, double width, bool visible)
                {
                    grid.Columns.Add(new DataGridTextColumn
                    {
                        Header = T(headerKey),
                        Binding = new System.Windows.Data.Binding(property),
                        IsReadOnly = true,
                        Width = width,
                        Visibility = visible ? Visibility.Visible : Visibility.Collapsed
                    });
                }
                AddOptionalColumn("Reports.Col.Class", nameof(StockCountRow.ClassCode), 100, true);
                AddOptionalColumn("Reports.Col.GroupCode", nameof(StockCountRow.GroupCode), 100, false);
                AddOptionalColumn("Reports.Col.MinQty", nameof(StockCountRow.MinQtyText), 90, false);
                AddOptionalColumn("Reports.Col.MaxQty", nameof(StockCountRow.MaxQtyText), 90, false);
                AddOptionalColumn("Reports.Col.ReorderQty", nameof(StockCountRow.ReorderQtyText), 100, false);
                AddOptionalColumn("Reports.Col.ShelfBin", nameof(StockCountRow.ShelfBin), 100, false);
                AddOptionalColumn("Inventory.StockCountLiveQty", nameof(StockCountRow.LiveQtyText), 115, false);
                AddOptionalColumn("Inventory.StockCountVerified", nameof(StockCountRow.VerifiedText), 90, true);
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = T("Inventory.StockCountCurrent"),
                    Binding = new System.Windows.Data.Binding(nameof(StockCountRow.CurrentQtyText)),
                    IsReadOnly = true,
                    Width = 120
                });
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = T("Inventory.StockCountQty"),
                    Binding = new System.Windows.Data.Binding(nameof(StockCountRow.CountedQtyText))
                    {
                        UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged
                    },
                    EditingElementStyle = CreateGridEditorStyle(),
                    Width = 120
                });
                grid.Columns.Add(new DataGridTextColumn
                {
                    Header = T("Inventory.StockCountDifference"),
                    Binding = new System.Windows.Data.Binding(nameof(StockCountRow.DifferenceText)),
                    IsReadOnly = true,
                    Width = 120
                });

                List<MatUnitRow> ParseCountUnits(MatRepo.StockRec stock)
                {
                    if (!string.IsNullOrWhiteSpace(stock.UnitsJson))
                    {
                        try
                        {
                            var parsed = System.Text.Json.JsonSerializer
                                .Deserialize<List<MatUnitRow>>(stock.UnitsJson);
                            if (parsed is { Count: > 0 })
                                return parsed
                                    .Where(u => !string.IsNullOrWhiteSpace(u.UnitName))
                                    .ToList();
                        }
                        catch (System.Text.Json.JsonException ex)
                        {
                            AppHost.Logging?.LogError("InventoryCount",
                                "[INV-CNT-002] Item units could not be read.", ex);
                        }
                    }
                    return new List<MatUnitRow>
                    {
                        new() { LineNo = 1, UnitName = stock.Unit, Factor = 1m }
                    };
                }

                void ApplyCountingUnit(int index, bool convertCounted)
                {
                    countingUnitIndex = index;
                    foreach (var row in rows)
                    {
                        var unit = index < row.Units.Count ? row.Units[index] : row.Units[0];
                        var newFactor = unit.Factor is > 0m ? unit.Factor.Value : 1m;
                        if (convertCounted &&
                            TryDecimal(row.CountedQtyText, out var countedDisplay))
                        {
                            var countedBase = countedDisplay * row.DisplayFactor;
                            row.CountedQtyText = AppFormat.FormatNumber(
                                countedBase / newFactor, "0.0000");
                        }
                        row.DisplayFactor = newFactor;
                        row.DisplayUnit = unit.UnitName;
                    }
                    grid.Items.Refresh();
                    UpdateSummary();
                }

                void LoadRows(long selectedId)
                {
                    rows = MatRepo.LoadStockRows(selectedId, dateTo.SelectedDate)
                        .Select(x => new StockCountRow
                        {
                            ItemId = x.ItemId,
                            Code = x.Code,
                            Name = x.Name,
                            NameEn = x.NameEn,
                            Unit = x.Unit,
                            ClassCode = x.ClassCode,
                            GroupCode = x.GroupCode,
                            Barcode = x.Barcode,
                            MinQty = x.MinQty,
                            MaxQty = x.MaxQty,
                            ReorderQty = x.ReorderQty,
                            ShelfBin = x.ShelfBin,
                            Units = ParseCountUnits(x),
                            LiveQty = x.LiveQuantity,
                            CurrentQty = x.Quantity,
                            CountedQtyText = AppFormat.FormatNumber(x.Quantity, "0.0000"),
                            // Internal valuation only; never a
                            // count/settlement table column.
                            StartingCost = x.AverageCost
                        })
                        .ToList();
                    rowsView = CollectionViewSource.GetDefaultView(rows);
                    rowsView.Filter = item =>
                    {
                        if (item is not StockCountRow row)
                            return false;
                        if (onlyDifferences &&
                            (!TryDecimal(row.CountedQtyText, out var countedCheck) ||
                             countedCheck * row.DisplayFactor == row.CurrentQty))
                            return false;
                        if (selectedClassCodes is not null &&
                            !selectedClassCodes.Contains(row.ClassCode))
                            return false;
                        if (selectedItemId is long selectedId)
                            return row.ItemId == selectedId;
                        var query = itemFilter.Text.Trim();
                        return query.Length == 0 ||
                               row.Code.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                               row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                               row.NameEn.Contains(query, StringComparison.OrdinalIgnoreCase);
                    };
                    grid.ItemsSource = rowsView;
                    loadedWarehouseId = selectedId;
                    var wantedIndex = Math.Min(countingUnitIndex, 4);
                    unitPicker.SelectedIndex = wantedIndex;
                    ApplyCountingUnit(wantedIndex, convertCounted: false);                    var maxUnits = rows.Count == 0 ? 1 : Math.Max(1, rows.Max(r => r.Units.Count));
                    var wantedIndex = Math.Min(countingUnitIndex, maxUnits - 1);
                    unitPicker.Items.Clear();
                    for (var i = 0; i < maxUnits; i++)
                        unitPicker.Items.Add(FormatWestern(i + 1));
                    unitPicker.SelectedIndex = wantedIndex;
                    ApplyCountingUnit(wantedIndex, convertCounted: false);
                    var firstRow = rowsView.Cast<StockCountRow>().FirstOrDefault();
                    if (firstRow is not null)
                    {
                        grid.SelectedItem = firstRow;
                        grid.ScrollIntoView(firstRow);
                    }
                    UpdateSummary();
                }

                LoadRows(picker.SelectedValue is long initialWarehouse
                    ? initialWarehouse
                    : warehouses[0].Id);

                var dialog = new StockCountDialog(owner)
                {
                    Width = 980,
                    Height = 560,
                    MinWidth = 660,
                    MinHeight = 360,
                    WindowStartupLocation = WindowStartupLocation.CenterScreen,
                    ResizeMode = ResizeMode.CanResize
                };
                var settlementSaved = false;

                long? priorWarehouseId = loadedWarehouseId;
                var changingWarehouse = false;
                picker.SelectionChanged += (_, _) =>
                {
                    if (changingWarehouse || picker.SelectedValue is not long selectedId)
                        return;
                    if (rows.Any(x =>
                            !TryDecimal(x.CountedQtyText, out var counted) || counted * x.DisplayFactor != x.CurrentQty))
                    {
                        
                    if (!DlgSvc.ConfirmWarning(dialog, T("Inventory.StockCountSwitchPrompt"), T("Common.Warning")))
                        {
                            changingWarehouse = true;
                            picker.SelectedValue = priorWarehouseId;
                            changingWarehouse = false;
                            return;
                        }
                    }

                    try
                    {
                        LoadRows(selectedId);
                        priorWarehouseId = selectedId;
                    }
                    catch (Exception ex)
                    {
                        AppHost.Logging?.LogError(
                            "InventoryCount",
                            $"[INV-CNT-002] Loading stock count rows failed for warehouse {selectedId}.",
                            ex);
                        DlgSvc.Error(dialog, $"{T("Inventory.StockCountLoadFailed")}\n[INV-CNT-002] {ex.Message}", T("Common.Error"));
                        changingWarehouse = true;
                        picker.SelectedValue = priorWarehouseId;
                        changingWarehouse = false;
                    }
                };

                var layout = new Grid { Margin = new Thickness(8) };
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                var warehouseRow = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var warehouseLabel = new TextBlock
                {
                    Text = T("Reports.Col.Warehouse"),
                    VerticalAlignment = VerticalAlignment.Center
                };
                warehouseRow.Children.Add(warehouseLabel);
                warehouseRow.Children.Add(pickerShell);
                var dateFromLabel = new TextBlock
                {
                    Text = T("Reports.Filter.DateFrom"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 8, 0)
                };
                var dateToLabel = new TextBlock
                {
                    Text = T("Reports.Filter.DateTo"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 8, 0)
                };

                // warehouseRow joins headerGrid below; never add
                // it to layout first (reparenting a logical child
                // throws INV-CNT-002, owner run 2026-12-25).

                var instruction = new TextBlock
                {
                    Text = T("Inventory.StockCountHint"),
                    Margin = new Thickness(0, 4, 0, 0)
                };
                var itemSearchRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                itemSearchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                itemSearchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                itemSearchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var itemSearchLabel = new TextBlock
                {
                    Text = T("Inventory.ItemFilter"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                itemFilter.ToolTip = T("Inventory.ItemFilterHint");
                Grid.SetColumn(itemFilter, 1);
                itemSearchRow.Children.Add(itemSearchLabel);
                itemSearchRow.Children.Add(itemFilter);

                var classSearchRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                classSearchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                classSearchRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var classSearchLabel = new TextBlock
                {
                    Text = T("Inventory.ClassFilter"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                Grid.SetColumn(classFilter, 1);
                classSearchRow.Children.Add(classSearchLabel);
                classSearchRow.Children.Add(classFilter);
                var costCenterRow = new Grid { Margin = new Thickness(0, 4, 0, 0) };
                costCenterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                costCenterRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var costCenterLabel = new TextBlock
                {
                    Text = T("Invoice.CostCenter"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                Grid.SetColumn(costCenterFilter, 1);
                costCenterRow.Children.Add(costCenterLabel);
                costCenterRow.Children.Add(costCenterFilter);
                // Essential only (owner 2026-12-23): warehouse,
                // item, class. Dates/cost center/hint under
                // Advanced, collapsed.
                var dateRow = new StackPanel { Orientation = Orientation.Horizontal };
                dateRow.Children.Add(dateFromLabel);
                dateRow.Children.Add(dateFrom);
                dateRow.Children.Add(dateToLabel);
                dateRow.Children.Add(dateTo);
                // Fixed top section (owner 2027-01-01): every filter
                // is visible in the top section, dates included;
                // checkbox filters sit close together on one row.
                var filterRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                filterRow.Children.Add(dateRow);
                var onlyDiffCheck = new CheckBox
                {
                    Content = T("Inventory.StockCountOnlyDifferences"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(16, 0, 16, 0)
                };
                filterRow.Children.Add(onlyDiffCheck);
                onlyDiffCheck.Checked += (_, _) =>
                {
                    if (!onlyDifferences) { onlyDifferences = true; RefreshRowsView(); }
                };
                onlyDiffCheck.Unchecked += (_, _) =>
                {
                    if (onlyDifferences) { onlyDifferences = false; RefreshRowsView(); }
                };
                var information = new StackPanel();
                information.Children.Add(filterRow);
                information.Children.Add(instruction);
                information.Children.Add(summary);
                Grid.SetRow(information, 2);
                layout.Children.Add(information);

                Grid.SetRow(grid, 3);
                layout.Children.Add(grid);

                var reasonRow = new Grid { Margin = new Thickness(0, 5, 0, 0) };
                reasonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                reasonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var reasonLabel = new TextBlock
                {
                    Text = T("Inventory.StockCountReason"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0)
                };
                Grid.SetColumn(reason, 1);
                reasonRow.Children.Add(reasonLabel);
                reasonRow.Children.Add(reason);
                Grid.SetRow(reasonRow, 4);
                layout.Children.Add(reasonRow);

                var buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Margin = new Thickness(0, 6, 0, 0)
                };
                FlowAlign.End(buttons);
                var preview = new Button
                {
                    Content = T("Common.Preview"),
                    Tag = "Common.Preview",
                    MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                preview.SetResourceReference(StyleProperty, "VisuButtonStyle");
                var print = new Button
                {
                    Content = T("Common.Print"),
                    Tag = "Common.Print",
                    MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                print.SetResourceReference(StyleProperty, "VisuButtonStyle");
                var refresh = new Button
                {
                    Content = T("Common.Refresh"),
                    Tag = "Common.Refresh",
                    MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth,
                    Margin = new Thickness(0, 0, 4, 0)
                };
                refresh.SetResourceReference(StyleProperty, "VisuButtonStyle");
                refresh.Click += (_, _) =>
                {
                    grid.CommitEdit(DataGridEditingUnit.Cell, true);
                    grid.CommitEdit(DataGridEditingUnit.Row, true);
                    if (loadedWarehouseId is not long refreshWarehouse)
                        return;
                    if (CountDirty() &&
                        !DlgSvc.ConfirmWarning(dialog, T("Inventory.StockCountSwitchPrompt"), T("Common.Warning")))
                        return;
                    try
                    {
                        LoadRows(refreshWarehouse);
                    }
                    catch (Exception exRefresh)
                    {
                        AppHost.Logging?.LogError("InventoryCount",
                            "[INV-CNT-002] Refreshing stock count rows failed.",
                            exRefresh);
                        DlgSvc.Error(dialog, T("Inventory.StockCountLoadFailed") + "\n[INV-CNT-002] " + exRefresh.Message, T("Common.Error"));
                    }
                };
                var post = new Button
                {
                    Content = T("Inventory.SettlementTitle"),                var post = new Button
                {
                    Content = T("Inventory.SettlementTitle"),
                    Tag = "Inventory.SettlementTitle",
                    MinWidth = ShouTech.App.Services.VisuId.PrimaryButtonMinWidth,
                    Margin = new Thickness(0, 0, 4, 0)
                    // Not IsDefault: Enter in the item search
                    // field must search, not post the count.
                };
                post.SetResourceReference(StyleProperty, "VisuAccentButtonStyle");
                var cancel = new Button
                {
                    Content = T("WhsWin.Close"),
                    Tag = "Common.Close",
                    MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth,
                    IsCancel = true
                };
                cancel.SetResourceReference(StyleProperty, "VisuButtonStyle");
                itemFilter.TextChanged += (_, _) =>
                {
                    selectedItemId = null;
                    RefreshRowsView();
                };
                void PickItemDirect()
                {
                    var item = SerWin.PickItem(dialog, itemFilter.Text);
                    if (item == null)
                        return;
                    selectedItemId = item.Id;
                    var name = item.Name;
                    itemFilter.Text = $"{item.Code} - {name}";
                    selectedItemId = item.Id;
                    RefreshRowsView();
                    var row = rows.FirstOrDefault(x => x.ItemId == item.Id);
                    if (row != null)
                    {
                        grid.SelectedItem = row;
                        grid.ScrollIntoView(row);
                    }
                }
                // Enter in item search = search/open (2026-12-16):
                // unique typed match selects its row in place,
                // otherwise the item search window opens.
                itemFilter.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key is not (System.Windows.Input.Key.Enter
                            or System.Windows.Input.Key.F9))
                        return;
                    e.Handled = true;
                    var query = e.Key == System.Windows.Input.Key.F9
                        ? string.Empty
                        : itemFilter.Text.Trim();
                    var matches = rows.Where(x =>
                        x.Code.Equals(query, StringComparison.OrdinalIgnoreCase) ||
                        x.Name.Equals(query, StringComparison.OrdinalIgnoreCase)).ToList();
                    if (matches.Count == 1)
                    {
                        selectedItemId = matches[0].ItemId;
                        RefreshRowsView();
                        grid.SelectedItem = matches[0];
                        grid.ScrollIntoView(matches[0]);
                        grid.Focus();
                        return;
                    }
                    PickItemDirect();
                };
                classFilter.TextChanged += (_, _) =>
                {
                    if (!string.Equals(classFilter.Text, classDisplay, StringComparison.Ordinal))
                    {
                        selectedClassCodes = null;
                        RefreshRowsView();
                    }
                };
                // Class field searches itself: Enter opens the class
                // search (classes only, never items groups); choosing
                // a class counts its items including sub-classes.
                classFilter.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key is not (System.Windows.Input.Key.Enter
                            or System.Windows.Input.Key.F9))
                        return;
                    e.Handled = true;
                    var classes = MatRepo.LoadClasses()
                        .Where(c => !c.IsDeleted)
                        .ToList();
                    var choices = classes
                        .Select(c => new CardStore.LookupRec(
                            c.Code, c.Display, $"{c.Code} {c.Name} {c.NameEn}"))
                        .ToList();
                    var pick = PickWin.ShowPicker(
                        dialog, T("Inventory.ClassFilter"), choices,
                        e.Key == System.Windows.Input.Key.F9 ? string.Empty : classFilter.Text.Trim());
                    if (pick is null)
                        return;
                    var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { pick.Code };
                    var grew = true;
                    while (grew)
                    {
                        grew = false;
                        foreach (var c in classes)
                        {
                            if (c.ParentCode is { Length: > 0 } parent &&
                                codes.Contains(parent) && codes.Add(c.Code))
                                grew = true;
                        }
                    }
                    selectedClassCodes = codes;
                    classDisplay = pick.Name;
                    classFilter.Text = pick.Name;
                    RefreshRowsView();
                    var first = rowsView?.Cast<StockCountRow>().FirstOrDefault();
                    if (first is not null)
                    {
                        grid.SelectedItem = first;
                        grid.ScrollIntoView(first);
                    }
                };
                costCenterFilter.TextChanged += (_, _) =>
                {
                    if (!string.Equals(costCenterFilter.Text, costCenterDisplay, StringComparison.Ordinal))
                        selectedCostCenter = string.Empty;
                };
                // Cost center field searches itself; the chosen center
                // is the count dimension recorded on posting and on
                // the printed sheet. (No item-to-cost-center link
                // exists in the schema, so it cannot scope rows yet.)
                costCenterFilter.PreviewKeyDown += (_, e) =>
                {
                    if (e.Key is not (System.Windows.Input.Key.Enter
                            or System.Windows.Input.Key.F9))
                        return;
                    e.Handled = true;
                    var pick = PickWin.ShowPicker(
                        dialog, T("Invoice.CostCenter"), CardStore.LoadCostCenters(),
                        e.Key == System.Windows.Input.Key.F9 ? string.Empty : costCenterFilter.Text.Trim());
                    if (pick is null)
                        return;
                    selectedCostCenter = pick.Code;
                    costCenterDisplay = $"{pick.Code} - {pick.Name}";
                    costCenterFilter.Text = costCenterDisplay;
                };
                bool CountDirty() => rows.Any(x =>
                    !TryDecimal(x.CountedQtyText, out var counted) || counted * x.DisplayFactor != x.CurrentQty);
                var reloadingDates = false;
                void OnCountDateChanged()
                {
                    if (reloadingDates || loadedWarehouseId is not long warehouse)
                        return;
                    if (dateFrom.SelectedDate is DateTime from &&
                        dateTo.SelectedDate is DateTime to && from.Date > to.Date)
                    {
                        ShowCountValidation(T("Inventory.StockCountDateRangeInvalid"));
                        return;
                    }
                    if (CountDirty() &&
                        !DlgSvc.ConfirmWarning(dialog, T("Inventory.StockCountSwitchPrompt"), T("Common.Warning")))
                        return;
                    try
                    {
                        reloadingDates = true;
                        LoadRows(warehouse);
                    }
                    catch (Exception ex)
                    {
                        AppHost.Logging?.LogError("InventoryCount",
                            "[INV-CNT-002] Reloading stock count rows failed.", ex);
                        DlgSvc.Error(dialog, $"{T("Inventory.StockCountLoadFailed")}\n[INV-CNT-002] {ex.Message}", T("Common.Error"));
                    }
                    finally
                    {
                        reloadingDates = false;
                    }
                }
                dateFrom.SelectedDateChanged += (_, _) => OnCountDateChanged();
                dateTo.SelectedDateChanged += (_, _) => OnCountDateChanged();
                XptServ.ExportModel BuildCountModel()
                {
                    var visible = rowsView?.Cast<StockCountRow>().ToList() ?? rows;
                    var columns = new[]
                    {
                        new RptCol { Key = "Name", HeaderTextKey = "Reports.Col.ItemName", Type = RptColType.Text, Width = 220 },
                        new RptCol { Key = "Unit", HeaderTextKey = "Inventory.StockCountUnit", Type = RptColType.Text, Width = 80 },
                        new RptCol { Key = "Code", HeaderTextKey = "Reports.Col.ItemCode", Type = RptColType.Text, Width = 110 },
                        new RptCol { Key = "Barcode", HeaderTextKey = "Reports.Col.Barcode", Type = RptColType.Text, Width = 130 },
                        new RptCol { Key = "ProgramQty", HeaderTextKey = "Inventory.StockCountCurrent", Type = RptColType.FractionalNumber, Width = 120, Format = "N4" },
                        new RptCol { Key = "ActualQty", HeaderTextKey = "Inventory.StockCountQty", Type = RptColType.FractionalNumber, Width = 120, Format = "N4" },
                        new RptCol { Key = "Difference", HeaderTextKey = "Inventory.StockCountDifference", Type = RptColType.FractionalNumber, Width = 120, Format = "N4" }
                    };
                    var modelRows = visible.Select(row =>
                    {
                        TryDecimal(row.CountedQtyText, out var counted);
                        var program = row.DisplayFactor == 0 ? row.CurrentQty
                            : row.CurrentQty / row.DisplayFactor;
                        return (IReadOnlyDictionary<string, object?>)new Dictionary<string, object?>
                        {
                            ["Name"] = row.Name,
                            ["Unit"] = row.DisplayUnit,
                            ["Code"] = row.Code,
                            ["Barcode"] = row.Barcode,
                            ["ProgramQty"] = program,
                            ["ActualQty"] = counted,
                            // الفرق = program - actual (owner
                            // 2026-12-18): positive = exit invoice,
                            // negative = entry invoice.
                            ["Difference"] = program - counted
                        };
                    }).ToList();
                    var scope = new List<string>();
                    if (dateFrom.SelectedDate is DateTime f && dateTo.SelectedDate is DateTime tt)
                        scope.Add($"{T("Reports.Filter.DateFrom")}: {f:yyyy-MM-dd}  {T("Reports.Filter.DateTo")}: {tt:yyyy-MM-dd}");
                    if (classDisplay.Length > 0)
                        scope.Add($"{T("Inventory.ClassFilter")}: {classDisplay}");
                    if (selectedCostCenter.Length > 0)
                        scope.Add($"{T("Invoice.CostCenter")}: {costCenterDisplay}");
                    return new XptServ.ExportModel
                    {
                        ReportKey = "Inv.StockCount",
                        Title = isAdjustment
                            ? T("Inventory.InventoryAdjustment")
                            : T("Inventory.StockCountTitle"),
                        CompanyName = CurrentCompanyDisplay,
                        GeneratedBy = CurrentUserDisplay,
                        FilterSummary = string.Join("   ·   ", scope),
                        Columns = columns,
                        Rows = modelRows,
                        Rtl = dialog.FlowDirection == FlowDirection.RightToLeft,
                        Translate = T
                    };
                }
                preview.Click += (_, _) =>
                {
                    grid.CommitEdit(DataGridEditingUnit.Cell, true);
                    grid.CommitEdit(DataGridEditingUnit.Row, true);
                    XptServ.Preview(dialog, BuildCountModel());
                };
                print.Click += (_, _) =>
                {
                    grid.CommitEdit(DataGridEditingUnit.Cell, true);
                    grid.CommitEdit(DataGridEditingUnit.Row, true);
                    XptServ.Print(dialog, BuildCountModel());
                };
                grid.CellEditEnding += (_, _) => dialog.Dispatcher.BeginInvoke(
                    new Action(() =>
                    {
                        grid.Items.Refresh();
                        UpdateSummary();
                    }),
                    DispatcherPriority.Background);
                void ShowCountValidation(string message)
                {
                    AppHost.Logging?.LogError("InventoryCount", $"[INV-CNT-001] {message}");
                    DlgSvc.Warning(dialog, $"{message}\n[INV-CNT-001]", T("Common.Warning"));
                }

                post.Click += (_, _) =>
                {
                    grid.CommitEdit(DataGridEditingUnit.Cell, true);
                    grid.CommitEdit(DataGridEditingUnit.Row, true);
                    if (string.IsNullOrWhiteSpace(reason.Text))
                    {
                        ShowCountValidation(T("Inventory.StockCountReasonRequired"));
                        reason.Focus();
                        return;
                    }
                    if (rows.Count == 0 || grid.HasItems is false)
                    {
                        ShowCountValidation(T("Inventory.StockCountNoItems"));
                        return;
                    }

                    try
                    {
                        // Counted quantities feed the inventory
                        // settlement (تسوية جردية, owner 2026-12-18);
                        // count entry is not duplicated there.
                        // Program count = book quantity at the To
                        // date in the counting unit, actual = the
                        // counted quantity, difference = program -
                        // actual. Save in the settlement window
                        // issues the stock entry invoice (negative
                        // differences) and/or stock exit invoice
                        // (positive differences) atomically,
                        // inventory only, no journal voucher. The
                        // difference applies to live stock, never
                        // rewinding live balances to a historical
                        // quantity.
                        var scopeRows = rowsView?.Cast<StockCountRow>().ToList() ?? rows;
                        var inputRows = new List<SetlWin.InputRow>(scopeRows.Count);
                        foreach (var row in scopeRows)
                        {
                            if (!TryDecimal(row.CountedQtyText, out var countedQty) ||
                                countedQty < 0)
                            {
                                ShowCountValidation($"{row.Code}: {T("Inventory.SettlementInvalidQty")}");
                                return;
                            }
                            var factor = row.DisplayFactor <= 0 ? 1m : row.DisplayFactor;
                            inputRows.Add(new SetlWin.InputRow(
                                row.ItemId, row.Code, row.Name,
                                row.DisplayUnit, factor,
                                ProgramQty: row.CurrentQty / factor,
                                ActualQty: countedQty,
                                UnitCostBase: row.StartingCost,
                                row.Barcode, row.ClassCode, row.GroupCode,
                                row.MinQty, row.MaxQty, row.ReorderQty,
                                row.ShelfBin));
                        }
                        var reasonText = reason.Text.Trim();
                        if (classDisplay.Length > 0)
                            reasonText = $"{reasonText} [{T("Inventory.ClassFilter")}: {classDisplay}]";
                        var warehouseId = loadedWarehouseId
                            ?? throw new InvalidOperationException("Select a warehouse.");
                        var warehouseName = warehouses
                            .FirstOrDefault(x => x.Id == warehouseId)?.Display
                            ?? string.Empty;
                        var settlement = new SetlWin(new SetlWin.Input(
                            warehouseId, warehouseName,
                            dateTo.SelectedDate ?? AppClock.Today,
                            dateFrom.SelectedDate, dateTo.SelectedDate,
                            selectedCostCenter, reasonText, inputRows))
                        {
                            Owner = dialog
                        };
                        ShouTech.App.Services.WindowActivator.ShowModeless(settlement, dialog, () =>
                        {
                            if (settlement.SavedSettlement)
                            {
                                settlementSaved = true;
                                dialog.Close();
                            }
                        });
                    }
                    catch (Exception ex)
                    {
                        AppHost.Logging?.LogError(
                            "InventoryCount",
                            "[INV-CNT-003] Opening the inventory settlement failed.",
                            ex);
                        DlgSvc.Error(dialog, $"{T("Inventory.SettlementFailed")}\n[INV-CNT-003] {ex.Message}", T("Common.Error"));
                    }
                };
                buttons.Children.Add(preview);
                buttons.Children.Add(print);
                buttons.Children.Add(refresh);
                buttons.Children.Add(post);                buttons.Children.Add(preview);
                buttons.Children.Add(print);
                buttons.Children.Add(post);
                buttons.Children.Add(cancel);
                Grid.SetRow(buttons, 5);
                layout.Children.Add(buttons);

                // Clicking a item (code/name cell) opens its
                // movement window (owner 2026-12-18); other cells
                // keep selecting/editing the count.
                void OpenMovement(StockCountRow row)
                {
                    var window = new ShouTech.App.Views.Reports.MatMoveWin(
                        row.Code, dateFrom.SelectedDate, dateTo.SelectedDate)
                    {
                        Owner = dialog
                    };
                    window.Show();
                }
                grid.PreviewMouseLeftButtonUp += (_, e) =>
                {
                    if (e.OriginalSource is not DependencyObject source)
                        return;
                    var cell = FindAncestor<DataGridCell>(source);
                    if (cell?.DataContext is not StockCountRow row)
                        return;
                    var columnIndex = grid.Columns.IndexOf(cell.Column);
                    if (columnIndex is 0 or 2)
                        OpenMovement(row);
                };
                // Right-mouse menu: original best set from the
                // count research (docs/STOCK_COUNT_RESEARCH_2026-12-18.md),
                // registered with the central mechanism so a header
                // right-click gets the column checkbox list.
                DataGridTableBehavior.SetCellMenuFactory(grid, () =>
                {
                    if (grid.SelectedItem is not StockCountRow row)
                        return null;
                    var menu = new ContextMenu { FlowDirection = dialog.FlowDirection };
                    void AddItem(string header, Action action, bool checkable = false, bool isChecked = false)
                    {
                        var item = new MenuItem
                        {
                            Header = header,
                            IsCheckable = checkable,
                            IsChecked = isChecked
                        };
                        item.Click += (_, _) => action();
                        menu.Items.Add(item);
                    }
                    void FocusCounted()
                    {
                        grid.SelectedItem = row;
                        grid.ScrollIntoView(row);
                        grid.CurrentCell = new DataGridCellInfo(row, grid.Columns[13]);
                        grid.Focus();
                        grid.BeginEdit();
                    }
                    AddItem(T("Reports.ItemMoves"), () => OpenMovement(row));
                    AddItem(T("Inventory.ItemCard"), () =>
                    {
                        var card = new MatCard { Owner = dialog };
                        card.OpenItem(row.ItemId);
                        card.Show();
                    });
                    menu.Items.Add(new Separator());
                    AddItem(T("Inventory.StockCountEnterCount"), FocusCounted);
                    AddItem(T("Inventory.StockCountMarkVerified"), () =>
                    {
                        row.Verified = true;
                        grid.Items.Refresh();
                    });
                    AddItem(T("Inventory.StockCountRecount"), () =>
                    {
                        row.Verified = false;
                        grid.Items.Refresh();
                        FocusCounted();
                    });
                    AddItem(T("Inventory.StockCountCountedEqualsBook"), () =>
                    {
                        row.CountedQtyText = AppFormat.FormatNumber(
                            row.DisplayFactor == 0 ? row.CurrentQty
                                : row.CurrentQty / row.DisplayFactor, "0.0000");
                        grid.Items.Refresh();
                        UpdateSummary();
                    });
                    AddItem(T("Inventory.StockCountCountedZero"), () =>
                    {
                        row.CountedQtyText = AppFormat.FormatNumber(0m, "0.0000");
                        grid.Items.Refresh();
                        UpdateSummary();
                    });
                    AddItem(T("Inventory.StockCountOnlyDifferences"), () =>
                    {
                        onlyDiffCheck.IsChecked = !(onlyDiffCheck.IsChecked == true);
                    });                    AddItem(T("Inventory.StockCountOnlyDifferences"), () =>
                    {
                        onlyDifferences = !onlyDifferences;
                        RefreshRowsView();
                    }, checkable: true, isChecked: onlyDifferences);
                    menu.Items.Add(new Separator());
                    AddItem(T("Export.Excel"), () => XptServ.ExportExcel(dialog, BuildCountModel()));
                    AddItem(T("Export.Pdf"), () => XptServ.ExportPdf(dialog, BuildCountModel()));
                    AddItem(T("Common.Columns"), () =>
                    {
                        var button = information.Children.OfType<Button>().FirstOrDefault();
                        button?.RaiseEvent(new RoutedEventArgs(
                            System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
                    });
                    AddItem(T("Common.Preview"), () => XptServ.Preview(dialog, BuildCountModel()));
                    AddItem(T("Common.Print"), () => XptServ.Print(dialog, BuildCountModel()));
                    return menu;
                });

                // Owner layout 2026-12-18: dates on the right and
                // search fields on the left in Arabic, reversed in
                // English. One logical two-column header mirrors
                // centrally with FlowDirection: column 0 is the
                // right side in RTL and the left side in LTR.
                var unitLabel = new TextBlock
                {
                    Text = T("Inventory.StockCountUnit"),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(12, 0, 8, 0)
                };
                warehouseRow.Children.Add(unitLabel);
                warehouseRow.Children.Add(unitPicker);
                unitPicker.SelectionChanged += (_, _) =>
                {
                    if (unitPicker.SelectedIndex >= 0 &&
                        unitPicker.SelectedIndex != countingUnitIndex)
                        ApplyCountingUnit(unitPicker.SelectedIndex, convertCounted: true);
                };
                var columnsButton = new Button
                {
                    Content = T("Common.Columns"),
                    MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth,
                    Margin = new Thickness(0, 4, 0, 0)
                };
                columnsButton.SetResourceReference(StyleProperty, "VisuButtonStyle");
                columnsButton.Click += (_, _) =>
                {
                    var menu = new ContextMenu { FlowDirection = dialog.FlowDirection };
                    foreach (var column in grid.Columns)
                    {
                        var item = new MenuItem
                        {
                            Header = column.Header?.ToString() ?? string.Empty,
                            IsCheckable = true,
                            IsChecked = column.Visibility == Visibility.Visible
                        };
                        var captured = column;
                        item.Click += (_, _) => captured.Visibility =
                            item.IsChecked ? Visibility.Visible : Visibility.Collapsed;
                        menu.Items.Add(item);
                    }
                    menu.PlacementTarget = columnsButton;
                    menu.IsOpen = true;
                };
                information.Children.Add(columnsButton);

                var headerGrid = new Grid();
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                var searchStack = new StackPanel { Margin = new Thickness(16, 0, 0, 0) };
                searchStack.Children.Add(itemSearchRow);
                searchStack.Children.Add(classSearchRow);
                searchStack.Children.Add(costCenterRow);
                Grid.SetColumn(warehouseRow, 0);
                Grid.SetColumn(searchStack, 1);
                headerGrid.Children.Add(warehouseRow);
                headerGrid.Children.Add(searchStack);
                Grid.SetRow(headerGrid, 0);
                layout.Children.Add(headerGrid);
                dialog.Content = layout;
                dialog.SetLocalizationAction(() =>
                {
                    dialog.Title = isAdjustment
                        ? T("Inventory.InventoryAdjustment")
                        : T("Inventory.StockCountTitle");
                    grid.Columns[0].Header = T("Reports.Col.ItemName");
                    grid.Columns[1].Header = T("Inventory.StockCountUnit");
                    grid.Columns[2].Header = T("Reports.Col.ItemCode");
                    grid.Columns[3].Header = T("Reports.Col.Barcode");
                    grid.Columns[4].Header = T("Reports.Col.Class");
                    grid.Columns[5].Header = T("Reports.Col.GroupCode");
                    grid.Columns[6].Header = T("Reports.Col.MinQty");
                    grid.Columns[7].Header = T("Reports.Col.MaxQty");
                    grid.Columns[8].Header = T("Reports.Col.ReorderQty");
                    grid.Columns[9].Header = T("Reports.Col.ShelfBin");
                    grid.Columns[10].Header = T("Inventory.StockCountLiveQty");
                    grid.Columns[11].Header = T("Inventory.StockCountVerified");
                    grid.Columns[12].Header = T("Inventory.StockCountCurrent");
                    grid.Columns[13].Header = T("Inventory.StockCountQty");
                    grid.Columns[14].Header = T("Inventory.StockCountDifference");
                    warehouseLabel.Text = T("Reports.Col.Warehouse");
                    dateFromLabel.Text = T("Reports.Filter.DateFrom");
                    dateToLabel.Text = T("Reports.Filter.DateTo");
                    itemSearchLabel.Text = T("Inventory.ItemFilter");
                    itemFilter.ToolTip = T("Inventory.ItemFilterHint");
                    classSearchLabel.Text = T("Inventory.ClassFilter");
                    costCenterLabel.Text = T("Invoice.CostCenter");
                    preview.Content = T("Common.Preview");
                    print.Content = T("Common.Print");
                    refresh.Content = T("Common.Refresh");
                    onlyDiffCheck.Content = T("Inventory.StockCountOnlyDifferences");                    preview.Content = T("Common.Preview");
                    print.Content = T("Common.Print");
                    instruction.Text = T("Inventory.StockCountHint");
                    UpdateSummary();
                    reasonLabel.Text = T("Inventory.StockCountReason");
                    post.Content = T("Inventory.SettlementTitle");
                    cancel.Content = T("WhsWin.Close");
                });

                ShouTech.App.Services.WindowActivator.ShowModeless(dialog, owner, () => onClosed?.Invoke(settlementSaved));
            }
            catch (Exception ex)
            {
                AppHost.Logging?.LogError(
                    "InventoryCount",
                    "[INV-CNT-002] Opening the stock count window failed.",
                    ex);
                DlgSvc.Error(owner, $"{T("Inventory.StockCountLoadFailed")}\n[INV-CNT-002] {ex.Message}", T("Common.Error"));
            }
        }

        private sealed class StockCountRow
        {
            public long ItemId { get; init; }
            public string Code { get; init; } = "";
            public string Name { get; init; } = "";
            public string NameEn { get; init; } = "";
            public string Unit { get; init; } = "";
            public string ClassCode { get; init; } = "";
            public string GroupCode { get; init; } = "";
            public string Barcode { get; init; } = "";
            public decimal MinQty { get; init; }
            public decimal MaxQty { get; init; }
            public decimal ReorderQty { get; init; }
            public string ShelfBin { get; init; } = "";
            public List<MatUnitRow> Units { get; init; } = new();
            public decimal DisplayFactor { get; set; } = 1m;
            public string DisplayUnit { get; set; } = "";
            public decimal LiveQty { get; init; }
            public bool Verified { get; set; }
            public string VerifiedText => Verified ? "\u2713" : string.Empty;
            public string LiveQtyText => AppFormat.FormatNumber(LiveQty, "N4");
            public string MinQtyText => AppFormat.FormatNumber(MinQty, "N4");
            public string MaxQtyText => AppFormat.FormatNumber(MaxQty, "N4");
            public string ReorderQtyText => AppFormat.FormatNumber(ReorderQty, "N4");
            public decimal CurrentQty { get; init; }
            public string CurrentQtyText => AppFormat.FormatNumber(
                DisplayFactor == 0 ? CurrentQty : CurrentQty / DisplayFactor, "N4");
            public string CountedQtyText { get; set; } = "";
            public decimal StartingCost { get; init; }
            // الفرق = program count - actual count (owner
            // 2026-12-18): positive = stock exit invoice,
            // negative = stock entry invoice.
            public string DifferenceText
                => TryParse(CountedQtyText, out var qty)
                    ? AppFormat.FormatNumber(
                        (DisplayFactor == 0 ? CurrentQty : CurrentQty / DisplayFactor) - qty,
                        "0.0000")
                    : "";

            private static bool TryParse(string value, out decimal result)
                => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out result);
        }

        private static Style CreateGridEditorStyle()
        {
            var style = new Style(
                typeof(TextBox),
                System.Windows.Application.Current?.TryFindResource("VisuTextBoxStyle") as Style);
            // Grid editors follow the dynamic table-row token
            // (Arabic 24, otherwise 20, re-measured per font).
            style.Setters.Add(new Setter(FrameworkElement.HeightProperty,
                new DynamicResourceExtension("TableRowHeight")));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(1, 0, 1, 0)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
            style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
            return style;
        }

        private sealed class StockCountDialog : BaseWin
        {
            private Action? _applyLocalizedText;

            protected override string PrefKey => "StockCountWin";

            protected override string? ScheduleTintName => "Pumice";

            // Owner 2026-12-18: bottom main buttons with Preview
            // and Print stay visible; nothing else crowds the bar.
            protected override string[]? EssentialActionKeys => new[]
            {
                "Common.Preview", "Common.Print",
                "Inventory.SettlementTitle", "Common.Close"
            };

            public StockCountDialog(Window? owner)
            {
                Owner = owner ?? System.Windows.Application.Current?.MainWindow;
            }

            public void SetLocalizationAction(Action action)
            {
                _applyLocalizedText = action;
                ApplyLocalizedText();
            }

            protected override void ApplyLocalizedText()
                => _applyLocalizedText?.Invoke();
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Bins_Click(object sender, RoutedEventArgs e)
        {
            if (_current == null || _isNew) return;
            ShouTech.App.Services.WindowActivator.ShowModeless(new WhBinWin(_current.Id, _current.Name ?? string.Empty), this);
        }

        // -----------------------------------------------------------------
        // Status / Mode / Position
        // -----------------------------------------------------------------

        private void RefreshModeBadge()
        {
            if (TxtMode == null) return;

            string key;
            if (_isNew) key = "WhsWin.ModeNew";
            else if (_editing) key = "WhsWin.ModeEdit";
            else key = "WhsWin.ModeView";

            TxtMode.Text = T(key);
        }

        private void RefreshPositionLabel()
        {
            var currentIndex = _isNew ? _items.Count : _index;
            var hasRecords = _items.Count > 0;
            var canPrevious = hasRecords && currentIndex > 0;
            var canNext = hasRecords && currentIndex < _items.Count - 1;
            SafeEnable(BtnFirst, hasRecords && (_isNew || currentIndex > 0));
            SafeEnable(BtnPrevTen, canPrevious);
            SafeEnable(BtnPrev, canPrevious);
            SafeEnable(BtnNextTen, canNext);
            SafeEnable(BtnNext, canNext);
            SafeEnable(BtnLast, hasRecords && (_isNew || currentIndex < _items.Count - 1));
            if (TxtPosition == null) return;

            if (_isNew || _items.Count == 0)
                TxtPosition.Text = "-";
            else
                TxtPosition.Text = FormatPosition(_index + 1, _items.Count);
        }

        private void RefreshStatusBar()
        {
            try
            {
                var user = AppState.CurrentUser?.Username;
                if (string.IsNullOrWhiteSpace(user))
                    user = Environment.UserName;

                var db = AppState.CurrentDatabaseName;
                if (string.IsNullOrWhiteSpace(db))
                    db = "-";

                SafeSet(TxtStatus,
                    FormatLoc(T("WhsWin.StatusUserDb"), user, db));
            }
            catch (Exception exL1552)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1552, "WhsWin.xaml.RefreshStatusBar");
                SafeSet(TxtStatus, "");
            }
        }

        // -----------------------------------------------------------------
        // Toast
        // -----------------------------------------------------------------

        private void ShowToast(
            bool success,
            string message,
            string? errorCode = null,
            string? detail = null)
        {
            try
            {
                var toast = new Window
                {
                    WindowStyle = WindowStyle.None,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent,
                    ShowInTaskbar = false,
                    // No Topmost: the toast is owned by this window, and an
                    // owned window already stays above its owner. Topmost
                    // would strand it above EVERY application, including
                    // while the user works in another program.
                    ResizeMode = ResizeMode.NoResize,
                    SizeToContent = SizeToContent.WidthAndHeight,
                    Owner = this,
                    FlowDirection = FlowDirection,
                    FontFamily = ShouTech.App.Services.VisuId.ResolveFontFamily("ApplicationFontFamily", "Segoe UI"),
                    FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12)
                };

                var bg = success
                    ? (TryFindResource("SuccessBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32)))
                    : (TryFindResource("ErrorBrush") as Brush ?? new SolidColorBrush(Color.FromRgb(0xC6, 0x28, 0x28)));

                var text = message;
                if (!string.IsNullOrWhiteSpace(errorCode))
                    text += $"  [{errorCode}]";
                if (!string.IsNullOrWhiteSpace(detail))
                    text += "\n" + detail;

                var border = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    Background = bg,
                    Padding = new Thickness(16, 10, 16, 10),
                    Child = new TextBlock
                    {
                        Text = text,
                        Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"),
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 360
                    }
                };

                toast.Content = border;
                toast.Loaded += (_, _) =>
                {
                    try
                    {
                        toast.Left = Left + (ActualWidth - toast.ActualWidth) / 2;
                        toast.Top  = Top + ActualHeight - toast.ActualHeight - 60;
                    }
                    catch (Exception exL1617)
                    {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1617, "WhsWin.xaml.ShowToast");
                    }
                };

                toast.Show();

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(success ? 2.2 : 3.5) };
                timer.Tick += (_, _) => { timer.Stop(); try { toast.Close(); } catch (Exception exL1623) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1623, "WhsWin.xaml.ShowToast"); } };
                timer.Start();
            }
            catch (Exception exL1626)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1626, "WhsWin.xaml.ShowToast");
                // Toast must never crash the form.
            }
        }

        // -----------------------------------------------------------------
        // Helpers
        // -----------------------------------------------------------------


        /// <summary>
        /// Formats a localized template. Suppresses CA1863 because format strings
        /// come from language resources and change at runtime with the UI language.
        /// </summary>
#pragma warning disable CA1863
        private static string FormatLoc(string format, params object[] args)
        {
            try { return string.Format(CultureInfo.InvariantCulture, format, args); }
            catch (FormatException exL1645) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1645, "WhsWin.xaml.FormatLoc"); return format; }
        }
#pragma warning restore CA1863

        private static void SafeSet(TextBlock? tb, string value)
        {
            if (tb != null) tb.Text = value ?? "";
        }

        private static void SafeSet(TextBox? tb, string value)
        {
            if (tb != null) tb.Text = value ?? "";
        }

        private static void SafeSet(Button? btn, string value)
        {
            if (btn != null) btn.Content = value ?? "";
        }

        private static void SafeEnable(UIElement? el, bool enabled)
        {
            if (el != null) el.IsEnabled = enabled;
        }

        private static void SafeReadOnly(TextBox? box, bool readOnly)
        {
            if (box == null) return;
            box.IsReadOnly = readOnly;
            box.IsTabStop = !readOnly;
        }
    }

                public sealed class MatMergeWin : BaseWin
                {
                    protected override string? ScheduleTintName => "Willow";

                    private const string ErrLoad = "INV-TRF-003";
                    private const string ErrPost = "INV-TRF-005";

                    private readonly ComboBox _source = new();
                    private readonly ComboBox _target = new();
                    private readonly TextBox _reason = new();
                    private readonly DataGrid _grid = new();
                    private readonly TextBlock _hint = new();
                    private readonly Button _post = new();
                    private readonly Button _cancel = new();
                    private readonly List<TransferRow> _rows = new();
                    private List<MatRepo.WarehouseRec> _warehouses = new();
                    private readonly TextBox _sourceItem = new();
                    private readonly TextBox _targetItem = new();
                    private readonly TextBlock _sourceItemLabel = new();
                    private readonly TextBlock _targetItemLabel = new();
                    private long? _sourceItemId;
                    private long? _targetItemId;
                    private bool _isMovingHistory;

                    protected override string PrefKey => "ItemHistoryMoveWin";
                    // OK/Cancel/Close only (owner 2026-12-18).
                    protected override bool ButtonMinimumExempt => true;
                    private readonly Button _close = new();

                    public MatMergeWin(Window? owner)
                    {
                        Owner = owner ?? System.Windows.Application.Current?.MainWindow;
                        WindowStartupLocation = WindowStartupLocation.CenterScreen;
                        Width = 560;
                        Height = 220;
                        MinWidth = 480;
                        MinHeight = 200;
                        ResizeMode = ResizeMode.NoResize;
                        SetResourceReference(FontFamilyProperty, "ApplicationFontFamily");
                        SetResourceReference(FontSizeProperty, "ApplicationFontSize");
                        VisuId.ApplyWindow(this);
                        BuildItemMoveLayout();
                        ApplyLocalizedText();
                    }

                    protected override void ApplyLocalizedText()
                    {
                        Title = T("Inventory.ItemMoveTitle");
                        _sourceItemLabel.Text = T("Inventory.ItemMoveFrom");
                        _targetItemLabel.Text = T("Inventory.ItemMoveTo");
                        _sourceItem.ToolTip = T("Inventory.ItemFilterHint");
                        _targetItem.ToolTip = T("Inventory.ItemFilterHint");
                        _post.Content = T("Common.OK");
                        _cancel.Content = T("Common.Cancel");
                        _close.Content = T("Common.Close");
                    }

                    public static void Open(Window? owner)
                    {
                        var window = new MatMergeWin(owner);
                        window.ShowDialog();
                    }

                    private void BuildItemMoveLayout()
                    {
                        var root = new Grid { Margin = new Thickness(12, 10, 12, 8) };
                        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                        AddItemPickerRow(root, 0, _sourceItemLabel, _sourceItem);
                        AddItemPickerRow(root, 1, _targetItemLabel, _targetItem);
                        _sourceItem.Margin = new Thickness(0, 0, 0, 6);

                        var buttons = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            Margin = new Thickness(0, 4, 0, 0)
                        };
                        FlowAlign.End(buttons);
                        _post.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
                        _post.Margin = new Thickness(0, 0, 4, 0);
                        _post.SetResourceReference(StyleProperty, "VisuAccentButtonStyle");
                        // Not IsDefault: Enter in a item field
                        // must search/open, not move history.
                        _post.Click += MoveHistory_Click;
                        _cancel.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
                        _cancel.SetResourceReference(StyleProperty, "VisuButtonStyle");
                        _cancel.IsCancel = true;
                        _cancel.Click += (_, _) => Close();
                        _close.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
                        _close.Margin = new Thickness(4, 0, 0, 0);
                        _close.SetResourceReference(StyleProperty, "VisuButtonStyle");
                        _close.Click += (_, _) => Close();
                        buttons.Children.Add(_post);
                        buttons.Children.Add(_cancel);
                        buttons.Children.Add(_close);
                        Grid.SetRow(buttons, 2);
                        root.Children.Add(buttons);

                        _sourceItem.TextChanged += (_, _) => _sourceItemId = null;
                        _targetItem.TextChanged += (_, _) => _targetItemId = null;
                        // ONE PreviewKeyDown per field: Enter/F9 exact-
                        // resolves the typed code/name in place, and
                        // opens the item search only when there is no
                        // exact/unique match (empty field included).
                        // No side "..." buttons (owner rule: search
                        // fields search themselves).
                        _sourceItem.PreviewKeyDown += (_, e) =>
                        {
                            if (e.Key is not (Key.Enter or Key.F9)) return;
                            e.Handled = true;
                            ResolveItemId(_sourceItem, true, openSearchOnMiss: true);
                        };
                        _targetItem.PreviewKeyDown += (_, e) =>
                        {
                            if (e.Key is not (Key.Enter or Key.F9)) return;
                            e.Handled = true;
                            ResolveItemId(_targetItem, false, openSearchOnMiss: true);
                        };
                        Content = root;
                    }

                    private static void AddItemPickerRow(
                        Grid root,
                        int row,
                        TextBlock label,
                        TextBox input)
                    {
                        var line = new Grid { Margin = new Thickness(0, 0, 0, 6) };
                        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
                        line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        label.VerticalAlignment = VerticalAlignment.Center;
                        label.Margin = new Thickness(0, 0, 7, 0);
                        Grid.SetColumn(label, 0);
                        line.Children.Add(label);
                        input.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
                        // Dynamic field minimum: Arabic 24 /
                        // non-Arabic 25 via the central token.
                        input.SetResourceReference(MinHeightProperty, "FieldHeight");
                        Grid.SetColumn(input, 1);
                        line.Children.Add(input);
                        Grid.SetRow(line, row);
                        root.Children.Add(line);
                    }

                    private void PickItem(TextBox input, bool source)
                    {
                        var item = SerWin.PickItem(this, input.Text);
                        if (item is null)
                            return;
                        input.Text = $"{item.Code} — {DisplayItemName(item)}";
                        if (source)
                            _sourceItemId = item.Id;
                        else
                            _targetItemId = item.Id;
                    }

                    private static string DisplayItemName(MatRepo.MatRec item)
                        => item.Name;

                    private void MoveHistory_Click(object sender, RoutedEventArgs e)
                    {
                        if (_isMovingHistory)
                            return;
                        if (!AppHost.Permissions.Has(PermCat.Inventory.ItemUpdate))
                        {
                            ShowWarn("Cards.PermissionDenied");
                            return;
                        }
                        long? sourceId;
                        long? targetId;
                        try
                        {
                            // OK: typed-but-ambiguous opens search (old
                            // behaviour); an empty field is a plain
                            // validation miss, no picker.
                            sourceId = ResolveItemId(_sourceItem, true,
                                openSearchOnMiss: _sourceItem.Text.Trim().Length > 0);
                            targetId = ResolveItemId(_targetItem, false,
                                openSearchOnMiss: _targetItem.Text.Trim().Length > 0);
                        }
                        catch (Exception ex)
                        {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.MoveHistory_Click");
                            ShowFailure("INV-MRG-005", ex, "Loading items for history transfer failed.");
                            return;
                        }
                        if (sourceId is not long ||
                            targetId is not long ||
                            sourceId == targetId)
                        {
                            ShowFailure("INV-MRG-001");
                            return;
                        }

                        _isMovingHistory = true;
                        _post.IsEnabled = false;
                        try
                        {
                            var result = StkPost.MoveItemHistory(sourceId.Value, targetId.Value);
                            AppHost.Logging?.LogInfo(
                                "ItemHistoryMove",
                                $"[INV-MRG-000] Moved {result.DocumentLines} document lines and {result.Movements} stock movements from item {sourceId} to {targetId} for company '{AppState.CurrentCompanyCode}'.");
                            DlgSvc.Info(this, T("Inventory.ItemMoveCompleted").Replace(
                                    "{0}",
                                    result.Total.ToString(CultureInfo.InvariantCulture),
                                    StringComparison.Ordinal), T("Application.Success"));
                            DialogResult = true;
                        }
                        catch (StkPost.ItemHistoryMoveException ex)
                        {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.MoveHistory_Click");
                            ShowFailure(ex.ErrorCode, ex, ex.Message);
                        }
                        catch (Exception ex)
                        {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.MoveHistory_Click");
                            ShowFailure("INV-MRG-005", ex, "Moving item history failed.");
                        }
                        finally
                        {
                            _isMovingHistory = false;
                            _post.IsEnabled = true;
                        }
                    }

                    private long? ResolveItemId(TextBox input, bool source, bool openSearchOnMiss)
                    {
                        var selectedId = source ? _sourceItemId : _targetItemId;
                        if (selectedId is not null)
                            return selectedId;
                        var query = input.Text.Trim();
                        if (query.Length == 0)
                        {
                            // Enter/F9 on an empty field opens search.
                            if (openSearchOnMiss)
                                PickItem(input, source);
                            return source ? _sourceItemId : _targetItemId;
                        }

                        var items = MatRepo.LoadAll();
                        // Exact code/name wins in place even when other
                        // items merely contain the typed text.
                        var exact = items.Where(item =>
                                string.Equals(item.Code, query, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(item.Name, query, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(item.ShortName, query, StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(item.SearchName, query, StringComparison.OrdinalIgnoreCase))
                            .ToList();
                        var matches = exact.Count > 0
                            ? exact
                            : items.Where(item =>
                                    item.Code.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                    item.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                    item.ShortName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                    item.SearchName.Contains(query, StringComparison.OrdinalIgnoreCase))
                                .ToList();
                        if (matches.Count == 1)
                        {
                            var match = matches[0];
                            input.Text = $"{match.Code} — {DisplayItemName(match)}";
                            if (source)
                                _sourceItemId = match.Id;
                            else
                                _targetItemId = match.Id;
                            return match.Id;
                        }

                        if (openSearchOnMiss)
                            PickItem(input, source);
                        return source ? _sourceItemId : _targetItemId;
                    }

                    private void BuildLayout()
                    {
                        var root = new Grid { Margin = new Thickness(10) };
                        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                        _hint.Margin = new Thickness(0, 0, 0, 5);
                        _hint.TextWrapping = TextWrapping.Wrap;
                        Grid.SetRow(_hint, 0);
                        root.Children.Add(_hint);

                        var warehouses = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                        warehouses.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        warehouses.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        warehouses.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        warehouses.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        var sourceLabel = new TextBlock
                        {
                            Name = "SourceLabel",
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 8, 0)
                        };
                        var targetLabel = new TextBlock
                        {
                            Name = "TargetLabel",
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(12, 0, 6, 0)
                        };
                        _source.BorderThickness = new Thickness(0);
                        _source.Background = Brushes.Transparent;
                        _target.BorderThickness = new Thickness(0);
                        _target.Background = Brushes.Transparent;
                        var sourceShell = CreateFieldShell(_source);
                        sourceShell.Margin = new Thickness(0, 0, 10, 0);
                        var targetShell = CreateFieldShell(_target);
                        _target.Margin = new Thickness(0);
                        Grid.SetColumn(sourceLabel, 0);
                        Grid.SetColumn(sourceShell, 1);
                        Grid.SetColumn(targetLabel, 2);
                        Grid.SetColumn(targetShell, 3);
                        warehouses.Children.Add(sourceLabel);
                        warehouses.Children.Add(sourceShell);
                        warehouses.Children.Add(targetLabel);
                        warehouses.Children.Add(targetShell);
                        warehouses.Tag = (sourceLabel, targetLabel);
                        Grid.SetRow(warehouses, 1);
                        root.Children.Add(warehouses);

                        _grid.AutoGenerateColumns = false;
                        _grid.CanUserAddRows = false;
                        _grid.CanUserDeleteRows = false;
                        _grid.Margin = new Thickness(0, 0, 0, 5);
                        _grid.SetResourceReference(StyleProperty, "VisuDataGridStyle");
                        _grid.SetResourceReference(DataGrid.ColumnHeaderStyleProperty, "VisuDataGridHeaderStyle");
                        _grid.SetResourceReference(DataGrid.RowStyleProperty, "VisuDataGridRowStyle");
                        _grid.SetResourceReference(DataGrid.CellStyleProperty, "VisuDataGridCellStyle");
                        _grid.SetResourceReference(BackgroundProperty, "SurfaceBrush");
                        _grid.Columns.Add(new DataGridTextColumn
                        {
                            Binding = new System.Windows.Data.Binding(nameof(TransferRow.Code)),
                            IsReadOnly = true,
                            Width = 125
                        });
                        _grid.Columns.Add(new DataGridTextColumn
                        {
                            Binding = new System.Windows.Data.Binding(nameof(TransferRow.Name)),
                            IsReadOnly = true,
                            Width = new DataGridLength(1, DataGridLengthUnitType.Star)
                        });
                        _grid.Columns.Add(new DataGridTextColumn
                        {
                            Binding = new System.Windows.Data.Binding(nameof(TransferRow.AvailableText)),
                            IsReadOnly = true,
                            Width = 150
                        });
                        _grid.Columns.Add(new DataGridTextColumn
                        {
                            Binding = new System.Windows.Data.Binding(nameof(TransferRow.QuantityText))
                            {
                                UpdateSourceTrigger = System.Windows.Data.UpdateSourceTrigger.PropertyChanged
                            },
                            EditingElementStyle = CreateGridEditorStyle(),
                            Width = 160
                        });
                        Grid.SetRow(_grid, 2);
                        root.Children.Add(_grid);
                        _reason.SetResourceReference(StyleProperty, "VisuTextBoxStyle");
                        var reasonRow = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                        reasonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                        reasonRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        reasonRow.Children.Add(new TextBlock
                        {
                            Name = "ReasonLabel",
                            VerticalAlignment = VerticalAlignment.Center,
                            Margin = new Thickness(0, 0, 8, 0)
                        });
                        _reason.MaxLength = 500;
                        Grid.SetColumn(_reason, 1);
                        reasonRow.Children.Add(_reason);
                        reasonRow.Tag = reasonRow.Children[0];
                        Grid.SetRow(reasonRow, 3);
                        root.Children.Add(reasonRow);

                        var buttons = new StackPanel
                        {
                            Orientation = Orientation.Horizontal,
                            
                        };
                        FlowAlign.End(buttons);
                        _post.MinWidth = ShouTech.App.Services.VisuId.PrimaryButtonMinWidth;
                        _post.Margin = new Thickness(0, 0, 4, 0);
                        _post.SetResourceReference(StyleProperty, "VisuAccentButtonStyle");
                        // Not IsDefault: Enter while editing a
                        // quantity cell or the reason must not
                        // post the warehouse transfer.
                        _post.Click += Post_Click;
                        _cancel.MinWidth = ShouTech.App.Services.VisuId.ButtonMinWidth;
                        _cancel.SetResourceReference(StyleProperty, "VisuButtonStyle");
                        _cancel.IsCancel = true;
                        _cancel.Click += (_, _) => Close();
                        buttons.Children.Add(_post);
                        buttons.Children.Add(_cancel);
                        Grid.SetRow(buttons, 4);
                        root.Children.Add(buttons);
                        Content = root;

                    }

                    private Border CreateFieldShell(Control control)
                        => new()
                        {
                            BorderBrush = TryFindResource("BorderBrush") as Brush,
                            Background = TryFindResource("FieldBackgroundBrush") as Brush,
                            BorderThickness = new Thickness(1),
                            CornerRadius = new CornerRadius(6),
                            Child = control
                        };

                    private Style CreateGridEditorStyle()
                    {
                        var style = new Style(
                            typeof(TextBox),
                            TryFindResource("VisuTextBoxStyle") as Style);
                        style.Setters.Add(new Setter(FrameworkElement.HeightProperty, 24d));
                        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(1, 0, 1, 0)));
                        style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
                        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
                        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
                        return style;
                    }

                    private void LoadItems()
                    {
                        if (_source.SelectedItem is not MatRepo.WarehouseRec warehouse)
                            return;
                        try
                        {
                            _rows.Clear();
                            _rows.AddRange(MatRepo.LoadStockRows(warehouse.Id)
                                .Where(x => x.Quantity > 0)
                                .Select(x => new TransferRow
                                {
                                    ItemId = x.ItemId,
                                    Code = x.Code,
                                    Name = x.Name,
                                    Available = x.Quantity
                                }));
                            _grid.ItemsSource = null;
                            _grid.ItemsSource = _rows;
                            _post.IsEnabled = true;
                            _hint.Text = _rows.Count == 0
                                ? T("Inventory.TransferNoStock")
                                : T("Inventory.TransferHint");
                        }
                        catch (Exception ex)
                        {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.LoadItems");
                            _post.IsEnabled = false;
                            ShowFailure(ErrLoad, ex, "Loading item balances for transfer failed.");
                        }
                    }

                    private void Post_Click(object sender, RoutedEventArgs e)
                    {
                        _grid.CommitEdit(DataGridEditingUnit.Cell, true);
                        _grid.CommitEdit(DataGridEditingUnit.Row, true);

                        if (_source.SelectedItem is not MatRepo.WarehouseRec source ||
                            _target.SelectedItem is not MatRepo.WarehouseRec target ||
                            source.Id == target.Id)
                        {
                            ShowFailure("INV-TRF-001");
                            return;
                        }

                        if (string.IsNullOrWhiteSpace(_reason.Text))
                        {
                            ShowValidation(T("Inventory.TransferReasonRequired"));
                            _reason.Focus();
                            return;
                        }

                        var lines = new List<StkPost.StockTransferLine>();
                        foreach (var row in _rows)
                        {
                            if (string.IsNullOrWhiteSpace(row.QuantityText))
                                continue;
                            if (!decimal.TryParse(row.QuantityText, NumberStyles.Number, CultureInfo.InvariantCulture, out var qty))
                            {
                                ShowValidation($"{row.Code}: {T("Inventory.TransferQtyInvalid")}");
                                return;
                            }
                            if (qty == 0)
                                continue;
                            if (qty < 0 || qty > row.Available || decimal.Round(qty, 4) != qty)
                            {
                                ShowValidation($"{row.Code}: {T("Inventory.TransferQtyInvalid")}");
                                return;
                            }
                            lines.Add(new StkPost.StockTransferLine(row.ItemId, row.Code, qty));
                        }

                        if (lines.Count == 0)
                        {
                            ShowValidation(T("Inventory.TransferNoQty"));
                            return;
                        }

                        try
                        {
                            var documentNo = StkPost.PostTransfer(
                                source.Id,
                                target.Id,
                                AppClock.Today,
                                _reason.Text,
                                lines);
                            AppHost.Logging?.LogInfo("InventoryTransfer", $"[INV-TRF-000] Transfer {documentNo} posted for company '{AppState.CurrentCompanyCode}'.");
                            DlgSvc.Info(this, T("Inventory.TransferPosted").Replace("{0}", documentNo, StringComparison.Ordinal), T("Application.Success"));
                            DialogResult = true;
                        }
                        catch (StkPost.StockTransferException ex)
                        {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.Post_Click");
                            ShowFailure(ex.ErrorCode, ex, ex.Message);
                        }
                        catch (Exception ex)
                        {
                            AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "WhsWin.xaml.Post_Click");
                            ShowFailure(ErrPost, ex, "Posting item transfer failed.");
                        }
                    }

                    private void UpdateWarehouseCaptions()
                    {
                        if (Content is not Grid root || root.Children.Count < 2 ||
                            root.Children[1] is not Grid warehouseGrid ||
                            warehouseGrid.Tag is not ValueTuple<TextBlock, TextBlock> labels)
                            return;
                        labels.Item1.Text = T("Inventory.TransferSource");
                        labels.Item2.Text = T("Inventory.TransferTarget");
                        if (root.Children[3] is Grid reasonGrid && reasonGrid.Tag is TextBlock reasonLabel)
                            reasonLabel.Text = T("Inventory.TransferReason");
                    }

                    private void ShowFailure(string code, Exception? exception = null, string? logMessage = null)
                    {
                        var message = code switch
                        {
                            "INV-MRG-001" => T("Inventory.ItemMoveInvalid"),
                            "INV-MRG-002" => T("Inventory.ItemMoveFailed"),
                            "INV-MRG-003" => T("Inventory.ItemMoveUnitMismatch"),
                            "INV-MRG-004" => T("Inventory.ItemMoveNoHistory"),
                            "INV-MRG-005" => T("Inventory.ItemMoveFailed"),
                            "INV-TRF-001" => T("Inventory.TransferInvalid"),
                            "INV-TRF-002" => T("Inventory.TransferFailed"),
                            "INV-TRF-003" => T("Inventory.TransferLoadFailed"),
                            "INV-TRF-004" => T("Inventory.TransferInsufficientStock"),
                            _ => T("Inventory.TransferFailed")
                        };
                        DlgSvc.Error(this, $"{message}\n[{code}]", T("Common.Error"));
                        LogError(code, logMessage ?? "Stock transfer validation failed.", exception);
                    }

                    private void ShowValidation(string message)
                        => ShowFailure("INV-TRF-001", logMessage: message);

                    private static void LogError(string code, string message, Exception? exception = null)
                        => AppHost.Logging?.LogError(
                            "ItemHistoryMove",
                            $"[{code}] {message}",
                            exception);

                    private sealed class TransferRow
                    {
                        public long ItemId { get; init; }
                        public string Code { get; init; } = "";
                        public string Name { get; init; } = "";
                        public decimal Available { get; init; }
                        public string AvailableText => AppFormat.FormatNumber(Available, "N4");
                        public string QuantityText { get; set; } = "";
                    }
                }
}
