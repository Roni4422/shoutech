using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using ShouTech.App;
using ShouTech.App.Localization;
using ShouTech.App.Services;

using ShouTech.Domain;
namespace ShouTech.App.Views
{
    /// <summary>
    /// Class card window (بطاقة صنف; not the item-group window). Persists to the current company database
    /// (AppState.CurrentCompanyCode). Status bar shows user and database name.
    /// User-visible strings come from Resources/Lang via Loc (ClsWin.* keys).
    /// Notifications use a Windows-style toast with error catalog codes.
    ///
    /// Alignment of fields, labels, buttons, and tree items follows the
    /// window language automatically through the central visual identity
    /// styles (DataTriggers bound to Window.FlowDirection). No content-based
    /// direction switching is performed in this file.
    /// </summary>
    public sealed class ItemLookupOption
    {
        public long Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Code { get; init; } = string.Empty;
    }

    public sealed class ClsMatRow
    {
        public long? ItemId { get; set; }
        public string ItemName { get; set; } = string.Empty;
        public string Code { get; set; } = string.Empty;
        public string Class { get; set; } = string.Empty;
        public bool IsEntry => !ItemId.HasValue;
    }

    public partial class ClsWin : BaseWin
    {
        // Error catalog codes (CAT-xxx)
        private const string ErrSaveFailed      = "CAT-001";
        private const string ErrDeleteFailed    = "CAT-002";
        private const string ErrLoadFailed      = "CAT-003";
        private const string ErrSearchFailed    = "CAT-004";
        private const string ErrImageFailed     = "CAT-005";
        private const string ErrRepoUnavailable = "CAT-006";

        private readonly List<MatRepo.MatGroupRec> _classes = new();
        private readonly List<MatRepo.ClsMatRec> _items = new();
        private readonly System.Collections.ObjectModel.ObservableCollection<ClsMatRow> _itemRows = new();
        private readonly List<ItemLookupOption> _itemSuggestions = new();
        private Dictionary<string, List<MatRepo.ClsMatRec>> _itemsByClass =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly List<MatRepo.WarehouseRec> _warehouses = new();
        private MatRepo.MatGroupRec? _current;
        private string? _pendingImagePath;
        private byte[]? _pendingImageData;
        private string? _pendingImageMime;
        private bool _isNew;
        private bool _isEditing;
        private bool _isLoading;
        private bool _isBusy;
        private bool _repoAvailable = true;
        private bool _suppressTreeSelect;
        private string _editSnapshot = string.Empty;
        private string _nextCardNoPreview = string.Empty;
        private bool _loaded;
        private long? _pendingOpenClassId;
        private bool _pendingOpenEdit;
        private string? _pendingNewParentCode;
        private string? _newParentCode;

        /// <summary>Localized string under ClsWin.* with English fallback.</summary>
        public IReadOnlyList<ItemLookupOption> ItemSuggestions => _itemSuggestions;

        private static string L(string key, string fallback)
            => Loc.Get("ClsWin." + key, fallback);

        private static string Lf(string key, string fallback, params object[] args)
        {
            var fmt = L(key, fallback);
            try { return string.Format(CultureInfo.CurrentCulture, fmt, args); }
            catch (Exception exL59) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL59, "ClsWin.xaml.Lf"); return fmt; }
        }

        public ClsWin()
        {
            try
            {
                InitializeComponent();
                VisuId.ApplyWindow(this);
                AttachSerialSearch(
                    TxtCardNo,
                    typed => Task.FromResult(FetchTypedClassNumber(typed)),
                    CurrentSerialNumber);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.ClsWin");
                MessageBox.Show(
                    L("InitFailed", "Could not initialize the class card window.") + "\n\n" + ex.Message,
                    L("Title", "Class Card"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            Loaded += OnLoaded;
        }

        /// <summary>Opens one saved class in this separate class
        /// card. Normal opening remains New (blank, last number + 1);
        /// the items directory uses this explicit path.</summary>
        public bool OpenClass(long classId, bool beginEdit = false)
        {
            if (!_loaded)
            {
                _pendingOpenClassId = classId;
                _pendingOpenEdit = beginEdit;
                return true;
            }
            if (!ConfirmDiscardEdits())
                return false;
            LoadCards();
            BuildTree(classId);
            var index = _classes.FindIndex(x => x.Id == classId);
            if (index < 0)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                    new InvalidOperationException($"No class record carries id {classId}."),
                    "ClsWin.OpenClass");
                ShowToast(false, T("RecordNavigation.NotFound"), ErrSearchFailed);
                return false;
            }
            ShowCard(index);
            if (beginEdit)
                Edit_Click(this, new RoutedEventArgs());
            return _current?.Id == classId;
        }

        /// <summary>Items-directory delete-class entry: deletion
        /// happens only in this card, so focus its Delete button
        /// once the class is shown (after load when still pending).</summary>
        public void FocusDeleteButton()
        {
            Dispatcher.BeginInvoke(new Action(() => BtnDelete.Focus()),
                System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>Starts a blank new class under the directory's
        /// selected parent. The card design is unchanged; the parent
        /// is carried as data and saved with the new class.</summary>
        public void SetNewParentCode(string? parentCode)
        {
            if (!_loaded)
            {
                _pendingNewParentCode = string.IsNullOrWhiteSpace(parentCode)
                    ? null
                    : parentCode.Trim();
                return;
            }
            if (!ConfirmDiscardEdits())
                return;
            PrepareNew();
            _newParentCode = string.IsNullOrWhiteSpace(parentCode)
                ? null
                : parentCode.Trim();
            FillParentOptions(null);
            _editSnapshot = CaptureEditState();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;

            UiLoczr.ApplyToWindow(this);
            RefreshStatusBar();

            try
            {
                LoadWarehouses();
                ReloadAll();
                _loaded = true;
                if (_pendingOpenClassId.HasValue)
                {
                    var pendingId = _pendingOpenClassId.Value;
                    var beginEdit = _pendingOpenEdit;
                    _pendingOpenClassId = null;
                    _pendingOpenEdit = false;
                    OpenClass(pendingId, beginEdit);
                }
                else if (!string.IsNullOrWhiteSpace(_pendingNewParentCode))
                {
                    _newParentCode = _pendingNewParentCode;
                    _pendingNewParentCode = null;
                    if (_isNew)
                        FillParentOptions(null);
                    _editSnapshot = CaptureEditState();
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.OnLoaded");
                ShowToast(false, L("LoadFailed", "Could not load class cards."), ErrLoadFailed, ex.Message);
                PrepareNew();
            }
        }

        // Owner sides 2026-12-23: Arabic fields LEFT, classes
        // directory RIGHT; English mirrored. Explicit columns
        // (shell RTL + WPF FlowDirection double-mirrored it).
        private void ApplySectionSides()
        {
            var arabic = System.Globalization.CultureInfo.CurrentUICulture
                .TwoLetterISOLanguageName == "ar";
            Grid.SetColumn(DirectorySection, arabic ? 2 : 0);
            Grid.SetColumn(FieldsSection, arabic ? 0 : 2);
            var cols = SectionsGrid.ColumnDefinitions;
            cols[0].Width = arabic ? new GridLength(300) : new GridLength(1, GridUnitType.Star);
            cols[2].Width = arabic ? new GridLength(1, GridUnitType.Star) : new GridLength(300);
        }

        protected override void ApplyLocalizedText()
        {
            ApplySectionSides();
            // Captions are localized by UiLoczr.ApplyToWindow using the
            // loc:LocProps.Key / ToolTipKey attributes on the XAML elements.
            // Nothing additional is required here.
        }

        protected override void OnLanguageChanged()
        {
            base.OnLanguageChanged();
            RefreshStatusBar();
        }

        // ================================================================
        //  Status bar
        // ================================================================
        /// <summary>
        /// Status bar always shows user and database name.
        /// Save/error messages use toast only - never overwrite this bar.
        /// </summary>
        private void RefreshStatusBar()
        {
            try
            {
                var user = AppState.CurrentUser?.Username;
                if (string.IsNullOrWhiteSpace(user))
                    user = Environment.UserName;

                var db = AppState.CurrentDatabaseName;
                if (string.IsNullOrWhiteSpace(db))
                {
                    try
                    {
                        var cs = DatabaseRuntime.GetConnectionString();
                        db = ExtractDbName(cs) ?? "-";
                    }
                    catch (Exception exL137)
                    {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL137, "ClsWin.xaml.RefreshStatusBar");
                        db = "-";
                    }
                }

                SafeSet(TxtStatus, Lf("StatusUserDb", "User: {0}  |  Database: {1}", user, db));
            }
            catch (Exception exL145)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL145, "ClsWin.xaml.RefreshStatusBar");
                SafeSet(TxtStatus, Lf("StatusUserDb", "User: {0}  |  Database: {1}", "-", "-"));
            }
        }

        private static string? ExtractDbName(string? connectionString)
        {
            if (string.IsNullOrWhiteSpace(connectionString)) return null;
            foreach (var part in connectionString.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2, StringSplitOptions.TrimEntries);
                if (kv.Length != 2) continue;
                var key = kv[0].Trim();
                if (key.Equals("Database", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Initial Catalog", StringComparison.OrdinalIgnoreCase) ||
                    key.Equals("Data Source", StringComparison.OrdinalIgnoreCase))
                {
                    var val = kv[1].Trim();
                    if (val.EndsWith(".db", StringComparison.OrdinalIgnoreCase) ||
                        val.EndsWith(".sqlite", StringComparison.OrdinalIgnoreCase))
                        return Path.GetFileName(val);
                    return val;
                }
            }
            return null;
        }

        // ================================================================
        //  Data loading
        // ================================================================
        private void ReloadAll()
        {
            if (_isBusy) return;
            _isBusy = true;
            _isLoading = true;
            try
            {
                LoadCards();
                BuildTree();

                // Opening behaves exactly like New/Add: blank fields,
                // serial = last card number + 1. Existing classes
                // remain reachable through the tree, arrows and typed
                // serial search.
                PrepareNew();
            }
            finally
            {
                _isLoading = false;
                _isBusy = false;
                RefreshStatusBar();
            }
        }

        private void LoadWarehouses()
        {
            _warehouses.Clear();
            try
            {
                var list = MatRepo.LoadWarehouses();
                if (list != null)
                    _warehouses.AddRange(list);
            }
            catch (Exception exL220)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL220, "ClsWin.xaml.LoadWarehouses");
                // Loading failed - leave the list empty. The class card can
                // still be viewed and edited; the warehouse field simply stays
                // unselected. Never fabricate a synthetic warehouse record.
            }

            if (CmbWarehouse == null) return;

            CmbWarehouse.ItemsSource = null;
            CmbWarehouse.ItemsSource = _warehouses;

            if (_warehouses.Count == 0)
            {
                CmbWarehouse.SelectedItem = null;
                return;
            }

            var def =
                _warehouses.FirstOrDefault(w => w.IsDefault)
                ?? _warehouses[0];

            CmbWarehouse.SelectedItem = def;
        }

        private void LoadCards()
        {
            _classes.Clear();
            _repoAvailable = true;
            try
            {
                var records = MatRepo.LoadClasses();
                if (records == null) return;

                foreach (var item in records
                             .Where(x => x != null && !x.IsDeleted)
                             .OrderBy(x => x.Code, TreeHierarchy.CodeComparer)
                             .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                             .ThenBy(x => x.CardNo))
                {
                    _classes.Add(item);
                }
            }
            catch (Exception exL264)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL264, "ClsWin.xaml.LoadCards");
                _repoAvailable = false;
                _classes.Clear();
            }

            // Items added to a class on the item card
            // appear in this tree under their class.
            _items.Clear();
            try
            {
                _items.AddRange(MatRepo.LoadClassItems()
                    .OrderBy(m => m.Code, TreeHierarchy.CodeComparer)
                    .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(m => m.Id));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.LoadClassItems");
            }

            _itemSuggestions.Clear();
            _itemSuggestions.AddRange(_items.Select(m => new ItemLookupOption
            {
                Id = m.Id,
                Name = m.Name,
                Code = m.Code
            }));

            _itemsByClass = new Dictionary<string, List<MatRepo.ClsMatRec>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var item in _items)
            {
                var parent = ResolveItemClass(item);
                if (parent == null)
                    continue;
                if (!_itemsByClass.TryGetValue(parent, out var list))
                    _itemsByClass[parent] = list = new List<MatRepo.ClsMatRec>();
                list.Add(item);
            }
        }

        private void BuildTree(long? selectId = null)
        {
            if (TreeClasses == null) return;

            _suppressTreeSelect = true;
            try
            {
                TreeClasses.Items.Clear();

                var byCode = _classes
                    .Where(x => !string.IsNullOrWhiteSpace(x.Code))
                    .GroupBy(x => x.Code.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                // Codeless classes (imported/seeded rows may carry only
                // card_no + name) are roots too: filtering them out left
                // the classes directory empty while the card showed the
                // class (owner screenshot 2026-12-18, laptop class).
                var roots = _classes
                    .Where(x => string.IsNullOrWhiteSpace(x.Code)
                                || string.IsNullOrWhiteSpace(x.ParentCode)
                                || !byCode.ContainsKey(x.ParentCode.Trim()))
                    .OrderBy(x => x.Code, TreeHierarchy.CodeComparer)
                    .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(x => x.CardNo)
                    .ToList();

                TreeViewItem? toSelect = null;

                foreach (var root in roots)
                {
                    var node = CreateTreeNode(root);
                    TreeClasses.Items.Add(node);
                    if (selectId.HasValue && root.Id == selectId.Value)
                        toSelect = node;
                    AttachChildren(node, root.Code, byCode, selectId, ref toSelect);
                }

                if (toSelect != null)
                {
                    toSelect.IsSelected = true;
                    toSelect.BringIntoView();
                }
            }
            finally
            {
                _suppressTreeSelect = false;
            }
        }

        private static TreeViewItem CreateTreeNode(MatRepo.MatGroupRec rec)
        {
            // Yellow folder before the code: this node is a parent
            // class. First child of the header stack, so in
            // Arabic it sits at the reading-start side, before
            // "1 - name"; digits are always Western.
            var glyph = new TextBlock
            {
                Text = "\U0001F4C2",
                FontSize = 14,
                Margin = new Thickness(2, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(glyph);
            header.Children.Add(new TextBlock
            {
                Text = LangDirSv.WesternDigits(rec.Display),
                VerticalAlignment = VerticalAlignment.Center
            });

            var node = new TreeViewItem
            {
                Header = header,
                Tag = rec,
                IsExpanded = true
            };
            node.Expanded += (_, _) => glyph.Text = "\U0001F4C2";
            node.Collapsed += (_, _) => glyph.Text = "\U0001F4C1";
            return node;
        }

        private void AttachChildren(
            TreeViewItem parentNode,
            string? parentCode,
            Dictionary<string, MatRepo.MatGroupRec> byCode,
            long? selectId,
            ref TreeViewItem? toSelect)
        {
            // Sub-classes first, ascending code/name; then the
            // items of THIS class, ascending code/name. Each item
            // sits under exactly one class: the class chosen on
            // its item card (items.class_code). The items were
            // loaded and grouped in LoadCards but never attached
            // here, so this directory showed class folders with
            // nothing under them.
            if (!string.IsNullOrWhiteSpace(parentCode))
            {
                var children = _classes
                    .Where(x => !string.IsNullOrWhiteSpace(x.ParentCode) &&
                                string.Equals(x.ParentCode.Trim(), parentCode.Trim(),
                                    StringComparison.OrdinalIgnoreCase))
                    .OrderBy(x => x.Code, TreeHierarchy.CodeComparer)
                    .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(x => x.CardNo);

                foreach (var child in children)
                {
                    var node = CreateTreeNode(child);
                    parentNode.Items.Add(node);
                    if (selectId.HasValue && child.Id == selectId.Value)
                        toSelect = node;
                    AttachChildren(node, child.Code, byCode, selectId, ref toSelect);
                }
            }

            foreach (var item in ItemsOf(parentCode ?? string.Empty)
                         .OrderBy(m => m.Code, TreeHierarchy.CodeComparer)
                         .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                         .ThenBy(m => m.Id))
                parentNode.Items.Add(CreateItemNode(item));
        }

        private IEnumerable<MatRepo.ClsMatRec> ItemsOf(string classCode)
            => _itemsByClass.TryGetValue(classCode.Trim(), out var list)
                ? list
                : Enumerable.Empty<MatRepo.ClsMatRec>();

        private string? ResolveItemClass(MatRepo.ClsMatRec item)
        {
            // Class chosen on the item card only: the itemsGroup
            // field is a different entity and never places a item
            // under a class (owner 2026-12-17). Values may hold the
            // class code or a legacy class name.
            foreach (var value in new[] { item.Class })
            {
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                var needle = value.Trim();
                var match = _classes.FirstOrDefault(x =>
                    string.Equals(x.Code?.Trim(), needle, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.Name?.Trim(), needle, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.NameEn?.Trim(), needle, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return match.Code?.Trim();
            }
            return null;
        }

        private static TreeViewItem CreateItemNode(MatRepo.ClsMatRec item)
        {
            var label = string.IsNullOrWhiteSpace(item.Code)
                ? item.Name
                : $"{item.Code.Trim()} - {item.Name}";
            var header = new StackPanel { Orientation = Orientation.Horizontal };
            header.Children.Add(new TextBlock
            {
                Text = "\uE8A5",
                FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 12,
                Margin = new Thickness(2, 0, 2, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            header.Children.Add(new TextBlock
            {
                Text = LangDirSv.WesternDigits(label),
                VerticalAlignment = VerticalAlignment.Center
            });
            return new TreeViewItem { Header = header, Tag = item };
        }

        private void TreeClasses_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_suppressTreeSelect || _isLoading || _isBusy) return;
            if (e.NewValue is not TreeViewItem item) return;
            if (item.Tag is not MatRepo.MatGroupRec rec) return;

            var idx = _classes.FindIndex(x => x.Id == rec.Id);
            if (idx >= 0 && ConfirmDiscardEdits())
                ShowCard(idx);
            else if (_current is not null)
            {
                SelectTreeNode(_current.Id);
                RefreshItemsGrid();
            }
            else
            {
                ClearTreeSelection();
                RefreshItemsGrid();
            }
        }

        // ================================================================
        //  Card rendering
        // ================================================================
        private void RefreshItemsGrid()
        {
            _itemRows.Clear();
            if (_current is not null)
            {
                var memberIds = MatGroupRepo.LoadMemberIds(_current.Id);
                foreach (var item in _items.Where(m => memberIds.Contains(m.Id)))
                {
                    _itemRows.Add(new ClsMatRow
                    {
                        ItemId = item.Id,
                        ItemName = item.Name,
                        Code = item.Code,
                        Class = item.Class ?? string.Empty,
                    });
                }
                _itemRows.Add(new ClsMatRow());
            }
        }

        private void ItemPicker_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is ComboBox picker && picker.IsEditable)
                picker.IsDropDownOpen = true;
        }

        private void BtnOffers_Click(object sender, RoutedEventArgs e)
        {
            if (_current is null || _isNew || _current.Id <= 0)
            {
                ShowToast(false,
                    L("SaveClassBeforeOffers", "Save the class card before defining its promotions."),
                    ErrSaveFailed);
                return;
            }
            if (!AppHost.Permissions.Has(PermCat.Sales.PromotionManage))
            {
                ShowToast(false, T("GroupPromotions.PermissionDenied"), ErrSaveFailed);
                return;
            }

            try
            {
                var window = new GroupOfferWin(_current.Id, _current.Name)
                {
                    Owner = this
                };
                ShouTech.App.Services.WindowActivator.ShowModeless(window, this);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.BtnOffers_Click");
                ShowToast(false, L("PromotionsOpenFailed", "Could not open class promotions."), ErrSaveFailed, ex.Message);
            }
        }

        private void ItemPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isBusy || _current is null || sender is not ComboBox picker ||
                picker.SelectedValue is not long itemId || itemId <= 0 ||
                picker.DataContext is not ClsMatRow row)
                return;

            try
            {
                var selected = _items.FirstOrDefault(m => m.Id == itemId);
                if (selected is null)
                    return;

                if (_itemRows.Any(r => r.ItemId == itemId && !ReferenceEquals(r, row)))
                {
                    ShowToast(false, L("ItemAlreadyLinked", "This item is already linked to the selected class."), ErrSaveFailed);
                    row.ItemId = null;
                    picker.SelectedValue = null;
                    return;
                }

                row.ItemName = selected.Name;
                row.Code = selected.Code;
                row.Class = selected.Class ?? string.Empty;
                var ids = _itemRows.Where(r => r.ItemId.HasValue).Select(r => r.ItemId!.Value).Append(itemId);
                MatGroupRepo.SaveMembers(_current.Id, ids);
                if (_itemRows.All(r => r.ItemId.HasValue))
                    _itemRows.Add(new ClsMatRow());
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.ItemPicker_SelectionChanged");
                ShowToast(false, L("ItemLinkFailed", "Could not link the item to this class."), ErrSaveFailed, ex.Message);
                RefreshItemsGrid();
            }
        }

        private void ShowCard(int index)
        {
            if (_classes.Count == 0)
            {
                PrepareNew();
                return;
            }

            index = Math.Clamp(index, 0, _classes.Count - 1);
            _current = _classes[index];
            _isNew = false;
            _isEditing = false;
            _pendingImagePath = _current.ImagePath;
            _pendingImageData = _current.ImageData;
            _pendingImageMime = _current.ImageMime;

            SafeSet(TxtCardNo, FormatNumber(_current.CardNo));
            SafeSet(TxtCode, _current.Code);
            SafeSet(TxtName, _current.Name);
            SafeSet(TxtNameEn, _current.NameEn);
            SafeSet(TxtSpecs, _current.GeneralSpecs);
            FillParentOptions(_current);
            SelectWarehouse(_current.Warehouse);
            if (_pendingImageData is { Length: > 0 }) LoadImageBytes(_pendingImageData);
            else LoadImagePreview(_current.ImagePath);

            SetFieldsEnabled(false);
            SafeEnable(BtnDelete, true);
            SafeEnable(BtnSave, false);

            SelectTreeNode(_current.Id);
            RefreshStatusBar();
            UpdateNavigationState();
            _editSnapshot = CaptureEditState();
        }

        private void PrepareNew()
        {
            _current = null;
            _newParentCode = null;
            _isNew = true;
            _isEditing = true;
            _pendingImagePath = null;
            _pendingImageData = null;
            _pendingImageMime = null;

            _nextCardNoPreview = GetNextCardNoPreviewText();
            SafeSet(TxtCardNo, _nextCardNoPreview);
            SafeSet(TxtCode, "");
            SafeSet(TxtName, "");
            SafeSet(TxtNameEn, "");
            SafeSet(TxtSpecs, "");
            FillParentOptions(null);
            SelectDefaultWarehouse();
            ClearImagePreview();

            SetFieldsEnabled(true);
            SafeEnable(BtnDelete, false);
            SafeEnable(BtnSave, _repoAvailable);

            ClearTreeSelection();
            RefreshStatusBar();
            UpdateNavigationState();
            _editSnapshot = CaptureEditState();
            try { TxtCode?.Focus(); } catch (Exception exL426) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL426, "ClsWin.xaml.PrepareNew"); }
        }

        private string CurrentSerialNumber()
            => _current is not null && !_isNew
                ? FormatNumber(_current.CardNo)
                : string.IsNullOrWhiteSpace(_nextCardNoPreview)
                    ? GetNextCardNoPreviewText()
                    : _nextCardNoPreview;

        private string CaptureEditState()
            => string.Join("\u001f",
                TxtCode?.Text ?? string.Empty,
                TxtName?.Text ?? string.Empty,
                TxtNameEn?.Text ?? string.Empty,
                TxtSpecs?.Text ?? string.Empty,
                GetSelectedWarehouseValue() ?? string.Empty,
                _pendingImagePath ?? string.Empty,
                _pendingImageData?.Length.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                GetSelectedParentCode() ?? string.Empty);

        private bool ConfirmDiscardEdits()
            => !(_isNew || _isEditing)
               || string.Equals(_editSnapshot, CaptureEditState(), StringComparison.Ordinal)
               || DlgSvc.ConfirmDestructive(
                   this, L("DiscardChanges", "Discard unsaved changes and navigate?"),
                   L("Title", "Class Card"));

        private bool FetchTypedClassNumber(string typed)
        {
            try
            {
                var currentId = _current?.Id;
                LoadCards();
                BuildTree(currentId);
                var index = -1;
                if (long.TryParse(typed, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var number))
                    index = _classes.FindIndex(x => x.CardNo == number);
                if (index < 0)
                    index = _classes.FindIndex(x => string.Equals(
                        LangDirSv.WesternDigits(x.Code), typed,
                        StringComparison.OrdinalIgnoreCase));
                if (index < 0 && long.TryParse(typed, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out number))
                    index = _classes.FindIndex(x => x.Id == number);
                if (index < 0)
                {
                    AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                        new InvalidOperationException($"No class record carries number {typed}."),
                        "ClsWin.FetchTypedClassNumber");
                    ShowToast(false, T("RecordNavigation.NotFound"), ErrSearchFailed);
                    return false;
                }
                if (!_isNew && _current?.Id == _classes[index].Id)
                {
                    SafeSet(TxtCardNo, CurrentSerialNumber());
                    return true;
                }
                if (!ConfirmDiscardEdits())
                    return false;
                ShowCard(index);
                return _current?.Id == _classes[index].Id;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "ClsWin.FetchTypedClassNumber");
                return false;
            }
        }

        private string GetNextCardNoPreviewText()
        {
            if (!_repoAvailable) return string.Empty;
            try
            {
                return MatRepo.GetNextGroupCardNoPreview()
                    .ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.GetNextCardNoPreviewText");
                ShowToast(false,
                    L("CardNumberPreviewFailed", "Could not determine the next card number."),
                    ErrLoadFailed,
                    ex.Message);
                return string.Empty;
            }
        }

        private static DateTime? GetActivityTimestamp(MatRepo.MatGroupRec item)
        {
            var raw = !string.IsNullOrWhiteSpace(item.UpdatedAt)
                ? item.UpdatedAt
                : item.CreatedAt;
            if (string.IsNullOrWhiteSpace(raw)) return null;
            return DateTime.TryParse(raw, CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind | DateTimeStyles.AllowWhiteSpaces, out var value)
                ? value
                : null;
        }

        private string GetNextItemCode()
        {
            var maxCode = _classes
                .Select(x => x.Code)
                .Where(IsNumericCode)
                .Select(NumericCodeValue)
                .Where(value => value >= 0 && value < long.MaxValue)
                .DefaultIfEmpty(0L)
                .Max();

            return (maxCode + 1L).ToString(CultureInfo.InvariantCulture);
        }

        private static bool IsNumericCode(string? code)
            => long.TryParse(code?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
               && value >= 0;

        private static long NumericCodeValue(string? code)
            => long.TryParse(code?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value)
                ? value
                : long.MaxValue;

        // ================================================================
        //  Warehouse selection
        // ================================================================
        /// <summary>
        /// Attempts to match a stored warehouse reference (numeric code, card
        /// number, or name) against the loaded warehouses of the current company.
        /// </summary>
        private void SelectWarehouse(string? codeOrName)
        {
            if (CmbWarehouse == null || _warehouses.Count == 0)
                return;

            MatRepo.WarehouseRec? match = null;

            if (!string.IsNullOrWhiteSpace(codeOrName))
            {
                var needle = codeOrName.Trim();

                match = _warehouses.FirstOrDefault(w =>
                    string.Equals(
                        w.Code.ToString(CultureInfo.InvariantCulture),
                        needle,
                        StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        w.CardNo.ToString(CultureInfo.InvariantCulture),
                        needle,
                        StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.Name, needle, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(w.NameEn, needle, StringComparison.OrdinalIgnoreCase));
            }

            CmbWarehouse.SelectedItem =
                match
                ?? _warehouses.FirstOrDefault(w => w.IsDefault)
                ?? _warehouses[0];
        }

        private void SelectDefaultWarehouse()
        {
            if (CmbWarehouse == null || _warehouses.Count == 0)
                return;

            CmbWarehouse.SelectedItem =
                _warehouses.FirstOrDefault(w => w.IsDefault)
                ?? _warehouses[0];
        }

        // Parent Class picker (owner redesign 2026-12-17: number,
        // name, PARENT, warehouse, picture). The combo existed in
        // the redesigned XAML but was never filled, enabled or
        // read — the parent field was dead and a class's parent
        // could not be changed. Options are CLASSES only (never
        // items groups), excluding the class itself and its
        // descendants so no cycle can be created.
        private sealed record ParentOption(string? Code, string Display)
        {
            // Private nested type: WPF DisplayMemberPath binding cannot
            // reach Display, so selection box fell back to record dump
            // «ParentOption { Code = , Display...» (owner 2026-12-18).
            public override string ToString() => Display;
        }

        private void FillParentOptions(MatRepo.MatGroupRec? current)
        {
            if (CmbParent == null) return;
            var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (current is not null && !string.IsNullOrWhiteSpace(current.Code))
            {
                excluded.Add(current.Code.Trim());
                var grew = true;
                while (grew)
                {
                    grew = false;
                    foreach (var item in _classes)
                        if (!string.IsNullOrWhiteSpace(item.ParentCode)
                            && excluded.Contains(item.ParentCode.Trim())
                            && excluded.Add(item.Code.Trim()))
                            grew = true;
                }
            }
            var options = new List<ParentOption>
            {
                new(null, L("NoParent", "(no parent)"))
            };
            options.AddRange(_classes
                .Where(item => !excluded.Contains(item.Code.Trim()))
                .Select(item => new ParentOption(
                    item.Code.Trim(),
                    $"{item.Code.Trim()} - {item.Name}")));
            CmbParent.ItemsSource = options;
            var wanted = _isNew ? _newParentCode : current?.ParentCode;
            CmbParent.SelectedItem = options.FirstOrDefault(option =>
                    string.Equals(option.Code, wanted?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? options[0];
        }

        private string? GetSelectedParentCode()
        {
            if (CmbParent?.SelectedItem is ParentOption option)
                return string.IsNullOrWhiteSpace(option.Code) ? null : option.Code.Trim();
            var value = _isNew ? _newParentCode : _current?.ParentCode;
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Returns the value stored in the class record's warehouse
        /// reference field: the stable numeric warehouse code.
        /// (Storing the display name broke the reference on rename and
        /// silently reassigned the class to the default warehouse.)
        /// SelectWarehouse still matches legacy name values on load.
        /// </summary>
        private string? GetSelectedWarehouseValue()
        {
            if (CmbWarehouse?.SelectedItem is not MatRepo.WarehouseRec w)
                return null;

            return w.Code.ToString(CultureInfo.InvariantCulture);
        }

        // ================================================================
        //  Edit state
        // ================================================================
        private void SetFieldsEnabled(bool enabled)
        {
            try
            {
                if (TxtCardNo != null) TxtCardNo.IsEnabled = true;
                if (TxtCode != null) TxtCode.IsEnabled = enabled && _repoAvailable;
                if (TxtName != null) TxtName.IsEnabled = enabled && _repoAvailable;
                if (TxtNameEn != null) TxtNameEn.IsEnabled = enabled && _repoAvailable;
                if (CmbWarehouse != null) CmbWarehouse.IsEnabled = enabled && _repoAvailable;
                if (CmbParent != null) CmbParent.IsEnabled = enabled && _repoAvailable;
                if (TxtSpecs != null) TxtSpecs.IsEnabled = enabled && _repoAvailable;
                    if (BtnClearImage != null) BtnClearImage.IsEnabled = enabled && _repoAvailable;
            }
            catch (Exception exL563)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL563, "ClsWin.xaml.SetFieldsEnabled");
            }
        }

        private void SelectTreeNode(long id)
        {
            if (TreeClasses == null) return;
            _suppressTreeSelect = true;
            try
            {
                var node = FindTreeNode(TreeClasses.Items, id);
                if (node != null)
                {
                    node.IsSelected = true;
                    node.BringIntoView();
                }
            }
            finally
            {
                _suppressTreeSelect = false;
            }
        }

        private void ClearTreeSelection()
        {
            if (TreeClasses == null) return;
            _suppressTreeSelect = true;
            try
            {
                if (TreeClasses.SelectedItem is TreeViewItem selected)
                    selected.IsSelected = false;
            }
            catch (Exception exL594)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL594, "ClsWin.xaml.ClearTreeSelection");
            }
            finally
            {
                _suppressTreeSelect = false;
            }
        }

        private static TreeViewItem? FindTreeNode(ItemCollection items, long id)
        {
            foreach (var obj in items)
            {
                if (obj is not TreeViewItem node) continue;
                if (node.Tag is MatRepo.MatGroupRec rec && rec.Id == id)
                    return node;
                var found = FindTreeNode(node.Items, id);
                if (found != null) return found;
            }
            return null;
        }

        // ================================================================
        //  Image
        // ================================================================
        private void PickImage_Click(object sender, MouseButtonEventArgs e)
        {
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = L("PickImageTitle", "Choose Item Image"),
                    Filter = L("ImageFilter", "Images|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.webp|All files|*.*"),
                    CheckFileExists = true
                };
                if (dlg.ShowDialog(this) != true) return;

                if (new System.IO.FileInfo(dlg.FileName).Length > 5 * 1024 * 1024)
                {
                    ShowToast(false, L("ImageTooLarge", "The image is larger than 5 MB."), ErrImageFailed);
                    return;
                }
                var bytes = System.IO.File.ReadAllBytes(dlg.FileName);
                LoadImageBytes(bytes);
                _pendingImageData = bytes;
                _pendingImageMime = MimeOf(dlg.FileName);
                _pendingImagePath = dlg.FileName;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.PickImage_Click");
                ShowToast(false, L("ImageFailed", "Could not load the image."), ErrImageFailed, ex.Message);
            }
        }

        private void ClearImage_Click(object sender, RoutedEventArgs e)
        {
            _pendingImagePath = null;
            _pendingImageData = null;
            _pendingImageMime = null;
            ClearImagePreview();
        }

        private byte[]? AbsorbLegacyImage()
        {
            if (_pendingImageData is null && _pendingImagePath is { Length: > 0 } legacy &&
                System.IO.File.Exists(legacy) &&
                new System.IO.FileInfo(legacy).Length <= 5 * 1024 * 1024)
            {
                _pendingImageData = System.IO.File.ReadAllBytes(legacy);
                _pendingImageMime = MimeOf(legacy);
            }
            return _pendingImageData;
        }

        private static string MimeOf(string path) =>
            System.IO.Path.GetExtension(path).ToLowerInvariant() switch
            {
                ".png" => "image/png",
                ".jpg" or ".jpeg" => "image/jpeg",
                ".bmp" => "image/bmp",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                _ => "application/octet-stream"
            };

        private void LoadImageBytes(byte[] bytes)
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.StreamSource = new System.IO.MemoryStream(bytes);
            bmp.DecodePixelWidth = 320;
            bmp.EndInit();
            bmp.Freeze();
            ImgPreview.Source = bmp;
        }

        private void LoadImagePreview(string? path)
        {
            try
            {
                if (ImgPreview == null) return;
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                {
                    ImgPreview.Source = null;
                    return;
                }

                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.DecodePixelWidth = 160;
                bmp.EndInit();
                bmp.Freeze();
                ImgPreview.Source = bmp;
            }
            catch (Exception exL664)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL664, "ClsWin.xaml.LoadImagePreview");
                if (ImgPreview != null) ImgPreview.Source = null;
            }
        }

        private void ClearImagePreview()
        {
            try { if (ImgPreview != null) ImgPreview.Source = null; } catch (Exception exL672) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL672, "ClsWin.xaml.ClearImagePreview"); }
        }

        // ================================================================
        //  Validation
        // ================================================================
        private bool ValidateInput()
        {
            if (string.IsNullOrWhiteSpace(TxtCode?.Text))
            {
                ShowToast(false, L("CodeRequired", "Item code is required."), ErrSaveFailed);
                try { TxtCode?.Focus(); } catch (Exception exL683) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL683, "ClsWin.xaml.ValidateInput"); }
                return false;
            }

            if (string.IsNullOrWhiteSpace(TxtName?.Text))
            {
                ShowToast(false, L("NameRequired", "Item name is required."), ErrSaveFailed);
                try { TxtName?.Focus(); } catch (Exception exL690) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL690, "ClsWin.xaml.ValidateInput"); }
                return false;
            }

            var code = (TxtCode?.Text ?? string.Empty).Trim();
            if (IsCodeDuplicate(code, _isNew ? null : _current?.Id))
            {
                ShowToast(false, L("CodeDuplicate", "Item code already exists."), ErrSaveFailed);
                try { TxtCode?.Focus(); } catch (Exception exL698) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL698, "ClsWin.xaml.ValidateInput"); }
                return false;
            }

            return true;
        }

        private bool IsCodeDuplicate(string code, long? excludeId)
        {
            try
            {
                return _classes.Any(x =>
                    string.Equals(x.Code?.Trim(), code, StringComparison.OrdinalIgnoreCase) &&
                    (!excludeId.HasValue || x.Id != excludeId.Value));
            }
            catch (Exception exL713)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL713, "ClsWin.xaml.IsCodeDuplicate");
                return false;
            }
        }

        // ================================================================
        //  Save / Delete
        // ================================================================
        private void SaveCurrent(bool prepareNewAfter)
        {
            if (_isBusy) return;
            if (!_repoAvailable)
            {
                ShowToast(false, L("RepoUnavailable", "Repository is currently unavailable."), ErrRepoUnavailable);
                return;
            }
            if (!ValidateInput()) return;

            _isBusy = true;
            try
            {
                if (_isNew || _current == null)
                {
                    var record = new MatRepo.MatGroupRec
                    {
                        Kind = "class",
                        Code = (TxtCode?.Text ?? string.Empty).Trim(),
                        Name = (TxtName?.Text ?? string.Empty).Trim(),
                        NameEn = (TxtNameEn?.Text ?? string.Empty).Trim(),
                        Warehouse = GetSelectedWarehouseValue(),
                        GeneralSpecs = (TxtSpecs?.Text ?? string.Empty).Trim(),
                        ImagePath = _pendingImagePath,
                        ImageData = AbsorbLegacyImage(),
                        ImageMime = _pendingImageMime,
                        ParentCode = GetSelectedParentCode(),
                        Status = "Active",
                        IsDeleted = false
                    };

                    var saved = MatRepo.SaveGroup(record, true);
                    if (saved == null)
                        throw new InvalidOperationException(L("CreateFailed", "Could not create the item."));

                    LoadCards();
                    BuildTree(saved.Id);

                    if (prepareNewAfter)
                    {
                        PrepareNew();
                    }
                    else
                    {
                        var idx = _classes.FindIndex(x => x.Id == saved.Id);
                        if (idx >= 0) ShowCard(idx);
                        else PrepareNew();
                    }

                    ShowToast(true, L("Saved", "Item saved successfully."));
                }
                else
                {
                    _current.Code = (TxtCode?.Text ?? string.Empty).Trim();
                    _current.Name = (TxtName?.Text ?? string.Empty).Trim();
                    _current.NameEn = (TxtNameEn?.Text ?? string.Empty).Trim();
                    _current.Warehouse = GetSelectedWarehouseValue();
                    _current.GeneralSpecs = (TxtSpecs?.Text ?? string.Empty).Trim();
                    _current.ImagePath = _pendingImagePath;
                    _current.ImageData = AbsorbLegacyImage();
                    _current.ImageMime = _pendingImageMime;
                    _current.ParentCode = GetSelectedParentCode();

                    MatRepo.SaveGroup(_current, false);

                    var id = _current.Id;
                    LoadCards();
                    BuildTree(id);

                    var idx = _classes.FindIndex(x => x.Id == id);
                    if (idx >= 0) ShowCard(idx);

                    ShowToast(true, L("Updated", "Item updated successfully."));
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.SaveCurrent");
                ShowToast(false, L("NotSaved", "Item was not saved."), ErrSaveFailed, ex.Message);
            }
            finally
            {
                _isBusy = false;
                RefreshStatusBar();
            }
        }

        private void NavFirst_Click(object sender, RoutedEventArgs e) => NavigateRecords(int.MinValue);
        private void NavPrevTen_Click(object sender, RoutedEventArgs e) => NavigateRecords(-10);
        private void NavPrev_Click(object sender, RoutedEventArgs e) => NavigateRecords(-1);
        private void NavNext_Click(object sender, RoutedEventArgs e) => NavigateRecords(1);
        private void NavNextTen_Click(object sender, RoutedEventArgs e) => NavigateRecords(10);
        private void NavLast_Click(object sender, RoutedEventArgs e) => NavigateRecords(int.MaxValue);

        private void NavigateRecords(int offset)
        {
            if (_isBusy || _classes.Count == 0) return;
            var currentIndex = _isNew || _current is null
                ? _classes.Count
                : _classes.FindIndex(x => x.Id == _current.Id);
            if (currentIndex < 0) currentIndex = _classes.Count;
            var target = ResolveSerialNavigationTarget(currentIndex, _classes.Count, offset);
            if (!_isNew && target == currentIndex) return;
            if (!ConfirmDiscardEdits())
            {
                SafeSet(TxtCardNo, CurrentSerialNumber());
                return;
            }
            ShowCard(target);
        }

        private void UpdateNavigationState()
        {
            var index = _isNew || _current is null
                ? _classes.Count
                : _classes.FindIndex(x => x.Id == _current.Id);
            if (index < 0) index = _classes.Count;
            var hasRecords = _classes.Count > 0;
            var canPrevious = hasRecords && index > 0;
            var canNext = hasRecords && index < _classes.Count - 1;
            BtnNavFirst.IsEnabled = hasRecords && (_isNew || index > 0);
            BtnNavPrevTen.IsEnabled = canPrevious;
            BtnNavPrev.IsEnabled = canPrevious;
            BtnNavNext.IsEnabled = canNext;
            BtnNavNextTen.IsEnabled = canNext;
            BtnNavLast.IsEnabled = hasRecords && (_isNew || index < _classes.Count - 1);
        }

        private void New_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || !ConfirmDiscardEdits()) return;
            PrepareNew();
        }

        private void Edit_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || _isNew || _current == null || !_repoAvailable) return;
            _isEditing = true;
            SetFieldsEnabled(true);
            SafeEnable(BtnSave, true);
            _editSnapshot = CaptureEditState();
            try { TxtCode?.Focus(); } catch (Exception exL815) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL815, "ClsWin.xaml.Edit_Click"); }
        }

        private void Save_Click(object sender, RoutedEventArgs e)
        {
            if (!_isNew && !_isEditing) return;
            SaveCurrent(prepareNewAfter: false);
        }

        private void Delete_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy) return;
            if (_isNew || _current == null)
            {
                ShowToast(false, L("SelectRecordFirst", "Select a saved record first."), ErrRepoUnavailable);
                return;
            }
            if (!_repoAvailable)
            {
                ShowToast(false, L("RepoUnavailable", "Repository is currently unavailable."), ErrRepoUnavailable);
                return;
            }

            
            if (!DlgSvc.ConfirmDestructive(this, Lf("DeleteConfirm", "Delete item {0} - {1}?", _current.Code, _current.Name), L("DeleteConfirmTitle", "Confirm Delete"))) return;

            _isBusy = true;
            try
            {
                MatRepo.SoftDeleteGroup(_current.Id);
                LoadCards();
                BuildTree();

                if (_classes.Count == 0)
                    PrepareNew();
                else
                    ShowCard(0);

                ShowToast(true, L("Deleted", "Item deleted."));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.Delete_Click");
                ShowToast(false, L("NotDeleted", "Item was not deleted."), ErrDeleteFailed, ex.Message);
            }
            finally
            {
                _isBusy = false;
                RefreshStatusBar();
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void Refresh_Click(object sender, RoutedEventArgs e)
        {
            if (_isBusy || !ConfirmDiscardEdits()) return;
            try
            {
                LoadWarehouses();
                ReloadAll();
                ShowToast(true, L("Refreshed", "Refreshed."));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.Refresh_Click");
                ShowToast(false, L("RefreshFailed", "Refresh failed."), ErrLoadFailed, ex.Message);
            }
        }

        // ================================================================
        //  Search
        // ================================================================
        private void TxtSearch_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                RunSearch();
            }
        }

        private void RunSearch()
        {
            if (_isLoading || _isBusy) return;

            var term = (TxtSearch?.Text ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(term))
            {
                ShowToast(false, L("SearchEmpty", "Enter search text (code or name)."), ErrSearchFailed);
                return;
            }

            try
            {
                var idx = _classes.FindIndex(x =>
                    (x.Code != null && x.Code.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (x.Name != null && x.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (x.NameEn != null && x.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase)));

                if (idx >= 0 && ConfirmDiscardEdits())
                {
                    ShowCard(idx);
                    ShowToast(true, Lf("SearchFound", "Found: {0}", _classes[idx].Code));
                }
                else
                {
                    ShowToast(false, L("SearchNotFound", "No results found."), ErrSearchFailed);
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "ClsWin.xaml.RunSearch");
                ShowToast(false, L("SearchFailed", "Search failed."), ErrSearchFailed, ex.Message);
            }
        }

        // ================================================================
        //  Toast notifications
        // ================================================================
        /// <summary>
        /// Floating toast. Success = green; failure = red with error catalog code.
        /// </summary>
        private void ShowToast(bool success, string message, string? errorCode = null, string? detail = null)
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
                    FlowDirection = this.FlowDirection,
                    FontFamily = ShouTech.App.Services.VisuId.ResolveFontFamily("ApplicationFontFamily", "Segoe UI"),
                    FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(12)
                };

                var border = new Border
                {
                    CornerRadius = new CornerRadius(6),
                    Padding = new Thickness(14, 10, 14, 10),
                    Background = success
                        ? ShouTech.App.Services.VisuId.ResolveBrushResource("SuccessBrush", "#198754")
                        : ShouTech.App.Services.VisuId.ResolveBrushResource("ErrorBrush", "#C0392B"),
                    BorderBrush = success
                        ? ShouTech.App.Services.VisuId.ResolveBrushResource("SuccessDarkBrush", "#146C43")
                        : ShouTech.App.Services.VisuId.ResolveBrushResource("ErrorDarkBrush", "#922B21"),
                    BorderThickness = new Thickness(1),
                    Effect = new System.Windows.Media.Effects.DropShadowEffect
                    {
                        BlurRadius = 12,
                        ShadowDepth = 2,
                        Opacity = 0.35,
                        Color = Colors.Black
                    }
                };

                var panel = new StackPanel { Orientation = Orientation.Vertical };

                panel.Children.Add(new TextBlock
                {
                    Text = (success ? "\u2713  " : "\u2715  ") + message,
                    Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnDarkBrush", "#FFFFFF"),
                    FontWeight = FontWeights.SemiBold,
                    FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(13),
                    TextWrapping = TextWrapping.Wrap,
                    MaxWidth = 360
                });

                if (!success && !string.IsNullOrWhiteSpace(errorCode))
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = Lf("ErrorCode", "Error code: {0}", errorCode),
                        Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextOnErrorBrush", "#FFD0D0"),
                        FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(11),
                        Margin = new Thickness(0, 4, 0, 0)
                    });
                }

                if (!string.IsNullOrWhiteSpace(detail))
                {
                    panel.Children.Add(new TextBlock
                    {
                        Text = detail.Length > 180
                            ? string.Concat(detail.AsSpan(0, 180), "...")
                            : detail,
                        Foreground = ShouTech.App.Services.VisuId.ResolveBrushResource("TextMutedOnDarkBrush", "#F0F0F0"),
                        FontSize = ShouTech.App.Services.VisuId.ResolveFontSize(10),
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 360,
                        Margin = new Thickness(0, 3, 0, 0),
                        Opacity = 0.9
                    });
                }

                border.Child = panel;
                toast.Content = border;

                toast.Loaded += (_, __) =>
                {
                    try
                    {
                        if (IsVisible)
                        {
                            toast.Left = Left + ActualWidth - toast.ActualWidth - 16;
                            toast.Top = Top + ActualHeight - toast.ActualHeight - 48;
                        }
                        else
                        {
                            toast.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                        }
                    }
                    catch (Exception exL1032)
                    {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1032, "ClsWin.xaml.ShowToast");
                    }
                };

                toast.Show();

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(success ? 2.4 : 4.0) };
                timer.Tick += (_, __) =>
                {
                    timer.Stop();
                    try { toast.Close(); } catch (Exception exL1041) {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1041, "ClsWin.xaml.ShowToast"); }
                };
                timer.Start();
            }
            catch (Exception exL1045)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1045, "ClsWin.xaml.ShowToast");
                try
                {
                    var text = message;
                    if (!success && !string.IsNullOrWhiteSpace(errorCode))
                        text += "\n" + Lf("ErrorCode", "Error code: {0}", errorCode);
                    if (!string.IsNullOrWhiteSpace(detail))
                        text += "\n" + detail;
                    MessageBox.Show(this, text, L("Title", "Class Card"),
                        MessageBoxButton.OK,
                        success ? MessageBoxImage.Information : MessageBoxImage.Error);
                }
                catch (Exception exL1058)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1058, "ClsWin.xaml.ShowToast");
                }
            }
        }

        // ================================================================
        //  Small helpers
        // ================================================================
        private static string FormatNumber(long value) =>
            value.ToString(CultureInfo.InvariantCulture);

        private static void SafeSet(TextBox? box, string? text)
        {
            if (box == null) return;
            try { box.Text = text ?? ""; } catch (Exception exL1071) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1071, "ClsWin.xaml.SafeSet"); }
        }

        private static void SafeSet(TextBlock? block, string? text)
        {
            if (block == null) return;
            try { block.Text = text ?? ""; } catch (Exception exL1077) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1077, "ClsWin.xaml.SafeSet"); }
        }

        private static void SafeEnable(UIElement? el, bool enabled)
        {
            if (el == null) return;
            try { el.IsEnabled = enabled; } catch (Exception exL1083) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1083, "ClsWin.xaml.SafeEnable"); }
        }
    }
}