using System;
using System.Collections.Generic;
using System.ComponentModel;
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
    /// Category card window. Persists to the current company database
    /// (AppState.CurrentCompanyCode). Status bar shows user and database name.
    /// User-visible strings come from Resources/Lang via Loc (CatWin.* keys).
    /// Notifications use a Windows-style toast with error catalog codes.
    ///
    /// Alignment of fields, labels, buttons, and tree items follows the
    /// window language automatically through the central visual identity
    /// styles (DataTriggers bound to Window.FlowDirection). No content-based
    /// direction switching is performed in this file.
    /// </summary>
    public sealed class MaterialLookupOption
    {
        public long Id { get; init; }
        public string Name { get; init; } = string.Empty;
        public string Code { get; init; } = string.Empty;
    }

    public sealed class MaterialGroupRow : INotifyPropertyChanged
    {
        private long? _materialId;
        private string _materialName = string.Empty;
        private string _code = string.Empty;
        private string _category = string.Empty;
        private string _groupCode = string.Empty;

        public event PropertyChangedEventHandler? PropertyChanged;

        public long? MaterialId
        {
            get => _materialId;
            set
            {
                if (_materialId == value) return;
                _materialId = value;
                OnPropertyChanged(nameof(MaterialId));
                OnPropertyChanged(nameof(IsEntry));
            }
        }

        public string MaterialName
        {
            get => _materialName;
            set { if (_materialName == value) return; _materialName = value ?? string.Empty; OnPropertyChanged(nameof(MaterialName)); }
        }

        public string Code
        {
            get => _code;
            set { if (_code == value) return; _code = value ?? string.Empty; OnPropertyChanged(nameof(Code)); }
        }

        public string Category
        {
            get => _category;
            set { if (_category == value) return; _category = value ?? string.Empty; OnPropertyChanged(nameof(Category)); }
        }

        public string GroupCode
        {
            get => _groupCode;
            set { if (_groupCode == value) return; _groupCode = value ?? string.Empty; OnPropertyChanged(nameof(GroupCode)); }
        }

        public bool IsEntry => !MaterialId.HasValue;

        private void OnPropertyChanged(string propertyName)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    public partial class CatWin : BaseWin
    {
        // Error catalog codes (CAT-xxx)
        private const string ErrSaveFailed      = "CAT-001";
        private const string ErrDeleteFailed    = "CAT-002";
        private const string ErrLoadFailed      = "CAT-003";
        private const string ErrSearchFailed    = "CAT-004";
        private const string ErrImageFailed     = "CAT-005";
        private const string ErrRepoUnavailable = "CAT-006";

        private readonly List<MatRepo.MatGroupRec> _items = new();
        private readonly List<MatRepo.CatMatRec> _materials = new();
        private readonly System.Collections.ObjectModel.ObservableCollection<MaterialGroupRow> _materialRows = new();
        private readonly List<MaterialLookupOption> _materialSuggestions = new();
        private Dictionary<string, List<MatRepo.CatMatRec>> _materialsByCategory =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly List<MatRepo.WarehouseRec> _warehouses = new();
        private MatRepo.MatGroupRec? _current;
        private string? _pendingImagePath;
        private bool _isNew;
        private bool _isEditing;
        private bool _isLoading;
        private bool _isBusy;
        private bool _repoAvailable = true;
        private bool _suppressTreeSelect;
        private string _editSnapshot = string.Empty;
        private string _nextCardNoPreview = string.Empty;
        private bool _loaded;
        private long? _pendingOpenCategoryId;
        private bool _pendingOpenEdit;
        private string? _pendingNewParentCode;
        private string? _newParentCode;

        /// <summary>Localized string under CatWin.* with English fallback.</summary>
        public IReadOnlyList<MaterialLookupOption> MaterialSuggestions => _materialSuggestions;

        private static string L(string key, string fallback)
            => Loc.Get("CatWin." + key, fallback);

        private static string Lf(string key, string fallback, params object[] args)
        {
            var fmt = L(key, fallback);
            try { return string.Format(CultureInfo.CurrentCulture, fmt, args); }
            catch (Exception exL59) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL59, "CatWin.xaml.Lf"); return fmt; }
        }

        public CatWin()
        {
            try
            {
                InitializeComponent();
                VisuId.ApplyWindow(this);
                AttachSerialSearch(
                    TxtCardNo,
                    typed => Task.FromResult(FetchTypedCategoryNumber(typed)),
                    CurrentSerialNumber);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.CatWin");
                MessageBox.Show(
                    L("InitFailed", "Could not initialize the category card window.") + "\n\n" + ex.Message,
                    L("Title", "Category Card"),
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            Loaded += OnLoaded;
        }

        /// <summary>Opens one saved category in this separate category
        /// card. Normal opening remains New (blank, last number + 1);
        /// the materials directory uses this explicit path.</summary>
        public bool OpenCategory(long categoryId, bool beginEdit = false)
        {
            if (!_loaded)
            {
                _pendingOpenCategoryId = categoryId;
                _pendingOpenEdit = beginEdit;
                return true;
            }
            if (!ConfirmDiscardEdits())
                return false;
            LoadCards();
            BuildTree(categoryId);
            var index = _items.FindIndex(x => x.Id == categoryId);
            if (index < 0)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                    new InvalidOperationException($"No category record carries id {categoryId}."),
                    "CatWin.OpenCategory");
                ShowToast(false, T("RecordNavigation.NotFound"), ErrSearchFailed);
                return false;
            }
            ShowCard(index);
            if (beginEdit)
                Edit_Click(this, new RoutedEventArgs());
            return _current?.Id == categoryId;
        }

        /// <summary>Starts a blank new category under the directory's
        /// selected parent. The card design is unchanged; the parent
        /// is carried as data and saved with the new category.</summary>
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
            _editSnapshot = CaptureEditState();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoaded;

            UiLoczr.ApplyToWindow(this);
            ApplyContentDirection();
            RefreshStatusBar();

            try
            {
                LoadWarehouses();
                ReloadAll();
                _loaded = true;
                if (_pendingOpenCategoryId.HasValue)
                {
                    var pendingId = _pendingOpenCategoryId.Value;
                    var beginEdit = _pendingOpenEdit;
                    _pendingOpenCategoryId = null;
                    _pendingOpenEdit = false;
                    OpenCategory(pendingId, beginEdit);
                }
                else if (!string.IsNullOrWhiteSpace(_pendingNewParentCode))
                {
                    _newParentCode = _pendingNewParentCode;
                    _pendingNewParentCode = null;
                    _editSnapshot = CaptureEditState();
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.OnLoaded");
                ShowToast(false, L("LoadFailed", "Could not load category cards."), ErrLoadFailed, ex.Message);
                PrepareNew();
            }
        }

        protected override void ApplyLocalizedText()
        {
            // Captions are localized by UiLoczr.ApplyToWindow using the
            // loc:LocProps.Key / ToolTipKey attributes on the XAML elements.
            // Nothing additional is required here.
        }

        protected override void OnLanguageChanged()
        {
            base.OnLanguageChanged();
            ApplyContentDirection();
            RefreshStatusBar();
        }

        private void ApplyContentDirection()
        {
            var isRtl = FlowDirection == FlowDirection.RightToLeft;
            Grid.SetColumn(DirectoryPanel, isRtl ? 0 : 2);
            Grid.SetColumn(CardPanel, isRtl ? 2 : 0);
            DirectoryColumn.Width = new GridLength(isRtl ? 3 : 7, GridUnitType.Star);
            CardColumn.Width = new GridLength(isRtl ? 7 : 3, GridUnitType.Star);
            DirectoryPanel.BorderThickness = isRtl
                ? new Thickness(0, 1, 1, 1)
                : new Thickness(1, 1, 0, 1);
        }

        private static void SetDirectoryExpanded(ItemsControl parent, bool expanded)
        {
            foreach (var value in parent.Items)
            {
                if (value is not TreeViewItem node)
                    continue;
                node.IsExpanded = expanded;
                SetDirectoryExpanded(node, expanded);
            }
        }

        private static void ExpandAncestors(TreeViewItem? node)
        {
            for (var current = node; current != null; current = FindParentTreeNode(current))
                current.IsExpanded = true;
            node?.BringIntoView();
        }

        private static TreeViewItem? FindParentTreeNode(DependencyObject child)
        {
            var parent = VisualTreeHelper.GetParent(child);
            while (parent != null && parent is not TreeViewItem)
                parent = VisualTreeHelper.GetParent(parent);
            return parent as TreeViewItem;
        }

        private void ExpandTree_Click(object sender, RoutedEventArgs e)
            => SetDirectoryExpanded(TreeGroups, true);

        private void CollapseTree_Click(object sender, RoutedEventArgs e)
            => SetDirectoryExpanded(TreeGroups, false);

        private void RemoveMember_Click(object sender, RoutedEventArgs e)
        {
            if (_current is null || sender is not FrameworkElement element ||
                element.DataContext is not MaterialGroupRow row || !row.MaterialId.HasValue)
                return;

            try
            {
                _materialRows.Remove(row);
                MatGroupRepo.SaveMembers(_current.Id,
                    _materialRows.Where(item => item.MaterialId.HasValue)
                        .Select(item => item.MaterialId!.Value));
                if (_materialRows.All(item => item.MaterialId.HasValue))
                    _materialRows.Add(new MaterialGroupRow());
                TxtMaterialsCount.Text = _materialRows.Count(item => item.MaterialId.HasValue)
                    .ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.RemoveMember_Click");
                ShowToast(false, L("MemberRemoveFailed", "Could not remove this material from the group."),
                    ErrSaveFailed, ex.Message);
                RefreshMaterialsGrid();
            }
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
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL137, "CatWin.xaml.RefreshStatusBar");
                        db = "-";
                    }
                }

                SafeSet(TxtStatus, Lf("StatusUserDb", "User: {0}  |  Database: {1}", user, db));
            }
            catch (Exception exL145)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL145, "CatWin.xaml.RefreshStatusBar");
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
                // serial = last card number + 1. Existing categories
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
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL220, "CatWin.xaml.LoadWarehouses");
                // Loading failed - leave the list empty. The category card can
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
            _items.Clear();
            _repoAvailable = true;
            try
            {
                var records = MatRepo.LoadGroups();
                if (records == null) return;

                foreach (var item in records
                             .Where(x => x != null && !x.IsDeleted)
                             .OrderBy(x => x.Code, TreeHierarchy.CodeComparer)
                             .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                             .ThenBy(x => x.CardNo))
                {
                    _items.Add(item);
                }
            }
            catch (Exception exL264)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL264, "CatWin.xaml.LoadCards");
                _repoAvailable = false;
                _items.Clear();
            }

            // Materials added to a category on the material card
            // appear in this tree under their category.
            _materials.Clear();
            try
            {
                _materials.AddRange(MatRepo.LoadCategoryMaterials()
                    .OrderBy(m => m.Code, TreeHierarchy.CodeComparer)
                    .ThenBy(m => m.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(m => m.Id));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.LoadCategoryMaterials");
            }

            _materialSuggestions.Clear();
            _materialSuggestions.AddRange(_materials.Select(m => new MaterialLookupOption
            {
                Id = m.Id,
                Name = m.Name,
                Code = m.Code
            }));

            _materialsByCategory = new Dictionary<string, List<MatRepo.CatMatRec>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var material in _materials)
            {
                var parent = ResolveMaterialCategory(material);
                if (parent == null)
                    continue;
                if (!_materialsByCategory.TryGetValue(parent, out var list))
                    _materialsByCategory[parent] = list = new List<MatRepo.CatMatRec>();
                list.Add(material);
            }
        }

        private void BuildTree(long? selectId = null)
        {
            if (TreeGroups == null) return;

            _suppressTreeSelect = true;
            try
            {
                TreeGroups.Items.Clear();

                var byCode = _items
                    .Where(x => !string.IsNullOrWhiteSpace(x.Code))
                    .GroupBy(x => x.Code.Trim(), StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

                var roots = _items
                    .Where(x => string.IsNullOrWhiteSpace(x.ParentCode) ||
                                !byCode.ContainsKey(x.ParentCode.Trim()))
                    .OrderBy(x => x.Code, TreeHierarchy.CodeComparer)
                    .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ThenBy(x => x.CardNo)
                    .ToList();

                TreeViewItem? toSelect = null;

                foreach (var root in roots)
                {
                    var node = CreateTreeNode(root);
                    TreeGroups.Items.Add(node);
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
            // category. First child of the header stack, so in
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
            if (string.IsNullOrWhiteSpace(parentCode)) return;

            // Sub-categories first, ascending; then the materials
            // of this category, ascending. Each material sits under
            // exactly one category: the category chosen on its
            // material card, with the group as legacy fallback.
            var children = _items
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

            foreach (var material in MaterialsOf(parentCode))
                parentNode.Items.Add(CreateMaterialNode(material));
        }

        private IEnumerable<MatRepo.CatMatRec> MaterialsOf(string categoryCode)
            => _materialsByCategory.TryGetValue(categoryCode.Trim(), out var list)
                ? list
                : Enumerable.Empty<MatRepo.CatMatRec>();

        private string? ResolveMaterialCategory(MatRepo.CatMatRec material)
        {
            // Category chosen on the material card wins; the group
            // field is only a fallback for older records. Values may
            // hold the category code or a legacy category name.
            foreach (var value in new[] { material.Category, material.GroupCode })
            {
                if (string.IsNullOrWhiteSpace(value))
                    continue;
                var needle = value.Trim();
                var match = _items.FirstOrDefault(x =>
                    string.Equals(x.Code?.Trim(), needle, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.Name?.Trim(), needle, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(x.NameEn?.Trim(), needle, StringComparison.OrdinalIgnoreCase));
                if (match != null)
                    return match.Code?.Trim();
            }
            return null;
        }

        private static TreeViewItem CreateMaterialNode(MatRepo.CatMatRec material)
        {
            var label = string.IsNullOrWhiteSpace(material.Code)
                ? material.Name
                : $"{material.Code.Trim()} - {material.Name}";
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
            return new TreeViewItem { Header = header, Tag = material };
        }

        private void TreeGroups_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            if (_suppressTreeSelect || _isLoading || _isBusy) return;
            if (e.NewValue is not TreeViewItem item) return;
            if (item.Tag is not MatRepo.MatGroupRec rec) return;

            var idx = _items.FindIndex(x => x.Id == rec.Id);
            if (idx >= 0 && ConfirmDiscardEdits())
                ShowCard(idx);
            else if (_current is not null)
            {
                SelectTreeNode(_current.Id);
                RefreshMaterialsGrid();
            }
            else
            {
                ClearTreeSelection();
                RefreshMaterialsGrid();
            }
        }

        // ================================================================
        //  Card rendering
        // ================================================================
        private void RefreshMaterialsGrid()
        {
            _materialRows.Clear();
            if (_current is not null)
            {
                var memberIds = MatGroupRepo.LoadMemberIds(_current.Id);
                foreach (var material in _materials.Where(m => memberIds.Contains(m.Id)))
                {
                    _materialRows.Add(new MaterialGroupRow
                    {
                        MaterialId = material.Id,
                        MaterialName = material.Name,
                        Code = material.Code,
                        Category = material.Category ?? string.Empty,
                        GroupCode = material.GroupCode ?? string.Empty
                    });
                }
                _materialRows.Add(new MaterialGroupRow());
            }
            IcMaterials.ItemsSource = _materialRows;
            TxtMaterialsCount.Text = _materialRows.Count(r => r.MaterialId.HasValue)
                .ToString(CultureInfo.InvariantCulture);
        }

        private void MaterialPicker_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (sender is ComboBox picker && picker.IsEditable)
                picker.IsDropDownOpen = true;
        }

        private void BtnOffers_Click(object sender, RoutedEventArgs e)
        {
            if (_current is null || _isNew || _current.Id <= 0)
            {
                ShowToast(false,
                    L("SaveGroupBeforeOffers", "Save the material group before defining its promotions."),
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
                window.ShowDialog();
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.BtnOffers_Click");
                ShowToast(false, L("PromotionsOpenFailed", "Could not open group promotions."), ErrSaveFailed, ex.Message);
            }
        }

        private void MaterialPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_isLoading || _isBusy || _current is null || sender is not ComboBox picker ||
                picker.SelectedValue is not long materialId || materialId <= 0 ||
                picker.DataContext is not MaterialGroupRow row)
                return;

            try
            {
                var selected = _materials.FirstOrDefault(m => m.Id == materialId);
                if (selected is null)
                    return;

                if (_materialRows.Any(r => r.MaterialId == materialId && !ReferenceEquals(r, row)))
                {
                    ShowToast(false, L("MaterialAlreadyLinked", "This material is already linked to the selected group."), ErrSaveFailed);
                    row.MaterialId = null;
                    picker.SelectedValue = null;
                    return;
                }

                row.MaterialName = selected.Name;
                row.Code = selected.Code;
                row.Category = selected.Category ?? string.Empty;
                row.GroupCode = selected.GroupCode ?? string.Empty;
                var ids = _materialRows.Where(r => r.MaterialId.HasValue).Select(r => r.MaterialId!.Value).Append(materialId);
                MatGroupRepo.SaveMembers(_current.Id, ids);
                if (_materialRows.All(r => r.MaterialId.HasValue))
                    _materialRows.Add(new MaterialGroupRow());
                TxtMaterialsCount.Text = _materialRows.Count(r => r.MaterialId.HasValue).ToString(CultureInfo.InvariantCulture);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.MaterialPicker_SelectionChanged");
                ShowToast(false, L("MaterialLinkFailed", "Could not link the material to this group."), ErrSaveFailed, ex.Message);
                RefreshMaterialsGrid();
            }
        }

        private void ShowCard(int index)
        {
            if (_items.Count == 0)
            {
                PrepareNew();
                return;
            }

            index = Math.Clamp(index, 0, _items.Count - 1);
            _current = _items[index];
            _isNew = false;
            _isEditing = false;
            _pendingImagePath = _current.ImagePath;

            SafeSet(TxtCardNo, FormatNumber(_current.CardNo));
            SafeSet(TxtCode, _current.Code);
            SafeSet(TxtName, _current.Name);
            SafeSet(TxtNameEn, _current.NameEn);
            SafeSet(TxtSpecs, _current.GeneralSpecs);
            SelectWarehouse(_current.Warehouse);
            LoadImagePreview(_current.ImagePath);
            SafeSet(TxtMode, L("ModeView", "View"));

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

            _nextCardNoPreview = GetNextCardNoPreviewText();
            SafeSet(TxtCardNo, _nextCardNoPreview);
            SafeSet(TxtCode, "");
            SafeSet(TxtName, "");
            SafeSet(TxtNameEn, "");
            SafeSet(TxtSpecs, "");
            SelectDefaultWarehouse();
            ClearImagePreview();
            SafeSet(TxtMode, L("ModeNew", "New"));

            SetFieldsEnabled(true);
            SafeEnable(BtnDelete, false);
            SafeEnable(BtnSave, _repoAvailable);

            ClearTreeSelection();
            RefreshStatusBar();
            UpdateNavigationState();
            _editSnapshot = CaptureEditState();
            try { TxtCode?.Focus(); } catch (Exception exL426) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL426, "CatWin.xaml.PrepareNew"); }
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
                GetSelectedParentCode() ?? string.Empty);

        private bool ConfirmDiscardEdits()
            => !(_isNew || _isEditing)
               || string.Equals(_editSnapshot, CaptureEditState(), StringComparison.Ordinal)
               || DlgSvc.ConfirmDestructive(
                   this, L("DiscardChanges", "Discard unsaved changes and navigate?"),
                   L("Title", "Category Card"));

        private bool FetchTypedCategoryNumber(string typed)
        {
            try
            {
                var currentId = _current?.Id;
                LoadCards();
                BuildTree(currentId);
                var index = -1;
                if (long.TryParse(typed, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out var number))
                    index = _items.FindIndex(x => x.CardNo == number);
                if (index < 0)
                    index = _items.FindIndex(x => string.Equals(
                        LangDirSv.WesternDigits(x.Code), typed,
                        StringComparison.OrdinalIgnoreCase));
                if (index < 0 && long.TryParse(typed, NumberStyles.Integer,
                        CultureInfo.InvariantCulture, out number))
                    index = _items.FindIndex(x => x.Id == number);
                if (index < 0)
                {
                    AppHost.Errors.Report(ErrorCodes.NavigationFailed,
                        new InvalidOperationException($"No category record carries number {typed}."),
                        "CatWin.FetchTypedCategoryNumber");
                    ShowToast(false, T("RecordNavigation.NotFound"), ErrSearchFailed);
                    return false;
                }
                if (!_isNew && _current?.Id == _items[index].Id)
                {
                    SafeSet(TxtCardNo, CurrentSerialNumber());
                    return true;
                }
                if (!ConfirmDiscardEdits())
                    return false;
                ShowCard(index);
                return _current?.Id == _items[index].Id;
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.NavigationFailed, ex, "CatWin.FetchTypedCategoryNumber");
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
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.GetNextCardNoPreviewText");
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
            var maxCode = _items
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

        // NOTE (merge of PR #18): the Parent Category picker (CmbParent) was
        // removed from CatWin.xaml, so there is no control to fill or read.
        // The stored parent is preserved on save (existing children are never
        // silently unparented); new categories are created as roots.
        private string? GetSelectedParentCode()
        {
            var value = _isNew ? _newParentCode : _current?.ParentCode;
            return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
        }

        /// <summary>
        /// Returns the value stored in the category record's warehouse
        /// reference field: the stable numeric warehouse code.
        /// (Storing the display name broke the reference on rename and
        /// silently reassigned the category to the default warehouse.)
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
                if (TxtSpecs != null) TxtSpecs.IsEnabled = enabled && _repoAvailable;
                if (BtnPickImage != null) BtnPickImage.IsEnabled = enabled && _repoAvailable;
                if (BtnClearImage != null) BtnClearImage.IsEnabled = enabled && _repoAvailable;
            }
            catch (Exception exL563)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL563, "CatWin.xaml.SetFieldsEnabled");
            }
        }

        private void SelectTreeNode(long id)
        {
            if (TreeGroups == null) return;
            _suppressTreeSelect = true;
            try
            {
                var node = FindTreeNode(TreeGroups.Items, id);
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
            if (TreeGroups == null) return;
            _suppressTreeSelect = true;
            try
            {
                if (TreeGroups.SelectedItem is TreeViewItem selected)
                    selected.IsSelected = false;
            }
            catch (Exception exL594)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL594, "CatWin.xaml.ClearTreeSelection");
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
        private void PickImage_Click(object sender, RoutedEventArgs e)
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

                _pendingImagePath = dlg.FileName;
                LoadImagePreview(_pendingImagePath);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.PickImage_Click");
                ShowToast(false, L("ImageFailed", "Could not load the image."), ErrImageFailed, ex.Message);
            }
        }

        private void ClearImage_Click(object sender, RoutedEventArgs e)
        {
            _pendingImagePath = null;
            ClearImagePreview();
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
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL664, "CatWin.xaml.LoadImagePreview");
                if (ImgPreview != null) ImgPreview.Source = null;
            }
        }

        private void ClearImagePreview()
        {
            try { if (ImgPreview != null) ImgPreview.Source = null; } catch (Exception exL672) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL672, "CatWin.xaml.ClearImagePreview"); }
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
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL683, "CatWin.xaml.ValidateInput"); }
                return false;
            }

            if (string.IsNullOrWhiteSpace(TxtName?.Text))
            {
                ShowToast(false, L("NameRequired", "Item name is required."), ErrSaveFailed);
                try { TxtName?.Focus(); } catch (Exception exL690) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL690, "CatWin.xaml.ValidateInput"); }
                return false;
            }

            var code = (TxtCode?.Text ?? string.Empty).Trim();
            if (IsCodeDuplicate(code, _isNew ? null : _current?.Id))
            {
                ShowToast(false, L("CodeDuplicate", "Item code already exists."), ErrSaveFailed);
                try { TxtCode?.Focus(); } catch (Exception exL698) {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL698, "CatWin.xaml.ValidateInput"); }
                return false;
            }

            return true;
        }

        private bool IsCodeDuplicate(string code, long? excludeId)
        {
            try
            {
                return _items.Any(x =>
                    string.Equals(x.Code?.Trim(), code, StringComparison.OrdinalIgnoreCase) &&
                    (!excludeId.HasValue || x.Id != excludeId.Value));
            }
            catch (Exception exL713)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL713, "CatWin.xaml.IsCodeDuplicate");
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
                        Code = (TxtCode?.Text ?? string.Empty).Trim(),
                        Name = (TxtName?.Text ?? string.Empty).Trim(),
                        NameEn = (TxtNameEn?.Text ?? string.Empty).Trim(),
                        Warehouse = GetSelectedWarehouseValue(),
                        GeneralSpecs = (TxtSpecs?.Text ?? string.Empty).Trim(),
                        ImagePath = _pendingImagePath,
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
                        var idx = _items.FindIndex(x => x.Id == saved.Id);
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
                    _current.ParentCode = GetSelectedParentCode();

                    MatRepo.SaveGroup(_current, false);

                    var id = _current.Id;
                    LoadCards();
                    BuildTree(id);

                    var idx = _items.FindIndex(x => x.Id == id);
                    if (idx >= 0) ShowCard(idx);

                    ShowToast(true, L("Updated", "Item updated successfully."));
                }
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.SaveCurrent");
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
            if (_isBusy || _items.Count == 0) return;
            var currentIndex = _isNew || _current is null
                ? _items.Count
                : _items.FindIndex(x => x.Id == _current.Id);
            if (currentIndex < 0) currentIndex = _items.Count;
            var target = ResolveSerialNavigationTarget(currentIndex, _items.Count, offset);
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
                ? _items.Count
                : _items.FindIndex(x => x.Id == _current.Id);
            if (index < 0) index = _items.Count;
            var hasRecords = _items.Count > 0;
            var canPrevious = hasRecords && index > 0;
            var canNext = hasRecords && index < _items.Count - 1;
            BtnNavFirst.IsEnabled = hasRecords && (_isNew || index > 0);
            BtnNavPrevTen.IsEnabled = canPrevious;
            BtnNavPrev.IsEnabled = canPrevious;
            BtnNavNext.IsEnabled = canNext;
            BtnNavNextTen.IsEnabled = canNext;
            BtnNavLast.IsEnabled = hasRecords && (_isNew || index < _items.Count - 1);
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
            SafeSet(TxtMode, L("ModeEdit", "Edit"));
            _editSnapshot = CaptureEditState();
            try { TxtCode?.Focus(); } catch (Exception exL815) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL815, "CatWin.xaml.Edit_Click"); }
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

                if (_items.Count == 0)
                    PrepareNew();
                else
                    ShowCard(0);

                ShowToast(true, L("Deleted", "Item deleted."));
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.Delete_Click");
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
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.Refresh_Click");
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
                var idx = _items.FindIndex(x =>
                    (x.Code != null && x.Code.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (x.Name != null && x.Name.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (x.NameEn != null && x.NameEn.Contains(term, StringComparison.OrdinalIgnoreCase)));

                if (idx >= 0 && ConfirmDiscardEdits())
                {
                    ShowCard(idx);
                    ExpandAncestors(FindTreeNode(TreeGroups.Items, _items[idx].Id));
                    ShowToast(true, Lf("SearchFound", "Found: {0}", _items[idx].Code));
                    return;
                }

                var material = _materials.FirstOrDefault(m =>
                    (!string.IsNullOrWhiteSpace(m.Code) && m.Code.Contains(term, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(m.Name) && m.Name.Contains(term, StringComparison.OrdinalIgnoreCase)));
                if (material != null)
                {
                    var categoryCode = ResolveMaterialCategory(material);
                    var category = _items.FirstOrDefault(x =>
                        string.Equals(x.Code?.Trim(), categoryCode, StringComparison.OrdinalIgnoreCase));
                    var categoryIndex = category == null ? -1 : _items.FindIndex(x => x.Id == category.Id);
                    if (categoryIndex >= 0 && ConfirmDiscardEdits())
                    {
                        ShowCard(categoryIndex);
                        ShowToast(true, Lf("MaterialLocatedInCategory",
                            "Material is listed under category: {0}", category!.Name));
                        return;
                    }
                }

                ShowToast(false, L("SearchNotFound", "No results found."), ErrSearchFailed);
            }
            catch (Exception ex)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, ex, "CatWin.xaml.RunSearch");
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
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1032, "CatWin.xaml.ShowToast");
                    }
                };

                toast.Show();

                var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(success ? 2.4 : 4.0) };
                timer.Tick += (_, __) =>
                {
                    timer.Stop();
                    try { toast.Close(); } catch (Exception exL1041) {
                        AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1041, "CatWin.xaml.ShowToast"); }
                };
                timer.Start();
            }
            catch (Exception exL1045)
            {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1045, "CatWin.xaml.ShowToast");
                try
                {
                    var text = message;
                    if (!success && !string.IsNullOrWhiteSpace(errorCode))
                        text += "\n" + Lf("ErrorCode", "Error code: {0}", errorCode);
                    if (!string.IsNullOrWhiteSpace(detail))
                        text += "\n" + detail;
                    MessageBox.Show(this, text, L("Title", "Category Card"),
                        MessageBoxButton.OK,
                        success ? MessageBoxImage.Information : MessageBoxImage.Error);
                }
                catch (Exception exL1058)
                {
                    AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1058, "CatWin.xaml.ShowToast");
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
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1071, "CatWin.xaml.SafeSet"); }
        }

        private static void SafeSet(TextBlock? block, string? text)
        {
            if (block == null) return;
            try { block.Text = text ?? ""; } catch (Exception exL1077) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1077, "CatWin.xaml.SafeSet"); }
        }

        private static void SafeEnable(UIElement? el, bool enabled)
        {
            if (el == null) return;
            try { el.IsEnabled = enabled; } catch (Exception exL1083) {
                AppHost.Errors.Report(ErrorCodes.WindowOperationFailed, exL1083, "CatWin.xaml.SafeEnable"); }
        }
    }
}